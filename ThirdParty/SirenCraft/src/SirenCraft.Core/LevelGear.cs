namespace SirenCraft.Core;

/// <summary>某个等级大致能有的三维，由装备表算出。</summary>
public static class LevelGear
{
    private static IEnumerable<IGrouping<int, GearItem>> Slots(GameData data, int job, int level)
        => data.Gear.Values.Where(g => (g.Jobs >> job & 1) == 1 && g.Level <= level && g.Level > level - 10).GroupBy(g => g.Slot == 13 ? 1 : g.Slot);

    private static int Count(int slot) => slot == 12 ? 2 : 1; // 戒指两枚

    /// <summary>下限是这十级里最差的装备、不镶嵌；上限是最好的装备、镶嵌得较满、带食药。</summary>
    public static (Stats Low, Stats High) Range(GameData data, int job, int level)
    {
        var (low, high) = (new Stats(0, 0, GearSet.BaseCP), new Stats(0, 0, GearSet.BaseCP));
        foreach (var slot in Slots(data, job, level))
        {
            var worst = slot.MinBy(g => g.ItemLevel)!;
            var best = slot.MaxBy(g => g.ItemLevel)!;
            int Melded(int own, int cap) => own + Math.Max(0, cap - own) * 3 / 4;
            for (var n = Count(slot.Key); n > 0; n--)
            {
                low += worst.Stats;
                high += new Stats(Melded(best.Stats.Craftsmanship, best.Cap.Craftsmanship), Melded(best.Stats.Control, best.Cap.Control), Melded(best.Stats.CP, best.Cap.CP));
            }
        }
        return (low, new(high.Craftsmanship * 103 / 100, high.Control * 103 / 100, high.CP * 115 / 100));
    }

    /// <summary>这十级的装备混着穿：每个部位取品级居中的那件，不镶嵌、不吃食药。</summary>
    public static Stats Mixed(GameData data, int job, int level)
        => Slots(data, job, level).Aggregate(new Stats(0, 0, GearSet.BaseCP), (sum, slot) =>
        {
            var sorted = slot.OrderBy(g => g.ItemLevel).ThenBy(g => g.Id).ToArray();
            for (var n = Count(slot.Key); n > 0; n--) sum += sorted[sorted.Length / 2].Stats;
            return sum;
        });
}
