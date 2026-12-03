using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.LanguageHelpers;
using System;

namespace Artisan.CraftingLogic;

/// <summary>
/// <see cref="ExpertSolverSettings.CosmicExpertFixedMacro"/>：宇宙專家配方（必要品質中間素材除外、沒有臨時品質目標）
/// 的 Raphael 後置進展最高品質巨集全通常就到品質上限時，照巨集放並在品質不夠時臨場調整；做不到就退回專家解算器（聊天欄提示見 <see cref="NoticeCosmicFallbackOnce"/>）。
/// 契約：求解、Entries、等待上限都沿用中間素材那套；巨集永遠不放奇蹟之材。設定關＝不求解、不等、不換解算器。只在框架執行緒呼叫。
/// </summary>
internal static partial class RequiredQualityPlan
{
    private const string CosmicLabel = "宇宙專家配方";

    private static bool AppliesCosmicExpert(CraftState craft)
        => P.Config.ExpertSolverConfig.CosmicExpertFixedMacro && craft.IsCosmic && craft.CraftExpert
           && !craft.Recipe.MissionChainOf().IsIntermediate(craft.RecipeId) && TemporaryQualityTarget.Get(craft.RecipeId) == 0;

    // 宇宙筆記開工前：沒有這組能力值的巨集就送出求解，最多等 WaitLimit（同中間素材）。true＝可以開始。
    private static bool CheckBeforeStartCosmicExpert(uint recipeId)
    {
        if (!P.Config.ExpertSolverConfig.CosmicExpertFixedMacro || recipeId == 0 || LuminaSheets.RecipeSheet == null
            || !LuminaSheets.RecipeSheet.TryGetValue(recipeId, out var recipe) || !recipe.IsExpert)
            return true;
        var job = (Job)((uint)Job.CRP + recipe.CraftType.RowId);
        if (CharacterInfo.JobID != job)
            return true;
        var craft = Crafting.BuildCraftStateForRecipe(CharacterStats.GetCurrentStats(), job, recipe);
        craft.InitialQuality = Simulator.GetStartingQuality(recipe, false, craft.StatLevel);
        if (!AppliesCosmicExpert(craft) || !PoolSupported(craft) || !UsesExpertSolver(craft))
            return true;

        // 連續製作任務成品（限時、全通常幾乎到不了上限）只在背景求，不擋開工。
        var noWait = recipe.MissionChainOf().IsFinal(recipeId);
        var key = Key(craft);
        if (!Entries.TryGetValue(key, out var entry))
        {
            Start(craft, key);
            if (!Entries.TryGetValue(key, out entry) || entry.State != State.Pending || noWait)
                return true;
            Svc.Log.Information($"[ExpertSolver] {CosmicLabel} {recipeId}：開工前先用目前的能力值 {Stats(craft)} 求 Raphael 後置進展最高品質巨集，最多等 {WaitLimit.TotalSeconds:0} 秒。");
            return false;
        }
        return noWait || entry.State != State.Pending || Environment.TickCount64 - entry.StartTick > (long)WaitLimit.TotalMilliseconds;
    }

    /// <summary>
    /// 實機開工那一刻（不含試作），已決定用專家解算器、<see cref="TryCreate"/> 與 <see cref="TryCreateForQualityTarget"/> 都回 null 之後呼叫。
    /// 回傳改用的固定巨集解算器，null＝照舊；<paramref name="note"/> 非空＝呼叫端記 Information；<paramref name="fallback"/> 非 None＝退回了。
    /// </summary>
    internal static Solver? TryCreateCosmicExpertMacro(CraftState craft, StepState initialStep, out string note, out Fallback fallback)
    {
        note = "";
        fallback = new(FallbackReason.None);
        if (!AppliesCosmicExpert(craft))
            return null;
        var target = craft.QualityCeiling;
        var head = $"{CosmicLabel} {craft.RecipeId}";
        var back = $"{head} 照舊用專家解算器：";
        if (!PoolSupported(craft))
        {
            note = back + $"配方狀態池有最高品質或低品質（{craft.ConditionFlags}）。";
            fallback = new(FallbackReason.ConditionPool);
            return null;
        }

        var key = Key(craft);
        if (!Entries.ContainsKey(key))
            Start(craft, key);
        if (!Entries.TryGetValue(key, out var entry) || entry.State == State.Pending)
        {
            note = back + $"開工前沒有這組能力值（{Stats(craft)}）的 Raphael 後置進展最高品質巨集（已送出求解，下一件起可用）。";
            fallback = new(FallbackReason.NotSolvedInTime);
            return null;
        }
        switch (entry.State)
        {
            case State.Failed:
                note = back + $"Raphael 後置進展解求不出來（{entry.Failure}）。";
                fallback = new(FallbackReason.SolveFailed, Failure: entry.Failure);
                return null;
        }

        var outcome = RequiredQualityPlanSolver.EvaluateNormal(craft, entry.Steps);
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
        else if (outcome.Quality < target)
        {
            note = back + $"全通常狀態下最終品質 {outcome.Quality} < 上限 {target}（能力值 {Stats(craft)}）。";
            fallback = new(FallbackReason.NormalQualityShort, outcome.Quality);
        }
        else
        {
            note = $"{head} 改走固定巨集（{entry.Steps.Length} 步，全通常 {outcome.Quality} ≥ 上限 {target}，品質不夠時遇高品質臨場調整"
                + (initialStep.MaterialMiracleCharges > 0 ? $"；奇蹟之材 {initialStep.MaterialMiracleCharges} 次不用）" : "）");
            return new RequiredQualityPlanSolver(entry.Steps, target, CosmicLabel);
        }
        return null;
    }

    /// <summary>
    /// 宇宙專家配方退回專家解算器時在聊天欄說一次（去重鍵同 <see cref="NoticeFallbackOnce"/>）。
    /// 常態的退回不進聊天欄、只有呼叫端那行 Information：全通常到不了上限（例：連續製作任務成品），以及連續製作任務成品開工前沒求完（刻意不等）。
    /// </summary>
    internal static void NoticeCosmicFallbackOnce(CraftState craft, Fallback fallback)
    {
        if (!CosmicFallbackGoesToChat(craft, fallback))
            return;
        if (Noticed.Count >= 128)
            Noticed.Clear();
        if (Noticed.Add($"{craft.RecipeId}|{Stats(craft)}|{fallback.Reason}"))
            Svc.Chat.Print($"[Artisan] {CosmicFallbackChatText(craft, fallback)}");
    }

    internal static bool CosmicFallbackGoesToChat(CraftState craft, Fallback fallback) => fallback.Reason switch
    {
        FallbackReason.None or FallbackReason.NormalQualityShort => false,
        FallbackReason.NotSolvedInTime => !craft.Recipe.MissionChainOf().IsFinal(craft.RecipeId),
        _ => true,
    };

    internal static string CosmicFallbackChatText(CraftState craft, Fallback fallback)
    {
        var why = fallback.Reason switch
        {
            FallbackReason.ConditionPool => "This recipe's conditions include Excellent or Poor.".Loc(),
            FallbackReason.NotSolvedInTime => "Raphael hadn't finished solving for your current stats (??) when the craft started; once solved, it applies from the next one.".Loc(Stats(craft)),
            FallbackReason.SolveFailed => "Raphael couldn't solve it (??).".Loc(fallback.Failure),
            FallbackReason.NotBackloaded => "Raphael's plan still adds quality after progress starts.".Loc(),
            FallbackReason.NormalUnfinished => "Raphael's plan can't finish the craft with every step on Normal.".Loc(),
            _ => "",
        };
        return "?? (Cosmic Exploration expert recipe): falling back from the fixed Raphael plan to the Expert Recipe Solver. ??".Loc(RecipeName(craft), why);
    }
}
