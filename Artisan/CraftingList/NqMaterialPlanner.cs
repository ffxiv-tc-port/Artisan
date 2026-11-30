using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.CraftingLists
{
    // 本檔是純計算（不碰遊戲、Dalamud、Lumina），離線量測台直接反射呼叫 Plan。
    // 契約：每個成品「全用 NQ 素材做不做得滿」由呼叫端以委派給；同樣的輸入必得同樣的結果。

    /// <summary>清單裡的一列。<see cref="Locked"/>＝這一輪不會做（跳過中或數量 0），只當用途看、不改它。</summary>
    internal sealed record NqCheckNode(uint RecipeId, uint ResultItemId, int AmountResult, int Quantity,
        IReadOnlyList<PrecraftIngredient> Ingredients, bool AlreadyNq, bool Locked, bool QualityGated, bool CanHq);

    /// <summary>NotSolved＝呼叫端沒解（不需要或沒送）；Unknown＝解不出來、逾時、條件不足，一律當成要 HQ。</summary>
    internal enum NqSolveOutcome { NotSolved, Full, Short, Unknown }

    internal enum NqRowKind
    {
        Change,
        AlreadyNq,
        Product,
        KeepConsumerNeedsHq,
        KeepSurplus,
        KeepIngredientHq,
        KeepLocked,
        KeepQualityGated,
    }

    /// <param name="Related">KeepConsumerNeedsHq＝要 HQ 的那個用途配方；KeepIngredientHq＝照舊做成 HQ 的素材配方；KeepSurplus＝多做的個數。</param>
    /// <param name="NeedsHqInputs">這一列自己做的時候素材要不要 HQ（成品列顯示用）。</param>
    internal readonly record struct NqCheckRow(uint RecipeId, NqRowKind Kind, uint Related, bool NeedsHqInputs, bool HasListIngredients);

    internal static class NqMaterialPlanner
    {
        /// <summary>
        /// 判斷清單裡哪些素材列可以改成簡易製作。以「素材的所有用途」為單位：任一用途要 HQ 素材就留 HQ。
        /// 用途要 HQ 素材＝那一項自己的成品要 HQ，而且全用 NQ 素材做不滿（不確定也算做不滿）。
        /// </summary>
        public static List<NqCheckRow> Plan(IReadOnlyList<NqCheckNode> nodes, Func<uint, NqSolveOutcome> solve)
        {
            var producers = new Dictionary<uint, List<int>>();
            var consumers = new Dictionary<uint, List<int>>();
            var need = new Dictionary<uint, long>();
            for (var i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (!n.Locked)
                    Add(producers, n.ResultItemId, i);
                foreach (var ing in n.Ingredients.Where(x => x.Amount > 0 && x.ItemId != 0 && x.ItemId != n.ResultItemId).DistinctBy(x => x.ItemId))
                {
                    Add(consumers, ing.ItemId, i);
                    if (!n.Locked)
                        need[ing.ItemId] = need.GetValueOrDefault(ing.ItemId) + (long)ing.Amount * n.Quantity;
                }
            }

            var produced = new Dictionary<uint, long>();
            foreach (var (item, list) in producers)
                produced[item] = list.Sum(i => (long)nodes[i].AmountResult * nodes[i].Quantity);

            // 0＝沒算過、1＝算到一半（遇到就是環，保守當成要 HQ）、2＝算好了。
            var demandState = new byte[nodes.Count];
            var demand = new bool[nodes.Count];
            var demandBy = new uint[nodes.Count];

            bool NeedsHqInputs(int c)
            {
                var n = nodes[c];
                if (n.AlreadyNq || !Demand(c))
                    return false;
                if (n.QualityGated)
                    return true;
                if (!n.CanHq)
                    return false;
                return solve(n.RecipeId) != NqSolveOutcome.Full;
            }

            bool Demand(int i)
            {
                if (demandState[i] == 2)
                    return demand[i];
                if (demandState[i] == 1)
                    return true;
                demandState[i] = 1;
                var n = nodes[i];
                bool result;
                uint by = 0;
                if (!consumers.TryGetValue(n.ResultItemId, out var users) || users.All(u => u == i))
                    result = true;
                else if (Surplus(n) > 0)
                    result = true;
                else
                {
                    result = false;
                    foreach (var u in users)
                    {
                        if (u != i && NeedsHqInputs(u))
                        {
                            result = true;
                            by = nodes[u].RecipeId;
                            break;
                        }
                    }
                }
                demand[i] = result;
                demandBy[i] = by;
                demandState[i] = 2;
                return result;
            }

            long Surplus(NqCheckNode n)
            {
                var extra = produced.GetValueOrDefault(n.ResultItemId) - need.GetValueOrDefault(n.ResultItemId);
                return extra >= Math.Max(1, n.AmountResult) ? extra : 0;
            }

            bool IsUsed(int i) => consumers.TryGetValue(nodes[i].ResultItemId, out var u) && u.Any(x => x != i);

            var candidate = new bool[nodes.Count];
            for (var i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                candidate[i] = !n.Locked && !n.AlreadyNq && !n.QualityGated && IsUsed(i) && !Demand(i);
            }

            // 簡易製作只吃 NQ 素材：它的素材只要有一項照舊做成 HQ，這一列就不能改；拿掉一列可能連帶拿掉用它的列，做到不再變動為止。
            var blockedBy = new uint[nodes.Count];
            bool NqOutput(int p) => nodes[p].AlreadyNq || candidate[p] || (!nodes[p].CanHq && !nodes[p].QualityGated);
            bool changed;
            do
            {
                changed = false;
                for (var i = 0; i < nodes.Count; i++)
                {
                    if (!candidate[i])
                        continue;
                    foreach (var ing in nodes[i].Ingredients)
                    {
                        if (ing.Amount <= 0 || !producers.TryGetValue(ing.ItemId, out var ps))
                            continue;
                        var hq = ps.FirstOrDefault(p => p != i && !NqOutput(p), -1);
                        if (hq < 0)
                            continue;
                        candidate[i] = false;
                        blockedBy[i] = nodes[hq].RecipeId;
                        changed = true;
                        break;
                    }
                }
            } while (changed);

            var rows = new List<NqCheckRow>(nodes.Count);
            for (var i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                var hasListIngredients = n.Ingredients.Any(x => x.Amount > 0 && x.ItemId != n.ResultItemId && producers.TryGetValue(x.ItemId, out var ps) && ps.Any(p => p != i));
                var hqInputs = NeedsHqInputs(i);
                NqRowKind kind;
                uint related = 0;
                if (n.AlreadyNq)
                    kind = NqRowKind.AlreadyNq;
                else if (!IsUsed(i))
                    kind = NqRowKind.Product;
                else if (n.Locked)
                    kind = NqRowKind.KeepLocked;
                else if (n.QualityGated)
                    kind = NqRowKind.KeepQualityGated;
                else if (candidate[i])
                    kind = NqRowKind.Change;
                else if (blockedBy[i] != 0)
                {
                    kind = NqRowKind.KeepIngredientHq;
                    related = blockedBy[i];
                }
                else if (Surplus(n) is > 0 and var extra)
                {
                    kind = NqRowKind.KeepSurplus;
                    related = (uint)Math.Min(extra, uint.MaxValue);
                }
                else
                {
                    kind = NqRowKind.KeepConsumerNeedsHq;
                    related = demandBy[i];
                }
                rows.Add(new NqCheckRow(n.RecipeId, kind, related, hqInputs, hasListIngredients));
            }
            return rows;
        }

        /// <summary><see cref="Plan"/> 可能會問 solve 的配方：用到清單裡別一列做的素材、自己不是簡易製作、不是品質閘門、成品有 HQ。</summary>
        public static HashSet<uint> RecipesToSolve(IReadOnlyList<NqCheckNode> nodes)
        {
            var producers = new Dictionary<uint, List<int>>();
            for (var i = 0; i < nodes.Count; i++)
                if (!nodes[i].Locked)
                    Add(producers, nodes[i].ResultItemId, i);

            var result = new HashSet<uint>();
            for (var i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n.AlreadyNq || n.QualityGated || !n.CanHq)
                    continue;
                if (n.Ingredients.Any(x => x.Amount > 0 && x.ItemId != n.ResultItemId && producers.TryGetValue(x.ItemId, out var ps) && ps.Any(p => p != i)))
                    result.Add(n.RecipeId);
            }
            return result;
        }

        /// <summary>
        /// 收藏品加入清單時自動改簡易製作的列：<see cref="Plan"/> 判 Change、在 <paramref name="products"/>（呼叫端只給做得到目標段數的收藏品）的素材樹下、
        /// 而且是這次自動加入的 <paramref name="newRows"/>。共用素材的判斷全交給 Plan，這裡不另判。
        /// </summary>
        public static List<uint> AutoNqRows(IReadOnlyList<NqCheckNode> nodes, IReadOnlyList<NqCheckRow> rows, IEnumerable<uint> products, IReadOnlySet<uint> newRows)
        {
            var under = RowsUnder(nodes, products);
            return rows.Where(r => r.Kind == NqRowKind.Change && under.Contains(r.RecipeId) && newRows.Contains(r.RecipeId)).Select(r => r.RecipeId).Distinct().ToList();
        }

        /// <summary><paramref name="products"/> 的素材樹（清單裡做的素材，一路往下；不含成品自己）。跳過中的列不算做得出來。</summary>
        public static HashSet<uint> RowsUnder(IReadOnlyList<NqCheckNode> nodes, IEnumerable<uint> products)
        {
            var producers = new Dictionary<uint, List<int>>();
            for (var i = 0; i < nodes.Count; i++)
                if (!nodes[i].Locked)
                    Add(producers, nodes[i].ResultItemId, i);

            var under = new HashSet<uint>();
            var seen = new HashSet<int>();
            var stack = new Stack<int>();
            foreach (var id in products)
                for (var i = 0; i < nodes.Count; i++)
                    if (nodes[i].RecipeId == id && !nodes[i].Locked && seen.Add(i))
                        stack.Push(i);
            while (stack.Count > 0)
            {
                var n = nodes[stack.Pop()];
                foreach (var ing in n.Ingredients)
                {
                    if (ing.Amount <= 0 || ing.ItemId == n.ResultItemId || !producers.TryGetValue(ing.ItemId, out var ps))
                        continue;
                    foreach (var p in ps)
                    {
                        if (!seen.Add(p))
                            continue;
                        under.Add(nodes[p].RecipeId);
                        stack.Push(p);
                    }
                }
            }
            return under;
        }

        private static void Add(Dictionary<uint, List<int>> map, uint key, int value)
        {
            if (!map.TryGetValue(key, out var l))
                map[key] = l = new List<int>();
            l.Add(value);
        }
    }
}
