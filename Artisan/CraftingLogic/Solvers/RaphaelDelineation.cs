using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;

namespace Artisan.CraftingLogic.Solvers
{
    // 本檔契約：專家職業做非宇宙、非專家配方、沒有必要品質的收藏品（設定開著）時，預設的求解先不帶專心致志與快速改革；
    // 解照順序（通常狀態）做得到收藏價值目標段數就用它，做不到才帶這兩招再求一次（Build 呼叫 ChooseDelineationSolution）。
    // 其餘配方、非專家職業的預設求解設定與改前相同。
    internal static partial class RaphaelCache
    {
        /// <summary>省圖紙適用時回目標段數的品質門檻（<c>SolverCollectibleMode</c>），不適用或讀不到門檻回 0。</summary>
        internal static int DelineationSavingTarget(CraftState craft)
        {
            var cfg = P.Config.RaphaelSolverConfig;
            if (!cfg.CollectableSaveDelineations || !cfg.ShowSpecialistSettings || !craft.Specialist || !CraftingLists.NqMaterialCheck.IsCheckedCollectable(craft.Recipe))
                return 0;
            return CraftingLists.NqMaterialCheck.CollectableTarget(craft, P.Config.SolverCollectibleMode);
        }

        /// <summary>這組條件第一次求解時的設定（配方視窗、自動產生、背景求解共用）。</summary>
        internal static RaphaelSolutionConfig DefaultSolveConfig(CraftState craft)
        {
            var cfg = P.Config.RaphaelSolverConfig;
            var specialist = cfg.ShowSpecialistSettings && craft.Specialist;
            var withhold = specialist && DelineationSavingTarget(craft) > 0;
            return new()
            {
                EnsureReliability = cfg.AllowEnsureReliability,
                BackloadProgress = cfg.AllowBackloadProgress,
                HeartAndSoul = specialist && !withhold,
                QuickInno = specialist && !withhold,
                DelineationsWithheld = withhold,
            };
        }

        /// <summary>這次求解要套省圖紙：回目標門檻，否則 0。</summary>
        private static int DelineationTargetFor(CraftState craft, RaphaelSolutionConfig config)
            => config.DelineationsWithheld && !config.HeartAndSoul && !config.QuickInno ? DelineationSavingTarget(craft) : 0;

        internal static bool UsesDelineationActions(MacroSolverSettings.Macro macro)
        {
            foreach (var step in macro.Steps)
                if (step.Action is Skills.HeartAndSoul or Skills.QuickInnovation)
                    return true;
            return false;
        }

        internal static string CollectableTierName() => P.Config.SolverCollectibleMode switch { 1 => "Minimum".Loc(), 2 => "Middle".Loc(), _ => "Maximum".Loc() };

        // 配方視窗每幀畫：段數設定沒變就沿用。
        private static (int Mode, string Text)? withheldNote;

        private static string WithheldNote()
        {
            var mode = P.Config.SolverCollectibleMode;
            if (withheldNote is not { } n || n.Mode != mode)
                withheldNote = n = (mode, "Collectable: solving without ?? and ?? first; they are allowed only if the ?? tier can't be reached without them (saves Crafter's Delineations).".Loc(
                    Skills.HeartAndSoul.NameOfAction(), Skills.QuickInnovation.NameOfAction(), CollectableTierName()));
            return n.Text;
        }

        internal readonly record struct CliRun(string Output, string Error, int ExitCode);

        internal enum DelineationOutcome
        {
            /// <summary>不帶這兩招也做得到目標，用不帶的解。</summary>
            WithoutReaches,
            /// <summary>做不到，帶這兩招的解較好，改用它。</summary>
            WithNeeded,
            /// <summary>做不到，但帶了也沒有比較好（或求解失敗），照用不帶的結果。</summary>
            WithNotBetter,
            /// <summary>帶這兩招的求解被取消。</summary>
            Cancelled,
        }

        /// <summary>不帶的解做不到目標時，帶這兩招的解要做得完，且品質（夾上限）嚴格較高才改用；不帶的做不完時只要做得完。</summary>
        internal static bool PreferDelineationSolution(PlanOutcome withoutPlan, PlanOutcome withPlan)
            => withPlan.Done && (!withoutPlan.Done || withPlan.Quality > withoutPlan.Quality);

        /// <summary>
        /// <paramref name="result"/> 是不帶專心致志與快速改革的 raphael-cli 結果；換成帶的結果時一併換 <paramref name="backload"/>。
        /// <paramref name="run"/> 回 null＝被取消。背景執行緒呼叫。
        /// </summary>
        internal static DelineationOutcome ChooseDelineationSolution(string key, CraftState craft, int target, ref CliRun result, ref bool backload,
            string withArguments, bool withBackload, Func<string, CliRun?> run, out string detail)
        {
            var withoutMacro = result.ExitCode == 0 ? NewSolution(key, craft, result.Output, backload) : null;
            var withoutPlan = withoutMacro is { Steps.Count: > 0 } ? EvaluatePlan(craft, withoutMacro.Steps) : default;
            if (withoutPlan.Done && withoutPlan.Quality >= target)
            {
                detail = $"品質 {withoutPlan.Quality}（門檻 {target}）、{withoutPlan.Steps} 步、{withoutPlan.Seconds:0.#} 秒";
                return DelineationOutcome.WithoutReaches;
            }
            if (run(withArguments) is not { } withRun)
            {
                detail = $"不帶的解品質 {Describe(withoutPlan)}（門檻 {target}），帶的解還沒求完就被停止";
                return DelineationOutcome.Cancelled;
            }
            var withMacro = withRun.ExitCode == 0 ? NewSolution(key, craft, withRun.Output, withBackload) : null;
            var withPlan = withMacro is { Steps.Count: > 0 } ? EvaluatePlan(craft, withMacro.Steps) : default;
            detail = $"品質 不帶 {(withoutMacro == null ? $"求解失敗（{DescribeCliFailure(result.Error, result.ExitCode)}）" : Describe(withoutPlan))}"
                + $"→帶 {(withMacro == null ? $"求解失敗（{DescribeCliFailure(withRun.Error, withRun.ExitCode)}）" : Describe(withPlan))}（門檻 {target}）、步數 {withoutPlan.Steps}→{withPlan.Steps}";
            if (withMacro == null || !PreferDelineationSolution(withoutPlan, withPlan))
                return DelineationOutcome.WithNotBetter;
            result = withRun;
            backload = withBackload;
            return DelineationOutcome.WithNeeded;
        }

        /// <summary>跑一次 raphael-cli 等它結束；<paramref name="token"/> 取消就砍掉並回 null。</summary>
        private static CliRun? RunCli(string arguments, CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return null;
            using var process = new Process { StartInfo = CliStartInfo(arguments) };
            using (token.Register(() =>
            {
                try
                {
                    process.Kill();
                }
                catch (Exception)
                {
                }
            }))
            {
                process.Start();
                var errorTask = process.StandardError.ReadToEndAsync();
                var output = process.StandardOutput.ReadToEnd();
                var error = errorTask.Result.Trim();
                process.WaitForExit();
                return token.IsCancellationRequested ? null : new CliRun(output, error, process.ExitCode);
            }
        }

        // 同一道配方每次載入只在聊天欄說一次（換食物能力值變了會重求）。
        private static readonly ConcurrentDictionary<uint, byte> DelineationNoticed = new();

        private static string? DelineationNotice(CraftState craft)
        {
            if (!DelineationNoticed.TryAdd(craft.RecipeId, 0))
                return null;
            return "Raphael: ?? can't reach the ?? collectability tier without ?? and ??, so they stay allowed for it (uses a Crafter's Delineation).".Loc(
                craft.Recipe.ItemResult.ValueNullable?.Name.ToString() ?? craft.RecipeId.ToString(), CollectableTierName(),
                Skills.HeartAndSoul.NameOfAction(), Skills.QuickInnovation.NameOfAction());
        }

        // 每個鍵每次載入只判一次、最多重求一次。
        private static readonly ConcurrentDictionary<string, byte> DelineationChecked = new();

        /// <summary>快取的收藏品解用到專心致志或快速改革、是沒判過省圖紙的舊解，而這組條件現在會先不帶 ⇒ 值得重求一次。</summary>
        internal static bool NeedsDelineationRefresh(CraftState craft, MacroSolverSettings.Macro solution, string? key = null)
            => !solution.Options.RaphaelDelineationChecked
            && UsesDelineationActions(solution)
            && (!TempConfigs.TryGetValue(key ?? GetKey(craft), out var c) || c.DelineationsWithheld)
            && DelineationSavingTarget(craft) > 0;

        /// <summary>同 <see cref="TryRefreshReliability"/>，判準換成 <see cref="NeedsDelineationRefresh"/>。只在框架執行緒呼叫。</summary>
        internal static bool TryRefreshDelineation(CraftState craft, MacroSolverSettings.Macro solution, string? key = null)
        {
            if (solution.Options.RaphaelDelineationChecked || !P.Config.RaphaelSolverConfig.CollectableSaveDelineations)
                return false;
            key ??= GetKey(craft);
            if (Tasks.ContainsKey(key) || !DelineationChecked.TryAdd(key, 0) || !NeedsDelineationRefresh(craft, solution, key))
                return false;
            if (!TryAutoBuild(craft, null, solution))
                return false;
            Svc.Log.Information($"Raphael:配方 {craft.RecipeId} 的快取解用到專心致志或快速改革，是收藏品，照省圖紙的規則重求一次（舊解留著，求出來才換掉）。");
            return true;
        }
    }
}
