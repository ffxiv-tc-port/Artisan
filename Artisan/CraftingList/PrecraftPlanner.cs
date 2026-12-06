using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.CraftingLists
{
    // 本檔是純計算（不碰遊戲、Dalamud、Lumina），離線量測台直接編這一個檔。
    // 契約：持有量與配方都由呼叫端以委派提供；Plan 本身不讀任何全域狀態，同樣的輸入必得同樣的計畫。

    internal readonly record struct PrecraftIngredient(uint ItemId, int Amount);

    /// <summary>一個可以拿來補缺口的配方。<see cref="Quick"/>＝會用簡易製作做（成品必為 NQ、素材也只能用 NQ）。</summary>
    internal sealed record PrecraftRecipe(uint RecipeId, uint ResultItemId, int AmountResult, IReadOnlyList<PrecraftIngredient> Ingredients, bool Quick);

    internal readonly record struct PrecraftStep(uint RecipeId, uint ResultItemId, int Crafts, bool Quick);

    internal sealed class PrecraftPlan
    {
        /// <summary>依相依順序排好：每一步要用到的中間素材都在它前面。</summary>
        public List<PrecraftStep> Steps { get; } = new();

        /// <summary>這份計畫讓父配方能做的份數（1..要求的份數）。</summary>
        public int ParentCrafts { get; set; }
    }

    /// <summary>整份清單規劃的一段：清單裡同一個配方、同一種做法連續的項目。</summary>
    /// <param name="WantsHq">這段要高品質素材：它往下缺的中間素材一律照舊一般製作，也不拿別段簡易製作多出來的。</param>
    /// <param name="SkipAtOrAbove">清單開了「已經夠了就跳過」時，成品持有量到這個數就整段跳過；null＝不跳。</param>
    internal sealed record PrecraftListRun(PrecraftRecipe Recipe, int Crafts, bool WantsHq, int? SkipAtOrAbove = null);

    /// <summary><see cref="Depth"/>＝這個素材在需求樹裡出現過的最深層（清單項目的直接素材＝1）。</summary>
    internal readonly record struct PrecraftListStep(uint RecipeId, uint ResultItemId, int Crafts, bool Quick, int Depth);

    internal sealed class PrecraftListPlan
    {
        /// <summary>每個（配方, 做法）一步、數量是整份清單的總缺量；相依的在前，其餘深層的先做。</summary>
        public List<PrecraftListStep> Steps { get; } = new();

        /// <summary>以下三個與輸入的段一一對應：補完後能做的份數、做不滿時卡住的素材（0＝不明）、是不是被「已經夠了就跳過」跳掉。</summary>
        public List<int> RunCrafts { get; } = new();
        public List<uint> RunBlocking { get; } = new();
        public List<bool> RunSkipped { get; } = new();

        /// <summary>素材之間有環、排不出順序：<see cref="Steps"/> 為空。</summary>
        public bool Cyclic { get; set; }
    }

    internal enum PrecraftMode { Quick, Normal, Impossible }

    /// <summary>中間素材用一般製作的原因（<see cref="PrecraftMode.Quick"/> 時是 None）。</summary>
    internal enum PrecraftNormalWhy { None, OptionOff, ListRow, WantsHq, NotQuickable }

    internal static class PrecraftPlanner
    {
        /// <summary>往下補的層數上限（父配方的直接素材＝第 1 層）。遊戲裡的中間素材鏈實際上不超過 4 層。</summary>
        public const int MaxDepth = 5;

        /// <summary>遊戲一次簡易製作最多做幾件。</summary>
        public const int QuickSynthMax = 99;

        /// <summary>做 <paramref name="crafts"/> 件要開幾次簡易製作、每次幾件（次數最少：前面每次都是上限）。</summary>
        public static List<int> QuickSynthBatches(int crafts)
        {
            var batches = new List<int>();
            for (var left = crafts; left > 0; left -= QuickSynthMax)
                batches.Add(Math.Min(left, QuickSynthMax));
            return batches;
        }

        /// <summary>
        /// 一個中間素材配方要用哪種做法。<paramref name="listRowNqOnly"/>＝清單裡有這個配方時那一列的「簡易製作」選項（null＝不在清單裡）。
        /// 清單列的選項永遠優先；<paramref name="quickOption"/> 關著時與改前完全相同（只有「上層只收 NQ」才用簡易製作）。
        /// </summary>
        public static PrecraftMode ChooseMode(bool canQuick, bool? listRowNqOnly, bool nqOnly, bool wantsHq, bool quickOption, out PrecraftNormalWhy why)
        {
            bool quick;
            if (listRowNqOnly is bool row)
            {
                quick = row && canQuick;
                why = quick ? PrecraftNormalWhy.None : row ? PrecraftNormalWhy.NotQuickable : PrecraftNormalWhy.ListRow;
            }
            else if (!quickOption)
            {
                quick = nqOnly && canQuick;
                why = quick ? PrecraftNormalWhy.None : PrecraftNormalWhy.OptionOff;
            }
            else
            {
                quick = canQuick && (nqOnly || !wantsHq);
                why = quick ? PrecraftNormalWhy.None : !canQuick ? PrecraftNormalWhy.NotQuickable : PrecraftNormalWhy.WantsHq;
            }

            if (nqOnly && !quick)
                return PrecraftMode.Impossible;
            return quick ? PrecraftMode.Quick : PrecraftMode.Normal;
        }

        /// <summary>
        /// 照清單順序模擬剩下的每一段（消耗素材、產出成品給後面的段用），把各段缺的中間素材合併成一份計畫。
        /// 每段各自盡量做到最多份（份數單調、二分），做不滿的段只補到做得到的份數，不影響後面的段。
        /// </summary>
        /// <param name="recipeFor">(道具, 是否必須 NQ, 上層要不要高品質) → 拿來做它的配方；做不了回 null。</param>
        public static PrecraftListPlan PlanList(IReadOnlyList<PrecraftListRun> runs,
            Func<uint, (int Nq, int Hq)> have, Func<uint, bool, bool, PrecraftRecipe?> recipeFor)
        {
            var haveCache = new Dictionary<uint, (int Nq, int Hq)>();
            (int Nq, int Hq) Have(uint id)
            {
                if (!haveCache.TryGetValue(id, out var v))
                    haveCache[id] = v = have(id);
                return v;
            }

            var recipeCache = new Dictionary<(uint, bool, bool), PrecraftRecipe?>();
            PrecraftRecipe? RecipeFor(uint id, bool nq, bool hq)
            {
                if (!recipeCache.TryGetValue((id, nq, hq), out var r))
                    recipeCache[(id, nq, hq)] = r = recipeFor(id, nq, hq);
                return r;
            }

            var result = new PrecraftListPlan();
            var state = new ListState(Have, RecipeFor);
            foreach (var run in runs)
            {
                var product = run.Recipe.ResultItemId;
                if (run.Crafts < 1)
                {
                    result.RunCrafts.Add(0);
                    result.RunBlocking.Add(0);
                    result.RunSkipped.Add(false);
                    continue;
                }
                if (run.SkipAtOrAbove is int threshold && state.Total(product) >= threshold)
                {
                    result.RunCrafts.Add(0);
                    result.RunBlocking.Add(0);
                    result.RunSkipped.Add(true);
                    continue;
                }

                var best = 0;
                uint blocking = 0;
                var full = state.Clone();
                if (TryRun(full, run, run.Crafts))
                {
                    best = run.Crafts;
                    state = full;
                }
                else
                {
                    blocking = full.Blocking;
                    ListState? bestState = null;
                    int lo = 1, hi = run.Crafts - 1;
                    while (lo <= hi)
                    {
                        var mid = lo + (hi - lo) / 2;
                        var trial = state.Clone();
                        if (TryRun(trial, run, mid))
                        {
                            best = mid;
                            bestState = trial;
                            lo = mid + 1;
                        }
                        else
                        {
                            blocking = trial.Blocking;
                            hi = mid - 1;
                        }
                    }
                    if (bestState != null)
                        state = bestState;
                }

                // 清單列做出來的照使用者的選擇算：簡易製作的算一般 NQ（要高品質的段也可以拿），一般製作的品質不確定。
                if (best > 0)
                    state.Produce(product, checked(best * Math.Max(1, run.Recipe.AmountResult)), run.Recipe.Quick ? ListState.Pool.Nq : ListState.Pool.Hq);
                result.RunCrafts.Add(best);
                result.RunBlocking.Add(best == run.Crafts ? 0 : blocking);
                result.RunSkipped.Add(false);
            }

            var ordered = state.Order();
            if (ordered == null)
                result.Cyclic = true;
            else
                result.Steps.AddRange(ordered);
            return result;
        }

        /// <summary>做完先做的素材之後清單接著做的那一段：第一段補完能做至少一份的（跳過的、做不了的段不算）；沒有回 -1。</summary>
        public static int NextCraftedRun(PrecraftListPlan plan)
        {
            for (var i = 0; i < plan.RunCrafts.Count; i++)
            {
                if (plan.RunCrafts[i] > 0)
                    return i;
            }
            return -1;
        }

        private static bool TryRun(ListState state, PrecraftListRun run, int crafts)
        {
            var path = new HashSet<uint> { run.Recipe.ResultItemId };
            foreach (var ing in run.Recipe.Ingredients)
            {
                if (ing.Amount <= 0 || ing.ItemId == 0)
                    continue;
                if (!state.Need(ing.ItemId, checked(ing.Amount * crafts), run.Recipe.Quick, run.WantsHq, 1, path))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// 整份清單模擬的虛擬背包與累計的製作數。持有量分三池：背包與清單列產出的 NQ、本計畫簡易製作做出來的 NQ、
        /// 品質不確定（背包 HQ＋一般製作產出）。要高品質的需求不拿「本計畫簡易製作」那池，其餘需求先拿那池。
        /// </summary>
        private sealed class ListState
        {
            internal enum Pool { Nq, QuickNq, Hq }

            private readonly Func<uint, (int Nq, int Hq)> have;
            private readonly Func<uint, bool, bool, PrecraftRecipe?> recipeFor;
            private readonly Dictionary<uint, (int Nq, int QuickNq, int Hq)> avail;
            private readonly Dictionary<(uint, bool), PrecraftRecipe> recipes;
            private readonly Dictionary<(uint, bool), int> crafts;
            private readonly Dictionary<(uint, bool), int> depths;
            private readonly List<(uint, bool)> firstSeen;
            public uint Blocking;

            public ListState(Func<uint, (int Nq, int Hq)> have, Func<uint, bool, bool, PrecraftRecipe?> recipeFor)
                : this(have, recipeFor, new(), new(), new(), new(), new()) { }

            private ListState(Func<uint, (int Nq, int Hq)> have, Func<uint, bool, bool, PrecraftRecipe?> recipeFor,
                Dictionary<uint, (int Nq, int QuickNq, int Hq)> avail, Dictionary<(uint, bool), PrecraftRecipe> recipes,
                Dictionary<(uint, bool), int> crafts, Dictionary<(uint, bool), int> depths, List<(uint, bool)> firstSeen)
            {
                this.have = have;
                this.recipeFor = recipeFor;
                this.avail = avail;
                this.recipes = recipes;
                this.crafts = crafts;
                this.depths = depths;
                this.firstSeen = firstSeen;
            }

            public ListState Clone() => new(have, recipeFor, new(avail), new(recipes), new(crafts), new(depths), new(firstSeen));

            private (int Nq, int QuickNq, int Hq) Avail(uint id)
            {
                if (!avail.TryGetValue(id, out var v))
                {
                    var (nq, hq) = have(id);
                    avail[id] = v = (nq, 0, hq);
                }
                return v;
            }

            public int Total(uint id)
            {
                var (nq, quickNq, hq) = Avail(id);
                return nq + quickNq + hq;
            }

            public void Produce(uint id, int qty, Pool pool)
            {
                var (nq, quickNq, hq) = Avail(id);
                avail[id] = pool switch
                {
                    Pool.Nq => (nq + qty, quickNq, hq),
                    Pool.QuickNq => (nq, quickNq + qty, hq),
                    _ => (nq, quickNq, hq + qty),
                };
            }

            public bool Need(uint item, int qty, bool nqOnly, bool wantsHq, int depth, HashSet<uint> path)
            {
                var (nq, quickNq, hq) = Avail(item);
                var missing = qty;
                if (!wantsHq)
                {
                    var take = Math.Min(quickNq, missing);
                    quickNq -= take;
                    missing -= take;
                }
                var fromNq = Math.Min(nq, missing);
                nq -= fromNq;
                missing -= fromNq;
                if (!nqOnly)
                {
                    var fromHq = Math.Min(hq, missing);
                    hq -= fromHq;
                    missing -= fromHq;
                }
                avail[item] = (nq, quickNq, hq);
                if (missing == 0)
                    return true;

                if (depth > MaxDepth || path.Contains(item))
                {
                    Blocking = item;
                    return false;
                }

                var r = recipeFor(item, nqOnly, wantsHq);
                if (r == null || r.AmountResult <= 0 || (nqOnly && !r.Quick))
                {
                    Blocking = item;
                    return false;
                }

                var key = (r.RecipeId, r.Quick);
                recipes[key] = r;
                var times = (missing + r.AmountResult - 1) / r.AmountResult;
                path.Add(item);
                foreach (var ing in r.Ingredients)
                {
                    if (ing.Amount <= 0 || ing.ItemId == 0)
                        continue;
                    if (!Need(ing.ItemId, checked(ing.Amount * times), r.Quick, wantsHq, depth + 1, path))
                    {
                        path.Remove(item);
                        return false;
                    }
                }
                path.Remove(item);

                var extra = times * r.AmountResult - missing;
                if (extra > 0)
                    Produce(item, extra, r.Quick ? Pool.QuickNq : Pool.Hq);

                if (!crafts.ContainsKey(key))
                {
                    crafts[key] = 0;
                    firstSeen.Add(key);
                }
                crafts[key] += times;
                depths[key] = Math.Max(depths.GetValueOrDefault(key), depth);
                return true;
            }

            /// <summary>拓樸排序；可以做的裡面先挑最深層的，同深度照第一次出現的順序。有環回 null。</summary>
            public List<PrecraftListStep>? Order()
            {
                var producers = new Dictionary<uint, List<(uint, bool)>>();
                foreach (var key in firstSeen)
                {
                    var res = recipes[key].ResultItemId;
                    if (!producers.TryGetValue(res, out var l))
                        producers[res] = l = new();
                    l.Add(key);
                }

                var indeg = firstSeen.ToDictionary(x => x, _ => 0);
                var edges = firstSeen.ToDictionary(x => x, _ => new List<(uint, bool)>());
                foreach (var key in firstSeen)
                {
                    foreach (var ing in recipes[key].Ingredients.Select(x => x.ItemId).Distinct())
                    {
                        if (!producers.TryGetValue(ing, out var ps))
                            continue;
                        foreach (var p in ps)
                        {
                            if (p == key)
                                continue;
                            edges[p].Add(key);
                            indeg[key]++;
                        }
                    }
                }

                var result = new List<PrecraftListStep>();
                var done = new HashSet<(uint, bool)>();
                while (result.Count < firstSeen.Count)
                {
                    (uint, bool)? next = null;
                    var nextDepth = -1;
                    foreach (var key in firstSeen)
                    {
                        if (done.Contains(key) || indeg[key] != 0)
                            continue;
                        if (depths[key] > nextDepth)
                        {
                            next = key;
                            nextDepth = depths[key];
                        }
                    }
                    if (next is not { } pick)
                        return null;
                    done.Add(pick);
                    var r = recipes[pick];
                    result.Add(new PrecraftListStep(r.RecipeId, r.ResultItemId, crafts[pick], r.Quick, depths[pick]));
                    foreach (var e in edges[pick])
                        indeg[e]--;
                }
                return result;
            }
        }

        /// <param name="have">道具 → (NQ, HQ) 持有量。</param>
        /// <param name="recipeFor">(道具, 是否必須是 NQ) → 拿來做它的配方；做不了回 null。</param>
        /// <param name="blockingItem">回 null 時：做一份都補不起來的那個素材（0＝不明）。</param>
        /// <returns>null＝連一份都補不起來；否則是能做到最多份的計畫（份數＜要求時只補到那麼多）。</returns>
        public static PrecraftPlan? Plan(PrecraftRecipe parent, int wantedCrafts,
            Func<uint, (int Nq, int Hq)> have, Func<uint, bool, PrecraftRecipe?> recipeFor, out uint blockingItem)
        {
            blockingItem = 0;
            if (wantedCrafts < 1)
                return null;

            var haveCache = new Dictionary<uint, (int Nq, int Hq)>();
            (int Nq, int Hq) Have(uint id)
            {
                if (!haveCache.TryGetValue(id, out var v))
                    haveCache[id] = v = have(id);
                return v;
            }

            var recipeCache = new Dictionary<(uint, bool), PrecraftRecipe?>();
            PrecraftRecipe? RecipeFor(uint id, bool nq)
            {
                if (!recipeCache.TryGetValue((id, nq), out var r))
                    recipeCache[(id, nq)] = r = recipeFor(id, nq);
                return r;
            }

            // 份數越多需求越大（單調），所以二分找「最多能做幾份」。
            var first = TryPlan(parent, wantedCrafts, Have, RecipeFor, out var block);
            if (first != null)
                return first;
            var lastBlock = block;

            PrecraftPlan? best = null;
            int lo = 1, hi = wantedCrafts - 1;
            while (lo <= hi)
            {
                var mid = lo + (hi - lo) / 2;
                var p = TryPlan(parent, mid, Have, RecipeFor, out block);
                if (p != null)
                {
                    best = p;
                    lo = mid + 1;
                }
                else
                {
                    lastBlock = block;
                    hi = mid - 1;
                }
            }

            if (best == null)
                blockingItem = lastBlock;
            return best;
        }

        private static PrecraftPlan? TryPlan(PrecraftRecipe parent, int crafts,
            Func<uint, (int Nq, int Hq)> have, Func<uint, bool, PrecraftRecipe?> recipeFor, out uint blockingItem)
        {
            var state = new State(have, recipeFor);
            var path = new HashSet<uint> { parent.ResultItemId };
            foreach (var ing in parent.Ingredients)
            {
                if (ing.Amount <= 0 || ing.ItemId == 0)
                    continue;
                if (!state.Need(ing.ItemId, checked(ing.Amount * crafts), parent.Quick, 1, path))
                {
                    blockingItem = state.Blocking;
                    return null;
                }
            }

            blockingItem = 0;
            var ordered = state.Order();
            if (ordered == null)
            {
                blockingItem = parent.ResultItemId;
                return null;
            }

            var plan = new PrecraftPlan { ParentCrafts = crafts };
            plan.Steps.AddRange(ordered);
            return plan;
        }

        private sealed class State(Func<uint, (int Nq, int Hq)> have, Func<uint, bool, PrecraftRecipe?> recipeFor)
        {
            private readonly Dictionary<uint, (int Nq, int Hq)> avail = new();
            private readonly Dictionary<uint, PrecraftRecipe> recipes = new();
            private readonly Dictionary<uint, int> crafts = new();
            private readonly List<uint> firstSeen = new();
            public uint Blocking;

            private (int Nq, int Hq) Avail(uint id)
            {
                if (!avail.TryGetValue(id, out var v))
                    avail[id] = v = have(id);
                return v;
            }

            public bool Need(uint item, int qty, bool nqOnly, int depth, HashSet<uint> path)
            {
                var (nq, hq) = Avail(item);
                // 一般製作指派素材是先 NQ 後 HQ，這裡照同一順序扣。
                var fromNq = Math.Min(nq, qty);
                nq -= fromNq;
                var shortBy = qty - fromNq;
                if (!nqOnly)
                {
                    var fromHq = Math.Min(hq, shortBy);
                    hq -= fromHq;
                    shortBy -= fromHq;
                }
                avail[item] = (nq, hq);
                if (shortBy == 0)
                    return true;

                if (depth > MaxDepth || path.Contains(item))
                {
                    Blocking = item;
                    return false;
                }

                var r = recipeFor(item, nqOnly);
                if (r == null || r.AmountResult <= 0 || (nqOnly && !r.Quick))
                {
                    Blocking = item;
                    return false;
                }

                // 同一份計畫裡同一個配方只用一種做法：先決定的那種為準，後來要求不同做法就當做不到。
                if (recipes.TryGetValue(r.RecipeId, out var chosen) && chosen.Quick != r.Quick)
                {
                    Blocking = item;
                    return false;
                }
                recipes[r.RecipeId] = r;

                var n = (shortBy + r.AmountResult - 1) / r.AmountResult;
                path.Add(item);
                foreach (var ing in r.Ingredients)
                {
                    if (ing.Amount <= 0 || ing.ItemId == 0)
                        continue;
                    if (!Need(ing.ItemId, checked(ing.Amount * n), r.Quick, depth + 1, path))
                    {
                        path.Remove(item);
                        return false;
                    }
                }
                path.Remove(item);

                // 多做出來的留給後面的需求用；一般製作的成品品質不確定，只記進 HQ（不拿去滿足只收 NQ 的需求）。
                var surplus = n * r.AmountResult - shortBy;
                var (nq2, hq2) = Avail(item);
                avail[item] = r.Quick ? (nq2 + surplus, hq2) : (nq2, hq2 + surplus);

                if (!crafts.ContainsKey(r.RecipeId))
                {
                    crafts[r.RecipeId] = 0;
                    firstSeen.Add(r.RecipeId);
                }
                crafts[r.RecipeId] += n;
                return true;
            }

            /// <summary>依「產出 → 用到它的配方」排拓樸順序，同層照第一次出現的順序；有環回 null。</summary>
            public List<PrecraftStep>? Order()
            {
                var producers = new Dictionary<uint, uint>();
                foreach (var id in firstSeen)
                    producers[recipes[id].ResultItemId] = id;

                var indeg = firstSeen.ToDictionary(x => x, _ => 0);
                var edges = firstSeen.ToDictionary(x => x, _ => new List<uint>());
                foreach (var id in firstSeen)
                {
                    foreach (var ing in recipes[id].Ingredients.Select(x => x.ItemId).Distinct())
                    {
                        if (producers.TryGetValue(ing, out var p) && p != id)
                        {
                            edges[p].Add(id);
                            indeg[id]++;
                        }
                    }
                }

                var result = new List<PrecraftStep>();
                var done = new HashSet<uint>();
                while (result.Count < firstSeen.Count)
                {
                    var ready = firstSeen.Where(x => !done.Contains(x) && indeg[x] == 0).Take(1).ToList();
                    if (ready.Count == 0)
                        return null;
                    var next = ready[0];
                    done.Add(next);
                    var r = recipes[next];
                    result.Add(new PrecraftStep(next, r.ResultItemId, crafts[next], r.Quick));
                    foreach (var e in edges[next])
                        indeg[e]--;
                }
                return result;
            }
        }
    }
}
