using ECommons.DalamudServices;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Threading;
using LRecipe = Lumina.Excel.Sheets.Recipe;
using SC = SirenCraft.Core;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>
/// 台服資料表（Lumina，經 <c>Svc.Data</c>）→ SirenCraft <see cref="SC.Recipe"/>。欄位語意照 SirenCraft <c>tools/build_data.py</c>（國服 CSV → recipes.tsv）逐欄對應。
/// 契約：只讀 <c>Svc.Data</c>；任務／收藏品索引第一次呼叫時在鎖內建一次，之後唯讀、可多執行緒呼叫。
/// 刻意不做：名稱只取物品名（SirenCraft 只拿來顯示）；Number 欄 Recipe 型別沒有。
/// </summary>
internal static class SirenRecipes
{
    const int ActMiracle = 41269, ActSteady = 46843;
    static readonly Lock Gate = new();
    static Index? index;

    sealed class Index
    {
        // 配方 → (任務單元, 任務技能, 次數)；同一配方被多個任務用時取第一個（同 build_data 的 setdefault）。
        public readonly Dictionary<uint, (int Unit, int Action, int Charges)> Mission = [];
        // 配方 → 所屬任務中有限時者的最短秒數。
        public readonly Dictionary<uint, int> Seconds = [];
        public readonly Dictionary<int, (int Seconds, int Silver, int Gold)> Units = [];
        // 收藏品：成品物品 → 三檔收藏價值（未乘 10）與只到中／低檔時的獎勵百分比。
        public readonly Dictionary<uint, int[]> Hwd = [], Sat = [], Shar = [], Banka = [];
        public readonly Dictionary<(int Key, uint Item), (int Mid, int Low)> Worth = [];
    }

    static Index Build()
    {
        var x = new Index();
        foreach (var u in Svc.Data.GetExcelSheet<WKSMissionUnit>())
        {
            x.Units[(int)u.RowId] = (u.MissionTime, u.SilverStarRequirement, u.GoldStarRequirement);
            if (u.WKSMissionRecipe.RowId == 0 || u.WKSMissionRecipe.ValueNullable is not { } mr) continue;
            var todo = u.MissionToDo[0].ValueNullable;
            // 次數欄同 Artisan LuminaSheets.MissionMaterialMiracle（Unknown14；Unknown15 在沒有任務技能時也恆為 3）。
            int act = todo is { } t ? (int)t.Unknown0 : 0, cnt = todo is { } t2 ? t2.Unknown14 : 0;
            if (act is not (ActMiracle or ActSteady)) act = cnt = 0;
            foreach (var rr in mr.Recipe)
            {
                if (rr.RowId == 0) continue;
                x.Mission.TryAdd(rr.RowId, ((int)u.RowId, act, cnt));
                if (u.MissionTime > 0) x.Seconds[rr.RowId] = Math.Min(x.Seconds.GetValueOrDefault(rr.RowId, 9999), u.MissionTime);
            }
        }
        void Share(int key, uint item, int low, int mid, int high) { if (high > 0) x.Worth.TryAdd((key, item), (mid * 100 / high, low * 100 / high)); }
        foreach (var row in Svc.Data.GetSubrowExcelSheet<CollectablesShopItem>())
            foreach (var s in row)
                if (s.CollectablesShopRewardScrip.ValueNullable is { } sc)
                    Share(1, s.Item.RowId, sc.LowReward, sc.MidReward, sc.HighReward);
        foreach (var row in Svc.Data.GetExcelSheet<HWDCrafterSupply>())
            foreach (var p in row.HWDCrafterSupplyParams)
            {
                if (p.ItemTradeIn.RowId == 0) continue;
                x.Hwd[p.ItemTradeIn.RowId] = [p.BaseCollectableRating, p.MidCollectableRating, p.HighCollectableRating];
                static int R(RowRef<HWDCrafterSupplyReward> r) => r.ValueNullable?.ScriptRewardAmount ?? 0;
                Share(2, p.ItemTradeIn.RowId, R(p.BaseCollectableReward), R(p.MidCollectableReward), R(p.HighCollectableReward));
            }
        foreach (var row in Svc.Data.GetSubrowExcelSheet<SatisfactionSupply>())
            foreach (var s in row)
            {
                if (s.Item.RowId == 0) continue;
                x.Sat.TryAdd(s.Item.RowId, [s.CollectabilityLow, s.CollectabilityMid, s.CollectabilityHigh]);
                if (s.Reward.ValueNullable is { } rw)
                    Share(3, s.Item.RowId, rw.SatisfactionSupplyRewardData[0].QuantityLow, rw.SatisfactionSupplyRewardData[0].QuantityMid, rw.SatisfactionSupplyRewardData[0].QuantityHigh);
            }
        foreach (var row in Svc.Data.GetExcelSheet<SharlayanCraftWorksSupply>())
            foreach (var it in row.Item)
                x.Shar[it.ItemId.RowId] = [it.CollectabilityMid, it.CollectabilityHigh, 0];
        foreach (var row in Svc.Data.GetExcelSheet<BankaCraftWorksSupply>())
            foreach (var it in row.Item)
                if (it.Collectability.ValueNullable is { } c)
                    x.Banka[it.ItemId.RowId] = [c.CollectabilityLow, c.CollectabilityMid, c.CollectabilityHigh];
        return x;
    }

    static Index Idx()
    {
        lock (Gate) return index ??= Build();
    }

    /// <summary>把一道台服配方轉成 SirenCraft 的配方。查不到的收藏品檔位記 0（SirenCraft 視為沒有該檔）。</summary>
    public static SC.Recipe FromLumina(LRecipe r)
    {
        var x = Idx();
        var result = r.ItemResult.Value;
        var collectable = result.AlwaysCollectable;
        int key = r.CollectableMetadataKey, meta = (int)r.CollectableMetadata.RowId;
        int[] tiers = [0, 0, 0];
        var percent = false;
        if (collectable)
        {
            switch (key)
            {
                case 1:
                    if (Svc.Data.GetExcelSheet<CollectablesShopRefine>().GetRowOrDefault((uint)meta) is { } shop)
                        tiers = [shop.LowCollectability, shop.MidCollectability, shop.HighCollectability];
                    break;
                case 2: tiers = x.Hwd.GetValueOrDefault(result.RowId) ?? tiers; break;
                case 3: tiers = x.Sat.GetValueOrDefault(result.RowId) ?? tiers; break;
                case 4: tiers = x.Shar.GetValueOrDefault(result.RowId) ?? tiers; break;
                case 6: tiers = x.Banka.GetValueOrDefault(result.RowId) ?? tiers; break;
                case 7:
                    percent = true;
                    if (Svc.Data.GetExcelSheet<WKSMissionToDoEvalutionRefin>().GetRowOrDefault((uint)meta) is { } w)
                        tiers = [w.Unknown0, w.Unknown1, w.Unknown2];
                    break;
            }
        }
        var ing = new List<SC.Ingredient>();
        for (var k = 0; k < r.Ingredient.Count; ++k)
        {
            var id = r.Ingredient[k].RowId;
            int n = r.AmountIngredient[k];
            if (id == 0 || id > int.MaxValue || n == 0 || r.Ingredient[k].ValueNullable is not { } item) continue;
            ing.Add(new((int)id, n, (int)item.LevelItem.RowId, item.CanBeHq));
        }
        var m = x.Mission.GetValueOrDefault(r.RowId);
        var rec = new SC.Recipe
        {
            Id = (int)r.RowId, Name = result.Name.ToString(), Item = (int)result.RowId, Job = (int)r.CraftType.RowId, RecipeLevel = (int)r.RecipeLevelTable.RowId,
            MaxAdjustLevel = (int)r.MaxAdjustableJobLevel.RowId,
            DifficultyFactor = r.DifficultyFactor, QualityFactor = r.QualityFactor, DurabilityFactor = r.DurabilityFactor, MaterialFactor = r.MaterialQualityFactor,
            RequiredQuality = (int)r.RequiredQuality, RequiredCraftsmanship = r.RequiredCraftsmanship, RequiredControl = r.RequiredControl,
            CanHq = r.CanHq, ExpertFlag = r.IsExpert, SpecialistOnly = r.IsSpecializationRequired, Collectable = collectable,
            TiersArePercent = percent, Tiers = (tiers[0], tiers[1], tiers[2]),
            Mission = m.Unit, MissionAction = m.Action, MissionCharges = m.Charges, MissionSeconds = x.Seconds.GetValueOrDefault(r.RowId),
            RequiredItem = (int)r.ItemRequired.RowId, RequiredStatus = (int)r.StatusRequired.RowId,
            TierWorth = x.Worth.GetValueOrDefault((key, result.RowId)),
            Ingredients = [.. ing], Patch = r.PatchNumber,
        };
        // 同 SirenCraft GameData：計分收藏品＋任務有限時、沒有金銀星線＝限時計分。
        return rec.ScoredByQuality && x.Units.GetValueOrDefault(m.Unit) is { Seconds: > 0, Silver: 0, Gold: 0 } ? rec with { TimedScore = true } : rec;
    }
}
