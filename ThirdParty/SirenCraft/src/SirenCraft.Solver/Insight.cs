using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>某一档品质和达到它的把握。</summary>
public readonly record struct Tier(int Quality, double Chance);

/// <summary>
/// 一条变化：从某个候选技能开始，假定之后都成功、都是通常球色，按求解器自己的选择走下去。
/// <paramref name="Length"/> 是走到做完一共几步，<paramref name="Quality"/> 是那时的品质；没走到头时为 0。
/// <paramref name="Waits"/> 表示走到后来只能观察、等好球色，所以停在那里。
/// </summary>
public sealed record Line(CraftAction[] Actions, double Chance, double Seconds, int Length, int Quality, bool Waits = false);

/// <summary>对一个局面的分析，只供显示。各数都是估计。</summary>
/// <param name="Win">达到最高目标的把握</param>
/// <param name="Made">至少做成的把握</param>
/// <param name="Tiers">各档把握，品质从低到高</param>
/// <param name="Lines">几个候选技能各自的变化，第一条是建议的</param>
public sealed record Insight(double Win, double Made, Tier[] Tiers, Line[] Lines);

/// <summary>一局按时间分成三段。各段在做什么见 <see cref="Phases"/>。</summary>
public enum Phase { Early, Middle, Late }

/// <summary>三段的说明，和一个技能是为了什么。说明按 400 局模拟里各段实际用的技能写成。</summary>
public static class Phases
{
    public static Phase Of(double done) => done < 1 / 3.0 ? Phase.Early : done < 2 / 3.0 ? Phase.Middle : Phase.Late;

    public static string Name(Phase p) => p switch { Phase.Early => "前期", Phase.Middle => "中期", _ => "后期" };

    public static string Plan(Phase p) => p switch
    {
        Phase.Early => "起手，先推大半进展，开始叠内静",
        Phase.Middle => "把内静叠满，慢慢加品质",
        _ => "阔步加比尔格的祝福冲品质，再收尾做完",
    };

    public static string PurposeOf(CraftAction a) => a switch
    {
        CraftAction.BasicSynthesis or CraftAction.CarefulSynthesis or CraftAction.RapidSynthesis or CraftAction.Groundwork or CraftAction.PrudentSynthesis or CraftAction.IntensiveSynthesis
            or CraftAction.MuscleMemory or CraftAction.Veneration or CraftAction.FinalAppraisal => "推进展",
        CraftAction.WasteNot or CraftAction.WasteNot2 or CraftAction.Manipulation or CraftAction.MastersMend or CraftAction.ImmaculateMend or CraftAction.TrainedPerfection => "保耐久",
        CraftAction.GreatStrides or CraftAction.ByregotsBlessing => "冲品质",
        CraftAction.Observe or CraftAction.CarefulObservation or CraftAction.MaterialMiracle => "等好球色",
        CraftAction.TricksOfTheTrade => "回制作力",
        CraftAction.DelicateSynthesis => "推进展并加品质",
        CraftAction.SteadyHand => "保成功",
        _ => "加品质",
    };
}

// Artisan 內嵌：上游此處的 Chronicle 類別只給 LiveCraft（未收錄）使用，已刪去。
