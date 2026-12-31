using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>最想达到的目标。</summary>
public enum Aim
{
    /// <summary>冲最高目标，把握不够时各档一起权衡</summary>
    Best,
    /// <summary>只冲最高目标</summary>
    Top,
    /// <summary>不管品质，做完就行</summary>
    Finish,
}

/// <summary>别的程序发来的求解请求。属性是面板最终值，已含食药和专家。</summary>
public sealed record SolveRequest
{
    public int Recipe { get; init; }
    public int Craftsmanship { get; init; }
    public int Control { get; init; }
    public int Cp { get; init; }
    public int Level { get; init; } = 100;
    public bool Specialist { get; init; }
    public bool Manipulation { get; init; } = true;
    public bool EnhancedGood { get; init; }
    public Aim Goal { get; init; }
    /// <summary>自定目标品质，0 表示按配方</summary>
    public int Quality { get; init; }
    /// <summary>普通配方出高品质的概率，0 表示用默认值</summary>
    public double GoodChance { get; init; }
    /// <summary>HQ 素材带来的初期品质，只在不给 <see cref="State"/> 时有用</summary>
    public int InitialQuality { get; init; }
    /// <summary>还有几张能工巧匠图纸，不给表示够用</summary>
    public int? Delineations { get; init; }
    /// <summary>往后看几层，2 或 3；0 表示默认的 2 层。3 层在高难上每步要十几毫秒，成功率几乎一样</summary>
    public int Depth { get; init; }
    /// <summary>节奏、求稳时机这些用户能调的值，不给就都用默认</summary>
    public Tuning? Tuning { get; init; }
    /// <summary>当前状态；不给表示刚开始</summary>
    public StateDto? State { get; init; }
}

/// <summary>制作状态。增益都填剩余次数，没有就不填。</summary>
public sealed record StateDto
{
    public int Progress { get; init; }
    public int Quality { get; init; }
    public short Durability { get; init; }
    public short Cp { get; init; }
    public short Step { get; init; } = 1;
    public Condition Condition { get; init; }
    public Combo Combo { get; init; }
    public byte InnerQuiet { get; init; }
    public byte WasteNot { get; init; }
    public byte Manipulation { get; init; }
    public byte GreatStrides { get; init; }
    public byte Innovation { get; init; }
    public byte Veneration { get; init; }
    public byte MuscleMemory { get; init; }
    public byte FinalAppraisal { get; init; }
    public byte SteadyHand { get; init; }
    public byte Expedience { get; init; }
    public bool TrainedPerfectionReady { get; init; }
    public bool TrainedPerfectionActive { get; init; }
    public bool HeartAndSoulReady { get; init; }
    public bool HeartAndSoulActive { get; init; }
    public byte QuickInnovationLeft { get; init; }
    public byte CarefulObservationLeft { get; init; }
    public byte MaterialMiracleLeft { get; init; }
    public byte SteadyHandLeft { get; init; }
    public int MaterialMiracleMs { get; init; }

    public CraftState ToState() => new()
    {
        Progress = Progress, Quality = Quality, Durability = Durability, CP = Cp, Step = Step, Condition = Condition, Combo = Combo, InnerQuiet = InnerQuiet, WasteNot = WasteNot, Manipulation = Manipulation,
        GreatStrides = GreatStrides, Innovation = Innovation, Veneration = Veneration, MuscleMemory = MuscleMemory, FinalAppraisal = FinalAppraisal, SteadyHand = SteadyHand, Expedience = Expedience,
        TrainedPerfectionReady = TrainedPerfectionReady, TrainedPerfectionActive = TrainedPerfectionActive, HeartAndSoulReady = HeartAndSoulReady, HeartAndSoulActive = HeartAndSoulActive,
        QuickInnovationLeft = QuickInnovationLeft, CarefulObservationLeft = CarefulObservationLeft, MaterialMiracleLeft = MaterialMiracleLeft, SteadyHandLeft = SteadyHandLeft, MaterialMiracleMs = MaterialMiracleMs,
    };

    public static StateDto From(in CraftState s) => new()
    {
        Progress = s.Progress, Quality = s.Quality, Durability = s.Durability, Cp = s.CP, Step = s.Step, Condition = s.Condition, Combo = s.Combo, InnerQuiet = s.InnerQuiet, WasteNot = s.WasteNot, Manipulation = s.Manipulation,
        GreatStrides = s.GreatStrides, Innovation = s.Innovation, Veneration = s.Veneration, MuscleMemory = s.MuscleMemory, FinalAppraisal = s.FinalAppraisal, SteadyHand = s.SteadyHand, Expedience = s.Expedience,
        TrainedPerfectionReady = s.TrainedPerfectionReady, TrainedPerfectionActive = s.TrainedPerfectionActive, HeartAndSoulReady = s.HeartAndSoulReady, HeartAndSoulActive = s.HeartAndSoulActive,
        QuickInnovationLeft = s.QuickInnovationLeft, CarefulObservationLeft = s.CarefulObservationLeft, MaterialMiracleLeft = s.MaterialMiracleLeft, SteadyHandLeft = s.SteadyHandLeft, MaterialMiracleMs = s.MaterialMiracleMs,
    };
}

/// <summary><paramref name="ActionId"/> 是配方所属职业的游戏内技能编号。</summary>
public sealed record OptionDto(CraftAction Action, uint ActionId, string Name, double Chance, double Seconds);

public sealed record SolveReply
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public int Recipe { get; init; }
    public int Step { get; init; }
    /// <summary>已经做完或做坏，没有下一步</summary>
    public bool Finished { get; init; }
    public CraftAction Action { get; init; }
    public uint ActionId { get; init; }
    public string Name { get; init; } = "";
    /// <summary>达到 <see cref="GoalQuality"/> 的大致把握，0～1</summary>
    public double Chance { get; init; }
    public double Seconds { get; init; }
    public int GoalQuality { get; init; }
    public int MaxQuality { get; init; }
    public OptionDto[] Options { get; init; } = [];
    public double ThinkMs { get; init; }
    /// <summary>这次让网络看了多少个局面</summary>
    public long Nodes { get; init; }
}

/// <summary>求解服务：插件界面、跨插件接口、命令行都走这里。不依赖 Dalamud，可多线程调用。</summary>
public sealed class SolveService(GameData data, Planner planner)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 90 级以上普通配方出高品质的概率，求解时假设的值。实机记录是 12% 左右（见 <see cref="RealGoodChance"/>），
    /// 在真实 12% 下，按 18% 和按 12% 求解的满分率差不多，所以求解不跟着改。
    /// </summary>
    public const double UsualGoodChance = 0.18;

    /// <summary>
    /// 90 级以上普通配方出高品质的真实概率，模拟抽球色时用。实机记录里通常之后抽了 587 次，出高品质 72 次，12.3%（95% 误差 ±2.7）。
    /// </summary>
    public const double RealGoodChance = 0.12;

    /// <summary>把普通配方出高品质的概率换成 <paramref name="good"/>，最高品质按同样比例变化。</summary>
    public static double[] WithGoodChance(double[] from, double good)
    {
        var odds = (double[])from.Clone();
        odds[(int)Condition.Excellent] *= good / odds[(int)Condition.Good];
        odds[(int)Condition.Good] = good;
        odds[0] = 1 - odds[(int)Condition.Good] - odds[(int)Condition.Excellent];
        return odds;
    }

    private readonly ConcurrentDictionary<SolveRequest, (Recipe Recipe, CraftSpec Spec, Advisor Advisor)> _known = [];

    public GameData Data { get; } = data;

    public static SolveService Load(string dataDirectory)
        => new(new GameData(dataDirectory), new Planner(ValueNet.Load(Path.Combine(dataDirectory, "solver", "expert.net"))) { TimePrice = Planner.UsualTimePrice });

    /// <summary>专家在这个等级，一次制作最多能用掉几张能工巧匠图纸。</summary>
    public static int MostDelineations(int level)
    {
        int If(CraftAction a, int times) => level >= ActionInfo.Of(a).Level ? times : 0;
        return If(CraftAction.CarefulObservation, 3) + If(CraftAction.HeartAndSoul, 1) + If(CraftAction.QuickInnovation, 1);
    }

    public bool CanSolve(int recipe) => Data.Recipes.ContainsKey(recipe);

    /// <summary>把建议整理成对外的格式。</summary>
    public SolveReply Reply(Recipe r, CraftSpec s, in CraftState st, Advice a, double thinkMs)
    {
        OptionDto Of(Option o) => new(o.Action, Data.ActionId(o.Action, r.Job), ActionInfo.Of(o.Action).Name, Math.Round(o.Chance, 4), Math.Round(o.Seconds, 1));
        return new()
        {
            Ok = a.Action != CraftAction.None, Error = a.Action == CraftAction.None ? "没有可用的技能" : null, Recipe = r.Id, Step = st.Step,
            Action = a.Action, ActionId = Data.ActionId(a.Action, r.Job), Name = a.Action == CraftAction.None ? "" : ActionInfo.Of(a.Action).Name,
            Chance = Math.Round(a.Chance, 4), Seconds = Math.Round(a.Seconds, 1), GoalQuality = a.GoalQuality, MaxQuality = s.MaxQuality,
            Options = [.. a.Options.Select(Of)], ThinkMs = Math.Round(thinkMs, 2),
        };
    }

    /// <summary>按请求里的配方和人物建立一次制作。</summary>
    public (Recipe Recipe, CraftSpec Spec, Advisor Advisor) Prepare(SolveRequest q)
    {
        // 只看人物、配方和目标；状态不同也共用
        var key = q with { State = null, Delineations = null, InitialQuality = 0 };
        if (_known.TryGetValue(key, out var hit)) return hit;
        if (!Data.Recipes.TryGetValue(q.Recipe, out var r)) throw new ArgumentException($"没有配方 {q.Recipe}");
        if (q.Level is < 1 or > 200 || q.Craftsmanship < 1 || q.Control < 0 || q.Cp < 0) throw new ArgumentException("人物属性不对");
        if (q.Depth is < 0 or > 3) throw new ArgumentException("depth 应在 0～3");
        if (q.GoodChance is < 0 or > 0.9) throw new ArgumentException("goodChance 应在 0～0.9");
        var s = CraftFactory.Create(Data, r, Crafter.FromTotal(new(q.Craftsmanship, q.Control, q.Cp), q.Level, q.Specialist, q.Manipulation, q.EnhancedGood));
        var good = q.GoodChance > 0 ? q.GoodChance : Data.LevelRow(r, q.Level).Level >= 90 ? UsualGoodChance : 0;
        if (good > 0 && !s.Expert) s = s.With(WithGoodChance(s.ConditionOdds, good));
        if (_known.Count > 256) _known.Clear();
        return _known[key] = (r, s, AdvisorFor(q, r, s));
    }

    public Advisor AdvisorFor(SolveRequest q, Recipe r, CraftSpec s)
        => new(planner, r, s, q.Goal == Aim.Finish ? r.RequiredQuality : q.Quality > 0 ? Math.Clamp(q.Quality, Math.Min(r.RequiredQuality, s.MaxQuality), s.MaxQuality) : s.Goal(r), depth: q.Depth, topOnly: q.Goal != Aim.Best, tuning: q.Tuning);

    public SolveReply Solve(SolveRequest q)
    {
        try
        {
            var t = Stopwatch.GetTimestamp();
            var (r, s, advisor) = Prepare(q);
            var st = q.State?.ToState() ?? Simulator.Initial(s) with { Quality = Math.Clamp(q.InitialQuality, 0, s.MaxQuality) };
            if (!Enum.IsDefined(st.Condition) || st.CP < 0 || st.Durability > s.MaxDurability || st.InnerQuiet > Simulator.MaxInnerQuiet || st.Step < 1) throw new ArgumentException("制作状态不对");
            if (Simulator.IsFinished(s, st)) return new() { Ok = true, Recipe = r.Id, Step = st.Step, Finished = true, MaxQuality = s.MaxQuality };
            var a = advisor.Advise(st, delineations: q.Delineations ?? int.MaxValue);
            return Reply(r, s, st, a, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return new() { Error = e.Message, Recipe = q.Recipe }; }
    }

    /// <summary>JSON 进、JSON 出；出错也返回 JSON，不抛异常。</summary>
    public string Solve(string json)
    {
        SolveReply reply;
        try { reply = Solve(JsonSerializer.Deserialize<SolveRequest>(json, Json) ?? throw new JsonException("内容为空")); }
        catch (JsonException e) { reply = new() { Error = $"请求格式不对：{e.Message}" }; }
        return JsonSerializer.Serialize(reply, Json);
    }
}
