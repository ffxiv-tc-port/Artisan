using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>正在做的宇宙探索任务和已经得到的评价分。</summary>
public readonly record struct MissionProgress(int Id, int Score);

/// <summary>
/// 任务技能的次数整个任务共用，这一件用多了后面就没得用。开工时算出后面还要做哪些，比较各种分法，决定给后面留几次。
/// </summary>
/// <param name="Number">正在做第几件成品</param>
/// <param name="Total">一共要做几件成品</param>
/// <param name="Reserved">留给后面的次数</param>
/// <param name="Score">这一件开工前已经得到的评价分，读不到为 null</param>
public sealed record MissionPlan(Mission Mission, int Number, int Total, int Reserved, int? Score = null)
{
    /// <summary>一件的满分：收藏品 1000，出 HQ 的 800。都和实际得分核对过</summary>
    private static int Full(Recipe r) => r.ScoredByQuality ? 1000 : 800;
    /// <summary>几种分法的把握相差不到这么多时算一样，平均分</summary>
    private const double Same = 0.003;

    /// <summary>后面还要做的配方，不含正在做的这件；件数不固定、猜不出的任务返回 null。</summary>
    public static (int Number, int Total, List<int> Later)? Ahead(GameData data, Mission m, int recipe, int score)
    {
        var at = Array.FindIndex(m.Crafts, c => c.Recipe == recipe);
        if (at < 0) return null;
        var last = Array.FindLastIndex(m.Crafts, c => c.Need > 0) is >= 0 and var i ? i : m.Crafts.Length - 1;
        if (!data.Recipes.TryGetValue(m.Crafts[last].Recipe, out var final)) return null;
        var total = m.Crafts[last].Need > 0 ? m.Crafts[last].Need : (m.Gold + Full(final) - 1) / Full(final);
        if (total == 0) return null;
        // 半成品也有分：金星线是全部做满的总分，减去成品的满分就是半成品的
        var early = last > 0 ? Math.Max(0, m.Gold / total - Full(final)) : 0;
        var set = Full(final) + early;
        var made = score <= early * total ? 0 : Math.Clamp((score - (at == last ? early : 0) + set - 1) / set, 0, total - 1);
        var finals = total - made - (at == last ? 1 : 0);
        var later = Enumerable.Repeat(m.Crafts[last].Recipe, finals).ToList();
        for (var k = 0; k < last; k++) later.AddRange(Enumerable.Repeat(m.Crafts[k].Recipe, Math.Max(0, at != last && k <= at ? finals - 1 : finals)));
        return (made + 1, total, later);
    }

    /// <param name="now">这一件刚开始的状态，次数是任务剩下的全部</param>
    public static MissionPlan? Make(SolveService service, SolveRequest who, Recipe r, Advisor advisor, in CraftState now, MissionProgress? progress)
    {
        if (!service.Data.Missions.TryGetValue(progress is { Id: > 0 } p ? p.Id : r.Mission, out var m)) return null;
        if (Ahead(service.Data, m, r.Id, progress?.Score ?? 0) is not { } ahead) return null;
        int charges = Math.Max(now.SteadyHandLeft, now.MaterialMiracleLeft);
        var reserved = 0;
        if (charges > 0 && ahead.Later.Count > 0)
        {
            // rest[n]：后面几件一共有 n 次可用时，全都达标的把握（取对数）
            var rest = new double[charges + 1];
            foreach (var group in ahead.Later.GroupBy(x => x))
            {
                var (_, spec, judge) = service.Prepare(who with { Recipe = group.Key });
                var worth = Worths(judge, Simulator.Initial(spec), charges);
                foreach (var _ in group)
                    rest = [.. Enumerable.Range(0, charges + 1).Select(n => Enumerable.Range(0, n + 1).Max(k => worth[k] + rest[n - k]))];
            }
            var mine = Worths(advisor, now, charges);
            var all = Enumerable.Range(0, charges + 1).Select(k => mine[k] + rest[charges - k]).ToArray();
            var fair = (charges + ahead.Later.Count) / (ahead.Later.Count + 1);
            var use = Enumerable.Range(0, charges + 1).Where(k => all[k] >= all.Max() - Same).MinBy(k => Math.Abs(k - fair));
            reserved = charges - use;
        }
        return new(m, ahead.Number, ahead.Total, reserved, progress?.Score);
    }

    private static double[] Worths(Advisor advisor, CraftState st, int charges)
        => [.. Enumerable.Range(0, charges + 1).Select(k => Math.Log(Math.Max(0.001, advisor.Worth(Cap(st, k)))))];

    private static CraftState Cap(in CraftState st, int most)
        => st with { SteadyHandLeft = (byte)Math.Min(most, (int)st.SteadyHandLeft), MaterialMiracleLeft = (byte)Math.Min(most, (int)st.MaterialMiracleLeft) };

    /// <summary>扣掉留给后面的，这一件还能用几次。</summary>
    public CraftState Own(in CraftState st) => Cap(st, Math.Max(0, Math.Max(st.SteadyHandLeft, st.MaterialMiracleLeft) - Reserved));
}
