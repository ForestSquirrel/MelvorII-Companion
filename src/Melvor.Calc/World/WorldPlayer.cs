// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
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
    /// <summary>The selected setup in this world, including the stance for the equipped weapon.</summary>
    public static CombatLoadout ActiveLoadout(this WorldSnapshot world, GameData data)
    {
        var gear = world.Worn.Where(p => p.Value is { Item: not null, IsOccupied: false })
            .ToDictionary(p => p.Key, p => p.Value.Item!, StringComparer.Ordinal);
        string? food = world.Food.GetValueOrDefault(CombatFight.Entity);
        var loadout = new CombatLoadout(gear, null, world.Spell.Spell, [.. (world.ActivePrayers ?? world.Prayers).Values], food,
            SlayerTargets: world.SlayerTasks.Values.SlayerTaskEnemies().ToDictionary(p => p.Key,
                p => (IReadOnlyList<string>)p.Value.Select(t => t.MasterId).ToList(), StringComparer.Ordinal));
        var weapon = CombatFight.WeaponType(data, loadout);
        if (weapon is not null) loadout = loadout with { StanceId = world.Stances.GetValueOrDefault(weapon.Id) };
        return loadout with { StanceId = CombatFight.Stance(data, loadout) };
    }

    /// <summary>The combat level components at the snapshot's XP, also used to replay a real fight.</summary>
    public static Dictionary<string, int> CombatLevels(this WorldSnapshot world, GameData data) =>
        data.OfType("CombatLevel").ToDictionary(l => l.Id, l =>
            l.Json.TryGetProperty("Component", out var c) && ActionCtx.Str(c, "Entity") is { } skill && world.Xp.TryGetValue(skill, out var xp)
                ? ExperienceTable.SkillLevel(xp.Value) : 99, StringComparer.Ordinal);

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
    private static readonly ConditionalWeakTable<WorldSnapshot, Tuple<GameData, PlayerState>> s_states = new();
    // Level-ups and purchases share the save's large, immutable statistics section. Decode its
    // keyed counters once, including when a Guild task produces a new version of that section.
    private static readonly ConditionalWeakTable<ImmutableSortedDictionary<string, double>, AllStatistics> s_stats = new();

    /// <summary>The snapshot's requirement state, built once per snapshot (snapshots are immutable; the search asks often).</summary>
    public static PlayerState State(this WorldSnapshot s, GameData data)
    {
        if (s_states.TryGetValue(s, out var had) && ReferenceEquals(had.Item1, data)) return had.Item2;
        var state = BuildState(s, data);
        s_states.AddOrUpdate(s, Tuple.Create(data, state));
        return state;
    }

    private static AllStatistics DecodeStatistics(ImmutableSortedDictionary<string, double> statistics)
    {
        var simple = new Dictionary<string, double>(StringComparer.Ordinal);
        var keyed = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (k, v) in statistics)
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
        return new AllStatistics(simple, keyed);
    }

    private static PlayerState BuildState(WorldSnapshot s, GameData data)
    {
        var parts = new PlayerStateParts(
            Xp: s.XpNow(),
            Stats: s_stats.GetValue(s.Statistics, DecodeStatistics),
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

/// <summary>A snapshot's side inputs in the shapes the skill calculators take (EVENT_WORLD_MODEL §5: reads moved off the save).</summary>
public static class WorldInputs
{
    /// <summary>Item id → whole bank count now (an expected, fractional count rounds down).</summary>
    public static Dictionary<string, long> BankCounts(this WorldSnapshot s) =>
        s.Bank.ToDictionary(kv => kv.Key, kv => (long)Math.Floor(kv.Value.Value), StringComparer.Ordinal);

    /// <summary>Woodcutting overgrowth stacks: recipe id → effect id → stacks.</summary>
    public static Dictionary<string, Dictionary<string, int>> OvergrowthStacks(this WorldSnapshot s) =>
        s.Overgrowth.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>Hunting journal: species id → (discovered, XP now).</summary>
    public static Dictionary<string, (bool Discovered, double Xp)> HuntingJournal(this WorldSnapshot s) =>
        s.Journal.ToDictionary(kv => kv.Key, kv => (kv.Value.Discovered, kv.Value.Xp.Value), StringComparer.Ordinal);

    /// <summary>Agility technique id → XP now (a new dictionary the caller may change).</summary>
    public static Dictionary<string, double> TechniqueXp(this WorldSnapshot s) =>
        s.Techniques.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal);

    /// <summary>Agility shortcuts built, as (path, obstacle).</summary>
    public static HashSet<(string Path, string Obstacle)> Shortcuts(this WorldSnapshot s) =>
        s.AgilityShortcuts.Select(x => x.IndexOf('/', StringComparison.Ordinal) is var i && i >= 0 ? (x[..i], x[(i + 1)..]) : (x, "")).ToHashSet();

    /// <summary>One skill's toolbelt: slot id → (item, quantity); null when it has none.</summary>
    public static Dictionary<string, (string Item, int Quantity)>? ToolbeltOf(this WorldSnapshot s, string entity) =>
        s.Toolbelts.TryGetValue(entity, out var belt) ? belt.ToDictionary(kv => kv.Key, kv => (kv.Value.Item, kv.Value.Quantity), StringComparer.Ordinal) : null;

    /// <summary>
    /// The snapshot with one skill's toolbelt slots replaced (slot id → item id, null: empty slot); a slot keeping its
    /// item keeps its quantity, a new item counts 1 (as <see cref="Melvor.Core.Modifiers.PlayerModifiers.ApplyOverride"/>).
    /// </summary>
    public static WorldSnapshot WithToolbelt(this WorldSnapshot s, string entity, IReadOnlyDictionary<string, string?> slots)
    {
        var belt = s.Toolbelts.GetValueOrDefault(entity) ?? WorldSnapshot.Empty<ToolSlot>();
        foreach (var (slot, item) in slots)
            belt = item is null ? belt.Remove(slot)
                : belt.SetItem(slot, belt.TryGetValue(slot, out var had) && had.Item == item ? had : new ToolSlot(item, 1));
        return s with { Toolbelts = s.Toolbelts.SetItem(entity, belt) };
    }
}
