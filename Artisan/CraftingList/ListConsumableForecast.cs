using Artisan.CraftingLogic;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.UI;
using Dalamud.Game.Text;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.CraftingLists;

/// <summary>
/// 清單開工時（與整份清單規劃插入素材後）預估剩下的項目會吃掉多少食物／藥水，背包不夠就在聊天欄提示一次。
/// 只提示、不代買：自動上市場採買是紅線。
/// </summary>
/// <remarks>
/// - 只在框架執行緒呼叫：<see cref="CraftingListUI.GetCraftDuration"/> 不給快照時讀原生記憶體，背包與身上狀態也每次重讀。
/// - 估法照 <see cref="CraftingListFunctions.ProcessList"/> 的實際行為逐件模擬：要的那種沒在身上、或剩不到
///   <see cref="ReapplyBelowSeconds"/> 秒就吃一個，持續時間取 ItemAction 的 Data[2]／DataHQ[2]（秒）；
///   每件時間沿用清單計時器（<see cref="CraftingListUI.GetCraftDuration"/>＋1 秒），算不出的以 <see cref="UnknownCraftSeconds"/> 秒計。
/// - 計時器不含換職業、修理、吃東西本身的時間 ⇒ 估出來偏少，訊息一律說「可能不夠」。
/// - 同一種消耗品只在預估數量變大時再說一次；開新一輪清單（<see cref="Reset"/>）重新算。
/// </remarks>
internal static class ListConsumableForecast
{
    // 與 ConsumableChecker.IsFooded／IsPotted 的「還在身上」門檻相同。
    private const float ReapplyBelowSeconds = 10f;
    private const double UnknownCraftSeconds = 60;
    private const ushort WellFedStatus = 48;
    private const ushort MedicatedStatus = 49;

    private static readonly Dictionary<(uint Item, bool Hq), int> reported = new();

    internal static void Reset() => reported.Clear();

    internal static void CheckAndNotify(NewCraftingList list, int fromIndex, string trigger)
    {
        if (!P.Config.WarnIfNoFoodPot && !P.Config.AbortIfNoFoodPot)
            return;
        try
        {
            CheckCore(list, fromIndex, trigger);
        }
        catch (Exception ex)
        {
            Svc.Log.Information($"[Artisan][消耗品預估] 清單 {list.Name} 預估失敗（不影響製作）：{ex.Message}");
        }
    }

    private sealed class Track
    {
        public ushort Param;
        public double Remaining;
        public readonly Dictionary<(uint Item, bool Hq), int> Uses = new();
    }

    private static void CheckCore(NewCraftingList list, int fromIndex, string trigger)
    {
        var l = list.ExpandedList;
        var sheet = LuminaSheets.RecipeSheet;
        if (sheet == null || fromIndex < 0 || fromIndex >= l.Count)
            return;

        var food = Initial(WellFedStatus);
        var pot = Initial(MedicatedStatus);
        var durations = new Dictionary<(uint, bool), double>();
        var unknownTime = 0;

        for (var i = fromIndex; i < l.Count; i++)
        {
            var id = l[i];
            if (!sheet.TryGetValue(id, out var recipe))
                continue;
            var options = ListPrecraft.OptionsFor(list, id, i);
            var config = options?.Override ?? P.Config.RecipeConfigs.GetValueOrDefault(id) ?? new();
            var quick = (options?.NQOnly ?? false) && recipe.CanQuickSynth && P.ri.HasRecipeCrafted(id);

            if (!quick || P.Config.UseConsumablesQuickSynth)
            {
                if (config.FoodEnabled)
                    Consume(food, config.RequiredFood, config.RequiredFoodHQ, WellFedStatus);
                if (config.PotionEnabled)
                    Consume(pot, config.RequiredPotion, config.RequiredPotionHQ, MedicatedStatus);
            }

            if (!durations.TryGetValue((id, quick), out var secs))
            {
                secs = CraftSeconds(id, quick);
                durations[(id, quick)] = secs;
            }
            if (secs <= 0)
            {
                secs = UnknownCraftSeconds;
                unknownTime++;
            }
            secs += 1;
            food.Remaining -= secs;
            pot.Remaining -= secs;
        }

        var uses = food.Uses.Concat(pot.Uses).ToList();
        if (uses.Count == 0)
            return;

        var shortParts = new List<string>();
        var logParts = new List<string>();
        foreach (var ((item, hq), need) in uses)
        {
            var have = Have(item, hq);
            var name = ItemName(item, hq);
            logParts.Add($"{name} 需 {need}／有 {(have < 0 ? "?" : have.ToString())}");
            // 讀不到背包＝不知道，不當成 0 個去喊不夠。
            if (have < 0 || have >= need || need <= reported.GetValueOrDefault((item, hq)))
                continue;
            reported[(item, hq)] = need;
            shortParts.Add("?? needs about ?? (you have ??)".Loc(name, need, have));
        }

        var unknownNote = unknownTime > 0 ? $"；{unknownTime} 件估不出製作時間、以每件 {UnknownCraftSeconds} 秒計" : "";
        Svc.Log.Information($"[Artisan][消耗品預估] 清單 {list.Name}（{trigger}；從第 {fromIndex + 1}/{l.Count} 件起）：{string.Join("、", logParts)}{unknownNote}。");

        if (shortParts.Count == 0)
            return;
        var outcome = P.Config.AbortIfNoFoodPot
            ? "When one runs out, the list will pause ([Enforce Consumables] is on).".Loc()
            : "When one runs out, crafting continues without it.".Loc();
        Svc.Chat.PrintError("[Artisan] " + "Food/medicine may not last the rest of this list (estimated from the list timer): ??. ??".Loc(string.Join(", ", shortParts), outcome));
    }

    private static Track Initial(ushort status)
    {
        var t = new Track();
        var player = Svc.Objects.LocalPlayer;
        if (player == null)
            return t;
        foreach (var s in player.StatusList)
        {
            if (s.StatusId != status)
                continue;
            t.Param = s.Param;
            t.Remaining = s.RemainingTime;
            break;
        }
        return t;
    }

    // 與 IsFooded／IsPotted 同一套比對：身上是 HQ 的一律算數，身上是 NQ 的只在不要求 HQ 時算數。
    private static void Consume(Track t, uint itemId, bool hq, ushort status)
    {
        if (itemId <= RecipeConfig.Disabled || LuminaSheets.ItemSheet?.TryGetValue(itemId, out var item) != true)
            return;
        if (!item.ItemAction.IsValid)
            return;
        var action = item.ItemAction.Value;
        if (action.Data[0] != status)
            return;

        var hqParam = (ushort)(action.DataHQ[1] + 10000);
        var accepted = t.Param == hqParam || (!hq && t.Param == action.Data[1]);
        if (accepted && t.Remaining > ReapplyBelowSeconds)
            return;

        var key = (itemId, hq);
        t.Uses[key] = t.Uses.GetValueOrDefault(key) + 1;
        t.Param = hq ? hqParam : action.Data[1];
        t.Remaining = hq ? action.DataHQ[2] : action.Data[2];
    }

    private static double CraftSeconds(uint recipeId, bool quick)
    {
        try
        {
            return CraftingListUI.GetCraftDuration(recipeId, quick).TotalSeconds;
        }
        catch (Exception ex)
        {
            Svc.Log.Debug($"[Artisan][消耗品預估] 配方 {recipeId} 估不出製作時間：{ex.Message}");
            return 0;
        }
    }

    // 與 ConsumableChecker.HasItem 同一個數法；-1＝讀不到背包。
    private static unsafe int Have(uint itemId, bool hq)
    {
        var im = InventoryManager.Instance();
        return im == null ? -1 : im->GetInventoryItemCount(itemId, hq);
    }

    private static string ItemName(uint itemId, bool hq)
    {
        var name = LuminaSheets.ItemSheet?.TryGetValue(itemId, out var item) == true ? item.Name.ToString() : itemId.ToString();
        return hq ? name + SeIconChar.HighQuality.ToIconString() : name;
    }
}
