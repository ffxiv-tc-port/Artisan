using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Artisan.CraftingLists
{
    /// <summary>
    /// 清單編輯器的「檢查哪些素材不必 HQ」：按下才跑，只產生報告；改清單要另外按套用。
    /// </summary>
    /// <remarks>
    /// 契約：Start／Apply／Undo／Fingerprint 只在框架執行緒呼叫。背景只跑 raphael-cli 與 <see cref="NqMaterialPlanner"/>，
    /// 不碰 P.Config、遊戲記憶體或別的插件；卸載時 <see cref="CancelAll"/> 砍掉 raphael-cli。
    /// 判準：當下各職業的套裝能力值＋該列設定的食物藥水（不含公會加成）、起始品質 0、最差狀態序列（--adversarial）求解，最差品質達上限才算做得滿。
    /// 非宇宙、非專家、沒有必要品質的收藏品改看 <see cref="CollectableTarget"/>（設定的目標段數門檻）。
    /// </remarks>
    internal sealed class NqMaterialCheck : IDisposable
    {
        internal enum SolveFail { None, NoStats, NotRaphael, Level, Timeout, CliError, NoThreshold }

        /// <param name="Cap">判準的目標品質：一般配方是品質上限，<paramref name="Collectable"/> 時是目標段數的門檻。</param>
        internal sealed record SolveResult(NqSolveOutcome Outcome, int FinalQuality, int Cap, SolveFail Fail, string Detail, bool Collectable = false);

        internal sealed record Report(IReadOnlyList<NqCheckRow> Rows, IReadOnlyDictionary<uint, SolveResult> Solves, string Fingerprint, int Jobs, TimeSpan Elapsed);

        // 同一組參數的配方可能一個是收藏品、一個不是 ⇒ 目標各自帶著，求一次、各自判。
        private sealed record SolveJob(string Args, List<(uint Id, int Target, bool Collectable)> Recipes);

        private sealed record CliRun(string Output, SolveFail Fail, string Detail);

        private static readonly ConcurrentDictionary<NqMaterialCheck, byte> Live = new();

        // 參數含能力值與求解設定，同參數同答案；自動檢查遇到清單變動要重跑，靠它不必再等一次。
        private static readonly ConcurrentDictionary<string, string> OutputCache = new();

        private CancellationTokenSource? cts;
        private int total, done;
        private volatile bool running;
        private volatile Report? report;
        private volatile string? failure;
        private List<uint>? lastApplied;
        private string? appliedFingerprint;

        internal bool Running => running;
        internal int Total => Volatile.Read(ref total);
        internal int Done => Volatile.Read(ref done);
        internal Report? Result => report;
        internal string? Failure => failure;
        internal int LastAppliedCount => lastApplied?.Count ?? 0;

        internal static void CancelAll()
        {
            foreach (var c in Live.Keys)
                c.Cancel();
        }

        internal void Cancel()
        {
            try
            {
                cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            Cancel();
            Live.TryRemove(this, out _);
        }

        /// <returns>false＝raphael-cli 不在，沒開始。</returns>
        internal bool Start(NewCraftingList list)
        {
            if (running)
                return true;
            if (!RaphaelCache.CLIExists())
                return false;

            var nodes = Nodes(list);
            var snapshot = CrafterStatsSnapshot.Read();
            var pre = new Dictionary<uint, SolveResult>();
            var jobs = new Dictionary<string, SolveJob>();
            var threads = P.Config.RaphaelSolverConfig.MaximumThreads;
            foreach (var id in NqMaterialPlanner.RecipesToSolve(nodes))
            {
                var recipe = LuminaSheets.RecipeSheet![id];
                var collectable = IsCheckedCollectable(recipe);
                var craftType = recipe.CraftType.RowId;
                if (!snapshot.IsKnown(craftType))
                {
                    pre[id] = new(NqSolveOutcome.Unknown, 0, 0, SolveFail.NoStats, "", collectable);
                    continue;
                }
                if (!UsesRaphael(id))
                {
                    pre[id] = new(NqSolveOutcome.Unknown, 0, 0, SolveFail.NotRaphael, "", collectable);
                    continue;
                }

                var options = list.Recipes.FirstOrDefault(x => x.ID == id)?.ListItemOptions;
                var config = options?.Override ?? P.Config.RecipeConfigs.GetValueOrDefault(id) ?? new();
                var stats = snapshot.StatsForCraftType(craftType);
                // 公會加成不算：清單跑到一半可能就過期了。
                stats.AddConsumables(new(config.RequiredFood, config.RequiredFoodHQ), new(config.RequiredPotion, config.RequiredPotionHQ), 0);
                var craft = Crafting.BuildCraftStateForRecipe(stats, (Job)((uint)Job.CRP + craftType), recipe);
                var cap = collectable ? CollectableTarget(craft, P.Config.SolverCollectibleMode) : Calculations.RecipeMaxQuality(craft.Recipe, craft.LevelTable);
                if (collectable && cap <= 0)
                {
                    pre[id] = new(NqSolveOutcome.Unknown, 0, 0, SolveFail.NoThreshold, "", collectable);
                    continue;
                }
                if (RaphaelCache.DescribeLevelGate(craft) != null)
                {
                    pre[id] = new(NqSolveOutcome.Unknown, 0, cap, SolveFail.Level, "", collectable);
                    continue;
                }

                var backload = RaphaelCache.TempConfigs.TryGetValue(RaphaelCache.GetKey(craft), out var solveCfg)
                    ? solveCfg.BackloadProgress
                    : P.Config.RaphaelSolverConfig.AllowBackloadProgress;
                var args = BuildArgs(craft, backload, threads);
                if (!jobs.TryGetValue(args, out var job))
                    jobs[args] = job = new SolveJob(args, new());
                job.Recipes.Add((id, cap, collectable));
            }

            var cli = Path.Join(Path.GetDirectoryName(Svc.PluginInterface.AssemblyLocation.FullName), "raphael-cli.exe");
            var limit = TimeSpan.FromMinutes(Math.Max(3, P.Config.RaphaelSolverConfig.TimeOutMins));
            var fingerprint = Fingerprint(list);

            cts?.Dispose();
            cts = new CancellationTokenSource();
            var token = cts.Token;
            report = null;
            failure = null;
            lastApplied = null;
            appliedFingerprint = null;
            Volatile.Write(ref done, 0);
            Volatile.Write(ref total, jobs.Count);
            running = true;
            Live[this] = 0;
            var jobList = jobs.Values.ToList();
            Task.Run(() => Run(nodes, pre, jobList, cli, limit, fingerprint, token));
            return true;
        }

        private void Run(List<NqCheckNode> nodes, Dictionary<uint, SolveResult> pre, List<SolveJob> jobs, string cli, TimeSpan limit, string fingerprint, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var solves = new Dictionary<uint, SolveResult>(pre);
                foreach (var job in jobs)
                {
                    token.ThrowIfCancellationRequested();
                    var run = OutputCache.TryGetValue(job.Args, out var cached) ? new CliRun(cached, SolveFail.None, "") : RunCli(cli, job.Args, limit, token);
                    foreach (var (id, target, collectable) in job.Recipes)
                        solves[id] = ToResult(run, target, collectable);
                    if (run.Fail == SolveFail.None && int.TryParse(LastLine(run.Output), out _))
                    {
                        if (OutputCache.Count > 256)
                            OutputCache.Clear();
                        OutputCache[job.Args] = run.Output;
                    }
                    Interlocked.Increment(ref done);
                }
                token.ThrowIfCancellationRequested();
                var rows = NqMaterialPlanner.Plan(nodes, id => solves.TryGetValue(id, out var s) ? s.Outcome : NqSolveOutcome.NotSolved);
                report = new Report(rows, solves, fingerprint, jobs.Count, sw.Elapsed);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    failure = ex.Message;
                    Svc.Log.Error(ex, "[Artisan][素材不必 HQ] 檢查時出錯");
                }
            }
            finally
            {
                running = false;
                Live.TryRemove(this, out _);
            }
        }

        private static SolveResult ToResult(CliRun run, int target, bool collectable)
        {
            if (run.Fail != SolveFail.None)
                return new(NqSolveOutcome.Unknown, 0, target, run.Fail, run.Detail, collectable);
            var outcome = Judge(run.Output, target, out var quality);
            return outcome == NqSolveOutcome.Unknown
                ? new(outcome, 0, target, SolveFail.CliError, LastLine(run.Output) ?? "", collectable)
                : new(outcome, quality, target, SolveFail.None, "", collectable);
        }

        private static CliRun RunCli(string cli, string args, TimeSpan limit, CancellationToken token)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = cli,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            process.Start();
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception)
            {
            }
            var errTask = process.StandardError.ReadToEndAsync();
            var outTask = process.StandardOutput.ReadToEndAsync();
            timeout.CancelAfter(limit);
            // 回呼跑在計時器執行緒上，例外逃出去會讓遊戲結束 ⇒ 一律自己吞。
            using (timeout.Token.Register(() =>
            {
                try
                {
                    process.Kill(true);
                }
                catch (Exception)
                {
                }
            }))
            {
                process.WaitForExit();
            }
            token.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested)
                return new("", SolveFail.Timeout, "");

            var output = outTask.Result;
            if (process.ExitCode != 0)
                return new(output, SolveFail.CliError, LastLine(errTask.Result) ?? $"exit {process.ExitCode}");
            return new(output, SolveFail.None, "");
        }

        private static string? LastLine(string text)
        {
            var line = text.Split('\n').Select(x => x.Trim()).LastOrDefault(x => x.Length > 0);
            return line == null ? null : line.Length > 200 ? line[..200] : line;
        }

        /// <summary>raphael-cli 的 <c>--output-variables final_quality</c>（最後一行是最差狀態下的成品品質）→ 做不做得滿。</summary>
        internal static NqSolveOutcome Judge(string stdout, int cap, out int finalQuality)
        {
            finalQuality = 0;
            if (cap <= 0 || !int.TryParse(LastLine(stdout), out finalQuality))
                return NqSolveOutcome.Unknown;
            return finalQuality >= cap ? NqSolveOutcome.Full : NqSolveOutcome.Short;
        }

        /// <summary>用段數判斷的收藏品：非宇宙、非專家、沒有必要品質。其餘收藏品照舊當成要 HQ、不求解。</summary>
        internal static bool IsCheckedCollectable(Lumina.Excel.Sheets.Recipe r)
            => r.Number != 0 && !r.IsExpert && r.RequiredQuality == 0 && (r.ItemResult.ValueNullable?.AlwaysCollectable ?? false);

        /// <summary>目標段數的品質門檻，與 StandardSolver 的取法相同；讀不到門檻（解算器會當一般配方衝上限）回 0。</summary>
        internal static int CollectableTarget(CraftState craft, int mode)
            => craft.CraftQualityMin1 <= 0 ? 0 : mode switch
            {
                1 => craft.CraftQualityMin1,
                2 => craft.CraftQualityMin2,
                _ => craft.CraftQualityMin3,
            };

        /// <summary>求解參數：起始品質固定 0、一律 --adversarial；不帶專精技能（心神、快速改革），只照使用者的後置進展設定。</summary>
        internal static string BuildArgs(CraftState craft, bool backload, int threads)
        {
            var sb = new StringBuilder("solve ");
            sb.Append(RaphaelCache.RecipeArgs(craft, out _));
            if (craft.UnlockedManipulation)
                sb.Append(" --manipulation");
            sb.Append($" --level {craft.StatLevel} --stats {craft.StatCraftsmanship} {craft.StatControl} {craft.StatCP} --initial-quality 0 --adversarial");
            if (backload)
                sb.Append(" --backload-progress");
            if (threads > 0)
                sb.Append($" --threads {threads}");
            sb.Append(" --output-variables final_quality");
            return sb.ToString();
        }

        // 跟 CraftingProcessor.GetSolverForRecipe 同一個判法的簡化版：指定了 Raphael，或沒指定且開著自動產生。
        private static bool UsesRaphael(uint recipeId)
        {
            var type = P.Config.RecipeConfigs.GetValueOrDefault(recipeId)?.CurrentSolverType ?? "";
            return type.Length == 0 ? P.Config.RaphaelSolverConfig.AutoGenerate : type == typeof(RaphaelSolverDefintion).FullName;
        }

        internal static List<NqCheckNode> Nodes(NewCraftingList list)
        {
            var nodes = new List<NqCheckNode>();
            var sheet = LuminaSheets.RecipeSheet;
            if (sheet == null)
                return nodes;
            foreach (var item in list.Recipes)
            {
                if (!sheet.TryGetValue(item.ID, out var r))
                    continue;
                var ingredients = r.Ingredients().Where(x => x.Amount > 0 && x.Item.RowId != 0)
                    .Select(x => new PrecraftIngredient(x.Item.RowId, x.Amount)).ToList();
                var options = item.ListItemOptions;
                var collectable = IsCheckedCollectable(r);
                var qualityMatters = r.IsExpert || r.RequiredQuality > 0 || r.Number == 0 || (r.ItemResult.ValueNullable?.AlwaysCollectable ?? false);
                // 這些配方勾了簡易製作也照樣跑品質循環（見 NqProgressOnly），不算吃 NQ 素材；收藏品看段數、不看 CanHq。
                nodes.Add(new NqCheckNode(item.ID, r.ItemResult.RowId, r.AmountResult, item.Quantity, ingredients,
                    (options?.NQOnly ?? false) && !qualityMatters, (options?.Skipping ?? false) || item.Quantity <= 0,
                    qualityMatters && !collectable, r.CanHq || collectable));
            }
            return nodes;
        }

        internal static string Fingerprint(NewCraftingList list)
            => string.Join(";", list.Recipes.Select(x => $"{x.ID}:{x.Quantity}:{x.ListItemOptions?.NQOnly ?? false}:{x.ListItemOptions?.Skipping ?? false}"));

        internal bool IsStale(NewCraftingList list) => report is { } r && r.Fingerprint != Fingerprint(list);

        internal bool IsApplied(NewCraftingList list) => appliedFingerprint != null && appliedFingerprint == Fingerprint(list);

        /// <returns>改成簡易製作的列（配方 ID）；報告過期回 null。</returns>
        internal List<uint>? Apply(NewCraftingList list)
        {
            var r = report;
            if (r == null || running || r.Fingerprint != Fingerprint(list))
                return null;
            var changed = new List<uint>();
            foreach (var row in r.Rows.Where(x => x.Kind == NqRowKind.Change))
            {
                foreach (var item in list.Recipes.Where(x => x.ID == row.RecipeId))
                {
                    item.ListItemOptions ??= new();
                    if (item.ListItemOptions.NQOnly)
                        continue;
                    item.ListItemOptions.NQOnly = true;
                    changed.Add(item.ID);
                }
            }
            P.Config.Save();
            lastApplied = changed;
            appliedFingerprint = Fingerprint(list);
            Svc.Log.Information($"[Artisan][素材不必 HQ] 清單「{list.Name}」套用：{changed.Count} 列改成簡易製作（{string.Join("、", changed.Select(x => x.NameOfRecipe()))}）。");
            return changed;
        }

        /// <returns>還原的列數；清單在套用之後又改過就不還原（回 -1）。</returns>
        internal int Undo(NewCraftingList list)
        {
            if (lastApplied == null || !IsApplied(list))
                return -1;
            var n = 0;
            foreach (var item in list.Recipes.Where(x => lastApplied.Contains(x.ID) && (x.ListItemOptions?.NQOnly ?? false)))
            {
                item.ListItemOptions!.NQOnly = false;
                n++;
            }
            P.Config.Save();
            Svc.Log.Information($"[Artisan][素材不必 HQ] 清單「{list.Name}」復原：{n} 列改回一般製作。");
            lastApplied = null;
            appliedFingerprint = null;
            return n;
        }
    }
}
