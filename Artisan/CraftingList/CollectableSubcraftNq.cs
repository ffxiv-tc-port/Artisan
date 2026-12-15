using Artisan.RawInformation;
using Artisan.UI;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Artisan.CraftingLists
{
    /// <summary>
    /// 收藏品連同素材加入清單時，背景用 <see cref="NqMaterialCheck"/> 判斷 NQ 素材做不做得到目標段數，做得到就把這次自動加入的素材列改成簡易製作。
    /// </summary>
    /// <remarks>
    /// 契約：全部只在框架執行緒呼叫（加入清單的入口都在 UI 繪製或右鍵選單；<see cref="Tick"/> 在 OnFrameworkUpdate）。
    /// 判斷不了、做不到、清單一直在變就什麼都不改（照舊做 HQ），清單編輯器上留一行原因、聊天欄說一次。
    /// 清單在跑時不改（與「素材要不要 HQ」分頁的套用同一條規則），等停下再套用。
    /// </remarks>
    internal static class CollectableSubcraftNq
    {
        internal enum State { Checking, Waiting, Applied, NoChange, Kept }

        internal sealed record Status(State State, string Text, IReadOnlyList<uint> Applied, int Seq);

        private sealed class Job(NewCraftingList list)
        {
            public readonly NewCraftingList List = list;
            public readonly HashSet<uint> Products = new();
            public readonly HashSet<uint> NewRows = new();
            public NqMaterialCheck? Check;
            public int Reruns;
            public int WaitFrames;
            public bool Announced;
        }

        // 清單一直被改，每次檢查完都過期：重跑幾次就放棄，照舊做 HQ。
        private const int MaxReruns = 5;
        // 加入素材的那一幀清單可能還沒存進設定（新建清單是加完才 Save）。
        private const int MaxWaitFrames = 300;

        private static readonly List<Job> Jobs = new();
        private static readonly ConditionalWeakTable<NewCraftingList, Status> Statuses = new();
        private static int seq;

        internal static bool Wants(Recipe recipe) => P.Config.CollectableSubcraftsQuickSynth && NqMaterialCheck.IsCheckedCollectable(recipe);

        internal static Status? StatusFor(NewCraftingList list) => Statuses.TryGetValue(list, out var s) ? s : null;

        internal static void Hide(NewCraftingList list) => Statuses.Remove(list);

        internal static void OnSubcraftsAdded(NewCraftingList list, Recipe product, IEnumerable<uint> newRows)
        {
            var added = newRows.ToList();
            var job = Jobs.FirstOrDefault(x => ReferenceEquals(x.List, list));
            if (job == null)
            {
                // 素材列都已經在清單裡（之前加過）：沒有自動加入的列可改。
                if (added.Count == 0)
                    return;
                Jobs.Add(job = new Job(list));
            }
            job.Products.Add(product.RowId);
            job.NewRows.UnionWith(added);
            SetStatus(list, State.Checking, "Collectable materials: checking whether NQ materials still reach the collectable threshold...".Loc(), []);
        }

        internal static void Tick()
        {
            if (Jobs.Count == 0)
                return;
            foreach (var job in Jobs.ToArray())
            {
                try
                {
                    if (Advance(job))
                        Remove(job);
                }
                catch (Exception ex)
                {
                    Remove(job);
                    FaultOnce.Report("收藏品素材自動簡易製作", ex);
                    Finish(job, State.Kept, "Collectable materials stay HQ (as before): ??".Loc("Check failed: ??".Loc(ex.Message)), []);
                }
            }
        }

        private static void Remove(Job job)
        {
            job.Check?.Dispose();
            Jobs.Remove(job);
        }

        /// <returns>true＝這件做完了（套用、放棄或照舊）。</returns>
        private static bool Advance(Job job)
        {
            if (!P.Config.CollectableSubcraftsQuickSynth)
            {
                Statuses.Remove(job.List);
                return true;
            }

            if (job.Check == null)
            {
                if (!P.Config.NewCraftingLists.Any(x => ReferenceEquals(x, job.List)))
                {
                    if (++job.WaitFrames < MaxWaitFrames)
                        return false;
                    Svc.Log.Information($"[Artisan][收藏品素材] 清單「{job.List.Name}」沒有存進設定，不檢查。");
                    Statuses.Remove(job.List);
                    return true;
                }
                var check = new NqMaterialCheck();
                if (!check.Start(job.List))
                {
                    check.Dispose();
                    Finish(job, State.Kept, "Collectable materials stay HQ (as before): ??".Loc("raphael-cli.exe was not found next to Artisan.".Loc()), []);
                    return true;
                }
                job.Check = check;
                return false;
            }

            if (job.Check.Running)
                return false;

            if (!P.Config.NewCraftingLists.Any(x => ReferenceEquals(x, job.List)))
            {
                Statuses.Remove(job.List);
                return true;
            }

            var report = job.Check.Result;
            if (report == null)
            {
                Finish(job, State.Kept, "Collectable materials stay HQ (as before): ??".Loc("Check failed: ??".Loc(job.Check.Failure ?? "?")), []);
                return true;
            }

            if (report.Fingerprint != NqMaterialCheck.Fingerprint(job.List))
            {
                if (++job.Reruns > MaxReruns)
                {
                    Finish(job, State.Kept, "Collectable materials stay HQ (as before): ??".Loc("The list kept changing during the check.".Loc()), []);
                    return true;
                }
                job.Check.Dispose();
                job.Check = null;
                return false;
            }

            if (CraftingListUI.Processing)
            {
                if (!job.Announced)
                {
                    job.Announced = true;
                    SetStatus(job.List, State.Waiting, "Collectable materials: check finished; changes wait until the crafting list stops.".Loc(), []);
                }
                return false;
            }

            Apply(job, report);
            return true;
        }

        private static void Apply(Job job, NqMaterialCheck.Report report)
        {
            var list = job.List;
            var tier = P.Config.SolverCollectibleMode switch { 1 => "Minimum".Loc(), 2 => "Middle".Loc(), _ => "Maximum".Loc() };
            var nodes = NqMaterialCheck.Nodes(list);
            var full = new List<uint>();
            var notes = new List<string>();
            var unknown = false;
            var present = job.Products.Where(id => list.Recipes.Any(r => r.ID == id)).ToList();
            if (present.Count == 0)
            {
                Statuses.Remove(list);
                Svc.Log.Information($"[Artisan][收藏品素材] 清單「{list.Name}」裡已經沒有這次加入的收藏品，不改。");
                return;
            }
            foreach (var id in present)
            {
                if (!report.Solves.TryGetValue(id, out var solve))
                    continue;
                var name = id.NameOfRecipe();
                switch (solve.Outcome)
                {
                    case NqSolveOutcome.Full:
                        full.Add(id);
                        notes.Add("?? reaches ?? in the worst case with NQ materials (?? threshold ??)".Loc(name, solve.FinalQuality, tier, solve.Cap));
                        break;
                    case NqSolveOutcome.Short:
                        notes.Add("?? only reaches ?? in the worst case with NQ materials, below the ?? threshold ??".Loc(name, solve.FinalQuality, tier, solve.Cap));
                        break;
                    default:
                        unknown = true;
                        notes.Add("could not check ?? (??)".Loc(name, NqMaterialCheckView.SolveText(solve)));
                        break;
                }
            }

            var detail = string.Join("；", notes);
            var rows = NqMaterialPlanner.AutoNqRows(nodes, report.Rows, full, job.NewRows);
            var changed = new List<uint>();
            foreach (var item in list.Recipes.Where(x => rows.Contains(x.ID)))
            {
                item.ListItemOptions ??= new();
                if (item.ListItemOptions.NQOnly)
                    continue;
                item.ListItemOptions.NQOnly = true;
                changed.Add(item.ID);
            }

            if (changed.Count > 0)
            {
                P.Config.Save();
                Finish(job, State.Applied, "Collectable materials: set ?? auto-added material row(s) to Quick Synthesis. ??".Loc(changed.Count, detail), changed);
            }
            else if (full.Count > 0)
            {
                var under = NqMaterialPlanner.RowsUnder(nodes, full);
                var kept = report.Rows.Count(r => under.Contains(r.RecipeId) && job.NewRows.Contains(r.RecipeId) && r.Kind is not (NqRowKind.Change or NqRowKind.AlreadyNq));
                Finish(job, State.NoChange, "Collectable materials: no auto-added row changed; ?? row(s) stay as they are (the Materials: need HQ? tab shows why). ??".Loc(kept, detail), []);
            }
            else
            {
                Finish(job, State.Kept, "Collectable materials stay HQ (as before): ??".Loc(detail.Length > 0 ? detail : "?"), []);
            }
            Svc.Log.Information($"[Artisan][收藏品素材] 清單「{list.Name}」：改簡易製作 {changed.Count} 列（{string.Join("、", changed.Select(x => x.NameOfRecipe()))}）；{(unknown ? "有判斷不了的收藏品；" : "")}{detail}");
        }

        private static void Finish(Job job, State state, string text, IReadOnlyList<uint> applied)
        {
            SetStatus(job.List, state, text, applied);
            Svc.Chat.Print("[Artisan] " + text);
        }

        private static void SetStatus(NewCraftingList list, State state, string text, IReadOnlyList<uint> applied)
            => Statuses.AddOrUpdate(list, new Status(state, text, applied, ++seq));

        /// <returns>改回一般製作的列數。</returns>
        internal static int Undo(NewCraftingList list)
        {
            if (StatusFor(list) is not { State: State.Applied } s)
                return 0;
            var n = 0;
            foreach (var item in list.Recipes.Where(x => s.Applied.Contains(x.ID) && (x.ListItemOptions?.NQOnly ?? false)))
            {
                item.ListItemOptions!.NQOnly = false;
                n++;
            }
            P.Config.Save();
            var text = "Collectable materials: restored ?? row(s) to normal crafting.".Loc(n);
            SetStatus(list, State.NoChange, text, []);
            Svc.Log.Information($"[Artisan][收藏品素材] 清單「{list.Name}」復原：{n} 列改回一般製作。");
            return n;
        }
    }
}
