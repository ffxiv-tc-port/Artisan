namespace SirenCraft.Solver;

/// <summary>
/// 交给用户调的几个值。null 是没调过，用默认的；以后默认值变了，没调过的人跟着变。
/// 超出范围的在用的时候收回来，免得手改配置文件改出离谱的结果。
/// </summary>
public sealed record Tuning
{
    /// <summary>每快一秒，最多愿意少多少把握（百分点）</summary>
    public float? Pace { get; init; }
    /// <summary>最高目标的把握低于百分之几，就改成各档一起权衡</summary>
    public float? SafeBelow { get; init; }
    /// <summary>限时计分的任务里的 <see cref="Pace"/></summary>
    public float? TimedPace { get; init; }
    /// <summary>往后看几层</summary>
    public float? Depth { get; init; }

    /// <summary>一个都没调过。写成方法，免得被存进配置文件</summary>
    public bool IsDefault() => this == new Tuning();
}

/// <summary>一个档位。<paramref name="Note"/> 写实测的效果。</summary>
public sealed record Preset(string Name, float Value, string Note);

/// <summary>一个可调的值：名字、范围、说明和现成的档位。插件、单机版和网页都照它画设置。</summary>
/// <param name="Unit">数值后面跟的单位</param>
/// <param name="Digits">显示几位小数</param>
public sealed record Knob(string Id, string Name, string Unit, float Min, float Max, float Step, int Digits, float Default, string About, IReadOnlyList<Preset> Presets)
{
    public static readonly Knob Pace = new("pace", "节奏", "%/秒", 0, 1, 0.01f, 2, Planner.UsualTimePrice * 100,
        "每快 1 秒，最多愿意少多少把握。填 0.1，就是为了快 10 秒最多少 1 个百分点。越大步数越少，越容易做不满。",
        [
            new("最稳", 0, "高难满分率 96.3%，每件约 44 步，比默认高 0.5 个百分点，多 3 步。普通配方几乎没有差别。"),
            new("均衡", Planner.UsualTimePrice * 100, "高难满分率 95.8%，每件约 41 步；普通配方 99.1%，约 20 步。"),
            new("快", 0.12f, "高难满分率 95.0%，每件约 38 步，比默认低 0.8 个百分点，少 3 步。普通配方几乎没有差别。"),
            new("更快", 0.3f, "高难满分率 92.6%，每件约 36 步，做坏的也更多（约 5%，默认约 2%）。普通配方并不会更快，不划算。"),
        ]);

    public static readonly Knob SafeBelow = new("safeBelow", "求稳时机", "%", 5, 95, 1, 0, Advisor.LadderBelow * 100,
        "做到最高目标的把握低于这个数，就不再死冲，改为几档一起权衡，至少拿到低一档。越大越早求稳，越小冲得越久。限时计分任务另有一套，不看它。",
        [
            new("晚点求稳", 15, "和默认差不多：高难一样是 95.8%，普通配方满分率高 0.1 个百分点，失手时品质会更低一点。"),
            new("均衡", Advisor.LadderBelow * 100, "普通配方满分率 99.1%，高难 95.8%。"),
            new("早点求稳", 80, "普通配方满分率 98.3%，比默认低 0.8 个百分点，最难的几把武器低 4～8 个百分点；做坏的并没有变少。不建议。"),
        ]);

    public static readonly Knob TimedPace = new("timedPace", "限时任务节奏", "%/秒", 0, 1.2f, 0.01f, 2, Advisor.TimedPrice * 100,
        "只管宇宙探索里限时计分的 3 个超难任务：时间内做得越多分越高，所以比平时更看重快。意思和“节奏”一样。",
        [
            new("和平时一样", Planner.UsualTimePrice * 100, "3 个任务平均每次做成 8.1 件。不催快慢，总分通常最低。"),
            new("偏稳", 0.3f, "平均每次做成 8.4 件，总分比“和平时一样”高约 1%～6%。装备越差涨得越多。"),
            new("抢时间", Advisor.TimedPrice * 100, "平均每次做成 8.4 件。装备一般时比“和平时一样”高约 3%～7%，最好的装备几乎没有差别。"),
            new("更赶", 0.9f, "平均每次做成 8.4 件，总分反而比默认低一点，装备差时更容易做坏。"),
        ]);

    public static readonly Knob Depth = new("depth", "搜索层数", "层", 2, 3, 1, 0, 2,
        "每一步往后看几层。多看一层更准一点，也慢得多。",
        [
            new("2 层", 2, "插件和单机版每步不到 0.001 秒，网页约 0.02～0.05 秒。"),
            new("3 层", 3, "高难满分率约高 0.7 个百分点，还在误差内。插件和单机版每步约 0.01 秒，网页约 0.2～0.5 秒。"),
        ]);

    public static IReadOnlyList<Knob> All { get; } = [Pace, SafeBelow, TimedPace, Depth];

    public float Clamp(float x) => float.IsFinite(x) ? Math.Clamp(x, Min, Max) : Default;

    /// <summary>用户调的值；没调过的是默认值</summary>
    public float Of(Tuning? t) => Raw(t) is { } x ? Clamp(x) : Default;

    private float? Raw(Tuning? t) => t == null ? null : Id switch { "pace" => t.Pace, "safeBelow" => t.SafeBelow, "timedPace" => t.TimedPace, _ => t.Depth };

    /// <summary>改成 <paramref name="value"/>；和默认一样就记成没调过</summary>
    public Tuning Set(Tuning t, float value)
    {
        value = MathF.Round(Clamp(value), Digits);
        float? x = Math.Abs(value - Default) < Step / 2 ? null : value;
        return Id switch { "pace" => t with { Pace = x }, "safeBelow" => t with { SafeBelow = x }, "timedPace" => t with { TimedPace = x }, _ => t with { Depth = x } };
    }

    public string Text(float value) => value.ToString("F" + Digits) + " " + Unit;

    /// <summary>正好是哪一档；自己填的数是 null</summary>
    public Preset? PresetOf(Tuning? t) { var x = Of(t); return Presets.FirstOrDefault(p => Math.Abs(p.Value - x) < Step / 2); }
}
