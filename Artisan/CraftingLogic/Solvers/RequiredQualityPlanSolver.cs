using System;
using Skills = Artisan.RawInformation.Character.Skills;
using Condition = Artisan.CraftingLogic.CraftData.Condition;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>
/// 照一份 Raphael 後置進展解逐步放：用不了的步驟一律跳過（不看使用者的 SkipMacroStepIfUnable），
/// 儉約還在時的儉約加工／儉約製作照 <see cref="MacroSolver"/> 換成普通加工／模範製作；永遠不放奇蹟之材。
/// 契約：計畫走完還沒做完時交給專家解算器收尾（關掉奇蹟之材的設定複本），並交出一次說明給呼叫端記 log。
/// 臨場調整模式（<c>adaptToQuality</c>＞0）：品質還不夠、剩下的計畫全通常也到不了時，高品質先把 <see cref="PullAheadWindow"/> 步內的加工提前，
/// 再依序試插一步 <see cref="Insertable"/>；每次調整交出一行說明。計畫在這個實體自己的複本裡重排，不動呼叫端那份。
/// </summary>
public sealed class RequiredQualityPlanSolver : Solver
{
    internal const int PullAheadWindow = 6;
    private static readonly Skills[] Insertable = [Skills.PreciseTouch, Skills.HastyTouch, Skills.PrudentTouch, Skills.BasicTouch, Skills.TricksOfTrade];

    private Skills[] _plan;
    private readonly int _adaptTo;
    private readonly string _label = "必要品質中間素材";
    private int _next;
    private bool _exhausted;
    private bool _notePending;
    private string _adjustNote = "";

    public RequiredQualityPlanSolver(Skills[] plan) => _plan = plan;

    /// <summary>臨場調整模式：<paramref name="adaptToQuality"/>＝要做到的品質（必要品質）。</summary>
    public RequiredQualityPlanSolver(Skills[] plan, int adaptToQuality)
    {
        _plan = (Skills[])plan.Clone();
        _adaptTo = adaptToQuality;
    }

    /// <summary>同上；<paramref name="label"/> 只換臨場調整說明的開頭（例：連續製作任務成品）。</summary>
    public RequiredQualityPlanSolver(Skills[] plan, int adaptToQuality, string label) : this(plan, adaptToQuality) => _label = label;

    public override Recommendation Solve(CraftState craft, StepState step)
    {
        if (_adaptTo > 0 && Adapt(craft, step) is var (inserted, why) && inserted != Skills.None)
            return new(inserted, why);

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
        var from = _next;
        var action = Peek(craft, step, _plan, ref _next);
        for (var i = from; i < _next - 1; ++i)
            if (_plan[i] == Skills.HeartAndSoul && MacroSolver.HeartAndSoulRedundant(craft, step, _plan[i + 1]) && Simulator.CanUseAction(craft, step, Skills.HeartAndSoul))
                _heartAndSoulSkip = MacroSolver.HeartAndSoulSkipText(step, _plan[i + 1], $"固定巨集第 {i + 1} 步");
        return action;
    }

    private string _heartAndSoulSkip = "";

    private static Skills Peek(CraftState craft, StepState step, Skills[] plan, ref int next)
    {
        while (next < plan.Length)
        {
            var action = MacroSolver.PrudentSwapWasteNot(step, plan[next++]);
            if (action == Skills.HeartAndSoul && next < plan.Length && MacroSolver.HeartAndSoulRedundant(craft, step, plan[next]))
                continue;
            if (action is not (Skills.None or Skills.MaterialMiracle) && Simulator.CanUseAction(craft, step, action))
                return action;
        }
        return Skills.None;
    }

    /// <summary>從 <paramref name="step"/> 起照 plan[next..] 放：這一步用它自己的狀態，之後都當通常、動作必成功；計畫走完就停。</summary>
    private static (bool Done, int Quality) Continue(CraftState craft, StepState step, Skills[] plan, int next)
    {
        var cur = step;
        while (Simulator.Status(craft, cur) == Simulator.CraftStatus.InProgress)
        {
            var action = Peek(craft, cur, plan, ref next);
            if (action == Skills.None)
                break;
            var (res, after) = Simulator.Execute(craft, cur, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                break;
            cur = after with { Condition = Condition.Normal };
        }
        return (cur.Progress >= craft.CraftProgress, cur.Quality);
    }

    private static bool IsTouch(Skills a) => a is Skills.PrudentTouch or Skills.PreciseTouch or Skills.PreparatoryTouch or Skills.AdvancedTouch or Skills.BasicTouch
        or Skills.StandardTouch or Skills.RefinedTouch or Skills.TrainedFinesse or Skills.HastyTouch or Skills.DaringTouch or Skills.ByregotsBlessing;

    // 回傳要插入的動作（None＝照計畫）；高品質提前加工是就地重排計畫，不算插入。
    private (Skills, string) Adapt(CraftState craft, StepState step)
    {
        if (step.Quality >= _adaptTo)
            return (Skills.None, "");
        var baseline = Continue(craft, step, _plan, _next);
        if (baseline.Done && baseline.Quality >= _adaptTo)
            return (Skills.None, "");

        if (step.Condition == Condition.Good)
        {
            var peekAt = _next;
            if (!IsTouch(Peek(craft, step, _plan, ref peekAt)))
            {
                for (var j = _next; j < Math.Min(_plan.Length, _next + 1 + PullAheadWindow); ++j)
                {
                    var moved = MacroSolver.PrudentSwapWasteNot(step, _plan[j]);
                    if (!IsTouch(moved) || !Simulator.CanUseAction(craft, step, moved))
                        continue;
                    var reordered = (Skills[])_plan.Clone();
                    Array.Copy(_plan, _next, reordered, _next + 1, j - _next);
                    reordered[_next] = _plan[j];
                    var r = Continue(craft, step, reordered, _next);
                    if (r.Done && r.Quality >= _adaptTo)
                    {
                        AddNote(craft, step, $"高品質：把固定巨集第 {j + 1} 步的 {moved} 提前到這一步（之後全通常品質 {r.Quality} ≥ {_adaptTo}）");
                        _plan = reordered;
                        return (Skills.None, "");
                    }
                }
            }
        }

        foreach (var candidate in Insertable)
        {
            if (candidate is Skills.PreciseTouch or Skills.TricksOfTrade && step.Condition != Condition.Good)
                continue;
            // 冒進期間遊戲會把倉促換成冒進：模擬與推薦都用遊戲實際放的那招。
            var action = candidate == Skills.HastyTouch && step.ExpedienceLeft > 0 ? Skills.DaringTouch : candidate;
            if (!Simulator.CanUseAction(craft, step, action))
                continue;
            var (res, ok) = Simulator.Execute(craft, step, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                continue;
            var okRest = Continue(craft, ok with { Condition = Condition.Normal }, _plan, _next);
            if (!okRest.Done || (IsTouch(action) ? okRest.Quality < _adaptTo : okRest.Quality < baseline.Quality))
                continue;
            if (Simulator.GetSuccessRate(step, action) < 1)
            {
                var (_, bad) = Simulator.Execute(craft, step, action, 0.99999f, 1);
                if (!Continue(craft, bad with { Condition = Condition.Normal }, _plan, _next).Done)
                    continue;
            }
            AddNote(craft, step, $"{step.Condition} 插入 {action}（成功時之後全通常品質 {okRest.Quality}，不插是 {baseline.Quality}）");
            return (action, $"plan +{action}");
        }
        return (Skills.None, "");
    }

    private void AddNote(CraftState craft, StepState step, string what)
    {
        var line = $"{_label} {craft.RecipeId} 臨場調整（第 {step.Index} 步，品質 {step.Quality}/{_adaptTo}）：{what}。";
        _adjustNote = _adjustNote.Length == 0 ? line : _adjustNote + " " + line;
    }

    /// <summary>上次讀走之後的臨場調整說明；讀走即清。非臨場調整模式恆為空。</summary>
    public string ConsumeAdjustment()
    {
        var s = _adjustNote;
        _adjustNote = "";
        return s;
    }

    /// <summary>上次讀走之後「已是高品質而跳過專心致志」的說明；讀走即清。</summary>
    public string ConsumeHeartAndSoulSkip()
    {
        var s = _heartAndSoulSkip;
        _heartAndSoulSkip = "";
        return s;
    }

    public readonly record struct NormalOutcome(bool Done, int Quality, bool Backloaded);

    /// <summary>
    /// 每一步都是通常狀態、動作必成功時照這份計畫走完的結果（跳步規則同 <see cref="Solve"/>，計畫走完就停、不交給專家解算器）。
    /// Backloaded＝進展開始增加之後品質不再增加（大進展提早完工也不會截掉品質）。
    /// </summary>
    public static NormalOutcome EvaluateNormal(CraftState craft, Skills[] plan)
        => EvaluateNormal(craft, plan, Simulator.CreateInitial(craft, craft.InitialQuality));

    /// <summary>同上，但從 <paramref name="start"/>（例：實機開工那一步）起算，狀態一律當通常。</summary>
    public static NormalOutcome EvaluateNormal(CraftState craft, Skills[] plan, StepState start)
    {
        var solver = new RequiredQualityPlanSolver(plan);
        var cur = start with { Condition = CraftData.Condition.Normal };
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

    /// <summary>
    /// 全通常照放時，任一步加工改成高品質至少多出的品質（逐步比 <see cref="Simulator.CalculateQuality"/>）；沒有加工回 -1。
    /// 全通常差距不超過它＝任何一次高品質打在任何一步加工上都保證做到（臨場調整的閘門）。
    /// </summary>
    public static int MinGoodTouchGain(CraftState craft, Skills[] plan)
    {
        var solver = new RequiredQualityPlanSolver(plan);
        var cur = Simulator.CreateInitial(craft, craft.InitialQuality) with { Condition = CraftData.Condition.Normal };
        var min = -1;
        while (Simulator.Status(craft, cur) == Simulator.CraftStatus.InProgress)
        {
            var action = solver.NextPlanned(craft, cur);
            if (action == Skills.None)
                break;
            var (res, next) = Simulator.Execute(craft, cur, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                break;
            if (next.Quality > cur.Quality)
            {
                var gain = Simulator.CalculateQuality(craft, cur with { Condition = Condition.Good }, action) - Simulator.CalculateQuality(craft, cur, action);
                if (min < 0 || gain < min)
                    min = gain;
            }
            cur = next with { Condition = CraftData.Condition.Normal };
        }
        return min;
    }

    /// <summary>
    /// 不後置進展的計畫照放時，最後一步加品質（含）之前的進展上界：全通常照放的每步進展 ×1.5（大進展），
    /// 當下沒有崇敬的再 ×1.5（長持續可能延長崇敬），堅信沒被製作吃到就過期的，之後第一步製作再 ×2（長持續可能延長它）。
    /// 上界 &lt; 需要進展＝狀態怎麼出都不會在最後一步加品質之前就做完。全通常照放有步驟放不了（跳步）時算不出來，回 -1。
    /// </summary>
    public static int EarlyFinishBound(CraftState craft, Skills[] plan, StepState start)
    {
        var cur = start with { Condition = Condition.Normal };
        var bounds = new System.Collections.Generic.List<double>();
        var lastQuality = -1;
        var muscleMemoryLapsed = false;
        foreach (var planned in plan)
        {
            if (Simulator.Status(craft, cur) != Simulator.CraftStatus.InProgress)
                break;
            var action = MacroSolver.PrudentSwapWasteNot(cur, planned);
            if (action is Skills.None or Skills.MaterialMiracle)
                continue;
            if (!Simulator.CanUseAction(craft, cur, action))
                return -1;
            var (res, next) = Simulator.Execute(craft, cur, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                return -1;
            var gain = next.Progress - cur.Progress;
            var bound = gain * 1.5 * (cur.VenerationLeft > 0 ? 1 : 1.5);
            if (gain > 0 && muscleMemoryLapsed)
            {
                bound *= 2;
                muscleMemoryLapsed = false;
            }
            if (cur.MuscleMemoryLeft > 0 && next.MuscleMemoryLeft == 0 && gain == 0)
                muscleMemoryLapsed = true;
            if (next.Quality > cur.Quality)
                lastQuality = bounds.Count;
            bounds.Add(bound);
            cur = next with { Condition = Condition.Normal };
        }
        var sum = 0.0;
        for (var i = 0; i <= lastQuality; ++i)
            sum += bounds[i];
        return (int)Math.Ceiling(sum);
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
