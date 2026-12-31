namespace SirenCraft.Core;

/// <summary>制作状态（球色）。数值与游戏一致，<c>1 &lt;&lt; 值</c> 就是配方等级表里的 ConditionsFlag 位。</summary>
public enum Condition : byte
{
    /// <summary>通常</summary>
    Normal = 0,
    /// <summary>高品质：加工效果 1.5 倍（部分主手 1.75 倍），可用集中加工、集中制作、秘诀</summary>
    Good = 1,
    /// <summary>最高品质：加工效果 4 倍，之后必为低品质</summary>
    Excellent = 2,
    /// <summary>低品质：加工效果 0.5 倍</summary>
    Poor = 3,
    /// <summary>安定：成功率 +25%</summary>
    Centered = 4,
    /// <summary>结实：耐久消耗减半</summary>
    Sturdy = 5,
    /// <summary>高效：制作力消耗减半</summary>
    Pliant = 6,
    /// <summary>大进展：制作效果 1.5 倍</summary>
    Malleable = 7,
    /// <summary>长持续：新增益持续 +2 次</summary>
    Primed = 8,
    /// <summary>好兆头：下一次必为高品质</summary>
    GoodOmen = 9,
    /// <summary>强韧：耐久消耗减半，下一次必为结实</summary>
    Robust = 10,
}

public enum CraftAction : byte
{
    None,
    // 制作系
    BasicSynthesis, CarefulSynthesis, RapidSynthesis, Groundwork, IntensiveSynthesis, PrudentSynthesis, MuscleMemory,
    // 加工系
    BasicTouch, StandardTouch, AdvancedTouch, HastyTouch, DaringTouch, PreparatoryTouch, PreciseTouch, PrudentTouch,
    TrainedFinesse, RefinedTouch, Reflect, ByregotsBlessing, TrainedEye,
    // 两者兼有
    DelicateSynthesis,
    // 增益、恢复
    Veneration, Innovation, GreatStrides, WasteNot, WasteNot2, Manipulation, MastersMend, ImmaculateMend,
    TricksOfTheTrade, Observe, FinalAppraisal, TrainedPerfection,
    // 专家
    CarefulObservation, HeartAndSoul, QuickInnovation,
    // 宇宙探索任务专用
    MaterialMiracle, SteadyHand,
}

/// <summary>上一个技能留下的连击条件。</summary>
public enum Combo : byte { None, BasicTouch, StandardTouch, Observe }

public enum ActionError : byte
{
    None,
    CraftFinished,
    LevelTooLow,
    /// <summary>没学掌握、不是专家，或该任务没有这个技能</summary>
    NotAvailable,
    NotEnoughCP,
    /// <summary>只能在第一次作业使用</summary>
    FirstStepOnly,
    /// <summary>需要高品质、最高品质或专心致志</summary>
    NeedsGood,
    /// <summary>俭约状态下不能用</summary>
    WasteNotActive,
    /// <summary>内静档数不够</summary>
    NeedsInnerQuiet,
    /// <summary>需要工匠的良机</summary>
    NeedsExpedience,
    /// <summary>次数已用完，或对应效果仍在持续</summary>
    NoChargesLeft,
    /// <summary>改革状态下不能用</summary>
    InnovationActive,
    /// <summary>该配方不能用工匠的神速技巧</summary>
    RecipeNotEligible,
    /// <summary>设成了不用</summary>
    Banned,
}
