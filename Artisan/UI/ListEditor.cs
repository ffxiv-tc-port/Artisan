namespace Artisan.UI;

using Autocraft;
using CraftingLists;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using ECommons.LanguageHelpers;
using ECommons.Reflection;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using global::Artisan.CraftingLogic;
using global::Artisan.CraftingLogic.Solvers;
using global::Artisan.GameInterop;
using global::Artisan.RawInformation.Character;
using global::Artisan.UI.Tables;
using global::Artisan.Universalis;
using Dalamud.Bindings.ImGui;
using IPC;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using OtterGui;
using OtterGui.Extensions;
using OtterGui.Filesystem;
using OtterGui.Raii;
using PunishLib.ImGuiMethods;
using RawInformation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal class ListEditor : Window, IDisposable
{
    public bool Minimized = false;

    private Task RegenerateTask = null;
    private CancellationTokenSource source = new CancellationTokenSource();
    private CancellationToken token;

    // Guards against a superseded background regeneration (see RefreshTable/
    // GenerateTableAsync) still assigning Table/IngredientHelper after a newer one
    // has already started.
    private int tableGeneration;

    public bool Processing = false;

    internal List<uint> jobs = new();

    internal List<int> listMaterials = new();

    internal Dictionary<int, int> listMaterialsNew = new();

    internal string newListName = string.Empty;

    internal List<int> rawIngredientsList = new();

    internal Recipe? SelectedRecipe;

    internal Dictionary<uint, int> SelectedRecipeRawIngredients = new();

    internal Dictionary<uint, int> subtableList = new();

    private ListFolders ListsUI = new();

    private bool TidyAfter;

    private int timesToAdd = 1;

    public readonly RecipeSelector RecipeSelector;

    public readonly NewCraftingList SelectedList;

    private string newName = string.Empty;

    private bool RenameMode;

    internal string Search = string.Empty;

    public Dictionary<uint, int> SelectedListMateralsNew = new();

    public IngredientTable? Table;

    private bool ColourValidation = false;

    private bool HQSubcraftsOnly = false;

    private bool NeedsToRefreshTable = false;

    private readonly Dictionary<uint, MarketboardLookup> FinishedProductPrices = new();

    NewCraftingList? copyList;

    IngredientHelpers IngredientHelper = new();

    private bool hqSim = false;

    private readonly ListInventorySlots.Line slotLine;

    private readonly ListPrepCard prepCard;

    private readonly WorldShoppingView worldShopping = new();

    private readonly NqMaterialCheckView nqCheck;

    public ListEditor(int listId)
        : base($"List Editor###{listId}")
    {
        SelectedList = P.Config.NewCraftingLists.First(x => x.ID == listId);
        slotLine = new(() => ListInventorySlots.EditorCrafts(SelectedList));
        prepCard = new(SelectedList, slotLine);
        nqCheck = new(SelectedList);
        RecipeSelector = new RecipeSelector(SelectedList.ID);
        RecipeSelector.ItemAdded += RefreshTable;
        RecipeSelector.ItemDeleted += RefreshTable;
        RecipeSelector.ItemSkipTriggered += RefreshTable;
        IsOpen = true;
        P.ws.AddWindow(this);
        Size = new Vector2(1000, 600);
        SizeCondition = ImGuiCond.Appearing;
        ShowCloseButton = true;
        RespectCloseHotkey = false;
        NeedsToRefreshTable = true;

        if (P.Config.DefaultHQCrafts) HQSubcraftsOnly = true;
        if (P.Config.DefaultColourValidation) ColourValidation = true;
    }

    public async Task GenerateTableAsync(CancellationTokenSource generationSource, int generation)
    {
        // Use a helper instance scoped to this generation attempt rather than the shared IngredientHelper
        // field: if an older regeneration is still running when a newer one starts (RefreshTable only
        // cancels, it can't interrupt a Task already past its next cancellation check), both would mutate
        // the same object concurrently. Only publish this instance to the field if we're still the current
        // generation, so the progress bar reflects the in-flight generation, not a superseded one.
        var helper = new IngredientHelpers();
        if (generation == Volatile.Read(ref tableGeneration))
            IngredientHelper = helper;

        var list = await helper.GenerateList(SelectedList, generationSource);
        if (list is null ||
            generationSource.IsCancellationRequested ||
            generation != Volatile.Read(ref tableGeneration))
        {
            Svc.Log.Debug($"Table list empty, aborting.");
            return;
        }

        var table = new IngredientTable(list);
        if (generationSource.IsCancellationRequested ||
            generation != Volatile.Read(ref tableGeneration))
        {
            // A newer regeneration started while this one was building its table; discard
            // this result instead of overwriting whatever the newer generation produces.
            table.Dispose();
            return;
        }

        Table = table;
    }

    /// <summary>清單內容被別處改過（右鍵選單、搜尋配方分頁）後，刷新正在編輯這份清單的清單編輯器。只在框架執行緒呼叫。</summary>
    internal static void RefreshOpenEditors(NewCraftingList list)
    {
        // Select the editor by type and id, not by the window title "List Editor###<id>": the caption is
        // localised, and casting every window with `as` would NRE on a non-ListEditor match.
        foreach (var editor in P.ws.Windows
                     .OfType<ListEditor>()
                     .Where(x => x.SelectedList.ID == list.ID))
        {
            editor.RecipeSelector.ReplaceItems(list.Recipes);
            editor.RefreshTable(null, true);
        }
    }

    public void RefreshTable(object? sender, bool e)
    {
        // The list editor can trigger a new regeneration (add/remove/skip a recipe) while a
        // previous one is still running in the background. Tag each attempt with an
        // Interlocked-incremented generation number so a superseded GenerateTableAsync call
        // discards its result (checked via Volatile.Read against tableGeneration) instead of
        // racing the newer one to assign Table/IngredientHelper.
        var oldSource = source;
        var oldTask = RegenerateTask;
        source = new CancellationTokenSource();
        var generationSource = source;
        token = generationSource.Token;
        var generation = Interlocked.Increment(ref tableGeneration);

        oldSource.Cancel();
        if (oldTask?.IsCompleted != false)
            oldSource.Dispose();
        else
            // The old task may still be reading oldSource's token; don't dispose out from
            // under it, defer disposal until it actually finishes.
            _ = oldTask.ContinueWith(
                _ => oldSource.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

        Table?.Dispose();
        Table = null;
        P.UniversalsisClient.PlayerWorld = Svc.Objects.LocalPlayer?.CurrentWorld.RowId;
        Svc.Log.Debug($"Starting ingredient table regeneration {generation}");
        RegenerateTask = Task.Run(
            () => GenerateTableAsync(generationSource, generation),
            token);
    }

    public override void PreDraw()
    {
        if (!P.Config.DisableTheme)
        {
            P.Style.Push();
            P.StylePushed = true;
        }

        // base.PreDraw() 推入 Dalamud 的每視窗不透明度(ImGuiStyleVar.Alpha)。
        // 必須推在主題「之後」:StyleModelV1.Push() 自己也推了 Alpha
        // (本外掛主題 Broken Mountain 的 Alpha = 1.0),先 base 再主題會被主題蓋掉,
        // 不透明度就靜默失效。
        base.PreDraw();
    }

    public override void PostDraw()
    {
        // 與 PreDraw 相反順序彈出:ImGui 樣式堆疊是 LIFO,
        // 且 StyleModel.Pop() 依「計數」彈出而非依名稱,順序錯會還原到錯的值。
        base.PostDraw();

        if (P.StylePushed)
        {
            P.Style.Pop();
            P.StylePushed = false;
        }
    }

    private static bool GatherBuddy =>
        DalamudReflector.TryGetDalamudPlugin("GatherbuddyReborn", out var gb, false, true);

    /// <summary>
    /// 把表上每一項還缺的素材在 GatherBuddy 自動採集清單上的目標設為<b>所需數量</b>（Required，與「所需數量」欄
    /// 同一個值；舊版 GatherBuddy 沒有設定端點時改成加上去）。只改清單，不叫對方開始採集。
    /// </summary>
    private void DrawAddAllMissingToGatherBuddy()
    {
        var supported = GatherBuddyIPC.Supported;
        // 與 using ImRaii.Disabled(!supported) 推彈相同，每幀不配置 Raii 物件（區塊內沒有 ImRaii.Enabled）。
        if (!supported)
            ImGui.BeginDisabled();
        try
        {
            if (ImGui.Button("Add All Missing to Gatherbuddy".Loc()))
                AddAllMissingToGatherBuddy();
        }
        finally
        {
            if (!supported)
                ImGui.EndDisabled();
        }

        // 用 SetTooltip 不用 Tooltip：後者自己再判一次不帶 AllowWhenDisabled 的 hover，按鈕變灰時永遠不顯示。
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            return;

        if (!supported)
        {
            ImGuiEx.SetTooltip("Requires a GatherBuddy Reborn new enough to expose its auto-gather list over IPC.".Loc());
            return;
        }

        var count = GatherBuddyIPC.GetActiveItemCount();
        var help = GatherBuddyIPC.SupportsSetQuantity
            ? "Sets GatherBuddy Reborn's auto-gather target for every missing gatherable or fishable ingredient to its full Required amount: GatherBuddy counts what you already have and gathers until you have that many. A target that is already equal or higher is left as it is, so pressing this again or after a plugin update never stacks. It does NOT start gathering by itself - afterwards a Start Auto-Gather button appears next to it.\nGatherBuddy's list currently holds ?? item kind(s)."
                .Loc(count < 0 ? "?" : count)
            : "Adds every missing gatherable or fishable ingredient to GatherBuddy Reborn's auto-gather list with its full Required amount: GatherBuddy counts what you already have and gathers until you have that many, so giving it only the missing amount would come up short. Ingredients this list already sent since Artisan was loaded are not sent again. It does NOT start gathering by itself - afterwards a Start Auto-Gather button appears next to it.\nGatherBuddy's list currently holds ?? item kind(s)."
                .Loc(count < 0 ? "?" : count)
              + "\n" + "Your GatherBuddy Reborn is older and can only add on top: update it so pressing this again after Artisan reloads never stacks.".Loc();
        ImGuiEx.SetTooltip(help + "\n" + "With GatherBuddy's 'Check Retainer Inventories' off, it only counts your own inventory.".Loc());
    }

    private readonly TimedGatherConfirm _timedGatherConfirm = new();

    /// <param name="excluded">
    /// <see langword="null"/>＝使用者剛按下按鈕，有限時採集點素材時先跳確認面板；
    /// 非 null＝面板按了送出，裡面是取消勾選的道具 id。缺料清單在送出那一刻重算，不沿用面板打開時的快照。
    /// </param>
    private void AddAllMissingToGatherBuddy(HashSet<uint>? excluded = null)
    {
        if (Table == null)
            return;

        var missing = Table.ListItems.Where(x => x.Remaining > 0
                                              && (x.Sources.Contains(2) || x.Sources.Contains(3))).ToList();
        if (missing.Count == 0)
        {
            Notify.Info("Nothing gatherable is missing.".Loc());
            return;
        }

        if (excluded == null && !P.Config.SkipTimedGatherConfirm && _timedGatherConfirm.TryOffer(missing))
            return;

        if (excluded is { Count: > 0 })
        {
            missing.RemoveAll(x => excluded.Contains(x.Data.RowId));
            if (missing.Count == 0)
            {
                Notify.Info("Nothing was sent to Gatherbuddy: every missing ingredient was unticked.".Loc());
                return;
            }
        }

        if (GatherBuddyIPC.SupportsSetQuantity)
            RaiseAllTargetsToRequired(missing);
        else
            AddAllRequiredOnTop(missing);
    }

    // 對方有「設定目標」端點時：目標拉到所需數量，原本不低於它就不動（重按、重新載入都不疊加）。
    private static void RaiseAllTargetsToRequired(List<Ingredient> missing)
    {
        var raised  = 0;
        var covered = 0;
        var failed  = 0;
        var details = new StringBuilder();
        foreach (var item in missing)
        {
            var outcome = GatherBuddyIPC.RaiseAutoGatherTarget(item.Data.RowId, item.Required, out var before);
            details.Append($" {item.Data.RowId}:{item.Required}/{before}/{outcome}");
            switch (outcome)
            {
                case GatherBuddyIPC.TargetOutcome.Raised:
                    raised++;
                    break;
                case GatherBuddyIPC.TargetOutcome.AlreadyCovered:
                    covered++;
                    break;
                default:
                    failed++;
                    break;
            }
        }

        Svc.Log.Information($"[Artisan] 缺料全部設定 GatherBuddy 目標：拉到所需數量 {raised} 種、原本就不低於所需 {covered} 種、失敗 {failed} 種；逐項 道具:所需數量/對方原本目標（-1＝問不到）/結果:{details}");

        if (raised + covered > 0)
            GatherBuddyStartButton.OnAdded();

        var lines = new List<string>();
        if (raised > 0)
            lines.Add("Set Gatherbuddy's auto-gather target to the Required amount for ?? ingredient(s).".Loc(raised));
        if (covered > 0)
            lines.Add("?? ingredient(s) already had an equal or higher target on Gatherbuddy's list and were left unchanged.".Loc(covered));
        if (failed > 0)
            lines.Add("Gatherbuddy could not take ?? ingredient(s) (no gathering node, or it did not answer).".Loc(failed));

        var message = string.Join("\n", lines);
        if (failed > 0)
            Notify.Warning(message);
        else if (raised > 0)
            Notify.Success(message);
        else
            Notify.Info(message);
    }

    // 舊版對方（沒有設定端點）的累加路徑：只送這份清單本次載入還沒送過的差額。
    private void AddAllRequiredOnTop(List<Ingredient> missing)
    {
        var added       = 0;
        var alreadySent = 0;
        var failed      = 0;
        var details     = new StringBuilder();
        foreach (var item in missing)
        {
            var sent = GatherBuddyIPC.AddRequiredToAutoGatherList(SelectedList.ID, item.Data.RowId, item.Required);
            details.Append($" {item.Data.RowId}:{item.Required}/{sent?.ToString() ?? "x"}");
            if (sent == null)
                failed++;
            else if (sent == 0)
                alreadySent++;
            else
                added++;
        }

        Svc.Log.Information($"[Artisan] 缺料全部加進 GatherBuddy：清單 {SelectedList.ID}，新送 {added} 種、本次已送過不再送 {alreadySent} 種、對方收不下 {failed} 種；逐項 道具:所需數量/這次送（x＝收不下）:{details}");

        if (added > 0)
            GatherBuddyStartButton.OnAdded();

        var lines = new List<string>();
        if (failed > 0)
            lines.Add("Added ?? ingredient(s); Gatherbuddy had no gathering node for ?? of them.".Loc(added, failed));
        else if (added > 0)
            lines.Add("Added ?? gatherable ingredient(s) to Gatherbuddy's auto-gather list.".Loc(added));
        if (alreadySent > 0)
            lines.Add("?? ingredient(s) were already sent to Gatherbuddy from this list since Artisan was loaded and were not added again (right-click one to send it again).".Loc(alreadySent));

        var message = string.Join("\n", lines);
        if (failed > 0)
            Notify.Warning(message);
        else if (added > 0)
            Notify.Success(message);
        else
            Notify.Info(message);
    }

    private static bool ItemVendor =>
        DalamudReflector.TryGetDalamudPlugin("ItemVendorLocation", out var ivl, false, true);

    private static bool MonsterLookup =>
        DalamudReflector.TryGetDalamudPlugin("Monster Loot Hunter", out var mlh, false, true);

    // ItemFinderModule.Instance() 是 UIModule 的轉手,手寫成「uiModule == null ? null : ...」,
    // 沒登入時合法回 null。沒判就 ->SearchForItem 是解參考 null = AccessViolationException,
    // 攔不到。取不到就不搜尋(這是使用者按下去才會跑的路徑)。
    private static unsafe void SearchItem(uint item)
    {
        var itemFinder = ItemFinderModule.Instance();
        if (itemFinder != null)
            itemFinder->SearchForItem(item);
    }

    public class ListOrderCheck
    {
        public uint RecID;
        public int RecipeDepth = 0;
        public int RecipeDiff => Calculations.RecipeDifficulty(LuminaSheets.RecipeSheet[RecID]);
        public uint CraftType => LuminaSheets.RecipeSheet[RecID].CraftType.RowId;

        public int ListQuantity = 0;
        public ListItemOptions ops;
    }

    public override void Draw()
    {
        var btn = ImGuiHelpers.GetButtonSize("Begin Crafting List".Loc());

        // StartList() 會在中間把 Processing 設成 true；EndDisabled 必須照推入當下的判定，不能重算。
        var beginDisabled = Endurance.Enable || CraftingListUI.Processing;
        if (beginDisabled)
            ImGui.BeginDisabled();

        if (ImGui.Button("Begin Crafting List".Loc()))
        {
            CraftingListUI.selectedList = this.SelectedList;
            CraftingListUI.StartList();
            this.IsOpen = false;
        }

        if (beginDisabled)
            ImGui.EndDisabled();

        ImGui.SameLine();
        var export = ImGuiHelpers.GetButtonSize("Export List".Loc());

        if (ImGui.Button("Export List".Loc()))
        {
            ImGui.SetClipboardText(JsonConvert.SerializeObject(P.Config.NewCraftingLists.Where(x => x.ID == SelectedList.ID).First()));
            Notify.Success("List exported to clipboard.".Loc());
        }

        ImGui.SameLine();
        if (ImGui.Button("Merge List From Clipboard".Loc()))
        {
            try
            {
                var clipboard = ImGui.GetClipboardText();
                if (clipboard != string.Empty)
                {
                    if (clipboard.TryParseJson<NewCraftingList>(out var import))
                    {
                        foreach (var item in import.Recipes)
                        {
                            if (SelectedList.Recipes.Any(x => x.ID == item.ID))
                                SelectedList.Recipes.First(x => x.ID == item.ID).Quantity += item.Quantity;
                            else
                                SelectedList.Recipes.Add(new ListItem() { ID = item.ID, Quantity = item.Quantity, ListItemOptions = item.ListItemOptions ?? new() });
                        }

                        RecipeSelector.ReplaceItems(SelectedList.Recipes.Distinct());
                        RefreshTable(null, true);
                        P.Config.Save();
                        Notify.Success("Merged into ??.".Loc(SelectedList.Name));
                    }
                    else
                    {
                        Notify.Error("Invalid import string.".Loc());
                    }
                }
                else
                {
                    Notify.Error("Clipboard is empty.".Loc());
                }
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        var restock = ImGuiHelpers.GetButtonSize("Restock From Retainers".Loc());
        if (RetainerInfo.ATools)
        {
            ImGui.SameLine();

            // 補貨進行中再按會在同一個佇列後面再排一整輪；停用條件存成區域變數，推彈用同一個值。
            var restocking = RetainerInfo.TM.IsBusy;
            var restockDisabled = Endurance.Enable || CraftingListUI.Processing || restocking;
            if (restockDisabled)
                ImGui.BeginDisabled();

            if (ImGui.Button("Restock From Retainers".Loc()))
            {
                Task.Run(() => RetainerInfo.RestockFromRetainers(SelectedList));
            }
            var restockHovered = restocking && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);

            if (restockDisabled)
                ImGui.EndDisabled();

            // 說明框畫在停用區段外面，才是全亮。
            if (restockHovered)
                ImGui.SetTooltip("從僱員補貨進行中，做完或在主視窗按「中止從僱員取回」之後才能再按。");
        }
        else
        {
            ImGui.SameLine();

            if (!RetainerInfo.AToolsInstalled)
                ImGuiEx.Text(ImGuiColors.DalamudYellow, "Please install Allagan Tools for retainer features.".Loc());

            if (RetainerInfo.AToolsInstalled && !RetainerInfo.AToolsEnabled)
                ImGuiEx.Text(ImGuiColors.DalamudYellow, "Please enable Allagan Tools for retainer features.".Loc());

            if (RetainerInfo.AToolsEnabled)
                ImGuiEx.Text(ImGuiColors.DalamudYellow, "You have turned off Allagan Tools integration.".Loc());
        }

        // 背包格位預估併進「開工前」卡片（卡片上背包夠也看得到），所以按鈕列不再單獨畫它。
        // 清單改過、材料表還沒重建時是舊的數字 ⇒ 當成還沒建（卡片顯示「?」）。
        if (prepCard.Draw(NeedsToRefreshTable ? null : Table, Table == null && RegenerateTask?.IsCompleted == false))
            EnsureTable(force: true);

        DrawCollectableNqStatus();

        if (ImGui.BeginTabBar("CraftingListEditor", ImGuiTabBarFlags.None))
        {
            if (ImGui.BeginTabItem("Recipes".Loc()))
            {
                DrawRecipes();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Finished Product Stock".Loc()))
            {
                DrawFinishedProductStock();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Ingredients".Loc()))
            {
                if (NeedsToRefreshTable)
                {
                    RefreshTable(null, true);
                    NeedsToRefreshTable = false;
                }

                DrawIngredients();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Materials: need HQ?###NqMaterialCheck".Loc()))
            {
                if (nqCheck.Draw())
                    NeedsToRefreshTable = true;
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Shopping by World".Loc()))
            {
                EnsureTable(force: false);
                worldShopping.Draw(Table, RegenerateTask?.IsCompleted == false);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("List Settings".Loc()))
            {
                DrawListSettings();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Copy From Other List".Loc()))
            {
                DrawCopyFromList();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }
    }


    /// <summary>與打開「素材表」頁相同：清單改過、還沒重建時建一次；<paramref name="force"/> 是使用者按了「計算素材」。</summary>
    private void EnsureTable(bool force)
    {
        if (!force && !NeedsToRefreshTable)
            return;
        RefreshTable(null, true);
        NeedsToRefreshTable = false;
    }

    private bool _sortFinishedProductsByPrice = false;
    private List<ListItem>? finishedStockRows;
    private HashSet<ListItem>? finishedStockSeen;

    // Sort key for the price column: groups rows by their cheapest market world (server), ranking
    // worlds that recur more often across the list first, then by cost, then by listed quantity.
    // Rows with no cached market listing yet sort last (HasPrice = false).
    private readonly record struct FinishedProductPriceSortKey(bool HasPrice, string World, double Cost, double Qty);

    private FinishedProductPriceSortKey GetFinishedProductPriceSortKey(ListItem rec)
    {
        var itemId = LuminaSheets.RecipeSheet[rec.ID].ItemResult.RowId;
        if (!FinishedProductPrices.TryGetValue(itemId, out var lookup) || lookup.Data == null)
            return default;

        var required = rec.Quantity * LuminaSheets.RecipeSheet[rec.ID].AmountResult;
        var cheapest = MarketboardPricing.GetCheapestWorldCost(lookup.Data, required);
        return new FinishedProductPriceSortKey(true, cheapest.World, cheapest.Cost, cheapest.Qty);
    }

    private readonly List<FinishedProductPriceSortKey> priceSortKeys = new();
    private readonly List<ListItem> priceSortInputRows = new();
    private readonly List<FinishedProductPriceSortKey> priceSortInputKeys = new();
    private List<ListItem>? priceSortedRows;

    /// <summary>
    /// 依價格排序：結果只由各列（參考與順序）與各列的排序鍵決定，兩者都和上次排序時相同就沿用上次的結果，否則照原式重排。
    /// 回傳的清單在下次呼叫前不可修改；只在繪製執行緒用。
    /// </summary>
    private List<ListItem> SortFinishedProductsByPrice(List<ListItem> rows)
    {
        priceSortKeys.Clear();
        foreach (var rec in rows)
            priceSortKeys.Add(GetFinishedProductPriceSortKey(rec));

        var same = priceSortedRows != null && rows.Count == priceSortInputRows.Count;
        for (var i = 0; same && i < rows.Count; i++)
            same = ReferenceEquals(rows[i], priceSortInputRows[i]) && priceSortKeys[i].Equals(priceSortInputKeys[i]);
        if (same)
            return priceSortedRows!;

        var sortKeys = new Dictionary<ListItem, FinishedProductPriceSortKey>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
            sortKeys.Add(rows[i], priceSortKeys[i]);
        var worldFrequency = sortKeys.Values
            .Where(k => k.HasPrice)
            .GroupBy(k => k.World)
            .ToDictionary(g => g.Key, g => g.Count());

        var sorted = rows
            .OrderByDescending(rec => sortKeys[rec].HasPrice)
            .ThenByDescending(rec => sortKeys[rec].HasPrice ? worldFrequency[sortKeys[rec].World] : 0)
            .ThenByDescending(rec => sortKeys[rec].Cost)
            .ThenByDescending(rec => sortKeys[rec].Qty)
            .ToList();

        priceSortInputRows.Clear();
        priceSortInputRows.AddRange(rows);
        priceSortInputKeys.Clear();
        priceSortInputKeys.AddRange(priceSortKeys);
        priceSortedRows = sorted;
        return sorted;
    }

    private void DrawFinishedProductStock()
    {
        bool showPrice = P.Config.UseUniversalis && P.Config.UniversalisOnDemand;

        if (showPrice)
        {
            if (ImGui.Button("Fetch All Prices".Loc()))
            {
                foreach (var rec in SelectedList.Recipes.Distinct())
                {
                    var recipeForFetch = LuminaSheets.RecipeSheet[rec.ID];
                    var itemId = recipeForFetch.ItemResult.RowId;
                    var required = rec.Quantity * recipeForFetch.AmountResult;
                    if (CraftingListUI.NumberOfIngredient(itemId) >= required)
                        continue; // already have enough in inventory, no need to price it

                    if (!FinishedProductPrices.TryGetValue(itemId, out var lookup))
                        FinishedProductPrices[itemId] = lookup = new MarketboardLookup();

                    if (lookup.Data == null && !lookup.FetchFailed)
                        MarketboardFetch.Fetch(itemId, onFailed: () => lookup.FetchFailed = true, onComplete: data => lookup.Data = data);
                }
            }
        }

        // 與 Recipes.Distinct().ToList() 同內容（ListItem 是參考相等、保留首次出現順序），重用緩衝區免得每幀配置。
        var recipesToShow = finishedStockRows ??= new();
        var seenRows = finishedStockSeen ??= new();
        recipesToShow.Clear();
        seenRows.Clear();
        foreach (var r in SelectedList.Recipes)
        {
            if (seenRows.Add(r))
                recipesToShow.Add(r);
        }

        int columns = 3 + (RetainerInfo.ATools ? 1 : 0) + (showPrice ? 1 : 0);
        if (ImGui.BeginTable($"###FinishedProductStockContainer{SelectedList.ID}", columns, ImGuiTableFlags.Borders))
        {
            ImGui.TableSetupColumn("Item".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Total Required".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Inventory".Loc(), ImGuiTableColumnFlags.WidthFixed);
            if (RetainerInfo.ATools) ImGui.TableSetupColumn("Retainers".Loc(), ImGuiTableColumnFlags.WidthFixed);
            if (showPrice) ImGui.TableSetupColumn("Price".Loc(), ImGuiTableColumnFlags.WidthFixed);

            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            ImGui.TableNextColumn(); ImGui.TableHeader("Item".Loc());
            ImGui.TableNextColumn(); ImGui.TableHeader("Total Required".Loc());
            ImGui.TableNextColumn(); ImGui.TableHeader("Inventory".Loc());
            if (RetainerInfo.ATools) { ImGui.TableNextColumn(); ImGui.TableHeader("Retainers".Loc()); }
            if (showPrice)
            {
                ImGui.TableNextColumn();
                if (ImGui.Selectable(_sortFinishedProductsByPrice ? "Price (sorted)".Loc() : "Price".Loc()))
                    _sortFinishedProductsByPrice = !_sortFinishedProductsByPrice;
                ImGuiEx.Tooltip("Click to sort by price: items from the same world are grouped together, with worlds that appear more often ranked first; within a world, sorted by cost from high to low; ties are sorted by quantity from high to low.".Loc());
            }

            if (showPrice && _sortFinishedProductsByPrice)
                recipesToShow = SortFinishedProductsByPrice(recipesToShow);

            foreach (var rec in recipesToShow)
            {
                var recipe = LuminaSheets.RecipeSheet[rec.ID];
                var itemId = recipe.ItemResult.RowId;
                var required = rec.Quantity * recipe.AmountResult;
                var invCount = CraftingListUI.NumberOfIngredient(itemId);

                var itemName = rec.ID.NameOfRecipe();

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable(itemName))
                {
                    ImGui.SetClipboardText(itemName);
                    Notify.Success("Name copied to clipboard".Loc());
                }
                // ID 字串直接寫進 ImU8String 的緩衝區（不另建 string）；推彈與 using ImRaii.Popup 相同（開著才 EndPopup）。
                if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                    ImGui.OpenPopup($"FinishedProductContextMenu{itemId}");

                if (ImGui.BeginPopup($"FinishedProductContextMenu{itemId}"))
                {
                    try
                    {
                        IngredientTable.DrawSearchItem(itemId, itemName);
                        IngredientTable.DrawItemVendorLookup(itemId, itemName);
                        IngredientTable.DrawMonsterLootLookup(itemId, itemName);
                        IngredientTable.DrawMarketBoardLookup(itemId, itemName);
                    }
                    finally
                    {
                        ImGui.EndPopup();
                    }
                }
                ImGui.TableNextColumn();
                ImGui.Text($"{required}");
                ImGui.TableNextColumn();
                ImGui.Text($"{invCount}");

                bool hasEnoughInInv = invCount >= required;
                if (hasEnoughInInv)
                {
                    var color = ImGuiColors.HealerGreen;
                    color.W -= 0.3f;
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                }

                if (RetainerInfo.ATools)
                {
                    ImGui.TableNextColumn();
                    var retainerCount = RetainerInfo.GetRetainerItemCount(itemId);
                    ImGui.Text($"{retainerCount}");

                    bool hasEnoughWithRetainer = invCount + retainerCount >= required;
                    if (!hasEnoughInInv && hasEnoughWithRetainer)
                    {
                        var color = ImGuiColors.DalamudOrange;
                        color.W -= 0.6f;
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                    }
                }

                if (showPrice)
                {
                    ImGui.TableNextColumn();

                    if (hasEnoughInInv)
                    {
                        ImGui.TextDisabled("Enough in inventory".Loc());
                        continue;
                    }

                    if (!FinishedProductPrices.TryGetValue(itemId, out var lookup))
                        FinishedProductPrices[itemId] = lookup = new MarketboardLookup();

                    bool hasNpc = MarketboardPricing.TryGetNpcPrice(recipe.ItemResult.Value, out var npcUnitPrice);
                    bool hasMaterialCost = TryGetMaterialCost(recipe, rec.Quantity, out var materialCost);

                    if (lookup.Data != null)
                    {
                        var cheapest = MarketboardPricing.GetCheapestWorldCost(lookup.Data, required);
                        var degraded = lookup.Data.Source == MarketboardSource.Aggregated;
                        var (label, isSelfCraft) = FinishedProductPriceLabel(itemId, lookup.Data, cheapest, required, hasNpc, npcUnitPrice, hasMaterialCost, materialCost);

                        ImGui.Text(label);
                        if (isSelfCraft && ImGui.IsItemHovered())
                            ImGui.SetTooltip("Market price approx. ??, self-craft material cost approx. ??".Loc($"{cheapest.Cost:N0}", $"{materialCost:N0}"));
                        else if (degraded && ImGui.IsItemHovered())
                        {
                            // 🔴 降級資料只有「一件的最低價」,所以它與「自己做」「NPC 商店」的比較
                            //    是拿 1 件的市價去比 N 件的成本 —— 那個比較的勝負不可信,必須講出來。
                            //    刻意**不**把單價乘上所需數量去湊一個總價:那等於假設最低價的掛售
                            //    庫存無限,是把「不知道」畫成一個看起來很精確的數字。
                            ImGui.SetTooltip(
                                "Universalis timed out on the full listings, so this is the lowest unit price from its summary endpoint - the quantity shown is 1 unit, not the amount you need.".Loc()
                                + "\n"
                                + "Because of that, the comparison against \"craft yourself\" and the NPC shop is not reliable on this row.".Loc());
                        }
                    }
                    else if (lookup.FetchFailed)
                    {
                        if (hasNpc)
                            ImGui.Text("NPC Shop - Cost ??, Qty unlimited".Loc($"{npcUnitPrice:N0}"));
                        else if (hasMaterialCost)
                            ImGui.Text("Craft Yourself".Loc());
                        else
                            ImGui.Text("Unable to fetch prices".Loc());
                    }
                    else if (ImGui.Button($"{"Fetch Prices".Loc()}###Price{itemId}"))
                    {
                        FetchFinishedProductPrice(itemId, lookup);
                    }
                }
            }

            ImGui.EndTable();
        }
    }

    // 價格欄文字：組字用到的輸入（含各句在地化文字與目前文化）都和上一幀相同就沿用，免得每幀每列重組字串。
    private readonly record struct PriceLabelKey(MarketboardData Data, MarketboardSource Source, bool Usable, CheapestWorldCost Cheapest, int Required,
        bool HasNpc, uint NpcUnitPrice, bool HasMaterialCost, double MaterialCost, System.Globalization.CultureInfo Culture,
        string L1, string L2, string L3, string L4, string L5, string L6);

    private readonly Dictionary<uint, (PriceLabelKey Key, string Label, bool IsSelfCraft)> finishedPriceLabels = new();

    private (string Label, bool IsSelfCraft) FinishedProductPriceLabel(uint itemId, MarketboardData data, CheapestWorldCost cheapest, int required,
        bool hasNpc, uint npcUnitPrice, bool hasMaterialCost, double materialCost)
    {
        var key = new PriceLabelKey(data, data.Source, data.IsUsableForComparison, cheapest, required, hasNpc, npcUnitPrice, hasMaterialCost, materialCost,
            System.Globalization.CultureInfo.CurrentCulture, "?? - Cost ??, Qty ??".Loc(), "?? (approx.)".Loc(), "?? (or NPC shop: ?? each)".Loc(),
            "?? (or craft yourself)".Loc(), "Craft Yourself".Loc(), "NPC Shop - Cost ??, Qty unlimited".Loc());
        if (finishedPriceLabels.TryGetValue(itemId, out var hit) && hit.Key.Equals(key))
            return (hit.Label, hit.IsSelfCraft);

        var bestCost = cheapest.Cost;
        var label = "?? - Cost ??, Qty ??".Loc(cheapest.World, $"{cheapest.Cost:N0}", cheapest.Qty);
        var isSelfCraft = false;

        // 降級來源（aggregated 端點）只知道最低單價，不知道買 N 件的總價 ⇒ 標在列上。
        var degraded = data.Source == MarketboardSource.Aggregated;
        if (degraded)
            label = "?? (approx.)".Loc(label);

        // 契約:市價不可比時它不參加勝負比較,只並列「沒有市場價時本來就會顯示的
        //    那個選項」——與 DrawFinishedProductStock 的 lookup.FetchFailed 分支同一套優先序。
        if (!data.IsUsableForComparison)
        {
            if (hasNpc)
                label = "?? (or NPC shop: ?? each)".Loc(label, $"{npcUnitPrice:N0}");
            else if (hasMaterialCost)
                label = "?? (or craft yourself)".Loc(label);
        }
        else
        {
            if (hasMaterialCost && materialCost < bestCost)
            {
                bestCost = materialCost;
                label = "Craft Yourself".Loc();
                isSelfCraft = true;
            }

            if (hasNpc && (double)npcUnitPrice * required < bestCost)
            {
                label = "NPC Shop - Cost ??, Qty unlimited".Loc($"{npcUnitPrice:N0}");
                isSelfCraft = false;
            }
        }

        finishedPriceLabels[itemId] = (key, label, isSelfCraft);
        return (label, isSelfCraft);
    }

    // 捕捉 lookup 的閉包放在這裡：留在列迴圈裡會在每列的區塊入口配置，沒按按鈕的每一幀也配置。
    private static void FetchFinishedProductPrice(uint itemId, MarketboardLookup lookup)
        => MarketboardFetch.Fetch(itemId, onFailed: () => lookup.FetchFailed = true, onComplete: data => lookup.Data = data);

    // Sums the cheapest way to buy every ingredient needed for `craftQuantity` crafts of this
    // recipe (NPC vendor price if the ingredient has one and it's cheaper, otherwise the cheapest
    // Universalis listing), after deducting what is already in the player's inventory.
    // Returns false if any ingredient's price isn't known yet, since an incomplete sum would
    // understate the real material cost.
    private bool TryGetMaterialCost(Recipe recipe, int craftQuantity, out double cost)
    {
        cost = 0;
        if (Table == null) return false;

        // 材料集合同 Ingredients().Where(Amount > 0 && RowId != 0)；成品庫存頁每幀每列都跑，寫成迴圈不經 LINQ。
        for (var slot = 0; slot < recipe.Ingredient.Count; slot++)
        {
            int amount = recipe.AmountIngredient[slot];
            if (amount <= 0 || recipe.Ingredient[slot].RowId == 0 || !recipe.Ingredient[slot].TryGetValue(out var ingItem))
                continue;

            Ingredient? matchingIngredient = null;
            foreach (var x in Table.ListItems)
            {
                if (x.Data.RowId == ingItem.RowId)
                {
                    matchingIngredient = x;
                    break;
                }
            }
            var neededQty = amount * craftQuantity - (matchingIngredient?.Inventory ?? 0);
            if (neededQty <= 0) continue;

            // 降級資料視同沒有市場價（走下面那條 return false）：它只知道一件的價，
            // 加進總和會讓「自己做」的成本被低估而虛假勝出。
            var hasMarketPrice = matchingIngredient?.MarketboardData?.IsUsableForComparison ?? false;
            var marketCost = hasMarketPrice ? MarketboardPricing.GetCheapestWorldCost(matchingIngredient!.MarketboardData!, neededQty).Cost : (double?)null;

            if (MarketboardPricing.TryGetNpcPrice(ingItem, out var npcUnit))
            {
                var npcCost = (double)npcUnit * neededQty;
                cost += marketCost.HasValue ? Math.Min(npcCost, marketCost.Value) : npcCost;
                continue;
            }

            if (!hasMarketPrice) return false;
            cost += marketCost!.Value;
        }

        return true;
    }

    private void DrawCopyFromList()
    {
        if (P.Config.NewCraftingLists.Count > 1)
        {
            ImGuiEx.TextWrapped("Select List".Loc());
            ImGuiEx.SetNextItemFullWidth();
            if (ImGui.BeginCombo("###ListCopyCombo", copyList is null ? "" : copyList.Name))
            {
                if (ImGui.Selectable("##none"))
                {
                    copyList = null;
                }
                foreach (var list in P.Config.NewCraftingLists.Where(x => x.ID != SelectedList.ID))
                {
                    if (ImGui.Selectable($"{list.Name}###CopyList{list.ID}"))
                    {
                        copyList = list.JSONClone();
                    }
                }

                ImGui.EndCombo();
            }
        }
        else
        {
            ImGui.Text("Please add other lists to copy from".Loc());
        }

        if (copyList != null)
        {
            ImGui.Text("This will copy:".Loc());
            ImGui.Indent();
            if (ImGui.BeginListBox("###ItemList", new(ImGui.GetContentRegionAvail().X, ImGui.GetContentRegionAvail().Y - 30f)))
            {
                foreach (var rec in copyList.Recipes.Distinct())
                {
                    ImGui.Text($"- {LuminaSheets.RecipeSheet[rec.ID].ItemResult.Value.Name.ToDalamudString()} x{rec.Quantity}");
                }

                ImGui.EndListBox();
            }
            ImGui.Unindent();
            if (ImGui.Button("Copy Items".Loc()))
            {
                foreach (var recipe in copyList.Recipes)
                {
                    if (SelectedList.Recipes.Any(x => x.ID == recipe.ID))
                    {
                        SelectedList.Recipes.First(x => x.ID == recipe.ID).Quantity += recipe.Quantity;
                    }
                    else
                        SelectedList.Recipes.Add(new ListItem() { Quantity = recipe.Quantity, ID = recipe.ID });
                }
                Notify.Success("All items copied from ?? to ??.".Loc(copyList.Name, SelectedList.Name));
                RecipeSelector.ReplaceItems(SelectedList.Recipes.Distinct());
                RefreshTable(null, true);
                P.Config.Save();
            }
        }
    }

    public void DrawRecipeSubTable()
    {
        int colCount = RetainerInfo.ATools ? 4 : 3;
        if (ImGui.BeginTable("###SubTableRecipeData", colCount, ImGuiTableFlags.Borders))
        {
            ImGui.TableSetupColumn("Ingredient".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Required".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Inventory".Loc(), ImGuiTableColumnFlags.WidthFixed);
            if (RetainerInfo.ATools)
                ImGui.TableSetupColumn("Retainers".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();

            if (subtableList.Count == 0)
                subtableList = SelectedRecipeRawIngredients;

            try
            {
                foreach (var item in subtableList)
                {
                    if (LuminaSheets.ItemSheet.ContainsKey(item.Key))
                    {
                        if (CraftingListHelpers.IsSelectedRecipeCraftable(item.Key)) continue;
                        ImGui.PushID($"###SubTableItem{item}");
                        var sheetItem = LuminaSheets.ItemSheet[item.Key];
                        var name = sheetItem.Name.ToString();
                        var count = item.Value;

                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.Text($"{name}");
                        ImGui.TableNextColumn();
                        ImGui.Text($"{count}");
                        ImGui.TableNextColumn();
                        var invcount = CraftingListUI.NumberOfIngredient(item.Key);
                        if (invcount >= count)
                        {
                            var color = ImGuiColors.HealerGreen;
                            color.W -= 0.3f;
                            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                        }

                        ImGui.Text($"{invcount}");

                        if (RetainerInfo.ATools && RetainerInfo.CacheBuilt)
                        {
                            ImGui.TableNextColumn();
                            int retainerCount = 0;
                            retainerCount = RetainerInfo.GetRetainerItemCount(sheetItem.RowId);

                            ImGuiEx.Text($"{retainerCount}");

                            if (invcount + retainerCount >= count)
                            {
                                var color = ImGuiColors.HealerGreen;
                                color.W -= 0.3f;
                                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                            }

                        }

                        ImGui.PopID();

                    }
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "SubTableRender");
            }

            ImGui.EndTable();
        }
    }
    public void DrawRecipeData()
    {
        var showOnlyCraftable = P.Config.ShowOnlyCraftable;

        if (ImGui.Checkbox("###ShowCraftableCheckbox", ref showOnlyCraftable))
        {
            P.Config.ShowOnlyCraftable = showOnlyCraftable;
            P.Config.Save();

            if (showOnlyCraftable)
            {
                RetainerInfo.AbortRestock("切換了「僅顯示你有素材的配方」");
                RetainerInfo.TM.Enqueue(() => { _ = RetainerInfo.LoadCacheLogged(); });
            }
        }

        ImGui.SameLine();
        ImGui.TextWrapped("Show only recipes you have materials for (toggle to refresh)".Loc());

        if (P.Config.ShowOnlyCraftable && RetainerInfo.ATools)
        {
            var showOnlyCraftableRetainers = P.Config.ShowOnlyCraftableRetainers;
            if (ImGui.Checkbox("###ShowCraftableRetainersCheckbox", ref showOnlyCraftableRetainers))
            {
                P.Config.ShowOnlyCraftableRetainers = showOnlyCraftableRetainers;
                P.Config.Save();

                CraftingListUI.CraftableItems.Clear();
                RetainerInfo.AbortRestock("切換了「包含僱員」");
                RetainerInfo.TM.Enqueue(() => { _ = RetainerInfo.LoadCacheLogged(); });
            }

            ImGui.SameLine();
            ImGui.TextWrapped("Include Retainers".Loc());
        }

        var preview = SelectedRecipe is null
                          ? string.Empty
                          : $"{SelectedRecipe.Value.ItemResult.Value.Name.ToDalamudString().ToString()} ({LuminaSheets.ClassJobSheet[SelectedRecipe.Value.CraftType.RowId + 8].Abbreviation.ToString()})";

        if (ImGui.BeginCombo("Select Recipe".Loc(), preview))
        {
            DrawRecipeList();

            ImGui.EndCombo();
        }

        if (ImGui.Button("Add via search...".Loc()))
            RecipeSearchUI.OpenFor(SelectedList);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Opens the Recipe Search tab in the main window, adding to this list.".Loc());

        if (SelectedRecipe != null)
        {
            if (ImGui.CollapsingHeader("Recipe Information".Loc())) DrawRecipeOptions();
            if (SelectedRecipeRawIngredients.Count == 0)
                CraftingListHelpers.AddRecipeIngredientsToList(SelectedRecipe, ref SelectedRecipeRawIngredients);

            if (ImGui.CollapsingHeader("Raw Ingredients".Loc()))
            {
                ImGui.Text("Raw Ingredients Required".Loc());
                DrawRecipeSubTable();
            }

            ImGui.Spacing();
            ImGui.PushItemWidth(ImGui.GetContentRegionAvail().Length() / 2f);
            ImGui.TextWrapped("Number of times to add".Loc());
            ImGui.SameLine();
            ImGui.InputInt("###TimesToAdd", ref timesToAdd, 1, 5);
            ImGui.PushItemWidth(-1f);

            if (timesToAdd < 1)
                ImGui.BeginDisabled();

            if (ImGui.Button("Add to List".Loc(), new Vector2(ImGui.GetContentRegionAvail().X / 2, 30)))
            {
                SelectedListMateralsNew.Clear();
                listMaterialsNew.Clear();

                CraftingListHelpers.AddRecipesToList(SelectedList, [(SelectedRecipe.Value, timesToAdd)],
                    withSubcrafts: false, nqOnExisting: true, tidy: TidyAfter, source: "清單編輯器");

                RecipeSelector.ReplaceItems(SelectedList.Recipes.Distinct());

                NeedsToRefreshTable = true;

                P.Config.Save();
                if (P.Config.ResetTimesToAdd)
                    timesToAdd = 1;
            }

            ImGui.SameLine();
            if (ImGui.Button("Add to List (with all sub-crafts)".Loc(), new Vector2(ImGui.GetContentRegionAvail().X, 30)))
            {
                SelectedListMateralsNew.Clear();
                listMaterialsNew.Clear();

                Svc.Log.Debug($"Adding: {SelectedRecipe.Value.ItemResult.Value.Name.ToDalamudString().ToString()} {timesToAdd} times");
                CraftingListHelpers.AddRecipesToList(SelectedList, [(SelectedRecipe.Value, timesToAdd)],
                    withSubcrafts: true, nqOnExisting: true, tidy: TidyAfter, source: "清單編輯器");

                RecipeSelector.ReplaceItems(SelectedList.Recipes.Distinct());
                RefreshTable(null, true);
                P.Config.Save();
                if (P.Config.ResetTimesToAdd)
                    timesToAdd = 1;
            }

            if (timesToAdd < 1)
                ImGui.EndDisabled();

            ImGui.Checkbox("Remove all unnecessary subcrafts after adding".Loc(), ref TidyAfter);
        }

        ImGui.Separator();

        if (ImGui.Button("Sort Recipes".Loc()))
        {
            List<ListItem> newList = new();
            List<ListOrderCheck> order = new();
            foreach (var item in SelectedList.Recipes.Distinct())
            {
                var orderCheck = new ListOrderCheck();
                var r = LuminaSheets.RecipeSheet[item.ID];
                orderCheck.RecID = r.RowId;
                int maxDepth = 0;
                foreach (var ing in r.Ingredients().Where(x => x.Amount > 0).Select(x => x.Item.RowId))
                {
                    CheckIngredientRecipe(ing, orderCheck);
                    if (orderCheck.RecipeDepth > maxDepth)
                    {
                        maxDepth = orderCheck.RecipeDepth;
                    }
                    orderCheck.RecipeDepth = 0;
                }
                orderCheck.RecipeDepth = maxDepth;
                orderCheck.ListQuantity = item.Quantity;
                orderCheck.ops = item.ListItemOptions ?? new ListItemOptions();
                order.Add(orderCheck);
            }

            foreach (var ord in order.OrderBy(x => x.RecipeDepth).ThenBy(x => x.RecipeDiff).ThenBy(x => x.CraftType))
            {
                newList.Add(new ListItem() { ID = ord.RecID, Quantity = ord.ListQuantity, ListItemOptions = ord.ops });
            }

            SelectedList.Recipes = newList;
            RecipeSelector.ReplaceItems(SelectedList.Recipes.Distinct());
            P.Config.Save();
        }

        if (ImGui.IsItemHovered())
        {
            ImGuiEx.Tooltip(("This will sort your list by recipe depth, then difficulty. Recipe depth is defined by how many of the ingredients depend on other recipes on the list.\n\n" +
                "For example: ?? requires ??, which in turn requires ??, giving this recipe a depth of 3 if all these items are on the list.\n" +
                "Items that do not have other recipe dependencies have a depth of 1, so go to the top of the list, e.g ??\n\n" +
                "Finally, this is sorted by the in-game difficulty of the crafts, hopefully grouping together similar crafts.").Loc(
                LuminaSheets.RecipeSheet[35508].ItemResult.Value.Name.ToDalamudString(),
                LuminaSheets.ItemSheet[36186].Name,
                LuminaSheets.ItemSheet[36189].Name,
                LuminaSheets.RecipeSheet[5299].ItemResult.Value.Name.ToDalamudString()));
        }

        // 🔴 這裡是 Draw 回呼(本 pin 的 Draw 就在遊戲主執行緒上),而底下的 GetListTimer → GetCraftDuration 會解
        //    RaptureGearsetModule、InventoryManager、PlayerState->ClassJobLevels 與 Status->Param —— 原生記憶體只能在主執行緒上讀。
        // 🔑 所以能力值在這裡就地讀成純量快照,再交給背景做純計算。刻意不用會阻塞的閘門:這是每幀路徑,而且已經在對的執行緒上。
        //    用 Current() 而不是 Read():前者最多每 500 毫秒重讀一次,
        //    否則等於把「走訪 100 格裝備組 × 8 個職業」搬進每一幀的幀時間裡。
        // 最多每 ListTimeIntervalMs 重算一次，上一次還沒算完就不再丟新的；只有這一頁有畫的幀才會觸發。
        // 旗標只由繪製執行緒舉起、由背景那一件工作放下；快照讀取擲例外時什麼都還沒改。
        var listTimeNow = Environment.TickCount64;
        if (listTimeNow >= listTimeNextAt && Volatile.Read(ref listTimeRunning) == 0)
        {
            var listTimerStats = CrafterStatsSnapshot.Current();
            listTimeNextAt = listTimeNow + ListTimeIntervalMs;
            Volatile.Write(ref listTimeRunning, 1);
            try
            {
                Task.Run(() =>
                {
                    try { listTime = CraftingListUI.GetListTimer(SelectedList, listTimerStats); }
                    finally { Volatile.Write(ref listTimeRunning, 0); }
                });
            }
            catch
            {
                Volatile.Write(ref listTimeRunning, 0);
                throw;
            }
        }
        string duration = listTime == TimeSpan.Zero ? "Unknown".Loc() : string.Format("{0:D2}d {1:D2}h {2:D2}m {3:D2}s", listTime.Days, listTime.Hours, listTime.Minutes, listTime.Seconds);
        ImGui.SameLine();
        ImGui.Text("Approximate List Time: ??".Loc(duration));
    }

    TimeSpan listTime;

    /// <summary>「約略清單時間」的重算間隔（毫秒）；清單或設定改動後最慢這麼久跟上。</summary>
    private const long ListTimeIntervalMs = 500;
    private long listTimeNextAt;
    private int listTimeRunning;

    private void CheckIngredientRecipe(uint ing, ListOrderCheck orderCheck)
    {
        foreach (var result in SelectedList.Recipes.Distinct().Select(x => LuminaSheets.RecipeSheet[x.ID]))
        {
            if (result.ItemResult.RowId == ing)
            {
                orderCheck.RecipeDepth += 1;
                foreach (var subIng in result.Ingredients().Where(x => x.Amount > 0).Select(x => x.Item.RowId))
                {
                    CheckIngredientRecipe(subIng, orderCheck);
                }
                return;
            }
        }
    }

    private Dictionary<uint, string> RecipeLabels = new Dictionary<uint, string>();
    private readonly Dictionary<uint, string> RecipeSearchText = new();

    /// <summary>
    /// 搜尋比對用的成品名：與 <c>recipe.ItemResult.Value.Name.GetText(true)</c> 同值、同例外（擲的不記），依配方 id 記住。
    /// 下拉展開時每幀對整張表比對，不記就是每幀解析一萬多個名字。只在繪製執行緒呼叫。
    /// </summary>
    private string SearchTextOf(Recipe recipe)
    {
        if (!RecipeSearchText.TryGetValue(recipe.RowId, out var text))
            RecipeSearchText[recipe.RowId] = text = recipe.ItemResult.Value.Name.GetText(true);
        return text;
    }

    private void DrawRecipeList()
    {
        // 換角後在選單真的被打開、角色已登入時才重建：沒開選單的換角不付這筆讀取。
        // 不走 RetainerInfo.TM：它同時跑從僱員補貨的流程，Abort 會把那條砍掉。
        if (P.Config.ShowOnlyCraftable && CraftingListUI.CraftableItemsStale && ECommons.GameHelpers.Player.Available)
        {
            _ = RetainerInfo.LoadCacheLogged();
        }

        if (P.Config.ShowOnlyCraftable && !RetainerInfo.CacheBuilt)
        {
            if (RetainerInfo.ATools)
            {
                // 一次取快照，不要分 Values.Any() 與 FirstOrDefault() 兩次取值：兩次之間
                // 快取若被清空（登出、LoadCache、AllaganTools 事件排乾），FirstOrDefault() 回的是
                // default(KeyValuePair)，.Value 為 null ⇒ 繪製執行緒擲 NullReferenceException。
                // 沒有任何僱員資料時顯示「0」。
                var firstRetainerCache = RetainerInfo.RetainerData.FirstOrDefault().Value;
                ImGui.TextWrapped("Building Retainer Cache: ??/??".Loc(firstRetainerCache is null ? "0" : firstRetainerCache.Count, LuminaSheets.RecipeSheet!.Select(x => x.Value).SelectMany(x => x.Ingredients()).Where(x => x.Item.RowId != 0 && x.Amount > 0).DistinctBy(x => x.Item.RowId).Count()));
            }
            ImGui.TextWrapped("Building Craftable Items List: ??/??".Loc(CraftingListUI.CraftableItems.Count, LuminaSheets.RecipeSheet.Count));
            ImGui.Spacing();
        }

        ImGui.Text("Search".Loc());
        ImGui.SameLine();
        ImGui.InputText("###RecipeSearch", ref Search, 150);
        if (ImGui.Selectable("##none", SelectedRecipe == null))
        {
            SelectedRecipe = null;
        }

        if (P.Config.ShowOnlyCraftable && RetainerInfo.CacheBuilt)
        {
            foreach (var recipe in CraftingListUI.CraftableItems.Where(x => x.Value).Select(x => x.Key).Where(x => Regex.IsMatch(SearchTextOf(x), Search, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)))
            {
                if (recipe.Number == 0) continue;
                ImGui.PushID((int)recipe.RowId);
                if (!RecipeLabels.ContainsKey(recipe.RowId))
                {
                    RecipeLabels[recipe.RowId] = $"{recipe.ItemResult.Value.Name.ToDalamudString()} ({LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation} {recipe.RecipeLevelTable.Value.ClassJobLevel})";
                }
                var selected = ImGui.Selectable(RecipeLabels[recipe.RowId], recipe.RowId == SelectedRecipe?.RowId);

                if (selected)
                {
                    subtableList.Clear();
                    SelectedRecipeRawIngredients.Clear();
                    SelectedRecipe = recipe;
                }

                ImGui.PopID();
            }
        }
        else if (!P.Config.ShowOnlyCraftable)
        {
            foreach (var recipe in LuminaSheets.RecipeSheet.Values)
            {
                try
                {
                    if (recipe.ItemResult.RowId == 0) continue;
                    if (recipe.Number == 0) continue;
                    if (!string.IsNullOrEmpty(Search) && !Regex.IsMatch(SearchTextOf(recipe), Search, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) continue;
                    if (!RecipeLabels.ContainsKey(recipe.RowId))
                    {
                        RecipeLabels[recipe.RowId] = $"{recipe.ItemResult.Value.Name.ToDalamudString()} ({LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation} {recipe.RecipeLevelTable.Value.ClassJobLevel})";
                    }
                    var selected = ImGui.Selectable(RecipeLabels[recipe.RowId], recipe.RowId == SelectedRecipe?.RowId);

                    if (selected)
                    {
                        subtableList.Clear();
                        SelectedRecipeRawIngredients.Clear();
                        SelectedRecipe = recipe;
                    }

                }
                catch (Exception ex)
                {
                    Svc.Log.Error(ex, "DrawRecipeList");
                }
            }
        }
    }


    // 「配方資訊」展開時每幀每列都畫：製作職業、材料名、材料的採集／製作職業只取決於遊戲資料 ⇒ 依道具快取，
    // 持有量等會變的欄位照舊每幀讀。只在繪製執行緒讀寫。
    private static readonly Dictionary<uint, string> craftedByJobsCache = new();
    private static readonly Dictionary<uint, string> ingredientNameCache = new();
    private static readonly Dictionary<uint, string?> ingredientSourceCache = new();

    // 「來源」欄的文字；null＝不畫（不是採集、刺魚、釣魚也不是製作的材料）。
    // 三張表查不到時必須是 null：對字典 FirstOrDefault() 取 .Value 拿到的是預設 struct（RowId 0），不是 null。
    private string? IngredientSourceText(uint itemId, string ingredient, Recipe? ingredientRecipe)
    {
        if (ingredientRecipe is not null)
        {
            jobs.Clear();
            jobs.AddRange(LuminaSheets.RecipeSheet.Values.Where(x => x.ItemResult.RowId == ingredientRecipe.Value.ItemResult.RowId).Select(x => x.CraftType.RowId + 8));
            string[]? jobstrings = LuminaSheets.ClassJobSheet.Values.Where(x => jobs.Any(y => y == x.RowId)).Select(x => x.Abbreviation.ToString()).ToArray();
            return string.Join(", ", jobstrings);
        }

        var gatheringItem = LuminaSheets.GatheringItemSheet?.Values.Where(x => x.Item.RowId == itemId).Select(x => (GatheringItem?)x).FirstOrDefault();
        if (gatheringItem != null)
        {
            var gatherJobs = LuminaSheets.GatheringPointBaseSheet?.Values.Where(x => x.Item.Any(y => y.RowId == gatheringItem.Value.RowId)).Select(x => x.GatheringType).ToList();
            List<string> tempArray = new();
            if (gatherJobs!.Any(x => x.Value.RowId is 0 or 1)) tempArray.Add(LuminaSheets.ClassJobSheet[16].Abbreviation.ToString());
            if (gatherJobs!.Any(x => x.Value.RowId is 2 or 3)) tempArray.Add(LuminaSheets.ClassJobSheet[17].Abbreviation.ToString());
            if (gatherJobs!.Any(x => x.Value.RowId is 4 or 5)) tempArray.Add(LuminaSheets.ClassJobSheet[18].Abbreviation.ToString());
            return string.Join(", ", tempArray);
        }

        // 比 RowId 不解 .Value：表裡若有一列指向不存在的道具，.Value 會擲例外。
        var spearfish = LuminaSheets.SpearfishingItemSheet?.Values.Where(x => x.Item.RowId == itemId).Select(x => (SpearfishingItem?)x).FirstOrDefault();
        if (spearfish != null && spearfish.Value.Item.Value.Name.ToString() == ingredient)
            return LuminaSheets.ClassJobSheet[18].Abbreviation.ToString();

        var fishSpot = LuminaSheets.FishParameterSheet?.Values.Where(x => x.Item.RowId == itemId).Select(x => (FishParameter?)x).FirstOrDefault();
        if (fishSpot != null)
            return LuminaSheets.ClassJobSheet[18].Abbreviation.ToString();

        return null;
    }

    private void DrawRecipeOptions()
    {
        {
            var selectedItemId = SelectedRecipe.Value.ItemResult.RowId;
            if (!craftedByJobsCache.TryGetValue(selectedItemId, out var craftedBy))
            {
                // recipeLookup 在 Init 以同一個鍵（成品名）對同一份 RecipeSheet 建好、組內保留原順序 ⇒ 結果與逐列比對名字相同，
                // 不必在展開時每幀解析一萬多個名字。
                var selectedName = SelectedRecipe.Value.ItemResult.Value.Name.ToDalamudString().ToString();
                List<uint> craftingJobs = LuminaSheets.recipeLookup![selectedName].Select(x => x.CraftType.Value.RowId + 8).ToList();
                string[]? jobstrings = LuminaSheets.ClassJobSheet.Values.Where(x => craftingJobs.Any(y => y == x.RowId)).Select(x => x.Abbreviation.ToString()).ToArray();
                craftedBy = string.Join(", ", jobstrings);
                craftedByJobsCache[selectedItemId] = craftedBy;
            }
            ImGui.Text("Crafted by: ??".Loc(craftedBy));
        }

        var ItemsRequired = SelectedRecipe.Value.Ingredients();

        int numRows = RetainerInfo.ATools ? 6 : 5;
        if (ImGui.BeginTable("###RecipeTable", numRows, ImGuiTableFlags.Borders))
        {
            ImGui.TableSetupColumn("Ingredient".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Required".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Inventory".Loc(), ImGuiTableColumnFlags.WidthFixed);
            if (RetainerInfo.ATools)
                ImGui.TableSetupColumn("Retainers".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Method".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Source".Loc(), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();
            try
            {
                foreach (var value in ItemsRequired.Where(x => x.Amount > 0))
                {
                    jobs.Clear();
                    if (!ingredientNameCache.TryGetValue(value.Item.RowId, out var ingredient))
                        ingredientNameCache[value.Item.RowId] = ingredient = LuminaSheets.ItemSheet[value.Item.RowId].Name.ToString();
                    Recipe? ingredientRecipe = CraftingListHelpers.GetIngredientRecipe(value.Item.RowId);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGuiEx.Text($"{ingredient}");
                    ImGui.TableNextColumn();
                    ImGuiEx.Text($"{value.Amount}");
                    ImGui.TableNextColumn();
                    var invCount = CraftingListUI.NumberOfIngredient(value.Item.RowId);
                    ImGuiEx.Text($"{invCount}");

                    if (invCount >= value.Amount)
                    {
                        var color = ImGuiColors.HealerGreen;
                        color.W -= 0.3f;
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                    }

                    ImGui.TableNextColumn();
                    if (RetainerInfo.ATools && RetainerInfo.CacheBuilt)
                    {
                        int retainerCount = 0;
                        retainerCount = RetainerInfo.GetRetainerItemCount(value.Item.RowId);

                        ImGuiEx.Text($"{retainerCount}");

                        if (invCount + retainerCount >= value.Amount)
                        {
                            var color = ImGuiColors.HealerGreen;
                            color.W -= 0.3f;
                            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.ColorConvertFloat4ToU32(color));
                        }

                        ImGui.TableNextColumn();
                    }

                    if (ingredientRecipe is not null)
                    {
                        if (ImGui.Button("Crafted".Loc() + $"###search{ingredientRecipe.Value.RowId}"))
                        {
                            SelectedRecipe = ingredientRecipe;
                        }
                    }
                    else
                    {
                        ImGui.Text("Gathered".Loc());
                    }

                    ImGui.TableNextColumn();
                    if (!ingredientSourceCache.TryGetValue(value.Item.RowId, out var sourceText))
                    {
                        // 算不出來時不快取：下一幀照舊重算、照舊記一筆錯誤。
                        try
                        {
                            sourceText = IngredientSourceText(value.Item.RowId, ingredient, ingredientRecipe);
                            ingredientSourceCache[value.Item.RowId] = sourceText;
                        }
                        catch (Exception ex)
                        {
                            Svc.Log.Error(ex, "JobStrings");
                        }
                    }
                    if (sourceText != null)
                        ImGui.Text(sourceText);
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "RecipeIngreds");
            }

            ImGui.EndTable();
        }

    }

    public override void OnClose()
    {
        Table?.Dispose();
        source.Cancel();
        P.ws.RemoveWindow(this);
    }

    private void DrawIngredients()
    {
        if (SelectedList.ID != 0)
        {
            if (SelectedList.Recipes.Count > 0)
            {
                DrawTotalIngredientsTable();
            }
            else
            {
                ImGui.Text("Please add items to your list to populate the ingredients tab.".Loc());
            }
        }
    }
    private readonly LocFormat1 hqOnlyHelpText = new();
    private readonly LocFormat1 inventoryLegendText = new();

    /// <summary>
    /// 與 <c>template.Loc(arg)</c> 同值：在地化表查到的那筆與 <paramref name="arg"/> 都還是上一次那個字串物件就沿用上次的結果。
    /// 只在繪製執行緒用。
    /// </summary>
    private sealed class LocFormat1
    {
        private string? locRef, argRef, text;

        public string Get(string template, string arg)
        {
            var loc = template.Loc();
            if (text == null || !ReferenceEquals(loc, locRef) || !ReferenceEquals(arg, argRef))
            {
                text = template.Loc(arg);
                locRef = loc;
                argRef = arg;
            }
            return text;
        }
    }

    private void DrawTotalIngredientsTable()
    {
        if (Table == null && RegenerateTask?.IsCompleted == true)
        {
            if (ImGui.Button("Something went wrong creating the table. Try again?".Loc()))
            {
                RefreshTable(null, true);
            }
            return;
        }
        if (Table == null)
        {
            ImGui.TextUnformatted("Ingredient table is still populating. Please wait.".Loc());
            var a = IngredientHelper.CurrentIngredient;
            var b = IngredientHelper.MaxIngredient;
            ImGui.ProgressBar((float)a / b, new(ImGui.GetContentRegionAvail().X, default), $"{a * 100.0f / b:f2}% ({a}/{b})");
            return;
        }
        ImGui.BeginChild("###IngredientsListTable", new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetContentRegionAvail().Y - (ColourValidation ? (RetainerInfo.ATools ? 90f.Scale() : 60f.Scale()) : 30f.Scale())));
        Table._nameColumn.ShowColour = ColourValidation;
        Table._inventoryColumn.HQOnlyCrafts = HQSubcraftsOnly;
        Table._retainerColumn.HQOnlyCrafts = HQSubcraftsOnly;
        Table._nameColumn.ShowHQOnly = HQSubcraftsOnly;
        Table.Draw(ImGui.GetTextLineHeightWithSpacing());
        ImGui.EndChild();

        ImGui.Checkbox("Only show HQ crafts".Loc(), ref HQSubcraftsOnly);

        ImGuiComponents.HelpMarker(hqOnlyHelpText.Get("For ingredients that can be crafted, this will only show inventory?? counts that are HQ.", RetainerInfo.ATools ? " and retainer".Loc() : ""));

        ImGui.SameLine();
        ImGui.Checkbox("Enable Colour Validation".Loc(), ref ColourValidation);

        if (P.Config.UseUniversalis && P.Config.UniversalisOnDemand)
        {
            ImGui.SameLine();
            if (ImGui.Button("Fetch All Prices".Loc()))
            {
                IngredientTable.CheapestServerColumn.RequestAllPrices(Table.ListItems);
            }
        }

        ImGui.SameLine();

        if (ImGui.GetIO().KeyShift)
        {
            if (ImGui.Button("Export Required Ingredients as Plain Text".Loc()))
            {
                StringBuilder sb = new();
                foreach (var item in Table.ListItems.Where(x => x.Required > 0))
                {
                    sb.AppendLine($"{item.Required}x {item.Data.Name}");
                }

                if (!string.IsNullOrEmpty(sb.ToString()))
                {
                    ImGui.SetClipboardText(sb.ToString());
                    Notify.Success("Required items copied to clipboard.".Loc());
                }
                else
                {
                    Notify.Error("No items required to be copied.".Loc());
                }
            }
        }
        else
        {
            if (ImGui.Button("Export Remaining Ingredients as Plain Text".Loc()))
            {
                StringBuilder sb = new();
                foreach (var item in Table.ListItems.Where(x => x.Remaining > 0))
                {
                    sb.AppendLine($"{item.Remaining}x {item.Data.Name}");
                }

                if (!string.IsNullOrEmpty(sb.ToString()))
                {
                    ImGui.SetClipboardText(sb.ToString());
                    Notify.Success("Remaining items copied to clipboard.".Loc());
                }
                else
                {
                    Notify.Error("No items remaining to be copied.".Loc());
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGuiEx.Tooltip("Hold shift to change from remaining to required.".Loc());
            }

        }


        ImGui.SameLine();
        DrawAddAllMissingToGatherBuddy();
        if (_timedGatherConfirm.Draw(out var excludedFromGatherBuddy))
            AddAllMissingToGatherBuddy(excludedFromGatherBuddy);
        GatherBuddyStartButton.Draw(inContextMenu: false, sameLine: true);

        ImGui.SameLine();
        if (ImGui.Button("Need Help?".Loc()))
            ImGui.OpenPopup("HelpPopup");

        if (ColourValidation)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, ImGuiColors.HealerGreen);
            ImGui.BeginDisabled(true);
            ImGui.Button("", new Vector2(23, 23));
            ImGui.EndDisabled();
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() - 7);
            ImGui.Text(inventoryLegendText.Get(" - Inventory has all required items ??", SelectedList.SkipIfEnough && SelectedList.SkipLiteral ? "" : "or is not required due to owning crafted materials using this ingredient".Loc()));

            if (RetainerInfo.ATools)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, ImGuiColors.DalamudOrange);
                ImGui.BeginDisabled(true);
                ImGui.Button("", new Vector2(23, 23));
                ImGui.EndDisabled();
                ImGui.PopStyleColor();
                ImGui.SameLine();
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() - 7);
                ImGui.Text(" - Combination of Retainer & Inventory has all required items".Loc());
            }

            // TankBlue, not ParsedBlue: IngredientTable's name column paints this row with ImGuiColors.TankBlue,
            // and the legend swatch has to match the rows it explains.
            ImGui.PushStyleColor(ImGuiCol.Button, ImGuiColors.TankBlue);
            ImGui.BeginDisabled(true);
            ImGui.Button("", new Vector2(23, 23));
            ImGui.EndDisabled();
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() - 7);
            ImGui.Text(" - Combination of Inventory & Craftable has all required items.".Loc());
            ImGuiComponents.HelpMarker("This is a per-item visual estimate only. Several items on the list can be planning to use the same raw materials, so this colour is deliberately not used to reduce the Remaining or shopping quantities.".Loc());
        }


        var windowSize = new Vector2(1024 * ImGuiHelpers.GlobalScale,
            ImGui.GetTextLineHeightWithSpacing() * 13 + 2 * ImGui.GetFrameHeightWithSpacing());
        ImGui.SetNextWindowSize(windowSize);
        ImGui.SetNextWindowPos((ImGui.GetIO().DisplaySize - windowSize) / 2);

        using var popup = ImRaii.Popup("HelpPopup",
            ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.Modal);
        if (!popup)
            return;

        ImGui.TextWrapped("This ingredients table shows you everything needed to craft the items on your list. The basic functionality of the table shows you information such as how many of an ingredient is in your inventory, sources of an ingredient, if it has a zone it can be gathered in etc.".Loc());
        ImGui.Dummy(new Vector2(0));
        ImGui.BulletText("You can click on the column headers to filter the results, either through typing or on a pre-determined filter.".Loc());
        ImGui.BulletText("Right clicking on a header will allow you to show/hide different columns or resize columns.".Loc());
        ImGui.BulletText("Right clicking on an ingredient name opens a context menu with further options.".Loc());
        ImGui.BulletText("Clicking and dragging on the space on the headers between columns (as shown by it lighting up) allows you to re-order the columns.".Loc());
        ImGui.BulletText("Don't see any items? Check the table headers for a red heading. This indicates this column is being filtered on. Right clicking the header will clear the filter.".Loc());
        ImGui.BulletText("You can extend the functionality of the table by installing the following plugins:\n- Allagan Tools (Enables all retainer features)\n- Item Vendor Lookup\n- Gatherbuddy\n- Monster Loot Hunter".Loc());
        ImGui.BulletText("Tip: Filter on \"Remaining Needed\" and \"Sources\" when gathering to help filter on items missing, along with sorting by gathered zone\nto help reduce travel times.".Loc());

        ImGui.SetCursorPosY(windowSize.Y - ImGui.GetFrameHeight() - ImGui.GetStyle().WindowPadding.Y);
        if (ImGui.Button("Close Help".Loc(), -Vector2.UnitX))
            ImGui.CloseCurrentPopup();
    }

    private int collectableNqSeen;

    private void DrawCollectableNqStatus()
    {
        if (CollectableSubcraftNq.StatusFor(SelectedList) is not { } status)
            return;
        if (status.Seq != collectableNqSeen)
        {
            collectableNqSeen = status.Seq;
            NeedsToRefreshTable = true;
        }
        var color = status.State switch
        {
            CollectableSubcraftNq.State.Applied => ImGuiColors.HealerGreen,
            CollectableSubcraftNq.State.Kept => ImGuiColors.DalamudYellow,
            _ => ImGuiColors.DalamudGrey,
        };
        using (ImRaii.PushColor(ImGuiCol.Text, color))
            ImGui.TextWrapped(status.Text);
        if (status.State is CollectableSubcraftNq.State.Checking or CollectableSubcraftNq.State.Waiting)
            return;
        var processing = CraftingListUI.Processing;
        if (status.State == CollectableSubcraftNq.State.Applied)
        {
            if (processing)
                ImGui.BeginDisabled();
            if (ImGui.SmallButton("Undo###CollectableNqUndo".Loc()))
                CollectableSubcraftNq.Undo(SelectedList);
            if (processing)
                ImGui.EndDisabled();
            ImGui.SameLine();
        }
        if (ImGui.SmallButton("Hide###CollectableNqHide".Loc()))
            CollectableSubcraftNq.Hide(SelectedList);
    }

    private void DrawListSettings()
    {
        ImGui.BeginChild("ListSettings", ImGui.GetContentRegionAvail(), false);
        var skipIfEnough = SelectedList.SkipIfEnough;
        if (ImGui.Checkbox("Skip Crafting Unnecessary Materials".Loc(), ref skipIfEnough))
        {
            SelectedList.SkipIfEnough = skipIfEnough;
            P.Config.Save();
        }
        ImGuiComponents.HelpMarker("Will skip crafting any unnecessary materials required for your list.".Loc());

        if (skipIfEnough)
        {
            ImGui.Indent();
            if (ImGui.Checkbox("Skip Up To List Amount".Loc(), ref SelectedList.SkipLiteral))
            {
                P.Config.Save();
            }

            ImGuiComponents.HelpMarker(("Will continue to craft materials whilst your inventory has less of a material up to the amount the list would craft if starting from zero.\n\n" +
                "[Recipe Amount Result] x [Number of Crafts] is less than [Inventory Amount].\n\n" +
                "Use this when crafting materials for items not on your list (eg FC workshop projects)\n\n" +
                "This will also adjust the ingredient table's remaining column and colour validation to exclude checking for crafted items the ingredient may be used in.").Loc());
            ImGui.Unindent();
        }

        if (!RawInformation.Character.CharacterInfo.MateriaExtractionUnlocked())
            ImGui.BeginDisabled();

        var materia = SelectedList.Materia;
        if (ImGui.Checkbox("Automatically Extract Materia".Loc(), ref materia))
        {
            SelectedList.Materia = materia;
            P.Config.Save();
        }

        if (!RawInformation.Character.CharacterInfo.MateriaExtractionUnlocked())
        {
            ImGui.EndDisabled();

            ImGuiComponents.HelpMarker(SharedText.MateriaExtractionNotUnlocked.Loc());
        }
        else
            ImGuiComponents.HelpMarker(SharedText.AutoMateriaExtractionHelp.Loc());

        var repair = SelectedList.Repair;
        if (ImGui.Checkbox("Automatic Repairs".Loc(), ref repair))
        {
            SelectedList.Repair = repair;
            P.Config.Save();
        }

        ImGuiComponents.HelpMarker(SharedText.AutoRepairHelp.Loc(RepairManager.GetMinEquippedPercent(), RepairManager.GetNPCRepairPrice()));

        if (SelectedList.Repair)
        {
            ImGui.PushItemWidth(200);
            ImGui.SliderInt("##repairp", ref SelectedList.RepairPercent, 10, 100, "%d%%");
            if (ImGui.IsItemDeactivatedAfterEdit())
                P.Config.Save();
        }

        if (ImGui.Checkbox(SharedText.NewItemsAsQuickSynth.Loc(), ref SelectedList.AddAsQuickSynth))
            P.Config.Save();

        ImGui.EndChild();
    }

    private void DrawRecipes()
    {
        DrawRecipeData();

        ImGui.Spacing();
        RecipeSelector.Draw(RecipeSelector.maxSize + 16f + ImGui.GetStyle().ScrollbarSize);
        ImGui.SameLine();

        if (RecipeSelector.Current?.ID > 0)
            ItemDetailsWindow.Draw("Recipe Options".Loc(), DrawRecipeSettingsHeader, DrawRecipeSettings);
    }

    private void DrawRecipeSettings()
    {
        var selectedListItem = RecipeSelector.Items[RecipeSelector.CurrentIdx].ID;
        var recipe = LuminaSheets.RecipeSheet[RecipeSelector.Current.ID];
        var count = RecipeSelector.Items[RecipeSelector.CurrentIdx].Quantity;

        ImGui.TextWrapped("Adjust Quantity".Loc());
        ImGuiEx.SetNextItemFullWidth(-30);
        if (ImGui.InputInt("###AdjustQuantity", ref count))
        {
            if (count >= 0)
            {
                SelectedList.Recipes.First(x => x.ID == selectedListItem).Quantity = count;
                P.Config.Save();
            }

            NeedsToRefreshTable = true;
        }

        // 三次 First 找到的是同一列（中間只改 ListItemOptions），找一次即可；找不到照樣擲。
        var selectedEntry = SelectedList.Recipes.First(x => x.ID == selectedListItem);
        if (selectedEntry.ListItemOptions is null)
        {
            selectedEntry.ListItemOptions = new();
        }

        var options = selectedEntry.ListItemOptions;

        if (recipe.CanQuickSynth)
        {
            var NQOnly = options.NQOnly;
            if (ImGui.Checkbox("Quick Synthesis this item".Loc(), ref NQOnly))
            {
                options.NQOnly = NQOnly;
                P.Config.Save();
            }

            ImGui.SameLine();
            if (ImGui.Button("Apply To all".Loc() + "###QuickSynthAll"))
            {
                foreach (var r in SelectedList.Recipes.Where(n => LuminaSheets.RecipeSheet[n.ID].CanQuickSynth))
                {
                    if (r.ListItemOptions == null)
                    { r.ListItemOptions = new(); }
                    r.ListItemOptions.NQOnly = options.NQOnly;
                }
                Notify.Success("Quick Synth applied to all list items.".Loc());
                P.Config.Save();
            }

            if (NQOnly && !P.Config.UseConsumablesQuickSynth)
            {
                if (ImGui.Checkbox("You do not have quick synth consumables enabled. Turn this on?".Loc(), ref P.Config.UseConsumablesQuickSynth))
                    P.Config.Save();
            }
        }
        else
        {
            ImGui.TextWrapped("This item cannot be quick synthed.".Loc());
        }

        // Retrieve the list of recipes matching the selected recipe name from the preprocessed lookup table.
        // 查表結果建好後不變，直接用分組本身，不必每幀複製成清單。
        // 依名稱分組會混進同名不同道具（台服兩種「奶油」），選單只列成品與目前配方相同的。
        var matchingRecipes = LuminaSheets.recipeLookup[selectedListItem.NameOfRecipe()];
        var currentResultId = LuminaSheets.RecipeSheet!.TryGetValue(selectedListItem, out var currentRecipe) ? currentRecipe.ItemResult.RowId : 0u;

        if (CountSameResult(matchingRecipes, currentResultId) > 1)
        {
            var pre = $"{LuminaSheets.ClassJobSheet[recipe.CraftType.RowId + 8].Abbreviation.ToString()}";
            ImGui.TextWrapped("Switch crafted job".Loc());
            ImGuiEx.SetNextItemFullWidth(-30);
            if (ImGui.BeginCombo("###SwitchJobCombo", pre))
            {
                foreach (var altJob in matchingRecipes)
                {
                    if (altJob.ItemResult.RowId != currentResultId) continue;
                    var altJ = $"{LuminaSheets.ClassJobSheet[altJob.CraftType.RowId + 8].Abbreviation.ToString()}";
                    // 目前的職業只畫不給點：下面的合併分支會命中項目自己（數量翻倍後把自己刪掉）。
                    if (altJob.RowId == selectedListItem)
                    {
                        ImGui.Selectable($"{altJ}###SwitchJob{altJob.RowId}", true, ImGuiSelectableFlags.Disabled);
                        continue;
                    }
                    if (ImGui.Selectable($"{altJ}###SwitchJob{altJob.RowId}"))
                    {
                        try
                        {
                            if (SelectedList.Recipes.Any(x => x.ID == altJob.RowId))
                            {
                                SelectedList.Recipes.First(x => x.ID == altJob.RowId).Quantity += SelectedList.Recipes.First(x => x.ID == selectedListItem).Quantity;
                                SelectedList.Recipes.Remove(SelectedList.Recipes.First(x => x.ID == selectedListItem));
                                RecipeSelector.Items.RemoveAt(RecipeSelector.CurrentIdx);
                                RecipeSelector.Current = RecipeSelector.Items.First(x => x.ID == altJob.RowId);
                                RecipeSelector.CurrentIdx = RecipeSelector.Items.IndexOf(RecipeSelector.Current);
                            }
                            else
                            {
                                SelectedList.Recipes.First(x => x.ID == selectedListItem).ID = altJob.RowId;
                                RecipeSelector.Items[RecipeSelector.CurrentIdx].ID = altJob.RowId;
                                RecipeSelector.Current = RecipeSelector.Items[RecipeSelector.CurrentIdx];
                            }
                            NeedsToRefreshTable = true;

                            P.Config.Save();
                        }
                        catch
                        {

                        }
                    }
                }

                ImGui.EndCombo();
            }
        }

        var config = P.Config.RecipeConfigs.GetValueOrDefault(selectedListItem) ?? new();
        {
            if (config.DrawFood(true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button("Apply to all".Loc() + "###FoodApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredFood = config.requiredFood;
                    o.requiredFoodHQ = config.requiredFoodHQ;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }
        }
        {
            if (config.DrawPotion(true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button("Apply to all".Loc() + "###PotionApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredPotion = config.requiredPotion;
                    o.requiredPotionHQ = config.requiredPotionHQ;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }
        }

        {
            if (config.DrawManual(true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button("Apply to all".Loc() + "###ManualApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredManual = config.requiredManual;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }
        }

        {
            if (config.DrawSquadronManual(true))
            {
                P.Config.RecipeConfigs[selectedListItem] = config;
                P.Config.Save();
            }

            ImGui.SameLine();

            if (ImGui.Button("Apply to all".Loc() + "###SquadManualApplyAll"))
            {
                foreach (var r in SelectedList.Recipes.Distinct())
                {
                    var o = P.Config.RecipeConfigs.GetValueOrDefault(r.ID) ?? new();
                    o.requiredSquadronManual = config.requiredSquadronManual;
                    P.Config.RecipeConfigs[r.ID] = o;
                }
                P.Config.Save();
            }
        }

        ImGui.Separator();
        var useOverride = options.Override != null;
        if (ImGui.Checkbox("Use different consumables in this list".Loc(), ref useOverride))
        {
            // 勾起來時把四種消耗品都從全域值抄一份當起點：抄不全的那幾個會是 Default(0)，
            // 而 Default 退的是 P.Config.DefaultConsumables 而不是這個配方的設定
            // ⇒ 勾一下就會靜默換掉使用者沒打算改的那幾項。解算器刻意不抄（契約是走全域）。
            options.Override = useOverride
                ? new RecipeConfig
                {
                    requiredFood = config.requiredFood,
                    requiredFoodHQ = config.requiredFoodHQ,
                    requiredPotion = config.requiredPotion,
                    requiredPotionHQ = config.requiredPotionHQ,
                    requiredManual = config.requiredManual,
                    requiredSquadronManual = config.requiredSquadronManual,
                }
                : null;
            P.Config.Save();
        }
        ImGuiComponents.HelpMarker("Only this list will use the consumables picked below for this item. The recipe settings above are left alone, so the same recipe can use something else in another list. The solver always follows the recipe settings above.".Loc());

        if (options.Override != null)
        {
            // Draw* 的 combo ID 是寫死的 ##foodBuff / ##potBuff 等，
            // 同一個視窗裡畫第二組會和上面那組撞 ImGui ID（兩個下拉狀態互相干擾）。
            using var overrideId = ImRaii.PushId("ListItemConsumableOverride");
            ImGuiEx.TextV("This list only:".Loc());
            if (options.Override.DrawFood(true))
                P.Config.Save();
            if (options.Override.DrawPotion(true))
                P.Config.Save();
            if (options.Override.DrawManual(true))
                P.Config.Save();
            if (options.Override.DrawSquadronManual(true))
                P.Config.Save();
        }
        ImGui.Separator();

        // 模擬器預覽要吃實際會用的那一份，否則勾了覆寫之後預覽與實際製作對不起來。
        var consumables = options.Override ?? config;
        var stats = CharacterStats.GetBaseStatsForClassHeuristic((Job)((uint)Job.CRP + recipe.CraftType.RowId));
        stats.AddConsumables(new(consumables.RequiredFood, consumables.RequiredFoodHQ), new(consumables.RequiredPotion, consumables.RequiredPotionHQ), CharacterInfo.FCCraftsmanshipParam);
        var craft = Crafting.BuildCraftStateForRecipe(stats, (Job)((uint)Job.CRP + recipe.CraftType.RowId), recipe);
        if (config.DrawSolver(craft))
        {
            P.Config.RecipeConfigs[selectedListItem] = config;
            P.Config.Save();
        }
        
        ImGuiEx.TextV("Requirements:".Loc());
        ImGui.SameLine();
        using var style = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, ImGui.GetStyle().ItemSpacing.Y));
        ImGui.SameLine(137.6f.Scale());
        ImGui.TextWrapped("Difficulty: ?? | Durability: ?? | Quality: ??".Loc(craft.CraftProgress, craft.CraftDurability, craft.CraftCollectible ? craft.CraftQualityMin3 : craft.CraftQualityMax));
        ImGuiComponents.HelpMarker("Shows the crafting requirements: Progress needed to complete the craft, how much Durability the recipe has, and Quality target required to reach the highest Quality level (In case of a Collectible). Use this information to select an appropriate macro, if desired.".Loc());

        ImGui.Checkbox("Assume Max Starting Quality (for simulator)".Loc(), ref hqSim);

        var solverHint = Simulator.SimulatorResult(recipe, config, craft, out var hintColor, out var solverTooltip, hqSim);
        if (!recipe.IsExpert)
        {
            ImGuiEx.TextWrapped(hintColor, solverHint);
            if (solverTooltip.Length > 0)
                ImGuiEx.Tooltip(solverTooltip);
        }
        else
            ImGuiEx.TextWrapped(SharedText.RunInSimulatorForResults.Loc());
    }

    // 每幀都會呼叫：查表分組本身是 IList，走索引不配置列舉器。
    private static int CountSameResult(IEnumerable<Recipe> recipes, uint resultItemId)
    {
        var n = 0;
        if (recipes is IList<Recipe> list)
        {
            for (var i = 0; i < list.Count; i++)
                if (list[i].ItemResult.RowId == resultItemId) n++;
            return n;
        }
        foreach (var r in recipes)
            if (r.ItemResult.RowId == resultItemId) n++;
        return n;
    }

    private void DrawRecipeSettingsHeader()
    {
        if (!RenameMode)
        {
            if (IconButtons.IconTextButton(FontAwesomeIcon.Pen, $"{SelectedList.Name.Replace($"%", "%%")}"))
            {
                newName = SelectedList.Name;
                RenameMode = true;
            }
        }
        else
        {
            if (ImGui.InputText("###RenameMode", ref newName, 200, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                if (newName.Length > 0)
                {
                    SelectedList.Name = newName;
                    P.Config.Save();
                }
                RenameMode = false;
            }
        }
    }

    public void Dispose()
    {
        source.Cancel();
        nqCheck.Dispose();
        RecipeSelector.ItemAdded -= RefreshTable;
        RecipeSelector.ItemDeleted -= RefreshTable;
        RecipeSelector.ItemSkipTriggered -= RefreshTable;
    }
}

internal class RecipeSelector : ItemSelector<ListItem>
{
    // OtterGui's ItemSelector<T> dropped the built-in ItemAdded/ItemDeleted/
    // ItemSkipTriggered events (and the "out bool changes" OnDraw signature)
    // when it migrated to Dalamud.Bindings.ImGui; re-implement them locally so
    // ListEditor can still refresh its table on add/delete/skip-toggle.
    public event EventHandler<bool>? ItemAdded;
    public event EventHandler<bool>? ItemDeleted;
    public event EventHandler<bool>? ItemSkipTriggered;

    // OtterGui's ItemSelector<T>.Items went from a public field to a protected
    // one, and Current's setter went from public to private, when it migrated
    // to Dalamud.Bindings.ImGui. Re-expose both publicly here so ListEditor
    // (a sibling, not derived, class) can keep reading/mutating them directly.
    public new IList<ListItem> Items => base.Items;

    // Items is now a readonly field on the base class (was a mutable public
    // field before), so wholesale reassignment is no longer possible; mutate
    // contents in place instead.
    public void ReplaceItems(IEnumerable<ListItem> newItems)
    {
        Items.Clear();
        foreach (var item in newItems)
            Items.Add(item);
    }

    public new ListItem? Current
    {
        get => base.Current;
        set
        {
            if (value != null)
                SetCurrent(value);
        }
    }

    public float maxSize = 100;

    private readonly NewCraftingList List;

    public RecipeSelector(int list)
        : base(
            P.Config.NewCraftingLists.First(x => x.ID == list).Recipes.Distinct().ToList(),
            Flags.Add | Flags.Delete | Flags.Move)
    {
        List = P.Config.NewCraftingLists.First(x => x.ID == list);
    }

    protected override bool Filtered(int idx)
    {
        return false;
    }

    protected override bool OnAdd(string name)
    {
        if (name.Trim().All(char.IsDigit))
        {
            var id = Convert.ToUInt32(name);
            if (LuminaSheets.RecipeSheet.Values.Any(x => x.ItemResult.RowId == id))
            {
                var recipe = LuminaSheets.RecipeSheet.Values.First(x => x.ItemResult.RowId == id);
                if (recipe.Number == 0) return false;
                if (List.Recipes.Any(x => x.ID == recipe.RowId))
                {
                    List.Recipes.First(x => x.ID == recipe.RowId).Quantity += 1;
                }
                else
                {
                    List.Recipes.Add(new ListItem() { ID = recipe.RowId, Quantity = 1 });
                }

                if (!Items.Any(x => x.ID == recipe.RowId)) Items.Add(List.Recipes.First(x => x.ID == recipe.RowId));
            }
        }
        else
        {
            if (LuminaSheets.RecipeSheet.Values.FindFirst(
                    x => x.ItemResult.Value.Name.ToDalamudString().ToString().Equals(name, StringComparison.CurrentCultureIgnoreCase),
                    out var recipe))
            {
                if (recipe.Number == 0) return false;
                if (List.Recipes.Any(x => x.ID == recipe.RowId))
                {
                    List.Recipes.First(x => x.ID == recipe.RowId).Quantity += 1;
                }
                else
                {
                    List.Recipes.Add(new ListItem() { ID = recipe.RowId, Quantity = 1 });
                }

                if (!Items.Any(x => x.ID == recipe.RowId)) Items.Add(List.Recipes.First(x => x.ID == recipe.RowId));
            }
        }

        P.Config.Save();
        ItemAdded?.Invoke(this, true);

        return true;
    }

    protected override bool OnDelete(int idx)
    {
        var ItemId = Items[idx];
        List.Recipes.Remove(ItemId);
        Items.RemoveAt(idx);
        P.Config.Save();
        ItemDeleted?.Invoke(this, true);
        return true;
    }

    protected override bool OnDraw(int idx)
    {
        var ItemId = Items[idx];
        var itemCount = ItemId.Quantity;
        var yield = LuminaSheets.RecipeSheet[ItemId.ID].AmountResult * itemCount;

        // 顯示成品目前持有數(含僱員,走 AllaganTools 快取),避免重複製作。
        var resultItemId = LuminaSheets.RecipeSheet[ItemId.ID].ItemResult.RowId;
        var owned = CraftingListUI.NumberOfIngredient(resultItemId);
        if (RetainerInfo.ATools)
            owned += RetainerInfo.GetRetainerItemCount(resultItemId);

        var rowText = RowTextFor(idx, ItemId.ID.NameOfRecipe(), itemCount, yield, owned);
        var label = rowText.Label;
        maxSize = ImGui.CalcTextSize(label).X > maxSize ? ImGui.CalcTextSize(label).X : maxSize;

        if (ItemId.ListItemOptions is null)
        {
            ItemId.ListItemOptions = new();
            P.Config.Save();
        }

        // 與 using ImRaii.PushColor 相同（推一個、離開時彈一個），每列少配置一個 Raii 物件；
        // 沒登記進 ImRaii 的顏色堆疊只影響 ImRaii.DefaultColors，Artisan 沒有用到它。
        ImGui.PushStyleColor(ImGuiCol.Text, itemCount == 0 || ItemId.ListItemOptions.Skipping ? ImGuiColors.DalamudRed : ImGuiColors.DalamudWhite);
        try
        {
            var res = ImGui.Selectable(label, idx == CurrentIdx);
            ImGuiEx.Tooltip("Right click for options.".Loc());
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                ImGui.OpenPopup(rowText.PopupId);

            using (var popup = ImRaii.Popup(rowText.PopupId))
            {
                if (popup)
                {
                    if (ImGui.Selectable(ItemId.ListItemOptions.Skipping ? "Enable this recipe".Loc() : "Skip this recipe".Loc()))
                    {
                        ItemId.ListItemOptions.Skipping = !ItemId.ListItemOptions.Skipping;
                        ItemSkipTriggered?.Invoke(this, true);
                        P.Config.Save();
                    }

                    var resultId = LuminaSheets.RecipeSheet[ItemId.ID].ItemResult.RowId;
                    var resultName = LuminaSheets.RecipeSheet[ItemId.ID].ItemResult.Value.Name.ToDalamudString().ToString();
                    IngredientTable.DrawSearchItem(resultId, resultName);
                    IngredientTable.DrawItemVendorLookup(resultId, resultName);
                    IngredientTable.DrawMonsterLootLookup(resultId, resultName);
                    IngredientTable.DrawMarketBoardLookup(resultId, resultName);
                }
            }

            return res;
        }
        finally
        {
            ImGui.PopStyleColor();
        }
    }

    protected override bool OnMove(int idx1, int idx2)
    {
        List.Recipes.Move(idx1, idx2);
        Items.Move(idx1, idx2);
        P.Config.Save();
        return true;
    }

    private sealed class RowText
    {
        public string? Name;
        public int Count, Yield, Owned;
        public string Label = string.Empty;
        public string PopupId = string.Empty;
    }

    private readonly List<RowText> rowTexts = new();

    // 每幀路徑:這一列的標籤只由列號、成品名、數量、產量、持有數決定,五個都沒變就沿用上一次組好的字串。
    private RowText RowTextFor(int idx, string name, int itemCount, int yield, int owned)
    {
        while (rowTexts.Count <= idx)
            rowTexts.Add(new RowText { PopupId = $"RecipeSelectorContextMenu{rowTexts.Count}" });

        var row = rowTexts[idx];
        if (row.Name != name || row.Count != itemCount || row.Yield != yield || row.Owned != owned)
        {
            row.Name = name;
            row.Count = itemCount;
            row.Yield = yield;
            row.Owned = owned;
            row.Label = $"{idx + 1}. {name} x{itemCount}{(yield != itemCount ? " (?? total)".Loc(yield) : string.Empty)}{" [have ??]".Loc(owned)}";
        }

        return row;
    }
}

internal class ListFolders : ItemSelector<NewCraftingList>
{
    public ListFolders()
        : base(P.Config.NewCraftingLists, Flags.Add | Flags.Delete | Flags.Move | Flags.Filter | Flags.Duplicate)
    {
        CurrentIdx = -1;
    }

    protected override string DeleteButtonTooltip()
    {
        return "Permanently delete this crafting list.\nHold Ctrl + Click.\nThis cannot be undone.".Loc();
    }

    protected override bool Filtered(int idx)
    {
        return Filter.Length != 0 && !Items[idx].Name.Contains(
                   Filter,
                   StringComparison.InvariantCultureIgnoreCase);
    }

    protected override bool OnAdd(string name)
    {
        var list = new NewCraftingList { Name = name };
        list.SetID();
        list.Save(true);

        return true;
    }

    protected override bool OnDelete(int idx)
    {
        if (P.ws.Windows.FindFirst(
                x => x.WindowName.Contains(CraftingListUI.selectedList.ID.ToString()) && x.GetType() == typeof(ListEditor),
                out var window))
        {
            P.ws.RemoveWindow(window);
        }

        P.Config.NewCraftingLists.RemoveAt(idx);
        P.Config.Save();

        if (!CraftingListUI.Processing)
            CraftingListUI.selectedList = new NewCraftingList();
        return true;
    }

    protected override bool OnDraw(int idx)
    {
        if (CraftingListUI.Processing && CraftingListUI.selectedList.ID == P.Config.NewCraftingLists[idx].ID)
            ImGui.BeginDisabled();

        using var id = ImRaii.PushId(idx);
        var selected = ImGui.Selectable($"{P.Config.NewCraftingLists[idx].Name} (ID: {P.Config.NewCraftingLists[idx].ID})", idx == CurrentIdx);
        if (selected)
        {
            if (!P.ws.Windows.Any(x => x.WindowName.Contains(P.Config.NewCraftingLists[idx].ID.ToString())))
            {
                Interface.SetupValues();
                ListEditor editor = new(P.Config.NewCraftingLists[idx].ID);
            }
            else
            {
                P.ws.Windows.FindFirst(
                    x => x.WindowName.Contains(P.Config.NewCraftingLists[idx].ID.ToString()),
                    out var window);
                window.BringToFront();
            }

            if (!CraftingListUI.Processing)
                CraftingListUI.selectedList = P.Config.NewCraftingLists[idx];
        }

        if (!CraftingListUI.Processing)
        {
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                if (CurrentIdx == idx)
                {
                    CurrentIdx = -1;
                    CraftingListUI.selectedList = new NewCraftingList();
                }
                else
                {
                    CurrentIdx = idx;
                    CraftingListUI.selectedList = P.Config.NewCraftingLists[idx];
                }
            }
        }

        if (CraftingListUI.Processing && CraftingListUI.selectedList.ID == P.Config.NewCraftingLists[idx].ID)
            ImGui.EndDisabled();

        return selected;
    }

    protected override bool OnDuplicate(string name, int idx)
    {
        var baseList = P.Config.NewCraftingLists[idx];
        NewCraftingList newList = new NewCraftingList();
        newList = baseList.JSONClone();
        newList.Name = name;
        newList.SetID();
        newList.Save();
        return true;
    }

    protected override bool OnMove(int idx1, int idx2)
    {
        P.Config.NewCraftingLists.Move(idx1, idx2);
        return true;
    }
}