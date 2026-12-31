namespace SirenCraft.Core;

/// <summary>一次制作的全部固定条件：配方、人物属性、制作状态概率。创建后不变，可多线程共用。</summary>
public sealed class CraftSpec
{
    public required int MaxProgress { get; init; }
    public required int MaxQuality { get; init; }
    public required int MaxDurability { get; init; }
    public required int MaxCP { get; init; }
    public required int BaseProgress { get; init; }
    public required int BaseQuality { get; init; }
    public required int Level { get; init; }

    /// <summary>完成时品质低于它就算没达标：必要品质，或收藏品的最低档。</summary>
    public int MinimumQuality { get; init; }
    /// <summary>收藏品三个档位对应的品质，没有的档位为 0。</summary>
    public (int Low, int Mid, int High) Tiers { get; init; }
    public int InitialQuality { get; init; }
    public bool Expert { get; init; }
    public bool Specialist { get; init; }
    public bool ManipulationUnlocked { get; init; } = true;
    public bool TrainedEyeAllowed { get; init; }
    /// <summary>高品质时的加工倍率，1.5 或 1.75</summary>
    public float GoodMultiplier { get; init; } = 1.5f;
    public int MaterialMiracleCharges { get; init; }
    public int SteadyHandCharges { get; init; }

    /// <summary>不许用的技能，第 n 位对应编号为 n 的 <see cref="CraftAction"/>。人物会不会由等级、专家、掌握决定，这里是会但不想用。</summary>
    public ulong Banned { get; init; }
    public bool IsBanned(CraftAction a) => (Banned >> (int)a & 1) != 0;

    /// <summary>这个人物做这个配方时，本来有没有这个技能可用；不管是不是设成了不用。</summary>
    public bool Knows(CraftAction a)
    {
        ref readonly var i = ref ActionInfo.Of(a);
        return a != CraftAction.None && Level >= i.Level && (Specialist || !i.Has(ActionTraits.Specialist)) && a switch
        {
            CraftAction.Manipulation => ManipulationUnlocked,
            CraftAction.TrainedEye => TrainedEyeAllowed,
            CraftAction.MaterialMiracle => MaterialMiracleCharges > 0,
            CraftAction.SteadyHand => SteadyHandCharges > 0,
            _ => true,
        };
    }
    public bool CanUse(CraftAction a) => Knows(a) && !IsBanned(a);

    public RuleOptions Rules { get; init; } = RuleOptions.Default;

    /// <summary>每多花一秒算付出多少成功率；null 表示用求解器平时的</summary>
    public float? TimePrice { get; init; }

    /// <summary>
    /// 分档目标：依次是各档的条件和达到这一档比上一档多出来的价值，品质从低到高。
    /// 只求最高一档时为 null。
    /// </summary>
    public (CraftSpec Goal, float Gain)[]? Ladder { get; init; }
    /// <summary>做完时至少要有的品质，低于它没有任何价值</summary>
    public int LowestQuality => Ladder is [var first, ..] ? first.Goal.MinimumQuality : MinimumQuality;

    private readonly double[][] _after = new double[Conditions][];
    private const int Conditions = 11;
    private static readonly double[][] Fixed = [.. Enumerable.Range(0, Conditions).Select(i => One((Condition)i))];

    /// <summary>随机出现的各制作状态概率，下标是 <see cref="Condition"/>，合计为 1。</summary>
    public required double[] ConditionOdds
    {
        get => _after[0];
        init
        {
            if (value.Length != Conditions || value.Any(p => p < 0) || Math.Abs(value.Sum() - 1) > 1e-9)
                throw new ArgumentException("制作状态概率必须有 11 项且合计为 1");
            Array.Fill(_after, value);
            _after[(int)Condition.Excellent] = Fixed[(int)Condition.Poor];
            _after[(int)Condition.Poor] = Fixed[(int)Condition.Normal];
            _after[(int)Condition.GoodOmen] = Fixed[(int)Condition.Good];
            _after[(int)Condition.Robust] = Fixed[(int)Condition.Sturdy];
        }
    }

    /// <summary>只换列出的条件，其余不变。<paramref name="goal"/> 是要达到的品质，低于它算没达标。</summary>
    public CraftSpec With(double[]? odds = null, RuleOptions? rules = null, int? goal = null, int? maxProgress = null, int? maxQuality = null, int? maxDurability = null,
        int? miracles = null, int? steadyHands = null, (CraftSpec Goal, float Gain)[]? ladder = null, ulong? banned = null, float? timePrice = null) => new()
    {
        MaxProgress = maxProgress ?? MaxProgress, MaxQuality = maxQuality ?? MaxQuality, MaxDurability = maxDurability ?? MaxDurability, MaxCP = MaxCP,
        BaseProgress = BaseProgress, BaseQuality = BaseQuality, Level = Level, MinimumQuality = goal ?? MinimumQuality, Tiers = Tiers, InitialQuality = InitialQuality,
        Expert = Expert, Specialist = Specialist, ManipulationUnlocked = ManipulationUnlocked, TrainedEyeAllowed = TrainedEyeAllowed, GoodMultiplier = GoodMultiplier,
        MaterialMiracleCharges = miracles ?? MaterialMiracleCharges, SteadyHandCharges = steadyHands ?? SteadyHandCharges, Rules = rules ?? Rules,
        Ladder = ladder, Banned = banned ?? Banned, TimePrice = timePrice ?? TimePrice,
        GoodReturnsToNormal = !Expert || (rules ?? Rules).ExpertGoodReturnsToNormal, ConditionOdds = odds ?? ConditionOdds,
    };

    /// <summary>高品质之后是否必定回到通常。普通配方是，高难配方不是。</summary>
    public required bool GoodReturnsToNormal { get; init; }

    /// <summary>奇迹之材生效期间：六种有利状态，假定等概率（官方说明只说是其中之一）。</summary>
    public double[] MiracleOdds { get; } = Uniform(Condition.Good, Condition.Centered, Condition.Sturdy, Condition.Pliant, Condition.Malleable, Condition.Primed);

    public ReadOnlySpan<double> OddsAfter(Condition c) => c == Condition.Good && GoodReturnsToNormal ? Fixed[0] : _after[(int)c];
    public ReadOnlySpan<double> Certain(Condition c) => Fixed[(int)c];

    private static double[] One(Condition c) { var r = new double[Conditions]; r[(int)c] = 1; return r; }
    private static double[] Uniform(params Condition[] cs) { var r = new double[Conditions]; foreach (var c in cs) r[(int)c] = 1.0 / cs.Length; return r; }

    /// <summary>这个配方算"满分"的品质：有必要品质的取必要品质，收藏品取最高档，能出 HQ 的取满品质；都没有的为 0，做完就算。</summary>
    public int Goal(Recipe r) => r.RequiredQuality > 0 ? r.RequiredQuality : r.ScoredByQuality ? MaxQuality / 10 * 10 : r.Collectable ? Math.Max(Tiers.High, Math.Max(Tiers.Mid, Tiers.Low)) : r.CanHq ? MaxQuality : 0;

    /// <summary>宇宙探索的收藏品值几分：三档分别 100、300、700，过了最高档按收藏价值的整数百分比涨到 1000。和实际得分核对过 5 次。</summary>
    public int MissionScore(int quality)
    {
        if (TierOf(quality) is var tier && tier < 3) return tier switch { 2 => 300, 1 => 100, _ => 0 };
        int Percent(int q) => (int)((long)(q / 10) * 100 / Math.Max(1, MaxQuality / 10));
        var (low, now) = (Percent(Tiers.High + 9), Percent(Math.Min(quality, MaxQuality)));
        return now >= 100 ? 1000 : 700 + 300 * Math.Max(0, now - low) / Math.Max(1, 100 - low);
    }

    /// <summary>最高达到第几档收藏价值，0 表示未达最低档。</summary>
    public int TierOf(int quality) => Tiers.High > 0 && quality >= Tiers.High ? 3 : Tiers.Mid > 0 && quality >= Tiers.Mid ? 2 : Tiers.Low > 0 && quality >= Tiers.Low ? 1 : 0;
}
