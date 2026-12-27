// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Saves;

/// <summary>All statistics of a save (see <see cref="StatisticsReader.ReadAllStatistics"/>).</summary>
public sealed record AllStatistics(
    IReadOnlyDictionary<string, double> Simple,
    IReadOnlyDictionary<string, Dictionary<string, double>> Keyed)
{
    public double Get(string statistic, string key) =>
        Keyed.TryGetValue(statistic, out var d) ? d.GetValueOrDefault(key) : 0;
}

/// <summary>Values of one entity's "Statistics" component.</summary>
public sealed record Statistics(
    IReadOnlyDictionary<string, double> Simple,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Item,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Currency)
{
    public double ItemValue(string statisticId, string itemId) =>
        Item.TryGetValue(statisticId, out var d) ? d.GetValueOrDefault(itemId) : 0;
}

/// <summary>
/// StatisticsComponent.ReadFrom: simple stats { id, region { double } }, then item and currency
/// stats { id, region { count, { double value, string objectId } } }.
/// </summary>
public static class StatisticsReader
{
    public const string ComponentId = "Statistics";
    /// <summary>ItemFoundStatistic: the game's "found" flag is this value &gt; 0 (ItemCompletionComponent.IsItemFound).</summary>
    public const string ItemFound = "MelvorBase:BankItemFound";
    /// <summary>ItemOpenedStatistic: how many of each openable item the player has opened (value &gt; 0).</summary>
    public const string ItemOpened = "MelvorBase:BankItemOpened";

    public static Statistics ReadStatistics(this SaveFile save, string entityId)
    {
        using var r = save.OpenComponent(entityId, ComponentId);
        var simple = new Dictionary<string, double>(StringComparer.Ordinal);
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string id = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            if (region.Length == 8) simple[id] = BitConverter.ToDouble(region);
        }
        var items = ReadDictionaries(r);
        var currencies = ReadDictionaries(r);
        return new Statistics(simple, items, currencies);
    }

    private static Dictionary<string, IReadOnlyDictionary<string, double>> ReadDictionaries(BinaryReader r)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal);
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string id = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            using var rr = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
            int count = rr.ReadInt32();
            var values = new Dictionary<string, double>(count, StringComparer.Ordinal);
            for (int j = 0; j < count; j++)
            {
                double v = rr.ReadDouble();
                values[rr.ReadString()] = v;
            }
            if (rr.BaseStream.Position != region.Length)
                throw new InvalidDataException($"Statistic {id}: read {rr.BaseStream.Position} of {region.Length} bytes.");
            result[id] = values;
        }
        return result;
    }

    /// <summary>
    /// Every statistic in the save, merged across entities: simple values by statistic id, and keyed
    /// values (item, currency, slayer master, enemy, agility course…) by statistic id → object id.
    /// Skill-specific Statistics components call the base ReadFrom first and then add more keyed
    /// blocks in the same format, so everything after the base is read the same way.
    /// </summary>
    public static AllStatistics ReadAllStatistics(this SaveFile save)
    {
        var simple = new Dictionary<string, double>(StringComparer.Ordinal);
        var keyed = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (entity, comps) in save.Entities)
        {
            if (!comps.TryGetValue(ComponentId, out var bytes)) continue;
            using var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            try
            {
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    string id = r.ReadString();
                    byte[] region = r.ReadBytes(r.ReadInt32());
                    if (region.Length == 8) simple[id] = BitConverter.ToDouble(region);
                }
                while (r.BaseStream.Position < bytes.Length)
                    foreach (var (id, values) in ReadDictionaries(r))
                    {
                        if (!keyed.TryGetValue(id, out var d)) keyed[id] = d = new Dictionary<string, double>(StringComparer.Ordinal);
                        foreach (var (k, v) in values) d[k] = v;
                    }
            }
            catch (EndOfStreamException)
            {
                // A block we don't understand: keep what was read so far for this entity.
            }
        }
        return new AllStatistics(simple, keyed);
    }

    /// <summary>Item ids the game counts as found; empty when the save has no bank statistics.</summary>
    public static HashSet<string> ReadFoundItems(this SaveFile save)
    {
        if (!save.HasComponent(BankReader.BankEntity, ComponentId)) return [];
        var stats = save.ReadStatistics(BankReader.BankEntity);
        return stats.Item.TryGetValue(ItemFound, out var found)
            ? found.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal)
            : [];
    }

    /// <summary>
    /// Item id → "Times Opened" for every openable item (geodes, chests, bird nests, survey findings,
    /// …). Whole-number counts, stored by the game as double; empty when the save has no bank
    /// statistics or nothing has been opened.
    /// </summary>
    public static IReadOnlyDictionary<string, double> ReadOpenedItems(this SaveFile save)
    {
        if (!save.HasComponent(BankReader.BankEntity, ComponentId))
            return new Dictionary<string, double>(StringComparer.Ordinal);
        var stats = save.ReadStatistics(BankReader.BankEntity);
        return stats.Item.TryGetValue(ItemOpened, out var opened)
            ? opened.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)
            : new Dictionary<string, double>(StringComparer.Ordinal);
    }
}
