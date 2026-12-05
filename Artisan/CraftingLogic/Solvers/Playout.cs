using Artisan.RawInformation.Character;
using System;
using Condition = Artisan.CraftingLogic.CraftData.Condition;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>前瞻模擬共用：讓解算器從某一步一路放到製作結束。</summary>
internal static class Playout
{
    /// <summary>
    /// 從 <paramref name="step"/> 起照 <paramref name="solver"/> 放到製作結束，回傳結束時的狀態；解算器回 None、動作放不了、
    /// 放滿 <paramref name="stepLimit"/> 步還沒結束（不收斂，不能吊死遊戲執行緒）都回 null。
    /// <paramref name="rng"/> 為 null＝決定性擲骰（成功判定 0、狀態判定 1），否則每步依序取成功、狀態兩個亂數；
    /// <paramref name="pinned"/> 非 null＝起點與每一步之後的狀態都釘成它。<paramref name="actions"/>＝放了幾步。
    /// </summary>
    internal static StepState? Run(Solver solver, CraftState craft, StepState step, int stepLimit, out int actions, Random? rng = null, Condition? pinned = null)
    {
        var cur = pinned is { } start ? step with { Condition = start } : step;
        actions = 0;
        for (var guard = 0; Simulator.Status(craft, cur) == Simulator.CraftStatus.InProgress; ++guard)
        {
            if (guard >= stepLimit)
                return null;
            var action = solver.Solve(craft, cur).Action;
            if (action == Skills.None)
                return null;
            var (res, next) = rng != null
                ? Simulator.Execute(craft, cur, action, rng.NextSingle(), rng.NextSingle())
                : Simulator.Execute(craft, cur, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                return null;
            cur = pinned is { } p ? next with { Condition = p } : next;
            ++actions;
        }
        return cur;
    }
}
