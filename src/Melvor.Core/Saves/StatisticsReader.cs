using System.Text;

namespace Melvor.Core.Saves;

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

    /// <summary>Item ids the game counts as found; empty when the save has no bank statistics.</summary>
    public static HashSet<string> ReadFoundItems(this SaveFile save)
    {
        if (!save.HasComponent(BankReader.BankEntity, ComponentId)) return [];
        var stats = save.ReadStatistics(BankReader.BankEntity);
        return stats.Item.TryGetValue(ItemFound, out var found)
            ? found.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal)
            : [];
    }
}
