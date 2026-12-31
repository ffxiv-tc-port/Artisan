using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>界面上用的名称和颜色，插件和本地版共用。</summary>
public static class Labels
{
    public static uint ColorOf(Condition c) => c switch
    {
        Condition.Good => 0xF2606B, Condition.Excellent => 0xFFD54A, Condition.Poor => 0x7A5C99, Condition.Centered => 0xE8C547, Condition.Sturdy => 0x6FB7F2, Condition.Pliant => 0x6BD08A,
        Condition.Malleable => 0x4F7BE8, Condition.Primed => 0xB47BE8, Condition.GoodOmen => 0xF2A25C, Condition.Robust => 0x9AD3E8, _ => 0xC9CDD3,
    };

    public static string NameOf(Condition c) => c switch
    {
        Condition.Good => "高品质", Condition.Excellent => "最高品质", Condition.Poor => "低品质", Condition.Centered => "安定", Condition.Sturdy => "结实", Condition.Pliant => "高效",
        Condition.Malleable => "大进展", Condition.Primed => "长持续", Condition.GoodOmen => "好兆头", Condition.Robust => "强韧", _ => "通常",
    };

    public static string GoalOf(Recipe r) => r.RequiredQuality > 0 ? "达到必要品质" : r.ScoredByQuality ? "满品质" : r.Collectable ? "最高档" : r.CanHq ? "满品质" : "做完";

    /// <summary>宇宙探索任务做到哪了、任务技能怎么分；没什么可说时为 null。</summary>
    public static string? MissionOf(MissionPlan? plan, in CraftState st)
    {
        if (plan == null) return null;
        var (left, name) = st.SteadyHandLeft > 0 ? (st.SteadyHandLeft, "宇宙稳手") : (st.MaterialMiracleLeft, "奇迹之材");
        var text = plan.Total > 1 ? $"任务第 {plan.Number}/{plan.Total} 件" : plan.Mission.Crafts.Length > 1 ? "任务" : null;
        var kept = Math.Min(left, plan.Reserved);
        if (left > 0) text = (text == null ? "" : text + "　") + $"{name}剩 {left} 次" + (kept > 0 ? $"，留 {kept} 次给后面" : "");
        if (plan is { Score: { } score, Mission.Gold: > 0 and var gold }) text = (text == null ? "" : text + "\n") + $"金星 {gold} 分，已有 {score} 分";
        return text;
    }

    public static readonly string[] Jobs = ["刻木匠", "锻铁匠", "铸甲匠", "雕金匠", "制革匠", "裁衣匠", "炼金术士", "烹调师"];
}
