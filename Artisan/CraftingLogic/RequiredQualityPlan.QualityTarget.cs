using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using System;

namespace Artisan.CraftingLogic;

/// <summary>
/// 宇宙連續製作任務成品的臨時品質目標（<see cref="TemporaryQualityTarget"/>，由 ICE 依目前評價算好送來）。
/// 契約：計分公式不在 Artisan；這裡只把「品質 ≥ N%」換成這一件的做法。只在框架執行緒呼叫。
/// 最高品質巨集沿用中間素材那套求解（同一組求解旗標、同一個 Entries，鍵含配方 id 不會撞）。
/// </summary>
internal static partial class RequiredQualityPlan
{
    private const string FinalLabel = "連續製作任務成品";

    // 中間素材（或成品自己）開工前：同任務的成品有目標就先在背景求巨集，不等；求不完開工時改走專家解算器＋目標。
    private static void PrefetchFinalForTarget(uint recipeId)
    {
        try
        {
            if (!P.Config.ExpertSolverConfig.MissionFinalQualityTarget || recipeId == 0 || LuminaSheets.RecipeSheet == null
                || !LuminaSheets.RecipeSheet.TryGetValue(recipeId, out var recipe))
                return;
            var finalId = recipe.MissionChainOf().FinalRecipe;
            var percent = finalId == 0 ? 0 : TemporaryQualityTarget.Get(finalId);
            if (percent == 0 || !LuminaSheets.RecipeSheet.TryGetValue(finalId, out var final))
                return;
            var job = (Job)((uint)Job.CRP + final.CraftType.RowId);
            if (CharacterInfo.JobID != job)
                return;
            var craft = Crafting.BuildCraftStateForRecipe(CharacterStats.GetCurrentStats(), job, final);
            craft.InitialQuality = Simulator.GetStartingQuality(final, false, craft.StatLevel);
            if (!PoolSupported(craft) || !UsesExpertSolver(craft))
                return;
            var key = Key(craft);
            if (Entries.ContainsKey(key))
                return;
            Start(craft, key);
            Svc.Log.Information($"[ExpertSolver] {FinalLabel} {finalId} 有品質目標 ≥{percent}%：先在背景用目前的能力值 {Stats(craft)} 求 Raphael 後置進展最高品質巨集（不等，開工前沒求完就改走專家解算器＋目標）。");
        }
        catch (Exception e)
        {
            // 預先求解失敗只少一條路（開工時退回專家解算器＋目標），不能擋開工。
            Svc.Log.Warning($"[ExpertSolver] {FinalLabel}預先求解巨集失敗：{e.Message}");
        }
    }

    /// <summary>
    /// 實機開工那一刻（不含試作），已決定用專家解算器、<see cref="TryCreate"/> 回 null 之後呼叫：
    /// 這道成品有臨時品質目標就回傳改用的解算器，null＝照舊。<paramref name="note"/> 非空＝呼叫端記 Information；
    /// <paramref name="percent"/>＝收到的目標（%），0＝沒有。
    /// 巨集全通常就到目標 ⇒ 照巨集放並臨場調整（req＝目標）；否則 ⇒ <see cref="QualityTargetExpertSolver"/>。
    /// </summary>
    internal static Solver? TryCreateForQualityTarget(CraftState craft, StepState initialStep, out string note, out int percent)
    {
        note = "";
        percent = TemporaryQualityTarget.Get(craft.RecipeId);
        if (percent == 0)
            return null;
        var head = $"{FinalLabel} {craft.RecipeId} 收到品質目標 ≥{percent}%";
        if (!P.Config.ExpertSolverConfig.MissionFinalQualityTarget)
        {
            note = head + "，設定關閉，照舊追滿品質。";
            return null;
        }
        if (!craft.Recipe.MissionChainOf().IsFinal(craft.RecipeId))
        {
            note = head + "，但這道不是連續製作任務的成品，照舊。";
            return null;
        }
        if (initialStep.MaterialMiracleCharges > 0)
        {
            note = head + $"，但奇蹟之材還有 {initialStep.MaterialMiracleCharges} 次，照舊追滿品質。";
            return null;
        }
        var target = TemporaryQualityTarget.Points(craft.QualityCeiling, percent);
        if (target <= 0 || target >= craft.QualityCeiling)
        {
            note = head + $"（{target}／{craft.QualityCeiling}），等於追滿品質，照舊。";
            return null;
        }
        head += $"（{target}／{craft.QualityCeiling}，能力值 {Stats(craft)}）";

        string why;
        var key = Key(craft);
        if (!PoolSupported(craft))
            why = $"配方狀態池有最高品質或低品質（{craft.ConditionFlags}），不用固定巨集";
        else if (!Entries.TryGetValue(key, out var entry))
        {
            Start(craft, key);
            why = "開工前沒有這組能力值的最高品質巨集（已送出求解，下一件起可用）";
        }
        else if (entry.State == State.Pending)
            why = "最高品質巨集開工前沒求完";
        else if (entry.State == State.Failed)
            why = $"最高品質巨集求不出來（{entry.Failure}）";
        else
        {
            var outcome = RequiredQualityPlanSolver.EvaluateNormal(craft, entry.Steps);
            if (outcome.Backloaded && outcome.Done && outcome.Quality >= target)
            {
                note = head + $"：照 Raphael 後置進展最高品質巨集（{entry.Steps.Length} 步，全通常 {outcome.Quality} ≥ {target}），品質不夠時遇高品質臨場調整。";
                return new RequiredQualityPlanSolver(entry.Steps, target, FinalLabel);
            }
            why = !outcome.Backloaded ? "最高品質巨集不是後置進展"
                : !outcome.Done ? "最高品質巨集全通常做不完"
                : $"最高品質巨集全通常 {outcome.Quality} < {target}";
        }
        note = head + $"：{why}，改用專家解算器，這一件只追到 {target}（不追滿品質）。";
        return new QualityTargetExpertSolver(target);
    }

    /// <summary>有臨時品質目標、但這場不是專家解算器時給呼叫端記一行（照舊，不套用）；沒有目標回空字串。</summary>
    internal static string DescribeIgnoredQualityTarget(CraftState craft, string solverName)
        => TemporaryQualityTarget.Get(craft.RecipeId) is var percent and > 0
            ? $"{FinalLabel} {craft.RecipeId} 收到品質目標 ≥{percent}%，但這場用的是「{solverName}」不是專家解算器，照舊。"
            : "";
}
