using System.Globalization;

namespace SirenCraft.Core;

public sealed record RecipeLevel(int Id, int Level, int Stars, int Difficulty, int Quality, int ProgressDiv, int QualityDiv, int ProgressMod, int QualityMod, int Durability, int Conditions);

public readonly record struct Ingredient(int Item, int Amount, int ItemLevel, bool CanBeHq);

public sealed record Recipe
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required int Item { get; init; }
    /// <summary>0 刻木 … 7 烹调</summary>
    public required int Job { get; init; }
    public required int RecipeLevel { get; init; }
    /// <summary>非 0 表示配方会随人物等级缩放（宇宙探索），值为缩放上限等级</summary>
    public required int MaxAdjustLevel { get; init; }
    public required int DifficultyFactor { get; init; }
    public required int QualityFactor { get; init; }
    public required int DurabilityFactor { get; init; }
    public required int MaterialFactor { get; init; }
    public required int RequiredQuality { get; init; }
    public required int RequiredCraftsmanship { get; init; }
    public required int RequiredControl { get; init; }
    public required bool CanHq { get; init; }
    public required bool ExpertFlag { get; init; }
    public required bool SpecialistOnly { get; init; }
    public required bool Collectable { get; init; }
    public required bool TiersArePercent { get; init; }
    public required (int, int, int) Tiers { get; init; }
    /// <summary>宇宙探索任务的收藏品：过了最高档只有 700 分，再往上按收藏价值涨，满品质才是 1000 分</summary>
    public bool ScoredByQuality => Collectable && TiersArePercent && RequiredQuality == 0;
    public required int Mission { get; init; }
    public required int MissionAction { get; init; }
    public required int MissionCharges { get; init; }
    /// <summary>任务限时（秒），0 表示不限；一个任务可能要做好几件</summary>
    public required int MissionSeconds { get; init; }
    /// <summary>限时计分的任务：时间内做得越多、品质越高分越高，没有金星银星的分数线。快一点多做一件，常比每件都磨到满划算</summary>
    public bool TimedScore { get; init; }
    /// <summary>必须装备着才能制作的物品，多为肝武任务指定的主手工具；0 表示没有</summary>
    public required int RequiredItem { get; init; }
    /// <summary>身上必须有的状态（部落任务的制作设施）；0 表示没有。状态不加属性，只把配方等级压到不高于自己</summary>
    public required int RequiredStatus { get; init; }
    /// <summary>收藏品只到第二档、第一档时，奖励是最高档的百分之几；0 表示查不到</summary>
    public required (int Mid, int Low) TierWorth { get; init; }
    public required Ingredient[] Ingredients { get; init; }
    public required int Patch { get; init; }

    public static readonly string[] JobNames = ["刻木匠", "锻铁匠", "铸甲匠", "雕金匠", "制革匠", "裁衣匠", "炼金术士", "烹调师"];
    /// <summary>普通、专家（限定专家身份）、高难</summary>
    public string Kind => ExpertFlag ? "高难" : SpecialistOnly ? "专家" : "普通";
    public string JobName => JobNames[Job];
}

/// <summary>食物或药品。加成为百分比，且不超过上限。</summary>
public sealed record Consumable(int Item, string Name, bool Hq, bool IsPotion, int ItemLevel, int CraftPct, int CraftMax, int ControlPct, int ControlMax, int CPPct, int CPMax)
{
    public string Label => Hq ? Name + " HQ" : Name;
}

public sealed record GearItem(int Id, string Name, int Slot, int Jobs, int Level, int ItemLevel, bool Hq, Stats Stats, Stats Cap, int Sockets, bool Overmeld, bool EnhancedGood);

public sealed record Materia(int Item, string Name, string Stat, int Grade, int Value);

/// <summary>作业精度、加工精度、制作力</summary>
public readonly record struct Stats(int Craftsmanship, int Control, int CP)
{
    public static Stats operator +(Stats a, Stats b) => new(a.Craftsmanship + b.Craftsmanship, a.Control + b.Control, a.CP + b.CP);
    public override string ToString() => $"{Craftsmanship}/{Control}/{CP}";
}

/// <summary>宇宙探索的制作任务。<paramref name="Charges"/> 是任务技能的次数，整个任务共用；<paramref name="Crafts"/> 按先后列出配方和要交的件数，半成品和按累计得分算的任务件数为 0。</summary>
public sealed record Mission(int Id, string Name, int Charges, int Seconds, int Silver, int Gold, (int Recipe, int Need)[] Crafts);

/// <summary>从 data 目录读入的游戏数据。</summary>
public sealed class GameData
{
    public IReadOnlyList<RecipeLevel> RecipeLevels { get; }
    public IReadOnlyDictionary<int, Recipe> Recipes { get; }
    public IReadOnlyList<Consumable> Consumables { get; }
    public IReadOnlyDictionary<int, GearItem> Gear { get; }
    public IReadOnlyList<Materia> Materia { get; }
    public IReadOnlyDictionary<int, double[]> ConditionOdds { get; }
    public IReadOnlyList<(uint Id, string Name, int Level, int CP, bool Specialist)> Actions { get; }
    private readonly Dictionary<uint, uint[]> _actionIds;
    private readonly Dictionary<uint, int[]> _icons;
    private readonly Dictionary<uint, CraftAction> _actionById = [];
    /// <summary>技能图标在游戏里的编号，没有为 0</summary>
    public int IconId(CraftAction a, int job) => a != CraftAction.None && _icons.TryGetValue(ActionInfo.Of(a).GameId, out var i) ? i[job] : 0;
    /// <summary>某职业（0 刻木 … 7 烹调）使用这个技能时的游戏内编号。</summary>
    public uint ActionId(CraftAction a, int job) => a == CraftAction.None ? 0 : _actionIds[ActionInfo.Of(a).GameId][job];
    /// <summary>任何职业的技能编号对应的动作，不认识的返回 None。</summary>
    public CraftAction ActionOf(uint id) => _actionById.GetValueOrDefault(id);

    /// <summary>宇宙探索的制作任务</summary>
    public IReadOnlyDictionary<int, Mission> Missions { get; }

    /// <summary>覆盖各类型的代表配方，供评测固定使用</summary>
    public IReadOnlyList<(int Recipe, string Kind, string Note)> Suite { get; }
    public string Directory { get; }
    private readonly int[] _levelAdjust;
    private static readonly string[] ActionJobs = ["crp", "bsm", "arm", "gsm", "ltw", "wvr", "alc", "cul"];

    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "data");

    public GameData(string? directory = null)
    {
        Directory = directory ?? DefaultDirectory;
        RecipeLevels = [.. Read("rlvl.tsv").Select(r => new RecipeLevel(r.Int("rlvl"), r.Int("level"), r.Int("stars"), r.Int("difficulty"), r.Int("quality"),
            r.Int("progress_div"), r.Int("quality_div"), r.Int("progress_mod"), r.Int("quality_mod"), r.Int("durability"), r.Int("conditions")))];
        _levelAdjust = [.. Read("level_adjust.tsv").Select(r => r.Int("rlvl"))];
        Missions = Read("missions.tsv").Select(r => new Mission(r.Int("id"), r["name"], r.Int("charges"), r.Int("seconds"), r.Int("silver"), r.Int("gold"),
            [.. r["crafts"].Split(';').Select(x => x.Split(':')).Select(x => (int.Parse(x[0]), int.Parse(x[1])))])).ToDictionary(m => m.Id);
        Recipes = Read("recipes.tsv").Select(ReadRecipe)
            .Select(r => r.ScoredByQuality && Missions.GetValueOrDefault(r.Mission) is { Seconds: > 0, Silver: 0, Gold: 0 } ? r with { TimedScore = true } : r).ToDictionary(r => r.Id);
        Consumables = [.. Read("consumables.tsv").Select(r => new Consumable(r.Int("item"), r["name"], r.Bool("hq"), r["kind"] == "potion", r.Int("ilvl"),
            r.Int("craft_pct"), r.Int("craft_max"), r.Int("control_pct"), r.Int("control_max"), r.Int("cp_pct"), r.Int("cp_max")))];
        Gear = Read("gear.tsv").Select(r => new GearItem(r.Int("item"), r["name"], r.Int("slot"), r.Int("jobs"), r.Int("level"), r.Int("ilvl"), r.Bool("hq"),
            new(r.Int("craft"), r.Int("control"), r.Int("cp")), new(r.Int("craft_cap"), r.Int("control_cap"), r.Int("cp_cap")), r.Int("sockets"), r.Bool("overmeld"), r.Bool("enhanced_good"))).ToDictionary(g => g.Id);
        Materia = [.. Read("materia.tsv").Select(r => new Materia(r.Int("item"), r["name"], r["stat"], r.Int("grade"), r.Int("value")))];
        Actions = [.. Read("actions.tsv").Select(r => ((uint)r.Int("id"), r["name"], r.Int("level"), r.Int("cp"), r.Bool("specialist")))];
        _actionIds = Read("action_ids.tsv").Select(r => Enumerable.Range(0, 8).Select(i => (uint)r.Int(ActionJobs[i])).ToArray()).ToDictionary(x => x[0]);
        var icons = Read("action_icons.tsv").Select(r => Enumerable.Range(0, 8).Select(i => r.Int(ActionJobs[i])).ToArray());
        _icons = Read("action_ids.tsv").Select(r => (uint)r.Int(ActionJobs[0])).Zip(icons).ToDictionary(x => x.First, x => x.Second);
        foreach (var info in ActionInfo.All)
            foreach (var id in _actionIds[info.GameId]) _actionById[id] = info.Action;
        Suite = [.. Read("suite.tsv").Select(r => (r.Int("recipe"), r["kind"], r["note"]))];
        ConditionOdds = Read("condition_odds.tsv").ToDictionary(r => r.Int("flags"), r => Enumerable.Range(0, 11).Select(i => r.Int(((Condition)i).ToString()) / 100.0).ToArray());
    }

    private static Recipe ReadRecipe(Row r) => new()
    {
        Id = r.Int("id"), Name = r["name"], Item = r.Int("item"), Job = r.Int("job"), RecipeLevel = r.Int("rlvl"), MaxAdjustLevel = r.Int("max_adjust_level"),
        DifficultyFactor = r.Int("difficulty_factor"), QualityFactor = r.Int("quality_factor"), DurabilityFactor = r.Int("durability_factor"), MaterialFactor = r.Int("material_factor"),
        RequiredQuality = r.Int("required_quality"), RequiredCraftsmanship = r.Int("required_craftsmanship"), RequiredControl = r.Int("required_control"),
        CanHq = r.Bool("can_hq"), ExpertFlag = r.Bool("expert"), SpecialistOnly = r.Bool("specialist_only"), Collectable = r.Bool("collectable"),
        TiersArePercent = r.Bool("tiers_are_percent"), Tiers = (r.Int("tier1"), r.Int("tier2"), r.Int("tier3")),
        Mission = r.Int("mission"), MissionAction = r.Int("mission_action"), MissionCharges = r.Int("mission_charges"),
        Ingredients = [.. r["ingredients"].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).Select(x => new Ingredient(int.Parse(x[0]), int.Parse(x[1]), int.Parse(x[2]), x[3] == "1"))],
        Patch = r.Int("patch"), RequiredItem = r.Int("required_item"), RequiredStatus = r.Int("required_status"), MissionSeconds = r.Int("mission_seconds"),
        TierWorth = (r.Int("tier2_worth"), r.Int("tier1_worth")),
    };

    /// <summary>
    /// 配方实际使用的等级表行。会缩放的配方按人物等级换行，耐久基准固定 80。
    /// 要制作设施的配方，状态说明写着“配方等级会降至与自身等级相同”；这些配方都在 18 级以内，等级表每级一行。
    /// </summary>
    public RecipeLevel LevelRow(Recipe r, int crafterLevel) => r.MaxAdjustLevel == 0
        ? RecipeLevels[r.RequiredStatus != 0 ? Math.Min(r.RecipeLevel, Math.Max(crafterLevel, 1)) : r.RecipeLevel]
        : RecipeLevels[_levelAdjust[Math.Clamp(crafterLevel, 1, r.MaxAdjustLevel)]] with { Durability = 80 };

    public Consumable FindConsumable(string text, bool potion)
    {
        var hq = text.EndsWith("HQ", StringComparison.OrdinalIgnoreCase);
        var nq = text.EndsWith("NQ", StringComparison.OrdinalIgnoreCase);
        var name = hq || nq ? text[..^2].Trim() : text.Trim();
        return Consumables.Where(c => c.IsPotion == potion && c.Name == name && (!nq || !c.Hq)).OrderByDescending(c => c.Hq).FirstOrDefault()
            ?? throw new ArgumentException($"找不到{(potion ? "药品" : "食物")}: {text}");
    }

    private sealed class Row(Dictionary<string, int> header, string[] cells)
    {
        public string this[string column] => cells[header[column]];
        public int Int(string column) => int.Parse(this[column], CultureInfo.InvariantCulture);
        public bool Bool(string column) => this[column] == "1";
    }

    private IEnumerable<Row> Read(string file)
    {
        using var reader = new StreamReader(Path.Combine(Directory, file));
        var header = reader.ReadLine()!.Split('\t').Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0 && line[0] != '#')
                yield return new Row(header, line.Split('\t'));
    }
}
