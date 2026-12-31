using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>
/// 把"动作之后、球色揭晓之前"的状态变成价值网络的输入。
/// 进展和品质换算成"还差多少倍基础值"，所以换装备只是换输入，不用重新训练。
/// 连续量用折线插值：落在两个刻度之间时，两个刻度各占一部分权重。
/// </summary>
public static class Encoder
{
    /// <summary>一个状态最多激活的输入个数</summary>
    public const int MaxActive = 128;

    private sealed class Scale
    {
        private readonly float[] _knots, _inverse;
        private readonly byte[] _bucket;
        private readonly float _perUnit;
        public readonly int Offset;
        public int Count => _knots.Length;

        public Scale(ref int offset, float perUnit, params (float To, float Step)[] segments)
        {
            var k = new List<float> { 0 };
            foreach (var (to, step) in segments)
                while (k[^1] + step <= to + 1e-4f) k.Add(k[^1] + step);
            _knots = [.. k];
            _inverse = [.. k.Zip(k.Skip(1), (a, b) => 1 / (b - a))];
            _perUnit = perUnit;
            // 每个小格至多跨一个刻度（刻度间距都是格宽的整数倍），直接查到所在区间
            _bucket = [.. Enumerable.Range(0, (int)Math.Round(k[^1] * perUnit)).Select(i => (byte)(k.FindLastIndex(x => x <= (i + 0.001f) / perUnit)))];
            Offset = offset;
            offset += k.Count;
        }

        public void Add(float x, Span<int> index, Span<float> weight, ref int n)
        {
            var b = (int)(x * _perUnit);
            if (b >= _bucket.Length) { index[n] = Offset + _knots.Length - 1; weight[n++] = 1; return; }
            int i = _bucket[b];
            var f = (x - _knots[i]) * _inverse[i];
            index[n] = Offset + i; weight[n++] = 1 - f;
            index[n] = Offset + i + 1; weight[n++] = f;
        }
    }

    private static readonly Scale Quality, Progress, Durability, CP, Miracle, MaxDurability;
    private static readonly int InnerQuiet, StridesInnovation, WasteNot, Manipulation, Veneration, MuscleMemory, FinalAppraisal, Expedience, Perfection, Combos,
        NextSturdy, NextGood, NextPoor, NextNormal, Observations, Heart, Quick, Finishers, MiracleLeft, SteadyLeft, SteadyHand, Odds, StrongGood, Unlocks, Bans;
    /// <summary>技能解锁或效率提高的等级，取自技能表；人物等级每过一个就多点亮一格。</summary>
    private static readonly int[] UnlockLevels = [.. ActionInfo.All.ToArray().Select(a => (int)a.Level).Concat([31, 63, 82, 86, 94]).Where(l => l > 1).Distinct().Order()];
    /// <summary>这一级学会的技能全都设成了不用：当作还没学会，网络才不会指望它们。</summary>
    private static bool Gone(CraftSpec s, int level)
    {
        var any = false;
        foreach (ref readonly var a in ActionInfo.All)
            if (a.Level == level) { if (!s.IsBanned(a.Action)) return false; any = true; }
        return any;
    }
    private static readonly int ManipulationLevel = ActionInfo.Of(CraftAction.Manipulation).Level;
    private const int MaxCharges = 4;
    private const float OddsScale = 4;
    public static readonly int Size;
    /// <summary>每块输入的名字、起点、长度，随网络一起存。以后加技能或球色，旧网络按名字对上号就能接着练；已有的块只能在末尾加长。</summary>
    public static readonly (string Name, int Offset, int Size)[] Layout;

    static Encoder()
    {
        var n = 0;
        var layout = new List<(string, int, int)>();
        Scale Line(string name, float perUnit, params (float, float)[] segments) { var from = n; var x = new Scale(ref n, perUnit, segments); layout.Add((name, from, n - from)); return x; }
        int Block(string name, int size) { layout.Add((name, n, size)); n += size; return n - size; }
        Quality = Line("品质", 2, (24, 1), (50, 2), (102, 4), (150, 6));
        Progress = Line("进展", 5, (6, 0.6f), (18, 1.2f), (42, 3), (66, 4));
        Durability = Line("耐久", 1, (80, 5));
        CP = Line("制作力", 0.25f, (120, 8), (400, 20), (840, 40));
        Miracle = Line("奇迹之材剩余", 1, (36, 4));
        MaxDurability = Line("最大耐久", 1, (80, 10));
        InnerQuiet = Block("内静", 11); StridesInnovation = Block("阔步×改革", 6 * 7); WasteNot = Block("俭约", 11); Manipulation = Block("掌握", 11); Veneration = Block("崇敬", 7);
        MuscleMemory = Block("坚信", 8); FinalAppraisal = Block("最终确认", 2); Expedience = Block("良机", 1); Perfection = Block("绝技", 2); Combos = Block("连击", 4);
        NextSturdy = Block("下一球色结实", 1); NextGood = Block("下一球色高品质", 1); NextPoor = Block("下一球色低品质", 1); NextNormal = Block("下一球色通常", 1); Observations = Block("设计变动", 4); Heart = Block("专心致志", 2); Quick = Block("快速改革", 1);
        Finishers = Block("一下做完", 3); MiracleLeft = Block("奇迹之材次数", MaxCharges + 1); SteadyLeft = Block("宇宙稳手次数", MaxCharges + 1); SteadyHand = Block("宇宙稳手", 6);
        Odds = Block("球色概率", 11); StrongGood = Block("高品质加强", 1); Unlocks = Block("等级", UnlockLevels.Length);
        Bans = Block("禁用技能", ActionInfo.All.Length);
        Layout = [.. layout];
        Size = n;
    }

    /// <summary>整局不变的输入：球色概率、最大耐久、主手、等级、禁用的技能。每局只需算一次。</summary>
    public static int EncodeCraft(CraftSpec s, Span<int> index, Span<float> weight)
    {
        var n = 0;
        MaxDurability.Add(s.MaxDurability, index, weight, ref n);
        for (var c = 0; c < s.ConditionOdds.Length; c++)
            if (s.ConditionOdds[c] > 0) { index[n] = Odds + c; weight[n++] = (float)s.ConditionOdds[c] * OddsScale; }
        if (s.GoodMultiplier > 1.6f) { index[n] = StrongGood; weight[n++] = 1; }
        for (var i = 0; i < UnlockLevels.Length && s.Level >= UnlockLevels[i]; i++)
        {
            // 掌握要做任务才能学会，没学就不点亮它那一格
            if (UnlockLevels[i] == ManipulationLevel && (!s.ManipulationUnlocked || s.IsBanned(CraftAction.Manipulation))) continue;
            if (s.Banned != 0 && Gone(s, UnlockLevels[i])) continue;
            index[n] = Unlocks + i; weight[n++] = 1;
        }
        // 掌握已经由等级那一块表示：不用和没学会是一回事。本来就没有的技能，禁不禁都一样，不点亮
        if (s.Banned != 0)
            foreach (ref readonly var a in ActionInfo.All)
                if (s.IsBanned(a.Action) && a.Action != CraftAction.Manipulation && s.Knows(a.Action)) { index[n] = Bans + (int)a.Action - 1; weight[n++] = 1; }
        return n;
    }

    /// <summary>
    /// <paramref name="a"/> 的 Condition 是"下一球色怎么来"的记号，见 <see cref="Planner.After"/>。返回激活个数。
    /// </summary>
    public static int Encode(CraftSpec s, in CraftState a, Span<int> index, Span<float> weight)
    {
        var n = 0;
        var left = s.MaxProgress - a.Progress;
        Quality.Add(Math.Max(0, s.MinimumQuality - a.Quality) / (float)s.BaseQuality, index, weight, ref n);
        Progress.Add(left / (float)s.BaseProgress, index, weight, ref n);
        Durability.Add(a.Durability, index, weight, ref n);
        CP.Add(a.CP, index, weight, ref n);

        void On(int i, Span<int> index, Span<float> weight) { index[n] = i; weight[n++] = 1; }
        On(InnerQuiet + a.InnerQuiet, index, weight);
        On(StridesInnovation + a.GreatStrides * 7 + a.Innovation, index, weight);
        On(WasteNot + a.WasteNot, index, weight);
        On(Manipulation + a.Manipulation, index, weight);
        On(Veneration + a.Veneration, index, weight);
        On(MuscleMemory + a.MuscleMemory, index, weight);
        On(Combos + (int)a.Combo, index, weight);
        if (a.FinalAppraisal > 0) On(FinalAppraisal + (a.FinalAppraisal > 1 ? 1 : 0), index, weight);
        if (a.Expedience > 0) On(Expedience, index, weight);
        if (a.TrainedPerfectionReady) On(Perfection, index, weight);
        if (a.TrainedPerfectionActive) On(Perfection + 1, index, weight);
        if (a.Condition == Condition.Sturdy) On(NextSturdy, index, weight);
        if (a.Condition == Condition.Good) On(NextGood, index, weight);
        if (a.Condition == Condition.Poor) On(NextPoor, index, weight);
        if (a.Condition == Planner.CertainlyNormal) On(NextNormal, index, weight);
        if (a.CarefulObservationLeft > 0) On(Observations + a.CarefulObservationLeft, index, weight);
        if (a.HeartAndSoulReady) On(Heart, index, weight);
        if (a.HeartAndSoulActive) On(Heart + 1, index, weight);
        if (a.QuickInnovationLeft > 0) On(Quick, index, weight);
        if (a.MaterialMiracleLeft > 0) On(MiracleLeft + Math.Min(MaxCharges, (int)a.MaterialMiracleLeft), index, weight);
        if (a.SteadyHandLeft > 0) On(SteadyLeft + Math.Min(MaxCharges, (int)a.SteadyHandLeft), index, weight);
        // 网络训练时稳手最多 3 次，4、5 次没见过，按 3 次估；重新训练后可以去掉
        if (a.SteadyHand > 0) On(SteadyHand + Math.Min(3, (int)a.SteadyHand), index, weight);
        if (a.MaterialMiracleMs > 0) Miracle.Add(a.MaterialMiracleMs / 1250f, index, weight, ref n);
        // 不带增益时一下就能做完：制作、模范制作、坯料制作
        if (left * 100L <= s.BaseProgress * 120L) On(Finishers, index, weight);
        else if (left * 100L <= s.BaseProgress * 180L) On(Finishers + 1, index, weight);
        else if (left * 100L <= s.BaseProgress * 360L) On(Finishers + 2, index, weight);
        return n;
    }
}
