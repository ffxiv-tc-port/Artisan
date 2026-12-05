using Artisan.RawInformation.Character;
using ECommons;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Action = Lumina.Excel.Sheets.Action;
using Status = Lumina.Excel.Sheets.Status;

namespace Artisan.RawInformation
{
    public class LuminaSheets
    {

        public static Dictionary<uint, Recipe>? RecipeSheet;

        public static ILookup<string, Recipe>? recipeLookup;

        public static Dictionary<uint, GatheringItem>? GatheringItemSheet;

        public static Dictionary<uint, SpearfishingItem>? SpearfishingItemSheet;

        public static Dictionary<uint, GatheringPointBase>? GatheringPointBaseSheet;

        public static Dictionary<uint, FishParameter>? FishParameterSheet;

        public static Dictionary<uint, ClassJob>? ClassJobSheet;

        public static Dictionary<uint, Item>? ItemSheet;

        public static Dictionary<uint, Action>? ActionSheet;

        public static Dictionary<uint, Status>? StatusSheet;

        public static Dictionary<uint, CraftAction>? CraftActions;

        public static Dictionary<uint, RecipeLevelTable>? RecipeLevelTableSheet;

        public static Dictionary<uint, Addon>? AddonSheet;

        public static Dictionary<uint, SpecialShop>? SpecialShopSheet;

        // Item.PriceMid is populated even for items only obtainable via SpecialShop
        // (tribal/GC scrip, item-for-item trades) that no NPC actually sells for gil.
        // Cross-reference GilShopItem to confirm an item is really purchasable with gil.
        public static HashSet<uint>? GilShopItemIds;

        public static Dictionary<uint, LogMessage>? LogMessageSheet;

        public static Dictionary<uint, ItemFood>? ItemFoodSheet;

        public static Dictionary<uint, ENpcResident>? ENPCResidentSheet;

        public static Dictionary<uint, Quest>? QuestSheet;

        public static Dictionary<uint, CompanyCraftPart>? WorkshopPartSheet;

        public static Dictionary<uint, CompanyCraftProcess>? WorkshopProcessSheet;

        public static Dictionary<uint, CompanyCraftSequence>? WorkshopSequenceSheet;

        public static Dictionary<uint, CompanyCraftSupplyItem>? WorkshopSupplyItemSheet;

        public static void Init()
        {
            // 排序鍵與 recipeLookup 的鍵都是成品名，只取決於成品 id：每個成品只轉一次字串（一萬多道配方約一萬個相異成品）。
            var resultNames = new Dictionary<uint, string>();
            string ResultName(Recipe r)
            {
                if (!resultNames.TryGetValue(r.ItemResult.RowId, out var name))
                    resultNames[r.ItemResult.RowId] = name = r.ItemResult.Value.Name.ToDalamudString().ToString();
                return name;
            }

            RecipeSheet = Svc.Data?.GetExcelSheet<Recipe>()?
           .Where(x => x.ItemResult.RowId > 0)
                .DistinctBy(x => x.RowId)
                .OrderBy(x => x.RecipeLevelTable.Value.ClassJobLevel)
                .ThenBy(ResultName)
                .ToDictionary(x => x.RowId, x => x);

            // Preprocess the recipe data into a lookup table (ILookup) for faster access.
            recipeLookup = LuminaSheets.RecipeSheet.Values
                .ToLookup(ResultName);

            GatheringItemSheet = Svc.Data?.GetExcelSheet<GatheringItem>()?
                .Where(x => x.GatheringItemLevel.Value.GatheringItemLevel > 0)
                .ToDictionary(i => i.RowId, i => i);

            SpearfishingItemSheet = Svc.Data?.GetExcelSheet<SpearfishingItem>()?
                .Where(x => x.GatheringItemLevel.Value.GatheringItemLevel > 0)
                .ToDictionary(i => i.RowId, i => i);

            GatheringPointBaseSheet = Svc.Data?.GetExcelSheet<GatheringPointBase>()?
               .Where(x => x.GatheringLevel > 0)
               .ToDictionary(i => i.RowId, i => i);

            FishParameterSheet = Svc.Data?.GetExcelSheet<FishParameter>()?
                 .Where(x => x.GatheringItemLevel.Value.GatheringItemLevel > 0)
                 .ToDictionary(i => i.RowId, i => i);

            ClassJobSheet = Svc.Data?.GetExcelSheet<ClassJob>()?
                       .ToDictionary(i => i.RowId, i => i);

            ItemSheet = Svc.Data?.GetExcelSheet<Item>()?
                       .ToDictionary(i => i.RowId, i => i);

            ActionSheet = Svc.Data?.GetExcelSheet<Action>()?
                        .ToDictionary(i => i.RowId, i => i);

            StatusSheet = Svc.Data?.GetExcelSheet<Status>()?
                       .ToDictionary(i => i.RowId, i => i);

            CraftActions = Svc.Data?.GetExcelSheet<CraftAction>()?
                       .ToDictionary(i => i.RowId, i => i);

            RecipeLevelTableSheet = Svc.Data?.GetExcelSheet<RecipeLevelTable>()?
                       .ToDictionary(i => i.RowId, i => i);

            AddonSheet = Svc.Data?.GetExcelSheet<Addon>()?
                       .ToDictionary(i => i.RowId, i => i);

            SpecialShopSheet = Svc.Data?.GetExcelSheet<SpecialShop>()?
                       .ToDictionary(i => i.RowId, i => i);

            GilShopItemIds = Svc.Data?.GetSubrowExcelSheet<GilShopItem>()?
                       .SelectMany(row => row)
                       .Select(i => i.Item.RowId)
                       .ToHashSet();

            LogMessageSheet = Svc.Data?.GetExcelSheet<LogMessage>()?
                       .ToDictionary(i => i.RowId, i => i);

            ItemFoodSheet = Svc.Data?.GetExcelSheet<ItemFood>()?
                       .ToDictionary(i => i.RowId, i => i);

            ENPCResidentSheet = Svc.Data?.GetExcelSheet<ENpcResident>()?
                       .Where(x => x.Singular.ExtractText().Length > 0)
                       .ToDictionary(i => i.RowId, i => i);

            QuestSheet = Svc.Data?.GetExcelSheet<Quest>()?
                        .Where(x => x.Id.ExtractText().Length > 0)
                        .ToDictionary(i => i.RowId, i => i);

            WorkshopPartSheet = Svc.Data?.GetExcelSheet<CompanyCraftPart>()?
                       .ToDictionary(i => i.RowId, i => i);

            WorkshopProcessSheet = Svc.Data?.GetExcelSheet<CompanyCraftProcess>()?
                       .ToDictionary(i => i.RowId, i => i);

            WorkshopSequenceSheet = Svc.Data?.GetExcelSheet<CompanyCraftSequence>()?
                       .ToDictionary(i => i.RowId, i => i);

            WorkshopSupplyItemSheet = Svc.Data?.GetExcelSheet<CompanyCraftSupplyItem>()?
                       .ToDictionary(i => i.RowId, i => i);

            Svc.Log.Debug("Lumina sheets initialized");
        }

        public static void Dispose()
        {
            // 刻意不清空靜態表：卸載後才收尾的背景工作（例如僱員快取重建）還會讀，清空只會讓它們擲 NRE；表跟著插件組件一起回收。
        }

        // 「以成品找第一個配方」：FindFirst 要走整張 RecipeSheet（一萬多列），而 NumberCraftable 每幀每個節點都查。
        // 只建一次成品 id → 配方的表，同一個成品保留 RecipeSheet 列舉順序裡的第一個（＝FindFirst 的答案）。
        private sealed class RecipeByResult(Dictionary<uint, Recipe>? source, Dictionary<uint, Recipe> map)
        {
            public readonly Dictionary<uint, Recipe>? Source = source;
            public readonly Dictionary<uint, Recipe> Map = map;
        }

        private static RecipeByResult? recipeByResult;

        public static bool TryGetFirstRecipeByResult(uint itemId, out Recipe recipe)
        {
            var sheet = RecipeSheet;
            var index = Volatile.Read(ref recipeByResult);
            if (index == null || !ReferenceEquals(index.Source, sheet))
            {
                var map = new Dictionary<uint, Recipe>();
                foreach (var r in sheet!.Values)
                    map.TryAdd(r.ItemResult.RowId, r);
                Volatile.Write(ref recipeByResult, index = new RecipeByResult(sheet, map));
            }
            return index.Map.TryGetValue(itemId, out recipe);
        }
    }

    public static class SheetExtensions
    {
        public static string NameOfAction(this Skills skill, bool raphParseEn = false)
        {
            if (skill == Skills.TouchCombo) return "Touch Combo";
            if (skill == Skills.TouchComboRefined) return "Touch Combo (Refined Touch Route)";
            var id = skill.ActionId(ECommons.ExcelServices.Job.CRP);
            return id == 0 ? "Artisan Recommendation" : id < 100000 ? Svc.Data.GetExcelSheet<Action>(raphParseEn ? Dalamud.Game.ClientLanguage.English : Svc.ClientState.ClientLanguage)[id].Name.ToString() : Svc.Data.GetExcelSheet<CraftAction>(raphParseEn ? Dalamud.Game.ClientLanguage.English : Svc.ClientState.ClientLanguage)[id].Name.ToString();
        }

        public static ushort IconOfAction(this Skills skill, ECommons.ExcelServices.Job job)
        {
            var id = skill.ActionId(job);
            return id == 0 ? default : id < 100000 ? LuminaSheets.ActionSheet[id].Icon : LuminaSheets.CraftActions[id].Icon;
        }

        public static int StandardCPCost(this Skills skill)
        {
            var id = skill.ActionId(ECommons.ExcelServices.Job.CRP);
            return id == 0 ? 0 : id < 100000 ? LuminaSheets.ActionSheet[id].PrimaryCostValue : LuminaSheets.CraftActions[id].Cost;
        }

        public static string GetSkillDescription(this Skills skill)
        {
            var id = skill.ActionId(ECommons.ExcelServices.Job.CRP);
            string description = id == 0 ? "" : id < 100000 ? Svc.Data.Excel.GetSheet<ActionTransient>().GetRow(id).Description.ToDalamudString().ToString() : LuminaSheets.CraftActions[id].Description.ToDalamudString().ToString();
            description = skill switch
            {
                Skills.BasicSynthesis => description.Replace($": %", $": 100%/120%").Replace($"効率：", $"効率：100/120").Replace($"Effizienz: ", $"Effizienz: 100/120"),
                Skills.CarefulSynthesis => description.Replace($": %", $": 150%/180%").Replace($"効率：", $"効率：150/180").Replace($"Effizienz: ", $"Effizienz: 150/180"),
                Skills.RapidSynthesis => description.Replace($": %", $": 250%/500%").Replace($"効率：", $"効率：250/500").Replace($"Effizienz: ", "Effizienz: 250/500"),
                Skills.Groundwork => description.Replace($": %", $": 300%/360%").Replace($"効率：", $"効率：300/360").Replace("Effizienz: ", "Effizienz: 300/360"),
                _ => description
            };
            return description;
        }
        public static string NameOfBuff(this ushort id)
        {
            if (id == 0) return "";

            return LuminaSheets.StatusSheet[id].Name.ToString();
        }

        public static string NameOfItem(this uint id)
        {
            if (id == 0) return "";

            return LuminaSheets.ItemSheet[id].Name.ExtractText();
        }

        // 清單編輯器每幀每列都在要配方名（材料表「用於製作」欄、成品庫存頁），每次都重新解析 SeString。
        // 名字只取決於配方 id 與 RecipeSheet ⇒ 依 RecipeSheet 實例快取；Init 換了新的表就整份重來。
        private sealed class RecipeNameCache(Dictionary<uint, Recipe>? source)
        {
            public readonly Dictionary<uint, Recipe>? Source = source;
            public readonly ConcurrentDictionary<uint, string> Names = new();
        }

        private static RecipeNameCache? recipeNames;

        public static string NameOfRecipe(this uint id)
        {
            if (id == 0) return "";
            if (!LuminaSheets.RecipeSheet.ContainsKey(id))
                return "";

            return id.NameOfRecipeOrThrow();
        }

        /// <summary>
        /// 與 <c>RecipeSheet[id].ItemResult.Value.Name.ToDalamudString().ToString()</c> 同值、同例外（id 不在表上照樣擲），只是記住結果。
        /// </summary>
        public static string NameOfRecipeOrThrow(this uint id)
        {
            var cache = Volatile.Read(ref recipeNames);
            if (cache == null || !ReferenceEquals(cache.Source, LuminaSheets.RecipeSheet))
                Volatile.Write(ref recipeNames, cache = new RecipeNameCache(LuminaSheets.RecipeSheet));
            return cache.Names.GetOrAdd(id, static i => LuminaSheets.RecipeSheet![i].ItemResult.Value.Name.ToDalamudString().ToString());
        }

        /// <summary>
        /// 有沒有任何配方的成品名等於 <paramref name="name"/>；答案與逐列比對 <c>RecipeSheet</c> 的成品名相同。
        /// </summary>
        /// <remarks>
        /// <c>recipeLookup</c> 在 Init 以同一個鍵（成品名）對同一份 <c>RecipeSheet</c> 建好。
        /// 兩者有一個不在時照原式逐列比對（含它原本會擲的例外）。繪製執行緒與背景執行緒都會呼叫。
        /// </remarks>
        public static bool AnyRecipeResultNamed(string name)
        {
            var sheet = LuminaSheets.RecipeSheet;
            var lookup = LuminaSheets.recipeLookup;
            if (sheet == null || lookup == null)
                return sheet!.Any(x => x.Value.ItemResult.Value.Name.ToDalamudString().ToString() == name);
            return lookup.Contains(name);
        }

        public static string NameOfQuest(this ushort id)
        {
            if (id == 9998 || id == 9999)
                id = 1493;

            if (id > 0)
            {
                var digits = id.ToString().Length;
                if (LuminaSheets.QuestSheet!.Any(x => Convert.ToInt16(x.Value.Id.ToString().GetLast(digits)) == id))
                {
                    return LuminaSheets.QuestSheet!.First(x => Convert.ToInt16(x.Value.Id.ToString().GetLast(digits)) == id).Value.Name.ExtractText().Replace("", "").Trim();
                }
            }
            return "";

        }

        public static bool MissionHasMaterialMiracle(this Recipe recipe) => recipe.MissionMaterialMiracle().Has;

        private static int sheetFallbackNoticed;

        // 宇宙查表退回預設值時在聊天欄提示，每支查表只提示一次（bit 區分）。會在背景執行緒呼叫 ⇒ 排到框架執行緒再印。
        private static void NoticeSheetFallback(int bit, string what, string fallback, uint recipeId, Exception e)
        {
            if ((Interlocked.Or(ref sheetFallbackNoticed, bit) & bit) != 0)
                return;
            try
            {
                var reason = $"{e.GetType().Name}: {e.Message}";
                _ = Svc.Framework.Run(() => Svc.Chat.PrintError(
                    $"[Artisan] 讀不到宇宙任務資料表的「{what}」（配方 {recipeId}），已改當成{fallback}處理；之後其他配方也照這樣處理、不再提示。原因：{reason}。若遊戲剛改版，請等插件更新。"));
            }
            catch (Exception)
            {
                // 提示失敗不影響退回值；Error 已記在 log。
            }
        }

        private static readonly ConcurrentDictionary<uint, int> hardPlusItemsByRecipe = new();

        /// <summary>
        /// 高難+ 任務（<c>WKSMissionUnit.LevelGroup</c> 6）裡按品質百分比計分的收藏品成品要交幾件（金星門檻 ÷ 每件上限 1000）；
        /// 不是這種配方回 0。這種成品每件滿品質才拿得到 1000，金星要每件都滿。查不到資料回 0（＝不當成高難+）。
        /// </summary>
        public static int HardPlusScoredItems(this Recipe recipe)
        {
            if (hardPlusItemsByRecipe.TryGetValue(recipe.RowId, out var known))
                return known;
            try
            {
                if (recipe.IsExpert || !recipe.ItemResult.Value.AlwaysCollectable || recipe.CollectableMetadataKey != 7)
                    return hardPlusItemsByRecipe[recipe.RowId] = 0;
                var id = recipe.RowId;
                var missionRec = Svc.Data.GetExcelSheet<WKSMissionRecipe>().FirstOrDefault(r => r.Recipe.Any(x => x.RowId == id));
                if (missionRec.RowId == 0)
                    return hardPlusItemsByRecipe[id] = 0;
                var unit = Svc.Data.GetExcelSheet<WKSMissionUnit>().FirstOrDefault(u => u.WKSMissionRecipe.RowId == missionRec.RowId);
                return hardPlusItemsByRecipe[id] = unit.RowId != 0 && unit.LevelGroup == 6 ? Math.Max(1, unit.GoldStarRequirement / 1000) : 0;
            }
            catch (Exception e)
            {
                Svc.Log.Error($"Error in HardPlusScoredItems（配方 {recipe.RowId}，之後當成不是高難+、不再重查）: {e}");
                NoticeSheetFallback(1, "高難+ 計分件數", "不是高難+ 任務", recipe.RowId, e);
                return hardPlusItemsByRecipe[recipe.RowId] = 0;
            }
        }

        /// <summary>宇宙連續製作任務（同一任務先做中間素材、再用它做成品）裡的一組配方；不是回 default。</summary>
        public readonly record struct MissionChain(uint MissionId, uint IntermediateRecipe, uint FinalRecipe)
        {
            public bool IsIntermediate(uint recipeId) => IntermediateRecipe != 0 && recipeId == IntermediateRecipe;
            public bool IsFinal(uint recipeId) => FinalRecipe != 0 && recipeId == FinalRecipe;
        }

        private static readonly ConcurrentDictionary<uint, MissionChain> missionChainByRecipe = new();

        /// <summary>
        /// 這道配方所屬的宇宙任務是不是「中間素材→成品」連續製作，而且品質會影響結果：
        /// 中間素材的必要品質＝滿品質（不滿＝製作失敗）、成品有必要品質或是按品質計分的收藏品，兩道都是專家配方。
        /// 只看遊戲資料表；查不到或不符合回 default。依配方 id 記住（資料表行程內不變）；解算器每步都會問。
        /// </summary>
        public static MissionChain MissionChainOf(this Recipe recipe)
        {
            if (recipe.RowId == 0)
                return default;
            if (missionChainByRecipe.TryGetValue(recipe.RowId, out var known))
                return known;
            try
            {
                var id = recipe.RowId;
                var missionRec = Svc.Data.GetExcelSheet<WKSMissionRecipe>().FirstOrDefault(r => r.Recipe.Any(x => x.RowId == id));
                if (missionRec.RowId == 0)
                    return missionChainByRecipe[id] = default;
                var recipes = missionRec.Recipe.Where(x => x.RowId != 0 && x.IsValid).Select(x => x.Value).ToList();
                foreach (var inter in recipes)
                {
                    var item = inter.ItemResult.RowId;
                    var final = recipes.FirstOrDefault(f => f.RowId != inter.RowId && f.Ingredient.Any(i => i.RowId == item));
                    if (final.RowId == 0 || !inter.IsExpert || !final.IsExpert)
                        continue;
                    if (inter.RequiredQuality == 0 || inter.RequiredQuality < global::Artisan.CraftingLogic.Calculations.RecipeMaxQuality(inter))
                        continue;
                    if (final.RequiredQuality == 0 && !(final.ItemResult.Value.AlwaysCollectable && final.CollectableMetadataKey == 7))
                        continue;
                    if (id != inter.RowId && id != final.RowId)
                        continue;
                    var unit = Svc.Data.GetExcelSheet<WKSMissionUnit>().FirstOrDefault(u => u.WKSMissionRecipe.RowId == missionRec.RowId);
                    return missionChainByRecipe[id] = new MissionChain(unit.RowId, inter.RowId, final.RowId);
                }
                return missionChainByRecipe[id] = default;
            }
            catch (Exception e)
            {
                Svc.Log.Error($"Error in MissionChainOf（配方 {recipe.RowId}，之後當成不是連續製作任務、不再重查）: {e}");
                NoticeSheetFallback(2, "連續製作任務", "不是連續製作任務", recipe.RowId, e);
                return missionChainByRecipe[recipe.RowId] = default;
            }
        }

        // 配方設定每幀都會問；答案只取決於配方 id 與遊戲資料表（行程內不變），所以依配方 id 記住、不必作廢。
        // 查表擲例外也記住退回值（同上兩支）：資料表不變、例外每次都會重演，不記會每幀重掃表、每幀一行 Error。繪製執行緒與背景執行緒都會呼叫。
        private static readonly ConcurrentDictionary<uint, (bool Has, uint Charges)> materialMiracleByRecipe = new();

        /// <summary>
        /// 這個配方所屬的宇宙探索任務有沒有奇蹟之材,以及**給幾次**。
        /// </summary>
        /// <remarks>
        /// 🔑 <c>Charges</c> 讀的是 <c>WKSMissionToDo.Unknown14</c>。
        /// ⚠️ 不是 <c>Unknown15</c>:它在**完全沒有奇蹟之材**的任務上也恆為 3。
        /// 🔴 回傳值取 <c>Max(1, …)</c> 是刻意的 fail-safe:欄位對應萬一是錯的,最壞也只是退回
        /// 1,不會變成 0(那等於奇蹟之材在模擬器裡整個消失,而且是靜默的)。
        /// 📌 實機那條路**不吃這個值** —— <c>Crafting.MaterialMiracleCharges()</c> 直接問
        /// <c>DutyActionManager</c>。這裡只影響模擬器/前瞻,所以就算讀錯也不會改變實機行為。
        /// </remarks>
        public static (bool Has, uint Charges) MissionMaterialMiracle(this Recipe recipe)
        {
            if (materialMiracleByRecipe.TryGetValue(recipe.RowId, out var known))
                return known;

            try
            {

                Svc.Data.GameData.Options.PanicOnSheetChecksumMismatch = false;
                var id = recipe.RowId;
                //First, find the MissionRecipe with our recipe
                var missionRec = Svc.Data.GetExcelSheet<WKSMissionRecipe>().FirstOrDefault(missionRec => missionRec.Recipe.Any(recipe =>  recipe.RowId == id));
                //Bail if there's no MissionRecipe (this isn't a Cosmic Craft)
                if (missionRec.RowId == 0)
                    return materialMiracleByRecipe[id] = (false, 0);

                //Next, find the MissionUnit that has our MissionRecipe row
                var missionUnit = Svc.Data.GetExcelSheet<WKSMissionUnit>().First(missionUnit => missionUnit.WKSMissionRecipe.RowId == missionRec.RowId);

                //Get the MissionToDo from the MissionUnit
                // Lumina's WKSMissionUnit schema exposes this as a MissionToDo row-ref collection;
                // take the first entry.
                var missionToDo = missionUnit.MissionToDo[0].Value;

                //Svc.Log.Verbose($"{id} -> {missionRec.RowId} -> {missionUnit.RowId} -> {missionToDo.RowId} -> {missionToDo.Unknown0}");
                if (missionToDo.Unknown0 != (uint)Skills.MaterialMiracle)
                    return materialMiracleByRecipe[id] = (false, 0);

                return materialMiracleByRecipe[id] = (true, Math.Max(1u, (uint)missionToDo.Unknown14));
            }
            catch (Exception e)
            {
                Svc.Log.Error($"Error in MissionMaterialMiracle（配方 {recipe.RowId}，之後當成沒有奇蹟之材、不再重查）: {e}");
                NoticeSheetFallback(4, "奇蹟之材次數", "沒有奇蹟之材", recipe.RowId, e);
                return materialMiracleByRecipe[recipe.RowId] = (false, 0);
            }
        }
    }
}
