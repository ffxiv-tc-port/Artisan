using Artisan.CraftingLogic.CraftData;
using Artisan.CraftingLogic.Solvers;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Artisan.CraftingLogic;

/// <summary>
/// 宇宙連續製作任務的必要品質中間素材（專家配方、RequiredQuality＞0、<c>MissionChainOf().IsIntermediate</c>）：
/// 原本會用專家解算器的這件，改照一份 Raphael 後置進展解逐步放（<see cref="RequiredQualityPlanSolver"/>）。
/// 契約：解用固定旗標（後置進展；專精才加專心致志與快速改革；不確保可靠度）另外求、只存在這裡（RaphaelSolverCacheV3 的鍵不含求解旗標）。
/// 全通常狀態做不到必要品質、解不是後置進展、狀態池有最高品質／低品質、現行設定把奇蹟之材用在這件、開工前沒求完或求不出來
/// ⇒ 照舊用專家解算器，由呼叫端記一行 Information、聊天欄說一次（<see cref="NoticeFallbackOnce"/>）；非專精、只差一次高品質加工補得回來的（RequiredQualityPlanAdaptOnGood）改走臨場調整模式。永遠不擋開工；開工前最多等 <see cref="WaitLimit"/>。除背景求解外只在框架執行緒呼叫。
/// RequiredQualityPlanTryNoBackload：後置進展解全通常不夠時，再求一份不後置進展的解（Entries 鍵多 <see cref="NoBackloadSuffix"/>），
/// 全通常做得到、提早完工上界 &lt; 需要進展、用到的專精技能開工時放得出來才照放；否則照上面的規則。兩次求解合計仍只等 <see cref="WaitLimit"/>。
/// </summary>
internal static partial class RequiredQualityPlan
{
    // 實機 raphael-cli 單次約 7～10 秒；限時任務只在這組能力值第一次遇到時等。
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);
    private const int EntryLimit = 64;

    private enum State { Pending, Ready, Failed }

    internal enum FallbackReason { None, MaterialMiracleOnThis, ConditionPool, NotSolvedInTime, SolveFailed, NotBackloaded, NormalUnfinished, NormalQualityShort, NormalQualityShortAdaptive }

    /// <summary>
    /// 退回專家解算器的原因。NormalQuality 只在 NormalQualityShort／NormalQualityShortAdaptive 有意義（其餘 -1）；Failure 只在 SolveFailed 有值。
    /// NormalQualityShortAdaptive 不是退回專家解算器：照固定巨集走、遇高品質臨場調整，只借這條路說一次。
    /// </summary>
    internal readonly record struct Fallback(FallbackReason Reason, int NormalQuality = -1, string Failure = "");

    // RetryAt＝暫時性失敗（逾時、例外、raphael-cli 離開碼非 0）可以自動重求的時刻；0＝不重求（成功、確定求不出來、已重求過一次）。
    private sealed record Entry(State State, Skills[] Steps, string Failure, long StartTick)
    {
        public long RetryAt { get; init; }
    }

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    // 暫時性失敗過了 RetryDelay 就當成沒有這筆，呼叫端照「沒有解」的路徑送出求解（Start 會記成重求）。
    private static bool TryGetEntry(string key, [MaybeNullWhen(false)] out Entry entry)
        => Entries.TryGetValue(key, out entry) && !(entry.State == State.Failed && entry.RetryAt != 0 && Environment.TickCount64 >= entry.RetryAt);

    private static readonly ConcurrentDictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static readonly CancellationTokenSource Shutdown = new();

    /// <summary>卸載時呼叫：砍掉還在跑的 raphael-cli，之後不再寫 log。</summary>
    internal static void Dispose() => Shutdown.Cancel();

    private static bool Applies(CraftState craft)
        => P.Config.ExpertSolverConfig.RequiredQualityIntermediatePlan && craft.CraftExpert && craft.CraftRequiredQuality > 0
           && craft.Recipe.MissionChainOf().IsIntermediate(craft.RecipeId);

    // 讀不到狀態池（0）當成不支援。
    private static bool PoolSupported(CraftState craft)
        => craft.ConditionFlags != 0 && (craft.ConditionFlags & (ConditionFlags.Excellent | ConditionFlags.Poor)) == 0;

    private static string Key(CraftState craft)
        => $"{RaphaelCache.GetFailureKey(craft)}/{(craft.Specialist ? "S" : "-")}{(craft.UnlockedManipulation ? "M" : "-")}";

    private const string NoBackloadSuffix = "/F";

    private static string Stats(CraftState craft) => $"{craft.StatCraftsmanship}/{craft.StatControl}/{craft.StatCP}{(craft.Specialist ? " 專精" : "")}";

    /// <summary>
    /// 宇宙筆記按下開始製作之前呼叫。true＝可以開始；false＝後置進展解求解中，稍後再問。
    /// 職業還沒換好、不會用專家解算器、設定要把奇蹟之材用在中間素材時不求也不等。
    /// </summary>
    internal static bool CheckBeforeStart(uint recipeId)
    {
        PrefetchFinalForTarget(recipeId);
        if (!CheckBeforeStartCosmicExpert(recipeId))
            return false;
        var cfg = P.Config.ExpertSolverConfig;
        if (!cfg.RequiredQualityIntermediatePlan || recipeId == 0 || LuminaSheets.RecipeSheet == null
            || !LuminaSheets.RecipeSheet.TryGetValue(recipeId, out var recipe)
            || !recipe.IsExpert || recipe.RequiredQuality == 0 || !recipe.MissionChainOf().IsIntermediate(recipeId))
            return true;
        if (cfg.UseMaterialMiracle && !cfg.SaveMaterialMiracleForFinal && recipe.MissionHasMaterialMiracle())
            return true;
        if (!PreStartCraft.TryBuild(recipe, out var craft))
            return true;

        if (!PoolSupported(craft) || !UsesExpertSolver(craft))
            return true;

        var key = Key(craft);
        if (!TryGetEntry(key, out var entry))
        {
            Start(craft, key);
            if (!Entries.TryGetValue(key, out entry) || entry.State != State.Pending)
                return true;
            Svc.Log.Information($"[ExpertSolver] 必要品質中間素材 {recipeId}：開工前先用目前的能力值 {Stats(craft)} 求 Raphael 後置進展解，最多等 {WaitLimit.TotalSeconds:0} 秒。");
            return WaitFor(recipeId, key, entry.StartTick + (long)WaitLimit.TotalMilliseconds);
        }
        if (entry.State == State.Pending)
            return Environment.TickCount64 - entry.StartTick > (long)WaitLimit.TotalMilliseconds
                   || WaitFor(recipeId, key, entry.StartTick + (long)WaitLimit.TotalMilliseconds);
        return !cfg.RequiredQualityPlanTryNoBackload || CheckNoBackloadBeforeStart(craft, key, entry);
    }

    // 後置進展解已求完、全通常差一點時：再求不後置進展的解。等待從後置進展解開始求算起合計 WaitLimit（那份是很久以前求的才從這份算起）。
    private static bool CheckNoBackloadBeforeStart(CraftState craft, string key, Entry entry)
    {
        if (entry.State != State.Ready)
            return true;
        var outcome = RequiredQualityPlanSolver.EvaluateNormal(craft, entry.Steps);
        if (!outcome.Backloaded || !outcome.Done || outcome.Quality >= craft.CraftRequiredQuality)
            return true;
        var noKey = key + NoBackloadSuffix;
        if (!TryGetEntry(noKey, out var noEntry))
        {
            Start(craft, noKey, false);
            if (!Entries.TryGetValue(noKey, out noEntry) || noEntry.State != State.Pending)
                return true;
            Svc.Log.Information($"[ExpertSolver] 必要品質中間素材 {craft.RecipeId}：後置進展解全通常 {outcome.Quality} < 必要品質 {craft.CraftRequiredQuality}，"
                + $"再求一份不後置進展的解（能力值 {Stats(craft)}），最多再等 {Math.Max(0, WaitDeadline(entry, noEntry) - Environment.TickCount64) / 1000.0:0} 秒。");
            return WaitFor(craft.RecipeId, noKey, WaitDeadline(entry, noEntry));
        }
        return noEntry.State != State.Pending || Environment.TickCount64 > WaitDeadline(entry, noEntry)
               || WaitFor(craft.RecipeId, noKey, WaitDeadline(entry, noEntry));
    }

    // 開工前正在等的那一筆（只在框架執行緒寫）。以配方為單位：背景預取、成品不等的 Pending 不擋開工，不算在等。
    private static (uint Recipe, string Key, long Deadline) waiting = (0, "", 0);

    private static bool WaitFor(uint recipeId, string key, long deadline)
    {
        waiting = (recipeId, key, deadline);
        return false;
    }

    /// <summary>
    /// 這道配方開工前是不是正在等固定巨集求解（<see cref="CheckBeforeStart"/> 上次為此回 false、解還沒出來、沒過等待上限）。
    /// 耐力模式用它把這段等待當成求解中，不算「開不了製作」。只在框架執行緒呼叫。
    /// </summary>
    internal static bool WaitingBeforeStart(uint recipeId)
        => recipeId != 0 && waiting.Recipe == recipeId && Environment.TickCount64 <= waiting.Deadline
           && Entries.TryGetValue(waiting.Key, out var e) && e.State == State.Pending;

    private static long WaitDeadline(Entry backloaded, Entry noBackload)
        => (noBackload.StartTick - backloaded.StartTick <= (long)WaitLimit.TotalMilliseconds ? backloaded.StartTick : noBackload.StartTick)
           + (long)WaitLimit.TotalMilliseconds;

    private static bool UsesExpertSolver(CraftState craft)
    {
        var desc = CraftingProcessor.GetSolverForRecipe(P.Config.RecipeConfigs.GetValueOrDefault(craft.RecipeId), craft);
        return desc.Def is ExpertSolverDefinition && desc.UnsupportedReason.Length == 0;
    }

    /// <summary>
    /// 實機開工那一刻（不含試作），已決定用專家解算器時呼叫：回傳要改用的固定巨集解算器，null＝照舊。
    /// <paramref name="note"/> 非空＝呼叫端記 Information（不是這類配方時為空）；<paramref name="fallback"/> 的 Reason 非 None＝退回了。
    /// </summary>
    internal static Solver? TryCreate(CraftState craft, StepState initialStep, out string note, out Fallback fallback)
    {
        note = "";
        fallback = new(FallbackReason.None);
        if (!Applies(craft))
            return null;
        var head = $"必要品質中間素材 {craft.RecipeId}";
        var back = $"{head} 照舊用專家解算器：";
        var cfg = P.Config.ExpertSolverConfig;
        if (cfg.UseMaterialMiracle && initialStep.MaterialMiracleCharges > 0 && !ExpertSolver.SavesMaterialMiracleForFinal(cfg, craft, initialStep))
        {
            note = back + "現行設定會把奇蹟之材用在這件。";
            fallback = new(FallbackReason.MaterialMiracleOnThis);
            return null;
        }
        if (!PoolSupported(craft))
        {
            note = back + $"配方狀態池有最高品質或低品質（{craft.ConditionFlags}）。";
            fallback = new(FallbackReason.ConditionPool);
            return null;
        }

        var key = Key(craft);
        if (!TryGetEntry(key, out var entry))
        {
            Start(craft, key);
            if (Entries.TryGetValue(key, out entry) && entry.State == State.Failed)
            {
                note = back + $"Raphael 後置進展解求不出來（{entry.Failure}）。";
                fallback = new(FallbackReason.SolveFailed, Failure: entry.Failure);
            }
            else
            {
                note = back + $"開工前沒有這組能力值（{Stats(craft)}）的 Raphael 後置進展解，已送出求解，求完之後的下一件起生效。";
                fallback = new(FallbackReason.NotSolvedInTime);
            }
            return null;
        }
        switch (entry.State)
        {
            case State.Pending:
                note = back + $"Raphael 後置進展解開工前沒求完（能力值 {Stats(craft)}）。";
                fallback = new(FallbackReason.NotSolvedInTime);
                return null;
            case State.Failed:
                note = back + $"Raphael 後置進展解求不出來（{entry.Failure}）。";
                fallback = new(FallbackReason.SolveFailed, Failure: entry.Failure);
                return null;
        }

        var outcome = RequiredQualityPlanSolver.EvaluateNormal(craft, entry.Steps);
        var required = craft.CraftRequiredQuality;
        if (!outcome.Backloaded)
        {
            note = back + "Raphael 的解不是後置進展（進展開始之後還有品質動作）。";
            fallback = new(FallbackReason.NotBackloaded);
        }
        else if (!outcome.Done)
        {
            note = back + "Raphael 的解在全通常狀態下做不完。";
            fallback = new(FallbackReason.NormalUnfinished);
        }
        else if (outcome.Quality < required)
        {
            var noBackWhy = "";
            if (cfg.RequiredQualityPlanTryNoBackload)
            {
                var noBack = TryCreateNoBackload(craft, initialStep, key, out noBackWhy);
                if (noBack != null)
                {
                    note = $"{head}：後置進展解全通常 {outcome.Quality} < 必要品質 {required}（能力值 {Stats(craft)}），{noBackWhy}"
                        + (craft.MissionHasMaterialMiracle ? "，奇蹟之材留給成品。" : "。");
                    return noBack;
                }
                noBackWhy = $"（{noBackWhy}）";
            }
            note = back + $"全通常狀態下最終品質 {outcome.Quality} < 必要品質 {required}（能力值 {Stats(craft)}）{noBackWhy}。";
            fallback = new(FallbackReason.NormalQualityShort, outcome.Quality);
            // 專精的專家解算器有設計變動與專心致志，離線量測成功率遠高於固定巨集＋臨場調整（36408：約 99% 對 79%）。
            if (cfg.RequiredQualityPlanAdaptOnGood && craft.Specialist)
                note += "專精職業不臨場調整（專家解算器能用設計變動與專心致志，成功率較高）。";
            else if (cfg.RequiredQualityPlanAdaptOnGood)
            {
                var gain = RequiredQualityPlanSolver.MinGoodTouchGain(craft, entry.Steps);
                if (gain >= required - outcome.Quality)
                {
                    note = $"{head}：全通常差 {required - outcome.Quality} 點（{outcome.Quality} < {required}，能力值 {Stats(craft)}），任一步加工遇到高品質至少多 {gain} 點"
                        + $"，改走固定巨集＋遇高品質臨場調整（{entry.Steps.Length} 步；沒遇到時仍可能失敗"
                        + (craft.MissionHasMaterialMiracle ? "，奇蹟之材留給成品）" : "）") + noBackWhy;
                    fallback = new(FallbackReason.NormalQualityShortAdaptive, outcome.Quality);
                    return new RequiredQualityPlanSolver(entry.Steps, required);
                }
                note += $"差距大於任一步加工遇到高品質最少多出的 {gain} 點，不臨場調整。";
            }
        }
        else
        {
            note = $"{head} 改走固定巨集（{entry.Steps.Length} 步，全通常最低 {outcome.Quality} ≥ {required}"
                + (craft.MissionHasMaterialMiracle ? "，奇蹟之材留給成品）" : "）");
            return new RequiredQualityPlanSolver(entry.Steps);
        }
        return null;
    }

    /// <summary>
    /// 不後置進展的解：照放的條件全部成立才回傳解算器（<paramref name="why"/>＝照放的說明），否則 null（<paramref name="why"/>＝沒走的原因）。
    /// 一律從實機開工那一步算（專精技能是否放得出來看遊戲給的狀態）；不臨場調整：全通常已做到，狀態只會讓結果不差於預測。
    /// </summary>
    private static Solver? TryCreateNoBackload(CraftState craft, StepState initialStep, string key, out string why)
    {
        var noKey = key + NoBackloadSuffix;
        if (!TryGetEntry(noKey, out var entry))
        {
            Start(craft, noKey, false);
            why = Entries.TryGetValue(noKey, out entry) && entry.State == State.Failed
                ? $"不後置進展的解求不出來：{entry.Failure}"
                : "開工前沒有不後置進展的解，已送出求解，求完之後的下一件起生效";
            return null;
        }
        if (entry.State == State.Pending)
        {
            why = "不後置進展的解開工前沒求完";
            return null;
        }
        if (entry.State == State.Failed)
        {
            why = $"不後置進展的解求不出來：{entry.Failure}";
            return null;
        }
        var required = craft.CraftRequiredQuality;
        if (SpecialistActionsUnavailable(entry.Steps, initialStep) is { Length: > 0 } missing)
        {
            why = $"不後置進展的解要用{missing}";
            return null;
        }
        var outcome = RequiredQualityPlanSolver.EvaluateNormal(craft, entry.Steps, initialStep);
        if (!outcome.Done || outcome.Quality < required)
        {
            why = !outcome.Done ? "不後置進展的解全通常做不完" : $"不後置進展的解全通常也只有 {outcome.Quality}";
            return null;
        }
        var bound = RequiredQualityPlanSolver.EarlyFinishBound(craft, entry.Steps, initialStep);
        if (bound < 0 || bound >= craft.CraftProgress)
        {
            why = bound < 0 ? "不後置進展的解全通常照放有步驟放不了，算不出提早完工上界"
                : $"不後置進展的解可能因大進展提早完工（最後一步加品質之前的進展上界 {bound} ≥ 需要進展 {craft.CraftProgress}）";
            return null;
        }
        why = $"改走不後置進展的固定巨集（{entry.Steps.Length} 步，全通常最低 {outcome.Quality} ≥ {required}，最後一步加品質之前的進展上界 {bound} < 需要進展 {craft.CraftProgress}）";
        return new RequiredQualityPlanSolver(entry.Steps);
    }

    // 專心致志、快速改革、設計變動各耗一張能工巧匠圖紙；開工那一步的設計變動次數＝min(3, 圖紙數)。
    private static string SpecialistActionsUnavailable(Skills[] plan, StepState start)
    {
        var heartAndSoul = plan.Count(a => a == Skills.HeartAndSoul);
        var quickInnovation = plan.Count(a => a == Skills.QuickInnovation);
        var delineations = heartAndSoul + quickInnovation + plan.Count(a => a == Skills.CarefulObservation);
        if (heartAndSoul > 0 && !start.HeartAndSoulAvailable)
            return "專心致志，但現在放不了";
        if (quickInnovation > start.QuickInnoLeft)
            return "快速改革，但現在放不了";
        if (delineations > start.CarefulObservationLeft)
            return $"能工巧匠圖紙 {delineations} 張，開工時只確認得到 {start.CarefulObservationLeft} 張";
        return "";
    }

    // 只在框架執行緒呼叫（開工那一刻）。
    private static readonly HashSet<string> Noticed = new(StringComparer.Ordinal);

    /// <summary>
    /// 退回時在聊天欄說一次。去重鍵含原因：開工前沒求完只是暫時的，不能把求完之後真正的原因吃掉。
    /// </summary>
    internal static void NoticeFallbackOnce(CraftState craft, Fallback fallback)
    {
        if (fallback.Reason != FallbackReason.None)
            PrintOnce(craft, fallback, FallbackChatText);
    }

    private static void PrintOnce(CraftState craft, Fallback fallback, Func<CraftState, Fallback, string> text)
    {
        if (Noticed.Count >= 128)
            Noticed.Clear();
        if (Noticed.Add($"{craft.RecipeId}|{Stats(craft)}|{fallback.Reason}"))
            Svc.Chat.Print($"[Artisan] {text(craft, fallback)}");
    }

    internal static string FallbackChatText(CraftState craft, Fallback fallback)
    {
        if (fallback.Reason == FallbackReason.NormalQualityShortAdaptive)
            return "?? (required-quality intermediate): with every step on Normal the fixed Raphael plan reaches quality ??, ?? short of the required ??. It is still used, adjusted whenever the condition is Good (a touch is moved up or one is added); if no touch lands on Good, the craft can still fail.".Loc(
                RecipeName(craft), fallback.NormalQuality, craft.CraftRequiredQuality - fallback.NormalQuality, craft.CraftRequiredQuality);
        var why = fallback.Reason switch
        {
            FallbackReason.MaterialMiracleOnThis => "Your settings use Material Miracle on this item.".Loc(),
            FallbackReason.NormalQualityShort => ShortfallText(craft, fallback.NormalQuality),
            _ => PlanFallbackWhy(craft, fallback),
        };
        return "?? (required-quality intermediate): falling back from the fixed Raphael plan to the Expert Recipe Solver. ??".Loc(RecipeName(craft), why);
    }

    // 中間素材與宇宙專家配方共用的退回原因；其餘原因回空字串。
    private static string PlanFallbackWhy(CraftState craft, Fallback fallback) => fallback.Reason switch
    {
        FallbackReason.ConditionPool => "This recipe's conditions include Excellent or Poor.".Loc(),
        FallbackReason.NotSolvedInTime => "Raphael hadn't finished solving for your current stats (??) when the craft started; once solved, it applies from the next one.".Loc(Stats(craft)),
        FallbackReason.SolveFailed => "Raphael couldn't solve it (??).".Loc(fallback.Failure),
        FallbackReason.NotBackloaded => "Raphael's plan still adds quality after progress starts.".Loc(),
        FallbackReason.NormalUnfinished => "Raphael's plan can't finish the craft with every step on Normal.".Loc(),
        _ => "",
    };

    private static string ShortfallText(CraftState craft, int quality)
    {
        var required = craft.CraftRequiredQuality;
        return ControlForNextBaseQuality(craft) is { } control
            ? "With every step on Normal the plan reaches quality ??, ?? short of the required ??. Control ?? (now ??) would raise base quality by 1; whether that is enough is only known after the next solve."
                .Loc(quality, required - quality, required, control, craft.StatControl)
            : "With every step on Normal the plan reaches quality ??, ?? short of the required ??.".Loc(quality, required - quality, required);
    }

    /// <summary>基礎品質（<see cref="Simulator.BaseQuality"/>）比現在多 1 的最低加工精度；算不出來回 null。純算術，不求解。</summary>
    internal static int? ControlForNextBaseQuality(CraftState craft)
    {
        if (craft.CraftQualityDivider <= 0)
            return null;
        var current = Simulator.BaseQuality(craft);
        for (var control = craft.StatControl + 1; control <= craft.StatControl + 2000; ++control)
            if (Simulator.BaseQuality(craft with { StatControl = control }) > current)
                return control;
        return null;
    }

    private static string RecipeName(CraftState craft)
    {
        try
        {
            return craft.Recipe.ItemResult.ValueNullable?.Name.ExtractText() is { Length: > 0 } name ? name : $"#{craft.RecipeId}";
        }
        catch (Exception)
        {
            return $"#{craft.RecipeId}";
        }
    }

    private static void Start(CraftState craft, string key, bool backloadProgress = true)
    {
        if (Entries.Count >= EntryLimit)
            foreach (var kv in Entries)
                if (kv.Value.State != State.Pending)
                    Entries.TryRemove(kv.Key, out _);

        if (!RaphaelCache.CLIExists())
        {
            Entries[key] = Failed("找不到 raphael-cli.exe");
            return;
        }
        var solveConfig = new RaphaelSolutionConfig { BackloadProgress = backloadProgress, HeartAndSoul = craft.Specialist, QuickInno = craft.Specialist };
        var args = RaphaelCache.SolveArguments(craft, solveConfig, true, P.Config.RaphaelSolverConfig.MaximumThreads, out var backload);
        if (backloadProgress && !backload)
        {
            Entries[key] = Failed("第 1 步閒靜就補滿品質，求解不後置進展");
            return;
        }
        var retry = Entries.TryGetValue(key, out var old) && old.State == State.Failed;
        var start = Environment.TickCount64;
        Entries[key] = new(State.Pending, [], "", start);
        var timeout = TimeSpan.FromMinutes(Math.Max(1, P.Config.RaphaelSolverConfig.TimeOutMins));
        var chain = craft.Recipe.MissionChainOf();
        var label = chain.IsFinal(craft.RecipeId) ? "連續製作任務成品" : chain.IsIntermediate(craft.RecipeId) ? "必要品質中間素材" : CosmicLabel;
        if (retry)
            Svc.Log.Information($"[ExpertSolver] {label} {craft.RecipeId}：上次求解是暫時性失敗（{old!.Failure}），已過 {RetryDelay.TotalMinutes:0} 分鐘，重求一次（能力值 {Stats(craft)}）。");
        Task.Run(() => Solve(key, craft, args, timeout, start, label, backload, retry));
    }

    /// <summary>
    /// 清除鈕用：清掉 Entries 裡已求完（成功或失敗）的項，求解中的不動；<paramref name="recipeId"/> 非 0＝只清這道配方。
    /// 之後開工前照「沒有解」重求。只在框架執行緒呼叫。
    /// </summary>
    internal static int ForgetSolved(uint recipeId = 0)
    {
        var prefix = $"{recipeId}/";
        var removed = 0;
        foreach (var kv in Entries)
            if (kv.Value.State != State.Pending && (recipeId == 0 || kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                && Entries.TryRemove(kv.Key, out _))
                removed++;
        return removed;
    }

    private static Entry Failed(string why) => new(State.Failed, [], why, Environment.TickCount64);

    private static Entry FailedTransient(string why, bool retried)
        => new(State.Failed, [], why, Environment.TickCount64) { RetryAt = retried ? 0 : Environment.TickCount64 + (long)RetryDelay.TotalMilliseconds };

    // 背景執行緒：不讀 P.Config，例外一律收成失敗。
    private static void Solve(string key, CraftState craft, string args, TimeSpan timeout, long start, string label, bool backload, bool retried)
    {
        Entry result;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
            cts.CancelAfter(timeout);
            var run = RaphaelCache.RunCli(args, cts.Token);
            if (Shutdown.IsCancellationRequested)
                return;
            if (run is not { } r)
                result = FailedTransient($"{timeout.TotalSeconds:0} 秒內沒算完", retried);
            else if (r.ExitCode != 0)
                result = FailedTransient($"raphael-cli 離開碼 {r.ExitCode}：{r.Error.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? ""}", retried);
            else
            {
                var steps = RaphaelCache.NewSolution(key, craft, r.Output, backload).Steps.Select(s => s.Action).Where(a => a != Skills.None).ToArray();
                result = steps.Length > 0 ? new(State.Ready, steps, "", start) : Failed("raphael-cli 沒有給出解");
            }
        }
        catch (Exception ex)
        {
            result = FailedTransient(ex.Message, retried);
        }
        Entries[key] = result;
        var kind = backload ? "後置進展解" : "不後置進展的解";
        if (!Shutdown.IsCancellationRequested)
            Svc.Log.Information(result.State == State.Ready
                ? $"[ExpertSolver] {label} {craft.RecipeId} 的 Raphael {kind}求完：{result.Steps.Length} 步，{(Environment.TickCount64 - start) / 1000.0:0.0} 秒（能力值 {Stats(craft)}）。"
                : $"[ExpertSolver] {label} {craft.RecipeId} 的 Raphael {kind}求不出來：{result.Failure}（能力值 {Stats(craft)}）"
                  + (result.RetryAt != 0 ? $"，{RetryDelay.TotalMinutes:0} 分鐘後自動重求一次。" : "。"));
    }
}
