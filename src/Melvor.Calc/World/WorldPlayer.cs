using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// The player a snapshot describes, in the forms the calculators take: a <see cref="PlayerState"/> (levels,
/// requirements) and a <see cref="ModifierSet"/>. Both are derived from the snapshot alone, never from a save, so a
/// what-if is a changed snapshot: wear an item in it and its modifiers follow (EVENT_WORLD_MODEL §4.3).
/// </summary>
public static class WorldPlayer
{
    /// <summary>Skill entity id → XP now (the flows' values at the snapshot's time).</summary>
    public static IReadOnlyDictionary<string, double> XpNow(this WorldSnapshot s) =>
        s.Xp.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal);

    /// <summary>Item id → bank count now.</summary>
    public static IReadOnlyDictionary<string, double> BankNow(this WorldSnapshot s) =>
        s.Bank.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal);

    /// <summary>Mastery Guild standings in the reader's form, skill → standing.</summary>
    public static IReadOnlyDictionary<string, GuildStanding> GuildStandings(this WorldSnapshot s) =>
        s.Guild.ToDictionary(kv => kv.Key, kv => kv.Value.ToStanding(kv.Key), StringComparer.Ordinal);

    /// <summary>The snapshot's player, for levels and requirement checks.</summary>
    public static PlayerState State(this WorldSnapshot s, GameData data)
    {
        var simple = new Dictionary<string, double>(StringComparer.Ordinal);
        var keyed = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (k, v) in s.Statistics)
        {
            int sep = k.IndexOf(WorldSnapshot.StatisticKeySeparator, StringComparison.Ordinal);
            if (sep < 0) simple[k] = v;
            else
            {
                string stat = k[..sep];
                if (!keyed.TryGetValue(stat, out var d)) keyed[stat] = d = new Dictionary<string, double>(StringComparer.Ordinal);
                d[k[(sep + 1)..]] = v;
            }
        }
        var parts = new PlayerStateParts(
            Xp: s.XpNow(),
            Stats: new AllStatistics(simple, keyed),
            ShopPurchases: s.ShopPurchases,
            Pets: s.Pets,
            Astrology: s.Astrology,
            ToolbeltItems: s.Toolbelts.Values.SelectMany(b => b.Values.Select(t => t.Item)).ToHashSet(StringComparer.Ordinal),
            WornItems: s.Worn.Values.Where(w => w.Item is not null).Select(w => w.Item!).ToHashSet(StringComparer.Ordinal),
            TechniqueLevels: s.Techniques.ToDictionary(kv => kv.Key, kv => MoreProgressReader.TechniqueLevel(kv.Value.Value, 999), StringComparer.Ordinal),
            JournalLevels: s.Journal.Values.Select(e => MoreProgressReader.JournalLevel(e.Xp.Value)).ToList(),
            JournalCounts: (s.JournalCounts.RareSpecies, s.JournalCounts.Collectables),
            Quests: s.Quests,
            AgilityShortcuts: s.AgilityShortcuts.Count);
        return new PlayerState(parts, data, s.GuildStandings());
    }

    /// <summary>What the modifier sources read, from the snapshot (worn items without the slots an item spills into).</summary>
    public static ModifierInputs ModifierInputs(this WorldSnapshot s, GameData data, PlayerState? state = null) =>
        new(s.XpNow(),
            s.Worn.Values.Where(w => w.Item is not null && !w.IsOccupied).Select(w => w.Item!).ToHashSet(StringComparer.Ordinal),
            s.Toolbelts.Select(kv => (kv.Key, (IReadOnlyList<string>)kv.Value.Values.Select(t => t.Item).ToList())).ToList(),
            s.ShopPurchases,
            s.Pets,
            s.Astrology,
            s.Bonfire,
            s.Guild.Select(kv => kv.Value.ToStanding(kv.Key)).ToList(),
            state ?? s.State(data));

    /// <summary>The snapshot's modifiers: the same sources <see cref="PlayerModifiers.Build(GameData, SaveFile?, IReadOnlyDictionary{string, IReadOnlyDictionary{string, string?}}?, IReadOnlyDictionary{string, string}?)"/> reads from a save.</summary>
    public static ModifierSet Modifiers(this WorldSnapshot s, GameData data, PlayerState? state = null) =>
        PlayerModifiers.Build(data, s.ModifierInputs(data, state));
}
