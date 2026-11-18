using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Core.Progress;

/// <summary>
/// What the save says about the player, for checking requirements/conditions the way the game does.
/// <see cref="Check"/> returns null for condition kinds not read from the save yet, so callers can
/// tell "not met" from "unknown".
/// </summary>
public sealed class PlayerState
{
    public IReadOnlyDictionary<string, double> Xp { get; }
    public AllStatistics Stats { get; }
    public IReadOnlyDictionary<string, int> ShopPurchases { get; }
    public IReadOnlySet<string> Pets { get; }
    public IReadOnlyDictionary<string, ConstellationNodes> Astrology { get; }
    public IReadOnlySet<string> ToolbeltItems { get; }
    public IReadOnlySet<string> WornItems { get; }
    /// <summary>Agility technique → level (uncapped curve; requirement levels never exceed a cap).</summary>
    public IReadOnlyDictionary<string, int> TechniqueLevels { get; }
    /// <summary>Hunting journal levels of every animal with an entry.</summary>
    public IReadOnlyList<int> JournalLevels { get; }
    public (int RareSpecies, int Collectables) JournalCounts { get; }

    public PlayerState(SaveFile save)
    {
        Xp = save.ReadExperience();
        Stats = save.ReadAllStatistics();
        ShopPurchases = save.ReadShopPurchases();
        Pets = save.ReadUnlockedPets();
        Astrology = save.ReadAstrology();
        ToolbeltItems = save.ReadToolbelts().Values.SelectMany(s => s.Values.Select(v => v.Item)).ToHashSet(StringComparer.Ordinal);
        WornItems = save.ReadEquipment()?.Slots.Where(s => s.ItemId is not null).Select(s => s.ItemId!).ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>();
        TechniqueLevels = save.ReadAgilityTechniques().ToDictionary(kv => kv.Key, kv => MoreProgressReader.TechniqueLevel(kv.Value, 999), StringComparer.Ordinal);
        JournalLevels = save.ReadHuntingJournal().Values.Select(e => MoreProgressReader.JournalLevel(e.Xp)).ToList();
        JournalCounts = save.ReadHuntingJournalCounts();
    }

    public int Level(string skill) => ExperienceTable.LevelFromXp(Xp.GetValueOrDefault(skill));

    /// <summary>All requirements met? null when one can't be checked. IsOr entries form an any-of group.</summary>
    public bool? AllMet(JsonElement requirements)
    {
        if (requirements.ValueKind != JsonValueKind.Array) return true;
        var and = new List<bool?>();
        var or = new List<bool?>();
        foreach (var r in requirements.EnumerateArray())
        {
            bool isOr = r.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object
                && d.TryGetProperty("IsOr", out var o) && o.ValueKind == JsonValueKind.True;
            (isOr ? or : and).Add(Check(r));
        }
        if (or.Count > 0) and.Add(or.Any(x => x == true) ? true : or.Any(x => x is null) ? null : false);
        return and.Any(x => x == false) ? false : and.Any(x => x is null) ? null : true;
    }

    /// <summary>One condition { Type, Data }. null = kind not read from the save yet.</summary>
    public bool? Check(JsonElement cond)
    {
        string type = cond.TryGetProperty("Type", out var t) ? t.GetString() ?? "" : "";
        var d = cond.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        double Value(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        string? Str(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string? Entity() => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object
            && c.TryGetProperty("Entity", out var e) ? e.GetString() : null;

        switch (type)
        {
            case "MelvorBase:Level":
                return Entity() is { } skill && Level(skill) >= Value("Level");
            case "MelvorBase:ShopPurchase":
                return Str("ShopPurchase") is { } p && ShopPurchases.GetValueOrDefault(p) >= Math.Max(1, Value("Amount"));
            case "MelvorBase:PetUnlocked":
                return Str("Pet") is { } pet && Pets.Contains(pet);
            case "MelvorBase:ToolbeltItemEquipped":
                return Str("Item") is { } tool && ToolbeltItems.Contains(tool);
            case "MelvorBase:EquipmentItemEquipped":
                return Str("Item") is { } gear && WornItems.Contains(gear);
            case "MelvorBase:AstrologyMinorNodeUnlockCount":
            case "MelvorBase:AstrologyMajorNodeUnlockCount":
                if (Str("Constellation") is not { } con) return null;
                var nodes = Astrology.GetValueOrDefault(con);
                int count = nodes is null ? 0 : type.Contains("Minor") ? nodes.Minor.Count : nodes.Major.Count;
                return count >= Value("Count");
            case "MelvorBase:AstrologyMajorNodeUnlocked":
                return Str("MajorNode") is { } major && Astrology.Values.Any(n => n.Major.Contains(major));
            case "MelvorBase:AgilityTechniqueLevel":
                return Str("Technique") is { } tech && TechniqueLevels.GetValueOrDefault(tech, 1) >= Value("Level");
            case "MelvorBase:AgilityNumTechniquesLevel":
                return TechniqueLevels.Values.Count(l => l >= Value("Level")) >= Value("NumTechniques");
            case "MelvorBase:HuntingMaxLevelAnimals":
                return JournalLevels.Count(l => l >= Value("Level")) >= Value("Count");
            case "MelvorBase:HuntingUniqueRareSpeciesFound":
                return JournalCounts.RareSpecies >= Value("Count");
            case "MelvorBase:HuntingUniqueCollectablesFound":
                return JournalCounts.Collectables >= Value("Count");
            case "MelvorBase:ValueStatistic":
                return Str("Statistic") is { } simple ? Stats.Simple.GetValueOrDefault(simple) >= Value("Value") : null;
        }
        // "Statistic X for object Y ≥ Value" (ItemStatistic, EnemyStatistic, SlayerMasterStatistic, …).
        if (Str("Statistic") is { } statistic && d.ValueKind == JsonValueKind.Object)
        {
            string? key = d.EnumerateObject().Where(p => p.Name != "Statistic" && p.Value.ValueKind == JsonValueKind.String)
                .Select(p => p.Value.GetString()).FirstOrDefault();
            if (key is not null && Stats.Keyed.ContainsKey(statistic)) return Stats.Get(statistic, key) >= Value("Value");
            if (key is not null) return Value("Value") <= 0; // statistic never recorded: 0
        }
        return null;
    }
}
