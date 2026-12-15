using Artisan.GameInterop;
using Artisan.RawInformation.Character;
using ECommons.ExcelServices;
using Lumina.Excel.Sheets;
using System.Diagnostics.CodeAnalysis;

namespace Artisan.CraftingLogic;

/// <summary>按下開始製作之前的檢查用：照目前的職業與能力值建出這道配方的 CraftState（起始品質＝不放 HQ 素材）。</summary>
internal static class PreStartCraft
{
    /// <summary>目前不是這道配方的職業（還沒換好，能力值算不準）回 false。只在框架執行緒呼叫。</summary>
    internal static bool TryBuild(Recipe recipe, [NotNullWhen(true)] out CraftState? craft)
    {
        var job = (Job)((uint)Job.CRP + recipe.CraftType.RowId);
        if (CharacterInfo.JobID != job)
        {
            craft = null;
            return false;
        }
        craft = Crafting.BuildCraftStateForRecipe(CharacterStats.GetCurrentStats(), job, recipe);
        craft.InitialQuality = Simulator.GetStartingQuality(recipe, false, craft.StatLevel);
        return true;
    }
}
