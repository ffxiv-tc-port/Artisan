using Artisan.CraftingLogic.CraftData;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Artisan.CraftingLogic;

/// <summary>
/// 宇宙連續製作任務的必要品質中間素材（專家配方、RequiredQuality＞0、<c>MissionChainOf().IsIntermediate</c>）：
/// 原本會用專家解算器的這件，改照一份 Raphael 後置進展解逐步放（<see cref="RequiredQualityPlanSolver"/>）。
/// 契約：解用固定旗標（後置進展；專精才加專心致志與快速改革；不確保可靠度）另外求、只存在這裡（RaphaelSolverCacheV3 的鍵不含求解旗標）。
/// 全通常狀態做不到必要品質、解不是後置進展、狀態池有最高品質／低品質、現行設定把奇蹟之材用在這件、開工前沒求完或求不出來
/// ⇒ 照舊用專家解算器，由呼叫端記一行 Information。永遠不擋開工；開工前最多等 <see cref="WaitLimit"/>。除背景求解外只在框架執行緒呼叫。
/// </summary>
internal static class RequiredQualityPlan
{
    // 實機 raphael-cli 單次約 7～10 秒；限時任務只在這組能力值第一次遇到時等。
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);
    private const int EntryLimit = 64;

    private enum State { Pending, Ready, Failed }

    private sealed record Entry(State State, Skills[] Steps, string Failure, long StartTick);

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

    private static string Stats(CraftState craft) => $"{craft.StatCraftsmanship}/{craft.StatControl}/{craft.StatCP}{(craft.Specialist ? " 專精" : "")}";

    /// <summary>
    /// 宇宙筆記按下開始製作之前呼叫。true＝可以開始；false＝後置進展解求解中，稍後再問。
    /// 職業還沒換好、不會用專家解算器、設定要把奇蹟之材用在中間素材時不求也不等。
    /// </summary>
    internal static bool CheckBeforeStart(uint recipeId)
    {
        var cfg = P.Config.ExpertSolverConfig;
        if (!cfg.RequiredQualityIntermediatePlan || recipeId == 0 || LuminaSheets.RecipeSheet == null
            || !LuminaSheets.RecipeSheet.TryGetValue(recipeId, out var recipe)
            || !recipe.IsExpert || recipe.RequiredQuality == 0 || !recipe.MissionChainOf().IsIntermediate(recipeId))
            return true;
        if (cfg.UseMaterialMiracle && !cfg.SaveMaterialMiracleForFinal && recipe.MissionHasMaterialMiracle())
            return true;
        var job = (Job)((uint)Job.CRP + recipe.CraftType.RowId);
        if (CharacterInfo.JobID != job)
            return true;

        var craft = Crafting.BuildCraftStateForRecipe(CharacterStats.GetCurrentStats(), job, recipe);
        craft.InitialQuality = Simulator.GetStartingQuality(recipe, false, craft.StatLevel);
        if (!PoolSupported(craft) || !UsesExpertSolver(craft))
            return true;

        var key = Key(craft);
        if (!Entries.TryGetValue(key, out var entry))
        {
            Start(craft, key);
            if (!Entries.TryGetValue(key, out entry) || entry.State != State.Pending)
                return true;
            Svc.Log.Information($"[ExpertSolver] 必要品質中間素材 {recipeId}：開工前先用目前的能力值 {Stats(craft)} 求 Raphael 後置進展解，最多等 {WaitLimit.TotalSeconds:0} 秒。");
            return false;
        }
        return entry.State != State.Pending || Environment.TickCount64 - entry.StartTick > (long)WaitLimit.TotalMilliseconds;
    }

    private static bool UsesExpertSolver(CraftState craft)
    {
        var desc = CraftingProcessor.GetSolverForRecipe(P.Config.RecipeConfigs.GetValueOrDefault(craft.RecipeId), craft);
        return desc.Def is ExpertSolverDefinition && desc.UnsupportedReason.Length == 0;
    }

    /// <summary>
    /// 實機開工那一刻（不含試作），已決定用專家解算器時呼叫：回傳要改用的固定巨集解算器，null＝照舊。
    /// <paramref name="note"/> 非空＝呼叫端記 Information（不是這類配方時為空）。
    /// </summary>
    internal static Solver? TryCreate(CraftState craft, StepState initialStep, out string note)
    {
        note = "";
        if (!Applies(craft))
            return null;
        var head = $"必要品質中間素材 {craft.RecipeId}";
        var fallback = $"{head} 照舊用專家解算器：";
        var cfg = P.Config.ExpertSolverConfig;
        if (cfg.UseMaterialMiracle && initialStep.MaterialMiracleCharges > 0 && !ExpertSolver.SavesMaterialMiracleForFinal(cfg, craft, initialStep))
        {
            note = fallback + "現行設定會把奇蹟之材用在這件。";
            return null;
        }
        if (!PoolSupported(craft))
        {
            note = fallback + $"配方狀態池有最高品質或低品質（{craft.ConditionFlags}）。";
            return null;
        }

        var key = Key(craft);
        if (!Entries.TryGetValue(key, out var entry))
        {
            Start(craft, key);
            note = Entries.TryGetValue(key, out entry) && entry.State == State.Failed
                ? fallback + $"Raphael 後置進展解求不出來（{entry.Failure}）。"
                : fallback + $"開工前沒有這組能力值（{Stats(craft)}）的 Raphael 後置進展解，已送出求解，求完之後的下一件起生效。";
            return null;
        }
        switch (entry.State)
        {
            case State.Pending:
                note = fallback + $"Raphael 後置進展解開工前沒求完（能力值 {Stats(craft)}）。";
                return null;
            case State.Failed:
                note = fallback + $"Raphael 後置進展解求不出來（{entry.Failure}）。";
                return null;
        }

        var outcome = RequiredQualityPlanSolver.EvaluateNormal(craft, entry.Steps);
        var required = craft.CraftRequiredQuality;
        if (!outcome.Backloaded)
            note = fallback + "Raphael 的解不是後置進展（進展開始之後還有品質動作）。";
        else if (!outcome.Done)
            note = fallback + "Raphael 的解在全通常狀態下做不完。";
        else if (outcome.Quality < required)
            note = fallback + $"全通常狀態下最終品質 {outcome.Quality} < 必要品質 {required}（能力值 {Stats(craft)}）。";
        else
        {
            note = $"{head} 改走固定巨集（{entry.Steps.Length} 步，全通常最低 {outcome.Quality} ≥ {required}"
                + (craft.MissionHasMaterialMiracle ? "，奇蹟之材留給成品）" : "）");
            return new RequiredQualityPlanSolver(entry.Steps);
        }
        return null;
    }

    private static void Start(CraftState craft, string key)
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
        var solveConfig = new RaphaelSolutionConfig { BackloadProgress = true, HeartAndSoul = craft.Specialist, QuickInno = craft.Specialist };
        var args = RaphaelCache.SolveArguments(craft, solveConfig, true, P.Config.RaphaelSolverConfig.MaximumThreads, out var backload);
        if (!backload)
        {
            Entries[key] = Failed("第 1 步閒靜就補滿品質，求解不後置進展");
            return;
        }
        var start = Environment.TickCount64;
        Entries[key] = new(State.Pending, [], "", start);
        var timeout = TimeSpan.FromMinutes(Math.Max(1, P.Config.RaphaelSolverConfig.TimeOutMins));
        Task.Run(() => Solve(key, craft, args, timeout, start));
    }

    private static Entry Failed(string why) => new(State.Failed, [], why, Environment.TickCount64);

    // 背景執行緒：不讀 P.Config，例外一律收成失敗。
    private static void Solve(string key, CraftState craft, string args, TimeSpan timeout, long start)
    {
        Entry result;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
            cts.CancelAfter(timeout);
            using var process = new Process { StartInfo = RaphaelCache.CliStartInfo(args) };
            process.Start();
            using (cts.Token.Register(() =>
            {
                try
                {
                    process.Kill();
                }
                catch (Exception)
                {
                }
            }))
            {
                var errorTask = process.StandardError.ReadToEndAsync();
                var output = process.StandardOutput.ReadToEnd();
                var error = errorTask.Result.Trim();
                process.WaitForExit();
                if (Shutdown.IsCancellationRequested)
                    return;
                if (cts.IsCancellationRequested)
                    result = Failed($"{timeout.TotalSeconds:0} 秒內沒算完");
                else if (process.ExitCode != 0)
                    result = Failed($"raphael-cli 離開碼 {process.ExitCode}：{error.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? ""}");
                else
                {
                    var steps = RaphaelCache.NewSolution(key, craft, output, true).Steps.Select(s => s.Action).Where(a => a != Skills.None).ToArray();
                    result = steps.Length > 0 ? new(State.Ready, steps, "", start) : Failed("raphael-cli 沒有給出解");
                }
            }
        }
        catch (Exception ex)
        {
            result = Failed(ex.Message);
        }
        Entries[key] = result;
        if (!Shutdown.IsCancellationRequested)
            Svc.Log.Information(result.State == State.Ready
                ? $"[ExpertSolver] 必要品質中間素材 {craft.RecipeId} 的 Raphael 後置進展解求完：{result.Steps.Length} 步，{(Environment.TickCount64 - start) / 1000.0:0.0} 秒（能力值 {Stats(craft)}）。"
                : $"[ExpertSolver] 必要品質中間素材 {craft.RecipeId} 的 Raphael 後置進展解求不出來：{result.Failure}（能力值 {Stats(craft)}）。");
    }
}
