using System.Diagnostics;
using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>一套属性下的制作。</summary>
/// <param name="Real">抽球色用的，和求解用的可以不同</param>
/// <param name="Quick">只看一层的求解器：快十几倍，成功率低一点，用来粗找</param>
public sealed record StatTrial(CraftSpec Spec, CraftSpec Real, Advisor Advisor, Advisor Quick, CraftState Start, int Goal);

/// <summary><see cref="All"/> 是三项按同样的比例一起加，相当于整体换更好的装备</summary>
public enum StatKind { Craftsmanship, Control, CP, All }

/// <summary>加属性的结论。</summary>
/// <param name="To">加到多少就够；不够时是试过的最高值</param>
/// <param name="Rate">在 <paramref name="To"/> 时实打的达标率</param>
public sealed record StatNeed(StatKind Kind, Stats From, Stats To, bool Enough, double Rate, int Games);

/// <summary>换一套食药的结论。</summary>
public sealed record FoodNeed(Consumable? Food, Consumable? Potion, Stats Total, bool Enough, double Rate, int Games);

/// <summary>算到哪了：正在试的属性，这一档打了几局、达标几局，一共打了几局。<paramref name="Sure"/> 表示在用正式的求解器确认。</summary>
public readonly record struct StatNews(Stats Trying, bool Sure, int Games, int Reached, long All);

/// <summary>
/// 反推还差多少属性，按真实球色一局局打。正式的求解器一局要几十到上百毫秒；只看一层的快几十倍，成功率差不多或低几个点，很少更高。
/// 所以快的都能稳稳达标就算够；差得远就算不够；只有卡在中间、又花不了几秒时，才让正式的来定。给出的属性因此略偏保守。
/// 属性除以系数后取整，跨过整数门槛才有变化，所以只试这些门槛。
/// </summary>
/// <param name="build">按总属性建立制作；开不了工返回 null</param>
/// <param name="want">要的达标率</param>
public sealed class StatFinder(Func<Stats, StatTrial?> build, double want, Action<StatNews>? progress = null)
{
    /// <summary>每批几局，正式的一局慢得多，分得细一点</summary>
    private const int Batch = 25, SureBatch = 10;
    /// <summary>快的最少打几局；报不够的达标率时至少几局；找位置时打几局；证明够用时快的最多打几局；正式的最多打几局。看出够或不够就提前停</summary>
    private const int Least = 100, Shown = 300, Rough = 200, Proof = 1200, Confirm = 300;
    /// <summary>快的求解器最多低这么多。比要的低出这些还多，就不用正式的来看了</summary>
    private const double Gap = 0.08;
    /// <summary>单加一项最多加这么多，再多装备配不出来；三项一起可以多一些</summary>
    private const double MostOne = 0.15, MostAll = 0.3, AllStep = 0.005;
    /// <summary>找到的位置证明不了时，往上再试几次</summary>
    private const int Retries = 5;
    /// <summary>已经有够用的答案后，最多再花几秒让正式的往下试，看能不能少加一点</summary>
    private const double Spare = 4;
    /// <summary>快的分不清时，等正式的几秒；估计等不到结论就按快的算</summary>
    private const double Patience = 4;

    /// <summary>
    /// 边打边判断：是“比要的好一截”还是“差一截”，证据够了就停（误判约 5%）。
    /// 轮到正式的来定时，快的打过的局也算一部分证据，最多算这么多：它说不够时，正式的得更稳才算够，免得试的次数多了靠运气过关。
    /// </summary>
    private const double Sure = 2.94, Trust = 1.5;

    private readonly record struct Key(int Progress, int Quality, int Cp);
    private readonly Dictionary<Key, (int Games, int Reached)> _quick = [], _sure = [];
    private long _all;

    /// <summary>这套属性实打的达标率；开不了工时局数是 0。</summary>
    public (double Rate, int Games) Measure(Stats s)
    {
        if (build(s) is null) return (0, 0);
        if (Proved(s)) return Quick(s, Proof);
        // 不够的话要报出是多少，多打几局才不会忽高忽低
        return (Quick(s, Proof).Rate < want - Gap ? null : Formal(s, Patience)) ?? Quick(s, Shown, Shown);
    }

    /// <summary>加到多少够。<paramref name="from"/> 本身应当不够。</summary>
    public StatNeed Find(StatKind kind, Stats from)
    {
        var steps = Steps(kind, from);
        if (steps.Count == 0) return new(kind, from, from, false, 0, 0);
        // 从猜的位置往两边迈，步子越来越大，直到一头够一头不够，再对半找。low 不够，high 够
        int low = -1, high = steps.Count, at = Guess(steps);
        for (var jump = 1; high - low > 1; jump *= 2)
        {
            if (Quick(steps[at], Rough).Rate >= want) high = at; else low = at;
            at = low >= 0 && high < steps.Count ? (low + high) / 2 : high < steps.Count ? Math.Max(low + 1, high - jump) : Math.Min(high - 1, low + jump);
        }
        StatNeed Answer(int i, bool enough, (double Rate, int Games) m) => new(kind, from, steps[i], enough, m.Rate, m.Games);
        StatNeed? found = null;
        var (best, near) = (high, high);
        for (var i = 0; i < Retries && best < steps.Count; best += 1 << i++)
            if (Proved(steps[best])) { found = Answer(best, true, Quick(steps[best], Proof)); break; }
        if (found == null)
        {
            best = steps.Count - 1;
            var top = Measure(steps[best]);
            found = Answer(best, top.Rate >= want, top);
            if (!found.Enough) return found;
        }
        // 快的偏低，真正的门槛可能在下面一点；正式的打得快就再找找
        var clock = Stopwatch.StartNew();
        for (low = -1; best - low > 1; near = -1)
        {
            var mid = near > low && near < best ? near : (low + best) / 2;
            if (Quick(steps[mid], Rough).Rate < want - Gap) { low = mid; continue; }
            if (Formal(steps[mid], Spare - clock.Elapsed.TotalSeconds) is not { } m) break;
            if (m.Rate >= want) (best, found) = (mid, Answer(mid, true, m)); else low = mid;
        }
        return found;
    }

    /// <summary>
    /// 换食药够不够。先试只换一样的，再试两样都换；找到两种够的就停。都不够时只返回最好的一种。
    /// </summary>
    /// <param name="panel">不吃食药的面板</param>
    public IReadOnlyList<FoodNeed> Foods(IReadOnlyList<Consumable> all, Stats panel, Consumable? food, Consumable? potion)
    {
        const int each = 4, enough = 2;
        var now = Total(panel, food, potion);
        var options = new List<(Consumable? Food, Consumable? Potion, Stats Total, bool One, float Win)>();
        foreach (var f in all.Where(c => !c.IsPotion).Prepend(null))
            foreach (var p in all.Where(c => c.IsPotion).Prepend(null))
            {
                var t = Total(panel, f, p);
                if (t.Craftsmanship <= now.Craftsmanship && t.Control <= now.Control && t.CP <= now.CP) continue;
                options.Add((f, p, t, Same(f, food) || Same(p, potion), 0));
            }
        // 有别的三项都不比它低的，就不用看它
        static bool Covers(Stats a, Stats b) => a != b && a.Craftsmanship >= b.Craftsmanship && a.Control >= b.Control && a.CP >= b.CP;
        var best = options.Where(a => !options.Any(b => b.One == a.One && Covers(b.Total, a.Total))).DistinctBy(a => (a.One, a.Total)).Select(a => a with { Win = Win(a.Total) }).ToArray();
        var found = new List<FoodNeed>();
        FoodNeed? closest = null;
        foreach (var one in new[] { true, false })
        {
            var tried = 0;
            foreach (var o in best.Where(o => o.One == one).OrderByDescending(o => o.Win).Take(each).OrderByDescending(o => Quick(o.Total, Rough).Rate).ToArray())
            {
                // 快的就能证明够用的不限；要正式的来定的，每一轮只看最好的两套
                if (tried >= 2 && !Proved(o.Total)) continue;
                tried++;
                var (rate, games) = Measure(o.Total);
                var need = new FoodNeed(o.Food, o.Potion, o.Total, rate >= want, rate, games);
                if (need.Enough) { found.Add(need); if (found.Count >= enough) return found; }
                // 三项都不低于它的一定不差，局数少时别被运气骗了
                else if (closest == null || Covers(need.Total, closest.Total) || need.Rate > closest.Rate && !Covers(closest.Total, need.Total)) closest = need;
            }
            if (found.Count > 0) return found;
        }
        return closest == null ? [] : [closest];
    }

    public static Stats Total(Stats panel, Consumable? food, Consumable? potion) => panel + Crafter.Bonus(food, panel) + Crafter.Bonus(potion, panel);
    private static bool Same(Consumable? a, Consumable? b) => (a?.Item, a?.Hq) == (b?.Item, b?.Hq);

    private static IEnumerable<Stats> Up(StatKind kind, Stats s)
    {
        static IEnumerable<int> To(int now) => Enumerable.Range(now + 1, (int)Math.Ceiling(now * MostOne));
        static int More(int now, double by) => (int)Math.Round(now * (1 + by));
        return kind switch
        {
            StatKind.Craftsmanship => To(s.Craftsmanship).Select(v => s with { Craftsmanship = v }),
            StatKind.Control => To(s.Control).Select(v => s with { Control = v }),
            StatKind.CP => To(s.CP).Select(v => s with { CP = v }),
            _ => Enumerable.Range(1, (int)Math.Round(MostAll / AllStep)).Select(i => new Stats(More(s.Craftsmanship, i * AllStep), More(s.Control, i * AllStep), More(s.CP, i * AllStep))),
        };
    }

    /// <summary>往上每一套让数值有变化的属性。</summary>
    private List<Stats> Steps(StatKind kind, Stats from)
    {
        var list = new List<Stats>();
        Key? last = build(from) is { } t ? KeyOf(t) : null;
        foreach (var s in Up(kind, from))
        {
            if (build(s) is not { } x || KeyOf(x) is var k && k == last) continue;
            last = k;
            list.Add(s);
        }
        return list;
    }

    /// <summary>网络觉得够的第一档；都觉得不够就从最高档试起。</summary>
    private int Guess(List<Stats> steps)
    {
        int low = -1, high = steps.Count - 1;
        while (high - low > 1) { var mid = (low + high) / 2; if (Win(steps[mid]) >= want) high = mid; else low = mid; }
        return high;
    }

    private float Win(Stats s)
    {
        if (build(s) is not { } t) return 0;
        var a = t.Quick.Decide(t.Start);
        return a == CraftAction.None ? 0 : t.Quick.Judge(t.Start, a).Win;
    }

    private static Key KeyOf(StatTrial t) => new(t.Spec.BaseProgress, t.Spec.BaseQuality, t.Spec.MaxCP);

    /// <summary>快的求解器能不能证明够用</summary>
    private bool Proved(Stats s) => Quick(s, Proof) is var (rate, games) && games > 0 && (Evidence(games, rate * games) >= Sure || games >= Proof && rate >= want);

    /// <summary>快的求解器的达标率。接着上次的往下打，最多打到 <paramref name="most"/> 局。</summary>
    private (double Rate, int Games) Quick(Stats s, int most, int least = Least)
    {
        if (build(s) is not { } t) return (0, 0);
        var key = KeyOf(t);
        var (games, reached) = _quick.GetValueOrDefault(key);
        while (games < most && (games < least || Math.Abs(Evidence(games, reached)) < Sure))
        {
            for (var i = 0; i < Batch; i++, games++, _all++) if (One(t, t.Quick, games)) reached++;
            progress?.Invoke(new(s, most > Rough, games, reached, _all));
        }
        _quick[key] = (games, reached);
        return ((double)reached / games, games);
    }

    /// <summary>正式求解器的达标率，换一批球色。估计 <paramref name="seconds"/> 秒内打不出结论时返回 null。</summary>
    private (double Rate, int Games)? Formal(Stats s, double seconds)
    {
        var t = build(s)!;
        var key = KeyOf(t);
        if (!_sure.TryGetValue(key, out var hit))
        {
            var clock = Stopwatch.StartNew();
            int games = 0, reached = 0;
            var quick = _quick.GetValueOrDefault(key);
            var head = Math.Clamp(Evidence(quick.Games, quick.Reached), -Trust, Trust);
            // 全达标时至少要打这么多局
            var least = (Sure - head) / Evidence(1, 1);
            while (games < Confirm)
            {
                for (var i = 0; i < SureBatch; i++, games++, _all++) if (One(t, t.Advisor, 1_000_000 + games)) reached++;
                progress?.Invoke(new(s, true, games, reached, _all));
                // 剩下的全达标也够不着，就不用打完
                var most = reached + Confirm - games;
                if (Math.Abs(head + Evidence(games, reached)) >= Sure || most < want * Confirm && head + Evidence(Confirm, most) < Sure) break;
                if (clock.Elapsed.TotalSeconds / games * Math.Max(least, games + SureBatch) > seconds) return null;
            }
            _sure[key] = hit = (games, reached);
        }
        return ((double)hit.Reached / hit.Games, hit.Games);
    }

    /// <summary>这些局有多像达标率够，正的是够，负的是不够。拿“失败少四成到一半”和“失败多六成到一倍”两种情况比。</summary>
    private double Evidence(int games, double reached)
    {
        double miss = 1 - want, good = miss / 1.6, bad = Math.Max(miss * 1.6, miss + 0.015);
        return reached * Math.Log((1 - good) / (1 - bad)) + (games - reached) * Math.Log(good / bad);
    }

    private static bool One(StatTrial t, Advisor advisor, int seed)
    {
        // 每一档都用同一批随机数，差别才是属性带来的。种子不能按 Rng 内部的步长隔开，那样各局只是同一串数错开一位
        var rng = new Rng((ulong)seed + 20261230);
        var st = t.Start;
        for (var k = 0; k < 150 && !Simulator.IsFinished(t.Real, st); k++)
        {
            var a = advisor.Decide(st);
            if (a == CraftAction.None) break;
            st = Simulator.Step(t.Real, st, a, ref rng);
        }
        return Simulator.Outcome(t.Real, st) == CraftOutcome.Completed && st.Quality >= t.Goal;
    }
}
