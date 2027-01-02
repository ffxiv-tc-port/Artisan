using Artisan.Autocraft;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using ECommons.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.CraftingLogic;

// monitors crafting state changes and provides recommendation based on assigned solver algorithm
// TODO: toasts etc should be moved outside - this should provide events instead
public static class CraftingProcessor
{
    public static Solver.Recommendation NextRec => _nextRec;
    public static SolverRef ActiveSolver = new("");

    public delegate void SolverStartedDelegate(Lumina.Excel.Sheets.Recipe recipe, SolverRef solver, CraftState craft, StepState initialStep);
    public static event SolverStartedDelegate? SolverStarted;

    public delegate void SolverFailedDelegate(Lumina.Excel.Sheets.Recipe recipe, string reason);
    public static event SolverFailedDelegate? SolverFailed; // craft started, but solver couldn't

    public delegate void SolverFinishedDelegate(Lumina.Excel.Sheets.Recipe recipe, SolverRef solver, CraftState craft, StepState finalStep);
    public static event SolverFinishedDelegate? SolverFinished;

    public delegate void RecommendationReadyDelegate(Lumina.Excel.Sheets.Recipe recipe, SolverRef solver, CraftState craft, StepState step, Solver.Recommendation recommendation);
    public static event RecommendationReadyDelegate? RecommendationReady;

    public static List<ISolverDefinition> SolverDefinitions = new();
    private static Solver? _activeSolver; // solver for current or expected crafting session
    private static uint? _expectedRecipe; // non-null and equal to recipe id if we've requested start of a specific craft (with a specific solver) and are waiting for it to start
    private static Solver.Recommendation _nextRec;
    // 宇宙連續製作任務這一場：開工時的奇蹟之材次數、這場有沒有用；收工記一行 Information（不是連續製作＝Chain 為 default）。
    private static (SheetExtensions.MissionChain Chain, uint StartCharges, bool Used) _mmChain;

    public static void Setup()
    {
        SolverDefinitions.Add(new StandardSolverDefinition());
        SolverDefinitions.Add(new ProgressOnlySolverDefinition());
        SolverDefinitions.Add(new ExpertSolverDefinition());
        SolverDefinitions.Add(new MacroSolverDefinition());
        SolverDefinitions.Add(new ScriptSolverDefinition());
        SolverDefinitions.Add(new RaphaelSolverDefintion());
        SolverDefinitions.Add(new SirenSolverDefinition());

        Crafting.CraftStarted += OnCraftStarted;
        Crafting.CraftAdvanced += OnCraftAdvanced;
        Crafting.CraftFinished += OnCraftFinished;
    }

    public static void Dispose()
    {
        Crafting.CraftStarted -= OnCraftStarted;
        Crafting.CraftAdvanced -= OnCraftAdvanced;
        Crafting.CraftFinished -= OnCraftFinished;
    }

    public static IEnumerable<ISolverDefinition.Desc> GetAvailableSolversForRecipe(CraftState craft, bool returnUnsupported, Type? skipSolver = null)
    {
        foreach (var solver in SolverDefinitions)
        {
            if (solver.GetType() == skipSolver)
                continue;

            foreach (var f in solver.Flavours(craft))
            {
                if (returnUnsupported || f.UnsupportedReason.Length == 0)
                {
                    yield return f;
                }
            }
            yield return default;
        }
    }

    // 每幀路徑（配方選項、清單編輯器、模擬提示）會走到：不用 Find／Where，免得每次配置委派與閉包；答案同樣是第一個相符。
    private static ISolverDefinition? FindDefinition(string type)
    {
        for (var i = 0; i < SolverDefinitions.Count; i++)
        {
            if (SolverDefinitions[i].GetType().FullName == type)
                return SolverDefinitions[i];
        }
        return null;
    }

    public static ISolverDefinition.Desc? FindSolver(CraftState craft, string type, int flavour)
    {
        var solver = type.Length > 0 ? FindDefinition(type) : null;
        if (solver == null)
            return null;

        foreach (var f in solver.Flavours(craft))
        {
            if (f.Flavour == flavour)
                return f;
        }
        return null;
    }

    public static ISolverDefinition.Desc GetSolverForRecipe(RecipeConfig? recipeConfig, CraftState craft)
    {
        // 子選項：指定 Raphael 的配方 SirenCraft 支援就改用它。只在這裡判斷、不改寫設定檔；臨時解算器照舊優先。
        if (recipeConfig is { TempSolverType.Length: 0 } && SirenSolverDefinition.ReplacesRaphael(recipeConfig)
            && SirenSolverDefinition.AutoPick(craft) is { } sirenOverRaphael)
            return sirenOverRaphael;

        var s = FindSolver(craft, recipeConfig?.CurrentSolverType ?? "", recipeConfig?.CurrentSolverFlavour ?? 0);
        if (s != null)
            return s.Value;

        // The recipe has a solver explicitly assigned, but that definition currently offers no matching
        // flavour. Falling through to MaxBy(Priority) would swap in the standard solver silently, so gate that
        // behind the setting, keeping the Def pointing at the real definition so CreateSolver() cannot null-deref.
        // ⚠️ FallbackToStandardAllowed 不只看使用者那個開關:由 IPC 驅動的製作(ICE)一律不准降級。
        // 🔴 這裡要看**生效中**的解算器(CurrentSolverType),不是設定檔裡的 SolverType:臨時解算器正是 IPC 設進來的,用 SolverType 會讓它不可用時繞過這個閘門。
        var configuredType = recipeConfig?.CurrentSolverType ?? "";
        if (configuredType.Length > 0 && !RaphaelCache.FallbackToStandardAllowed)
        {
            var configuredDef = FindDefinition(configuredType);
            if (configuredDef != null)
                return new ISolverDefinition.Desc(configuredDef, recipeConfig?.CurrentSolverFlavour ?? 0, 0,
                    "(assigned solver unavailable)".Loc(),
                    "The solver assigned to this recipe is not available right now.".Loc());
        }

        if (configuredType.Length == 0 && SirenSolverDefinition.AutoPick(craft) is { } siren)
            return siren;

        if (configuredType.Length == 0 && CosmicRaphaelGate.PreferRaphael(craft) is { } raphael)
            return raphael;

        // 單趟取第一個 Priority 最大的（分隔用的 default 也參與比較），與 Count() > 0 再 MaxBy 同一個答案，
        // 只是每個定義的 Flavours 少走一遍；一個都沒有時回 default。
        var best = default(ISolverDefinition.Desc);
        var any = false;
        foreach (var d in GetAvailableSolversForRecipe(craft, false))
        {
            if (!any || d.Priority > best.Priority)
            {
                best = d;
                any = true;
            }
        }
        return best;
    }

    private static uint _progressOnlyNoticed;

    /// <summary>清單目前這一列要求只做進展（<see cref="CraftingLists.NqProgressOnly"/>）時回只做進展解算器，否則 null。蓋過配方自己指定的解算器。</summary>
    private static ISolverDefinition.Desc? ProgressOnlyForListRow(CraftState craft)
    {
        if (!CraftingLists.NqProgressOnly.ForCurrentListRow(craft))
            return null;

        foreach (var def in SolverDefinitions)
        {
            if (def is not ProgressOnlySolverDefinition)
                continue;
            foreach (var f in def.Flavours(craft))
            {
                if (_progressOnlyNoticed != craft.RecipeId)
                {
                    _progressOnlyNoticed = craft.RecipeId;
                    var (why, option) = craft.Recipe.CanQuickSynth
                        ? ("勾了簡易製作、但還沒做過不能簡易製作", "簡易製作此物品")
                        : ("設成只做進展", "這個物品只做進展、不衝品質");
                    DuoLog.Information($"Artisan：清單裡的「{craft.Recipe.ItemResult.Value.Name.ToDalamudString().TextValue}」{why}，這次用一般製作且不衝品質（解算器設定不會套用）。要做 HQ 請到清單的配方選項取消勾選「{option}」。");
                }
                return f;
            }
        }
        return null;
    }

    private static void OnCraftStarted(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState initialStep, bool trial)
    {
        Svc.Log.Debug($"[CProc] OnCraftStarted #{recipe.RowId} '{recipe.ItemResult.Value.Name.ToDalamudString()}' (trial={trial}) (cosmic={craft.IsCosmic}) (IQ={craft.InitialQuality}) (PQ={craft.CraftProgress}/{craft.CraftQualityMax})");
        if (_expectedRecipe != null && _expectedRecipe.Value != recipe.RowId)
        {
            Svc.Log.Error($"Unexpected recipe started: expected {_expectedRecipe}, got {recipe.RowId}");
            _activeSolver = null; // something wrong has happened
            ActiveSolver = new("");
        }
        _expectedRecipe = null;
        // we don't want any solvers running with broken gear
        if (RepairManager.GetMinEquippedPercent() == 0)
        {
            SolverFailed?.Invoke(recipe, "You have broken gear");
            _activeSolver = null;
            ActiveSolver = new("");
            return;
        }

        if (_activeSolver == null)
        {
            // if we didn't provide an explicit solver, create one - but make sure if we have manually assigned one, it is actually supported
            var recipeConfig = P.Config.RecipeConfigs.GetValueOrDefault(recipe.RowId);
            var autoSolver = (trial ? null : ProgressOnlyForListRow(craft)) ?? GetSolverForRecipe(recipeConfig, craft);
            // 有必要品質的配方：開工前的閘門擋不到的入口（遊戲原生按鈕、接手關閉時）在這裡補判；試作不耗素材，不判。
            if (!trial && RequiredQualityGate.Applies(craft))
            {
                var verdict = RequiredQualityGate.Evaluate(recipeConfig, craft, RaphaelCache.InProgress(craft));
                if (verdict.Kind is RequiredQualityGate.Kind.WaitForRaphael or RequiredQualityGate.Kind.Blocked)
                {
                    SolverFailed?.Invoke(recipe, verdict.Reason);
                    ActiveSolver = new("");
                    return;
                }
                if (verdict.Reason.Length > 0)
                    RequiredQualityGate.NoticeOnce(craft, verdict);
                autoSolver = verdict.Solver;
            }
            if (!trial)
                CosmicRaphaelGate.NoticeAtStart(recipeConfig, craft, autoSolver);
            if (autoSolver.UnsupportedReason.Length > 0)
            {
                SolverFailed?.Invoke(recipe, autoSolver.UnsupportedReason);
                return;
            }
            _activeSolver = autoSolver.CreateSolver(craft);
            if (_activeSolver == null)
            {
                // GetSolverForRecipe returns default when nothing at all is available, and CreateSolver on a
                // default Desc returns null. Everything below dereferences _activeSolver unconditionally, so
                // without this the craft starts and then throws NRE out of the framework update.
                SolverFailed?.Invoke(recipe, "No solver is available for this craft.".Loc());
                ActiveSolver = new("");
                return;
            }
            var solverName = autoSolver.Name;
            // 精確型別：只換掉「專家解算器本身」（含 ICE 指定的臨時解算器），不換包著它的其他解算器。Information：要使用者回報的診斷。
            if (!trial && _activeSolver.GetType() == typeof(Solvers.ExpertSolver))
            {
                var plan = RequiredQualityPlan.TryCreate(craft, initialStep, out var planNote, out var planFallback);
                if (planNote.Length > 0)
                    Svc.Log.Information($"[ExpertSolver] {planNote}");
                RequiredQualityPlan.NoticeFallbackOnce(craft, planFallback);
                if (plan != null)
                {
                    _activeSolver = plan;
                    solverName = "?? (fixed Raphael plan)".Loc(autoSolver.Name);
                }
                else
                {
                    var targeted = RequiredQualityPlan.TryCreateForQualityTarget(craft, initialStep, out var targetNote, out var targetPercent);
                    if (targetNote.Length > 0)
                        Svc.Log.Information($"[ExpertSolver] {targetNote}");
                    if (targeted != null)
                    {
                        _activeSolver = targeted;
                        solverName = targeted is Solvers.RequiredQualityPlanSolver
                            ? "?? (fixed Raphael plan)".Loc(autoSolver.Name)
                            : "?? (quality target ??%)".Loc(autoSolver.Name, targetPercent);
                    }
                    else if (RequiredQualityPlan.TryCreateCosmicExpertMacro(craft, initialStep, out var cosmicNote, out var cosmicFallback) is var cosmic
                        && (cosmicNote.Length > 0 || cosmic != null))
                    {
                        if (cosmicNote.Length > 0)
                            Svc.Log.Information($"[ExpertSolver] {cosmicNote}");
                        RequiredQualityPlan.NoticeCosmicFallbackOnce(craft, cosmicFallback);
                        if (cosmic != null)
                        {
                            _activeSolver = cosmic;
                            solverName = "?? (fixed Raphael plan)".Loc(autoSolver.Name);
                        }
                    }
                }
            }
            else if (!trial && RequiredQualityPlan.DescribeIgnoredQualityTarget(craft, autoSolver.Name) is { Length: > 0 } ignoredTarget)
                Svc.Log.Information($"[ExpertSolver] {ignoredTarget}");
            ActiveSolver = new(solverName, _activeSolver);
            // 這場照用快取的解；後置進展下求的解在背景再求一份不後置的，比較好就下一場起換掉。
            if (autoSolver.Def is RaphaelSolverDefintion)
                ECommons.GenericHelpers.Safe(() => RaphaelCache.TryQueueBackgroundSolve(craft));
        }

        if (_activeSolver is ICraftValidator validator)
        {
            Svc.Log.Information("Validation");
            var validation = validator.Validate(craft);
            if (!validation)
            {
                SolverFailed?.Invoke(recipe, "You have mismatched stats");
                _activeSolver = null;
                ActiveSolver = new("");
                return;
            }
        }

        SolverStarted?.Invoke(recipe, ActiveSolver, craft, initialStep);

        _mmChain = craft.MissionHasMaterialMiracle && !trial ? (recipe.MissionChainOf(), initialStep.MaterialMiracleCharges, false) : default;
        _nextRec = SolveLive(craft, initialStep);
        LogGambleNote();
        var shown = Shown(_activeSolver);
        // 奇蹟之材的閘門判定在上面那一行就跑完了。**在這裡**記 log 而不是在解算器內部,是因為
        // 同一個解算器也被配方視窗的提示取樣器拿去跑上百次模擬(見 SolverHintSampler),
        // 在裡面記會把 log 洗掉;而這裡保證是實機的那一場製作。
        // Information 級:要使用者回報的診斷。
        if (shown is Solvers.MaterialMiracleSolver mmSolver && mmSolver.ConsumeGateExplanation() is { Length: > 0 } mmWhy)
            Svc.Log.Information($"[MaterialMiracle] {mmWhy}");
        if (shown is Solvers.ExpertSolver and not Solvers.QualityTargetExpertSolver && Solvers.ExpertSolver.ExplainRules(P.Config.ExpertSolverConfig, craft, initialStep) is { Length: > 0 } expertWhy)
            Svc.Log.Information($"[ExpertSolver] {expertWhy}");
        if (_activeSolver is Solvers.RequiredQualityPlanSolver startPlan && startPlan.ConsumeAdjustment() is { Length: > 0 } startAdjust)
            Svc.Log.Information($"[ExpertSolver] {startAdjust}");
        if (Simulator.CannotUseAction(craft, initialStep, _nextRec.Action, out string reason))
            DuoLog.Error($"Unable to use {_nextRec.Action.NameOfAction()}: {reason}");
        if (_nextRec.Action != Skills.None)
            RecommendationReady?.Invoke(recipe, ActiveSolver, craft, initialStep, _nextRec);
    }

    // 收尾改精密製作在這裡套（不在解算器內）；換了就記一行 Information：要使用者回報的診斷，一場最多一行（換完製作就結束）。
    private static Solver.Recommendation SolveLive(CraftState craft, StepState step)
    {
        var rec = _activeSolver!.SolveForCraftNoting(craft, step, out var replaced);
        if (replaced != Skills.None)
            Svc.Log.Information(DelicateFinisher.Describe(craft, step, replaced));
        return rec;
    }

    private static Solvers.MacroSolver? MacroOf(Solver? s) => Solver.Innermost(s) as Solvers.MacroSolver;

    // 衝滿品質那層照 Raphael 走時，底下那條鏈的說明照舊記；換成專家解算器後由它自己的說明交代。只拆這一層：下面的奇蹟之材層要留著記它的說明。
    private static Solver? Shown(Solver? s) => s is Solvers.FullQualityGambleSolver ? s.Inner : s;

    // Information 級：要使用者回報的診斷（換不換、為什麼），一場一行。
    private static void LogGambleNote()
    {
        if (_activeSolver is Solvers.FullQualityGambleSolver g && g.ConsumeNote() is { Length: > 0 } why)
            Svc.Log.Information($"[Raphael 衝滿品質] {why}");
    }

    // Information 級：要使用者回報的診斷（連續製作任務每件一行：奇蹟之材給了哪件、結果品質）。
    private static void LogMaterialMiracleChain(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState finalStep, bool cancelled)
    {
        var (chain, start, used) = _mmChain;
        _mmChain = default;
        if (chain == default || !chain.IsIntermediate(recipe.RowId) && !chain.IsFinal(recipe.RowId))
            return;
        var cap = craft.QualityCeiling;
        var full = finalStep.Quality >= cap;
        var cfg = P.Config.ExpertSolverConfig;
        var useMiracle = Solver.Innermost(_activeSolver) is Solvers.SirenSolver ? P.Config.UseMaterialMiracle : cfg.UseMaterialMiracle;
        string what, result;
        if (chain.IsIntermediate(recipe.RowId))
        {
            what = $"中間素材 {recipe.RowId}：奇蹟之材" + (used ? "用在這件" : start > 0 && useMiracle && cfg.SaveMaterialMiracleForFinal ? "留給後面的成品" : "沒用");
            result = full ? "滿品質" : "不滿（中間素材必要品質是滿品質＝製作失敗）";
        }
        else
        {
            what = $"成品 {recipe.RowId}：奇蹟之材" + (used ? "用在這件" : "沒用");
            result = $"{100.0 * finalStep.Quality / Math.Max(1, cap):F1}%" + (full ? "，滿品質" : "");
        }
        Svc.Log.Information($"[MaterialMiracle] 連續製作任務 {chain.MissionId} {what}（開工時剩 {start} 次，解算器 {ActiveSolver.Name}）；結果品質 {finalStep.Quality}/{cap}（{result}）" + (cancelled ? "，已取消" : ""));
    }

    private static void OnCraftAdvanced(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState step)
    {
        Svc.Log.Debug($"[CProc] OnCraftAdvanced #{recipe.RowId} (solver={ActiveSolver.Name}): {step}");
        if (_activeSolver == null)
            return;
        if (step.PrevComboAction == Skills.MaterialMiracle || step.MaterialMiracleActive)
            _mmChain.Used = true;
        if (_nextRec.Action != Skills.None && _nextRec.Action != step.PrevComboAction)
            Svc.Log.Warning($"Previous action was different from recommendation: recommended {_nextRec.Action}, used {step.PrevComboAction}");

        _nextRec = SolveLive(craft, step);
        LogGambleNote();
        var shown = Shown(_activeSolver);
        // 標準解算器的「奇蹟之材期間要不要交給專家解算器代打」閘門是在製作**中途**(buff 生效那一步)
        // 才跑的,所以不能像 MaterialMiracleSolver 那樣只在 OnCraftStarted 讀一次。
        // 讀走即清 ⇒ 一場製作只會印一行。Information 級:要使用者回報的診斷。
        if (_activeSolver is Solvers.StandardSolver stdSolver && stdSolver.ConsumeGateExplanation() is { Length: > 0 } stdWhy)
            Svc.Log.Information($"[MaterialMiracle] {stdWhy}");
        if (shown is Solvers.MaterialMiracleSolver mmSolver && mmSolver.ConsumeGateExplanation() is { Length: > 0 } mmWhy)
            Svc.Log.Information($"[MaterialMiracle] {mmWhy}");
        if (shown is Solvers.MaterialMiracleSolver { Inner: Solvers.OpportunisticSolver opp } && opp.ConsumeRescueNote() is { Length: > 0 } rescue)
            Svc.Log.Information($"[Raphael 保進展] {rescue}");
        if (shown is Solvers.ExpertSolver and not Solvers.QualityTargetExpertSolver && Solvers.ExpertSolver.ExplainRules(P.Config.ExpertSolverConfig, craft, step) is { Length: > 0 } expertWhy)
            Svc.Log.Information($"[ExpertSolver] {expertWhy}");
        if (_activeSolver is Solvers.RequiredQualityPlanSolver planSolver && planSolver.ConsumeNote() is { Length: > 0 } planWhy)
            Svc.Log.Information($"[ExpertSolver] {planWhy}");
        if (_activeSolver is Solvers.RequiredQualityPlanSolver adaptSolver && adaptSolver.ConsumeAdjustment() is { Length: > 0 } adjust)
            Svc.Log.Information($"[ExpertSolver] {adjust}");
        if (_activeSolver is Solvers.RequiredQualityPlanSolver hsPlan && hsPlan.ConsumeHeartAndSoulSkip() is { Length: > 0 } hsPlanSkip)
            Svc.Log.Information($"[ExpertSolver] {hsPlanSkip}");
        if (MacroOf(shown) is { } macroSolver && macroSolver.ConsumeHeartAndSoulSkip(_nextRec.Action) is { Length: > 0 } hsSkip)
            Svc.Log.Information($"[Macro] {hsSkip}");
        Svc.Log.Debug($"Next rec is: {_nextRec.Action}");
        if (Simulator.CannotUseAction(craft, step, _nextRec.Action, out string reason))
            DuoLog.Error($"Unable to use {_nextRec.Action.NameOfAction()}: {reason}");
        if (_nextRec.Action != Skills.None)
            RecommendationReady?.Invoke(recipe, ActiveSolver, craft, step, _nextRec);
    }

    private static void OnCraftFinished(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState finalStep, bool cancelled)
    {
        Svc.Log.Debug($"[CProc] OnCraftFinished #{recipe.RowId} (cancel={cancelled}, solver={ActiveSolver.Name}): {finalStep}");
        if (_activeSolver == null)
            return;
        if (!cancelled && _nextRec.Action != Skills.None && _nextRec.Action != finalStep.PrevComboAction)
            Svc.Log.Warning($"Previous action was different from recommendation: recommended {_nextRec.Action}, used {finalStep.PrevComboAction}");

        LogMaterialMiracleChain(recipe, craft, finalStep, cancelled);
        SolverFinished?.Invoke(recipe, ActiveSolver, craft, finalStep);
        _activeSolver = null;
        ActiveSolver = new("");
        _nextRec = new();
    }
}
