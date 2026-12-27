// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// A property of a snapshot a rate function reads (EVENT_WORLD_MODEL §4.3, "declared inputs"). Most are whole
/// sections; <see cref="Levels"/>, <see cref="TechniqueLevels"/> and <see cref="JournalLevels"/> are derived views,
/// so XP gained within a level changes nothing a rate function sees: only a level-up (a rate-change event) does.
/// </summary>
public enum WorldInput
{
    /// <summary>Every skill's level (from <see cref="WorldSnapshot.Xp"/>), not its XP.</summary>
    Levels,
    /// <summary>Raw skill XP (for a function that shows progress within a level).</summary>
    Xp,
    Bank,
    Currencies,
    Found,
    Worn,
    Toolbelts,
    ShopPurchases,
    Pets,
    Astrology,
    Auroras,
    Bonfire,
    Guild,
    GuildTasks,
    /// <summary>Agility technique levels (from <see cref="WorldSnapshot.Techniques"/>).</summary>
    TechniqueLevels,
    /// <summary>Raw Agility technique XP.</summary>
    Techniques,
    AgilityShortcuts,
    /// <summary>Hunting journal levels and discovered flags (from <see cref="WorldSnapshot.Journal"/>).</summary>
    JournalLevels,
    /// <summary>Raw hunting journal entries (XP).</summary>
    Journal,
    JournalCounts,
    Plots,
    Pastures,
    Overgrowth,
    FishingPriorities,
    Food,
    Stances,
    Prayers,
    Spell,
    SlayerTasks,
    Quests,
    Statistics,
    CombatProgress,
    StoredGear,
    GrainMill,
    CurrentHitpoints,
}

/// <summary>Declared inputs: the key of a snapshot's values for a set of them, and the sets every calculator shares.</summary>
public static class DeclaredInputs
{
    /// <summary>
    /// What the player's modifiers and requirement checks read (<see cref="WorldPlayer.Modifiers"/>,
    /// <see cref="WorldPlayer.State"/>): every rate function built on them reads at least these.
    /// </summary>
    public static readonly IReadOnlySet<WorldInput> Player = new HashSet<WorldInput>
    {
        WorldInput.Levels, WorldInput.Worn, WorldInput.Toolbelts, WorldInput.ShopPurchases, WorldInput.Pets, WorldInput.Astrology,
        WorldInput.Bonfire, WorldInput.Guild, WorldInput.TechniqueLevels, WorldInput.JournalLevels, WorldInput.JournalCounts,
        WorldInput.AgilityShortcuts, WorldInput.Quests, WorldInput.Statistics,
    };

    /// <summary>The canonical text of one input's value in a snapshot (derived inputs computed, sections as they are).</summary>
    public static object? ValueOf(WorldSnapshot s, WorldInput input) => input switch
    {
        WorldInput.Levels => s.Xp.ToDictionary(kv => kv.Key, kv => ExperienceTable.SkillLevel(kv.Value.Value), StringComparer.Ordinal),
        WorldInput.Xp => s.Xp,
        WorldInput.Bank => s.Bank,
        WorldInput.Currencies => s.Currencies,
        WorldInput.Found => s.Found,
        WorldInput.Worn => s.Worn,
        WorldInput.Toolbelts => s.Toolbelts,
        WorldInput.ShopPurchases => s.ShopPurchases,
        WorldInput.Pets => s.Pets,
        WorldInput.Astrology => s.Astrology,
        WorldInput.Auroras => s.Auroras,
        WorldInput.Bonfire => s.Bonfire,
        WorldInput.Guild => s.Guild,
        WorldInput.GuildTasks => s.GuildTasks,
        WorldInput.TechniqueLevels => s.Techniques.ToDictionary(kv => kv.Key, kv => MoreProgressReader.TechniqueLevel(kv.Value.Value, 999), StringComparer.Ordinal),
        WorldInput.Techniques => s.Techniques,
        WorldInput.AgilityShortcuts => s.AgilityShortcuts,
        WorldInput.JournalLevels => s.Journal.ToDictionary(kv => kv.Key, kv => (kv.Value.Discovered, MoreProgressReader.JournalLevel(kv.Value.Xp.Value)), StringComparer.Ordinal),
        WorldInput.Journal => s.Journal,
        WorldInput.JournalCounts => s.JournalCounts,
        WorldInput.Plots => s.Plots,
        WorldInput.Pastures => s.Pastures,
        WorldInput.Overgrowth => s.Overgrowth,
        WorldInput.FishingPriorities => s.FishingPriorities,
        WorldInput.Food => s.Food,
        WorldInput.Stances => s.Stances,
        WorldInput.Prayers => new { s.Prayers, Active = s.ActivePrayers ?? s.Prayers },
        WorldInput.Spell => s.Spell,
        WorldInput.SlayerTasks => s.SlayerTasks,
        WorldInput.Quests => s.Quests,
        WorldInput.Statistics => s.Statistics,
        WorldInput.CombatProgress => s.CombatProgress,
        WorldInput.StoredGear => s.StoredGear,
        WorldInput.GrainMill => s.GrainMill,
        WorldInput.CurrentHitpoints => s.CurrentHitpoints,
        _ => throw new ArgumentOutOfRangeException(nameof(input), input, null),
    };

    // Plot, mill, feed and production rates all read the same player.
    // Share that key across result types without retaining old snapshots.
    private static readonly ConditionalWeakTable<WorldSnapshot, string> PlayerKeys = new();
    public static string PlayerKey(WorldSnapshot world) =>
        PlayerKeys.TryGetValue(world, out var key) ? key : PlayerKeys.GetValue(world, static snapshot => Key(snapshot, Player));

    // Most timer and supplier events only change stock and within-level XP.
    // Check every declared input. A different technique or journal map falls
    // back to the full derived key, even if its levels may still match.
    public static bool SamePlayer(WorldSnapshot a, WorldSnapshot b)
    {
        foreach (var input in Player)
        {
            bool shared = input switch
            {
                WorldInput.Levels => SameLevels(a, b),
                WorldInput.TechniqueLevels => ReferenceEquals(a.Techniques, b.Techniques),
                WorldInput.JournalLevels => ReferenceEquals(a.Journal, b.Journal),
                WorldInput.JournalCounts => a.JournalCounts == b.JournalCounts,
                _ => ReferenceEquals(ValueOf(a, input), ValueOf(b, input)),
            };
            if (!shared) return false;
        }
        return true;
    }

    public static bool SameLevels(WorldSnapshot a, WorldSnapshot b)
    {
        if (ReferenceEquals(a.Xp, b.Xp)) return true;
        if (a.Xp.Count != b.Xp.Count) return false;
        using var other = b.Xp.GetEnumerator();
        foreach (var (key, xp) in a.Xp)
        {
            if (!other.MoveNext() || other.Current.Key != key) return false;
            double prior = other.Current.Value.Value;
            if (prior != xp.Value && ExperienceTable.SkillLevel(prior) != ExperienceTable.SkillLevel(xp.Value)) return false;
        }
        return true;
    }

    // A mill batch updates XP and stock every few minutes. Build a derived
    // level map once per immutable input section, including across lanes.
    // Keep distinct caches even when XP and techniques share an empty map.
    private static readonly ConditionalWeakTable<object, byte[]> Levels = new();
    private static readonly ConditionalWeakTable<object, byte[]> TechniqueLevels = new();
    private static readonly ConditionalWeakTable<object, byte[]> JournalLevels = new();

    private static byte[] Section(WorldSnapshot s, WorldInput input) => input switch
    {
        WorldInput.Levels => Levels.GetValue(s.Xp, _ => Canon.HashOf(ValueOf(s, input))),
        WorldInput.TechniqueLevels => TechniqueLevels.GetValue(s.Techniques, _ => Canon.HashOf(ValueOf(s, input))),
        WorldInput.JournalLevels => JournalLevels.GetValue(s.Journal, _ => Canon.HashOf(ValueOf(s, input))),
        _ => Canon.HashOf(ValueOf(s, input)),
    };

    /// <summary>
    /// A key for a snapshot's values of these inputs (hex SHA-256 prefix): equal for two snapshots that agree on every
    /// one of them, whatever else differs. Section inputs reuse the section's memoised hash.
    /// </summary>
    public static string Key(WorldSnapshot s, IEnumerable<WorldInput> inputs)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var input in inputs.Distinct().Order())
        {
            h.AppendData(Encoding.UTF8.GetBytes(input.ToString() + "="));
            h.AppendData(Section(s, input));
        }
        return Convert.ToHexString(h.GetHashAndReset(), 0, 16);
    }
}

/// <summary>
/// Results of a rate function cached on the values of its declared inputs (EVENT_WORLD_MODEL §4.3): a snapshot that
/// differs only in properties the function does not read gets the cached result. Thread-safe; unbounded (one entry per
/// distinct input state, which the engine keeps small: inputs change only at events).
/// </summary>
public sealed class RateCache<T>
{
    private readonly ConcurrentDictionary<(string Function, string Inputs), Lazy<T>> _entries = new();
    private long _hits, _misses;

    public long Hits => Interlocked.Read(ref _hits);
    public long Misses => Interlocked.Read(ref _misses);
    public int Count => _entries.Count;

    /// <param name="function">Which rate function and its arguments (skill, options…), as text.</param>
    public T GetOrAdd(WorldSnapshot s, string function, IEnumerable<WorldInput> inputs, Func<T> compute)
    {
        var key = (function, ReferenceEquals(inputs, DeclaredInputs.Player) ? DeclaredInputs.PlayerKey(s) : InputKey(s, inputs));
        if (!_entries.TryGetValue(key, out var lazy))
        {
            var candidate = new Lazy<T>(compute, LazyThreadSafetyMode.ExecutionAndPublication);
            lazy = _entries.GetOrAdd(key, candidate);
            if (ReferenceEquals(lazy, candidate))
            {
                Interlocked.Increment(ref _misses);
                return lazy.Value;
            }
        }
        Interlocked.Increment(ref _hits);
        return lazy.Value;
    }

    public void Clear() => _entries.Clear();

    // A snapshot is immutable: its key for a set of inputs is computed once (a lane asks for many animals or plots of
    // the same snapshot).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WorldSnapshot, ConcurrentDictionary<string, string>> Keys = new();

    private static string InputKey(WorldSnapshot s, IEnumerable<WorldInput> inputs)
    {
        var list = inputs as IReadOnlyCollection<WorldInput> ?? inputs.ToList();
        string set = string.Join(",", list.Distinct().Order());
        return Keys.GetValue(s, _ => new ConcurrentDictionary<string, string>(StringComparer.Ordinal)).GetOrAdd(set, _ => DeclaredInputs.Key(s, list));
    }
}
