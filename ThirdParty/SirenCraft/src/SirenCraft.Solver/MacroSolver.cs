using System.Diagnostics;
using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>一条宏：从头到尾固定的技能。</summary>
/// <param name="End">全程通常球色时做完的样子</param>
/// <param name="Worst">最高品质和低品质（黑球）出在最坏的位置时的品质</param>
public sealed record MacroPlan(CraftAction[] Actions, CraftState End, int Worst, float Seconds)
{
    public int Wait => Actions.Sum(a => ActionInfo.Of(a).MacroWait);
}

/// <summary>算到哪了，全是实际发生的事。</summary>
/// <param name="Goal">正在试能不能做到的品质</param>
/// <param name="Step">这一轮搜到第几步</param>
/// <param name="Width">这一轮每步留多少个局面</param>
/// <param name="Seen">到现在一共估过多少个局面</param>
/// <param name="Failed">试过、没做到的最低品质；0 是还没有</param>
/// <param name="Best">手上最好的一条</param>
/// <param name="Most">这一轮最多几步</param>
public sealed record MacroProgress(int Round, int Goal, int Step, int Width, long Seen, int Failed, MacroPlan? Best, int Most);

/// <summary>
/// 算宏。宏看不到球色，所以只走必定成功的技能，按通常球色推演，不指望高品质。
/// 普通配方里最高品质之后必出低品质，加工减半；<paramref name="guard"/> 打开时按它出在最坏的位置来算品质，撞上也够。
/// 做法是束搜索：逐步展开，用价值网络排序，留下最有希望的一批；找到后再逐个试着删减。
/// </summary>
public sealed class MacroSolver(Planner planner, CraftSpec spec, CraftState? start = null, bool guard = false)
{
    private readonly CraftState _start = start ?? Simulator.Initial(spec);
    private readonly bool _black = !spec.Expert && spec.ConditionOdds[(int)Condition.Excellent] > 0;
    private long _seen;
    private int _round, _failed, _most;
    /// <summary>找更少的步数时，每个技能都算一样久，排序和取舍就都看步数。</summary>
    private bool _steps;
    private float Cost(CraftAction a) => _steps ? 2.5f : ActionInfo.Of(a).Seconds;
    private MacroPlan? _best;
    private Action<MacroProgress>? _report;
    private long _last;

    /// <summary>到这一步为止最少有多少品质，按现在是通常、最高品质、低品质分开记。</summary>
    private readonly record struct Low(int Normal, int Excellent, int Poor)
    {
        public const int Never = int.MaxValue;
        public int Min => Math.Min(Normal, Math.Min(Excellent, Poor));

        public Low After(CraftSpec s, in CraftState st, CraftAction a)
        {
            if (!Simulator.ChangesCondition(s, a)) return this;
            // 通常之后可能是通常或最高品质，最高品质之后必是低品质，低品质之后必是通常
            var normal = Plus(s, st, a, Condition.Normal, Normal);
            var poor = Plus(s, st, a, Condition.Poor, Poor);
            return new(Math.Min(normal, poor), normal, Plus(s, st, a, Condition.Excellent, Excellent));
        }

        private static int Plus(CraftSpec s, in CraftState st, CraftAction a, Condition c, int quality)
            => quality == Never ? Never : Math.Min(s.MaxQuality, quality + Simulator.QualityGain(s, st with { Condition = c }, a));
    }

    private static readonly CraftAction[] Finishers = [CraftAction.BasicSynthesis, CraftAction.CarefulSynthesis, CraftAction.PrudentSynthesis, CraftAction.Groundwork, CraftAction.IntensiveSynthesis, CraftAction.DelicateSynthesis];

    private readonly record struct Node(CraftState State, Low Low, int Parent, CraftAction Action, float Seconds, float Score);

    /// <summary>在通常球色下必定能用、必定成功的技能。</summary>
    public static bool Certain(CraftSpec s, in CraftState st, CraftAction a)
        => Simulator.Check(s, st, a) == ActionError.None && Simulator.SuccessRate(st, a) >= 1 && a is not (CraftAction.CarefulObservation or CraftAction.MaterialMiracle);

    /// <summary>按宏走一遍；中途用不了就返回 null。</summary>
    public MacroPlan? Run(IReadOnlyList<CraftAction> actions)
    {
        var st = _start;
        var low = new Low(st.Quality, Low.Never, Low.Never);
        var seconds = 0f;
        foreach (var a in actions)
        {
            if (!Certain(spec, st, a)) return null;
            if (_black) low = low.After(spec, st, a);
            st = Simulator.Apply(spec, st, a, true, Condition.Normal);
            seconds += ActionInfo.Of(a).Seconds;
        }
        return new([.. actions], st, _black ? Math.Min(low.Min, st.Quality) : st.Quality, seconds);
    }

    /// <summary>这条宏算多少品质：防黑球时按最坏的算。</summary>
    public int Counts(MacroPlan p) => guard ? p.Worst : p.End.Quality;

    /// <summary>找达到 <paramref name="goal"/> 的宏，找不到返回 null。</summary>
    /// <param name="width">每一步留下多少个局面</param>
    /// <param name="most">最多几步</param>
    /// <param name="floor">给了就要品质最高的：没到 <paramref name="goal"/> 但至少有这么多的也收。不给就只要达标里最快的</param>
    public MacroPlan? Reach(int goal, int width, int most = 60, int? floor = null)
    {
        var richest = floor != null;
        var least = floor ?? goal;
        _round++; _most = most;
        var s = spec.With(goal: goal);
        var track = guard && _black;
        var levels = new List<Node[]> { new[] { new Node(_start, new(_start.Quality, Low.Never, Low.Never), -1, CraftAction.None, 0, 0) } };
        (int Level, int Parent, CraftAction Action, int Quality, float Seconds)? best = null;
        Tell(goal, 0, width, true);
        var next = new List<Node>();
        var seen = new Dictionary<CraftState, int>();
        for (var depth = 0; depth < most; depth++)
        {
            next.Clear(); seen.Clear();
            var level = levels[^1];
            for (var i = 0; i < level.Length; i++)
            {
                // 防黑球时局面里的品质就是最坏的品质
                var st = level[i].State;
                var list = new Planner.Actions();
                var n = Planner.Candidates(s, st, ref list, level[i].Action is CraftAction.HeartAndSoul or CraftAction.QuickInnovation or CraftAction.FinalAppraisal ? level[i].Action : CraftAction.None);
                // 目标没到时候选里没有收尾的技能，这里补上：现在一下就能做完的，先记下来
                if (richest && st.Quality >= least && st.Quality < goal)
                    foreach (var a in Finishers)
                    {
                        if (!Certain(s, st, a) || st.Progress + Simulator.ProgressGain(s, st, a) < s.MaxProgress || st.FinalAppraisal > 0) continue;
                        var quality = Math.Min(s.MaxQuality, track ? level[i].Low.After(s, st, a).Min : st.Quality + Simulator.QualityGain(s, st, a));
                        var time = level[i].Seconds + Cost(a);
                        if (best is not { } b || quality > b.Quality || quality == b.Quality && time < b.Seconds) best = (levels.Count - 1, i, a, quality, time);
                    }
                for (var k = 0; k < n; k++)
                {
                    var a = list[k];
                    if (!Certain(s, st, a)) continue;
                    var seconds = level[i].Seconds + Cost(a);
                    if (!richest && best != null && seconds >= best.Value.Seconds) continue;
                    var to = Simulator.Apply(s, st, a, true, Condition.Normal);
                    var low = level[i].Low;
                    if (track) { low = low.After(s, st, a); to.Quality = low.Min; }
                    if (Simulator.IsFinished(s, to))
                    {
                        if (to.Progress >= s.MaxProgress && to.Quality >= least && (best is not { } b || (richest && to.Quality != b.Quality ? to.Quality > b.Quality : seconds < b.Seconds))) best = (levels.Count - 1, i, a, to.Quality, seconds);
                        continue;
                    }
                    // 步数只有第一步才影响能用什么；同一个局面留用时短的
                    var key = to with { Step = 2 };
                    if (seen.TryGetValue(key, out var at)) { if (next[at].Seconds > seconds) next[at] = next[at] with { Low = low, Parent = i, Action = a, Seconds = seconds, Score = next[at].Score + 0.0008f * (next[at].Seconds - seconds) }; continue; }
                    var e = planner.Value(s, to);
                    _seen++;
                    seen[key] = next.Count;
                    next.Add(new(to, low, i, a, seconds, e.Value - 0.0008f * (seconds + e.Seconds)));
                }
            }
            Tell(goal, depth + 1, width);
            if (next.Count == 0) break;
            next.Sort((a, b) => b.Score.CompareTo(a.Score));
            levels.Add([.. next.Take(width)]);
        }
        if (best is not { } x) return null;
        var path = new List<CraftAction> { x.Action };
        for (var (d, p) = (x.Level, x.Parent); d > 0; d--) { path.Add(levels[d][p].Action); p = levels[d][p].Parent; }
        path.Reverse();
        var plan = Run(path)!;
        return Trim(richest ? Counts(plan) : goal, plan);
    }

    private void Tell(int goal, int step, int width, bool always = false)
    {
        if (_report == null || !always && Stopwatch.GetElapsedTime(_last).TotalMilliseconds < 80) return;
        _last = Stopwatch.GetTimestamp();
        _report(new(_round, goal, step, width, _seen, _failed, _best, _most));
    }

    /// <summary>逐个试着删掉或换成更快的技能，仍然达标就留下。</summary>
    private MacroPlan Trim(int goal, MacroPlan plan)
    {
        var usable = ActionInfo.All.ToArray().Select(a => a.Action).ToArray();
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 0; i < plan.Actions.Length && !changed; i++)
            {
                var less = plan.Actions.Where((_, k) => k != i).ToArray();
                changed = Better(less);
                for (var k = 0; k < usable.Length && !changed; k++)
                {
                    // 换一个、或把相邻两个并成一个
                    if (i < less.Length) { var one = (CraftAction[])less.Clone(); one[i] = usable[k]; changed = Better(one); }
                    if (changed || ActionInfo.Of(usable[k]).Seconds >= ActionInfo.Of(plan.Actions[i]).Seconds) continue;
                    var swap = (CraftAction[])plan.Actions.Clone(); swap[i] = usable[k]; changed = Better(swap);
                }
            }
        }
        return plan;

        bool Better(CraftAction[] x)
        {
            if (x.Sum(a => ActionInfo.Of(a).Seconds) >= plan.Seconds || Run(x) is not { } p || p.End.Progress < spec.MaxProgress || Counts(p) < goal) return false;
            plan = p;
            return true;
        }
    }

    /// <summary>删掉任意一步，再把另一步换成别的技能，品质不低于 <paramref name="least"/> 就算找到。</summary>
    private MacroPlan? Squeeze(MacroPlan plan, int least)
    {
        MacroPlan? best = null;
        _round++; _most = plan.Actions.Length - 1;
        Tell(least, 0, 0, true);
        for (var i = 0; i < plan.Actions.Length; i++)
        {
            var less = plan.Actions.Where((_, k) => k != i).ToArray();
            Try(less);
            for (var j = 0; j < less.Length; j++)
            {
                var old = less[j];
                foreach (ref readonly var a in ActionInfo.All) { less[j] = a.Action; Try(less); }
                less[j] = old;
            }
        }
        return best;

        void Try(CraftAction[] x)
        {
            if (Run(x) is { } p && p.End.Progress >= spec.MaxProgress && Counts(p) >= least && (best == null || Counts(p) > Counts(best))) best = p;
        }
    }

    /// <summary>
    /// 从手上这条往更少的步数找，品质不能比它低（防黑球时比的是保底）。找到一条就以它为准接着找，
    /// 直到放宽四倍也找不到。返回最短的一条；一条更短的都没有就返回 null。
    /// </summary>
    public MacroPlan? Shorten(IReadOnlyList<CraftAction> from, int width = 400, Action<MacroProgress>? progress = null)
    {
        _report = progress;
        if (Run(from) is not { } now || now.End.Progress < spec.MaxProgress) return null;
        var least = Counts(now);
        _best = now;
        // 目标定得略高时网络会走另一种节奏，两种都试
        int[] goals = [.. new[] { least, Math.Min(spec.MaxQuality, least + spec.MaxQuality / 40) }.Distinct()];
        _steps = true;
        // 先在手上这条上小改，改不动了再重新搜
        while (Squeeze(_best, least) is { } small) { _best = small; Tell(Counts(small), small.Actions.Length, 0, true); }
        for (var wide = width; wide <= width * 4;)
        {
            var hit = goals.Select(g => Reach(g, wide, _best.Actions.Length - 1, least)).FirstOrDefault(p => p != null && p.Actions.Length < _best.Actions.Length && Counts(p) >= least);
            if (hit == null) { wide *= 4; continue; }
            _best = hit;
            Tell(Counts(hit), hit.Actions.Length, 0, true);
        }
        return ReferenceEquals(_best, now) ? null : _best;
    }

    /// <summary>
    /// 达到 <paramref name="top"/> 就给最快的；达不到就找品质最高的：先二分出大概的位置，再放宽搜索从那里往上爬。
    /// 每找到更好的都会报出来，中途停下也有得用。
    /// </summary>
    public MacroPlan? Solve(int top, int lowest, int width = 400, int most = 60, Action<MacroProgress>? progress = null)
    {
        _report = progress;
        top = Math.Min(top, spec.MaxQuality);
        if (Reach(top, width, most) is { } hit) return Take(hit);
        _failed = top;
        if (Reach(lowest, width, most) is not { } first) return null;
        Take(first);
        // 估值网络会照着目标安排节奏，目标定高定低走出来的路线不一样，所以换着目标试，每次都留下品质最高的
        var near = Math.Max(10, spec.MaxQuality / 200);
        while (_failed - Counts(_best!) > near)
        {
            var mid = (Counts(_best!) + _failed) / 2;
            if (Reach(mid, width, most, Counts(_best!) + 1) is { } x) Take(x);
            if (Counts(_best!) < mid) _failed = mid;
        }
        // 窄的没找到不等于没有：放宽四倍，从手上这条往上试，成了步子加倍，不成减半
        for (var step = Math.Max(1, spec.MaxQuality / 50); step >= Math.Max(1, spec.MaxQuality / 400) && Counts(_best!) < top;)
        {
            var goal = Math.Min(top, Counts(_best!) + step);
            if (Reach(goal, width * 4, most, Counts(_best!) + 1) is { } x) Take(x);
            if (Counts(_best!) >= goal) step *= 2; else { _failed = Math.Min(_failed, goal); step /= 2; }
        }
        return _best;

        MacroPlan Take(MacroPlan p) { _best = p; Tell(Counts(p), p.Actions.Length, 0, true); return p; }
    }
}
