using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.LanguageHelpers;
using ECommons.Logging;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;
using System;
using TcUiKit;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Artisan.UI
{
    internal static class MacroUI
    {
        private static string _newMacroName = string.Empty;
        private static bool _keyboardFocus;
        private const string MacroNamePopupLabel = "Macro Name";
        private static bool reorderMode = false;
        private static MacroSolverSettings.Macro? selectedAssignMacro;

        private static int quickAssignLevel = 1;
        private static int quickAssignDifficulty = 9;
        private static int quickAssignQuality = 80;

        private static List<int> quickAssignPossibleDifficulties = new();
        private static int quickAssignMaxDifficulty => quickAssignPossibleDifficulties.LastOrDefault();
        private static int quickAssignMinDifficulty => quickAssignPossibleDifficulties.FirstOrDefault();

        private static List<int> quickAssignPossibleQualities = new();
        private static int quickAssignMaxQuality => quickAssignPossibleQualities.LastOrDefault();
        private static int quickAssignMinQuality => quickAssignPossibleQualities.FirstOrDefault();

        private static bool[] quickAssignJobs = new bool[8];
        private static Dictionary<int, bool> quickAssignDurabilities = new();
        private static bool quickAssignCannotHQ = false;

        internal static void Draw()
        {
            ImGui.TextUnformatted("Macros".Loc());
            TcUi.InfoMarker("This tab will allow you to add macros that Artisan can use instead of its own decisions. Once you create a new macro, click on it from the list below to open up the macro editor window for your macro.".Loc());
            ImGui.Separator();

            if (Svc.ClientState.IsLoggedIn && Crafting.CurState is not Crafting.State.IdleNormal and not Crafting.State.IdleBetween)
            {
                ImGui.Text(SharedText.CraftingInProgressSettingsLocked.Loc());
                return;
            }
            ImGui.Spacing();
            if (ImGui.Button("Import Macro From Clipboard".Loc()))
                OpenMacroNamePopup(MacroNameUse.FromClipboard);

            if (ImGui.Button("Import Macro From Clipboard (Artisan Export)".Loc()))
            {
                try
                {
                    var import = JsonConvert.DeserializeObject<MacroSolverSettings.Macro>(ImGui.GetClipboardText());
                    if (import != null)
                    {
                        P.Config.MacroSolverConfig.AddNewMacro(import);
                        P.Config.Save();
                    }
                }
                catch (Exception ex)
                {
                    ex.Log();
                    Notify.Error("Unable to import.".Loc());
                }
            }

            if (ImGui.Button("New Macro".Loc()))
                OpenMacroNamePopup(MacroNameUse.NewMacro);

            DrawMacroNamePopup(MacroNameUse.FromClipboard);
            DrawMacroNamePopup(MacroNameUse.NewMacro);

            if (P.Config.MacroSolverConfig.Macros.Count > 0)
            {
                if (P.Config.MacroSolverConfig.Macros.Count > 1)
                    ImGui.Checkbox("Reorder Mode (Click and Drag to Reorder)".Loc(), ref reorderMode);
                else
                    reorderMode = false;

                if (reorderMode)
                    ImGuiEx.CenterColumnText("Reorder Mode".Loc());
                else
                    ImGuiEx.CenterColumnText("Macro Editor Select".Loc());

                if (ImGui.BeginChild("##selector", new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetContentRegionAvail().Y), true))
                {
                    for (int i = 0; i < P.Config.MacroSolverConfig.Macros.Count; i++)
                    {
                        var m = P.Config.MacroSolverConfig.Macros[i];
                        int cpCost = GetCPCost(m);
                        var selected = ImGui.Selectable("?? (CP Cost: ??) (ID: ??)".Loc(m.Name, cpCost, m.ID) + $"###{m.ID}");

                        if (ImGui.IsItemActive() && !ImGui.IsItemHovered() && reorderMode)
                        {
                            int i_next = i + (ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Y < 0f ? -1 : 1);
                            if (i_next >= 0 && i_next < P.Config.MacroSolverConfig.Macros.Count)
                            {
                                P.Config.MacroSolverConfig.Macros[i] = P.Config.MacroSolverConfig.Macros[i_next];
                                P.Config.MacroSolverConfig.Macros[i_next] = m;
                                P.Config.Save();
                                ImGui.ResetMouseDragDelta();
                            }
                        }

                        if (selected && !reorderMode && !P.ws.Windows.Any(x => x.WindowName.Contains(m.ID.ToString())))
                        {
                            new MacroEditor(m);
                        }
                    }

                }
                ImGui.EndChild();
            }
            else
            {
                selectedAssignMacro = null;
            }
        }

        public static int GetCPCost(MacroSolverSettings.Macro m)
        {
            Skills previousAction = Skills.None;
            bool advancedComboReady = false;
            int output = 0;
            foreach (var step in m.Steps)
            {
                // 連擊佔位步驟照巨集解算器的規則換成實際技能，後面的步驟才看得到真正的前一招。
                var action = step.Action switch
                {
                    Skills.TouchCombo => Simulator.NextTouchCombo(new StepState { PrevComboAction = previousAction, AdvancedTouchComboReady = advancedComboReady }, AllSkillsUnlocked),
                    Skills.TouchComboRefined => Simulator.NextTouchComboRefined(new StepState { PrevComboAction = previousAction }, AllSkillsUnlocked),
                    _ => step.Action,
                };
                output += Simulator.GetBaseCPCost(action, previousAction, advancedComboReady);
                advancedComboReady = Simulator.AdvancedTouchComboReadyAfter(action, previousAction);
                previousAction = action;
            }
            return output;
        }

        // 巨集頁不知道會由哪個等級的角色來做，照全部技能都學會算。
        private static readonly CraftState AllSkillsUnlocked = new() { StatLevel = int.MaxValue };

        public static double GetMacroLength(MacroSolverSettings.Macro m)
        {
            double output = 0;
            var delay = (double)P.Config.AutoDelay + (P.Config.DelayRecommendation ? P.Config.RecommendationDelay : 0);
            var delaySeconds = delay / 1000;

            foreach (var step in m.Steps)
            {
                if (step.Action.ActionIsLengthyAnimation())
                {
                    output += 2.5 + delaySeconds;
                }
                else
                {
                    output += 1.25 + delaySeconds;
                }
            }

            return Math.Round(output, 2);

        }

        public static float GetTeamcraftMacroLength(MacroSolverSettings.Macro m)
        {
            float output = 0;
            foreach (var step in m.Steps)
            {
                if (step.Action.ActionIsLengthyAnimation())
                {
                    output += 3f;
                }
                else
                {
                    output += 2f;
                }
            }

            return output;

        }

        private static void DrawMacroNamePopup(MacroNameUse use)
        {
            if (ImGui.BeginPopup($"{MacroNamePopupLabel}{use}"))
            {
                if (_keyboardFocus)
                {
                    ImGui.SetKeyboardFocusHere();
                    _keyboardFocus = false;
                }

                if (ImGui.InputText("Macro Name".Loc() + "##macroName", ref _newMacroName, 64, ImGuiInputTextFlags.EnterReturnsTrue) && _newMacroName.Any())
                {
                    switch (use)
                    {
                        case MacroNameUse.NewMacro:
                            MacroSolverSettings.Macro newMacro = new();
                            newMacro.Name = _newMacroName;
                            P.Config.MacroSolverConfig.AddNewMacro(newMacro);
                            P.Config.Save();
                            new MacroEditor(newMacro);
                            break;
                        case MacroNameUse.FromClipboard:
                            try
                            {
                                var steps = ParseMacro(ImGui.GetClipboardText(), false);
                                if (steps.Count > 0)
                                {
                                    var macro = new MacroSolverSettings.Macro();
                                    macro.Name = _newMacroName;
                                    macro.Steps = steps;
                                    P.Config.MacroSolverConfig.AddNewMacro(macro);
                                    P.Config.Save();
                                    DuoLog.Information("?? has been saved.".Loc(macro.Name));
                                }
                                else
                                {
                                    DuoLog.Error("Unable to parse clipboard. Please check your clipboard contains a working macro with actions.".Loc());
                                }
                            }
                            catch (Exception e)
                            {
                                Svc.Log.Information($"Could not save new Macro from Clipboard:\n{e}");
                            }

                            break;
                    }

                    _newMacroName = string.Empty;
                    ImGui.CloseCurrentPopup();
                }

                ImGui.EndPopup();
            }
        }

        public static List<MacroSolverSettings.MacroStep> ParseMacro(string text, bool raphParseEN = false)
        {
            var res = new List<MacroSolverSettings.MacroStep>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return res;
            }

            using (System.IO.StringReader reader = new System.IO.StringReader(text))
            {
                string line = "";
                while ((line = reader.ReadLine()!) != null)
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 1) continue;

                    var iStart = 0;
                    if (parts[0].Equals("/ac", StringComparison.CurrentCultureIgnoreCase) || parts[0].Equals("/action", StringComparison.CurrentCultureIgnoreCase))
                        ++iStart;
                    else if (parts[0].Contains("/", StringComparison.CurrentCultureIgnoreCase))
                        continue;

                    var builder = new StringBuilder();
                    for (int i = iStart; i < parts.Length; i++)
                    {
                        if (parts[i].Contains("<")) continue;
                        builder.Append(parts[i]);
                        builder.Append(" ");
                    }
                    var action = builder.ToString().Trim();
                    action = action.Replace("\"", "");
                    if (string.IsNullOrEmpty(action)) continue;

                    if (action.Equals("Artisan Recommendation", StringComparison.CurrentCultureIgnoreCase) || action.Equals("Artisan Recommendation".Loc(), StringComparison.CurrentCultureIgnoreCase) || action.Equals("*"))
                    {
                        res.Add(new() { Action = Skills.None });
                        continue;
                    }

                    var act = Enum.GetValues(typeof(Skills)).Cast<Skills>().FirstOrDefault(s => s.NameOfAction(raphParseEN).Equals(action, StringComparison.CurrentCultureIgnoreCase));
                    if (act == default)
                    {
                        act = Enum.GetValues(typeof(Skills)).Cast<Skills>().FirstOrDefault(s => s.NameOfAction(raphParseEN).Replace(" ", "").Replace("'", "").Equals(action, StringComparison.CurrentCultureIgnoreCase));
                        if (act == default)
                        {
                            DuoLog.Error("Unable to parse action: ??".Loc(action));
                            continue;
                        }
                    }
                    res.Add(new() { Action = act });
                }
            }
            return res;
        }

        private static void OpenMacroNamePopup(MacroNameUse use)
        {
            _newMacroName = string.Empty;
            _keyboardFocus = true;
            ImGui.OpenPopup($"{MacroNamePopupLabel}{use}");
        }

        internal static List<MacroSolverSettings.MacroStep> ParseMacro(IEnumerable<int> skillIds)
        {
            var res = new List<MacroSolverSettings.MacroStep>();
            if (skillIds.Count() == 0)
            {
                return res;
            }

            foreach (var item in skillIds)
            {
                var act  = (Skills)item;
                res.Add(new() { Action = act });
            }

            return res;
        }

        internal enum MacroNameUse
        {
            SaveCurrent,
            NewMacro,
            DuplicateMacro,
            FromClipboard,
        }
    }
}
