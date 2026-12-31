using Artisan.Autocraft;
using Artisan.ContextMenus;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.IPC;
using Artisan.RawInformation;
using Artisan.RawInformation.Character;
using Artisan.UI;
using Artisan.Universalis;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface.Style;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using ECommons;
using ECommons.Automation.LegacyTaskManager;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using ECommons.Logging;
using OtterGui.Classes;
using PunishLib;
using System;
using System.Linq;

namespace Artisan;

public unsafe class Artisan : IDalamudPlugin
{
    public string Name => "Artisan";
    private const string commandName = "/artisan";
    internal static Artisan P = null!;
    internal PluginUI PluginUi;
    internal WindowSystem ws;
    internal Configuration Config;
    internal CraftingWindow cw;
    internal RecipeInformation ri;
    internal TaskManager TM;
    internal TaskManager CTM;
    internal TextureCache Icons;
    internal UniversalisClient UniversalsisClient;

    internal StyleModel Style;
    internal bool StylePushed = false;

    public Artisan(IDalamudPluginInterface pluginInterface)
    {
        ECommonsMain.Init(pluginInterface, this, Module.All);
        ECommons.LanguageHelpers.Localization.Init("ChineseTraditional");
        PunishLibMain.Init(pluginInterface, "Artisan", new AboutPlugin() { IconPath = LocalIconPath(pluginInterface) });
        P = this;

        LuminaSheets.Init();
        P.Config = Configuration.Load();
        //P.Config.ScriptSolverConfig.Init();

        TM = new();
        CTM = new();
#if !DEBUG
        TM.ShowDebug = false;
        CTM.ShowDebug = false;
#endif
        ws = new();
        ri = new();
        Icons = new(Svc.Data, Svc.Texture);
        Config = P.Config;
        PluginUi = new();

        Svc.Commands.AddHandler(commandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Opens the Artisan menu, or closes it if already open.".Loc() + "\n" +
            "/artisan lists → Open Lists.".Loc() + "\n" +
            "/artisan lists <ID> → Opens specific list by ID.".Loc() + "\n" +
            "/artisan lists <ID> start → Starts specific list by ID.".Loc() + "\n" +
            "/artisan lists stop → Cancels the running list (the craft in progress is finished first).".Loc() + "\n" +
            "/artisan macros → Open Macros.".Loc() + "\n" +
            "/artisan macros <ID> → Opens specific macro by ID.".Loc() + "\n" +
            "/artisan endurance → Open Endurance.".Loc() + "\n" +
            "/artisan endurance start|stop → Starts or stops endurance mode.".Loc() + "\n" +
            "/artisan settings → Open Settings.".Loc() + "\n" +
            "/artisan workshop → Open FC Workshops.".Loc() + "\n" +
            "/artisan builder → Open List Builder.".Loc() + "\n" +
            "/artisan search → Open Recipe Search.".Loc() + "\n" +
            "/artisan search <text> → Opens Recipe Search with <text> in the name box.".Loc() + "\n" +
            "/artisan sim → Open Simulator.".Loc() + "\n" +
            "/artisan automode → Toggles Automatic Action Execution Mode on/off.".Loc(),
            ShowInHelp = true,
        });

        Svc.PluginInterface.UiBuilder.Draw += ws.Draw;
        Svc.PluginInterface.UiBuilder.OpenConfigUi += DrawConfigUI;
        Svc.PluginInterface.UiBuilder.OpenMainUi += DrawConfigUI;

        Style = StyleModel.Deserialize("DS1H4sIAAAAAAAACq1YS3PbNhD+Kx2ePR6AeJG+xXYbH+KOJ3bHbW60REusaFGlKOXhyX/v4rEACEqumlY+ECD32/cuFn7NquyCnpOz7Cm7eM1+zy5yvfnDPL+fZTP4at7MHVntyMi5MGTwBLJn+HqWLZB46Ygbx64C5kQv/nRo8xXQ3AhZZRdCv2jdhxdHxUeqrJO3Ftslb5l5u/Fa2rfEvP0LWBkBPQiSerF1Cg7wApBn2c5wOMv2juNn9/zieH09aP63g+Kqyr1mI91mHdj5mj3UX4bEG+b5yT0fzRPoNeF1s62e2np+EuCxWc+7z5cLr1SuuCBlkTvdqBCEKmaQxCHJeZmXnFKlgMHVsmnnEZ5IyXMiFUfjwt6yCHvDSitx1212m4gHV0QURY4saMEYl6Q4rsRl18/rPuCZQ+rFJxeARwyAJb5fVmD4NBaJEK3eL331UscuAgflOcY0J5zLUioHpHmhCC0lCuSBwU23r3sfF/0N0wKdoxcGFqHezYZmHypJIkgiSCJIalc8NEM7Utb6ErWlwngt9aUoFRWSB3wilRUl5SRwISUFvhJt9lvDrMgLIjgLzK66tq0228j0H+R3W693l1UfmUd9kqA79MKn9/2sB9lPI8hbofb073vdh1BbQYRgqKzfGbTfTWVqHmnMOcXUpI6BXhzGJjEQCNULmy4x9GpZz1a3Vb8KqaIDz4RPVGZin6dlZPKDSS29baAyRqYfzVGnr0ekaaowTbEw9MLjLnfD0GGT1unHSSlKr2lRyqLA2qU5ESovi6m+lkvqYiZ1/ygxyqrgjDKF8Yr2lp1pd4R7dokhvOBUQk37TCVKQbX4TMVtyuymruKWJCURVEofClYWbNpWCQfFifDwsWnYyXXS8ZxDOI+H0uLToPzrhKg3VV8N3amt1dP/t5goW/E85pg2pB8N8sd623yr3/dNOPYVstELg9cLA8zFCJKapQpEYkPVi9CMA/L/Uv8hrk1hmg9WKKMQXyIxnGFrm6i06MkhBHlIiQ8rI0xx4k/rsLWBsWpbTmmhqFIypcvUHTRgQ859V/bbKaPf1s/dbBcfD0R6NnCWwg/dS3lB4MfQMSrnCY9EK8qEw9uUl4YdHjRQRVFTuu5mq2a9uOvrfVOH0SDHqtXxMjDfi1RA/fyyGb7G5y5KdJg8EnTXdsOHZl1vQyJJQrlCQTDsEBi80HdhO+VwrEP48hwdTRp202yHbgGzhRfu03/UCA4gjglDd44mUT2D2i4UH9coSy8mfjEYN54NfbcOOIZnn15M7YqAH5rFEmdl3eJ8r0N5E9zH0fz71nQQyN+1/zSP6yR2A/l93dazoY6n5DdyiumWc91Xi+u+2zxU/aI+Jipq2QD5tdrfgO3t2P5jcqz9gLEXAEjgFHzcMJUgr5uXyDQsNSxZtCvX81s3r1qLOw0EztC3ORiEs4vssu9W9fqn2263HqpmncFF016PqklGjh1kjQ2NUyUJH08mcIk9gSrqn+jg0XFoqeqTrmDPwQv+PDEr6wl3oljaxcRSRTCyMc/lJJ/lAcnNhMr3WWZ+ES3exrXE+HJ2yNOrowkb97A2cExdXcrYjaFToVDfGSMqnCaDa0pi/vzNMyLG/wQEyzmzfhx7KAwJUn93Fz6v5shD8B+DRAG4Oh+QHYapovAd3/OEQzuiDSdE4c8wjJHh7iiBFFozvP3+NxT8RWGlEQAA")!;

        CraftingProcessor.Setup();
        ConsumableChecker.Init();
        Endurance.Init();
        IPC.IPC.Init();
        ItemVendorLocation.Init();
        RetainerInfo.Init();
        CraftingListContextMenu.Init();
        UniversalsisClient = new();

        EnduranceCraftWatcher.Setup();
        ws.AddWindow(new RecipeWindowUI());
        ws.AddWindow(new ProcessingWindow());
        ws.AddWindow(new QuestHelper());
        cw = new();
        ws.AddWindow(cw);

        Svc.Framework.Update += OnFrameworkUpdate;
        Svc.ClientState.Logout += DisableEndurance;
        Svc.ClientState.Login += DisableEndurance;
        Svc.Condition.ConditionChange += Condition_ConditionChange;

        PluginUi.OpenWindow = OpenWindow.Main;

        ConvertCraftingLists();
    }

    /// <summary>
    /// 出貨包裡與外掛庫圖示相同的 Images/Icon.png；不存在時回 null（關於分頁沿用 manifest 的 IconUrl）。
    /// </summary>
    private static string? LocalIconPath(IDalamudPluginInterface pluginInterface)
    {
        var dir = pluginInterface.AssemblyLocation.DirectoryName;
        if (dir is null) return null;
        var path = System.IO.Path.Combine(dir, "Images/Icon.png");
        return System.IO.File.Exists(path) ? path : null;
    }

    private void DisableEndurance(int type, int code)
    {
        DutyPause.Cancel("登入或登出");
        Endurance.ToggleEndurance(false);
        CraftingListUI.Processing = false;
    }

    private void ConvertCraftingLists()
    {
        // 沒有舊格式清單就沒有東西要轉，不必每次載入都存一次檔。
        if (P.Config.CraftingLists.Count == 0)
            return;

        foreach (var list in P.Config.CraftingLists)
        {
            if (!P.Config.NewCraftingLists.Any(x => x.ID == list.ID))
            {
                NewCraftingList nl = new()
                {
                    ID = list.ID,
                    Name = list.Name,
                    Materia = list.Materia,
                    AddAsQuickSynth = list.AddAsQuickSynth,
                    Repair = list.Repair,
                    RepairPercent = list.RepairPercent,
                    SkipIfEnough = list.SkipIfEnough,
                    SkipLiteral = list.SkipLiteral,
                };

                foreach (var item in list.Items.Distinct())
                {
                    ListItem listItem = new ListItem();
                    var qty = list.Items.Count(x => x == item);
                    listItem.ID = item;
                    listItem.Quantity = qty;
                    if (list.ListItemOptions.TryGetValue(item, out var opts))
                    {
                        listItem.ListItemOptions = opts;
                    }
                    nl.Recipes.Add(listItem);
                }

                P.Config.NewCraftingLists.Add(nl);
                P.Config.Save();
            }
        }

        P.Config.CraftingLists.Clear();
        P.Config.Save();
    }


    private void Condition_ConditionChange(ConditionFlag flag, bool value)
    {

        if (flag == ConditionFlag.WaitingForDutyFinder && !value)
            DutyPause.OnPopClosed();
        if (flag == ConditionFlag.BoundByDuty && value)
            DutyPause.OnEnterDuty();

        if (P.Config.RequestToStopDuty)
        {
            // 使用者沒在跑自動化（例如自己手動製作）就不動：不然會關掉他自己開的製作筆記。
            if (flag == ConditionFlag.WaitingForDutyFinder && value && DutyPause.AutomationRunning)
            {
                IPC.IPC.StopCraftingRequest = true;
                PreCrafting.Tasks.Clear();
                PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));
                DutyPause.Arm();
            }
        }

        if (flag == ConditionFlag.BoundByDuty && !value
            && DutyPause.OnLeaveDuty(P.Config.RequestToStopDuty && P.Config.RequestToResumeDuty, out var resumeToken))
        {
            var resumeDelay = P.Config.RequestToResumeDelay;
            Svc.Framework.RunOnTick(() =>
            {
                if (DutyPause.TryConsumeResume(resumeToken))
                    IPC.IPC.StopCraftingRequest = false;
            }, TimeSpan.FromSeconds(resumeDelay));
        }
    }

    private void DisableEndurance()
    {
        DisableEndurance(0, 0);
    }

    // RecipeNote appear/disappear watcher (diagnostic for the stuck crafting list).
    private static bool _rnWasOpen;
    private static DateTime _rnOpenedAt;
    private static DateTime _rnLastLog = DateTime.MinValue;

    private static unsafe void WatchRecipeNote()
    {
        var addonPtr = Svc.GameGui.GetAddonByName("RecipeNote", 1).Address;
        var open = addonPtr != nint.Zero
                   && ((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)addonPtr)->IsVisible;
        if (open == _rnWasOpen)
            return;
        _rnWasOpen = open;

        // Rate cap so an open/close loop cannot flood the log.
        var quiet = (DateTime.Now - _rnLastLog).TotalMilliseconds >= 300;
        if (open)
        {
            _rnOpenedAt = DateTime.Now;
            if (quiet)
            {
                _rnLastLog = DateTime.Now;
                var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentRecipeNote.Instance();
                var active = agent != null && agent->AgentInterface.IsAgentActive();
                var agentAddonId = agent != null ? agent->AgentInterface.AddonId : 0;
                var openedMsg =
                    $"Artisan: RecipeNote OPENED - addon=0x{addonPtr:X}, "
                    + $"agentActive={active}, agentAddonId={agentAddonId}. "
                    + "If this window is visibly on screen while agentActive=False, "
                    + "AgentId.RecipeNote resolves to the wrong agent on this client.";
                // agentActive=True 是已確認的常態，只寫 Verbose；False 才是這條診斷要抓的異常，留 Information。
                if (active)
                    Svc.Log.Verbose(openedMsg);
                else
                    Svc.Log.Information(openedMsg);
            }
        }
        else if (quiet)
        {
            _rnLastLog = DateTime.Now;
            var ms = (int)(DateTime.Now - _rnOpenedAt).TotalMilliseconds;
            Svc.Log.Verbose($"Artisan: RecipeNote CLOSED after {ms} ms.");
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        // 「這扇窗按過了」守衛的解除點:放最前面、不受登入與任何開關限制(理由見 AddonPressGuard.Tick)。
        Step("AddonPressGuard.Tick", AddonPressGuard.Tick);
        // Artisan.IsBusy 是別的外掛高頻輪詢的 IPC 端點,不能讓它從呼叫端執行緒直接讀
        // TaskManager 的裸 List,也不能用五秒逾時的閘門把呼叫端卡住 ⇒ 由這裡每幀推一份快照。
        // 🔴 放在登入檢查之前、不受任何開關限制:登出那一幀也要發佈,
        //    否則快照會永遠停在登出前的「忙」。
        Step("PublishBusySnapshot", IPC.IPC.PublishBusySnapshot);
        // AllaganTools 的物品事件回呼跑在對方的執行緒上，只在那裡記筆數；真正的條件判斷與
        // 僱員快取清除在這裡做。放在登入檢查之前：排乾一定會發生，計數不會跨登入累積。
        Step("RetainerInfo.DrainInventoryEvents", RetainerInfo.DrainInventoryEvents);
        Step("RetainerInfo.RefreshAToolsIfRequested", RetainerInfo.RefreshAToolsIfRequested);
        Step("WatchRecipeNote", WatchRecipeNote);

        if (!Svc.ClientState.IsLoggedIn)
        {
            Step("Endurance.ToggleEndurance(false)", static () => Endurance.ToggleEndurance(false));
            CraftingListUI.Processing = false;
            // 沒登入時 UpdateCharaStats 不會跑：在這裡把部隊加成歸 0。
            CharacterInfo.FCCraftsmanshipParam = 0;
            return;
        }

        // 掛著的製作還在跑 ⇒ 把「停下來時說一句」重新舉起。耐力模式的中止路徑很多，
        // 這個「每幀重舉、送出即放下」的旗標是「一輪只說一句」唯一的保證。
        // 🔴 只是一個 bool 指派，不做任何 IPC、不讀遊戲結構。
        // 暫停中的清單不算在跑：停下時已經說過，暫停期間手動製作碰到同一個錯誤不再重喊。
        if (Endurance.Enable || (CraftingListUI.Processing && !CraftingListFunctions.Paused))
            TataruPraiseIPC.ArmStopNotice();

        Step("CharacterInfo.UpdateCharaStats", CharacterInfo.UpdateCharaStats);
        Step("Crafting.Update", Crafting.Update);
        Step("SimpleTweaks.DisableImprovedLogTweak", SimpleTweaks.DisableImprovedLogTweak);
        Step("PreCrafting.Update", PreCrafting.Update);
        Step("Endurance.Update", Endurance.Update);
        Step("CollectableSubcraftNq.Tick", CollectableSubcraftNq.Tick);
        Step("SirenEstimates.Tick", SirenEstimates.Tick);

        if (cw.RepeatTrial && !Endurance.Enable)
        {
            Step("Operations.RepeatTrialCraft", Operations.RepeatTrialCraft);
        }

        PluginUi.CraftingVisible = Crafting.CurState is not Crafting.State.IdleNormal and not Crafting.State.IdleBetween;

        if (!Endurance.Enable)
            Step("Endurance.DrawRecipeData", Endurance.DrawRecipeData);

        if (CraftingListUI.Processing && !CraftingListFunctions.Paused)
        {
            CraftingListFunctions.ListEndTime -= framework.UpdateDelta;
        }
    }

    // 每步各自隔離：一步擲例外不讓同幀後面的步驟跳過，下一幀照樣重跑；同一步同一種例外只記一次。
    // 傳入的都是靜態方法群組或不捕獲的 static lambda ⇒ 委派由編譯器快取，每幀不配置。
    private static void Step(string name, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            FaultOnce.Report("OnFrameworkUpdate " + name, ex);
        }
    }

    public void Dispose()
    {
        // 每一步各自 Safe：任何一步擲例外都不能跳過後面的 IPC 退訂（Chat2／AllaganTools／IPC 端點），
        // 否則 CallGate 會握著委派、整個舊版本卸不掉。
        // 卸載不會取消已排的 RunOnTick：先作廢，延遲到期的恢復就什麼都不做。
        ECommons.GenericHelpers.Safe(() => DutyPause.Cancel("插件卸載"));
        ECommons.GenericHelpers.Safe(CraftingLogic.Solvers.RaphaelCache.Dispose);
        ECommons.GenericHelpers.Safe(CraftingLogic.RequiredQualityPlan.Dispose);
        ECommons.GenericHelpers.Safe(NqMaterialCheck.CancelAll);
        ECommons.GenericHelpers.Safe(Teamcraft.Dispose);
        ECommons.GenericHelpers.Safe(() => PluginUi.Dispose());

        Svc.Commands.RemoveHandler(commandName);
        Svc.PluginInterface.UiBuilder.OpenConfigUi -= DrawConfigUI;
        Svc.PluginInterface.UiBuilder.Draw -= ws.Draw;
        Svc.PluginInterface.UiBuilder.OpenMainUi -= DrawConfigUI;
        ECommons.GenericHelpers.Safe(() => cw?.Dispose());
        ECommons.GenericHelpers.Safe(() => ri?.Dispose());
        ECommons.GenericHelpers.Safe(() => ws?.RemoveAllWindows());
        ws = null!;

        //Config.ScriptSolverConfig?.Dispose();
        ECommons.GenericHelpers.Safe(EnduranceCraftWatcher.Dispose);
        ECommons.GenericHelpers.Safe(PreCrafting.Dispose);
        ECommons.GenericHelpers.Safe(CraftingProcessor.Dispose);
        ECommons.GenericHelpers.Safe(Crafting.Dispose);

        ECommons.GenericHelpers.Safe(LuminaSheets.Dispose);
        ECommons.GenericHelpers.Safe(ItemVendorLocation.Dispose);

        ECommons.GenericHelpers.Safe(CraftingListContextMenu.Dispose);
        ECommons.GenericHelpers.Safe(() => UniversalsisClient.Dispose());

        Svc.Condition.ConditionChange -= Condition_ConditionChange;
        Svc.Framework.Update -= OnFrameworkUpdate;
        Svc.ClientState.Logout -= DisableEndurance;
        Svc.ClientState.Login -= DisableEndurance;
        ECommons.GenericHelpers.Safe(Endurance.Dispose);
        ECommons.GenericHelpers.Safe(RetainerInfo.Dispose);
        ECommons.GenericHelpers.Safe(() => Sounds.SoundPlayer.Dispose());
        ECommons.GenericHelpers.Safe(IPC.IPC.Dispose);
        ECommons.GenericHelpers.Safe(SimpleTweaks.RestoreImprovedLogTweak);
        ECommons.GenericHelpers.Safe(RepairManager.Dispose);
        ECommons.GenericHelpers.Safe(AddonPressGuard.ForceTeardown);
        ECommonsMain.Dispose();
        P = null!;
    }

    private void OnCommand(string command, string args)
    {
        if (ArtisanCommandArgs.ClosesMainWindow(args, PluginUi.IsOpen))
        {
            PluginUi.IsOpen = false;
            return;
        }

        var subcommands = args.Split(' ');

        var firstArg = subcommands[0];

        if (firstArg.ToLower() == "automode")
        {
            P.Config.SetAutoMode(!P.Config.AutoMode);
            P.Config.Save();
            return;
        }
        if (firstArg.ToLower() == "search")
        {
            // 文字可能含空白：取 "search" 之後整段，不用切開的 subcommands。
            RecipeSearchUI.OpenFromCommand(args[firstArg.Length..]);
            return;
        }

        if (subcommands.Length >= 2)
        {
            if (firstArg.ToLower() == "lists")
            {
                if (subcommands[1].ToLower() is "stop")
                {
                    StopListByCommand();
                    return;
                }

                if (!CraftingListUI.Processing)
                {
                    if (int.TryParse(subcommands[1], out int id))
                    {
                        if (P.Config.NewCraftingLists.Any(x => x.ID == id))
                        {
                            if (subcommands.Length >= 3 && subcommands[2].ToLower() == "start")
                            {
                                if (!Endurance.Enable)
                                {
                                    CraftingListUI.selectedList = P.Config.NewCraftingLists.First(x => x.ID == id);
                                    CraftingListUI.StartList();
                                    return;
                                }
                            }
                            else
                            {
                                ListEditor editor = new(id);
                                return;
                            }
                        }
                        else
                        {
                            DuoLog.Error("List ID does not exist.".Loc());
                            return;
                        }
                    }
                    else
                    {
                        DuoLog.Error("Unable to parse ID as a number.".Loc());
                        return;
                    }
                }
                else
                {
                    DuoLog.Error("Unable to open list whilst processing.".Loc());
                    return;
                }
            }

            if (firstArg.ToLower() == "macros")
            {
                if (Crafting.CurState is Crafting.State.IdleNormal or Crafting.State.IdleBetween)
                {
                    if (int.TryParse(subcommands[1], out int id))
                    {
                        var macro = P.Config.MacroSolverConfig.FindMacro(id);
                        if (macro != null)
                        {
                            MacroEditor editor = new(macro);
                            return;
                        }
                        else
                        {
                            DuoLog.Error("Macro ID does not exist.".Loc());
                            return;
                        }
                    }
                    else
                    {
                        DuoLog.Error("Unable to parse ID as a number.".Loc());
                        return;
                    }
                }
                else
                {
                    DuoLog.Error("Unable to open edit macros whilst crafting.".Loc());
                    return;
                }
            }

            if (firstArg.ToLower() == "endurance")
            {
                if (subcommands[1].ToLower() is "start")
                {
                    if (CraftingListUI.Processing)
                    {
                        DuoLog.Error("Cannot start endurance whilst processing a list.".Loc());
                        return;
                    }
                    if (Endurance.RecipeID == 0)
                    {
                        DuoLog.Error("Cannot start endurance without setting a recipe.".Loc());
                        return;
                    }
                    if (!CraftingListFunctions.HasItemsForRecipe(Endurance.RecipeID))
                    {
                        DuoLog.Error("Cannot start endurance as you do not possess all ingredients for your recipe in your inventory.".Loc());
                        return;
                    }

                    if (!CraftingListUI.Processing && Endurance.RecipeID != 0)
                    {
                        Endurance.ToggleEndurance(true);
                        return;
                    }
                }

                if (subcommands[1].ToLower() is "stop")
                {
                    if (!Endurance.Enable)
                    {
                        DuoLog.Error("Endurance is not running so cannot be stopped.".Loc());
                        return;
                    }
                    if (Endurance.Enable)
                    {
                        Endurance.ToggleEndurance(false);
                        return;
                    }
                }
            }
        }

        PluginUi.IsOpen = true;
        PluginUi.OpenWindow = firstArg.ToLower() switch
        {
            "lists" => OpenWindow.Lists,
            "endurance" => OpenWindow.Endurance,
            "settings" => OpenWindow.Main,
            "macros" => OpenWindow.Macro,
            "builder" => OpenWindow.SpecialList,
            "workshop" => OpenWindow.FCWorkshop,
            "sim" => OpenWindow.Simulator,
            // 只有不帶參數（與 ClosesMainWindow 同一判準）才回到上次側欄點的分頁；DEBUG 分頁與無效值不採用。
            _ when string.IsNullOrWhiteSpace(args)
                   && P.Config.LastMainTab is not (OpenWindow.None or OpenWindow.Debug)
                   && Enum.IsDefined(P.Config.LastMainTab)
                => P.Config.LastMainTab,
            _ => OpenWindow.Overview
        };
    }

    private void DrawConfigUI()
    {
        PluginUi.IsOpen = true;
    }

    // 與清單視窗「取消」相同，再加 StopCrafting（關簡易製作、中止補貨、離開製作）；不中止 CTM ⇒ 進行中那一件照常做完，不損失材料。
    // 先取消再停：StopCrafting 記下的模式變成「無」，之後外部插件送恢復請求不會把已取消的清單叫回來。
    private static void StopListByCommand()
    {
        if (!CraftingListUI.Processing)
        {
            DuoLog.Error("No crafting list is running.".Loc());
            return;
        }

        DutyPause.Cancel("使用者以指令停止清單");
        ProcessingWindow.CancelList();
        StopCrafting();
        Svc.Log.Information("[Artisan] 使用者以 /artisan lists stop 停止製作清單。");
    }

    internal static void StopCrafting()
    {
        SetMode();

        switch (IPC.IPC.CurrentMode)
        {
            case IPC.IPC.ArtisanMode.Endurance:
                Endurance.ToggleEndurance(false);
                break;
            case IPC.IPC.ArtisanMode.Lists:
                CraftingListFunctions.Paused = true;
                break;
        }

        if (Crafting.CurState == Crafting.State.QuickCraft)
            Operations.CloseQuickSynthWindow();

        // 已排進佇列的「設定素材 → 開始製作」與補貨鏈一起清掉，否則按下停止之後仍會開始下一場。
        P.TM.Abort();
        CraftingListFunctions.CLTM.Abort();
        RetainerInfo.AbortRestock("停止製作");

        PreCrafting.Tasks.Clear();
        PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));

    }

    private static void SetMode()
    {
        if (Endurance.Enable)
        {
            IPC.IPC.CurrentMode = IPC.IPC.ArtisanMode.Endurance;
            return;
        }

        if (CraftingListUI.Processing)
        {
            IPC.IPC.CurrentMode = IPC.IPC.ArtisanMode.Lists;
            return;
        }

        IPC.IPC.CurrentMode = IPC.IPC.ArtisanMode.None;
    }

    internal static void ResumeCrafting()
    {
        switch (IPC.IPC.CurrentMode)
        {
            case IPC.IPC.ArtisanMode.Endurance:
                Endurance.ToggleEndurance(true);
                break;
            case IPC.IPC.ArtisanMode.Lists:
                CraftingListFunctions.Paused = false;
                break;
        }
    }
}

