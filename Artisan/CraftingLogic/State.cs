using Artisan.CraftingLogic.CraftData;
using Artisan.RawInformation.Character;
using System.Text;

namespace Artisan.CraftingLogic;

public record class CraftState
{
    // player stats
    public int StatCraftsmanship;
    public int StatControl;
    public int StatCP;
    public int StatLevel;
    public bool UnlockedManipulation;
    public bool Specialist;
    public bool SplendorCosmic;

    // recipe stats
    public bool CraftHQ;
    public bool CraftCollectible;
    public bool CraftExpert;
    public bool IshgardExpert;
    public int CraftLevel; // Recipe.RecipeLevelTable.ClassJobLevel
    public int CraftDurability; // Recipe.RecipeLevelTable.Durability * Recipe.DurabilityFactor / 100
    public int CraftProgress; // Recipe.RecipeLevelTable.Difficulty * Recipe.DifficultyFactor / 100
    public int CraftProgressDivider; // Recipe.RecipeLevelTable.ProgressDivider
    public int CraftProgressModifier; // Recipe.RecipeLevelTable.ProgressModifier
    public int CraftQualityDivider; // Recipe.RecipeLevelTable.QualityDivider
    public int CraftQualityModifier; // Recipe.RecipeLevelTable.QualityModifier
    public int CraftQualityMax; // Recipe.RecipeLevelTable.Quality * Recipe.QualityFactor / 100
    public int CraftQualityMin1; // min/first breakpoint
    public int CraftQualityMin2;
    public int CraftQualityMin3;
    public int CraftRequiredQuality;
    // 配方表的最大品質（遊戲回報的品質上限）。CraftQualityMax 在有必要品質的配方上被改成門檻，Raphael 解的快取鍵也用它，所以另存。
    public int CraftQualityCap;
    public int QualityCeiling => CraftQualityCap > 0 ? CraftQualityCap : CraftQualityMax;
    public int CraftRecommendedCraftsmanship;
    //public int CraftRecommendedControl;
    public float[] CraftConditionProbabilities = { }; // TODO: this assumes that new condition does not depend on prev - this is what my preliminary findings suggest (except for forced transitions)
    public byte CollectableMetadataKey;
    public bool IsCosmic;
    public ConditionFlags ConditionFlags;
    public bool MissionHasMaterialMiracle;
    // 這個宇宙任務給幾次奇蹟之材(來源與校準見 LuminaSheets.MissionMaterialMiracle)。
    // ⚠️ **只有模擬器用**:實機的次數由 Crafting.MaterialMiracleCharges() 向 DutyActionManager 取。
    public uint MissionMaterialMiracleCharges;
    public int InitialQuality;

    public uint ItemId;
    public uint RecipeId;

    public Lumina.Excel.Sheets.Recipe Recipe;
    public Lumina.Excel.Sheets.RecipeLevelTable LevelTable;

    public static float[] NormalCraftConditionProbabilities(int statLevel) => [1, statLevel >= 63 ? 0.25f : 0.2f, 0.04f];
    public static float[] EWRelicT1CraftConditionProbabilities() => [1, 0.03f, 0, 0, 0.12f, 0.12f, 0.12f, 0, 0, 0.12f];
    public static float[] EWRelicT2CraftConditionProbabilities() => [1, 0.04f, 0, 0, 0, 0.15f, 0.12f, 0.12f, 0.15f, 0.12f];
    public static float[] EW5StarCraftConditionProbabilities() => [1, 0.04f, 0, 0, 0.12f, 0.12f, 0.10f, 0.10f, 0.12f, 0.12f];
}

public record class StepState
{
    public int Index;
    public int Progress;
    public int Quality;
    public int Durability;
    public int RemainingCP;
    public Condition Condition;
    public int IQStacks;
    public int WasteNotLeft;
    public int ManipulationLeft;
    public int GreatStridesLeft;
    public int InnovationLeft;
    public int VenerationLeft;
    public int MuscleMemoryLeft;
    public int FinalAppraisalLeft;
    public int CarefulObservationLeft;
    public bool HeartAndSoulActive;
    public bool HeartAndSoulAvailable;
    public bool PrevActionFailed;
    public int ExpedienceLeft;
    public int QuickInnoLeft;
    public bool QuickInnoAvailable;
    public bool TrainedPerfectionAvailable;
    public bool TrainedPerfectionActive;
    public Skills PrevComboAction;
    // 下一個上級加工吃得到連擊減價：前一步是觀察，或是「接在加工後面」的中級加工（遊戲不認沒連上的中級加工）。
    public bool AdvancedTouchComboReady;
    public uint MaterialMiracleCharges;
    public bool MaterialMiracleActive;
    // 奇蹟之材是**實時**(45 秒)而不是回合數的 buff。
    // 前瞻模擬沒有時鐘,只能用「還剩幾個動作」當代理,見 Simulator.MaterialMiracleDurationSteps。
    // 🔑 實機有時鐘:這個欄位由 Crafting 用 Environment.TickCount64 換算後覆蓋掉模擬器的估計值,
    //    而「有沒有」一律以遊戲狀態列為準(見 Crafting.MaterialMiracleStepsLeftFromClock)。
    public int MaterialMiracleStepsLeft;
    // 這場製作放過奇蹟之材（放了之後一路為真）；遊戲不給這個值，實機沿用預測步的值。
    public bool MaterialMiracleUsed;
    public int ObserveCounter;

    public override string ToString() => $"#{Index} {Condition}: {Progress}/{Quality}/{Durability}/{RemainingCP}; {BuffsString()}; Prev={PrevComboAction}{(PrevActionFailed ? " (failed)" : "")}";

    public string BuffsString()
    {
        var sb = new StringBuilder($"IQ={IQStacks}");
        if (WasteNotLeft > 0)
            sb.Append($", WN={WasteNotLeft}");
        if (ManipulationLeft > 0)
            sb.Append($", Manip={ManipulationLeft}");
        if (GreatStridesLeft > 0)
            sb.Append($", GS={GreatStridesLeft}");
        if (InnovationLeft > 0)
            sb.Append($", Inno={InnovationLeft}");
        if (VenerationLeft > 0)
            sb.Append($", Vene={VenerationLeft}");
        if (MuscleMemoryLeft > 0)
            sb.Append($", MuMe={MuscleMemoryLeft}");
        if (FinalAppraisalLeft > 0)
            sb.Append($", FA={FinalAppraisalLeft}");
        if (ExpedienceLeft > 0)
            sb.Append($", Expedience={ExpedienceLeft}");
        sb.Append($", CO={CarefulObservationLeft}, HS={(HeartAndSoulActive ? "active" : HeartAndSoulAvailable ? "avail" : "none")}");
        sb.Append($", QuickInno:{QuickInnoAvailable}/{QuickInnoLeft}/{InnovationLeft}");
        sb.Append($", MaterialMiracleActive:{MaterialMiracleActive}({MaterialMiracleStepsLeft}) / {MaterialMiracleCharges}");
        return sb.ToString();
    }
}
