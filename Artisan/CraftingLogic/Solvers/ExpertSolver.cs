using Artisan.CraftingLogic.CraftData;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.LanguageHelpers;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.CraftingLogic.Solvers;

public class ExpertSolverDefinition : ISolverDefinition
{
    public string MouseoverDescription { get; set; } = "This is for expert recipes, it is not a more advanced standard recipe solver.".Loc();

    public IEnumerable<ISolverDefinition.Desc> Flavours(CraftState craft)
    {
        if (craft.CraftExpert)
            yield return new(this, 0, 2, "Expert Recipe Solver".Loc(), craft.StatLevel < 90 ? "Requires Level 90".Loc() : !craft.UnlockedManipulation ? "You need to unlock Manipulation".Loc() : "");
    }

    public Solver Create(CraftState craft, int flavour) => new ExpertSolver();
}

// some thoughts:
// - any time we want to regain some dura, we can bait pliant and use manip
// - assuming 12% pliant, 3% good, 12% good omen, average cost to get pliant from random starting point is ~24cp
// - this means that estimated manip cost is 24+48 = 72, meaning 10dura is worth ~18cp
// - if we were to use full cost manip as a rule, it would be worth ~24cp instead - but we should rarely be doing that
// - if we start in some non-interesting state, we would need to pay ~31cp to get pliant (because we pay 7cp to start from 'random' state)
// repair actions:
// - if we get random pliant and manip is not active, using manip is effectively winning 24cp (because we don't need to bait), which is the baseline worth of pliant
// - using pliant mm is getting 30dura = 54cp for 44cp, meaning it's effective 10cp win
// - using pliant manip to clip 1 stack is getting 35dura = 63cp for 48cp, meaning it's effective 15cp win, making it better than mm
// - using pliant manip to clip 2 stacks is getting 30dura = 54cp for 48cp, meaning is's 8cp win compared to 10cp mm - which makes sense, as it's a strict loss
// - primed manip is free 10dura = 18cp for full cost, meaning it's ~30cp more expensive than pliant; observing would be ~31cp, meaning generally pliant is an ok alternative
// assuming 60dura craft, the real dura sweet spot is exactly 25dura
// - any more and we can't use manip+mm on double pliant
// - any less and we might be forced to use observe and waste conditions
// - so general flow is - exploit buffs (mume/vene/inno), outside buffs get manip and get to sweet spot before starting next phase, exploit random procs for iq/progress if while waiting
// synth action comparison
// - basic synth is 120p for 18cp = 6.67p/cp - baseline to finish the craft
// - careful synth is 180p for 7+18cp = 7.2p/cp - slightly more efficient way to finish the craft
// - prudent synth is 180p for 18+9cp = 6.67p/cp -  alternative way to finish the craft, with different cp/durability cost spread
// - observe+focused synth is 200p for 7+5+18cp = 6.67p/cp - TODO consider, might be a good way to exploit malleable?.. good all around, too bad we have better actions
// - groundwork is 360p for 18+36cp = 6.67p/cp - very expensive durability wise, TODO consider for veneration/waste-not utilization?
// - rapid synth is 500p for 18cp with 50% success (75% under centered) = 13.89p/cp (20.83p/cp under centered) - this is extremely efficient and thus is our baseline
// - intensive synth is 400p for 6+18cp = 16.67p/cp (9.09p/cp if we assume good is worth 20cp) - very efficient, good alternative to rapid if gamble is undesired, uses up good condition
// touch action comparison
// - basic touch combo is 1iq + 100/125/150p for 18+18cp = 2.78/3.47/4.17p/cp - too restrictive for reacting to procs, too inefficient if broken, maybe useful under waste-not?..
// - hasty touch is 100p for 1iq + 18cp with 60% success (85% under centered) = 3.33p/cp (4.72p/cp under centered) - decent way to exploit centered/sturdy for iq
// - observe+focused touch is 1iq + 150p for 7+18+18cp = 3.49p/cp - this is a baseline for finisher phase, very good opportunity to react for procs
// - prep touch is 2iq + 200p for 40+36cp = 2.63p/cp - very expensive and not very efficient, but still the best quality action, so decent to exploit good/sturdy for quality if under gs+inno
// - precise touch is 2iq + 150p for 18+18cp = 4.17p/cp (2.67p/cp if we assume good is worth 20cp) - very efficient way of getting iq, and decent way to exploit good for quality under gs/inno
// - prudent touch is 1iq + 100p for 25+9cp = 2.94p/cp - very efficient way of getting iq, and a reasonable alternative for finisher when low on dura
// - finnesse is 100p for 32cp = 3.13p/cp - even better alternative for finisher when low on dura, quite expensive cp wise though
// general flow
// - if starting with mume, use buff for rapid/intensive, and potentially use vene for some more free progress
// -- one concern here is using too much dura here and being forced to bait for pliant and waste good conditions
// - after mume (or from start, if not using it), aim for progress and iq
// -- if low on dura, observe on useless conditions to preserve dura and bait pliant
// -- if high on dura and need more progress, consider vene + rapid spam
// - after reaching 10iq, focus on quality instead - use gs/inno combos
// -- consider what to do with progress: either force finish before starting quality (wastes good opportunities like centered later between combos) or just start quality combos immediately (harder to estimate needed cp to finish the craft)
// - after reaching quality cap, just get progress
public class ExpertSolver : Solver
{
    // 🔑 這個類別是**完全無狀態**的:所有方法 static、零實例欄位,輸出只取決於 (cfg, craft, step)。
    //    SolveAdaptive 就是靠這個性質才敢在每一步把整段製作重跑好幾次 —— 不需要複製任何狀態。
    //    (對照:StandardSolver 有 6 個 once-only 布林,同樣的做法在它身上會得到錯的模擬結果。)
    //    ⚠️ 要加實例欄位之前先想清楚會不會破壞這件事。
    public override Recommendation Solve(CraftState craft, StepState step) => SolveWith(P.Config.ExpertSolverConfig, craft, step);

    /// <summary>同 <see cref="Solve"/>，但從給定的設定出發（仍先過 <see cref="EffectiveConfig"/>）。</summary>
    public static Recommendation SolveWith(ExpertSolverSettings userCfg, CraftState craft, StepState step)
    {
        var cfg = EffectiveConfig(userCfg, craft);
        // craft.CraftExpert 這個閘門不是裝飾:StandardSolver 每一步都會呼叫一次 ExpertSolver.Solve
        // 當作奇蹟之材的 fallback,沒有這道閘門的話所有一般製作都要付前瞻模擬的成本。
        return (cfg.AdaptiveProgressPriority || MissionFinalMiracleSpent(userCfg, craft, step)) && craft.CraftExpert
            ? SolveAdaptive(cfg, craft, step)
            : SolveNextStep(cfg, craft, step);
    }

    /// <summary>
    /// 任務鏈成品放過奇蹟之材、效果也結束了 ⇒ 自適應先顧進展照使用者的設定恢復（任務鏈設定組只在這之前關掉它）。
    /// 從頭就沒有奇蹟之材可放的成品照舊關著：那裡關著做不完較多，但高品質段較多、整場金星較高。
    /// </summary>
    private static bool MissionFinalMiracleSpent(ExpertSolverSettings userCfg, CraftState craft, StepState step)
        => userCfg.AdaptiveProgressPriority && step.MaterialMiracleUsed && !step.MaterialMiracleActive && MissionChainRoleOf(userCfg, craft) == MissionChainRole.Final;

    // 前瞻模擬的參數。Rollouts 每增加 1,每個動作的決策成本就多約 30 微秒;
    // 實測 1→3 次的收益只有約 0.4 個百分點,所以取 2。
    private const int AdaptiveRollouts = 2;
    private const int AdaptiveRolloutCap = 150;

    /// <summary>
    /// 每一步用模擬器比較兩套策略,選期望收穫較高的那套來下這一步。
    /// 為什麼需要:預設設定在「進度很重(宇宙探索那類)」的專家配方上會一路衝品質,
    /// 直到耐久見底才回頭補進度,結果把素材做爛。
    /// 評分函式刻意跟量測台用的同一個:做得出來 ? 品質達成率 : 0。
    /// 「做不出來」給 0 分是關鍵 —— 素材做爛對使用者的代價遠大於少幾個品質點。
    /// </summary>
    private static Recommendation SolveAdaptive(ExpertSolverSettings cfg, CraftState craft, StepState step)
    {
        // 已經沒有第二個候選、或進度已經做完(不再有「做不出來」的風險)就不必花這個錢
        if (cfg.MidFinishProgressBeforeQuality || step.Progress >= craft.CraftProgress)
            return SolveNextStep(cfg, craft, step);

        // 前瞻模擬不套收尾補耐久：兩條路的分數會一起被墊高、改變取捨（量過完成率變差）；實際這一步照樣套。
        var cur = cfg;
        if (cfg.FinishRepairDurability)
        {
            cur = cfg.ShallowCopy();
            cur.FinishRepairDurability = false;
        }
        var alt = cur.ShallowCopy();
        alt.MidFinishProgressBeforeQuality = true;

        double scoreCur = 0, scoreAlt = 0;
        for (var k = 0; k < AdaptiveRollouts; ++k)
        {
            // 兩條路用同一組亂數 ⇒ 比的是策略差異而不是運氣差異(common random numbers)。
            // 種子只由局面決定 ⇒ 同一個局面永遠得到同一個建議,不會每幀跳來跳去。
            var seed = unchecked(step.Index * 7919 + k * 104729 + step.Durability * 31 + step.RemainingCP);
            scoreCur += RolloutValue(cur, craft, step, new Random(seed));
            scoreAlt += RolloutValue(alt, craft, step, new Random(seed));
        }

        if (scoreAlt <= scoreCur)
            return SolveNextStep(cfg, craft, step);

        alt.FinishRepairDurability = cfg.FinishRepairDurability;
        var rec = SolveNextStep(alt, craft, step);
        return new(rec.Action, rec.Comment + " (自適應:先顧進度)");
    }

    /// 從目前局面用 cfg 一路模擬到製作結束,回傳「做得出來 ? 品質達成率(0~1) : 0」。
    private static double RolloutValue(ExpertSolverSettings cfg, CraftState craft, StepState step, Random rng)
    {
        var cur = step;
        for (var guard = 0; Simulator.Status(craft, cur) == Simulator.CraftStatus.InProgress; ++guard)
        {
            if (guard >= AdaptiveRolloutCap)
                return 0; // 沒收斂,當成失敗處理,不要把遊戲執行緒卡住
            var action = SolveNextStep(cfg, craft, cur).Action;
            if (action == Skills.None)
                return 0;
            var (res, next) = Simulator.Execute(craft, cur, action, rng.NextSingle(), rng.NextSingle());
            if (res == Simulator.ExecuteResult.CantUse)
                return 0;
            cur = next;
        }
        if (cur.Progress < craft.CraftProgress || craft.CraftQualityMax <= 0)
            return 0;
        return Math.Min(1.0, (double)cur.Quality / craft.CraftQualityMax);
    }

    public static Recommendation SolveNextStep(ExpertSolverSettings cfg, CraftState craft, StepState step)
    {
        var rec = SolveNextStepCore(cfg, craft, step);
        if (Tweaks2(cfg, craft, ConditionTweaks2Rule.PrimedInnovation) && !IsRequiredQualityExpert(craft) && step.MuscleMemoryLeft == 0 && step.IQStacks < 10
            && step.Condition == Condition.Primed && rec.Action == Skills.Observe && step.InnovationLeft == 0
            && step.RemainingCP >= Simulator.GetCPCost(step, Skills.Innovation) + PrimedInnovationSpareCP && CU(craft, step, Skills.Innovation))
            rec = new(Skills.Innovation, rec.Comment + " (primed innovation instead of observe)");
        // 快速改革（專精、每場一次、不推進步數也不換狀態）：高品質／最高品質要放加工又沒有改革時先放。
        // 比爾格的祝福與工匠的絕技生效中不放：量過前者沒有更好，後者會打斷絕技接改革的那條路。
        if (cfg.QuickInnovationOnGood && craft.CraftExpert && step.Condition is Condition.Good or Condition.Excellent && step.InnovationLeft == 0 && !step.TrainedPerfectionActive
            && IsQualityTouch(rec.Action) && CU(craft, step, Skills.QuickInnovation) && !QuickInnovationWaits(cfg, craft, step, rec.Action))
            return new(Skills.QuickInnovation, $"quick innovation before {rec.Action}");
        // 留下來的快速改革在內靜 10 層遇高品質時取代秘訣，後面接集中加工；CP 扣掉留給進展的那筆後，還要付得起集中加工＋闊步＋改革＋比爾格。
        if (cfg.QuickInnovationOnGood && cfg.QuickInnovationWaitForIQ && craft.CraftExpert && rec.Action == Skills.TricksOfTrade && step.Condition is Condition.Good or Condition.Excellent
            && step.InnovationLeft == 0 && !step.TrainedPerfectionActive && step.IQStacks >= 10 && step.Quality < QualityTarget(cfg, craft)
            && CanUseActionSafelyInFinisher(step, Skills.PreciseTouch, step.RemainingCP - ReservedCPForProgress(craft, step) - QuickInnovationLateReserveCP) && CU(craft, step, Skills.QuickInnovation))
            return new(Skills.QuickInnovation, "quick innovation instead of tricks");
        return rec;
    }

    // 內靜這麼低時快速改革加的品質很少；門檻 3 是量出來的（2～4 成功率都不降，5 起有配方變差）。
    private const int QuickInnovationMinIQ = 3;
    private const int QuickInnovationLateReserveCP = 24 + 32 + 18;

    // 例外：這一下加工有快速改革就做到目標品質、沒有就差一點。
    private static bool QuickInnovationWaits(ExpertSolverSettings cfg, CraftState craft, StepState step, Skills touch)
    {
        if (!cfg.QuickInnovationWaitForIQ || step.IQStacks >= QuickInnovationMinIQ)
            return false;
        var target = QualityTarget(cfg, craft);
        return !(step.Quality + Simulator.CalculateQuality(craft, step, touch) < target && step.Quality + Simulator.CalculateQuality(craft, step with { InnovationLeft = 1 }, touch) >= target);
    }

    /// <summary>
    /// 宇宙連續製作任務的中間素材、剩下的奇蹟之材只剩一次（次數是遊戲給的值）時，不在這件用、留給同任務的成品。
    /// 為什麼：中間素材不用也很少做不滿，成品用了滿品質率高很多。
    /// </summary>
    public static bool SavesMaterialMiracleForFinal(ExpertSolverSettings cfg, CraftState craft, StepState step)
        => cfg.SaveMaterialMiracleForFinal && step.MaterialMiracleCharges <= 1 && craft.Recipe.MissionChainOf().IsIntermediate(craft.RecipeId);

    private static bool IsQualityTouch(Skills action) => action is Skills.PrudentTouch or Skills.PreciseTouch or Skills.PreparatoryTouch or Skills.AdvancedTouch
        or Skills.BasicTouch or Skills.StandardTouch or Skills.RefinedTouch or Skills.TrainedFinesse;

    private static Recommendation SolveNextStepCore(ExpertSolverSettings cfg, CraftState craft, StepState step)
    {
        // see what we need to finish the craft
        var remainingProgress = craft.CraftProgress - step.Progress;
        var estCarefulSynthProgress = Simulator.BaseProgress(craft) * 180 / 100; // minimal, assuming no procs/buffs
        var reservedCPForProgress = ReservedCPForProgress(craft, step);
        var progressDeficit = remainingProgress - estCarefulSynthProgress; // if >0, we need more progress before we can start finisher
        var cpAvailableForQuality = step.RemainingCP - reservedCPForProgress;

        var qualityTarget = QualityTarget(cfg, craft);
        if (step.Index == 1)
        {
            // always open with special action
            // comparison:
            // - mume is worth ~800p of progress (assuming we spend the buff on rapid), which is approximately equal to 3.2 rapids, which is 32 dura or ~76.8cp
            // - reflect is worth ~2 prudents of iq stacks minus 100p of quality, which is approximately equal to 50cp + 10 dura or ~74cp minus value of quality
            // so on paper mume seems to be better
            return new(cfg.UseReflectOpener || Simulator.CalculateProgress(craft, step, Skills.MuscleMemory) >= craft.CraftProgress || craft.CraftDurability <= 20
                || cfg.ReflectOpenerLowProgress && MuMeFinishesProgress(craft, step) ? Skills.Reflect : Skills.MuscleMemory, "opener");
        }

        if (step.MuscleMemoryLeft > 0) // mume still active - means we have very little progress and want more progress asap
            return new(SafeCraftAction(craft, step, SolveOpenerMuMe(cfg, craft, step)), "mume");

        if (cfg.UseMaterialMiracle && Simulator.CanUseAction(craft, step, Skills.MaterialMiracle) && !SavesMaterialMiracleForFinal(cfg, craft, step) && !MiracleWaitsForNormal(cfg, craft, step))
            return new(Skills.MaterialMiracle);

        // see if we can do byregot right now and top up quality
        var finishQualityAction = SolveFinishQuality(craft, step, cpAvailableForQuality, qualityTarget);
        if (finishQualityAction.Action != Skills.None)
            return finishQualityAction;

        var isMid = step.Quality < qualityTarget && (step.Quality < craft.CraftQualityMin1 || cpAvailableForQuality >= 24);
        if (isMid)
        {
            // we still need quality and have cp available - we're mid craft
            var midAction = SolveMid(cfg, craft, step, progressDeficit, cpAvailableForQuality);
            // 剩下的進展一次模範製作就做完時，非製作動作不准吃掉留給它的 CP；
            // 否則觀察會把那 7 CP 耗光，最後只能賭急速製作（閒靜起手的失敗局全是這樣）。
            var midBudget = progressDeficit <= 0 && !IsSynth(midAction.Action) ? cpAvailableForQuality : step.RemainingCP;
            if (midBudget >= Simulator.GetCPCost(step, midAction.Action))
                return midAction;
            // try restoring some cp...
            var emergencyAction = EmergencyRestoreCP(cfg, craft, step);
            if (emergencyAction != Skills.None)
                return new(emergencyAction, "mid: emergency cp");
            // oh well, bail...
        }

        // try to finish the craft
        return new(SolveFinishProgress(cfg, craft, step, step.Quality >= qualityTarget), isMid ? "finish emergency" : "finish");
    }

    // 剩下的進展一次製作做不完 ⇒ 留 7 CP 給模範製作；衝品質能用的 CP 都先扣掉這筆。
    private static int ReservedCPForProgress(CraftState craft, StepState step)
        => craft.CraftProgress - step.Progress <= Simulator.BaseProgress(craft) * 120 / 100 ? 0 : 7;

    private static int QualityTarget(ExpertSolverSettings cfg, CraftState craft)
        => (craft.IshgardExpert && cfg.MaxIshgardRecipes) || (craft.IsCosmic && craft.CraftCollectible && cfg.MaxCosmicRecipes) ? craft.CraftQualityMax : craft.CraftQualityMin3; // TODO: reconsider, this is a bit of a hack

    // 開工就算得出的「CP 不夠把品質做滿」判斷：目標品質換算成 100% 效率加工的次數，相對最大 CP 的比例。
    // 0.09 落在量測語料的空隙裡（做得滿的配方 ≤0.08、CP 不夠的 ≥0.10）。
    private const double QualityStarvedUnitsPerCP = 0.09;

    private static bool IsQualityStarved(ExpertSolverSettings cfg, CraftState craft)
    {
        var baseQuality = Simulator.BaseQuality(craft);
        return baseQuality > 0 && craft.StatCP > 0 && (double)QualityTarget(cfg, craft) / baseQuality >= QualityStarvedUnitsPerCP * craft.StatCP;
    }

    // 堅信＋一次加成後的急速製作就做完進展 ⇒ 堅信的加成大半用不到，閒靜的內靜層數更值錢。
    private static bool MuMeFinishesProgress(CraftState craft, StepState step)
        => Simulator.CalculateProgress(craft, step, Skills.MuscleMemory) + 2 * Simulator.CalculateProgress(craft, step, Skills.RapidSynthesis) >= craft.CraftProgress;

    // 必要品質（RequiredQuality＞0）的專家配方：品質差 1 點也是製作失敗，目標是「做滿的機率」而不是平均品質。
    // 三條必要品質規則只在這類配方生效：在其他專家配方上量過會變差或沒差。
    public static bool IsRequiredQualityExpert(CraftState craft) => craft.CraftExpert && craft.CraftRequiredQuality > 0;

    // 閒靜起手那種進展需求很低的形狀（堅信＋兩次急速製作的量就做得完）。
    private static bool IsLowProgress(CraftState craft) => Simulator.BaseProgress(craft) * 13 >= craft.CraftProgress;

    private static bool HoldTrainedPerfection(ExpertSolverSettings cfg, CraftState craft) => cfg.RequiredQualityHoldTrainedPerfection && IsRequiredQualityExpert(craft);

    // ConditionTweaks 的五條規則（R1～R5，各自的觸發點在解算流程裡就地判斷）。
    // R2、R4、R5 只套在「目標品質／基礎品質 ≥ 0.07×CP」的配方：範圍外（例：9700/11600）倉促取代儉約加工量過是變差。
    private const double ConditionTweaksUnitsPerCP = 0.07;

    private static bool ConditionTweaksBigRecipe(ExpertSolverSettings cfg, CraftState craft)
    {
        var baseQuality = Simulator.BaseQuality(craft);
        return cfg.ConditionTweaks && craft.CraftExpert && baseQuality > 0 && (double)QualityTarget(cfg, craft) / baseQuality >= ConditionTweaksUnitsPerCP * craft.StatCP;
    }

    // R1：沒有高效的配方，原本每一步都照高效那套補耐久（原價）；只在耐久（含掌握）≤15 才補。
    private const int NoPliantRepairEffectiveDurability = 15;

    private static bool NoPliantRepairWaits(ExpertSolverSettings cfg, CraftState craft, StepState step)
        => cfg.ConditionTweaks && craft.CraftExpert && step.Condition != Condition.Pliant && !craft.ConditionFlags.HasFlag(ConditionFlags.Pliant)
        && step.Durability + 5 * step.ManipulationLeft > NoPliantRepairEffectiveDurability;

    // R3：奇蹟之材會重擲狀態，只在通常／好兆頭／低品質時按，不洗掉高品質、高效、結實這些好狀態。
    private static bool MiracleWaitsForNormal(ExpertSolverSettings cfg, CraftState craft, StepState step)
        => cfg.ConditionTweaks && craft.CraftExpert && step.Condition is not (Condition.Normal or Condition.GoodOmen or Condition.Poor);

    // R2：疊內靜時倉促（0 CP）取代儉約加工；放完耐久（含下一步掌握回復）仍要 >10（必要品質配方可放寬，見 HastyKeepDurability）。
    // 倉促本身不能把耐久歸零：掌握只在放完耐久 >0 時才回復。門檻 10 時這條恆成立，不影響原行為。
    private static bool HastyInsteadOfPrudent(ExpertSolverSettings cfg, CraftState craft, StepState step)
        => ConditionTweaksBigRecipe(cfg, craft) && step.Condition != Condition.Pliant
        && step.Durability - Simulator.GetDurabilityCost(step, Skills.HastyTouch) > 0
        && step.Durability - Simulator.GetDurabilityCost(step, Skills.HastyTouch) + (step.ManipulationLeft > 0 ? 5 : 0) > HastyKeepDurability(cfg, craft) && CU(craft, step, Skills.HastyTouch);

    // 工匠的良機在身上時遊戲會把倉促換成冒進（耐久、CP 消耗相同）：回傳遊戲實際放的那招。
    private static Skills HastyOrDaring(CraftState craft, StepState step)
        => step.ExpedienceLeft > 0 && CU(craft, step, Skills.DaringTouch) ? Skills.DaringTouch : Skills.HastyTouch;

    // 必要品質配方差 1 點就失敗：放寬到 >0 成功率較高、每件約多 2 步；>5 量過成功率較低。沒有必要品質的配方量過會變差。
    private static int HastyKeepDurability(ExpertSolverSettings cfg, CraftState craft)
        => cfg.RequiredQualityHastyLowDurability && IsRequiredQualityExpert(craft) ? 0 : 10;

    // ConditionTweaks2 的四條規則（各自的觸發點在解算流程裡就地判斷）；只在專家配方。
    // 範圍是量出來的：T、G 限必要品質配方，P 限沒有必要品質的配方（範圍外量過會變差）。
    [Flags]
    internal enum ConditionTweaks2Rule
    {
        None = 0,
        LowDuraTrainedPerfection = 1, // T：開始衝品質時耐久低，先放工匠的絕技
        PliantImmaculateMend = 2, // I：高效時巧奪天工門檻 ＋55 → ＋50
        GoodPreciseBeforeProgress = 4, // G：還缺進展時的高品質先給集中加工
        PrimedInnovation = 8, // P：長持續要觀察時改放改革
    }

    private static bool Tweaks2(ExpertSolverSettings cfg, CraftState craft, ConditionTweaks2Rule rule)
        => cfg.ConditionTweaks2 && craft.CraftExpert && (cfg.ConditionTweaks2Off & rule) == 0;

    // T：絕技原本要等闊步＋改革，但耐久＋5×掌握 ≤20 時不放闊步，絕技就永遠等不到。
    private const int LowDuraTrainedPerfectionEffectiveDurability = 25;
    // I：用「補得回多少」而不是耐久下限，低耐久上限的配方才不會被套到（量過用耐久下限會大幅變差）。
    private const int PliantImmaculateMendMinGain = 50;
    private const int PrimedInnovationSpareCP = 60;

    /// <summary>
    /// 這道配方實際用的設定（要覆寫時回傳複本，不動使用者那份）；專家配方上的每個專家解算器入口都要先過這裡：
    /// 必要品質＋低進展的配方強制打開 MidFinishProgressBeforeQuality；
    /// 宇宙連續製作任務的兩道配方套任務鏈設定組（<see cref="ApplyMissionChain"/>）。兩者疊加。
    /// </summary>
    public static ExpertSolverSettings EffectiveConfig(ExpertSolverSettings cfg, CraftState craft)
    {
        var progressFirst = cfg.RequiredQualityProgressFirst && !cfg.MidFinishProgressBeforeQuality && IsRequiredQualityExpert(craft) && IsLowProgress(craft);
        var chain = MissionChainRoleOf(cfg, craft);
        if (!progressFirst && chain == MissionChainRole.None)
            return cfg;
        var res = cfg.ShallowCopy();
        if (progressFirst)
            res.MidFinishProgressBeforeQuality = true;
        ApplyMissionChain(res, chain);
        return res;
    }

    private enum MissionChainRole { None, Intermediate, Final }

    private static MissionChainRole MissionChainRoleOf(ExpertSolverSettings cfg, CraftState craft)
    {
        if (!cfg.MissionChainSettings || !craft.CraftExpert)
            return MissionChainRole.None;
        var chain = craft.Recipe.MissionChainOf();
        return chain.IsIntermediate(craft.RecipeId) ? MissionChainRole.Intermediate : chain.IsFinal(craft.RecipeId) ? MissionChainRole.Final : MissionChainRole.None;
    }

    // 任務鏈設定組：三欄回出貨預設；只有成品關自適應（中間素材關掉量過較差）。改這裡要一起改 ExpertSolverSettings.MissionChainHelp。
    private static void ApplyMissionChain(ExpertSolverSettings res, MissionChainRole role)
    {
        if (role == MissionChainRole.None)
            return;
        res.MidKeepHighDuraUnbuffed = true;
        res.MuMeIntensiveMalleable = false;
        res.MuMePrimedManip = false;
        if (role == MissionChainRole.Final)
            res.AdaptiveProgressPriority = false;
    }

    // 第一步那行用：只列任務鏈設定組蓋掉、而且和使用者值不同的欄。
    private static string DescribeMissionChain(ExpertSolverSettings cfg, CraftState craft)
    {
        var role = MissionChainRoleOf(cfg, craft);
        if (role == MissionChainRole.None)
            return "";
        var eff = cfg.ShallowCopy();
        ApplyMissionChain(eff, role);
        var diffs = new List<string>();
        void Add(string name, bool user, bool now)
        {
            if (user != now)
                diffs.Add($"{name}＝{(now ? "開" : "關")}");
        }
        Add("沒有增益時遇到不利狀態先觀察保耐久", cfg.MidKeepHighDuraUnbuffed, eff.MidKeepHighDuraUnbuffed);
        Add("堅信期間遇到大進展放集中製作", cfg.MuMeIntensiveMalleable, eff.MuMeIntensiveMalleable);
        Add("堅信期間遇到長持續放掌握／崇敬", cfg.MuMePrimedManip, eff.MuMePrimedManip);
        Add("自適應先顧進展", cfg.AdaptiveProgressPriority, eff.AdaptiveProgressPriority);
        if (role == MissionChainRole.Final && cfg.AdaptiveProgressPriority && diffs.Count > 0 && diffs[^1].StartsWith("自適應先顧進展"))
            diffs[^1] += "（放過奇蹟之材、效果結束後恢復）";
        if (diffs.Count == 0)
            return "";
        var chain = craft.Recipe.MissionChainOf();
        return $"任務鏈配方 {craft.RecipeId}（任務 {chain.MissionId} {(role == MissionChainRole.Final ? "成品" : "中間素材")}）改用任務鏈設定組：{string.Join("、", diffs)}";
    }

    /// <summary>
    /// 給 CraftingProcessor 記 Information（只在實機那一場呼叫；提示取樣器不走這裡，不會洗 log）：
    /// 第一步列出這場套用的規則；之後某條規則讓這一步的建議與「只關掉那條」不同時，說明是哪條、改成什麼。
    /// 比的是不含自適應前瞻的 SolveNextStep，僅供驗收對照。
    /// </summary>
    public static string ExplainRules(ExpertSolverSettings cfg, CraftState craft, StepState step)
    {
        if (!craft.CraftExpert)
            return "";
        var rules = new List<(string Name, Action<ExpertSolverSettings> TurnOff)>();
        if (IsRequiredQualityExpert(craft))
        {
            if (cfg.RequiredQualityHoldTrainedPerfection)
                rules.Add(("工匠的絕技留給闊步＋改革下的坯料加工", c => c.RequiredQualityHoldTrainedPerfection = false));
            if (cfg.RequiredQualityNoEarlyPrimedManip && craft.CraftDurability >= NoEarlyPrimedManipMinDurability)
                rules.Add(("內靜疊滿前不在長持續放原價掌握", c => c.RequiredQualityNoEarlyPrimedManip = false));
            if (cfg.RequiredQualityProgressFirst && !cfg.MidFinishProgressBeforeQuality && IsLowProgress(craft))
                rules.Add(("先做完進展", c => c.RequiredQualityProgressFirst = false));
        }
        if (cfg.PliantImmaculateMend)
            rules.Add(("高效狀態補耐久用巧奪天工", c => c.PliantImmaculateMend = false));
        if (cfg.PliantRepairBeforeIQ)
            rules.Add(("內靜10層前高效先半價補耐久", c => c.PliantRepairBeforeIQ = false));
        if (cfg.PliantRepairLowerCPReserve)
            rules.Add(("內靜10層後高效補耐久少留一組加工的CP", c => c.PliantRepairLowerCPReserve = false));
        if (cfg.MuMeTrainedPerfection)
            rules.Add(("堅信期間先放工匠的絕技", c => c.MuMeTrainedPerfection = false));
        if (cfg.QuickInnovationOnGood && craft.Specialist)
            rules.Add(("高品質加工前先放快速改革", c => c.QuickInnovationOnGood = false));
        if (cfg.FinishRepairDurability)
            rules.Add(("收尾耐久不夠做完進展時先補", c => c.FinishRepairDurability = false));
        if (cfg.GoodByregotWhenShortCP)
            rules.Add(("增益中遇高品質、CP 不夠時直接放比爾格的祝福", c => c.GoodByregotWhenShortCP = false));
        if (cfg.InnovationWhileBuildingIQ && IsQualityStarved(cfg, craft))
            rules.Add(("CP不夠做滿品質的配方在累積內靜時放改革", c => c.InnovationWhileBuildingIQ = false));
        if (cfg.ConditionTweaks)
            rules.Add((ConditionTweaksRuleName, c => c.ConditionTweaks = false));
        // 下面幾條在碼裡另有配方／設定前提，前提不成立就永遠不會改變建議，不列進清單。
        if (cfg.RequiredQualityHastyLowDurability && IsRequiredQualityExpert(craft) && ConditionTweaksBigRecipe(cfg, craft))
            rules.Add(("疊內靜時倉促取代儉約加工，放完耐久只要 >0", c => c.RequiredQualityHastyLowDurability = false));
        var lowDuraBaitsPliant = cfg.MidBaitPliantWithObservePreQuality && craft.ConditionFlags.HasFlag(ConditionFlags.Pliant);
        if (cfg.LowDurabilitySturdyPrudent && lowDuraBaitsPliant)
            rules.Add(("耐久很低、沒有掌握時結實放儉約加工／儉約製作，不觀察", c => c.LowDurabilitySturdyPrudent = false));
        if (cfg.LowDurabilityNoIdleObserve && lowDuraBaitsPliant)
            rules.Add(("耐久很低、沒有掌握時不觀察等高效：長持續放掌握、其他狀態直接原價補耐久", c => c.LowDurabilityNoIdleObserve = false));
        if (cfg.LowDurabilityStuckRepair && lowDuraBaitsPliant)
            rules.Add(("耐久低到放不了儉約加工、沒有掌握時不觀察等高效：長持續放掌握、其他狀態直接原價補耐久", c => c.LowDurabilityStuckRepair = false));
        if (cfg.QuickInnovationWaitForIQ && cfg.QuickInnovationOnGood && craft.Specialist)
            rules.Add(($"快速改革留到內靜 {QuickInnovationMinIQ} 層以上，內靜 10 層遇高品質改放它不放秘訣", c => c.QuickInnovationWaitForIQ = false));
        if (cfg.ConditionTweaks2)
        {
            void AddTweak(string name, ConditionTweaks2Rule rule) => rules.Add((name, c => c.ConditionTweaks2Off |= rule));
            if (IsRequiredQualityExpert(craft))
            {
                AddTweak($"開始衝品質時耐久（含掌握）≤{LowDuraTrainedPerfectionEffectiveDurability} 先放工匠的絕技", ConditionTweaks2Rule.LowDuraTrainedPerfection);
                AddTweak("還缺進展、內靜未滿 10 層時遇高品質先放集中加工", ConditionTweaks2Rule.GoodPreciseBeforeProgress);
            }
            else
                AddTweak("內靜未滿 10 層、原本要觀察時遇長持續改放改革", ConditionTweaks2Rule.PrimedInnovation);
            AddTweak($"衝品質前遇高效，缺 {PliantImmaculateMendMinGain} 耐久以上就用巧奪天工", ConditionTweaks2Rule.PliantImmaculateMend);
        }
        if (step.Index == 1)
        {
            var lines = new List<string>();
            if (IsRequiredQualityExpert(craft) && rules.Count > 0)
                lines.Add($"配方 {craft.RecipeId}（必要品質 {craft.CraftRequiredQuality}）套用規則：{string.Join("、", rules.Select(r => r.Name))}");
            if (DescribeMissionChain(cfg, craft) is { Length: > 0 } chainWhy)
                lines.Add(chainWhy);
            return lines.Count == 0 ? "" : $"專家配方解算器：{string.Join("；", lines)}";
        }
        if (MissionChainRoleOf(cfg, craft) != MissionChainRole.None)
            rules.Add(("任務鏈設定組", c => c.MissionChainSettings = false));
        if (rules.Count == 0)
            return "";
        var on = SolveNextStep(EffectiveConfig(cfg, craft), craft, step).Action;
        var changed = new List<string>();
        foreach (var (name, turnOff) in rules)
        {
            var offCfg = cfg.ShallowCopy();
            turnOff(offCfg);
            if (SolveNextStep(EffectiveConfig(offCfg, craft), craft, step).Action is var a && a != on)
                changed.Add($"{(name == ConditionTweaksRuleName ? $"{name}・{ConditionTweakWhich(on, a)}" : name)}（不套用會是 {a}）");
        }
        return changed.Count == 0 ? "" : $"專家配方解算器：配方 {craft.RecipeId} 第 {step.Index} 步（{step.Condition}）建議 {on}，因為：{string.Join("；", changed)}";
    }

    private const string ConditionTweaksRuleName = "依狀態微調";

    // 只看這一步「開／關」兩個建議就認得出是哪一條；認不出＝前幾步的改動間接造成，記「連帶」。
    private static string ConditionTweakWhich(Skills on, Skills off)
        => off == Skills.MaterialMiracle ? "奇蹟之材等通常狀態再按"
        : off == Skills.PrudentTouch && on is Skills.HastyTouch or Skills.DaringTouch ? "倉促取代儉約加工"
        : on == Skills.TricksOfTrade && off is Skills.IntensiveSynthesis or Skills.FinalAppraisal ? "堅信期間高品質放秘訣"
        : off == Skills.TrainedPerfection ? "工匠的絕技前先用掉高品質"
        : off is Skills.Manipulation or Skills.MastersMend or Skills.ImmaculateMend ? "沒有高效的配方耐久夠時先不補"
        : "連帶";

    private static bool IsSynth(Skills action) => action is Skills.BasicSynthesis or Skills.CarefulSynthesis or Skills.RapidSynthesis or Skills.IntensiveSynthesis
        or Skills.PrudentSynthesis or Skills.Groundwork or Skills.DelicateSynthesis or Skills.FinalAppraisal;

    private static Skills SolveOpenerMuMe(ExpertSolverSettings cfg, CraftState craft, StepState step)
    {
        // 堅信期間先放工匠的絕技：之後那次加成的高速／集中製作不扣耐久；必要品質配方照舊留給闊步＋改革下的坯料加工。
        if (cfg.MuMeTrainedPerfection && craft.CraftExpert && step.TrainedPerfectionAvailable && !HoldTrainedPerfection(cfg, craft) && CU(craft, step, Skills.TrainedPerfection))
            return Skills.TrainedPerfection;
        bool lastChance = step.MuscleMemoryLeft == 1;

        if (step.Condition == Condition.Pliant)
        {
            // pliant is manip > vene > ignore
            if (step.MuscleMemoryLeft > cfg.MuMeMinStepsForManip && step.ManipulationLeft == 0 && CU(craft, step, Skills.Manipulation))
                return Skills.Manipulation;
            if (step.MuscleMemoryLeft > cfg.MuMeMinStepsForVene && step.VenerationLeft == 0 && CU(craft, step, Skills.Veneration))
                return Skills.Veneration;
        }
        else if (step.Condition == Condition.Primed && cfg.MuMePrimedManip)
        {
            // primed is vene > manip > ignore
            if (step.MuscleMemoryLeft > cfg.MuMeMinStepsForVene && step.VenerationLeft == 0 && CU(craft, step, Skills.Veneration))
                return Skills.Veneration;
            if (step.MuscleMemoryLeft > cfg.MuMeMinStepsForManip && step.ManipulationLeft == 0 && CU(craft, step, Skills.Manipulation))
                return Skills.Manipulation;
        }
        else if (step.Durability <= 25)
        {
            if (step.MuscleMemoryLeft > cfg.MuMeMinStepsForManip && step.ManipulationLeft == 0 && CU(craft, step, Skills.Manipulation))
                return Skills.Manipulation;
        }
        else if (step.Condition == Condition.Centered && Simulator.GetDurabilityCost(step, Skills.RapidSynthesis) < step.Durability)
        {
            // centered rapid is very good value, even disregarding last-chance or veneration concerns
            if (CU(craft, step, Skills.RapidSynthesis))
                return Skills.RapidSynthesis;
        }
        else if (step.Condition == Condition.Sturdy)
        {
            // last-chance intensive or rapid, regardless of veneration
            return SolveOpenerMuMeTouch(craft, step, cfg.MuMeIntensiveLastResort && lastChance);
        }
        else if (step.Condition == Condition.Malleable)
        {
            // last-chance/preferred intensive or rapid, regardless of veneration
            return SolveOpenerMuMeTouch(craft, step, cfg.MuMeIntensiveMalleable || cfg.MuMeIntensiveLastResort && lastChance);
        }
        else if (step.Condition == Condition.Good && cfg.MuMeIntensiveGood && Simulator.GetDurabilityCost(step, Skills.IntensiveSynthesis) < step.Durability)
        {
            // good and we want to spend on intensive
            // R4：堅信還剩 2 步以上時，高品質換秘訣的 CP 比集中製作那 400% 值錢（堅信的加成留給下一步）。
            if (ConditionTweaksBigRecipe(cfg, craft) && !lastChance && CU(craft, step, Skills.IntensiveSynthesis) && !Simulator.WillFinishCraft(craft, step, Skills.IntensiveSynthesis)
                && CU(craft, step, Skills.TricksOfTrade))
                return Skills.TricksOfTrade;
            if (CU(craft, step, Skills.IntensiveSynthesis))
                return Skills.IntensiveSynthesis;
        }

        // ok we have a normal/ignored condition
        if (Simulator.GetDurabilityCost(step, Skills.RapidSynthesis) >= step.Durability && step.ManipulationLeft == 0 && CU(craft, step, Skills.Manipulation))
            return Skills.Manipulation;
        if (step.MuscleMemoryLeft > cfg.MuMeMinStepsForVene && step.VenerationLeft == 0 && CU(craft, step, Skills.Veneration))
            return Skills.Veneration;
        if (cfg.MuMeAllowObserve && step.MuscleMemoryLeft > 1 && step.Durability < craft.CraftDurability && CU(craft, step, Skills.Observe))
            return Skills.Observe; // conserve durability rather than gamble away

        return SolveOpenerMuMeTouch(craft, step, cfg.MuMeIntensiveLastResort && lastChance);
    }

    private static Skills SolveOpenerMuMeTouch(CraftState craft, StepState step, bool intensive)
        => !intensive ? Skills.RapidSynthesis : Simulator.CanUseAction(craft, step, Skills.IntensiveSynthesis) ? Skills.IntensiveSynthesis : step.HeartAndSoulAvailable && CU(craft, step, Skills.HeartAndSoul) ? Skills.HeartAndSoul : Skills.RapidSynthesis;

    private static Recommendation SolveMid(ExpertSolverSettings cfg, CraftState craft, StepState step, int progressDeficit, int availableCP)
    {
        var reservedCPForFinisher = 24 + 32 + (step.InnovationLeft > 2 ? 0 : 18); // we'll need to get gs up for byregot and maybe reapply inno if we do not go for the quality finisher now
        if (step.IQStacks < 10 || progressDeficit > 0 && cfg.MidFinishProgressBeforeQuality)
        {
            return SolveMidPreQuality(cfg, craft, step, progressDeficit, availableCP);
        }
        else if (step.GreatStridesLeft == 0 && step.InnovationLeft == 0)
        {
            return SolveMidStartQuality(cfg, craft, step, progressDeficit, availableCP, reservedCPForFinisher);
        }
        else
        {
            return SolveMidQuality(cfg, craft, step, availableCP, reservedCPForFinisher);
        }
    }

    private static Recommendation SolveMidPreQuality(ExpertSolverSettings cfg, CraftState craft, StepState step, int progressDeficit, int availableCP)
    {
        // build up iq, or finish up progress before moving to quality
        // see if there are nice conditions to exploit
        var venerationActive = progressDeficit > 0 && step.VenerationLeft > 0;
        var allowObserveOnLowDura = venerationActive ? cfg.MidKeepHighDuraVeneration : cfg.MidKeepHighDuraUnbuffed;
        var allowIntensive = venerationActive ? cfg.MidAllowIntensiveVeneration : cfg.MidAllowIntensiveUnbuffed;
        var allowPrecise = cfg.MidAllowPrecise && (!allowObserveOnLowDura || step.ManipulationLeft > 0 || step.Durability > 25) /*&& !venerationActive*/;
        // 先顧進度時，下面那條在任何狀態都回急速製作，高品質（好兆頭的下一步必定是它）原本就沒拿去疊內靜；
        // 改放必成的集中製作不會搶走 MidAllowIntensive* 想保留給內靜的高品質。
        var allowGoodIntensive = allowIntensive || cfg.MidFinishProgressBeforeQuality && cfg.GoodIntensiveWhenProgressFirst;
        // 高效的半價補耐久排在高優先進展／內靜之前，否則高效會被免 CP 的高速製作、工匠的絕技用掉。
        // 奇蹟之材／工匠的絕技生效中不提前：那兩個效果有步數或下一招的時效。
        if (cfg.PliantRepairBeforeIQ && craft.CraftExpert && step.Condition == Condition.Pliant && !step.MaterialMiracleActive && !step.TrainedPerfectionActive
            && SolveMidDurabilityPreQuality(cfg, craft, step, availableCP, allowObserveOnLowDura, progressDeficit > 0) is var pliantRepair && pliantRepair != Skills.None)
            return new(pliantRepair, "mid pre quality: pliant durability first");
        // G：高品質拿去集中加工（品質 ×1.75、2 層內靜），進展交給下一步；沒有必要品質的配方量過做完率會降，所以不套。
        if (Tweaks2(cfg, craft, ConditionTweaks2Rule.GoodPreciseBeforeProgress) && IsRequiredQualityExpert(craft) && progressDeficit > 0 && step.IQStacks < 10
            && step.Condition is Condition.Good or Condition.Excellent && allowPrecise
            && step.Durability > Simulator.GetDurabilityCost(step, Skills.PreciseTouch) && CU(craft, step, Skills.PreciseTouch))
            return new(Skills.PreciseTouch, "mid pre quality: good precise before progress");
        if (progressDeficit > 0 && SolveMidHighPriorityProgress(cfg, craft, step, allowGoodIntensive, cfg.MidFinishProgressBeforeQuality) is var highPrioProgress && highPrioProgress != Skills.None)
            return new(SafeCraftAction(craft, step, highPrioProgress), "mid pre quality: high-prio progress");
        // 高效狀態的半價補耐久比冒進值得;其餘(含 Primed 掌握、不急的補耐久)延後一步。
        var allowDaring = cfg.MidDaringAfterHasty && step.ExpedienceLeft > 0
            && !(step.Condition == Condition.Pliant && SolveMidDurabilityPreQuality(cfg, craft, step, availableCP, allowObserveOnLowDura, progressDeficit > 0) != Skills.None);
        if (step.IQStacks < 10 && SolveMidHighPriorityIQ(cfg, craft, step, allowPrecise, allowDaring) is var highPrioIQ && highPrioIQ != Skills.None)
            return new(highPrioIQ, "mid pre quality: high-prio iq");
        if (step.Condition == Condition.Good && CU(craft, step, Skills.TricksOfTrade))
            return new(Skills.TricksOfTrade, "mid pre quality: high-prio tricks"); // progress/iq below decided not to use good, so spend it on tricks
        // TODO: observe on good omen?..

        // ok, durability management time
        var duraAction = SolveMidDurabilityPreQuality(cfg, craft, step, availableCP, allowObserveOnLowDura, progressDeficit > 0);
        if (duraAction != Skills.None)
            return new(duraAction, "mid pre quality: durability");

        // dura is fine - see what else can we do
        if (step.Condition == Condition.GoodOmen && cfg.MidAllowVenerationGoodOmen && cfg.MidAllowIntensiveVeneration && progressDeficit > Simulator.CalculateProgress(craft, step, Skills.IntensiveSynthesis) && CU(craft, step, Skills.Veneration))
            return new(Skills.Veneration, "mid pre quality: good omen vene"); // next step would be intensive, vene is a good choice here

        if (cfg.MidFinishProgressBeforeQuality && progressDeficit > 0 && step.VenerationLeft == 0)
            return new(Skills.Veneration, "mid pre quality: progress finish vene");

        if (step.IQStacks < 10 && !venerationActive)
        {
            // we want more iq:
            // - normal touches are 36cp/iq (27 on pliant/sturdy)
            // - hasty touch is ~30cp/iq (15 on sturdy, 21 on centered), but it's a gamble
            // - prep touch is 38cp/iq, so not worth it
            // - precise touch is 18cp/iq (much better on pliant/sturdy with h&s), but requires good/h&s
            // - prudent touch is 34cp/iq (22 on pliant)
            // this means sturdy hasty (unreliable) = precise > centered hasty (85%) = pliant prudent >> sturdy combo > hasty (unreliable) > prudent  > normal combo
            // note that most conditions are handled before calling this
            if (step.IQStacks >= cfg.MidMinIQForHSPrecise && step.IQStacks < 9 && step.Durability > Simulator.GetDurabilityCost(step, Skills.PreciseTouch))
            {
                if (Simulator.CanUseAction(craft, step, Skills.PreciseTouch))
                    return new(Skills.PreciseTouch, "mid pre quality: iq");
                else if (step.HeartAndSoulAvailable && CU(craft, step, Skills.HeartAndSoul))
                    return new(Skills.HeartAndSoul, "mid pre quality: iq");
            }

            // 放完改革還要付得起下一步的儉約加工（下一步狀態未知，照原價算），否則改革期間沒有加工吃得到。
            if (cfg.InnovationWhileBuildingIQ && craft.CraftExpert && step.InnovationLeft == 0
                && availableCP >= Simulator.GetCPCost(step, Skills.Innovation) + Simulator.GetBaseCPCost(Skills.PrudentTouch, Skills.None, false)
                && IsQualityStarved(cfg, craft) && CU(craft, step, Skills.Innovation))
                return new(Skills.Innovation, "mid pre quality: innovation while building iq (quality-starved recipe)");
            // just use prudent
            if (step.Durability > Simulator.GetDurabilityCost(step, Skills.PrudentTouch) && Simulator.CanUseAction(craft, step, Skills.PrudentTouch))
                return availableCP >= Simulator.GetCPCost(step, Skills.PrudentTouch) && HastyInsteadOfPrudent(cfg, craft, step)
                    ? new(HastyOrDaring(craft, step), "mid pre quality: iq (hasty instead of prudent)")
                    : new(Skills.PrudentTouch, "mid pre quality: iq");
        }
        else
        {
            // focus on progress
            if (cfg.MidAllowVenerationAfterIQ && step.VenerationLeft == 0 && progressDeficit > Simulator.CalculateProgress(craft, step, Skills.RapidSynthesis) && step.Durability + 5 * step.ManipulationLeft > 20 && CU(craft, step, Skills.Veneration))
                return new(Skills.Veneration, "mid pre quality: progress"); // TODO: reconsider this heuristic
            if (progressDeficit <= Simulator.CalculateProgress(craft, step, Skills.PrudentSynthesis) && step.Durability > Simulator.GetDurabilityCost(step, Skills.PrudentSynthesis) && CU(craft, step, Skills.PrudentSynthesis))
                return new(SafeCraftAction(craft, step, Skills.PrudentSynthesis), "mid pre quality: progress"); // TODO: reconsider (minimal cost action when we need just a little more progress)
            if (step.Durability > Simulator.GetDurabilityCost(step, Skills.RapidSynthesis) && CU(craft, step, Skills.RapidSynthesis))
                return new(SafeCraftAction(craft, step, Skills.RapidSynthesis), "mid pre quality: progress");
        }
        // wait...
        return new(Skills.Observe, "mid pre quality: no options");
    }

    private static Recommendation SolveMidStartQuality(ExpertSolverSettings cfg, CraftState craft, StepState step, int progressDeficit, int availableCP, int reservedCP)
    {
        // no buffs up, this is a good chance to get some dura back if needed, and then get some iq/progress/quality, maybe start dedicated progress/quality phase
        // first see whether we have some nice conditions to exploit for progress or iq
        if (progressDeficit > 0 && SolveMidHighPriorityProgress(cfg, craft, step, true, cfg.MidFinishProgressBeforeQuality) is var highPrioProgress && highPrioProgress != Skills.None)
            return new(SafeCraftAction(craft, step, highPrioProgress), "mid start quality: high-prio progress");
        if (step.Condition == Condition.Good && CU(craft, step, Skills.TricksOfTrade))
            return new(Skills.TricksOfTrade, "mid start quality: high-prio tricks");

        // on good omen, our choice is either observe+tricks (+13cp) or gs+precise (300p for 50cp+10dura), meaning that using gs+precise is 4.76p/cp effectively
        // our baseline for 10dura is inno+focused (225p for 9+7+18cp = 6.61p/cp) or gs+inno+focused (375p for 32+9+7+18cp = 5.68p/cp)
        // so prefer observing on good omen
        if (cfg.MidObserveGoodOmenForTricks && step.Condition == Condition.GoodOmen && CU(craft, step, Skills.Observe))
            return new(Skills.Observe, "mid start quality: good omen -> high-prio tricks");

        // ok, durability management time
        var duraAction = SolveMidDurabilityStartQuality(cfg, craft, step, availableCP);
        if (duraAction != Skills.None)
            return new(duraAction, "mid start quality: durability");

        // dura is fine - see what else can we do
        if (step.Condition == Condition.GoodOmen && cfg.MidAllowVenerationGoodOmen && progressDeficit > Simulator.CalculateProgress(craft, step, Skills.IntensiveSynthesis) && CU(craft, step, Skills.Veneration))
            return new(Skills.Veneration, "mid start quality: good omen vene"); // next step would be intensive, vene is a good choice here

        var freeCP = availableCP - 24;
        var cpToSpendOnQuality = availableCP - reservedCP;

        // we need around >20 effective durability to start a new combo
        var effectiveDura = step.Durability + step.ManipulationLeft * 5;
        // TODO: reconsider this condition and the whole block of code below, it's a bit meh, and probably should be a part of dura management function
        if (effectiveDura <= 10 && cpToSpendOnQuality < 88 + 18 + 4 * 32 && CU(craft, step, Skills.ByregotsBlessing))
        {
            // we're very low on durability - not enough to even byregot - and not enough cp to regain it normally
            // try some emergency actions
            if (step.Condition != Condition.Pliant && freeCP >= 44 + 7 && CU(craft, step, Skills.Observe))
                return new(Skills.Observe, "mid start quality: critical dura"); // we don't have enough for mm, but might get lucky if we try baiting it with observe...
            // we don't even have enough cp for mm - oh well, get some buff up, otherwise pray for sturdy/good
            if (Simulator.GetDurabilityCost(step, Skills.ByregotsBlessing) < step.Durability) // sturdy, so byregot asap - we won't get a better chance to salvage the situation
                return new(Skills.ByregotsBlessing, "mid start quality: critical dura & sturdy");
            if (freeCP >= Simulator.GetCPCost(step, Skills.GreatStrides) && CU(craft, step, Skills.GreatStrides))
                return new(Skills.GreatStrides, "mid start quality: critical dura");
            if (freeCP >= Simulator.GetCPCost(step, Skills.Innovation) && CU(craft, step, Skills.Innovation))
                return new(Skills.Innovation, "mid start quality: critical dura");
            // nope, too little cp for anything... try observes
            if (freeCP >= Simulator.GetCPCost(step, Skills.Observe) && CU(craft, step, Skills.Observe))
                return new(Skills.Observe, "mid start quality: critical dura & emergency cp");
            if (step.CarefulObservationLeft > 0 && CU(craft, step, Skills.CarefulObservation))
                return new(Skills.CarefulObservation, "mid start quality: critical dura & emergency cp");
            // i give up :)
            return new(Skills.ByregotsBlessing, "mid start quality: critical dura & emergency cp"); // let the caller handle lack of cp
        }

        // main choice here is whether to use gs before inno
        // - if we use gs+inno, we'll have 2 steps to use touch - enough for a full half-combo, and an opportunity to react to pliant
        // - gs is 32cp; using it on focused is extra 150p = 4.69p/cp, which is equal to extra finesse (but with opportunity to react to conditions)
        // - spending (normal) gs on 100p touch is worse than using finesse under inno, so don't bother if we don't have enough dura
        // - gs is a good way to spend pliant if we don't need dura and don't have inno up, even if we're going to use 100p touches
        // as a conclusion, we use gs if we have enough dura or we have pliant
        // TODO: is it a good idea to use gs on primed? it's only marginally useful (if we get pliant on next step), primed inno is a free ~9cp
        var lowDuraTP = Tweaks2(cfg, craft, ConditionTweaks2Rule.LowDuraTrainedPerfection) && HoldTrainedPerfection(cfg, craft) && step.TrainedPerfectionAvailable
            && effectiveDura <= LowDuraTrainedPerfectionEffectiveDurability;
        if (lowDuraTP && !step.TrainedPerfectionActive && CU(craft, step, Skills.TrainedPerfection))
            return new(Skills.TrainedPerfection, "mid start quality: low dura trained perfection");
        if (cfg.MidGSBeforeInno && step.Condition != Condition.Primed && (step.Condition == Condition.Pliant || effectiveDura > 20) && freeCP >= Simulator.GetCPCost(step, Skills.GreatStrides) + 18 + 7 + 18 && CU(craft, step, Skills.GreatStrides))
            return new(Skills.GreatStrides, "mid start quality");
        // just inno and react to what happens...
        return new(Skills.Innovation, "mid start quality");
    }

    private static Recommendation SolveMidQuality(ExpertSolverSettings cfg, CraftState craft, StepState step, int availableCP, int reservedCP)
    {
        // some rough estimations (potency numbers are pre-iq for simplicity, since it just effectively doubles the base quality rate at this point):
        // - typically after iq stacks we need ~2250p worth of quality
        // - byregot under inno+gs would give us 750p, plus extra 562.5p if good
        // - this means we would need around 1500p from normal actions
        // our options (two step 'half combos', so inno covers two; all except finesse and prep costs 10 dura):
        // - observe + focused = 225p for 25cp (43 effective) = 9.00p/cp (5.23 eff) - baseline for effectiveness
        // - prudent + prudent = 300p for 50cp (68 effective) = 6.00p/cp (4.41 eff) - doesn't seem to be worth it?
        // - [gs before inno] + observe + focused = 375p for 57cp (75 effective) = 6.58p/cp (5.00 eff) - good way to spend excessive cp and allows reacting to conditions
        // - finesse + finesse = 300p for 64cp (64 effective) = 4.69p/cp (4.69 eff) - does not cost dura, but very expensive cp wise
        // - prep = 300p for 40cp and 20 dura (76 effective) = 3.94p/cp eff - not worth it unless we have some conditions or just want to burn leftover dura
        // - gs + prep = 500p for 72cp and 20 dura (108 effective) = 4.62p/cp eff - not worth it unless we have good omen or just want to burn leftover dura
        // good condition:
        // - tricks (20cp) is worth ~100p, probably less because of inno (but it's a good option if no buffs are up)
        // - prep touch gives extra 225p (or 375p under gs+inno), which is the most efficient use of good (but expensive)
        // - after observe, focused or precise are equivalent; the good is worth extra ~169p (or ~281p under gs)
        // - otherwise replacing observe with precise is decent (effectively finishes half-combo in 1 step)
        // centered condition
        // - TODO consider hasty?
        // sturdy condition
        // - ignored and wasted if we'd like to use inno/gs
        // - otherwise straight upgrade to any action
        // - prep is the best way to utilize sturdy
        // pliant condition
        // - best used on manip (48cp worth), if we have enough cp to utilize extra durability
        // - also reasonable to use on GS (16cp worth) or prep (20 cp worth), if GS/inno stack is already active
        // - can even be used on focused (9cp worth) if it pops after observe
        // manip allows us to replace 4 finesse+finesse half-combos with observe+focused:
        // - finesse+finesse = 300p for 64cp = 4.69p/cp
        // - 1/4 manip + observe+focused = 225p for 25+24cp = 4.59p/cp; if manip is cast on pliant, that changes to 6.08p/cp
        // how to determine whether we have spare cp/dura for more quality or should just byregot?
        // - we need to always be at >10 durability, so that we can always do a byregot+synth
        // - freeCP accounts for inno+gs+byregot and last progress step, so anything >0 can be used for more quality
        // - we really want byregot to be under inno+gs, so using any quality action now will require 32cp for (re)applying gs + 18cp for (re)applying inno unless we have at least 3 steps left
        // - if we have more cp still, we have following options:
        // -- (inno) + finesse + byregot-combo - needs 32cp and no dura, gives 150p quality
        // -- (inno) + prudent + byregot-combo - needs 25cp and 5 dura, gives 150p quality
        // -- (inno) + half-combo + byregot-combo - needs 25-72cp (observe+focused - gs+prep) and 10-20 dura, gives 225-500p quality; inno needs to be reapplied unless at 4 steps
        // -- gs + inno + half-combo - needs 57cp+ and 10+ dura, gives 375p quality; it's something to consider only if inno is not running now
        // -- extra cp/durability can be burned by doing multiple half-combos, but that's a decision to be made on later steps
        // -- if we have tons of cp but not enough durability, we might want to manip; this is reasonable if we have enough cp to do extra 4 half-combos (136 cp minimum + manip cost)
        var freeCP = availableCP - reservedCP;
        var effectiveDura = step.Durability + step.ManipulationLeft * 5;
        if (step.InnovationLeft == 0)
        {
            // gs without inno - we generally just want to inno asap, unless some conditions change the priorities
            if (step.Condition == Condition.Pliant)
            {
                // pliant after GS - this is a decent chance to recover some durability if we need it
                // if we're at last step of GS for whatever reason - assume it's ok to waste it (TODO)
                var duraAction = SolveMidDurabilityQualityPliant(cfg, craft, step, freeCP);
                if (duraAction != Skills.None)
                    return new(duraAction, "mid quality gs-only: durability");
            }

            // TODO: consider good/sturdy prep or good tricks - do we want that without inno? some quick simulation shows it to be a slight loss...
            if (step.Condition == Condition.Good && CanUseActionSafelyInFinisher(step, Skills.PreciseTouch, freeCP) && CU(craft, step, Skills.PreciseTouch))
                return new(Skills.PreciseTouch, "mid quality gs-only: utilize good");
            if (step.PrevComboAction == Skills.Observe && CanUseActionSafelyInFinisher(step, Skills.AdvancedTouch, freeCP) && CU(craft, step, Skills.AdvancedTouch))
                return new(Skills.AdvancedTouch, "mid quality gs-only: after observe?"); // this is weird, why would we do gs->observe?.. maybe we're low on cp?

            if (step.GreatStridesLeft == 1)
            {
                // we really want to use gs now on other touches (prudent/finesse), doing inno now would waste it
                // TODO: hasty? basic combo? prep?
                if (CanUseActionSafelyInFinisher(step, Skills.PrudentTouch, freeCP) && CU(craft, step, Skills.PrudentTouch))
                    return new(Skills.PrudentTouch, "mid quality gs-only last chance");
                if (freeCP >= Simulator.GetCPCost(step, Skills.TrainedFinesse) && CU(craft, step, Skills.TrainedFinesse))
                    return new(Skills.TrainedFinesse, "mid quality gs-only last chance");
            }

            // inno up
            return new(Skills.Innovation, "mid quality: gs->inno");
        }

        // inno (or gs+inno) up - do some half-combos
        // our options:
        // - gs + byregot - if we're low on cp or will finish the craft with current quality
        // - manip/mm on pliant if needed
        // - prep / precise if good (or pliant?)
        // - prep on sturdy
        // - observe + focused
        // - prudent
        // - finesse
        // - gs on pliant + some touch
        // - hasty on low cp to burn dura
        // 工匠的絕技留到這裡：內靜 10 層、闊步＋改革都在 ⇒ 不耗耐久的坯料加工約 3500 品質，比拿去做進展值錢。
        if (HoldTrainedPerfection(cfg, craft))
        {
            if (step.TrainedPerfectionActive && CU(craft, step, Skills.PreparatoryTouch))
                return new(Skills.PreparatoryTouch, "mid quality: trained perfection prep");
            if (step.TrainedPerfectionAvailable && step.GreatStridesLeft > 0 && step.InnovationLeft > 1 && freeCP >= Simulator.GetCPCost(step, Skills.PreparatoryTouch) && CU(craft, step, Skills.TrainedPerfection))
            {
                // R5：這一步是高品質就先用掉它，絕技留到下一步。
                if (ConditionTweaksBigRecipe(cfg, craft) && step.Condition is Condition.Good or Condition.Excellent)
                    foreach (var touch in GoodTouchesBeforeTrainedPerfection)
                        if (CanUseActionSafelyInFinisher(step, touch, freeCP) && CU(craft, step, touch))
                            return new(touch, "mid quality: good touch before trained perfection");
                return new(Skills.TrainedPerfection, "mid quality: trained perfection");
            }
        }

        if (step.Condition == Condition.Good)
        {
            // good options are prep and precise (focused after observe is the same as precise, so don't bother)
            // prep is ~2x the cost, quality is 525 vs 393.75 (no gs) or 875 vs 656.25 (with gs), meaning it's worth an extra 131.25/218.75p
            // we can compare good prep with good precise + focused combo, which is an extra 225p
            // all in all, it feels like prep is only worth it under gs?..
            if (cfg.MidAllowGoodPrep && step.GreatStridesLeft > 0 && CanUseActionSafelyInFinisher(step, Skills.PreparatoryTouch, freeCP) && CU(craft, step, Skills.PreparatoryTouch))
                return new(Skills.PreparatoryTouch, "mid quality: gs+inno+good");
            // otherwise use precise if possible
            if (CanUseActionSafelyInFinisher(step, Skills.PreciseTouch, freeCP) && CU(craft, step, Skills.PreciseTouch))
                return new(Skills.PreciseTouch, "mid quality: good");
            // otherwise ignore good condition and see what else can we do
            // note: using tricks here seems to be a slight loss according to craft, which is expected
        }

        if (step.Condition == Condition.Sturdy)
        {
            // during sturdy, prep becomes 300/500p for 40cp+10dura = 5.17/8.62 p/cp (depending on gs)
            // in comparison, focused (assuming we did observe before) is 225/375p for 18cp+5dura = 8.33/13.89p/cp - it is more efficient
            // prudent (if we didn't observe) is 150/250p for 25cp+3dura = 4.93/8.22 p/cp
            // so it doesn't really seem to be worth it?..
            if (cfg.MidAllowSturdyPrep && step.PrevComboAction != Skills.Observe && CanUseActionSafelyInFinisher(step, Skills.PreparatoryTouch, freeCP) && CU(craft, step, Skills.PreparatoryTouch))
                return new(Skills.PreparatoryTouch, "mid quality: sturdy");
        }

        if (step.Condition == Condition.Pliant && step.GreatStridesLeft != 1)
        {
            // we won't waste gs if we do manip/mm now - see if we want it
            // we don't really care about wasting last step of inno, it's no different from wasting any other step
            var duraAction = SolveMidDurabilityQualityPliant(cfg, craft, step, freeCP);
            if (duraAction != Skills.None)
                return new(duraAction, "mid quality: durability");
            // otherwise ignore pliant and just save some cp on touch actions
        }

        if (step.Condition == Condition.GoodOmen && step.GreatStridesLeft == 0 && step.InnovationLeft > 1)
        {
            // get gs up for gs+inno+good (prep/precise)
            // gs is 32p for at least 225/262.5p (depending on splendorous)
            var nextStepDura = step.Durability + (step.ManipulationLeft > 0 ? 5 : 0);
            if (nextStepDura > 10 && effectiveDura > 20 && freeCP >= 32 + 18 && CU(craft, step, Skills.GreatStrides))
                return new(Skills.GreatStrides, "mid quality: good omen gs");
        }

        if (step.PrevComboAction == Skills.Observe && CanUseActionSafelyInFinisher(step, Skills.AdvancedTouch, freeCP) && CU(craft, step, Skills.AdvancedTouch))
            return new(Skills.AdvancedTouch, "mid quality"); // complete focused half-combo

        // try spending some durability for using some other half-combo action:
        // - observe + focused if we have enough time on gs/inno is 150p for 25cp
        // - prudent is 100p for 25cp, so less efficient - but useful if we don't have enough time/durability for full half-combo
        // - pliant gs (+ prudent) is extra ~66p for 16cp, so it's an option i guess, especially considering we might get some better condition (TODO consider this)
        // - finesse is 100p for 32cp, which is even less efficient, but does not cost durability
        // - hasty is a fine way to spend excess durability if low on cp
        if (step.InnovationLeft != 1 && step.GreatStridesLeft != 1)
        {
            // observe, if we can do focused on next step, and if we're not going to waste it due to good omen
            // note that on good omen we still prefer using observe rather than waste gs on 100p touch (TODO: consider using something else if gs is not up on good omen)
            var nextStepDura = step.Durability + (step.ManipulationLeft > 0 ? 5 : 0);
            if (nextStepDura > 10 && effectiveDura > 20 && freeCP >= Simulator.GetCPCost(step, Skills.Observe) + 18 && CU(craft, step, Skills.Observe))
                return new(Skills.Observe, "mid quality: focused");
        }

        // some less efficient alternatives
        if (CanUseActionSafelyInFinisher(step, Skills.PrudentTouch, freeCP) && CU(craft, step, Skills.PrudentTouch))
            return new(Skills.PrudentTouch, "mid quality: alt");
        if (freeCP >= Simulator.GetCPCost(step, Skills.TrainedFinesse) && CU(craft, step, Skills.TrainedFinesse))
            return new(Skills.TrainedFinesse, "mid quality: alt");

        // we're low on cp, see if we can regain some cp via tricks
        if (cfg.GoodByregotWhenShortCP && GoodByregotBeatsTricks(craft, step, availableCP))
            return new(Skills.ByregotsBlessing, "mid quality: good byregot under buffs instead of tricks");
        var emergencyAction = EmergencyRestoreCP(cfg, craft, step);
        if (emergencyAction != Skills.None)
            return new(emergencyAction, "mid quality: emergency cp");
        if (CanUseActionSafelyInFinisher(step, Skills.DaringTouch, freeCP) && CU(craft, step, Skills.DaringTouch))
            return new(Skills.DaringTouch, "mid quality: emergency daring");
        if (CanUseActionSafelyInFinisher(step, Skills.HastyTouch, freeCP) && CU(craft, step, Skills.HastyTouch))
            return new(Skills.HastyTouch, "mid quality: emergency hasty"); // better than nothing i guess...

        // ok, we're out of options - use gs + byregot
        if (step.GreatStridesLeft == 0 && availableCP >= Simulator.GetCPCost(step, Skills.GreatStrides) + 24 && CU(craft, step, Skills.GreatStrides))
            return new(Skills.GreatStrides, "mid quality: emergency gs+byregot");
        if (step.Condition is not Condition.Good and not Condition.Excellent && step.Durability > 10)
        {
            // try baiting good
            if (step.GreatStridesLeft != 1 && step.InnovationLeft != 1 && availableCP >= Simulator.GetCPCost(step, Skills.Observe) + 24 && CU(craft, step, Skills.Observe))
                return new(Skills.Observe, "mid quality: emergency byregot bait good");
            if (cfg.FinisherBaitGoodByregot && step.CarefulObservationLeft > 0 && CU(craft, step, Skills.CarefulObservation))
                return new(Skills.CarefulObservation, "mid quality: emergency byregot bait good");
        }
        return new(Skills.ByregotsBlessing, "mid quality: emergency byregot");
    }

    // CP 不夠再加工、又遇到高品質：闊步在身上，或只有改革而秘訣回來的 CP 仍不夠闊步＋比爾格 ⇒ 這一下就是最好的比爾格。
    // 只有改革、秘訣後付得起闊步＋比爾格時照舊秘訣（量過那種直接放會少做滿）。
    private static bool GoodByregotBeatsTricks(CraftState craft, StepState step, int availableCP)
        => step.Condition is Condition.Good or Condition.Excellent && step.IQStacks > 0
        && (step.GreatStridesLeft > 0 || step.InnovationLeft > 0 && availableCP + 20 < Simulator.GetCPCost(step, Skills.GreatStrides) + Simulator.GetCPCost(step, Skills.ByregotsBlessing))
        && step.Durability > Simulator.GetDurabilityCost(step, Skills.ByregotsBlessing) && availableCP >= Simulator.GetCPCost(step, Skills.ByregotsBlessing)
        && CU(craft, step, Skills.ByregotsBlessing);

    // 刻意不放儉約／長期儉約：這套打法約一半步數不吃耐久、儉約期間又放不了儉約加工，量過的放法全部變差。
    private static Skills SolveMidDurabilityPreQuality(ExpertSolverSettings cfg, CraftState craft, StepState step, int availableCP, bool allowObserveOnLowDura, bool wantProgress)
    {
        // during the mid phase, durability is a serious concern
        if (step.ManipulationLeft > 0 && step.Durability + 5 > craft.CraftDurability)
            return Skills.None; // we're high on dura, doing anything here will waste manip durability

        if (step.Condition == Condition.Pliant || !craft.ConditionFlags.HasFlag(ConditionFlags.Pliant) && !NoPliantRepairWaits(cfg, craft, step))
        {
            // see if we can utilize pliant for manip/mm
            if (step.Durability + 55 + (step.ManipulationLeft > 0 ? 5 : 0) <= craft.CraftDurability && CU(craft, step, Skills.ImmaculateMend))
                return Skills.ImmaculateMend;
            // 只在高效：沒有高效的配方走的是原價補耐久，量過套用會做爛。
            if (Tweaks2(cfg, craft, ConditionTweaks2Rule.PliantImmaculateMend) && step.Condition == Condition.Pliant
                && step.Durability + PliantImmaculateMendMinGain + (step.ManipulationLeft > 0 ? 5 : 0) <= craft.CraftDurability && CU(craft, step, Skills.ImmaculateMend))
                return Skills.ImmaculateMend;
            if (step.ManipulationLeft <= 1 && availableCP >= Simulator.GetCPCost(step, Skills.Manipulation) && CU(craft, step, Skills.Manipulation))
                return Skills.Manipulation;
            if (step.Durability + 30 + (step.ManipulationLeft > 0 ? 5 : 0) <= craft.CraftDurability && availableCP >= Simulator.GetCPCost(step, Skills.MastersMend) && CU(craft, step, Skills.MastersMend))
                return Skills.MastersMend;
            return Skills.None;
        }

        // primed manipulation is a reasonable action too
        // 必要品質＋耐久夠的配方：疊內靜時 96 CP 的原價掌握放太早，CP 才是瓶頸（耐久低的配方量過反而變差）。
        var noEarlyPrimedManip = cfg.RequiredQualityNoEarlyPrimedManip && IsRequiredQualityExpert(craft) && craft.CraftDurability >= NoEarlyPrimedManipMinDurability;
        if (cfg.MidPrimedManipPreQuality && !noEarlyPrimedManip && step.Condition == Condition.Primed && step.ManipulationLeft == 0 && availableCP >= Simulator.GetCPCost(step, Skills.Manipulation) && CU(craft, step, Skills.Manipulation))
            return Skills.Manipulation;

        var criticalDurabilityThreshold = step.Condition != Condition.Sturdy ? 10 : 5;
        if (craft.CraftExpert && step.ManipulationLeft == 0 && step.Durability <= criticalDurabilityThreshold && cfg.MidBaitPliantWithObservePreQuality && craft.ConditionFlags.HasFlag(ConditionFlags.Pliant)
            && LowDurabilityAction(cfg, craft, step, availableCP, wantProgress) is var low && low != Skills.None)
            return low;
        var wantObserveOnLowDura = allowObserveOnLowDura && step.Condition switch
        {
            Condition.Normal or Condition.Good or Condition.GoodOmen or Condition.Primed => true, // these are all 'observable'
            Condition.Malleable => !wantProgress, // this is useless if we don't need more progress
            _ => false
        };
        var lowDurabilityThreshold = wantObserveOnLowDura ? step.ManipulationLeft > 0 ? 20 : 25 : criticalDurabilityThreshold;
        if (step.Durability <= lowDurabilityThreshold)
        {
            // we really need to do something about durability, we don't even have useful actions to perform
            if (step.Condition == Condition.Good && CU(craft, step, Skills.TricksOfTrade))
                return Skills.TricksOfTrade;
            if (step.ManipulationLeft > 0 && CU(craft, step, Skills.Observe))
                return Skills.Observe; // just regen a bit...
            // TODO: consider careful observation to bait pliant - this sounds much worse than using them to try baiting good byregot
            if (cfg.MidBaitPliantWithObservePreQuality && craft.ConditionFlags.HasFlag(ConditionFlags.Pliant) && CU(craft, step, Skills.Observe))
                return Skills.Observe; // try baiting pliant - this will save us 48cp at the cost of ~7+24cp
            if (step.Durability <= criticalDurabilityThreshold && CU(craft, step, Skills.Manipulation))
                return Skills.Manipulation; // bait the bullet and manip on normal
        }

        // we still have some durability left, do nothing...
        return Skills.None;
    }

    private const int NoEarlyPrimedManipMinDurability = 60;

    /// 耐久很低、沒有掌握、原本要觀察等高效（MidBaitPliantWithObservePreQuality）時的替代；None＝照原本流程。
    /// 結實：儉約加工／儉約製作只耗 3 耐久，之後補耐久（多半是巧奪天工）照樣補滿，等於白賺一次內靜或進展。
    /// 其餘（LowDurabilityNoIdleObserve）：不再等高效，長持續放掌握、其他狀態原價補耐久；省步數但多花 CP，量過成功率略降 ⇒ 預設關。
    /// LowDurabilityStuckRepair：同上，但只在耐久低到連儉約加工都放不了時；同樣拿成功率換步數 ⇒ 預設關。
    private static Skills LowDurabilityAction(ExpertSolverSettings cfg, CraftState craft, StepState step, int availableCP, bool wantProgress)
    {
        if (step.Condition == Condition.Sturdy && cfg.LowDurabilitySturdyPrudent)
        {
            var wantIQ = step.IQStacks < 10 && !(wantProgress && cfg.MidFinishProgressBeforeQuality);
            if (wantIQ && step.Durability > Simulator.GetDurabilityCost(step, Skills.PrudentTouch) && availableCP >= Simulator.GetCPCost(step, Skills.PrudentTouch) && CU(craft, step, Skills.PrudentTouch))
                return Skills.PrudentTouch;
            if (wantProgress && step.Durability > Simulator.GetDurabilityCost(step, Skills.PrudentSynthesis) && availableCP >= Simulator.GetCPCost(step, Skills.PrudentSynthesis) && CU(craft, step, Skills.PrudentSynthesis))
                return SafeCraftAction(craft, step, Skills.PrudentSynthesis);
        }
        var stuck = cfg.LowDurabilityStuckRepair && step.Durability <= Simulator.GetDurabilityCost(step, Skills.PrudentTouch);
        if (!cfg.LowDurabilityNoIdleObserve && !stuck)
            return Skills.None;
        if (step.Condition == Condition.Primed && cfg.MidPrimedManipPreQuality && availableCP >= Simulator.GetCPCost(step, Skills.Manipulation) && CU(craft, step, Skills.Manipulation))
            return Skills.Manipulation;
        if (step.Condition is Condition.Pliant or Condition.Good or Condition.Excellent)
            return Skills.None;
        return FullPriceRepair(craft, step, availableCP);
    }

    // 巧奪天工／掌握／精修裡「每 CP 回最多耐久」的那個（掌握算 8 回合共 40）；都付不起回 None。
    private static Skills FullPriceRepair(CraftState craft, StepState step, int availableCP)
    {
        bool Ok(Skills s) => availableCP >= Simulator.GetCPCost(step, s) && CU(craft, step, s);
        var missing = craft.CraftDurability - step.Durability;
        var best = Skills.None;
        double bestRate = 0;
        void Consider(Skills s, int gain)
        {
            if (!Ok(s))
                return;
            var rate = (double)gain / Simulator.GetCPCost(step, s);
            if (rate > bestRate)
                (best, bestRate) = (s, rate);
        }
        Consider(Skills.ImmaculateMend, missing);
        Consider(Skills.Manipulation, 40);
        Consider(Skills.MastersMend, Math.Min(30, missing));
        return best;
    }

    private static Skills SolveMidDurabilityStartQuality(ExpertSolverSettings cfg, CraftState craft, StepState step, int availableCP)
    {
        // when we start doing quality, we do a lot of observes/buffs, so effective dura matters more than actual
        var effectiveDura = step.Durability + step.ManipulationLeft * 5;
        if (effectiveDura > craft.CraftDurability)
            return Skills.None; // we're high on dura, doing anything here will waste manip durability

        if (step.Condition == Condition.Pliant)
        {
            return SolveMidDurabilityQualityPliant(cfg, craft, step, availableCP);
        }

        if (cfg.MidPrimedManipAfterIQ && step.Condition == Condition.Primed && step.ManipulationLeft == 0 && availableCP >= Simulator.GetCPCost(step, Skills.Manipulation) + EstimateCPToUtilizeDurabilityForQuality(effectiveDura, 5) && CU(craft, step, Skills.Manipulation))
        {
            return Skills.Manipulation;
        }

        if (effectiveDura <= 10)
        {
            // we're very low on durability - not enough to even byregot
            // try to recover some, even if we can't utilize it well later - at worst we can do some hasty's
            // we really don't want to waste cp on non-pliant manip/mm, so try exploring some alternatives:
            // - observe and wait for pliant, then do normal half-combos (~31cp to save ~48cp)
            // - inno + finesse - quite expensive cp-wise (600p for 146=18+4*32cp = 4.11p/cp), but slightly more effective than using full-cost manip + focused+observe (450p for 116=96/2+18+2*25cp = 3.88p/cp)
            var freeCP = availableCP - (88 + 18 + 32 + 24); // we need at least this much cp to do a normal mm + inno + gs + byregot
            if (cfg.MidBaitPliantWithObserveAfterIQ && freeCP >= 7 && craft.ConditionFlags.HasFlag(ConditionFlags.Pliant) && CU(craft, step, Skills.Observe))
                return Skills.Observe; // try baiting pliant - this will save us 48cp at the cost of ~7+24cp
            if (freeCP >= 18 + 4 * 32) // inno + 4xfinesse
                return Skills.None;
            // just do a normal manip/mm
            if (step.ManipulationLeft <= 1 && availableCP >= Simulator.GetCPCost(step, Skills.Manipulation) + 24 && CU(craft, step, Skills.Manipulation))
                return Skills.Manipulation;
            if (availableCP >= Simulator.GetCPCost(step, Skills.MastersMend) + 24 && CU(craft, step, Skills.MastersMend))
                return Skills.MastersMend;
        }

        // TODO: consider doing something (baiting?) if effective durability is <= 20 (enough for one half-combo) or 30 (enough for two half-combos)
        return Skills.None;
    }

    private static Skills SolveMidDurabilityQualityPliant(ExpertSolverSettings cfg, CraftState craft, StepState step, int availableCP)
    {
        var effectiveDura = step.Durability + step.ManipulationLeft * 5; // since we are going to use a lot of non-dura actions (buffs/observes), this is what really matters
        // 條件與 CP 判的都是巧奪天工；PliantImmaculateMend 關掉＝照上游原樣回精修。
        if (effectiveDura + 45 <= craft.CraftDurability && availableCP >= Simulator.GetCPCost(step, Skills.ImmaculateMend) + EstimateCPToUtilizeDurabilityForQuality(effectiveDura, 3) && CU(craft, step, Skills.ImmaculateMend))
            return cfg.PliantImmaculateMend ? Skills.ImmaculateMend : Skills.MastersMend;
        // 半價掌握／精修之後要留的 CP 少算一組半套連擊（巧奪天工不變）：只放寬 CP，不放寬耐久溢出（放寬溢出量過是變差）。
        var reserveHalfCombos = cfg.PliantRepairLowerCPReserve && craft.CraftExpert ? 1 : 0;
        if (step.ManipulationLeft <= 1 && availableCP >= Simulator.GetCPCost(step, Skills.Manipulation) + EstimateCPToUtilizeDurabilityForQuality(effectiveDura, 4 - reserveHalfCombos) && CU(craft, step, Skills.Manipulation))
            return Skills.Manipulation;
        if (effectiveDura + 30 <= craft.CraftDurability && availableCP >= Simulator.GetCPCost(step, Skills.MastersMend) + EstimateCPToUtilizeDurabilityForQuality(effectiveDura, 3 - reserveHalfCombos) && CU(craft, step, Skills.MastersMend))
            return Skills.MastersMend;
        return Skills.None;
    }

    private static int EstimateCPToUtilizeDurabilityForQuality(int effectiveDura, int extraHalfCombos)
    {
        var estHalfComboCost = 34; // rough baseline - every 10 extra dura is one half-combo, which requires 34cp (1/2 inno + observe+focused) - TODO: should it also include 1/2 GS?
        var estNumHalfCombosWithCurrentDura = effectiveDura <= 20 ? 0 : (effectiveDura + 9) / 10; // 11-20 dura is 0 half-combos, 21-30 is 1, ...
        var estCPNeededToUtilizeCurrentDura = estHalfComboCost * estNumHalfCombosWithCurrentDura;
        return effectiveDura <= 10 ? 0 : estCPNeededToUtilizeCurrentDura + extraHalfCombos * estHalfComboCost;
    }

    private static Skills SolveMidHighPriorityProgress(ExpertSolverSettings cfg, CraftState craft, StepState step, bool allowIntensive, bool progBeforeQual)
    {
        // high-priority progress actions (exploit conditions)
        if (step.Condition == Condition.Good && allowIntensive && step.Durability > Simulator.GetDurabilityCost(step, Skills.IntensiveSynthesis) && CU(craft, step, Skills.IntensiveSynthesis))
            return Skills.IntensiveSynthesis;

        if (craft.ConditionFlags.HasFlag(ConditionFlags.Malleable) || step.MaterialMiracleActive)
        {
            if (step.TrainedPerfectionAvailable && !HoldTrainedPerfection(cfg, craft) && CU(craft, step, Skills.TrainedPerfection))
                return Skills.TrainedPerfection;
            if (step.TrainedPerfectionActive && step.Condition is not Condition.Malleable && step.ObserveCounter < 2 && CU(craft, step, Skills.Observe))
                return Skills.Observe;
            if (step.TrainedPerfectionActive && CU(craft, step, Skills.Groundwork))
                return Skills.Groundwork;
        }
        if ((progBeforeQual || (step.Condition is Condition.Centered or Condition.Sturdy or Condition.Malleable)) && step.Durability > Simulator.GetDurabilityCost(step, Skills.RapidSynthesis) && !step.TrainedPerfectionActive && CU(craft, step, Skills.RapidSynthesis))
            return Skills.RapidSynthesis;
        return Skills.None;
    }

    private static Skills SolveMidHighPriorityIQ(ExpertSolverSettings cfg, CraftState craft, StepState step, bool allowPrecise, bool allowDaring)
    {
        if (step.Condition is Condition.Good or Condition.Excellent && allowPrecise && step.Durability > Simulator.GetDurabilityCost(step, Skills.PreciseTouch) && CU(craft, step, Skills.PreciseTouch))
            return Skills.PreciseTouch;
        if (step.TrainedPerfectionAvailable && !HoldTrainedPerfection(cfg, craft) && CU(craft, step, Skills.TrainedPerfection))
            return Skills.TrainedPerfection;
        if (step.TrainedPerfectionActive && step.InnovationLeft == 0 && CU(craft, step, Skills.Innovation))
            return Skills.Innovation;
        // 改革已在身上時，高品質坯料加工（宇宙工具 1.75 倍）不輸先放闊步再在通常狀態加工，還省下闊步的 CP。
        if (cfg.GoodPrepUnderTrainedPerfection && step.TrainedPerfectionActive && step.Condition == Condition.Good && step.InnovationLeft > 0 && CU(craft, step, Skills.PreparatoryTouch))
            return Skills.PreparatoryTouch;
        if (step.TrainedPerfectionActive && step.GreatStridesLeft == 0 && CU(craft, step, Skills.GreatStrides))
            return Skills.GreatStrides;
        if (step.GreatStridesLeft > 1 && step.InnovationLeft > 1 && step.Condition is not Condition.Good)
            return Skills.Observe; // try and bait good
        if (step.TrainedPerfectionActive && CU(craft, step, Skills.PreparatoryTouch))
            return Skills.PreparatoryTouch;
        if (allowDaring && CanDaringKeepFinisherDura(craft, step))
            return Skills.DaringTouch;
        if (step.Condition == Condition.Centered && cfg.MidAllowCenteredHasty && step.Durability > Simulator.GetDurabilityCost(step, Skills.DaringTouch) && CU(craft, step, Skills.DaringTouch))
            return Skills.DaringTouch;
        if (step.Condition == Condition.Centered && cfg.MidAllowCenteredHasty && step.Durability > Simulator.GetDurabilityCost(step, Skills.HastyTouch) && CU(craft, step, Skills.HastyTouch))
            return Skills.HastyTouch;
        if (step.Condition == Condition.Sturdy && cfg.MidAllowSturdyPreсise && (step.HeartAndSoulActive || step.HeartAndSoulAvailable) && step.Durability > Simulator.GetDurabilityCost(step, Skills.PreciseTouch))
            return step.HeartAndSoulActive && CU(craft, step, Skills.PreciseTouch) ? Skills.PreciseTouch : Skills.HeartAndSoul;
        if (step.Condition == Condition.Sturdy && step.Durability > Simulator.GetDurabilityCost(step, Skills.HastyTouch))
            return !cfg.MidAllowSturdyHasty ? Simulator.NextTouchCombo(step, craft) : CU(craft, step, Skills.DaringTouch) ? Skills.DaringTouch : Skills.HastyTouch;
        return Skills.None;
    }

    // 工匠的良機在身上時遊戲會把倉促換成冒進;明確回傳冒進,解算器自己的 rollout 才會照冒進模擬。
    // 冒進之後耐久(含下一步掌握回復)仍要 >10,才保證之後還能 Byregot＋收尾。
    private static bool CanDaringKeepFinisherDura(CraftState craft, StepState step)
        => step.ExpedienceLeft > 0
        && step.Durability - Simulator.GetDurabilityCost(step, Skills.DaringTouch) + (step.ManipulationLeft > 0 ? 5 : 0) > 10
        && CU(craft, step, Skills.DaringTouch);

    // see if we can do gs+inno+byregot right now to get to the quality goal
    private static Recommendation SolveFinishQuality(CraftState craft, StepState step, int availableCP, int qualityTarget)
    {
        if (step.IQStacks == 0)
            return new(Skills.None, "fq: no iq"); // we can't even byregot now...

        var missingQuality = qualityTarget - step.Quality;
        if (missingQuality <= 0)
            return new(Skills.None, "fq: at cap"); // we're already at cap

        var byregotDura = Simulator.GetDurabilityCost(step, Skills.ByregotsBlessing);
        var byregotCP = Simulator.GetCPCost(step, Skills.ByregotsBlessing);
        if (step.Durability <= byregotDura || availableCP < byregotCP)
            return new(Skills.None, "fq: no cp/dura"); // can't use

        var byregotQuality = Simulator.CalculateQuality(craft, step, Skills.ByregotsBlessing);
        if (missingQuality <= byregotQuality && CU(craft, step, Skills.ByregotsBlessing))
            return new(Skills.ByregotsBlessing, "fq: immediate"); // byregot now to complete the craft

        if (step.GreatStridesLeft > 1 && step.InnovationLeft == 0 && availableCP >= Simulator.GetCPCost(step, Skills.Innovation) + 24)
        {
            // try [gs]+inno+byregot
            var adjBuffMod = (1 + 0.1f * step.IQStacks) * 2.5f;
            float effPotency = (100 + 20 * step.IQStacks) * adjBuffMod;
            float condMod = step.Condition != Condition.GoodOmen ? 1 : craft.SplendorCosmic ? 1.75f : 1.5f;
            var adjQuality = (int)(Simulator.BaseQuality(craft) * condMod * effPotency / 100);
            if (missingQuality <= adjQuality && CU(craft, step, Skills.Innovation))
                return new(Skills.Innovation, "fq: inno->byregot");
        }
        else if (step.GreatStridesLeft == 0 && availableCP >= Simulator.GetCPCost(step, Skills.GreatStrides) + 24)
        {
            // try gs+byregot
            var adjBuffMod = (1 + 0.1f * step.IQStacks) * (step.InnovationLeft > 1 ? 2.5f : 2.0f);
            float effPotency = (100 + 20 * step.IQStacks) * adjBuffMod;
            float condMod = step.Condition != Condition.GoodOmen ? 1 : craft.SplendorCosmic ? 1.75f : 1.5f;
            var adjQuality = (int)(Simulator.BaseQuality(craft) * condMod * effPotency / 100);
            if (missingQuality <= adjQuality && CU(craft, step, Skills.GreatStrides))
                return new(Skills.GreatStrides, "fq: gs->byregot");

            if (step.InnovationLeft <= 1 && availableCP >= Simulator.GetCPCost(step, Skills.GreatStrides) + 18 + 24)
            {
                // try gs+inno+byregot
                adjBuffMod = (1 + 0.1f * step.IQStacks) * 2.5f;
                effPotency = (100 + 20 * step.IQStacks) * adjBuffMod;
                // condmod is always 1
                adjQuality = (int)(Simulator.BaseQuality(craft) * effPotency / 100);
                if (missingQuality <= adjQuality && CU(craft, step, Skills.GreatStrides))
                    return new(Skills.GreatStrides, "fq: gs->inno->byregot");
            }
        }

        return new(Skills.None, "fq: not enough"); // byregot is not enough
    }

    private static Skills SolveFinishProgress(ExpertSolverSettings cfg, CraftState craft, StepState step, bool qualityDone)
    {
        // 品質已達標、一次作業就能完成(耐久允許)時直接收尾:這時任何條件動作(高效掌握、秘訣…)都只是多花一步。
        // 品質未達標時不走這條:高品質的秘訣回來的 CP 可能還夠放一次比爾格。
        if (qualityDone)
            foreach (var finisher in FinisherSynths)
                if (CanUseSynthForFinisher(craft, step, finisher) && step.Progress + Simulator.CalculateProgress(craft, step, finisher) >= craft.CraftProgress && CU(craft, step, finisher))
                    return finisher;

        // we have some options to finish the progress:
        // - rapid spam is efficient, but can fail - we use it if we can't do a guaranteed finish
        // - prudent can be thought of converting 11cp into 5 dura, which is less efficient than baiting pliant (which is random to an extent), but more efficient than normal manip
        // current algo:
        // - if we get pliant and have enough cp to do 4 observe+focused after that, we use it
        // - otherwise as long as we have cp, we use most efficient actions; we observe if we're low on dura, trying to bait better conditions
        // - if we're out of cp, we spam rapid, and then finish with careful/basic
        // TODO: veneration outside pliant/good-omen
        // TODO: primed? probably quite pointless at this point...
        if (step.Condition is Condition.Good or Condition.Excellent)
        {
            if (CanUseSynthForFinisher(craft, step, Skills.IntensiveSynthesis) && CU(craft, step, Skills.IntensiveSynthesis))
                return Skills.IntensiveSynthesis;
            if (CU(craft, step, Skills.TricksOfTrade))
                return Skills.TricksOfTrade;
        }

        if (step.Condition == Condition.Pliant)
        {
            if (step.ManipulationLeft <= 1 && step.RemainingCP >= 48 + 4 * 12 && CU(craft, step, Skills.Manipulation))
                return Skills.Manipulation;
            if (step.Durability + 30 + (step.ManipulationLeft > 0 ? 5 : 0) <= craft.CraftDurability && step.RemainingCP >= 44 + 3 * 12 && CU(craft, step, Skills.MastersMend))
                return Skills.MastersMend;
            if (step.RemainingCP >= Simulator.GetCPCost(step, Skills.Veneration) && step.VenerationLeft <= 1 && CU(craft, step, Skills.Veneration))
                return Skills.Veneration; // good use of pliant
            if (CanUseSynthForFinisher(craft, step, Skills.PrudentSynthesis) && CU(craft, step, Skills.PrudentSynthesis))
                return Skills.PrudentSynthesis; // biggest cp cost synth
            // nothing good to use pliant for...
        }

        if (cfg.FinishRepairDurability && craft.CraftExpert && qualityDone && FinishRepairAction(craft, step) is var repair && repair != Skills.None)
            return repair;

        if (step.Condition == Condition.GoodOmen && step.RemainingCP >= Simulator.GetCPCost(step, Skills.Veneration) + 6 && step.VenerationLeft <= 1 && CU(craft, step, Skills.Veneration))
        {
            return Skills.Veneration; // we'll use intensive next...
        }

        // TODO: prioritize rapid during centered?..
        //if (step.Condition is Condition.Centered && step.Durability > Simulator.GetDurabilityCost(step, Skills.RapidSynthesis))
        //    return Skills.RapidSynthesis; // use centered condition

        // best possible use of malleable is hs+intensive - but only bother if careful won't suffice
        if (step.Condition == Condition.Malleable && CanUseSynthForFinisher(craft, step, Skills.IntensiveSynthesis) && (step.HeartAndSoulAvailable || step.HeartAndSoulActive) && step.Progress + Simulator.CalculateProgress(craft, step, step.RemainingCP >= 7 ? Skills.CarefulSynthesis : Skills.BasicSynthesis) < craft.CraftProgress)
            return step.HeartAndSoulActive && CU(craft, step, Skills.IntensiveSynthesis) ? Skills.IntensiveSynthesis : Skills.HeartAndSoul;

        if (step.Condition is Condition.Normal or Condition.Pliant or Condition.Centered or Condition.Primed && step.ManipulationLeft > 0 && step.Durability <= 10 && step.RemainingCP >= Simulator.GetCPCost(step, Skills.Observe) + 5 && CU(craft, step, Skills.Observe))
            return Skills.Observe; // regen a bit of dura and use focused

        if (CanUseSynthForFinisher(craft, step, Skills.CarefulSynthesis) && CU(craft, step, Skills.CarefulSynthesis))
            return Skills.CarefulSynthesis;

        if (CanUseSynthForFinisher(craft, step, Skills.PrudentSynthesis) && CU(craft, step, Skills.PrudentSynthesis))
            return Skills.PrudentSynthesis;

        // we're out of cp, use rapids if we have some dura left
        if (Simulator.GetDurabilityCost(step, Skills.RapidSynthesis) < step.Durability && CU(craft, step, Skills.RapidSynthesis))
            return Skills.RapidSynthesis;

        // and we're out of dura - finish craft with basic if it's ok, otherwise try rapid
        if (step.Progress + Simulator.CalculateProgress(craft, step, Skills.BasicSynthesis) >= craft.CraftProgress)
            return Skills.BasicSynthesis;

        // try to finish with hs+intensive
        if (step.RemainingCP >= Simulator.GetCPCost(step, Skills.IntensiveSynthesis) && (Simulator.CanUseAction(craft, step, Skills.IntensiveSynthesis) || step.HeartAndSoulAvailable))
            return Simulator.CanUseAction(craft, step, Skills.IntensiveSynthesis) ? Skills.IntensiveSynthesis : Skills.HeartAndSoul;

        // just pray
        return Skills.RapidSynthesis;
    }

    /// 收尾：每次製作都是 180% 的模範（7 CP／10 耐久）或儉約（18 CP／5 耐久），最後一下可以把耐久用到見底；
    /// 不補做不完、而「補 r 次精修＋最省 CP 的製作組合」的總 CP 付得起時，回精修；否則 None（照原本流程）。
    private static Skills FinishRepairAction(CraftState craft, StepState step)
    {
        var perSynth = Simulator.CalculateProgress(craft, step, Skills.CarefulSynthesis);
        if (perSynth <= 0 || !CU(craft, step, Skills.MastersMend))
            return Skills.None;
        var synths = (craft.CraftProgress - step.Progress + perSynth - 1) / perSynth;
        var regen = 5 * Math.Min(step.ManipulationLeft, synths - 1);
        int MinFinishCP(int repairs)
        {
            // 現在這一下精修只補到耐久上限；之後的精修等耐久夠低才放，算滿 30。
            var dura = repairs == 0 ? step.Durability : Math.Min(craft.CraftDurability, step.Durability + 30) + 30 * (repairs - 1);
            var best = int.MaxValue;
            for (var prudent = 0; prudent < synths; ++prudent)
                if (dura + regen - 10 * (synths - 1 - prudent) - 5 * prudent > 0)
                    best = Math.Min(best, 7 * (synths - prudent) + 18 * prudent + Simulator.GetCPCost(step, Skills.MastersMend) * repairs);
            return best;
        }
        if (MinFinishCP(0) <= step.RemainingCP)
            return Skills.None;
        for (var repairs = 1; repairs <= 3; ++repairs)
            if (MinFinishCP(repairs) <= step.RemainingCP)
                return Skills.MastersMend;
        return Skills.None;
    }

    private static readonly Skills[] FinisherSynths = [Skills.CarefulSynthesis, Skills.BasicSynthesis, Skills.PrudentSynthesis];
    private static readonly Skills[] GoodTouchesBeforeTrainedPerfection = [Skills.PreparatoryTouch, Skills.PreciseTouch];

    private static bool CanUseSynthForFinisher(CraftState craft, StepState step, Skills action)
        => step.RemainingCP >= Simulator.GetCPCost(step, action) && (step.Durability > Simulator.GetDurabilityCost(step, action) || step.Progress + Simulator.CalculateProgress(craft, step, action) >= craft.CraftProgress);

    private static bool CanUseActionSafelyInFinisher(StepState step, Skills action, int availableCP)
    {
        var duraCost = Simulator.GetDurabilityCost(step, action);
        return step.Durability > duraCost && step.Durability + 5 * step.ManipulationLeft - duraCost > 10 && availableCP >= Simulator.GetCPCost(step, action);
    }

    public static Skills SafeCraftAction(CraftState craft, StepState step, Skills action) => Simulator.WillFinishCraft(craft, step, action) ? Skills.FinalAppraisal : action;

    // try to use tricks, if needed use h&s
    public static Skills EmergencyRestoreCP(ExpertSolverSettings cfg, CraftState craft, StepState step)
    {
        if (Simulator.CanUseAction(craft, step, Skills.TricksOfTrade))
            return Skills.TricksOfTrade;
        if (step.HeartAndSoulAvailable && CU(craft, step, Skills.HeartAndSoul))
            return Skills.HeartAndSoul;
        if (cfg.EmergencyCPBaitGood && step.CarefulObservationLeft > 0 && CU(craft, step, Skills.CarefulObservation))
            return Skills.CarefulObservation; // try baiting good?..
        return Skills.None;
    }

    private static bool CU(CraftState craft, StepState step, Skills skill) => Simulator.CanUseAction(craft, step, skill);
}
