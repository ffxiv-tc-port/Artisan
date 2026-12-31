using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>候选动作：按它走下去达到目标的大致把握和还要的秒数。</summary>
public readonly record struct Option(CraftAction Action, float Chance, float Seconds);

/// <summary>一步的建议。<paramref name="GoalQuality"/> 是现在冲的品质，把握不够时可能低于最高目标；0 表示只求做完。几档一起权衡时是其中最值得的一档。</summary>
public sealed record Advice(CraftAction Action, int GoalQuality, float Chance, float Seconds, IReadOnlyList<Option> Options);

/// <summary>一次制作的参谋：最高目标把握够大就专心冲，否则各档一起权衡，再搜索下一步。创建后不变，可多线程共用。</summary>
public sealed class Advisor
{
    // 收藏品达到第二、第一档的价值，用于数据里查不到奖励的（宇宙探索等）
    private const float MidWorth = 0.35f, LowWorth = 0.15f;
    // 只求 HQ 的，满品质没戏时改冲这些比例，价值按对应的 HQ 率算；最后至少做完。做坏会赔上材料，所以光是做完就算一半
    private static readonly int[] HqPercents = [95, 90, 85, 80, 75, 70, 60, 45];
    private const float FinishWorth = 0.5f;
    // 宇宙探索的收藏品，满品质和最高档之间再分几档，免得差一点就满时满足于过线
    private static readonly int[] MissionPercents = [95, 90, 85, 80, 75];
    /// <summary>最高目标把握这么大时，不再看低的目标</summary>
    private const float Confident = 0.97f;

    private readonly Planner _planner;
    private readonly (CraftSpec Spec, float Worth)[] _goals;
    private readonly int _depth;
    /// <summary>把各档目标合在一起</summary>
    private readonly CraftSpec? _all;
    /// <summary>复盘用的尺子：有几档就几档一起算，不受 <see cref="_ladderBelow"/> 影响</summary>
    private readonly CraftSpec _ruler;
    private readonly float _ladderBelow;
    /// <summary>最高目标的把握低于它时，各档一起权衡；高于它就专心冲最高目标。定高了会太早求稳：0.8 时最难的几把普通武器少满 1～10 个百分点</summary>
    internal const float LadderBelow = 0.4f;
    /// <summary>限时计分的任务里，把握低于它就各档一起权衡，不死冲满品质</summary>
    private const float TimedLadderBelow = 0.8f;
    /// <summary>限时计分的任务里一秒值多少：平均一百多秒做一件，所以比平时贵得多。0.012 太急，会做坏</summary>
    internal const float TimedPrice = 0.006f;

    /// <param name="top">最想达到的品质</param>
    /// <param name="depth">往后看几层；0 表示默认的 2 层。3 层慢十倍左右，成功率几乎一样</param>
    /// <param name="topOnly">只冲最高目标，不退而求其次</param>
    /// <param name="tuning">用户调过的值；没调过的用默认</param>
    public Advisor(Planner planner, Recipe r, CraftSpec s, int top, int depth = 0, bool topOnly = false, float? ladderBelow = null, Tuning? tuning = null)
    {
        // 用户指定只冲最高目标时，不替他求快
        var timed = r.TimedScore && !topOnly;
        var below = ladderBelow ?? (timed ? TimedLadderBelow : tuning?.SafeBelow == null ? LadderBelow : Knob.SafeBelow.Of(tuning) / 100);
        (_planner, _depth, _ladderBelow) = (planner, depth > 0 ? depth : (int)Knob.Depth.Of(tuning), below);
        if (timed) s = s.With(timePrice: tuning?.TimedPace == null ? TimedPrice : Knob.TimedPace.Of(tuning) / 100);
        else if (tuning?.Pace != null) s = s.With(timePrice: Knob.Pace.Of(tuning) / 100);
        var goals = new List<(int Quality, float Worth)> { (top, 1) };
        if (topOnly) { }
        else if (r.ScoredByQuality)
            goals.AddRange(MissionPercents.Select(p => s.MaxQuality * p / 1000 * 10).Where(q => q > s.Tiers.High).Append(s.Tiers.High).Append(s.Tiers.Mid).Append(s.Tiers.Low).Select(q => (q, s.MissionScore(q) / 1000f)));
        else if (r.RequiredQuality == 0 && r.Collectable) goals.AddRange([(s.Tiers.Mid, r.TierWorth.Mid > 0 ? r.TierWorth.Mid / 100f : MidWorth), (s.Tiers.Low, r.TierWorth.Low > 0 ? r.TierWorth.Low / 100f : LowWorth)]);
        else if (r.RequiredQuality == 0 && r.CanHq)
        {
            goals.AddRange(HqPercents.Select(p => (int)Math.Ceiling(s.MaxQuality * p / 100.0)).Select(q => (q, FinishWorth + (1 - FinishWorth) * CraftFactory.HqPercent(q, s.MaxQuality) / 100f)));
            goals.Add((0, FinishWorth));
        }
        _goals = [.. goals.Where((g, i) => i == 0 || g.Quality < top && (g.Quality > 0 || !r.Collectable)).Select(g => (s.With(goal: g.Quality), g.Worth))];
        _ruler = _goals[0].Spec;
        if (_goals.Length > 1)
        {
            var up = _goals.OrderBy(g => g.Spec.MinimumQuality).ToArray();
            _ruler = s.With(goal: top, ladder: [.. up.Select((g, i) => (g.Spec, g.Worth - (i == 0 ? 0 : up[i - 1].Worth)))]);
            if (below > 0) _all = _ruler;
        }
    }

    private (CraftSpec Goal, float Worth) GoalFor(in CraftState st)
    {
        var (goal, best) = (_goals[0].Spec, 0f);
        foreach (var g in _goals)
        {
            if (_planner.Best(g.Spec, st).Value * g.Worth is var v && v > best) (goal, best) = (g.Spec, v);
            if (best > Confident) break;
        }
        return (goal, best);
    }

    public CraftAction Decide(in CraftState st) => _planner.Search(Target(st), st, _depth).Action;

    private CraftSpec Target(in CraftState st)
        => _goals.Length == 1 ? _goals[0].Spec
            : _all == null ? GoalFor(st).Goal
            : st.Quality < _goals[0].Spec.MinimumQuality && Chance(_planner.Best(_goals[0].Spec, st).Estimate) < _ladderBelow ? _all : _goals[0].Spec;

    /// <summary>三个专家技能还能用几次，每次消耗一张能工巧匠图纸。</summary>
    public static int SpecialistUses(in CraftState st) => st.CarefulObservationLeft + (st.HeartAndSoulReady ? 1 : 0) + st.QuickInnovationLeft;

    /// <summary>图纸不够把专家技能全用上时，比较各种分法，留下最值的那几次。每一步都重新分，所以前面怎么分不影响后面。</summary>
    private CraftState Allot(in CraftState st, int delineations)
    {
        if (SpecialistUses(st) <= delineations) return st;
        var (best, value) = (st, -1f);
        for (var soul = 0; soul <= (st.HeartAndSoulReady ? 1 : 0); soul++)
            for (var quick = 0; quick <= st.QuickInnovationLeft; quick++)
            {
                var careful = Math.Min(st.CarefulObservationLeft, delineations - soul - quick);
                if (careful < 0) continue;
                var x = st with { HeartAndSoulReady = soul > 0, QuickInnovationLeft = (byte)quick, CarefulObservationLeft = (byte)careful };
                if (Worth(x) is var v && v > value) (best, value) = (x, v);
            }
        return best;
    }

    /// <summary>这个局面大致值多少，1 是稳稳达到最高目标</summary>
    public float Worth(in CraftState st) => _all != null ? _planner.Best(_all, st).Value : GoalFor(st).Worth;

    /// <summary>带上把握、用时和其他选择，供界面和别的插件使用。</summary>
    /// <param name="delineations">还有几张能工巧匠图纸</param>
    public Advice Advise(in CraftState state, int options = 3, int delineations = int.MaxValue)
    {
        var st = Allot(state, Math.Max(0, delineations));
        var goal = Target(st);
        var seen = new List<Choice>();
        var best = _planner.Search(goal, st, _depth, seen: seen);
        if (seen.Count == 0 && best.Action != CraftAction.None) seen.Add(best);
        var top = seen.OrderByDescending(c => c.Action == best.Action).ThenByDescending(c => c.Value).Take(options);
        // 各档一起权衡时，价值不是成功率。界面上改说最值得的那一档有多大把握
        if (goal.Ladder != null && best.Action != CraftAction.None)
        {
            goal = GoalFor(st).Goal;
            top = top.Select(c => new Choice(c.Action, _planner.ValueOf(goal, st, c.Action)));
        }
        var list = top.Select(c => new Option(c.Action, Chance(c.Estimate), c.Seconds)).ToArray();
        return list.Length == 0 ? new(best.Action, goal.MinimumQuality, 0, 0, list) : new(best.Action, goal.MinimumQuality, list[0].Chance, list[0].Seconds, list);
    }

    /// <summary>往后看几层</summary>
    public int Depth => _depth;

    /// <summary>分析一个局面供显示：各档把握，和几个候选技能各自往后的变化。比 <see cref="Advise"/> 慢，不要放在出招的路上。</summary>
    public Insight Look(in CraftState state, Advice advice, int delineations = int.MaxValue)
    {
        var st = Allot(state, Math.Max(0, delineations));
        var tiers = new Tier[_goals.Length];
        var up = _goals.OrderBy(g => g.Spec.MinimumQuality).ToArray();
        // 高档达到了低档必然达到；网络各档分开估计，可能差一点，从高往低理顺
        for (var (i, floor) = (up.Length - 1, 0f); i >= 0; i--)
        {
            floor = Math.Max(floor, Chance(_planner.Search(up[i].Spec, st, i == up.Length - 1 ? _depth : 1).Estimate));
            tiers[i] = new(up[i].Spec.MinimumQuality, floor);
        }
        var target = Target(st);
        var lines = new Line[advice.Options.Count];
        for (var i = 0; i < lines.Length; i++) lines[i] = Follow(target, st, advice.Options[i]);
        return new(tiers[^1].Chance, tiers[0].Chance, tiers, lines);
    }

    private Line Follow(CraftSpec target, CraftState st, Option first)
    {
        var path = new List<CraftAction>();
        for (var a = first.Action; a != CraftAction.None && path.Count < 60; a = _planner.Best(target, st, Planner.KeepsCondition(target, a) ? a : CraftAction.None).Action)
        {
            if (Simulator.Check(target, st, a) != ActionError.None) break;
            // 连着观察说明在等好球色，再推下去没有意义
            if (a == CraftAction.Observe && path.Count > 0 && path[^1] == CraftAction.Observe) return new([.. path], first.Chance, first.Seconds, 0, 0, true);
            path.Add(a);
            var next = Condition.Normal;
            if (Simulator.ChangesCondition(target, a))
            {
                // 必定出现的球色照实，其余当作通常
                var p = Simulator.NextConditionOdds(target, st, a);
                for (var c = 0; c < p.Length; c++) if (p[c] >= 1) next = (Condition)c;
            }
            else next = st.Condition;
            st = Simulator.Apply(target, st, a, true, next);
            if (st.Progress >= target.MaxProgress) return new([.. path], first.Chance, first.Seconds, path.Count, st.Quality);
            if (st.Durability <= 0) break;
        }
        return new([.. path], first.Chance, first.Seconds, 0, 0);
    }

    /// <summary>
    /// 用某个技能走下去的期望。<c>Worth</c> 是各档一起算的平均收益（稳稳拿到最高档是 1），<c>Win</c> 是最高档的把握；没有低档可退时两者相同。
    /// 整局都用同一把尺子，所以前后两步可以相减：选得不好丢了多少、运气给了多少。
    /// </summary>
    public (float Worth, float Win, float Seconds) Judge(in CraftState st, CraftAction a)
    {
        var win = _planner.Judge(_goals[0].Spec, st, a, _depth);
        if (_goals.Length == 1) return (Chance(win), Chance(win), win.Seconds);
        var all = _planner.Judge(_ruler, st, a, _depth);
        return (Chance(all), Chance(win), all.Seconds);
    }

    /// <summary>不按 <paramref name="suggested"/> 而按 <paramref name="played"/>，价值大约损失多少。</summary>
    public double Loss(in CraftState st, CraftAction suggested, CraftAction played)
    {
        var target = Target(st);
        if (Simulator.Check(target, st, suggested) != ActionError.None || Simulator.Check(target, st, played) != ActionError.None) return 0;
        return Math.Max(0, Chance(_planner.ValueOf(target, st, suggested)) - Chance(_planner.ValueOf(target, st, played)));
    }

    /// <summary>价值里扣过用时，加回去才接近成功率；赌概率的扣分没有加回，所以略偏保守。</summary>
    private float Chance(Estimate e) => Math.Clamp(e.Value / MathF.Pow(_planner.Net.TimeFactor, e.Seconds / ValueNet.TimeStep), 0, 1);
}
