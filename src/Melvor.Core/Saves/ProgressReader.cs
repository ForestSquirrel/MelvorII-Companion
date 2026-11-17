using System.Text;

namespace Melvor.Core.Saves;

/// <summary>Skill XP/levels, shop purchases and toolbelts from the save.</summary>
public static class ProgressReader
{
    public const string ShopEntity = "MelvorBase:Shop";

    /// <summary>Entity id → XP (ExperienceComponent / BaseExperience.ReadFrom: a double).</summary>
    public static Dictionary<string, double> ReadExperience(this SaveFile save)
    {
        var xp = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (entity, comps) in save.Entities)
            if (comps.TryGetValue("Experience", out var bytes) && bytes.Length >= 8)
                xp[entity] = Math.Max(0, BitConverter.ToDouble(bytes, 0));
        return xp;
    }

    /// <summary>ShopComponent.ReadFrom: settings, then count × { int quantity, string purchase }.</summary>
    public static Dictionary<string, int> ReadShopPurchases(this SaveFile save)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!save.HasComponent(ShopEntity, "Shop")) return result;
        using var r = save.OpenComponent(ShopEntity, "Shop");
        r.ReadBoolean(); r.ReadBoolean(); r.ReadBoolean(); // show purchased, show locked, hold to buy
        r.ReadInt32(); r.ReadInt32();                       // custom quantity, purchase mode
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            int quantity = r.ReadInt32();
            result[r.ReadString()] = quantity;
        }
        return result;
    }

    /// <summary>
    /// Entity id → toolbelt slot id → (item, quantity). ToolbeltComponent.ReadFrom:
    /// count × { slotId, region { int quantity, bool hasItem, [string item] } }, then loadouts.
    /// </summary>
    public static Dictionary<string, Dictionary<string, (string Item, int Quantity)>> ReadToolbelts(this SaveFile save)
    {
        var result = new Dictionary<string, Dictionary<string, (string, int)>>(StringComparer.Ordinal);
        foreach (var (entity, comps) in save.Entities)
        {
            if (!comps.ContainsKey("Toolbelt")) continue;
            using var r = save.OpenComponent(entity, "Toolbelt");
            var slots = new Dictionary<string, (string, int)>(StringComparer.Ordinal);
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string slot = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                using var rr = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
                int quantity = rr.ReadInt32();
                if (rr.ReadBoolean()) slots[slot] = (rr.ReadString(), quantity);
            }
            result[entity] = slots;
        }
        return result;
    }
}

/// <summary>The game's standard XP curve (StandardExperienceTable.Default: 0.25, 300, 2^(1/7)).</summary>
public static class ExperienceTable
{
    private static readonly List<double> Cache = [0];
    private static double s_sum;

    public static double XpForLevel(int level)
    {
        if (level < 1) return 0;
        lock (Cache)
        {
            for (int i = Cache.Count; i < level; i++)
            {
                s_sum += Math.Floor(i + 300 * Math.Pow(2, i / 7.0));
                Cache.Add(Math.Floor(0.25 * s_sum));
            }
            return Cache[level - 1];
        }
    }

    public static int LevelFromXp(double xp, int cap = 120)
    {
        int level = 1;
        while (level < cap && xp >= XpForLevel(level + 1)) level++;
        return level;
    }
}
