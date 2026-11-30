using Artisan.RawInformation.Character;
using System;
using System.Collections.Generic;

namespace Artisan.CraftingLogic.Solvers;

public class MacroSolverSettings
{
    public class Macro
    {
        public int ID;
        public string Name = "";
        public MacroOptions Options = new();
        public List<MacroStep> Steps = new();
    }

    public class MacroOptions
    {
        public bool SkipQualityIfMet = false;
        public bool UpgradeQualityActions = false;
        public bool UpgradeProgressActions = false;
        public bool SkipObservesIfNotPoor = false;
        public int MinCraftsmanship = 0;
        public int ExactCraftsmanship = 0;
        public int MinControl = 0;
        public int MinCP = 0;
        /// <summary>Raphael 求這份解時沒帶 --backload-progress。舊快取沒有這欄（false）＝不知道，可能是後置進展下求的。</summary>
        public bool RaphaelNoBackload = false;
        /// <summary>這份解已用哪個快取鍵（<c>RaphaelCache.GetKey</c>）在背景求過不後置進展的解；空＝沒有。同一個鍵只試一次。</summary>
        public string RaphaelBackgroundTriedKey = "";
        /// <summary>這份解求出時已套用「確保可靠度達不到最高品質就改用不確保的解」的判斷。舊快取沒有這欄（false）＝沒判過。</summary>
        public bool RaphaelReliabilityChecked = false;
        /// <summary>這份解是會判收藏品省圖紙的版本求的（不論當時適不適用）。舊快取沒有這欄（false）＝沒判過。</summary>
        public bool RaphaelDelineationChecked = false;
    }

    public class MacroStep
    {
        public Skills Action;
        public bool ExcludeFromUpgrade = false;
        public bool ExcludeNormal = false;
        public bool ExcludePoor = false;
        public bool ExcludeGood = false;
        public bool ExcludeExcellent = false;
        public bool ExcludeCentered = false;
        public bool ExcludeSturdy = false;
        public bool ExcludePliant = false;
        public bool ExcludeMalleable = false;
        public bool ExcludePrimed = false;
        public bool ExcludeGoodOmen = false;
        public bool ReplaceOnExclude = false;
        public Skills ReplacementAction = Skills.None;

        public bool HasExcludeCondition =>  ExcludeNormal ||
                                            ExcludeGood ||
                                            ExcludePoor  ||
                                            ExcludeExcellent ||
                                            ExcludeCentered ||
                                            ExcludeSturdy ||
                                            ExcludePliant||
                                            ExcludeMalleable ||
                                            ExcludePrimed ||
                                            ExcludeGoodOmen;
    }

    public List<Macro> Macros = new();

    public void AddNewMacro(Macro macro)
    {
        var rng = new Random();
        macro.ID = rng.Next(1, 50000);
        while (FindMacro(macro.ID) != null)
            macro.ID = rng.Next(1, 50000);
        Macros.Add(macro);
    }

    public Macro? FindMacro(int id) => Macros.Find(m => m.ID == id);
}
