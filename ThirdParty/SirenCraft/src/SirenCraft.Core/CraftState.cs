using System.Runtime.InteropServices;

namespace SirenCraft.Core;

/// <summary>制作过程中的完整状态。值类型，可直接复制、比较、作字典键。</summary>
[StructLayout(LayoutKind.Auto)]
public record struct CraftState
{
    public int Progress;
    public int Quality;
    public short Durability;
    public short CP;
    /// <summary>作业次数，从 1 开始；不消耗作业次数的技能不会增加它。</summary>
    public short Step;
    public Condition Condition;
    public Combo Combo;

    public byte InnerQuiet;
    public byte WasteNot;
    public byte Manipulation;
    public byte GreatStrides;
    public byte Innovation;
    public byte Veneration;
    public byte MuscleMemory;
    public byte FinalAppraisal;
    public byte SteadyHand;
    /// <summary>工匠的良机：仓促成功后可用冒进</summary>
    public byte Expedience;

    public bool TrainedPerfectionReady;
    public bool TrainedPerfectionActive;
    public bool HeartAndSoulReady;
    public bool HeartAndSoulActive;
    public byte QuickInnovationLeft;
    public byte CarefulObservationLeft;
    public byte MaterialMiracleLeft;
    public byte SteadyHandLeft;
    /// <summary>奇迹之材剩余时间（毫秒）</summary>
    public int MaterialMiracleMs;

    public override readonly string ToString()
    {
        var b = new System.Text.StringBuilder($"#{Step} {Text.Of(Condition)} 进展{Progress} 品质{Quality} 耐久{Durability} 制作力{CP}");
        void Add(string n, int v) { if (v > 0) b.Append($" {n}{v}"); }
        Add("内静", InnerQuiet); Add("俭约", WasteNot); Add("掌握", Manipulation); Add("阔步", GreatStrides); Add("改革", Innovation);
        Add("崇敬", Veneration); Add("坚信", MuscleMemory); Add("最终确认", FinalAppraisal); Add("稳手", SteadyHand); Add("良机", Expedience);
        if (TrainedPerfectionActive) b.Append(" 绝技");
        if (HeartAndSoulActive) b.Append(" 专心");
        if (MaterialMiracleMs > 0) b.Append($" 奇迹{MaterialMiracleMs / 1000.0:0.0}s");
        return b.ToString();
    }
}

/// <summary>可复现的小型随机数发生器（xoshiro 风格的 SplitMix64），相同种子在任何机器上结果一致。</summary>
public struct Rng(ulong seed)
{
    private ulong _s = seed;

    public ulong NextUInt64()
    {
        var z = _s += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>[0, 1)</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    public int Next(int maxExclusive) => (int)(NextDouble() * maxExclusive);
}

public static class Text
{
    private static readonly string[] Conditions = ["通常", "高品质", "最高品质", "低品质", "安定", "结实", "高效", "大进展", "长持续", "好兆头", "强韧"];
    public static string Of(Condition c) => Conditions[(int)c];

    public static Condition ParseCondition(string s)
    {
        var i = Array.IndexOf(Conditions, s.Trim());
        return i >= 0 ? (Condition)i : Enum.Parse<Condition>(s, true);
    }

    public static string Of(ActionError e) => e switch
    {
        ActionError.None => "可用",
        ActionError.CraftFinished => "制作已结束",
        ActionError.LevelTooLow => "等级不足",
        ActionError.NotAvailable => "未习得、不是专家，或该任务没有此技能",
        ActionError.NotEnoughCP => "制作力不足",
        ActionError.FirstStepOnly => "只能在首次作业使用",
        ActionError.NeedsGood => "需要高品质或最高品质状态",
        ActionError.WasteNotActive => "俭约状态下不能使用",
        ActionError.NeedsInnerQuiet => "内静档数不足",
        ActionError.NeedsExpedience => "需要工匠的良机",
        ActionError.NoChargesLeft => "次数已用完或效果仍在持续",
        ActionError.InnovationActive => "改革状态下不能使用",
        ActionError.RecipeNotEligible => "该配方不能使用",
        ActionError.Banned => "已设为不使用",
        _ => e.ToString(),
    };
}
