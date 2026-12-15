using Artisan.CraftingLogic;

namespace Artisan.CraftingLists
{
    /// <summary>
    /// 製作清單裡設成簡易製作（NQOnly）、但配方還不能簡易製作而改走一般製作的那一列：只做進展。
    /// 那一列要的是 NQ，跑品質循環（或等 Raphael 求解）只是白花時間。
    /// 專家、必要品質、收藏品、宇宙配方照原本的解算器：它們要品質才做得完或才有價值。
    /// </summary>
    internal static class NqProgressOnly
    {
        internal static bool UseProgressOnly(bool listRunning, bool nqOnly, bool expert, int requiredQuality, bool collectible, bool cosmic)
            => listRunning && nqOnly && !expert && requiredQuality == 0 && !collectible && !cosmic;

        /// <summary>
        /// 正在跑（沒暫停）的清單目前這一列就是 <paramref name="craft"/> 的配方、且該列要求只做進展。
        /// 列的選項照 ProcessList 的查法（含先做素材插入的列）；暫停中玩家手動做同一個配方不算。
        /// </summary>
        internal static bool ForCurrentListRow(CraftState craft)
        {
            if (!CraftingListUI.Processing || CraftingListFunctions.Paused || CraftingListUI.CurrentProcessedItem != craft.RecipeId)
                return false;

            var options = ListPrecraft.OptionsFor(CraftingListUI.selectedList, craft.RecipeId, CraftingListFunctions.CurrentIndex);
            return UseProgressOnly(true, options?.NQOnly ?? false, craft.CraftExpert, craft.CraftRequiredQuality, craft.CraftCollectible, craft.IsCosmic);
        }
    }
}
