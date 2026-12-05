using Artisan.CraftingLogic.Solvers;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;

namespace Artisan.CraftingLogic;

/// <summary>
/// 收尾改精密製作：解算器這一步要放只加進展的製作、而且這一下就把進展做滿時，
/// 若精密製作也做得滿、CP 夠、品質還沒到上限，改放精密製作（一樣收尾，多一段品質）。
/// 契約：只換「放完製作就結束」的那一下 ⇒ 之前每一步不變、做不做得完不變（急速製作換成必成功的精密製作只會更好），品質只多不少。
/// 契約：只在解算器外面套（<see cref="Solver.SolveForCraft"/>）；解算器內部的前瞻模擬與閘門照舊呼叫 <see cref="Solver.Solve"/>，不改它們的取捨。
/// 刻意不套：只做進展解算器（清單簡易製作列走它，要的就是只做進展）、一般配方把「最高品質%」設成 0（使用者表明不要品質）。
/// </summary>
public static class DelicateFinisher
{
    public static Solver.Recommendation Apply(Solver solver, CraftState craft, StepState step, Solver.Recommendation rec)
        => P.Config.DelicateSynthesisFinisher && !Excluded(solver) && ShouldSwap(craft, step, rec.Action)
            ? new(Skills.DelicateSynthesis, $"finish with delicate synthesis instead of {rec.Action}")
            : rec;

    public static bool ShouldSwap(CraftState craft, StepState step, Skills action)
        => IsProgressOnlySynth(action)
        && Simulator.Status(craft, step) == Simulator.CraftStatus.InProgress
        && QualityWanted(craft) && step.Quality < craft.QualityCeiling
        && Simulator.CanUseAction(craft, step, action) && Simulator.WillFinishCraft(craft, step, action)
        && Simulator.CanUseAction(craft, step, Skills.DelicateSynthesis) && Simulator.WillFinishCraft(craft, step, Skills.DelicateSynthesis)
        && Simulator.CalculateQuality(craft, step, Skills.DelicateSynthesis) > 0;

    public static bool IsProgressOnlySynth(Skills action) => action is Skills.BasicSynthesis or Skills.CarefulSynthesis or Skills.RapidSynthesis
        or Skills.IntensiveSynthesis or Skills.PrudentSynthesis or Skills.Groundwork or Skills.MuscleMemory;

    private static bool QualityWanted(CraftState craft)
        => craft.QualityCeiling > 0 && (craft.CraftExpert || craft.CraftCollectible || craft.CraftRequiredQuality > 0 || craft.CraftHQ && P.Config.MaxPercentage > 0);

    private static bool Excluded(Solver solver) => solver switch
    {
        ProgressOnlySolver => true,
        MaterialMiracleSolver m => Excluded(m.Inner),
        OpportunisticSolver o => Excluded(o.Inner),
        _ => false,
    };

    /// <summary>實機記 log 用的一行說明（Information：要使用者回報的診斷）。</summary>
    public static string Describe(CraftState craft, StepState step, Skills original)
    {
        var gain = Simulator.CalculateQuality(craft, step, Skills.DelicateSynthesis);
        return $"[收尾精密製作] 配方 {craft.RecipeId} 第 {step.Index} 步：原本{original.NameOfAction()}收尾，改放{Skills.DelicateSynthesis.NameOfAction()}" +
               $"（品質 {step.Quality}→{step.Quality + gain}／{craft.QualityCeiling}，CP {step.RemainingCP}，耐久 {step.Durability}，狀態 {step.Condition}）";
    }
}
