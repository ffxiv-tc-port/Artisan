namespace SirenCraft.Core;

/// <summary>
/// 尚无游戏内定论的规则。默认值取证据更强的一边，实机验证后只需改默认值。
/// </summary>
public sealed record RuleOptions
{
    public static readonly RuleOptions Default = new();

    /// <summary>品质按单精度浮点计算（乘的顺序由游戏内的实例定出，见 <see cref="Simulator.QualityGain"/>），否则按精确整数。两者最多差 1。</summary>
    public bool SinglePrecisionQuality { get; init; } = true;
    /// <summary>高难配方的高品质之后必定回到通常。Artisan 的采样不支持这一说法，Craftimizer 与 BestCraft 采用。</summary>
    public bool ExpertGoodReturnsToNormal { get; init; }
    /// <summary>没有接在加工后面的中级加工，也能让上级加工只花 18 制作力（Artisan 的做法）。</summary>
    public bool LooseAdvancedTouchCombo { get; init; }
    /// <summary>不消耗作业次数的技能也会打断连击。</summary>
    public bool FreeActionsBreakCombo { get; init; } = true;
    /// <summary>长持续也延长宇宙稳手（3 变 5）。2026-12-29 在国服实机看到：长持续时使用，下一步显示 5 次。</summary>
    public bool PrimedExtendsSteadyHand { get; init; } = true;
    /// <summary>奇迹之材使用后当场改变制作状态，否则等下一次作业。</summary>
    public bool MiracleChangesConditionAtOnce { get; init; } = true;
    /// <summary>不消耗作业次数的技能会清掉良机（Artisan 的做法），否则保留。客户端文字倾向保留，没有实测。</summary>
    public bool FreeActionsClearExpedience { get; init; }
}
