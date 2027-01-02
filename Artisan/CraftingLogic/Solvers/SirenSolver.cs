using Artisan.RawInformation.Character;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using SirenCraft.Solver;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using SC = SirenCraft.Core;

namespace Artisan.CraftingLogic.Solvers;

// 本檔假設與契約：
// - SirenCraft（MIT，原始碼在 repo 根 ThirdParty/SirenCraft）只當「實驗解算器」：優先度 0，照優先度挑永遠挑不到；只有使用者在配方設定手動指定，或開了「自動選 SirenCraft」（<see cref="SirenSolverDefinition.AutoPick"/>，先於優先度與宇宙 Raphael）才用。
// - 權重檔與程式同版綁定：SHA-256＋輸入區塊清單任一不符＝整個解算器不出現在清單（ValueNet.Load 對區塊名不符會靜默填 0，不能只靠它擲例外）。
// - SirenCraft 的 Planner／ValueNet 有 [ThreadStatic] 暫存 ⇒ 只在框架執行緒思考；別的執行緒呼叫一律回 None，預估時間改讀 <see cref="SirenEstimates"/> 的快取。
// - 狀態機率自己填：出貨的 CraftState 沒有狀態機率表（只有模擬器介面會設），直接轉換會變成永遠「通常」。

/// <summary>SirenCraft 求解器（實驗）。權重檔驗證不過時不提供任何選項。</summary>
public class SirenSolverDefinition : ISolverDefinition
{
    public IEnumerable<ISolverDefinition.Desc> Flavours(CraftState craft)
    {
        if (SirenRuntime.Planner() == null)
            yield break;
        yield return new(this, 0, 0, "SirenCraft (experimental)".Loc(), SirenRuntime.UnsupportedReason(craft));
    }

    public Solver Create(CraftState craft, int flavour) => new SirenSolver();

    /// <summary>使用者在這道配方手動選了 SirenCraft。Raphael 的「解出來自動切換」不蓋掉它。</summary>
    public static bool IsAssigned(uint recipeId)
        => P.Config.RecipeConfigs.GetValueOrDefault(recipeId)?.SolverType == typeof(SirenSolverDefinition).FullName;

    /// <summary>
    /// 「自動選 SirenCraft」開著、且 SirenCraft 支援這道配方（權重檔驗過、有狀態機率）時回它的選項，否則 null。
    /// 只用在沒有指定解算器的配方；關著時不碰 SirenCraft 的任何東西。可從任何執行緒呼叫（權重載入有鎖，之後只查表）。
    /// </summary>
    public static ISolverDefinition.Desc? AutoPick(CraftState craft)
    {
        if (!P.Config.SirenAutoSelect)
            return null;
        // 回清單裡那一個實例：配方設定的下拉用 Def 參考相等判斷目前選的是哪個。
        foreach (var def in CraftingProcessor.SolverDefinitions)
        {
            if (def is not SirenSolverDefinition)
                continue;
            foreach (var f in def.Flavours(craft))
                if (f.UnsupportedReason.Length == 0)
                    return f;
        }
        return null;
    }

    /// <summary>主開關與子選項都開、設定檔指定 Raphael（分不出是不是自動切換寫的）。不看臨時解算器，那由呼叫端判。</summary>
    public static bool ReplacesRaphael(RecipeConfig? config)
        => P.Config.SirenAutoSelect && P.Config.SirenReplaceRaphael && config?.SolverType == typeof(RaphaelSolverDefintion).FullName;

    /// <summary>設定檔沒指定（或 <see cref="ReplacesRaphael"/>）、會自動挑到 SirenCraft：Raphael 不替它求解、自動切換不寫入。</summary>
    public static bool AutoPicks(RecipeConfig? config, CraftState craft)
        => ((config?.SolverType.Length ?? 0) == 0 || ReplacesRaphael(config)) && AutoPick(craft) != null;
}

/// <summary>每一步把 Artisan 的局面轉成 SirenCraft 的局面，問一次 Advisor。同一局面的答案快取（決定性模擬會重複問同一串局面）。</summary>
public sealed class SirenSolver : Solver
{
    private CraftState? _craft;
    private SirenRuntime.Context? _ctx;

    public override Recommendation Solve(CraftState craft, StepState step)
    {
        if (!SirenRuntime.OnGameThread)
            return new(Skills.None, "SirenCraft only thinks on the game thread");
        try
        {
            return Think(craft, step);
        }
        catch (Exception e)
        {
            // 第三方碼的受管理例外不讓它跑進製作流程；None＝這一步停下，由既有流程提示。
            Svc.Log.Warning($"[SirenCraft] 配方 {craft.RecipeId} 第 {step.Index} 步計算失敗：{e.GetType().Name} {e.Message}");
            return new(Skills.None, "SirenCraft failed");
        }
    }

    private Recommendation Think(CraftState craft, StepState step)
    {
        if (!ReferenceEquals(_craft, craft) || _ctx == null)
        {
            _ctx = SirenRuntime.ContextFor(craft);
            _craft = craft;
        }
        if (_ctx == null)
            return new(Skills.None, "SirenCraft is unavailable");

        var st = SirenRuntime.ToState(_ctx.Spec, step);
        // 與專家解算器同一條：連續製作任務的中間素材不用最後一次奇蹟之材，當成已經用完來想。
        if (st.MaterialMiracleLeft > 0 && ExpertSolver.SavesMaterialMiracleForFinal(P.Config.ExpertSolverConfig, craft, step))
            st.MaterialMiracleLeft = 0;
        if (!_ctx.Memo.TryGetValue(st, out var a))
        {
            a = _ctx.Advisor.Decide(st);
            if (_ctx.Memo.Count >= SirenRuntime.MemoCap)
                _ctx.Memo.Clear();
            _ctx.Memo[st] = a;
        }
        var skill = (Skills)SC.ActionInfo.Of(a).GameId;
        // 同量測台：Artisan 把冒進當成獨立技能，良機中的倉促一律換成冒進。
        if (skill == Skills.HastyTouch && step.ExpedienceLeft > 0)
            skill = Skills.DaringTouch;
        return new(skill);
    }
}

/// <summary>權重載入與驗證、狀態機率表、局面轉換。除 <see cref="Planner"/> 外只在框架執行緒呼叫。</summary>
public static class SirenRuntime
{
    // 隨 ThirdParty/SirenCraft/data/solver/expert.net（SirenCraft 41c7e32）；更新 SirenCraft 時與權重檔一起換，只換其一＝停用而不是靜默算錯。
    internal const string WeightsSha256 = "47e4a3c6ea2a687f62d73c30edc467a601eec2a76d08b0ff746f5c95c33e9755";
    internal const long WeightsSize = 433177;
    internal const int MemoCap = 4096;
    private const int ContextCap = 64;
    private const int Depth = 2;

    // 非專家配方實機普查（n=18,975 次狀態轉換）：通常→高品質 11.93%、→最高品質 2.13%。
    private const double NormalGood = 0.1193, NormalExcellent = 0.0213;

    private static readonly Lock Gate = new();
    private static volatile bool _loaded;
    private static Planner? _planner;
    private static string _failure = "";

    public sealed class Context(SC.CraftSpec spec, Advisor advisor)
    {
        public readonly SC.CraftSpec Spec = spec;
        public readonly Advisor Advisor = advisor;
        public readonly Dictionary<SC.CraftState, SC.CraftAction> Memo = new();
        internal long LastUsed;
    }

    private static readonly Dictionary<string, Context> Contexts = new(StringComparer.Ordinal);
    private static long _useClock;

    /// <summary>可以思考的執行緒；離線量測台沒有 Dalamud 服務，視為可以。</summary>
    internal static bool OnGameThread => Svc.Framework is not { } fw || fw.IsInFrameworkUpdateThread;

    /// <summary>權重驗證失敗的原因；成功或還沒載入時為空字串。</summary>
    public static string Failure => _failure;

    /// <summary>第一次呼叫時載入並驗證權重（成功或失敗都只判一次）；失敗回 null，並在聊天欄提示一次。可從任何執行緒呼叫。</summary>
    public static Planner? Planner()
    {
        if (_loaded)
            return _planner;
        lock (Gate)
        {
            if (_loaded)
                return _planner;
            try
            {
                _planner = Load(WeightsPath(), out _failure);
            }
            catch (Exception e)
            {
                _planner = null;
                _failure = $"載入權重檔失敗（{e.GetType().Name}：{e.Message}）";
            }
            _loaded = true;
        }
        if (_planner == null)
            NotifyDisabled(_failure);
        return _planner;
    }

    /// <summary>驗證並載入權重檔；驗證不過回 null 與原因。</summary>
    public static Planner? Load(string path, out string failure)
    {
        if (!File.Exists(path))
        {
            failure = "找不到權重檔 SirenCraft/expert.net";
            return null;
        }
        var bytes = File.ReadAllBytes(path);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (bytes.Length != WeightsSize || sha != WeightsSha256)
        {
            failure = $"權重檔版本不符（{bytes.Length} 位元組、SHA-256 {sha[..12]}…）";
            return null;
        }
        if (LayoutMismatch(bytes) is { Length: > 0 } layout)
        {
            failure = $"權重檔的輸入區塊與程式不符（{layout}）";
            return null;
        }
        failure = "";
        return new Planner(ValueNet.Load(path)) { TimePrice = SirenCraft.Solver.Planner.UsualTimePrice };
    }

    // 檔頭：magic、寬、窄、兩個 float、區塊數，接著每個區塊的（名稱, 列數）；要與 Encoder.Layout 逐項相同。
    private static string LayoutMismatch(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        r.ReadUInt32();
        r.ReadInt32();
        r.ReadInt32();
        r.ReadSingle();
        r.ReadSingle();
        var count = r.ReadInt32();
        var layout = Encoder.Layout;
        if (count != layout.Length)
            return $"區塊數 {count}／{layout.Length}";
        for (var i = 0; i < count; ++i)
        {
            var name = r.ReadString();
            var size = r.ReadInt32();
            if (name != layout[i].Name || size != layout[i].Size)
                return $"第 {i + 1} 塊 {name}×{size}／{layout[i].Name}×{layout[i].Size}";
        }
        return "";
    }

    private static string WeightsPath()
    {
        var dir = Svc.PluginInterface?.AssemblyLocation.DirectoryName ?? Path.GetDirectoryName(typeof(SirenRuntime).Assembly.Location) ?? "";
        return Path.Combine(dir, "SirenCraft", "expert.net");
    }

    // 要使用者看得到：不然只會覺得清單裡少了一個選項。Warning 不降級。
    private static void NotifyDisabled(string why)
    {
        var text = $"[Artisan] SirenCraft（實驗）解算器已停用：{why}。其他解算器不受影響。";
        try
        {
            Svc.Log.Warning(text);
            Svc.Framework.RunOnFrameworkThread(() =>
            {
                try { Svc.Chat.Print(text); }
                catch (Exception e) { Svc.Log.Warning($"[Artisan] SirenCraft 停用提示送不出去：{e.Message}"); }
            });
        }
        catch (Exception)
        {
            // 離線量測台沒有 Dalamud 服務。
        }
    }

    /// <summary>這道配方 SirenCraft 不能做的原因；能做回空字串。每幀路徑會呼叫，只查表。</summary>
    public static string UnsupportedReason(CraftState craft)
        => craft.CraftExpert && ExpertOdds(craft) == null ? "SirenCraft has no condition odds for this recipe".Loc() : "";

    /// <summary>配方＋能力值（已含食物藥水）＋奇蹟之材次數：決定 SirenCraft 每一步答案的全部輸入。可從任何執行緒呼叫。</summary>
    internal static string KeyFor(CraftState craft)
        => $"{craft.RecipeId}|{craft.StatCraftsmanship}/{craft.StatControl}/{craft.StatCP}/{craft.StatLevel}|{craft.Specialist}{craft.UnlockedManipulation}{craft.SplendorCosmic}|"
                  + $"{craft.CraftProgress}/{craft.QualityCeiling}/{craft.CraftDurability}/{craft.CraftRequiredQuality}/{craft.CraftQualityMin1}/{craft.CraftQualityMin2}/{craft.CraftQualityMin3}|"
                  + $"{(P.Config.UseMaterialMiracle && craft.MissionHasMaterialMiracle ? craft.MissionMaterialMiracleCharges : 0)}|{P.Config.ExpertSolverConfig.SaveMaterialMiracleForFinal}";

    internal static Context? ContextFor(CraftState craft)
    {
        var planner = Planner();
        if (planner == null || OddsFor(craft, out var source) is not { } odds)
            return null;
        var useMiracle = P.Config.UseMaterialMiracle;
        var key = KeyFor(craft);
        if (Contexts.TryGetValue(key, out var ctx))
        {
            ctx.LastUsed = ++_useClock;
            return ctx;
        }

        var spec = ToSpec(craft, odds, useMiracle);
        var recipe = SirenRecipes.FromLumina(craft.Recipe);
        var goal = spec.Goal(recipe);
        ctx = new Context(spec, new Advisor(planner, recipe, spec, goal, Depth));
        // 只丟最久沒用的：整個清空會讓種類超過上限的清單每輪全部重算。
        if (Contexts.Count >= ContextCap)
            Contexts.Remove(Contexts.MinBy(static x => x.Value.LastUsed).Key);
        ctx.LastUsed = ++_useClock;
        Contexts[key] = ctx;
        // Information：要使用者回報的診斷（一組配方＋能力值一行）。
        Svc.Log.Information($"[SirenCraft] 配方 {craft.RecipeId}：目標品質 {goal}（上限 {spec.MaxQuality}）、狀態機率 {source}、奇蹟之材 {spec.MaterialMiracleCharges} 次");
        return ctx;
    }

    internal static SC.CraftSpec ToSpec(CraftState w, double[] odds, bool useMiracle) => new()
    {
        MaxProgress = w.CraftProgress, MaxQuality = w.QualityCeiling, MaxDurability = w.CraftDurability, MaxCP = w.StatCP,
        BaseProgress = Simulator.BaseProgress(w), BaseQuality = Simulator.BaseQuality(w), Level = w.StatLevel,
        MinimumQuality = Math.Max(w.CraftRequiredQuality, w.CraftCollectible ? w.CraftQualityMin1 : 0),
        Tiers = w.CraftCollectible ? (w.CraftQualityMin1, w.CraftQualityMin2, w.CraftQualityMin3) : default,
        Expert = w.CraftExpert, Specialist = w.Specialist, ManipulationUnlocked = w.UnlockedManipulation,
        TrainedEyeAllowed = !w.CraftExpert && w.StatLevel >= w.CraftLevel + 10,
        GoodMultiplier = w.SplendorCosmic ? 1.75f : 1.5f,
        MaterialMiracleCharges = useMiracle && w.MissionHasMaterialMiracle ? (int)Math.Max(1u, w.MissionMaterialMiracleCharges) : 0,
        ConditionOdds = odds, GoodReturnsToNormal = !w.CraftExpert,
    };

    internal static SC.CraftState ToState(SC.CraftSpec spec, StepState s) => new()
    {
        Progress = s.Progress, Quality = Math.Min(s.Quality, spec.MaxQuality), Durability = (short)s.Durability, CP = (short)s.RemainingCP, Step = (short)s.Index,
        Condition = (SC.Condition)(int)s.Condition,
        Combo = s.AdvancedTouchComboReady ? (s.PrevComboAction == Skills.Observe ? SC.Combo.Observe : SC.Combo.StandardTouch)
            : s.PrevComboAction == Skills.BasicTouch ? SC.Combo.BasicTouch : SC.Combo.None,
        InnerQuiet = (byte)s.IQStacks, WasteNot = (byte)s.WasteNotLeft, Manipulation = (byte)s.ManipulationLeft, GreatStrides = (byte)s.GreatStridesLeft,
        Innovation = (byte)s.InnovationLeft, Veneration = (byte)s.VenerationLeft, MuscleMemory = (byte)s.MuscleMemoryLeft, FinalAppraisal = (byte)s.FinalAppraisalLeft,
        Expedience = (byte)s.ExpedienceLeft,
        TrainedPerfectionReady = s.TrainedPerfectionAvailable, TrainedPerfectionActive = s.TrainedPerfectionActive,
        HeartAndSoulReady = s.HeartAndSoulAvailable, HeartAndSoulActive = s.HeartAndSoulActive,
        QuickInnovationLeft = (byte)s.QuickInnoLeft, CarefulObservationLeft = (byte)s.CarefulObservationLeft,
        MaterialMiracleLeft = spec.MaterialMiracleCharges > 0 ? (byte)s.MaterialMiracleCharges : (byte)0,
        // Artisan 記剩幾步、SirenCraft 記剩幾毫秒：與 Artisan 由時鐘換步數（45 秒÷步數）互為反函數。
        MaterialMiracleMs = s.MaterialMiracleActive && s.MaterialMiracleStepsLeft > 0 ? s.MaterialMiracleStepsLeft * 45000 / Simulator.MaterialMiracleDurationSteps : 0,
    };

    // ---------- 狀態機率（下標同 SirenCraft Condition：通常、高品質、最高品質、低品質、安定、結實、高效、大進展、長持續、好兆頭、堅固） ----------

    internal static double[]? OddsFor(CraftState craft, out string source)
    {
        if (!craft.CraftExpert)
        {
            source = "一般配方實機值";
            return Odds((1, NormalGood), (2, NormalExcellent));
        }
        var odds = ExpertOdds(craft);
        source = odds == null ? "" : LiveByLevelTable.ContainsKey(craft.LevelTable.RowId) ? $"等級表 {craft.LevelTable.RowId} 實機值" : $"狀態組合 {(int)craft.ConditionFlags}";
        return odds;
    }

    private static double[]? ExpertOdds(CraftState craft)
        => LiveByLevelTable.TryGetValue(craft.LevelTable.RowId, out var live) ? live
            : ByConditionFlags.TryGetValue((int)craft.ConditionFlags, out var odds) ? odds : null;

    private static double[] Odds(params (int Index, double P)[] ps)
    {
        var r = new double[11];
        var sum = 0.0;
        foreach (var (i, p) in ps)
        {
            r[i] = p;
            sum += p;
        }
        r[0] = 1 - sum;
        return r;
    }

    private static double[] Percent(params int[] row)
    {
        var r = new double[11];
        for (var i = 1; i < row.Length; ++i)
            r[i] = row[i] / 100.0;
        var sum = 0.0;
        for (var i = 1; i < r.Length; ++i)
            sum += r[i];
        r[0] = 1 - sum;
        return r;
    }

    // 實機 log 全量重算（不含好兆頭後必定的高品質）；748 n=810。
    private static readonly Dictionary<uint, double[]> LiveByLevelTable = new()
    {
        [746] = Odds((1, 0.117), (4, 0.207), (5, 0.127), (6, 0.154), (7, 0.117)),
        [747] = Odds((1, 0.117), (4, 0.121), (5, 0.128), (7, 0.120), (8, 0.117)),
        [748] = Odds((1, 0.141), (4, 0.126), (5, 0.109), (6, 0.079), (7, 0.089), (8, 0.100), (9, 0.120)),
    };

    // SirenCraft data/condition_odds.tsv（百分比，第一欄是通常、由其餘推得）。
    private static readonly Dictionary<int, double[]> ByConditionFlags = new()
    {
        [115] = Percent(46, 12, 0, 0, 15, 15, 12, 0, 0, 0, 0),
        [483] = Percent(37, 12, 0, 0, 0, 15, 12, 12, 12, 0, 0),
        [499] = Percent(30, 12, 0, 0, 13, 10, 10, 10, 15, 0, 0),
        [435] = Percent(40, 12, 0, 0, 12, 12, 0, 12, 12, 0, 0),
        [995] = Percent(32, 4, 0, 0, 0, 15, 10, 12, 15, 12, 0),
        [627] = Percent(42, 4, 0, 0, 15, 15, 12, 0, 0, 12, 0),
        [1011] = Percent(22, 12, 0, 0, 12, 12, 10, 10, 12, 10, 0),
        [19] = Percent(48, 12, 0, 0, 40, 0, 0, 0, 0, 0, 0),
        [67] = Percent(48, 12, 0, 0, 0, 0, 40, 0, 0, 0, 0),
        [35] = Percent(48, 12, 0, 0, 0, 40, 0, 0, 0, 0, 0),
        [515] = Percent(68, 2, 0, 0, 0, 0, 0, 0, 0, 30, 0),
        [259] = Percent(48, 12, 0, 0, 0, 0, 0, 0, 40, 0, 0),
        [131] = Percent(48, 12, 0, 0, 0, 0, 0, 40, 0, 0, 0),
        [1363] = Percent(45, 12, 0, 0, 13, 0, 10, 0, 12, 0, 8),
        [1491] = Percent(25, 17, 0, 0, 12, 0, 11, 15, 10, 0, 10),
        [243] = Percent(30, 12, 0, 0, 19, 12, 15, 12, 0, 0, 0),
        [1459] = Percent(32, 12, 0, 0, 15, 10, 0, 12, 14, 0, 5),
        [1523] = Percent(20, 12, 0, 0, 15, 8, 15, 10, 10, 0, 10),
    };
}
