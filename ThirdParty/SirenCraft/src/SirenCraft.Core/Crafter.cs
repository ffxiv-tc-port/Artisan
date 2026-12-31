using System.Text.Json;

namespace SirenCraft.Core;

/// <summary>一套装备的基础属性：含镶嵌与 180 基础制作力，不含食药、专家之证。</summary>
public sealed record GearSet(string Id, string Name, string Tier, Stats Stats, Stats? Published, IReadOnlyList<(GearItem Item, IReadOnlyList<Materia> Melds)> Pieces, Consumable Food, Consumable? Potion)
{
    /// <summary>主手说明写有“高品质状态时品质上升量是通常状态的 1.75 倍”</summary>
    public bool EnhancedGood => Pieces.Any(p => p.Item.EnhancedGood);

    /// <summary>穿这套装备的 100 级人物，默认带推荐食药。</summary>
    public Crafter ToCrafter(bool buffs = true, bool specialist = false) => new()
    {
        Gear = Stats, EnhancedGood = EnhancedGood, Specialist = specialist, Food = buffs ? Food : null, Potion = buffs ? Potion : null,
    };

    /// <summary>配方指定必须装备某件物品时，换上它（不镶嵌），其余不变。</summary>
    public GearSet For(GameData data, Recipe r)
    {
        if (r.RequiredItem == 0 || !data.Gear.TryGetValue(r.RequiredItem, out var must)) return this;
        static int Place(GearItem g) => g.Slot == 13 ? 1 : g.Slot;
        var pieces = Pieces.Select(p => Place(p.Item) == Place(must) ? (must, (IReadOnlyList<Materia>)[]) : p).ToList();
        return this with { Pieces = pieces, Stats = pieces.Aggregate(new Stats(0, 0, BaseCP), (sum, x) => sum + PieceStats(x.Item1, x.Item2)), Published = null };
    }

    /// <summary>50 级以上人物自带的制作力</summary>
    public const int BaseCP = 180;

    private static readonly Dictionary<string, int[]> Slots = new()
    {
        ["main"] = [1, 13], ["off"] = [2], ["head"] = [3], ["body"] = [4], ["hands"] = [5], ["legs"] = [7], ["feet"] = [8],
        ["ear"] = [9], ["neck"] = [10], ["wrist"] = [11], ["ring1"] = [12], ["ring2"] = [12],
    };

    public static IReadOnlyList<GearSet> Load(GameData data, int job)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(data.Directory, "gearsets.json")));
        return [.. doc.RootElement.GetProperty("sets").EnumerateArray().Select(e => Build(data, job, e))];
    }

    private static GearSet Build(GameData data, int job, JsonElement e)
    {
        var pieces = new List<(GearItem, IReadOnlyList<Materia>)>();
        foreach (var p in e.GetProperty("pieces").EnumerateObject())
        {
            var (prefix, ilvl, melds) = (p.Value[0].GetString()!, p.Value[1].GetInt32(), p.Value[2].GetString()!);
            var item = data.Gear.Values.Where(g => Slots[p.Name].Contains(g.Slot) && g.ItemLevel == ilvl && (g.Jobs >> job & 1) == 1
                && g.Name.StartsWith(prefix) && !g.Name.Contains("复制品")).ToList();
            if (item.Count != 1)
                throw new InvalidDataException($"预设 {e.GetProperty("id")} 的 {p.Name} 匹配到 {item.Count} 件装备");
            var materia = melds.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(m => FindMateria(data, m)).ToList();
            if (materia.Count > (item[0].Overmeld ? 5 : item[0].Sockets))
                throw new InvalidDataException($"{item[0].Name} 镶嵌数超过上限");
            pieces.Add((item[0], materia));
        }
        var stats = pieces.Aggregate(new Stats(0, 0, BaseCP), (sum, x) => sum + PieceStats(x.Item1, x.Item2));
        var pub = e.GetProperty("published");
        return new(e.GetProperty("id").GetString()!, e.GetProperty("name").GetString()!, e.GetProperty("tier").GetString()!, stats,
            pub.ValueKind == JsonValueKind.Array ? new Stats(pub[0].GetInt32(), pub[1].GetInt32(), pub[2].GetInt32()) : null, pieces,
            data.FindConsumable(e.GetProperty("food").GetString()!, false), e.GetProperty("potion").GetString() is { Length: > 0 } p1 ? data.FindConsumable(p1, true) : null);
    }

    private static Materia FindMateria(GameData data, string code)
    {
        var stat = code[0] switch { 'C' => "craft", 'T' => "control", 'P' => "cp", _ => throw new FormatException(code) };
        return data.Materia.Single(m => m.Stat == stat && m.Grade == int.Parse(code[1..]));
    }

    /// <summary>单件属性：镶嵌后不超过该品级、该部位的上限。</summary>
    public static Stats PieceStats(GearItem g, IEnumerable<Materia> melds)
    {
        var sum = melds.ToLookup(m => m.Stat, m => m.Value);
        int Add(int own, int cap, string stat) => Math.Max(own, Math.Min(cap, own + sum[stat].Sum()));
        return new(Add(g.Stats.Craftsmanship, g.Cap.Craftsmanship, "craft"), Add(g.Stats.Control, g.Cap.Control, "control"), Add(g.Stats.CP, g.Cap.CP, "cp"));
    }
}

/// <summary>开始制作时的人物：装备属性、等级、专家、食物、药品。</summary>
public sealed record Crafter
{
    /// <summary>专家之证的属性加成（国服客户端物品数据）</summary>
    public static readonly Stats SpecialistBonus = new(20, 20, 15);

    public required Stats Gear { get; init; }
    public int Level { get; init; } = 100;
    public bool Specialist { get; init; }
    public bool ManipulationUnlocked { get; init; } = true;
    public Consumable? Food { get; init; }
    public Consumable? Potion { get; init; }
    /// <summary>主手是否让高品质的加工倍率从 1.5 提高到 1.75</summary>
    public bool EnhancedGood { get; init; }

    /// <summary>由游戏里看到的最终面板（已含专家、食药）反推。</summary>
    public static Crafter FromTotal(Stats total, int level, bool specialist, bool manipulation = true, bool enhancedGood = false) => new()
    {
        Gear = specialist ? new(total.Craftsmanship - SpecialistBonus.Craftsmanship, total.Control - SpecialistBonus.Control, total.CP - SpecialistBonus.CP) : total,
        Level = level, Specialist = specialist, ManipulationUnlocked = manipulation, EnhancedGood = enhancedGood,
    };

    /// <summary>食药之前的面板。食药的百分比按它计算。</summary>
    public Stats Unbuffed => Specialist ? Gear + SpecialistBonus : Gear;

    public Stats Total => Unbuffed + Bonus(Food, Unbuffed) + Bonus(Potion, Unbuffed);

    public static Stats Bonus(Consumable? c, Stats s) => c is null ? default : new(
        Math.Min(c.CraftMax, s.Craftsmanship * c.CraftPct / 100),
        Math.Min(c.ControlMax, s.Control * c.ControlPct / 100),
        Math.Min(c.CPMax, s.CP * c.CPPct / 100));
}
