namespace SirenCraft.Core;

/// <summary>认出的一步。<paramref name="Action"/> 为 None 表示没有哪个技能能解释这次变化。</summary>
public readonly record struct Observed(CraftAction Action, bool Success, CraftState State);

/// <summary>
/// 界面上只看得到进展、品质、增益层数这些，连击、专家技能剩余次数等看不到。
/// 这里拿上一步的完整状态把每个技能都推演一遍，与看到的结果对上的就是刚才用的技能，看不到的部分随之得出。
/// 不需要钩子；对不上时说明模拟器和游戏有出入，或中间漏看了一步。
/// </summary>
public static class CraftTracker
{
    /// <summary>抹掉界面上看不到的部分，用来比较。奇迹之材只比有无，剩余时间各算各的。</summary>
    public static CraftState Visible(in CraftState s) => s with
    {
        Combo = default, CarefulObservationLeft = 0, QuickInnovationLeft = 0, HeartAndSoulReady = false, TrainedPerfectionReady = false,
        MaterialMiracleLeft = 0, SteadyHandLeft = 0,
        MaterialMiracleMs = s.MaterialMiracleMs > 0 ? 1 : 0, Expedience = (byte)(s.Expedience > 0 ? 1 : 0),
    };

    private static byte Spent(byte left, bool used) => used && left > 0 ? (byte)(left - 1) : left;

    /// <param name="before">上一步的完整状态</param>
    /// <param name="seen">现在看到的状态，看不到的字段随意</param>
    /// <param name="hint">刚才建议的技能：几个技能结果看起来一样时优先认它</param>
    public static Observed Advance(CraftSpec s, in CraftState before, in CraftState seen, CraftAction hint = CraftAction.None)
    {
        var found = Find(s, before, seen, hint, 0);
        // 品质的取整和游戏可能差 1：别的都对得上就认，品质以看到的为准
        return found.Action != CraftAction.None ? found : Find(s, before, seen, hint, 1);
    }

    /// <param name="slack">加了品质的技能，品质允许差多少</param>
    private static Observed Find(CraftSpec s, in CraftState before, in CraftState seen, CraftAction hint, int slack)
    {
        var want = Visible(seen);
        // 奇迹之材按实际时间走，推演的结束时刻可能差一点，所以不比；但从无到有只可能是刚用了它
        var miracle = before.MaterialMiracleMs <= 0 && seen.MaterialMiracleMs > 0;
        want.MaterialMiracleMs = 0;
        var found = default(Observed);
        foreach (var info in ActionInfo.All)
        {
            var a = info.Action;
            if (a == CraftAction.MaterialMiracle != miracle || found.Action != CraftAction.None && a != hint || Simulator.Check(s, before, a) != ActionError.None) continue;
            for (var failed = 0; failed < (Simulator.SuccessRate(before, a) < 1 ? 2 : 1); failed++)
            {
                var next = Simulator.Apply(s, before, a, failed == 0, seen.Condition);
                if (next.Quality != before.Quality && Math.Abs(next.Quality - seen.Quality) <= slack) next.Quality = seen.Quality;
                var same = Visible(next) with { MaterialMiracleMs = 0 };
                // 做完的那一下，游戏不再更新增益和步数
                if (Simulator.IsFinished(s, next) ? same.Progress != want.Progress || same.Quality != want.Quality || Math.Max((short)0, same.Durability) != Math.Max((short)0, want.Durability) : same != want) continue;
                found = new(a, failed == 0, next with { MaterialMiracleMs = seen.MaterialMiracleMs });
                break;
            }
        }
        if (found.Action != CraftAction.None) return found;
        // 解释不了：以看到的为准，看不到的沿用上一步，连击当作已断
        return new(CraftAction.None, false, seen with
        {
            Combo = Combo.None,
            // 任务技能的增益从无到有、或变多，只可能是刚用掉一次
            MaterialMiracleLeft = Spent(before.MaterialMiracleLeft, miracle), SteadyHandLeft = Spent(before.SteadyHandLeft, seen.SteadyHand > before.SteadyHand), CarefulObservationLeft = before.CarefulObservationLeft, QuickInnovationLeft = before.QuickInnovationLeft,
            HeartAndSoulReady = before.HeartAndSoulReady && !seen.HeartAndSoulActive, TrainedPerfectionReady = before.TrainedPerfectionReady && !seen.TrainedPerfectionActive,
        });
    }
}
