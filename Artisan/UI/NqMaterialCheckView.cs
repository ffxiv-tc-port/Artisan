using Artisan.CraftingLists;
using Artisan.RawInformation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.LanguageHelpers;
using OtterGui.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using TcUiKit;
using static Artisan.CraftingLists.NqMaterialCheck;

namespace Artisan.UI;

/// <summary>清單編輯器「素材要不要 HQ」分頁。只在繪製（框架）執行緒呼叫；不按按鈕就什麼都不做。</summary>
internal sealed class NqMaterialCheckView(NewCraftingList list) : IDisposable
{
    private sealed record Line(string Name, string Result, string Reason, Vector4 Color, bool Change);

    private readonly NqMaterialCheck check = new();
    private Report? built;
    private readonly List<Line> lines = new();
    private readonly List<Line> changeLines = new();
    private string summary = string.Empty;
    private bool onlyChanges;
    private string? notice;
    private bool cliMissing;
    private string? startError;

    public void Dispose() => check.Dispose();

    /// <returns>true＝清單選項改了（呼叫端要重建素材表）。</returns>
    internal bool Draw()
    {
        var changed = false;
        if (check.Running)
        {
            ImGui.TextUnformatted("Solving ?? / ??...".Loc(check.Done, check.Total));
            ImGui.SameLine();
            if (ImGui.Button("Stop checking".Loc()))
                check.Cancel();
        }
        else
        {
            if (ImGui.Button("Check which materials don't need HQ".Loc()))
            {
                notice = null;
                startError = null;
                try
                {
                    cliMissing = !check.Start(list);
                }
                catch (Exception ex)
                {
                    startError = ex.Message;
                    FaultOnce.Report("檢查哪些素材不必 HQ", ex);
                }
            }
            ImGui.SameLine();
            if (TcUi.InfoMarker())
            {
                using var tip = TcUi.BeginTooltip();
                ImGui.TextUnformatted("For each finished item, Raphael solves with your current stats, NQ materials only and the worst condition sequence. Materials used only by items that still reach max quality can be set to Quick Synthesis. The list does not change until you press Apply.".Loc());
                ImGui.Spacing();
                ImGui.TextUnformatted("Stats are each job's gearset plus the food and medicine set for that row (no company buff). Check again after changing gear or consumables.".Loc());
            }
        }

        if (cliMissing)
            ImGui.TextColored(ImGuiColors.DalamudRed, "raphael-cli.exe was not found next to Artisan.".Loc());
        if ((startError ?? check.Failure) is { } failure)
            ImGui.TextColored(ImGuiColors.DalamudRed, "Check failed: ??".Loc(failure));

        var report = check.Result;
        if (report == null || check.Running)
            return false;

        if (!ReferenceEquals(report, built))
        {
            try
            {
                Build(report);
            }
            catch (Exception ex)
            {
                built = report;
                lines.Clear();
                changeLines.Clear();
                summary = "Check failed: ??".Loc(ex.Message);
                FaultOnce.Report("素材不必 HQ 報告", ex);
            }
        }

        ImGui.TextWrapped(summary);

        var applied = check.IsApplied(list);
        var stale = !applied && check.IsStale(list);
        var processing = CraftingListUI.Processing;
        var canApply = !applied && !stale && !processing && changeLines.Count > 0;
        if (!canApply)
            ImGui.BeginDisabled();
        if (ImGui.Button("Apply: set ?? row(s) to Quick Synthesis".Loc(changeLines.Count)))
        {
            var ids = check.Apply(list);
            if (ids != null)
            {
                notice = "Set ?? row(s) to Quick Synthesis.".Loc(ids.Count);
                changed = true;
            }
        }
        if (!canApply)
            ImGui.EndDisabled();

        if (applied && check.LastAppliedCount > 0)
        {
            ImGui.SameLine();
            var undoDisabled = processing;
            if (undoDisabled)
                ImGui.BeginDisabled();
            if (ImGui.Button("Undo last apply".Loc()))
            {
                var n = check.Undo(list);
                if (n >= 0)
                {
                    notice = "Restored ?? row(s).".Loc(n);
                    changed = true;
                }
            }
            if (undoDisabled)
                ImGui.EndDisabled();
        }

        if (processing && !applied)
            ImGui.TextColored(ImGuiColors.DalamudYellow, "Cannot apply while a crafting list is running.".Loc());
        if (stale)
            ImGui.TextColored(ImGuiColors.DalamudYellow, "The list changed after this check. Check again before applying.".Loc());
        if (notice != null)
            ImGui.TextColored(ImGuiColors.HealerGreen, notice);

        ImGui.Checkbox("Show only rows that change".Loc(), ref onlyChanges);
        DrawTable(onlyChanges ? changeLines : lines);
        return changed;
    }

    private void DrawTable(List<Line> rows)
    {
        if (rows.Count == 0)
            return;
        using var table = ImRaii.Table("###NqMaterialCheckTable", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
            new Vector2(0, Math.Max(TcUi.Px(120), ImGui.GetContentRegionAvail().Y)));
        if (!table)
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item".Loc(), ImGuiTableColumnFlags.WidthFixed, TcUi.Px(220));
        ImGui.TableSetupColumn("Result###NqMatResult".Loc(), ImGuiTableColumnFlags.WidthFixed, TcUi.Px(150));
        ImGui.TableSetupColumn("Reason###NqMatReason".Loc(), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        var clipper = default(ImGuiListClipper);
        clipper.Begin(rows.Count);
        try
        {
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var row = rows[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(row.Color, row.Result);
                    ImGui.TableNextColumn();
                    // 列高固定，clipper 才算得準；放不下的理由看說明框。
                    ImGui.TextUnformatted(row.Reason);
                    if (row.Reason.Length > 0 && ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.TextUnformatted(row.Reason);
                        ImGui.EndTooltip();
                    }
                }
            }
        }
        finally
        {
            clipper.End();
        }
    }

    private void Build(Report report)
    {
        built = report;
        lines.Clear();
        changeLines.Clear();
        int keep = 0, full = 0, shortOf = 0, unknown = 0;
        var users = Users(report.Rows);
        foreach (var row in report.Rows)
        {
            var name = row.RecipeId.NameOfRecipe();
            var solve = report.Solves.GetValueOrDefault(row.RecipeId);
            string result, reason;
            var color = ImGuiColors.DalamudWhite;
            switch (row.Kind)
            {
                case NqRowKind.Change:
                    result = "Set to Quick Synthesis".Loc();
                    color = ImGuiColors.HealerGreen;
                    var byIds = users.GetValueOrDefault(row.RecipeId);
                    var by = byIds is { Count: > 0 } ? string.Join("、", byIds.Select(x => x.NameOfRecipe())) : "?";
                    var quick = LuminaSheets.RecipeSheet![row.RecipeId].CanQuickSynth && P.ri.HasRecipeCrafted(row.RecipeId);
                    reason = "Used by: ??".Loc(by) + " " + (quick ? "Will Quick Synthesize (NQ materials only).".Loc() : "Cannot Quick Synthesize yet: normal craft, progress only.".Loc());
                    break;
                case NqRowKind.AlreadyNq:
                    result = "Already Quick Synthesis".Loc();
                    color = ImGuiColors.DalamudGrey;
                    reason = string.Empty;
                    break;
                case NqRowKind.Product:
                    (result, reason, color) = ProductText(row, solve);
                    if (solve?.Outcome == NqSolveOutcome.Full) full++;
                    else if (solve?.Outcome == NqSolveOutcome.Short) shortOf++;
                    else if (row.HasListIngredients && solve != null) unknown++;
                    break;
                default:
                    result = "Keep as is".Loc();
                    keep++;
                    reason = KeepReason(row);
                    if (row.NeedsHqInputs && solve != null)
                        reason += " " + SolveText(solve);
                    break;
            }
            var line = new Line(name, result, reason, color, row.Kind == NqRowKind.Change);
            lines.Add(line);
            if (line.Change)
                changeLines.Add(line);
        }

        summary = "?? row(s) can change to Quick Synthesis, ?? stay as they are. Finished items: ?? reach max with NQ, ?? need HQ, ?? unknown.".Loc(changeLines.Count, keep, full, shortOf, unknown)
            + " " + "Solved ?? shape(s) in ?? s.".Loc(report.Jobs, Math.Round(report.Elapsed.TotalSeconds, 1));

        var unknownNames = report.Rows.Where(x => x.Kind == NqRowKind.Product && report.Solves.GetValueOrDefault(x.RecipeId) is { Outcome: NqSolveOutcome.Unknown })
            .Take(10).Select(x => $"{x.RecipeId.NameOfRecipe()}({report.Solves[x.RecipeId].Fail})");
        Svc.Log.Information($"[Artisan][素材不必 HQ] 清單「{list.Name}」檢查完：可改 {changeLines.Count} 列（{string.Join("、", changeLines.Take(20).Select(x => x.Name))}）、照舊 {keep} 列；成品 做得滿 {full}／要 HQ {shortOf}／不確定 {unknown}（{string.Join("、", unknownNames)}）；求解 {report.Jobs} 組 {report.Elapsed.TotalSeconds:F1} 秒。");
    }

    private static Dictionary<uint, List<uint>> Users(IReadOnlyList<NqCheckRow> rows)
    {
        var sheet = LuminaSheets.RecipeSheet!;
        var byItem = new Dictionary<uint, List<uint>>();
        foreach (var row in rows)
        {
            if (!sheet.TryGetValue(row.RecipeId, out var r))
                continue;
            foreach (var ing in r.Ingredients().Where(x => x.Amount > 0 && x.Item.RowId != 0).Select(x => x.Item.RowId).Distinct())
            {
                if (!byItem.TryGetValue(ing, out var l))
                    byItem[ing] = l = new List<uint>();
                l.Add(row.RecipeId);
            }
        }
        var result = new Dictionary<uint, List<uint>>();
        foreach (var row in rows)
        {
            if (sheet.TryGetValue(row.RecipeId, out var r) && byItem.TryGetValue(r.ItemResult.RowId, out var u))
                result[row.RecipeId] = u.Where(x => x != row.RecipeId).ToList();
        }
        return result;
    }

    private static (string Result, string Reason, Vector4 Color) ProductText(NqCheckRow row, SolveResult? solve)
    {
        if (!row.HasListIngredients)
            return ("Finished item".Loc(), "Uses no material crafted in this list.".Loc(), ImGuiColors.DalamudWhite);
        if (solve == null)
        {
            var r = LuminaSheets.RecipeSheet![row.RecipeId];
            return ("Finished item".Loc(), r.CanHq ? QualityGatedText() : "This item has no HQ.".Loc(), ImGuiColors.DalamudWhite);
        }
        return solve.Outcome switch
        {
            NqSolveOutcome.Full => ("Finished: OK with NQ".Loc(), SolveText(solve), ImGuiColors.HealerGreen),
            NqSolveOutcome.Short => ("Finished: needs HQ".Loc(), SolveText(solve), ImGuiColors.DalamudYellow),
            _ => ("Finished: ?".Loc(), SolveText(solve), ImGuiColors.DalamudGrey),
        };
    }

    private static string QualityGatedText() => "Expert, collectable, required-quality or cosmic recipe: quality matters, not checked.".Loc();

    internal static string SolveText(SolveResult solve) => solve.Fail switch
    {
        SolveFail.None when solve.Collectable => "Worst case with NQ materials: ?? / collectable tier threshold ??".Loc(solve.FinalQuality, solve.Cap),
        SolveFail.None => "Worst case with NQ materials: ?? / max ??".Loc(solve.FinalQuality, solve.Cap),
        SolveFail.NoThreshold => "Unknown: no collectability thresholds found for this item.".Loc(),
        SolveFail.NoStats => "Unknown: no stats for this job (no gearset).".Loc(),
        SolveFail.NotRaphael => "Unknown: this recipe is not solved by Raphael (not assigned, and automatic generation is off).".Loc(),
        SolveFail.SirenAuto => "Unknown: this recipe is crafted by SirenCraft (experimental, selected automatically), not by Raphael.".Loc(),
        SolveFail.Level => "Unknown: job level is below the recipe level.".Loc(),
        SolveFail.Timeout => "Unknown: solving timed out.".Loc(),
        _ => "Unknown: solving failed (??).".Loc(solve.Detail),
    };

    private static string KeepReason(NqCheckRow row) => row.Kind switch
    {
        NqRowKind.KeepConsumerNeedsHq when row.Related != 0 => "Also used by ??, which needs HQ materials.".Loc(row.Related.NameOfRecipe()),
        NqRowKind.KeepConsumerNeedsHq => "Used by a recipe that needs HQ materials.".Loc(),
        NqRowKind.KeepSurplus => "The list makes ?? more than it uses; the rest may be wanted as HQ.".Loc(row.Related),
        NqRowKind.KeepIngredientHq => "Its material ?? stays HQ, and Quick Synthesis takes NQ materials only.".Loc(row.Related.NameOfRecipe()),
        NqRowKind.KeepLocked => "Skipped, or quantity is 0.".Loc(),
        NqRowKind.KeepQualityGated => QualityGatedText(),
        _ => string.Empty,
    };
}
