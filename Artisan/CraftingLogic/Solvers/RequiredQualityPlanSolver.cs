using Skills = Artisan.RawInformation.Character.Skills;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>
/// 照一份 Raphael 後置進展解逐步放：用不了的步驟一律跳過（不看使用者的 SkipMacroStepIfUnable），
/// 儉約還在時的儉約加工／儉約製作照 <see cref="MacroSolver"/> 換成普通加工／模範製作；永遠不放奇蹟之材。
/// 契約：計畫走完還沒做完時交給專家解算器收尾（關掉奇蹟之材的設定複本），並交出一次說明給呼叫端記 log。
/// </summary>
public sealed class RequiredQualityPlanSolver : Solver
{
    private readonly Skills[] _plan;
    private int _next;
    private bool _exhausted;
    private bool _notePending;

    public RequiredQualityPlanSolver(Skills[] plan) => _plan = plan;

    public override Recommendation Solve(CraftState craft, StepState step)
    {
        var action = NextPlanned(craft, step);
        if (action != Skills.None)
            return new(action, $"plan {_next}/{_plan.Length}");

        if (!_exhausted)
        {
            _exhausted = true;
            _notePending = true;
        }
        var cfg = P.Config.ExpertSolverConfig.ShallowCopy();
        cfg.UseMaterialMiracle = false;
        var rec = ExpertSolver.SolveNextStep(ExpertSolver.EffectiveConfig(cfg, craft), craft, step);
        return new(rec.Action, $"plan exhausted, expert: {rec.Comment}");
    }

    /// <summary>計畫裡下一個這一步用得了的動作（會前進指標）；走完回 <see cref="Skills.None"/>。</summary>
    internal Skills NextPlanned(CraftState craft, StepState step)
    {
        while (_next < _plan.Length)
        {
            var action = MacroSolver.PrudentSwapWasteNot(step, _plan[_next++]);
            if (action is not (Skills.None or Skills.MaterialMiracle) && Simulator.CanUseAction(craft, step, action))
                return action;
        }
        return Skills.None;
    }

    public readonly record struct NormalOutcome(bool Done, int Quality, bool Backloaded);

    /// <summary>
    /// 每一步都是通常狀態、動作必成功時照這份計畫走完的結果（跳步規則同 <see cref="Solve"/>，計畫走完就停、不交給專家解算器）。
    /// Backloaded＝進展開始增加之後品質不再增加（大進展提早完工也不會截掉品質）。
    /// </summary>
    public static NormalOutcome EvaluateNormal(CraftState craft, Skills[] plan)
    {
        var solver = new RequiredQualityPlanSolver(plan);
        var cur = Simulator.CreateInitial(craft, craft.InitialQuality) with { Condition = CraftData.Condition.Normal };
        var progressStarted = false;
        var backloaded = true;
        while (Simulator.Status(craft, cur) == Simulator.CraftStatus.InProgress)
        {
            var action = solver.NextPlanned(craft, cur);
            if (action == Skills.None)
                break;
            var (res, next) = Simulator.Execute(craft, cur, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                break;
            if (progressStarted && next.Quality > cur.Quality)
                backloaded = false;
            if (next.Progress > cur.Progress)
                progressStarted = true;
            cur = next with { Condition = CraftData.Condition.Normal };
        }
        return new(cur.Progress >= craft.CraftProgress, cur.Quality, backloaded);
    }

    /// <summary>計畫走完還沒做完的那一次說明；讀走即清，一場最多一次。</summary>
    public string ConsumeNote()
    {
        if (!_notePending)
            return "";
        _notePending = false;
        return $"固定巨集 {_plan.Length} 步放完還沒做完，剩下交給專家解算器收尾（不按奇蹟之材）。";
    }
}
