using System.Collections.Generic;
using Skills = Artisan.RawInformation.Character.Skills;

namespace Artisan.CraftingLogic;

// solver definition describes a family of solvers; it is used to create individual solvers for specific crafts
public interface ISolverDefinition
{
    public record struct Desc(ISolverDefinition Def, int Flavour, int Priority, string Name, string UnsupportedReason = "")
    {
        public Solver? CreateSolver(CraftState craft)
        {
            return this == default ? null : Def.Create(craft, Flavour);
        }
    }

    public IEnumerable<Desc> Flavours(CraftState craft);
    public Solver Create(CraftState craft, int flavour);
}

// base class for solvers; instances of solvers can be stateful, so be sure to clone if you want to do some simulation without disturbing original state
public abstract class Solver
{
    public record struct Recommendation(Skills Action, string Comment = "");

    public virtual Solver Clone() => (Solver)MemberwiseClone(); // shallow copy by default
    public abstract Recommendation Solve(CraftState craft, StepState step); // note that this function potentially mutates state!

    /// <summary>實機與配方提示走的入口：<see cref="Solve"/> 之後再套收尾改精密製作（<see cref="DelicateFinisher"/>）。解算器內部的前瞻模擬照舊呼叫 Solve。</summary>
    public Recommendation SolveForCraft(CraftState craft, StepState step) => SolveForCraftNoting(craft, step, out _);

    // 同上，另回被收尾精密製作換掉的原動作（沒換＝None）給實機記 log。不做成 SolveForCraft 的多載：量測台以名字反射取它。
    internal Recommendation SolveForCraftNoting(CraftState craft, StepState step, out Skills replaced)
    {
        var raw = Solve(craft, step);
        var rec = DelicateFinisher.Apply(this, craft, step, raw);
        replaced = rec.Action != raw.Action ? raw.Action : Skills.None;
        return rec;
    }

    /// <summary>包裝解算器（奇蹟之材、機會性偏離、衝滿品質）目前包著的那一個；不是包裝或包著的已換掉回 null。</summary>
    public virtual Solver? Inner => null;

    /// <summary>沿 <see cref="Inner"/> 一路拆到最裡面那個實際在出動作的解算器。</summary>
    public static Solver? Innermost(Solver? s)
    {
        while (s?.Inner is { } inner)
            s = inner;
        return s;
    }
}

public interface ICraftValidator
{
    public bool Validate(CraftState craft);
}

// a simple wrapper around solver that allows creating clones on-demand, but does not allow calling solve directly
public struct SolverRef
{
    public string Name { get; private init; } = "";
    private Solver? _solver;

    public SolverRef(string name, Solver? solver = null)
    {
        Name = name;
        _solver = solver;
    }

    public Solver? Clone() => _solver?.Clone();
    // note: look through the wrappers - callers care about what is actually driving the craft,
    // and a raphael macro wrapped for condition awareness / material miracle is still a macro.
    // 新的包裝解算器覆寫 Solver.Inner 就會被拆到。
    // 🔴 保留 `_solver is T` 這一項:「問的就是包裝本身」的呼叫(IsType<OpportunisticSolver>() 之類)靠它才回 true。
    public bool IsType<T>() where T : Solver => _solver is T || Solver.Innermost(_solver) is T;

    public static implicit operator bool(SolverRef x) => x._solver != null;
}
