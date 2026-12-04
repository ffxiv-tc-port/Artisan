using Artisan.CraftingLists;
using ECommons.DalamudServices;
using System;
using ECommons.LanguageHelpers;
using System.Collections.Generic;
using System.Linq;
using Condition = Artisan.CraftingLogic.CraftData.Condition;
using Skills = Artisan.RawInformation.Character.Skills;

namespace Artisan.CraftingLogic.Solvers;

public class MacroSolverDefinition : ISolverDefinition
{
    public string MouseoverDescription { get; set; } = "This is the equivalent of an in-game macro, with less restrictions.".Loc();

    public IEnumerable<ISolverDefinition.Desc> Flavours(CraftState craft)
    {
        foreach (var m in P.Config.MacroSolverConfig.Macros)
        {
            if (m.Steps.Count == 0) continue;

            var statsOk = m.Options.MinCraftsmanship <= craft.StatCraftsmanship && m.Options.MinControl <= craft.StatControl && m.Options.MinCP <= craft.StatCP;
            yield return new(this, m.ID, 0, "Macro: ??".Loc(m.Name), statsOk ? "" : "You do not meet the minimum stats for this macro".Loc());
        }
    }

    public Solver Create(CraftState craft, int flavour) => new MacroSolver(P.Config.MacroSolverConfig.FindMacro(flavour) ?? new(), craft);
}

public class MacroSolver : Solver, ICraftValidator
{
    private MacroSolverSettings.Macro _macro;
    private Solver? _fallback;
    private int _nextStep;

    /// 品質到這個值以上就跳過剩下的純品質步驟(0＝不跳)。只由程式設定、不進巨集設定檔 ⇒ 快取裡的舊解也吃得到。
    /// 與 <see cref="MacroSolverSettings.MacroOptions.SkipQualityIfMet"/>(門檻是第三突破點)是兩回事。
    public int SkipQualityAtOrAbove { get => _skipQualityAt; init => _skipQualityAt = value; }
    private int _skipQualityAt;
    private bool _skipUnchecked; // 驗證跳過用的分身:不再巢狀驗證
    private bool _skipAllQuality; // 保進展試算用的分身:不論品質,剩下的純品質步驟一律跳過
    private HashSet<int>? _pulled; // 已被 OpportunisticSolver 提前放掉的計畫步驟,輪到時跳過
    private string _heartAndSoulSkip = "";
    private Skills _heartAndSoulSkipNext;
    private const int SkipCheckStepLimit = 100;

    public MacroSolver(MacroSolverSettings.Macro m, CraftState craft)
    {
        _macro = m;
        _fallback = CraftingProcessor.GetAvailableSolversForRecipe(craft, false, typeof(MacroSolverDefinition)).MaxBy(f => f.Priority).CreateSolver(craft);
    }

    public override Solver Clone()
    {
        var res = (MacroSolver)MemberwiseClone();
        res._fallback = _fallback?.Clone();
        res._pulled = _pulled is null ? null : new(_pulled);
        return res;
    }

    public override Recommendation Solve(CraftState craft, StepState step)
    {
        var fallback = _fallback?.Solve(craft, step); // note: we need to call it, even if we provide rec from macro, to ensure fallback solver's state is updated
        _heartAndSoulSkip = "";

        while (_nextStep < _macro.Steps.Count)
        {
            if (_pulled?.Contains(_nextStep) == true)
            {
                ++_nextStep;
                continue;
            }
            var s = _macro.Steps[_nextStep++];
            var action = s.Action;
            if ((s.ExcludeNormal && step.Condition == Condition.Normal) ||
                (s.ExcludeGood && step.Condition == Condition.Good) ||
                (s.ExcludePoor && step.Condition == Condition.Poor) ||
                (s.ExcludeExcellent && step.Condition == Condition.Excellent) ||
                (s.ExcludeCentered && step.Condition == Condition.Centered) ||
                (s.ExcludeSturdy && step.Condition == Condition.Sturdy) ||
                (s.ExcludePliant && step.Condition == Condition.Pliant) ||
                (s.ExcludeMalleable && step.Condition == Condition.Malleable) ||
                (s.ExcludePrimed && step.Condition == Condition.Primed) ||
                (s.ExcludeGoodOmen && step.Condition == Condition.GoodOmen))
            {
                if (s.ReplaceOnExclude)
                {
                    action = s.ReplacementAction;
                }
                else
                {
                    continue;
                }
            }

            if (_macro.Options.SkipQualityIfMet && step.Quality >= craft.CraftQualityMin3 && ActionIsQuality(action))
            {
                continue;
            }

            if ((_skipAllQuality || SkipQualityAtOrAbove > 0 && step.Quality >= SkipQualityAtOrAbove) && IsSpentOnlyOnQuality(action) && (_skipUnchecked || SkipStillFinishes(craft, step)))
            {
                continue;
            }

            if (_macro.Options.SkipObservesIfNotPoor && step.Condition != Condition.Poor && action is Skills.Observe or Skills.CarefulObservation)
            {
                continue;
            }

            action = PrudentSwapWasteNot(step, action);

            if (P.Config.SkipMacroStepIfUnable && !Simulator.CanUseAction(craft, step, action))
            {
                continue;
            }

            if (action == Skills.HeartAndSoul && NextPlannedAction() is var afterHs && HeartAndSoulRedundant(craft, step, afterHs))
            {
                if (Simulator.CanUseAction(craft, step, Skills.HeartAndSoul))
                    (_heartAndSoulSkip, _heartAndSoulSkipNext) = (HeartAndSoulSkipText(step, afterHs, $"巨集第 {_nextStep} 步"), afterHs);
                continue;
            }


            if (action == Skills.TouchCombo)
            {
                action = Simulator.NextTouchCombo(step, craft);
            }

            if (action == Skills.TouchComboRefined)
            {
                action = Simulator.NextTouchComboRefined(step, craft);
            }

            if (action == Skills.None)
            {
                action = fallback?.Action ?? Skills.None;
            }

            if (!s.ExcludeFromUpgrade && step.Condition is Condition.Good or Condition.Excellent)
            {
                if (_macro.Options.UpgradeQualityActions && ActionIsUpgradeableQuality(action) && Simulator.CanUseAction(craft, step, Skills.PreciseTouch))
                {
                    action = Skills.PreciseTouch;
                }
                if (_macro.Options.UpgradeProgressActions && ActionIsUpgradeableProgress(action) && Simulator.CanUseAction(craft, step, Skills.IntensiveSynthesis))
                {
                    action = Skills.IntensiveSynthesis;
                }
            }

            return new(action, $"{_nextStep}/{_macro.Steps.Count}");
        }

        // we've run out of macro steps, see if we can use solver to continue
        // TODO: this is not a very good condition, it depends on external state...
        if (!P.Config.DisableMacroArtisanRecommendation || CraftingListUI.Processing)
            return new(fallback?.Action ?? Skills.None, fallback?.Action is null ? $"Macro has completed, the fallback solver is not working{(craft.UnlockedManipulation ? " " : " (You need to unlock Manipulation) ")}so you will have to manually finish this" : "Macro has completed. Now continuing with solver.");
        return new(Skills.None, "Macro has completed. Please continue to manually craft.");
    }

    private static bool ActionIsQuality(Skills skill) => skill is Skills.BasicTouch or Skills.StandardTouch or Skills.AdvancedTouch or Skills.HastyTouch or Skills.PreparatoryTouch
        or Skills.PreciseTouch or Skills.PrudentTouch or Skills.TrainedFinesse or Skills.ByregotsBlessing or Skills.GreatStrides or Skills.Innovation or Skills.TouchCombo or Skills.TouchComboRefined
        or Skills.DaringTouch or Skills.RefinedTouch or Skills.QuickInnovation;

    /// 專心致志只為讓下一步的集中製作／集中加工／秘訣放得出來；這一步已是高品質／最高品質（遊戲只看這兩種狀態）就用不到它，
    /// 而且它不推進步數、不換狀態 ⇒ 跳過後下一招面對的是同一個局面。
    internal static bool HeartAndSoulRedundant(CraftState craft, StepState step, Skills next)
        => P.Config.SkipHeartAndSoulWhenGood && !step.HeartAndSoulActive && step.Condition is Condition.Good or Condition.Excellent
        && next is Skills.IntensiveSynthesis or Skills.PreciseTouch or Skills.TricksOfTrade && Simulator.CanUseAction(craft, step, next);

    internal static string HeartAndSoulSkipText(StepState step, Skills next, string where)
        => $"第 {step.Index} 步已是{(step.Condition == Condition.Good ? "高品質" : "最高品質")}：跳過{where}的專心致志，直接放 {next}（省一個動作和一張能工巧匠圖紙）";

    /// 這一步跳過了專心致志、而且實際建議的正是它後面那一招時，回一行說明（讀走即清）。
    public string ConsumeHeartAndSoulSkip(Skills recommended)
    {
        var s = recommended == _heartAndSoulSkipNext ? _heartAndSoulSkip : "";
        _heartAndSoulSkip = "";
        return s;
    }

    // 儉約還在時遊戲不給放儉約加工／儉約製作（長持續狀態延長了儉約、或前面有步驟被跳過時會發生）。
    // 換成同效率、儉約下同耐久、CP 更省的普通加工／模範製作；不限專家配方：一般配方的跳步一樣會讓儉約撐到這一步。
    internal static Skills PrudentSwapWasteNot(StepState step, Skills action) => step.WasteNotLeft <= 0 ? action : action switch
    {
        Skills.PrudentTouch => Skills.BasicTouch,
        Skills.PrudentSynthesis => Skills.CarefulSynthesis,
        _ => action,
    };

    // 觀察／專心致志只在「下一步就是會被跳過的加工」時跟著跳:前者是為了上級加工,後者是為了集中加工且會白耗能工巧匠圖紙。
    // 工匠的絕技、儉約、掌握等照留:跳過的加工不吃它們,效果留給之後的進展步驟。
    private bool IsSpentOnlyOnQuality(Skills action) => action switch
    {
        Skills.Observe => NextPlannedAction() is Skills.AdvancedTouch,
        Skills.HeartAndSoul => NextPlannedAction() is Skills.PreciseTouch,
        _ => ActionIsQuality(action),
    };

    // 跳掉的闊步／改革等不耗耐久的步驟原本是掌握回耐久的回合,跳掉後下一個進展可能把耐久打穿。
    // ⇒ 先用模擬器把「從這裡開始照跳」走完,做不完就照原計畫放這一步。
    private bool SkipStillFinishes(CraftState craft, StepState step)
    {
        var probe = (MacroSolver)Clone();
        probe._skipUnchecked = true;
        var cur = step;
        for (var guard = 0; Simulator.Status(craft, cur) == Simulator.CraftStatus.InProgress; ++guard)
        {
            var action = guard < SkipCheckStepLimit ? probe.Solve(craft, cur).Action : Skills.None;
            if (action == Skills.None)
                return false;
            var (res, next) = Simulator.Execute(craft, cur, action, 0, 1);
            if (res == Simulator.ExecuteResult.CantUse)
                return false;
            cur = next;
        }
        return cur.Progress >= craft.CraftProgress;
    }

    private Skills NextPlannedAction() => FindPlanned(_nextStep, _ => true) is var i and >= 0 ? _macro.Steps[i].Action : Skills.None;

    /// 從 <paramref name="from"/> 起第一個還沒被提前、動作符合條件的計畫步驟索引;沒有回 -1。
    internal int FindPlanned(int from, Func<Skills, bool> match)
    {
        for (var i = Math.Max(from, 0); i < _macro.Steps.Count; ++i)
            if (_pulled?.Contains(i) != true && match(_macro.Steps[i].Action))
                return i;
        return -1;
    }

    internal int NextIndex => _nextStep;

    /// 不跳過品質步驟的分身:檢查「這條路是不是只有靠之後跳過才做得完」。
    internal MacroSolver CloneWithoutQualitySkip()
    {
        var res = (MacroSolver)Clone();
        res._skipQualityAt = 0;
        return res;
    }
    internal Skills PlannedAt(int index) => _macro.Steps[index].Action;

    /// 剩下的純品質步驟一律跳過的分身(OpportunisticSolver 判「放棄品質做不做得完」用)。
    internal MacroSolver CloneSkippingAllQuality()
    {
        var res = (MacroSolver)Clone();
        res._skipAllQuality = true;
        res._skipUnchecked = true;
        return res;
    }

    /// 這個動作只花在品質上(跳過它不影響進展);同 SkipQualityAtOrAbove 的判準。
    internal bool SpentOnlyOnQuality(Skills action) => IsSpentOnlyOnQuality(action);

    /// 把第 <paramref name="index"/> 步提前到現在放;輪到它時跳過。
    internal Skills Pull(int index)
    {
        (_pulled ??= []).Add(index);
        return _macro.Steps[index].Action;
    }

    private static bool ActionIsUpgradeableQuality(Skills skill) => skill is Skills.HastyTouch or Skills.PreparatoryTouch or Skills.AdvancedTouch or Skills.StandardTouch or Skills.BasicTouch;
    private static bool ActionIsUpgradeableProgress(Skills skill) => skill is Skills.Groundwork or Skills.PrudentSynthesis or Skills.CarefulSynthesis or Skills.BasicSynthesis;

    public bool Validate(CraftState craft)
    {
        if(_macro.Options.ExactCraftsmanship != 0)
        {
            return _macro.Options.ExactCraftsmanship == craft.StatCraftsmanship && _macro.Options.MinControl <= craft.StatControl && _macro.Options.MinCP <= craft.StatCP;
        }


        return _macro.Options.MinCraftsmanship <= craft.StatCraftsmanship && _macro.Options.MinControl <= craft.StatControl && _macro.Options.MinCP <= craft.StatCP;
    }
}
