using Artisan.Autocraft;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Artisan.UI;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.LanguageHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Artisan.CraftingLists
{
    /// <summary>
    /// 製作清單碰到「素材不夠」時，先把缺的、自己做得出來的中間素材插進清單目前位置再繼續。
    /// </summary>
    /// <remarks>
    /// 契約：全部只在遊戲主執行緒上呼叫（<see cref="CraftingListFunctions.ProcessList"/> 由視窗繪製每幀呼叫）。
    /// 插進來的項目走跟清單項目完全相同的流程（換職業、消耗品、解算器、簡易製作）；它們不在清單的
    /// Recipes 裡，消耗品與解算器因此用全域配方設定。插入的永遠是目前索引開始的一段連續區間。
    /// </remarks>
    internal static class ListPrecraft
    {
        /// <summary>同一個配方在一輪清單裡最多補幾次；第一次做壞（失敗沒產出）還有一次機會，之後照原本跳過。</summary>
        private const int MaxRoundsPerRecipe = 2;

        private static int regionEnd;
        private static uint regionParent;
        private static readonly Dictionary<uint, int> rounds = new();
        // 插入區間每一項各自的「用簡易製作」旗標，對應 ExpandedList[regionEnd - Count, regionEnd)。
        // 逐項記而不是按配方記：同一個配方在別次插入可能要求一般製作。
        private static readonly List<bool> regionQuick = new();
        private static readonly ListItemOptions QuickOptions = new() { NQOnly = true };

        // 「整份清單一起規劃」：插入區間是為了清單剩下的全部項目，不屬於單一配方。
        private static bool regionWholeList;
        // 這一輪清單做過整份規劃、而且當時 Paused 的變動次數：之後暫停再開始（次數變了）就重算。
        private static bool wholeListPlanned;
        private static int plannedPausedChanges;
        // 「不能簡易製作、改用一般製作」每個配方每輪清單只在聊天欄說一次。
        private static readonly HashSet<uint> quickFallbackNoticed = new();
        // 先做素材的背包不夠：提示音／TataruPraise 每次不夠只響一次，下一次順利插入才重新算。
        private static bool slotNoticeSent;

        internal static void Reset()
        {
            regionEnd = 0;
            regionParent = 0;
            rounds.Clear();
            regionQuick.Clear();
            regionWholeList = false;
            wholeListPlanned = false;
            plannedPausedChanges = 0;
            quickFallbackNoticed.Clear();
            slotNoticeSent = false;
        }

        internal static bool IsPrecraftEntry(int index) => index < regionEnd;

        /// <summary>目前這段插入區間是為了哪個配方（最外層）；不在插入區間、或是整份清單一起規劃的區間時回 0。</summary>
        internal static uint ParentOf(int index) => IsPrecraftEntry(index) && !regionWholeList ? regionParent : 0;

        /// <summary>目前在「整份清單一起規劃」插入的素材區間裡。</summary>
        internal static bool IsWholeListEntry(int index) => IsPrecraftEntry(index) && regionWholeList;

        /// <summary>清單項目自己的選項優先；插入、不在清單裡的配方回 null（＝一般製作）或簡易製作選項。</summary>
        internal static ListItemOptions? OptionsFor(NewCraftingList list, uint recipeId, int index)
        {
            var item = list.Recipes.FirstOrDefault(x => x.ID == recipeId);
            if (item != null)
                return item.ListItemOptions;
            return IsQuickEntry(index) ? QuickOptions : null;
        }

        private static bool IsQuickEntry(int index)
        {
            var offset = index - (regionEnd - regionQuick.Count);
            return offset >= 0 && offset < regionQuick.Count && regionQuick[offset];
        }

        /// <summary>從 <paramref name="index"/> 起、同一個配方連續幾項。</summary>
        internal static int ContiguousRun(NewCraftingList list, int index)
        {
            var l = list.ExpandedList;
            if (index < 0 || index >= l.Count)
                return 0;
            var id = l[index];
            var n = 0;
            while (index + n < l.Count && l[index + n] == id)
                n++;
            return n;
        }

        /// <summary>插入區間內、從 <paramref name="index"/> 起同一個配方、同一種做法還要做幾項（不越過區間尾）。</summary>
        internal static int PrecraftRun(NewCraftingList list, int index)
        {
            var n = Math.Min(ContiguousRun(list, index), Math.Max(0, regionEnd - index));
            var quick = IsQuickEntry(index);
            var k = 0;
            while (k < n && IsQuickEntry(index + k) == quick)
                k++;
            return k;
        }

        /// <summary>
        /// 試著為 <paramref name="parent"/> 補素材：成功＝已插入、回 true（呼叫端本幀直接 return，下一幀開始做第一項）；
        /// 回 false＝補不了，呼叫端照原本的「素材不足、跳過」處理。
        /// </summary>
        internal static bool TryInsert(NewCraftingList list, Recipe parent, bool parentQuick, int index)
        {
            try
            {
                return TryInsertCore(list, parent, parentQuick, index);
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, $"[Artisan][先做素材] 規劃 {parent.RowId} 的素材時出錯，照原本跳過");
                return false;
            }
        }

        private static bool TryInsertCore(NewCraftingList list, Recipe parent, bool parentQuick, int index)
        {
            var parentName = parent.RowId.NameOfRecipe();
            var used = rounds.GetValueOrDefault(parent.RowId);
            if (used >= MaxRoundsPerRecipe)
            {
                Svc.Log.Information($"[Artisan][先做素材] {parentName} 這一輪已經補過 {used} 次素材仍然不夠，照原本跳過。");
                return false;
            }

            var run = ContiguousRun(list, index);
            if (run < 1)
                return false;

            var parentBlocked = WhyParentBlocked(parent, CharacterInfo.JobID);
            if (parentBlocked != null)
            {
                Svc.Log.Information($"[Artisan][先做素材] {parentName} 缺素材，但素材補齊了也做不了（{parentBlocked}），不先做素材；照原本跳過。");
                return false;
            }

            var reasons = new Dictionary<uint, string>();
            var parentModel = ToModel(parent, parentQuick);
            var plan = PrecraftPlanner.Plan(parentModel, run, Have, (item, nq) => FindRecipe(list, item, nq, reasons), out var blocking);
            rounds[parent.RowId] = used + 1;

            if (plan == null || plan.Steps.Count == 0)
            {
                var why = blocking == 0 ? "" : $"{blocking.NameOfItem()}（{reasons.GetValueOrDefault(blocking, "背包裡的不夠，也沒有自己能做的配方")}）";
                Svc.Log.Information($"[Artisan][先做素材] {parentName} 缺素材，但沒辦法自己補齊：{why}；照原本跳過。");
                return false;
            }

            var entries = new List<uint>();
            var flags = new List<bool>();
            foreach (var step in plan.Steps)
            {
                entries.AddRange(Enumerable.Repeat(step.RecipeId, step.Crafts));
                var quick = step.Quick && !list.Recipes.Any(x => x.ID == step.RecipeId);
                flags.AddRange(Enumerable.Repeat(quick, step.Crafts));
            }

            list.ExpandedList.InsertRange(index, entries);
            if (index < regionEnd)
            {
                var offset = Math.Clamp(index - (regionEnd - regionQuick.Count), 0, regionQuick.Count);
                regionQuick.InsertRange(offset, flags);
                regionEnd += entries.Count;
            }
            else
            {
                regionQuick.Clear();
                regionQuick.AddRange(flags);
                regionEnd = index + entries.Count;
                regionParent = parent.RowId;
                regionWholeList = false;
            }

            var summary = string.Join("、", plan.Steps.Select(s => $"{s.RecipeId.NameOfRecipe()}×{s.Crafts}{(s.Quick ? "（簡易製作）" : "")}"));
            Svc.Log.Information($"[Artisan][先做素材] {parentName} 缺素材，先做：{summary}；補完可做 {plan.ParentCrafts}/{run} 份（第 {used + 1} 次）。");
            return true;
        }

        /// <summary>
        /// 「缺的素材用簡易製作」開著時取代 <see cref="TryInsert"/>：看過清單從 <paramref name="index"/> 起剩下的全部項目，
        /// 各項缺的中間素材合併成一份插在目前位置（還沒做的舊插入項目先拿掉）。
        /// 回 true＝清單已改或已暫停，呼叫端本幀 return；回 false＝補不了，清單沒動，呼叫端照原本跳過。
        /// </summary>
        internal static bool TryPlanAll(NewCraftingList list, int index)
        {
            try
            {
                return TryPlanAllCore(list, index, resumed: false);
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "[Artisan][先做素材] 整份清單規劃素材時出錯，照原本跳過");
                return false;
            }
        }

        /// <summary>做過整份規劃後清單暫停又再開始：拿掉還沒做的插入項目、照現在的背包重算。回 true＝清單改了或又暫停了。</summary>
        internal static bool ReplanAfterResume(NewCraftingList list, int index)
        {
            if (!wholeListPlanned || CraftingListFunctions.PausedChanges == plannedPausedChanges)
                return false;
            wholeListPlanned = false;
            try
            {
                return TryPlanAllCore(list, index, resumed: true);
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "[Artisan][先做素材] 暫停後重算整份清單的素材時出錯，照現有清單繼續");
                return false;
            }
        }

        private static bool TryPlanAllCore(NewCraftingList list, int index, bool resumed)
        {
            var l = list.ExpandedList;
            var sheet = LuminaSheets.RecipeSheet;
            if (index < 0 || index >= l.Count || sheet == null)
                return false;

            var current = l[index];
            var used = rounds.GetValueOrDefault(current);
            if (!resumed && used >= MaxRoundsPerRecipe)
            {
                Svc.Log.Information($"[Artisan][先做素材] {current.NameOfRecipe()} 這一輪已經補過 {used} 次素材仍然不夠，照原本跳過。");
                return false;
            }

            var stale = index < regionEnd ? regionEnd - index : 0;
            var job = CharacterInfo.JobID;
            var runs = new List<PrecraftListRun>();
            var runIds = new List<uint>();
            var excluded = new List<string>();
            for (var i = index + stale; i < l.Count;)
            {
                var id = l[i];
                var n = 1;
                while (i + n < l.Count && l[i + n] == id)
                    n++;
                i += n;

                if (!sheet.TryGetValue(id, out var r) || r.Number == 0)
                    continue;
                var blocked = WhyParentBlocked(r, job) ?? SecretBookMissing(r);
                if (blocked != null)
                {
                    excluded.Add($"{id.NameOfRecipe()}（{blocked}）");
                    continue;
                }

                var row = list.Recipes.FirstOrDefault(x => x.ID == id);
                var quick = (row?.ListItemOptions?.NQOnly ?? false) && r.CanQuickSynth && P.ri.HasRecipeCrafted(id);
                int? skipAt = list.SkipIfEnough ? SkipThreshold(list, r) : null;
                runs.Add(new PrecraftListRun(ToModel(r, quick), n, !quick && WantsHqMaterials(r), skipAt));
                runIds.Add(id);
            }

            var reasons = new Dictionary<uint, string>();
            var normalWhy = new Dictionary<uint, PrecraftNormalWhy>();
            var plan = PrecraftPlanner.PlanList(runs, Have, (item, nq, hq) => FindRecipe(list, item, nq, reasons, true, hq, normalWhy));
            var trigger = resumed ? "清單暫停後再開始，重算" : $"{current.NameOfRecipe()} 缺素材";
            var head = $"[Artisan][先做素材] 整份清單一起規劃（{trigger}；從第 {index + 1}/{l.Count} 件起看過 {runs.Count} 段）";
            var coverage = DescribeCoverage(runs, runIds, plan, reasons, excluded);

            if (plan.Steps.Count == 0)
            {
                var cyclic = plan.Cyclic ? "素材之間有循環、排不出順序；" : "";
                if (!resumed)
                {
                    rounds[current] = used + 1;
                    Svc.Log.Information($"{head}：{cyclic}沒有能先做的素材，{current.NameOfRecipe()} 照原本跳過。{coverage}");
                    return false;
                }
                DropStale(l, index, stale);
                Svc.Log.Information($"{head}：{cyclic}不用再先做素材（拿掉還沒做的 {stale} 件插入項目）。{coverage}");
                return stale > 0;
            }

            var steps = string.Join("、", plan.Steps.Select(s => DescribeStep(s, normalWhy)));

            // 一次補齊會先佔格子：素材整批＋接著那段成品放不下就整批不插、先停下（與「背包剩 N 格就暫停」同一條線：不吃保留的格數）。
            var reserve = Math.Max(0, P.Config.ListPauseAtFreeSlots);
            var next = PrecraftPlanner.NextCraftedRun(plan);
            var nextCrafts = next < 0 ? Array.Empty<(uint, bool, int)>() : new[] { (runIds[next], runs[next].Recipe.Quick, plan.RunCrafts[next]) };
            var est = ListInventorySlots.ComputePrecraft(plan.Steps.Select(s => (s.RecipeId, s.Quick, s.Crafts)), nextCrafts);
            var nextName = next < 0 ? "" : $"（{runIds[next].NameOfRecipe()}×{plan.RunCrafts[next]}）";
            var bag = est.Known
                ? $"背包：素材要 {est.Materials} 格、接著的成品{nextName}要 {est.Products} 格、空 {est.Free} 格、保留 {reserve} 格"
                : "背包讀不到、沒預估格數";
            var shortBy = est.Known ? InventorySlotRules.PrecraftShortBy(est.Materials, est.Products, est.Free, reserve) : 0;
            if (shortBy > 0)
            {
                Svc.Log.Information($"{head}：先做 {steps}；{bag}，差 {shortBy} 格，暫停清單（這批還沒插入）。{coverage}");
                wholeListPlanned = true;
                plannedPausedChanges = CraftingListFunctions.PausedChanges;
                // 同一次不夠只響聲／請塔塔露一次（AutoRetainer 收完僱員恢復清單後會馬上再停）；聊天每次停都說。
                if (!slotNoticeSent)
                    Endurance.NotifyForcedStop("先做素材要的背包格數不夠");
                slotNoticeSent = true;
                ProcessingWindow.PauseList();
                Svc.Chat.PrintError("[Artisan] " + "Your bag has only ?? free slot(s): the missing materials need ?? and the products right after them need ?? (?? kept free by your pause setting), so the crafting list has been paused before making the materials. Free up ?? more slot(s), then press Resume to plan again.".Loc(est.Free, est.Materials, est.Products, reserve, shortBy));
                return true;
            }
            slotNoticeSent = false;

            DropStale(l, index, stale);
            var entries = new List<uint>();
            var flags = new List<bool>();
            foreach (var step in plan.Steps)
            {
                entries.AddRange(Enumerable.Repeat(step.RecipeId, step.Crafts));
                var quick = step.Quick && !list.Recipes.Any(x => x.ID == step.RecipeId);
                flags.AddRange(Enumerable.Repeat(quick, step.Crafts));
            }
            l.InsertRange(index, entries);
            regionQuick.Clear();
            regionQuick.AddRange(flags);
            regionEnd = index + entries.Count;
            regionParent = 0;
            regionWholeList = true;
            wholeListPlanned = true;
            plannedPausedChanges = CraftingListFunctions.PausedChanges;
            if (!resumed)
                rounds[current] = used + 1;

            foreach (var step in plan.Steps)
            {
                if (step.Quick || normalWhy.GetValueOrDefault(step.RecipeId) != PrecraftNormalWhy.NotQuickable || !quickFallbackNoticed.Add(step.RecipeId))
                    continue;
                var why = sheet.TryGetValue(step.RecipeId, out var r) && !r.CanQuickSynth
                    ? "this recipe can't be made with Quick Synthesis".Loc()
                    : "you haven't crafted it yet, and the game only allows Quick Synthesis for recipes you have crafted before".Loc();
                Svc.Chat.Print("[Artisan] " + "Missing material ?? can't use Quick Synthesis (??), so it will be crafted normally.".Loc(step.RecipeId.NameOfRecipe(), why));
            }

            Svc.Log.Information($"{head}：先做 {steps}（共 {entries.Count} 件）；{bag}。{coverage}");
            ListConsumableForecast.CheckAndNotify(list, index, resumed ? "暫停後重算素材" : "整份清單規劃素材後");
            return true;
        }

        // 拿掉 [index, index+count) 這些還沒做的舊插入項目；之前已做完的不動。
        private static void DropStale(List<uint> l, int index, int count)
        {
            if (count <= 0)
                return;
            l.RemoveRange(index, count);
            var keep = Math.Max(0, regionQuick.Count - count);
            regionQuick.RemoveRange(keep, regionQuick.Count - keep);
            regionEnd = index;
        }

        /// <summary>簡易製作只出 NQ：收藏品、有必要品質、專家配方的素材照舊一般製作。</summary>
        private static bool WantsHqMaterials(Recipe r)
            => r.IsExpert || r.RequiredQuality > 0 || (r.ItemResult.ValueNullable?.AlwaysCollectable ?? false);

        private static unsafe string? SecretBookMissing(Recipe r)
        {
            if (r.SecretRecipeBook.RowId == 0)
                return null;
            var ps = PlayerState.Instance();
            return ps == null || !ps->IsSecretRecipeBookUnlocked(r.SecretRecipeBook.RowId) ? "還沒讀過需要的秘笈" : null;
        }

        // 與清單「已經夠了就跳過」的門檻同一種算法。
        private static int SkipThreshold(NewCraftingList list, Recipe r)
        {
            var product = r.ItemResult.RowId;
            var mats = CraftingListFunctions.Materials;
            if (mats != null && !list.SkipLiteral && mats.TryGetValue(product, out var m))
                return m;
            var sheet = LuminaSheets.RecipeSheet!;
            return list.ExpandedList.Count(x => sheet.TryGetValue(x, out var y) && y.ItemResult.RowId == product) * r.AmountResult;
        }

        private static string DescribeStep(PrecraftListStep s, Dictionary<uint, PrecraftNormalWhy> normalWhy)
        {
            var name = $"{s.RecipeId.NameOfRecipe()}×{s.Crafts}";
            if (s.Quick)
            {
                var batches = PrecraftPlanner.QuickSynthBatches(s.Crafts);
                return batches.Count > 1 ? $"{name}（簡易製作，分 {batches.Count} 次：{string.Join("＋", batches)}）" : $"{name}（簡易製作）";
            }
            var why = normalWhy.GetValueOrDefault(s.RecipeId) switch
            {
                PrecraftNormalWhy.WantsHq => "給要高品質素材的項目",
                PrecraftNormalWhy.ListRow => "清單裡這個配方設定成一般製作",
                PrecraftNormalWhy.NotQuickable => "不能簡易製作或還沒做過",
                _ => "",
            };
            return why.Length > 0 ? $"{name}（一般製作：{why}）" : $"{name}（一般製作）";
        }

        private static string DescribeCoverage(List<PrecraftListRun> runs, List<uint> runIds, PrecraftListPlan plan,
            Dictionary<uint, string> reasons, List<string> excluded)
        {
            var parts = new List<string>();
            var shortRuns = new List<string>();
            var skipped = new List<string>();
            var hq = new List<string>();
            for (var i = 0; i < runs.Count; i++)
            {
                var name = runIds[i].NameOfRecipe();
                if (runs[i].WantsHq)
                    hq.Add(name);
                if (plan.RunSkipped[i])
                    skipped.Add(name);
                else if (plan.RunCrafts[i] < runs[i].Crafts)
                {
                    var b = plan.RunBlocking[i];
                    var why = b == 0 ? "" : $"，缺 {b.NameOfItem()}：{reasons.GetValueOrDefault(b, "背包裡的不夠，也沒有自己能做的配方")}";
                    shortRuns.Add($"{name} {plan.RunCrafts[i]}/{runs[i].Crafts}{why}");
                }
            }
            parts.Add(shortRuns.Count == 0 ? "各段都補得齊" : $"補不齊：{string.Join("；", shortRuns)}");
            if (skipped.Count > 0)
                parts.Add($"已經夠了會跳過：{string.Join("、", skipped)}");
            if (hq.Count > 0)
                parts.Add($"要高品質素材（缺的照舊一般製作）：{string.Join("、", hq)}");
            if (excluded.Count > 0)
                parts.Add($"做不了、不規劃：{string.Join("、", excluded)}");
            return string.Join("；", parts) + "。";
        }

        private static PrecraftRecipe ToModel(Recipe r, bool quick)
            => new(r.RowId, r.ItemResult.RowId, r.AmountResult,
                r.Ingredients().Where(x => x.Amount > 0 && x.Item.RowId != 0)
                    .Select(x => new PrecraftIngredient(x.Item.RowId, x.Amount)).ToList(),
                quick);

        // 與 CheckForIngredients 同一種數法（含裝備中與裝備箱），只是 NQ／HQ 分開。
        private static unsafe (int Nq, int Hq) Have(uint itemId)
        {
            var inv = InventoryManager.Instance();
            if (inv == null)
                return (0, 0);
            return (inv->GetInventoryItemCount(itemId), inv->GetInventoryItemCount(itemId, true));
        }

        /// <param name="normalWhy">整份規劃用：選了一般製作的配方 → 原因。</param>
        private static PrecraftRecipe? FindRecipe(NewCraftingList list, uint itemId, bool nqOnly, Dictionary<uint, string> reasons,
            bool quickOption = false, bool wantsHq = false, Dictionary<uint, PrecraftNormalWhy>? normalWhy = null)
        {
            var candidates = RecipesFor(itemId);
            if (candidates.Count == 0)
            {
                reasons[itemId] = "不是製作得出來的道具";
                return null;
            }

            var current = CharacterInfo.JobID;
            string? lastReason = null;
            // 清單裡已有的配方優先（沿用使用者對它的設定），再來是目前職業（少換一次套裝）。
            foreach (var r in candidates
                         .OrderByDescending(x => list.Recipes.Any(y => y.ID == x.RowId))
                         .ThenByDescending(x => (Job)(x.CraftType.RowId + 8) == current))
            {
                var why = WhyNotCraftable(r, current);
                if (why != null)
                {
                    lastReason = why;
                    continue;
                }

                var inList = list.Recipes.FirstOrDefault(x => x.ID == r.RowId);
                var canQuick = r.CanQuickSynth && P.ri.HasRecipeCrafted(r.RowId);
                bool? rowNqOnly = inList != null ? inList.ListItemOptions?.NQOnly ?? false : null;
                var mode = PrecraftPlanner.ChooseMode(canQuick, rowNqOnly, nqOnly, wantsHq, quickOption, out var normal);

                if (mode == PrecraftMode.Impossible)
                {
                    lastReason = inList != null ? "清單裡這個配方設定成一般製作，做出來不保證是 NQ，簡易製作用不了" : "這個配方還不能簡易製作，做出來不保證是 NQ";
                    continue;
                }

                if (mode == PrecraftMode.Normal && normalWhy != null)
                    normalWhy[r.RowId] = normal;
                return ToModel(r, mode == PrecraftMode.Quick);
            }

            reasons[itemId] = lastReason ?? "沒有能用的配方";
            return null;
        }

        private static unsafe string? WhyNotCraftable(Recipe r, Job current)
        {
            if (r.Number == 0)
                return "宇宙探索配方";
            if (r.IsSpecializationRequired)
                return "要專家才能做";

            var job = (Job)(r.CraftType.RowId + 8);
            // 比清單本身寬限 5 級更嚴：自動插進來的製作要能穩定做成，不然失敗會白白吃掉素材。
            var need = r.RecipeLevelTable.ValueNullable?.ClassJobLevel ?? byte.MaxValue;
            var lv = CharacterInfo.JobLevel(job);
            if (lv < need)
                return $"{JobDisplay.Name(job)} 等級 {lv} 未達配方等級 {need}";

            if (r.SecretRecipeBook.RowId != 0)
            {
                var ps = PlayerState.Instance();
                if (ps == null || !ps->IsSecretRecipeBookUnlocked(r.SecretRecipeBook.RowId))
                    return "還沒讀過需要的秘笈";
            }

            return WhyCannotEquipOrSwitch(r, job, current);
        }

        /// <summary>
        /// 清單之後輪到父配方本身時會擋下的條件（換職業、裝備必要道具、等級寬限 5 級），提前判；
        /// 秘笈在呼叫 TryInsert 之前就判過了。
        /// </summary>
        private static string? WhyParentBlocked(Recipe parent, Job current)
        {
            var job = (Job)(parent.CraftType.RowId + 8);
            var need = parent.RecipeLevelTable.ValueNullable?.ClassJobLevel;
            if (need != null)
            {
                var lv = CharacterInfo.JobLevel(job);
                if (lv < need.Value - 5)
                    return $"{JobDisplay.Name(job)} 等級 {lv} 比配方等級 {need.Value} 低超過 5 級";
            }
            return WhyCannotEquipOrSwitch(parent, job, current);
        }

        private static string? WhyCannotEquipOrSwitch(Recipe r, Job job, Job current)
        {
            if (r.ItemRequired.RowId != 0 && !PreCrafting.CanEquipItem(r.ItemRequired.RowId))
                return $"需要裝備 {r.ItemRequired.RowId.NameOfItem()}，但身上、背包、兵裝庫的主手與手部欄都沒有";

            if (job != current && !HasGearset(job))
                return $"沒有 {JobDisplay.Name(job)} 的套裝";

            return null;
        }

        private static unsafe bool HasGearset(Job job)
        {
            var gearsets = RaptureGearsetModule.Instance();
            if (gearsets == null)
                return false;
            foreach (ref var gs in gearsets->Entries)
            {
                if ((Job)gs.ClassJob == job && gearsets->IsValidGearset(gs.Id))
                    return true;
            }
            return false;
        }

        private sealed class ByResult(Dictionary<uint, Recipe>? source, Dictionary<uint, List<Recipe>> map)
        {
            public readonly Dictionary<uint, Recipe>? Source = source;
            public readonly Dictionary<uint, List<Recipe>> Map = map;
        }

        private static ByResult? byResult;

        private static IReadOnlyList<Recipe> RecipesFor(uint itemId)
        {
            var sheet = LuminaSheets.RecipeSheet;
            if (sheet == null)
                return Array.Empty<Recipe>();
            var index = Volatile.Read(ref byResult);
            if (index == null || !ReferenceEquals(index.Source, sheet))
            {
                var map = new Dictionary<uint, List<Recipe>>();
                foreach (var r in sheet.Values)
                {
                    if (!map.TryGetValue(r.ItemResult.RowId, out var l))
                        map[r.ItemResult.RowId] = l = new List<Recipe>();
                    l.Add(r);
                }
                Volatile.Write(ref byResult, index = new ByResult(sheet, map));
            }
            return index.Map.TryGetValue(itemId, out var list) ? list : Array.Empty<Recipe>();
        }
    }
}
