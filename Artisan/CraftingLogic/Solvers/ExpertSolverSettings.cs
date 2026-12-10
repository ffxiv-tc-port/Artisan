using Artisan.CraftingLogic.CraftData;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Dalamud.Interface.Components;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.LanguageHelpers;
using Dalamud.Bindings.ImGui;
using System;
using TcUiKit;
using static Artisan.RawInformation.AddonExtensions;

namespace Artisan.CraftingLogic.Solvers;

public class ExpertSolverSettings
{
    public bool MaxIshgardRecipes;
    // 宇宙探索的評價在第三突破點之後仍隨品質線性上升,停在第三突破點會拿不到金星。
    // 與上游同名設定一致預設 true;能力值打不滿的高難配方追滿品質反而可能掉到第三突破點以下。
    public bool MaxCosmicRecipes = true;
    public bool UseReflectOpener;
    public bool ReflectOpenerLowProgress = true; // if true, open with reflect when mume plus one buffed rapid would already finish progress
    public bool MuMeIntensiveGood = true; // if true, we allow spending mume on intensive (400p) rather than rapid (500p) if good condition procs
    public bool MuMeIntensiveMalleable = false; // if true and we have malleable during mume, use intensive rather than hoping for rapid
    public bool MuMeIntensiveLastResort = true; // if true and we're on last step of mume, use intensive (forcing via H&S if needed) rather than hoping for rapid (unless we have centered)
    public bool MuMePrimedManip = false; // if true, allow using primed manipulation after veneration is up on mume
    public bool MuMeAllowObserve = false; // if true, observe rather than use actions during unfavourable conditions to conserve durability
    public int MuMeMinStepsForManip = 2; // if this or less rounds are remaining on mume, don't use manipulation under favourable conditions
    public int MuMeMinStepsForVene = 1; // if this or less rounds are remaining on mume, don't use veneration
    public int MidMinIQForHSPrecise = 10; // min iq stacks where we use h&s+precise; 10 to disable
    public bool MidBaitPliantWithObservePreQuality = true; // if true, when very low on durability and without manip active during pre-quality phase, we use observe rather than normal manip
    public bool MidBaitPliantWithObserveAfterIQ = true; // if true, when very low on durability and without manip active after iq has 10 stacks, we use observe rather than normal manip or inno+finnesse
    public bool MidPrimedManipPreQuality = true; // if true, allow using primed manipulation during pre-quality phase
    public bool MidPrimedManipAfterIQ = true; // if true, allow using primed manipulation during after iq has 10 stacks
    public bool MidKeepHighDuraUnbuffed = true; // if true, observe rather than use actions during unfavourable conditions to conserve durability when no buffs are active
    public bool MidKeepHighDuraVeneration = false; // if true, observe rather than use actions during unfavourable conditions to conserve durability when veneration is active
    public bool MidAllowVenerationGoodOmen = true; // if true, we allow using veneration during iq phase if we lack a lot of progress on good omen
    public bool MidAllowVenerationAfterIQ = true; // if true, we allow using veneration after iq is fully stacked if we still lack a lot of progress
    public bool MidAllowIntensiveUnbuffed = false; // if true, we allow spending good condition on intensive if we still need progress when no buffs are active
    public bool MidAllowIntensiveVeneration = false; // if true, we allow spending good condition on intensive if we still need progress when veneration is active
    public bool MidAllowPrecise = true; // if true, we allow spending good condition on precise touch if we still need iq
    public bool MidAllowSturdyPreсise = false; // if true,we consider sturdy+h&s+precise touch a good move for building iq
    public bool MidAllowCenteredHasty = true; // if true, we consider centered hasty touch a good move for building iq (85% reliability)
    public bool MidAllowSturdyHasty = true; // if true, we consider sturdy hasty touch a good move for building iq (50% reliability), otherwise we use combo
    public bool MidAllowGoodPrep = true; // if true, we consider prep touch a good move for finisher under good+inno+gs
    public bool MidAllowSturdyPrep = true; // if true, we consider prep touch a good move for finisher under sturdy+inno
    public bool MidGSBeforeInno = true; // if true, we start quality combos with gs+inno rather than just inno
    public bool MidFinishProgressBeforeQuality = false; // if true, at 10 iq we first finish progress before starting on quality
    public bool MidObserveGoodOmenForTricks = false; // if true, we'll observe on good omen where otherwise we'd use tricks on good
    public bool GoodIntensiveWhenProgressFirst = true; // if true, when finishing progress first, spend good condition on intensive rather than rapid
    public bool GoodPrepUnderTrainedPerfection = true; // if true, under trained perfection with innovation up, spend good condition on prep touch rather than great strides first
    public bool MidDaringAfterHasty = true; // if true, while building iq we spend expedience (after a successful hasty touch) on daring touch rather than a non-pliant repair or another touch
    public bool FinisherBaitGoodByregot = true; // if true, use careful observations to try baiting good byregot
    public bool EmergencyCPBaitGood = false; // if true, we allow spending careful observations to try baiting good for tricks when we really lack cp
    public bool UseMaterialMiracle = false;
    // 宇宙連續製作任務：中間素材不用最後一次奇蹟之材，留給同任務的成品（判定見 SheetExtensions.MissionChainOf）。
    public bool SaveMaterialMiracleForFinal = true;
    // 宇宙連續製作任務的必要品質中間素材：開工前求一份 Raphael 後置進展解，通常狀態做得到必要品質就照它逐步放（見 RequiredQualityPlan）。
    public bool RequiredQualityIntermediatePlan = true;
    // 上一項的巨集全通常差一點、非專精、而且任一步加工遇高品質就補得回來時，仍照巨集走並在高品質時臨場調整（見 RequiredQualityPlan.TryCreate）；關掉＝照舊退回專家解算器。
    public bool RequiredQualityPlanAdaptOnGood = true;
    // 必要品質中間素材的後置進展解全通常不夠時，先再求一份不後置進展的解，全通常做得到、不會提早完工、專精技能放得出來才照放（見 RequiredQualityPlan.TryCreate）；關掉＝照舊。
    public bool RequiredQualityPlanTryNoBackload = true;
    // 宇宙連續製作任務的成品：別的插件（ICE）經 IPC 給了臨時品質目標時照目標做（見 RequiredQualityPlan.TryCreateForQualityTarget）；關掉＝收到也照舊追滿品質。
    public bool MissionFinalQualityTarget = true;
    // 宇宙專家配方（必要品質中間素材除外、沒有臨時品質目標）全通常就做得到上限時改走固定巨集（見 RequiredQualityPlan.TryCreateCosmicExpertMacro）；關掉＝照舊用專家解算器。
    public bool CosmicExpertFixedMacro = true;
    // 🔴 預設 false = 完全維持現行行為。開啟後每一步會先用模擬器把「照現在的設定走完」與
    //    「先把進度做完再回頭衝品質」兩條路各跑幾次到底,選期望收穫比較高的那條。
    //    為什麼需要寫在 ExpertSolver.SolveAdaptive 的註解裡。
    public bool AdaptiveProgressPriority = false;
    // 必要品質專家配方的規則（細節見 ExpertSolver.IsRequiredQualityExpert 一帶）；關掉＝回到原本的行為。
    public bool RequiredQualityHoldTrainedPerfection = true; // keep trained perfection for prep touch under great strides + innovation at 10 iq
    public bool RequiredQualityNoEarlyPrimedManip = true; // no full-price primed manipulation before 10 iq (recipes with 60+ durability)
    public bool RequiredQualityProgressFirst = true; // low-progress recipes: finish progress before quality
    public bool PliantImmaculateMend = true; // all expert recipes: the pliant repair branch that checks immaculate mend actually uses it
    public bool PliantRepairBeforeIQ = true; // before 10 iq: on pliant, the half-price repair comes before high-priority progress / iq actions (rapid synthesis, trained perfection)
    public bool PliantRepairLowerCPReserve = true; // after 10 iq: pliant manipulation / master's mend need cp for one fewer half-combo afterwards
    public bool MuMeTrainedPerfection = true; // use trained perfection right after muscle memory (not on required-quality recipes that hold it for prep touch)
    public bool QuickInnovationOnGood = true; // specialist: quick innovation before a touch on good/excellent when innovation is not up
    public bool InnovationWhileBuildingIQ = true; // recipes whose quality target is large relative to cp: innovation before prudent touch while building iq
    public bool FinishRepairDurability = true; // finishing progress: master's mend when durability cannot last until progress is done and cp covers the repair plus the synths
    public bool GoodByregotWhenShortCP = true; // too little cp for another touch under great strides / innovation: on good, byregot now instead of tricks (see ExpertSolver.GoodByregotBeatsTricks)
    public bool ConditionTweaks = true; // five condition-based rules R1~R5 (see ExpertSolver.ConditionTweaksBigRecipe and the helpers next to it); off = as before
    public bool LowDurabilitySturdyPrudent = true; // before 10 iq, very low durability and no manipulation: on sturdy, prudent touch / prudent synthesis (3 durability) instead of observing
    public bool LowDurabilityNoIdleObserve = false; // same situation: stop observing for pliant; primed manipulation, otherwise full-price repair right away (fewer steps, slightly lower success)
    public bool QuickInnovationWaitForIQ = true; // specialist: quick innovation waits for 3 iq stacks unless it finishes quality; at 10 iq it replaces tricks on good
    public bool ConditionTweaks2 = true; // expert recipes: four more condition rules (see ExpertSolver.ConditionTweaks2Rule); off = as before
    public bool RequiredQualityHastyLowDurability = true; // required-quality expert recipes: ConditionTweaks rule 2 (hasty instead of prudent) only needs durability > 0 afterwards instead of > 10; off = as before
    public bool LowDurabilityStuckRepair = false; // same situation as LowDurabilityNoIdleObserve, but only once durability is too low even for prudent touch (fewer steps, lower success)
    // 非 public＝不存檔、不進 UI；只給 ExplainRules 逐條關掉比對用。
    internal ExpertSolver.ConditionTweaks2Rule ConditionTweaks2Off;
    // 宇宙連續製作任務（MissionChainOf 不是 default）的兩道專家配方改用任務鏈設定組，蓋掉的欄位見 ExpertSolver.EffectiveConfig。
    public bool MissionChainSettings = true;

    public ExpertSolverSettings()
    {
        // 移除构造函数中的图标加载
    }

    /// 給 <see cref="ExpertSolver.SolveAdaptive"/> 用:複製一份只改一個旗標的設定,
    /// 不動使用者原本那份(那份是 P.Config 裡的實體,改了會被存檔)。
    public ExpertSolverSettings ShallowCopy() => (ExpertSolverSettings)MemberwiseClone();

    public bool Draw()
    {
        ImGui.TextWrapped("The expert recipe solver is not an alternative to the standard solver. This is used exclusively with expert recipes.".Loc());
        ImGui.TextWrapped("This solver only applies to recipes marked as expert recipes in the crafting log.".Loc());
        bool changed = false;

        // 🔑 只有這一格留在最上層,其餘 32 個收進「進階」—— 這是離線量測的結果,不是版面偏好:
        //    因為這個旗標是每一步自己重新判斷要不要改走「先做完進度」,已經涵蓋了那些靜態旗標想做的事。
        //    ⇒ 33 個選項裡真正需要使用者做的決定只有這一個,其餘是微調。
        ImGui.TextWrapped("多數人只需要下面這一個選項,其餘都收在「進階」裡。");
        changed |= ImGui.Checkbox("Adaptively switch to finishing progress first when the craft would otherwise be lost".Loc(), ref AdaptiveProgressPriority);
        if (TcUi.InfoMarker())
            RuleTip("Before each action, simulate the rest of the craft both ways - as configured, and with \"Finish progress before starting quality\" turned on - and take whichever is expected to produce more. Costs a little CPU per action and only applies to expert recipes.".Loc(),
                "離線量測(8 種宇宙專家配方,以你目前的能力值):開啟後期望品質 73 → 90、做出來率 78% → 99%。");
        ImGui.Separator();

        ImGui.Indent();
        if (ImGui.CollapsingHeader("Opener Settings".Loc() + " —— 進階微調,多數人不需要動"))
        {
            changed |= ImGui.Checkbox("Use ?? instead of ?? for the opener".Loc(Skills.Reflect.NameOfAction(), Skills.MuscleMemory.NameOfAction()), ref UseReflectOpener);
            changed |= ImGui.Checkbox("Also use ?? when ?? plus one buffed ?? would already finish ??".Loc(Skills.Reflect.NameOfAction(), Skills.MuscleMemory.NameOfAction(), Skills.RapidSynthesis.NameOfAction(), ProgressString), ref ReflectOpenerLowProgress);
            changed |= ImGui.Checkbox("On ?? ??: ?? on ?? instead of ??###MuMeIntensiveGood".Loc(Condition.Good.ToLocalizedString(), ConditionString, Skills.MuscleMemory.NameOfAction(), Skills.IntensiveSynthesis.NameOfAction(), Skills.RapidSynthesis.NameOfAction()), ref MuMeIntensiveGood);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Allow spending ?? on ?? (400%) rather than ?? (500%) if ?? ??".Loc(Skills.MuscleMemory.NameOfAction(), Skills.IntensiveSynthesis.NameOfAction(), Skills.RapidSynthesis.NameOfAction(), Condition.Good.ToLocalizedString(), ConditionString));
            changed |= ImGui.Checkbox("If ?? ?? during ??, use ?? + ??".Loc(Condition.Malleable.ToLocalizedString(), ConditionString, Skills.MuscleMemory.NameOfAction(), Skills.HeartAndSoul.NameOfAction(), Skills.IntensiveSynthesis.NameOfAction()), ref MuMeIntensiveMalleable);
            changed |= ImGui.Checkbox("Last step of ??: use ??###MuMeIntensiveLastResort".Loc(Skills.MuscleMemory.NameOfAction(), Skills.IntensiveSynthesis.NameOfAction()), ref MuMeIntensiveLastResort);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("If at last step of ?? and not ?? ??, use ?? (forcing via ?? if necessary)".Loc(Skills.MuscleMemory.NameOfAction(), Condition.Centered.ToLocalizedString(), ConditionString, Skills.IntensiveSynthesis.NameOfAction(), Skills.HeartAndSoul.NameOfAction()));
            changed |= ImGui.Checkbox("Use ?? on ?? ??, if ?? is already active".Loc(Skills.Manipulation.NameOfAction(), Condition.Primed.ToLocalizedString(), ConditionString, Skills.Veneration.NameOfAction()), ref MuMePrimedManip);
            changed |= ImGui.Checkbox("?? during unfavourable ?? instead of spending ?? on ??".Loc(Skills.Observe.NameOfAction(), ConditionString, DurabilityString, Skills.RapidSynthesis.NameOfAction()), ref MuMeAllowObserve);
            ImGui.Text(SharedText.AllowOnlyIfStepsRemain.Loc(Skills.Manipulation.NameOfAction(), Skills.MuscleMemory.NameOfAction()));
            ImGui.PushItemWidth(250f.Scale());
            changed |= ImGui.SliderInt("###MumeMinStepsForManip", ref MuMeMinStepsForManip, 0, 5);
            ImGui.Text(SharedText.AllowOnlyIfStepsRemain.Loc(Skills.Veneration.NameOfAction(), Skills.MuscleMemory.NameOfAction()));
            ImGui.PushItemWidth(250f.Scale());
            changed |= ImGui.SliderInt("###MuMeMinStepsForVene", ref MuMeMinStepsForVene, 0, 5);
        }
        if (ImGui.CollapsingHeader("Main Rotation Settings".Loc() + " —— 進階微調,多數人不需要動"))
        {
            ImGui.Text("Minimum ?? stacks to spend ?? on ?? (10 to disable)".Loc(Buffs.InnerQuiet.NameOfBuff(), Skills.HeartAndSoul.NameOfAction(), Skills.PreciseTouch.NameOfAction()));
            ImGui.PushItemWidth(250f.Scale());
            changed |= ImGui.SliderInt($"###MidMinIQForHSPrecise", ref MidMinIQForHSPrecise, 0, 10);
            changed |= ImGui.Checkbox("Low ?? before 10 ??: prefer ?? over ??###MidBaitPliantWithObservePreQuality".Loc(DurabilityString, Buffs.InnerQuiet.NameOfBuff(), Skills.Observe.NameOfAction(), Skills.Manipulation.NameOfAction()), ref MidBaitPliantWithObservePreQuality);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("On low ??, prefer ?? over non-?? ?? before ?? has 10 stacks".Loc(DurabilityString, Skills.Observe.NameOfAction(), Condition.Pliant.ToLocalizedString(), Skills.Manipulation.NameOfAction(), Buffs.InnerQuiet.NameOfBuff()));
            changed |= ImGui.Checkbox("Low ?? after 10 ??: prefer ?? over ??###MidBaitPliantWithObserveAfterIQ".Loc(DurabilityString, Buffs.InnerQuiet.NameOfBuff(), Skills.Observe.NameOfAction(), Skills.Manipulation.NameOfAction()), ref MidBaitPliantWithObserveAfterIQ);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("On low ??, prefer ?? over non-?? ?? / ??+?? after ?? has 10 stacks".Loc(DurabilityString, Skills.Observe.NameOfAction(), Condition.Pliant.ToLocalizedString(), Skills.Manipulation.NameOfAction(), Skills.Innovation.NameOfAction(), Skills.TrainedFinesse.NameOfAction(), Buffs.InnerQuiet.NameOfBuff()));
            changed |= ImGui.Checkbox("Use ?? on ?? ?? before ?? has 10 stacks".Loc(Skills.Manipulation.NameOfAction(), Condition.Primed.ToLocalizedString(), ConditionString, Buffs.InnerQuiet.NameOfBuff()), ref MidPrimedManipPreQuality);
            changed |= ImGui.Checkbox("?? on ?? ?? after 10 ?? (CP permitting)###MidPrimedManipAfterIQ".Loc(Skills.Manipulation.NameOfAction(), Condition.Primed.ToLocalizedString(), ConditionString, Buffs.InnerQuiet.NameOfBuff()), ref MidPrimedManipAfterIQ);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Use ?? on ?? ?? after ?? has 10 stacks, if enough CP is available to utilize ?? well".Loc(Skills.Manipulation.NameOfAction(), Condition.Primed.ToLocalizedString(), ConditionString, Buffs.InnerQuiet.NameOfBuff(), DurabilityString));
            changed |= ImGui.Checkbox("Allow ?? during unfavourable ?? without buffs".Loc(Skills.Observe.NameOfAction(), ConditionString), ref MidKeepHighDuraUnbuffed);
            changed |= ImGui.Checkbox("Allow ?? during unfavourable ?? under ??".Loc(Skills.Observe.NameOfAction(), ConditionString, Buffs.Veneration.NameOfBuff()), ref MidKeepHighDuraVeneration);
            changed |= ImGui.Checkbox("Allow ?? on ?? when far short of ??###MidAllowVenerationGoodOmen".Loc(Skills.Veneration.NameOfAction(), Condition.GoodOmen.ToLocalizedString(), ProgressString), ref MidAllowVenerationGoodOmen);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Allow ?? if we still have large ?? deficit (more than ?? can complete) on ??".Loc(Skills.Veneration.NameOfAction(), ProgressString, Skills.IntensiveSynthesis.NameOfAction(), Condition.GoodOmen.ToLocalizedString()));
            changed |= ImGui.Checkbox("Allow ?? after 10 ?? when far short of ??###MidAllowVenerationAfterIQ".Loc(Skills.Veneration.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), ProgressString), ref MidAllowVenerationAfterIQ);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Allow ?? if we still have large ?? deficit (more than ?? can complete) after ?? has 10 stacks".Loc(Skills.Veneration.NameOfAction(), ProgressString, Skills.RapidSynthesis.NameOfAction(), Buffs.InnerQuiet.NameOfBuff()));
            changed |= ImGui.Checkbox("Spend ?? ?? on ?? if we need more ?? without buffs".Loc(Condition.Good.ToLocalizedString(), ConditionString, Skills.IntensiveSynthesis.NameOfAction(), ProgressString), ref MidAllowIntensiveUnbuffed);
            changed |= ImGui.Checkbox("Spend ?? ?? on ?? if we need more ?? under ??".Loc(Condition.Good.ToLocalizedString(), ConditionString, Skills.IntensiveSynthesis.NameOfAction(), ProgressString, Skills.Veneration.NameOfAction()), ref MidAllowIntensiveVeneration);
            changed |= ImGui.Checkbox("Spend ?? ?? on ?? if we need more ?? stacks".Loc(Condition.Good.ToLocalizedString(), ConditionString, Skills.PreciseTouch.NameOfAction(), Buffs.InnerQuiet.NameOfBuff()), ref MidAllowPrecise);
            changed |= ImGui.Checkbox("Consider ?? ?? ?? + ?? a good move for building ?? stacks".Loc(Condition.Sturdy.ToLocalizedString(), ConditionString, Skills.HeartAndSoul.NameOfAction(), Skills.PreciseTouch.NameOfAction(), Buffs.InnerQuiet.NameOfBuff()), ref MidAllowSturdyPreсise);
            changed |= ImGui.Checkbox("?? ??: ?? to build ?? (85%, 10 ??)###MidAllowCenteredHasty".Loc(Condition.Centered.ToLocalizedString(), ConditionString, Skills.HastyTouch.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), DurabilityString), ref MidAllowCenteredHasty);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Consider ?? ?? ?? a good move for building ?? stacks (85% success, 10 ??)".Loc(Condition.Centered.ToLocalizedString(), ConditionString, Skills.HastyTouch.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), DurabilityString));
            changed |= ImGui.Checkbox("?? ??: ?? to build ?? (50%, 5 ??)###MidAllowSturdyHasty".Loc(Condition.Sturdy.ToLocalizedString(), ConditionString, Skills.HastyTouch.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), DurabilityString), ref MidAllowSturdyHasty);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Consider ?? ?? ?? a good move for building ?? stacks (50% success, 5 ??)".Loc(Condition.Sturdy.ToLocalizedString(), ConditionString, Skills.HastyTouch.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), DurabilityString));
            changed |= ImGui.Checkbox("Building ??: ?? right after a successful ??###MidDaringAfterHasty".Loc(Buffs.InnerQuiet.NameOfBuff(), Skills.DaringTouch.NameOfAction(), Skills.HastyTouch.NameOfAction()), ref MidDaringAfterHasty);
            if (TcUi.InfoMarker())
                RuleTip("While building ?? stacks, use ?? right after a successful ?? (??) instead of ?? or a non-?? ?? / ??".Loc(Buffs.InnerQuiet.NameOfBuff(), Skills.DaringTouch.NameOfAction(), Skills.HastyTouch.NameOfAction(), Buffs.Expedience.NameOfBuff(), Skills.PrudentTouch.NameOfAction(), Condition.Pliant.ToLocalizedString(), Skills.Manipulation.NameOfAction(), Skills.MastersMend.NameOfAction()),
                    "?? only lasts one action, and the game turns ?? into ?? while it is active (150% efficiency, no CP). Good-condition ??, ??, high-priority progress and half-price repairs on ?? still come first, and it is skipped if ?? (including ?? regeneration) would drop below 11.".Loc(Buffs.Expedience.NameOfBuff(), Skills.HastyTouch.NameOfAction(), Skills.DaringTouch.NameOfAction(), Skills.PreciseTouch.NameOfAction(), Skills.TrainedPerfection.NameOfAction(), Condition.Pliant.ToLocalizedString(), DurabilityString, Skills.Manipulation.NameOfAction()));
            changed |= ImGui.Checkbox("Consider ?? a good move under ?? ?? + ?? + ??, assuming we have enough ??".Loc(Skills.PreparatoryTouch.NameOfAction(), Condition.Good.ToLocalizedString(), ConditionString, Buffs.Innovation.NameOfBuff(), Buffs.GreatStrides.NameOfBuff(), DurabilityString), ref MidAllowGoodPrep);
            changed |= ImGui.Checkbox("Consider ?? a good move under ?? ?? + ??, assuming we have enough ??".Loc(Skills.PreparatoryTouch.NameOfAction(), Condition.Sturdy.ToLocalizedString(), ConditionString, Buffs.Innovation.NameOfBuff(), DurabilityString), ref MidAllowSturdyPrep);
            changed |= ImGui.Checkbox("Use ?? before ?? + ?? combos".Loc(Skills.GreatStrides.NameOfAction(), Skills.Innovation.NameOfAction(), QualityString), ref MidGSBeforeInno);
            changed |= ImGui.Checkbox("Finish ?? before starting ?? phase".Loc(ProgressString, QualityString), ref MidFinishProgressBeforeQuality);
            changed |= ImGui.Checkbox("When finishing ?? first, spend ?? ?? on ?? instead of ??".Loc(ProgressString, Condition.Good.ToLocalizedString(), ConditionString, Skills.IntensiveSynthesis.NameOfAction(), Skills.RapidSynthesis.NameOfAction()), ref GoodIntensiveWhenProgressFirst);
            changed |= ImGui.Checkbox("Under ?? with ?? active, spend ?? ?? on ?? right away instead of ?? first".Loc(Skills.TrainedPerfection.NameOfAction(), Buffs.Innovation.NameOfBuff(), Condition.Good.ToLocalizedString(), ConditionString, Skills.PreparatoryTouch.NameOfAction(), Skills.GreatStrides.NameOfAction()), ref GoodPrepUnderTrainedPerfection);
            changed |= ImGui.Checkbox("?? on ?? instead of ?? on ??###MidObserveGoodOmenForTricks".Loc(Skills.Observe.NameOfAction(), Condition.GoodOmen.ToLocalizedString(), Skills.TricksOfTrade.NameOfAction(), Condition.Good.ToLocalizedString()), ref MidObserveGoodOmenForTricks);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("?? on ?? ?? if we would otherwise use ?? on ?? ??".Loc(Skills.Observe.NameOfAction(), Condition.GoodOmen.ToLocalizedString(), ConditionString, Skills.TricksOfTrade.NameOfAction(), Condition.Good.ToLocalizedString(), ConditionString));
        }
        // 四組只改呈現：組內保持原順序，說明裡互指「上面那個」的選項都在同組相鄰。
        if (ImGui.CollapsingHeader("Required quality recipes###ExpertGroupRequiredQuality".Loc()))
        {
            changed |= ImGui.Checkbox("Required quality: save ?? for ??###RequiredQualityHoldTrainedPerfection".Loc(Skills.TrainedPerfection.NameOfAction(), Skills.PreparatoryTouch.NameOfAction()), ref RequiredQualityHoldTrainedPerfection);
            if (TcUi.InfoMarker())
                RuleTip("Recipes with required quality: save ?? for ?? under ?? + ?? at 10 ?? stacks".Loc(Skills.TrainedPerfection.NameOfAction(), Skills.PreparatoryTouch.NameOfAction(), Buffs.GreatStrides.NameOfBuff(), Buffs.Innovation.NameOfBuff(), Buffs.InnerQuiet.NameOfBuff()), RequiredQualityHelp());
            changed |= ImGui.Checkbox("Required quality: no early full-price ?? on ??###RequiredQualityNoEarlyPrimedManip".Loc(Skills.Manipulation.NameOfAction(), Condition.Primed.ToLocalizedString()), ref RequiredQualityNoEarlyPrimedManip);
            if (TcUi.InfoMarker())
                RuleTip("Recipes with required quality: no full-price ?? on ?? before ?? has 10 stacks (60+ durability)".Loc(Skills.Manipulation.NameOfAction(), Condition.Primed.ToLocalizedString(), Buffs.InnerQuiet.NameOfBuff()), RequiredQualityHelp());
            changed |= ImGui.Checkbox("Required quality, little ??: ?? first###RequiredQualityProgressFirst".Loc(ProgressString, ProgressString), ref RequiredQualityProgressFirst);
            if (TcUi.InfoMarker())
                RuleTip("Recipes with required quality and little ??: finish ?? before starting ?? phase".Loc(ProgressString, ProgressString, QualityString), RequiredQualityHelp());
            changed |= ImGui.Checkbox("Recipes with required quality: while building ?? stacks, use ?? instead of ?? even at low durability".Loc(
                Buffs.InnerQuiet.NameOfBuff(), Skills.HastyTouch.NameOfAction(), Skills.PrudentTouch.NameOfAction()), ref RequiredQualityHastyLowDurability);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Rule 2 of the five condition-based adjustments uses ?? instead of ?? only if durability (counting ?? repair) stays above 10 afterwards. On recipes with required quality it is used as long as durability stays above 0, and low durability more often waits for ?? to repair. Needs the five condition-based adjustments on. Offline measurement (required-quality Cosmic Exploration recipes): success +0.6 points non-specialist, +0.1 specialist, about 2 more steps per craft (about 4~5 seconds); no change while \"??\" is on; other recipes unchanged. Off: as before.".Loc(
                Skills.HastyTouch.NameOfAction(), Skills.PrudentTouch.NameOfAction(), Skills.Manipulation.NameOfAction(), Condition.Pliant.ToLocalizedString(),
                "Allow ?? during unfavourable ?? without buffs".Loc(Skills.Observe.NameOfAction(), ConditionString)));
        }
        if (ImGui.CollapsingHeader("Durability and repair###ExpertGroupDurability".Loc()))
        {
            changed |= ImGui.Checkbox("On ??, repair with ?? when its conditions are met".Loc(Condition.Pliant.ToLocalizedString(), Skills.ImmaculateMend.NameOfAction()), ref PliantImmaculateMend);
            changed |= ImGui.Checkbox("On ?? before ?? has 10 stacks, repair at half price first instead of ?? or ??".Loc(Condition.Pliant.ToLocalizedString(), Buffs.InnerQuiet.NameOfBuff(), Skills.RapidSynthesis.NameOfAction(), Skills.TrainedPerfection.NameOfAction()), ref PliantRepairBeforeIQ);
            changed |= ImGui.Checkbox("On ?? after ?? has 10 stacks, ?? / ?? keep CP for one fewer half-combo afterwards".Loc(Condition.Pliant.ToLocalizedString(), Buffs.InnerQuiet.NameOfBuff(), Skills.Manipulation.NameOfAction(), Skills.MastersMend.NameOfAction()), ref PliantRepairLowerCPReserve);
            changed |= ImGui.Checkbox("Use ?? while ?? is active, so the boosted synthesis costs no ??".Loc(Skills.TrainedPerfection.NameOfAction(), Skills.MuscleMemory.NameOfAction(), DurabilityString), ref MuMeTrainedPerfection);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Recipes with required quality still keep ?? for ?? if that required-quality option is on.".Loc(Skills.TrainedPerfection.NameOfAction(), Skills.PreparatoryTouch.NameOfAction()));
            changed |= ImGui.Checkbox("Finishing ??: use ?? when ?? would run out before ?? is done and CP allows".Loc(ProgressString, Skills.MastersMend.NameOfAction(), DurabilityString, ProgressString), ref FinishRepairDurability);
            changed |= ImGui.Checkbox("Very low durability: on ??, use ?? / ??###LowDurabilitySturdyPrudent".Loc(
                Condition.Sturdy.ToLocalizedString(), Skills.PrudentTouch.NameOfAction(), Skills.PrudentSynthesis.NameOfAction()), ref LowDurabilitySturdyPrudent);
            if (TcUi.InfoMarker())
                RuleTip("Very low durability without ?? before ?? has 10 stacks: on ??, use ?? / ?? (3 durability) instead of ??".Loc(
                Skills.Manipulation.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), Condition.Sturdy.ToLocalizedString(), Skills.PrudentTouch.NameOfAction(), Skills.PrudentSynthesis.NameOfAction(), Skills.Observe.NameOfAction()),
                    "The repair that follows usually restores durability to full anyway, so the 3 durability is free. Offline measurement: success rate unchanged, 0.2~1.5 fewer steps per craft.".Loc());
            changed |= ImGui.Checkbox("Very low durability: stop waiting for ??###LowDurabilityNoIdleObserve".Loc(Condition.Pliant.ToLocalizedString()), ref LowDurabilityNoIdleObserve);
            if (TcUi.InfoMarker())
                RuleTip("Very low durability without ?? before ?? has 10 stacks: stop using ?? to wait for ??; on ?? use ??, otherwise repair at full price right away".Loc(
                Skills.Manipulation.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), Skills.Observe.NameOfAction(), Condition.Pliant.ToLocalizedString(), Condition.Primed.ToLocalizedString(), Skills.Manipulation.NameOfAction()),
                    "Saves 2~13 steps per craft, but full-price repairs cost more CP than waiting: in offline measurement the success rate of required-quality Cosmic Exploration recipes dropped by 0.3~3 points, and by up to 9 points on the hardest one. Off by default; turn on only if time matters more than success.".Loc());
            changed |= ImGui.Checkbox("Durability too low for ??: stop waiting for ??###LowDurabilityStuckRepair".Loc(Skills.PrudentTouch.NameOfAction(), Condition.Pliant.ToLocalizedString()), ref LowDurabilityStuckRepair);
            if (TcUi.InfoMarker())
                RuleTip("Durability too low even for ?? without ?? before ?? has 10 stacks: stop using ?? to wait for ??; on ?? use ??, otherwise repair at full price right away".Loc(
                Skills.PrudentTouch.NameOfAction(), Skills.Manipulation.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), Skills.Observe.NameOfAction(), Condition.Pliant.ToLocalizedString(), Condition.Primed.ToLocalizedString(), Skills.Manipulation.NameOfAction()),
                    LowDurabilityStuckRepairHelp());
        }
        if (ImGui.CollapsingHeader("Conditions and expert rules###ExpertGroupConditions".Loc()))
        {
            changed |= ImGui.Checkbox("Specialist: use ?? before a touch on ?? / ?? when ?? is not active".Loc(Skills.QuickInnovation.NameOfAction(), Condition.Good.ToLocalizedString(), Condition.Excellent.ToLocalizedString(), Buffs.Innovation.NameOfBuff()), ref QuickInnovationOnGood);
            changed |= ImGui.Checkbox("Too little CP for another touch under ?? / ??: on ??, use ?? right away instead of ??".Loc(Buffs.GreatStrides.NameOfBuff(), Buffs.Innovation.NameOfBuff(), Condition.Good.ToLocalizedString(), Skills.ByregotsBlessing.NameOfAction(), Skills.TricksOfTrade.NameOfAction()), ref GoodByregotWhenShortCP);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("Applies when ?? is active, or when only ?? is active and the CP from ?? still would not cover ?? + ??. Otherwise ?? is used as before. Offline measurement: final items slightly higher quality and a little faster; no recipe got worse.".Loc(
                Buffs.GreatStrides.NameOfBuff(), Buffs.Innovation.NameOfBuff(), Skills.TricksOfTrade.NameOfAction(), Skills.GreatStrides.NameOfAction(), Skills.ByregotsBlessing.NameOfAction(), Skills.TricksOfTrade.NameOfAction()));
            changed |= ImGui.Checkbox("Expert recipes: five small condition-based adjustments (see help)".Loc(), ref ConditionTweaks);
            if (TcUi.InfoMarker())
                TcUi.Tooltip("1) Recipes that never roll ??: repair only when durability (counting ??) is 15 or less, instead of at full price on every step.\n2) While building ?? stacks on large recipes, use ?? (no CP) instead of ?? when durability allows.\n3) Use Material Miracle only on ?? / ?? / ?? steps, so it does not reroll a better condition.\n4) During ?? with steps to spare, on ?? use ?? instead of ??.\n5) When ?? is being held for ??, a ?? step goes to a touch first.\nRules 2, 4 and 5 only apply to large recipes (quality target large relative to your CP). Offline measurement: more gold stars on two-step Cosmic Exploration missions and more full-quality final items; no recipe got worse. Off: as before.".Loc(
                Condition.Pliant.ToLocalizedString(), Skills.Manipulation.NameOfAction(),
                Buffs.InnerQuiet.NameOfBuff(), Skills.HastyTouch.NameOfAction(), Skills.PrudentTouch.NameOfAction(),
                Condition.Normal.ToLocalizedString(), Condition.GoodOmen.ToLocalizedString(), Condition.Poor.ToLocalizedString(),
                Skills.MuscleMemory.NameOfAction(), Condition.Good.ToLocalizedString(), Skills.TricksOfTrade.NameOfAction(), Skills.IntensiveSynthesis.NameOfAction(),
                Skills.TrainedPerfection.NameOfAction(), Skills.PreparatoryTouch.NameOfAction(), Condition.Good.ToLocalizedString()));
            changed |= ImGui.Checkbox("Specialist: hold ?? until ?? has 3 stacks###QuickInnovationWaitForIQ".Loc(Skills.QuickInnovation.NameOfAction(), Buffs.InnerQuiet.NameOfBuff()), ref QuickInnovationWaitForIQ);
            if (TcUi.InfoMarker())
                RuleTip("Specialist: keep ?? until ?? has 3 stacks (unless it finishes ??); at 10 stacks use it instead of ?? on ??".Loc(
                Skills.QuickInnovation.NameOfAction(), Buffs.InnerQuiet.NameOfBuff(), QualityString, Skills.TricksOfTrade.NameOfAction(), Condition.Good.ToLocalizedString()),
                    "At low stacks it adds little quality. Offline measurement: success rate unchanged or slightly higher, 0.2~0.4 fewer steps per craft. Off: as before.".Loc());
            changed |= ImGui.Checkbox("Expert recipes: make better use of conditions (four rules, see help)".Loc(), ref ConditionTweaks2);
            if (TcUi.InfoMarker())
                TcUi.Tooltip(ConditionTweaks2Help());
            changed |= ImGui.Checkbox("Recipes where CP cannot max out ??: use ?? while building ?? stacks".Loc(QualityString, Skills.Innovation.NameOfAction(), Buffs.InnerQuiet.NameOfBuff()), ref InnovationWhileBuildingIQ);
            ImGuiComponents.HelpMarker("Decided when the craft starts, from the quality target, your Control and your CP. Recipes you can usually max out are not affected.".Loc());
            changed |= ImGui.Checkbox("Finisher: use ?? to try baiting ?? ?? for ??".Loc(Skills.CarefulObservation.NameOfAction(), Condition.Good.ToLocalizedString(), ConditionString, Skills.ByregotsBlessing.NameOfAction()), ref FinisherBaitGoodByregot);
            changed |= ImGui.Checkbox("Emergency: use ?? to try baiting ?? ?? for ?? if really low on CP".Loc(Skills.CarefulObservation.NameOfAction(), Condition.Good.ToLocalizedString(), ConditionString, Skills.TricksOfTrade.NameOfAction()), ref EmergencyCPBaitGood);
        }
        if (ImGui.CollapsingHeader("Cosmic Exploration and Ishgard###ExpertGroupCosmic".Loc()))
        {
            changed |= ImGui.Checkbox("Max out Ishgard Restoration recipes instead of just hitting max breakpoint".Loc(), ref MaxIshgardRecipes);
            ImGuiComponents.HelpMarker("This will try to maximise quality to earn more Skyward points.".Loc());
            changed |= ImGui.Checkbox("Max out Cosmic Exploration recipes instead of hitting third breakpoint".Loc(), ref MaxCosmicRecipes);
            ImGuiComponents.HelpMarker("Cosmic Exploration mission scores keep rising with quality past the third breakpoint; gold often needs full quality. The Standard Recipe Solver follows this setting on Cosmic Exploration collectables too.".Loc());
            changed |= ImGui.Checkbox("Use Material Miracle in Cosmic Exploration".Loc(), ref UseMaterialMiracle);
            changed |= ImGui.Checkbox("Two-step missions: save the last Material Miracle for the final item###SaveMaterialMiracleForFinal".Loc(), ref SaveMaterialMiracleForFinal);
            if (TcUi.InfoMarker())
                RuleTip("Two-step Cosmic Exploration missions: save the last Material Miracle for the final item instead of the intermediate".Loc(),
                    "For missions that craft an intermediate and then the final item from it. The intermediate rarely misses full quality even without it, while the final item's quality decides the score (or must also be full). Offline measurement: more gold stars and fewer crafts per mission.".Loc());
            changed |= ImGui.Checkbox("Two-step missions: craft the intermediate with a fixed Raphael plan###RequiredQualityIntermediatePlan".Loc(), ref RequiredQualityIntermediatePlan);
            if (TcUi.InfoMarker())
                RuleTip("Two-step Cosmic Exploration missions: craft the intermediate with a fixed Raphael plan that backloads progress".Loc(),
                    "Before the intermediate (required quality) starts, Raphael solves it once with your current stats and progress backloaded. If that plan reaches the required quality with every step on Normal, it is played step by step (steps that can't be used are skipped) and Material Miracle is not used on it. Otherwise, or if the solve isn't ready in time, the Expert Recipe Solver crafts it as before and says why in chat (once per recipe, stats and reason).".Loc());
            changed |= ImGui.Checkbox("Two-step missions: use a slightly short plan, adjust on ??###RequiredQualityPlanAdaptOnGood".Loc(Condition.Good.ToLocalizedString()), ref RequiredQualityPlanAdaptOnGood);
            if (TcUi.InfoMarker())
                RuleTip("Two-step Cosmic Exploration missions: if that plan falls a little short of the required quality, still use it and adjust on ??".Loc(Condition.Good.ToLocalizedString()),
                    "Only when, with every step on Normal, the plan is short by no more than what ?? adds to its smallest touch. On ??, a touch from the next ?? steps is moved up; if the rest of the plan still can't reach the required quality, one of ?? (?? only), ??, ??, ?? or ?? (?? only) is added when the craft can still be finished. Without ?? on a touch the craft can still fail. Offline measurement (an intermediate 12 short): clearly more successes than the Expert Recipe Solver. Off: the Expert Recipe Solver crafts it as before.".Loc(
                Condition.Good.ToLocalizedString(), Condition.Good.ToLocalizedString(), RequiredQualityPlanSolver.PullAheadWindow, Skills.PreciseTouch.NameOfAction(), Condition.Good.ToLocalizedString(),
                Skills.HastyTouch.NameOfAction(), Skills.PrudentTouch.NameOfAction(), Skills.BasicTouch.NameOfAction(), Skills.TricksOfTrade.NameOfAction(), Condition.Good.ToLocalizedString(), Condition.Good.ToLocalizedString()));
            changed |= ImGui.Checkbox("Two-step missions: if short, try a plan without backloaded progress###RequiredQualityPlanTryNoBackload".Loc(), ref RequiredQualityPlanTryNoBackload);
            if (TcUi.InfoMarker())
                RuleTip("Two-step Cosmic Exploration missions: if the backloaded plan falls short of the required quality, first try a Raphael plan that doesn't backload progress".Loc(),
                    "Raphael solves once more without backloading progress (another 10 seconds or so before the first craft with these stats; both solves together still wait at most ?? seconds). That plan is played step by step only if, with every step on Normal, it reaches the required quality, it can't finish early on ?? before its last quality step, and the ?? and ?? it uses can be used right now (enough Crafter's Delineations). Otherwise the two options above apply as before. Offline measurement (specialist, required quality 18900): 100% success in 30 steps, versus about 99% in 49 steps for the Expert Recipe Solver. Off: as before.".Loc(
                (int)RequiredQualityPlan.WaitLimit.TotalSeconds, Condition.Malleable.ToLocalizedString(), Skills.HeartAndSoul.NameOfAction(), Skills.QuickInnovation.NameOfAction()));
            changed |= ImGui.Checkbox("Two-step missions: craft to the quality target from another plugin (ICE)###MissionFinalQualityTarget".Loc(), ref MissionFinalQualityTarget);
            if (TcUi.InfoMarker())
                RuleTip("Two-step Cosmic Exploration missions: when another plugin (ICE) sends a quality target for the second final item, craft to that target".Loc(),
                    "Only for the final item, only without Material Miracle charges left, and only while the Expert Recipe Solver would craft it. If the fixed Raphael plan (progress backloaded, best quality) reaches the target with every step on Normal, that plan is played and adjusted on ??; otherwise the Expert Recipe Solver aims at the target instead of full quality. The target lives only in memory and is cleared when the mission ends. Off: the final item is always crafted for full quality as before.".Loc(Condition.Good.ToLocalizedString()));
            changed |= ImGui.Checkbox("Cosmic Exploration expert recipes: fixed Raphael plan when it reaches full quality###CosmicExpertFixedMacro".Loc(), ref CosmicExpertFixedMacro);
            if (TcUi.InfoMarker())
                RuleTip("Cosmic Exploration expert recipes: use a fixed Raphael plan when it reaches full quality with every step on Normal".Loc(),
                    "Not for the required-quality intermediate of two-step missions, nor when another plugin (ICE) sent a quality target. Before the craft starts, Raphael solves once with your current stats and progress backloaded; if that plan reaches the maximum quality with every step on Normal, it is played step by step (Material Miracle is not used) and adjusted on ?? if quality falls short. Recipes whose plan can't reach the maximum quality with every step on Normal (for example the final item of two-step missions) are crafted by the Expert Recipe Solver as before; this is only written to the log. If the solve fails or isn't ready in time, the Expert Recipe Solver crafts it and says why in chat (once per recipe, stats and reason). Off: the Expert Recipe Solver as before.".Loc(Condition.Good.ToLocalizedString()));
            changed |= ImGui.Checkbox("Two-step missions: mission-chain solver settings###MissionChainSettings".Loc(), ref MissionChainSettings);
            if (TcUi.InfoMarker())
                RuleTip("Two-step Cosmic Exploration missions: use the mission-chain solver settings for the intermediate and the final item".Loc(), MissionChainHelp());
        }
        ImGui.Unindent();
        if (ImGuiEx.ButtonCtrl("Reset Expert Solver Settings To Default".Loc()))
        {
            P.Config.ExpertSolverConfig = new();
            changed |= true;
        }
        return changed;
    }

    // 勾選框只放短標籤：完整規則句與原本的說明合在同一個說明圖示裡，只在滑鼠指著時才組字串。
    internal static void RuleTip(string rule, string help)
    {
        using var tip = TcUi.BeginTooltip();
        ImGui.TextUnformatted(rule);
        ImGui.Spacing();
        ImGui.TextUnformatted(help);
    }

    // 必要品質那三格共用的說明，三個說明圖示都帶它。
    private static string RequiredQualityHelp()
        => "Required quality means the craft fails below it, so these rules aim at the chance of reaching it rather than average quality. They only apply to expert recipes with required quality.".Loc();

    private static string ConditionTweaks2Help()
        => "1) Recipes with required quality: if the quality phase starts with durability (counting ??) at 25 or less, use ?? first so the following ?? costs no durability.\n2) Before the quality phase, on ??: use ?? once at least 50 durability is missing (before: 55; on 60-durability recipes that is durability 10 or less).\n3) Recipes with required quality, still short of ?? and ?? under 10 stacks: on ?? / ??, use ?? first and leave ?? to the next step.\n4) Recipes without required quality, ?? under 10 stacks: on ??, use ?? instead of ?? when CP allows.\nOffline measurement: required-quality Cosmic Exploration recipes succeed 0.1~2.3 points more often, other expert recipes reach full quality 0.2~1.4 points more often, 0.2~0.7 fewer steps per craft. Final items crafted without Material Miracle reach full quality more often but fail to finish 0.1~0.2 points more often (rule 4). Off: as before.".Loc(
            Skills.Manipulation.NameOfAction(), Skills.TrainedPerfection.NameOfAction(), Skills.PreparatoryTouch.NameOfAction(),
            Condition.Pliant.ToLocalizedString(), Skills.ImmaculateMend.NameOfAction(),
            ProgressString, Buffs.InnerQuiet.NameOfBuff(), Condition.Good.ToLocalizedString(), Condition.Excellent.ToLocalizedString(), Skills.PreciseTouch.NameOfAction(), ProgressString,
            Buffs.InnerQuiet.NameOfBuff(), Condition.Primed.ToLocalizedString(), Skills.Innovation.NameOfAction(), Skills.Observe.NameOfAction());

    private static string LowDurabilityStuckRepairHelp()
        => "Applies only when durability is too low for any action that uses it (5 or less, 3 or less on ??); the option above already applies at 10 or less. Waiting for ?? costs less CP, so this trades success for time. Offline measurement (742-type required-quality Cosmic Exploration recipes): success 0.6~0.8 points lower non-specialist, 0.07 lower specialist; 2~5 fewer steps per craft, and crafts of 70 steps or more drop from 4~6% to 0.3~3%. Some other expert recipes drop more (up to about 6 points). Off by default; turn on only if time matters more than success.".Loc(
            Condition.Sturdy.ToLocalizedString(), Condition.Pliant.ToLocalizedString());

    // 列出的欄位與值必須和 ExpertSolver.EffectiveConfig 的任務鏈覆寫一致；選項名稱沿用上面勾選的同一份翻譯。
    private static string MissionChainHelp()
        => "Only on the intermediate and the final item of two-step missions (both expert recipes), these options are overridden; your choices above are not changed:\n- ??: on\n- ??: off\n- ??: off\n- Final item only, ??: off (the intermediate keeps your choice; once the final item has used Material Miracle and it has worn off, your choice applies again)\nOffline measurement with the opener options at default: more full-quality final items and more successful missions. Other recipes are not affected. Turn this off to always use your own choices.".Loc(
            "Allow ?? during unfavourable ?? without buffs".Loc(Skills.Observe.NameOfAction(), ConditionString),
            "If ?? ?? during ??, use ?? + ??".Loc(Condition.Malleable.ToLocalizedString(), ConditionString, Skills.MuscleMemory.NameOfAction(), Skills.HeartAndSoul.NameOfAction(), Skills.IntensiveSynthesis.NameOfAction()),
            "Use ?? on ?? ??, if ?? is already active".Loc(Skills.Manipulation.NameOfAction(), Condition.Primed.ToLocalizedString(), ConditionString, Skills.Veneration.NameOfAction()),
            "Adaptively switch to finishing progress first when the craft would otherwise be lost".Loc());
}
