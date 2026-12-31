namespace SirenCraft.Core;

[Flags]
public enum ActionTraits : ushort
{
    None = 0,
    Progress = 1,
    Quality = 2,
    /// <summary>不消耗作业次数：不推进增益，不触发掌握</summary>
    Free = 4,
    Specialist = 8,
    Mission = 16,
    /// <summary>有"起手 + 收尾"两段动画的长动作；其余（多为增益）只有收尾一段。与客户端技能表的动画栏一致</summary>
    Long = 32,
}

/// <summary>技能的静态信息。效率随等级变化的部分在 <see cref="Simulator"/> 里。</summary>
public readonly record struct ActionInfo(CraftAction Action, uint GameId, string Name, byte Level, short CP, byte Durability, byte SuccessPercent, ActionTraits Traits)
{
    public bool Has(ActionTraits t) => (Traits & t) != 0;

    /// <summary>按下后要多久才能按下一个技能（秒，不含网络延迟）。社区常用值，待用实机记录校准。</summary>
    public float Seconds => Has(ActionTraits.Long) ? 2.5f : 1.25f;

    /// <summary>编入宏时需要的等待秒数。</summary>
    public int MacroWait => Has(ActionTraits.Long) ? 3 : 2;

    private const ActionTraits P = ActionTraits.Progress, Q = ActionTraits.Quality, L = ActionTraits.Long, F = ActionTraits.Free, S = ActionTraits.Specialist, M = ActionTraits.Mission;

    // 编号为刻木匠版本，名称取自国服客户端；等级与制作力由 selftest 对照 data/actions.tsv 核对。
    private static readonly ActionInfo[] Table = Build(
        new(CraftAction.None, 0, "无", 0, 0, 0, 100, ActionTraits.None),
        new(CraftAction.BasicSynthesis, 100001, "制作", 1, 0, 10, 100, P | L),
        new(CraftAction.CarefulSynthesis, 100203, "模范制作", 62, 7, 10, 100, P | L),
        new(CraftAction.RapidSynthesis, 100363, "高速制作", 9, 0, 10, 50, P | L),
        new(CraftAction.Groundwork, 100403, "坯料制作", 72, 18, 20, 100, P | L),
        new(CraftAction.IntensiveSynthesis, 100315, "集中制作", 78, 6, 10, 100, P | L),
        new(CraftAction.PrudentSynthesis, 100427, "俭约制作", 88, 18, 5, 100, P | L),
        new(CraftAction.MuscleMemory, 100379, "坚信", 54, 6, 10, 100, P | L),
        new(CraftAction.BasicTouch, 100002, "加工", 5, 18, 10, 100, Q | L),
        new(CraftAction.StandardTouch, 100004, "中级加工", 18, 32, 10, 100, Q | L),
        new(CraftAction.AdvancedTouch, 100411, "上级加工", 68, 46, 10, 100, Q | L),
        new(CraftAction.HastyTouch, 100355, "仓促", 9, 0, 10, 60, Q | L),
        new(CraftAction.DaringTouch, 100451, "冒进", 96, 0, 10, 60, Q | L),
        new(CraftAction.PreparatoryTouch, 100299, "坯料加工", 71, 40, 20, 100, Q | L),
        new(CraftAction.PreciseTouch, 100128, "集中加工", 53, 18, 10, 100, Q | L),
        new(CraftAction.PrudentTouch, 100227, "俭约加工", 66, 25, 5, 100, Q | L),
        new(CraftAction.TrainedFinesse, 100435, "工匠的神技", 90, 32, 0, 100, Q | L),
        new(CraftAction.RefinedTouch, 100443, "精炼加工", 92, 24, 10, 100, Q | L),
        new(CraftAction.Reflect, 100387, "闲静", 69, 6, 10, 100, Q | L),
        new(CraftAction.ByregotsBlessing, 100339, "比尔格的祝福", 50, 24, 10, 100, Q | L),
        new(CraftAction.TrainedEye, 100283, "工匠的神速技巧", 80, 250, 0, 100, Q | L),
        new(CraftAction.DelicateSynthesis, 100323, "精密制作", 76, 32, 10, 100, P | Q | L),
        new(CraftAction.Veneration, 19297, "崇敬", 15, 18, 0, 100, ActionTraits.None),
        new(CraftAction.Innovation, 19004, "改革", 26, 18, 0, 100, ActionTraits.None),
        new(CraftAction.GreatStrides, 260, "阔步", 21, 32, 0, 100, ActionTraits.None),
        new(CraftAction.WasteNot, 4631, "俭约", 15, 56, 0, 100, ActionTraits.None),
        new(CraftAction.WasteNot2, 4639, "长期俭约", 47, 98, 0, 100, ActionTraits.None),
        new(CraftAction.Manipulation, 4574, "掌握", 65, 96, 0, 100, ActionTraits.None),
        new(CraftAction.MastersMend, 100003, "精修", 7, 88, 0, 100, L),
        new(CraftAction.ImmaculateMend, 100467, "巧夺天工", 98, 112, 0, 100, L),
        new(CraftAction.TricksOfTheTrade, 100371, "秘诀", 13, 0, 0, 100, L),
        new(CraftAction.Observe, 100010, "观察", 13, 7, 0, 100, L),
        new(CraftAction.FinalAppraisal, 19012, "最终确认", 42, 1, 0, 100, F),
        new(CraftAction.TrainedPerfection, 100475, "工匠的绝技", 100, 0, 0, 100, L),
        new(CraftAction.CarefulObservation, 100395, "设计变动", 55, 0, 0, 100, F | S | L),
        new(CraftAction.HeartAndSoul, 100419, "专心致志", 86, 0, 0, 100, F | S | L),
        new(CraftAction.QuickInnovation, 100459, "快速改革", 96, 0, 0, 100, F | S | L),
        new(CraftAction.MaterialMiracle, 41269, "奇迹之材", 0, 0, 0, 100, F | M),
        new(CraftAction.SteadyHand, 46843, "宇宙稳手", 0, 0, 0, 100, M));

    private static ActionInfo[] Build(params ActionInfo[] rows)
    {
        for (var i = 0; i < rows.Length; i++)
            if ((int)rows[i].Action != i)
                throw new InvalidOperationException($"技能表顺序错误: {rows[i].Action}");
        return rows;
    }

    public static ref readonly ActionInfo Of(CraftAction a) => ref Table[(int)a];

    /// <summary>全部可用技能，不含 <see cref="CraftAction.None"/>。</summary>
    public static ReadOnlySpan<ActionInfo> All => Table.AsSpan(1);

    public static CraftAction Parse(string s)
    {
        s = s.Trim();
        foreach (ref readonly var a in All)
            if (a.Name == s || a.Action.ToString().Equals(s, StringComparison.OrdinalIgnoreCase) || a.GameId.ToString() == s)
                return a.Action;
        throw new FormatException($"不认识的技能: {s}");
    }
}
