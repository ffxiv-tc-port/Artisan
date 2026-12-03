using System;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>
/// 宇宙連續製作任務成品收到臨時品質目標（<see cref="TemporaryQualityTarget"/>）時用的專家解算器。
/// 契約：設定複本關掉 MaxCosmicRecipes；交給解算器的 CraftState 複本第三門檻＝目標、第一二門檻不高於目標；
/// 任務鏈設定組與必要品質覆寫照 <see cref="ExpertSolver.EffectiveConfig"/> 疊加。不動使用者設定，也不動呼叫端的 CraftState。
/// </summary>
public sealed class QualityTargetExpertSolver : ExpertSolver
{
    public int TargetQuality { get; }

    private CraftState? _in;
    private CraftState? _out;

    public QualityTargetExpertSolver(int targetQuality) => TargetQuality = targetQuality;

    public override Recommendation Solve(CraftState craft, StepState step)
    {
        var cfg = P.Config.ExpertSolverConfig.ShallowCopy();
        cfg.MaxCosmicRecipes = false;
        return SolveWith(cfg, WithTarget(craft), step);
    }

    // 同一場製作每一步拿到的是同一個 CraftState，只在換了才重做複本。
    private CraftState WithTarget(CraftState craft)
    {
        if (!ReferenceEquals(craft, _in) || _out == null)
        {
            _out = craft with
            {
                CraftQualityMin3 = TargetQuality,
                CraftQualityMin2 = Math.Min(craft.CraftQualityMin2, TargetQuality),
                CraftQualityMin1 = Math.Min(craft.CraftQualityMin1, TargetQuality),
            };
            _in = craft;
        }
        return _out;
    }
}
