// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Concurrent;
using System.Globalization;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// An activity's stochastic outcomes beyond its expected flows (EVENT_WORLD_MODEL §4.3, odds): the mean quantity of one
/// drop of each item (so a drop's arrival rate is its expected items per hour ÷ this) and deaths per hour. Measured from a
/// tick simulator for one loadout over <see cref="Hours"/> simulated hours (0: nothing measured).
/// </summary>
/// <remarks>
/// <see cref="DeathTime"/>: when deaths come from damage wearing health down (Thieving without enough food), the time from
/// full health to a death is close to fixed, not exponential (Phase 5 gate): it is then the measured time's mean and
/// variance, and a death is forked once per offline gap on that distribution. Null: deaths are rare and memoryless (a
/// competing rate, <see cref="DeathsPerHour"/>).
/// </remarks>
public sealed record ActivityOdds(IReadOnlyDictionary<string, double> MeanQuantity, double DeathsPerHour, double Hours = 0, int Deaths = 0,
    TimeDist? DeathTime = null)
{
    public static readonly ActivityOdds None = new(new Dictionary<string, double>(), 0);
    /// <summary>For a combat loot goal or supply fight, the requested item's exact table per kill.</summary>
    public CombatDrop? Loot { get; init; }

    /// <summary>The chance of a death within <paramref name="hours"/> of starting at full health.</summary>
    public double DiedBy(double hours) =>
        DeathTime is { } d ? d.Cdf(hours) : DeathsPerHour > 0 ? -double.ExpM1(-DeathsPerHour * Math.Max(0, hours)) : 0;

    /// <summary>Items one drop gives on average (1 when never seen).</summary>
    public double Quantity(string item) => MeanQuantity.TryGetValue(item, out var q) && q > 0 ? q : 1;

    /// <summary>Drop arrivals per hour of <paramref name="item"/> given its expected items per hour.</summary>
    public double DropRate(string item, double itemsPerHour) => itemsPerHour > 0 ? itemsPerHour / Quantity(item) : 0;
}

/// <summary>The odds of a running activity (a calculator row of a skill) in a snapshot.</summary>
public interface IWorldOdds
{
    ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row);

    /// <summary>Whole stacks per completed skilling action when the exact table is available.</summary>
    Func<PlanRow, StackDistribution?>? StacksFor(string skillKey, string item) => null;
}

/// <summary>No odds beyond the flows: every drop is one item, nobody dies.</summary>
public sealed class NoOdds : IWorldOdds
{
    public static readonly NoOdds Instance = new();
    public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) => ActivityOdds.None;
}

/// <summary>
/// Odds from the tick simulators (Thieving, Hunting; others: <see cref="ActivityOdds.None"/>), run once per loadout and
/// cached: seeded runs of <paramref name="hours"/> ÷ <paramref name="runs"/> simulated hours each with unlimited supplies,
/// until <paramref name="hours"/> are simulated or <paramref name="deaths"/> deaths seen (a run ends early on a death, and a
/// new one starts from full health). Deaths per hour is deaths over hours at risk (the exponential's estimate); when at
/// least 90% of at least 20 runs ended in a death, the death time's mean and variance are kept too (<see cref="ActivityOdds.DeathTime"/>).
/// The mean quantity of a drop is items gained over drops seen. The cache key is what the simulator reads from the snapshot for the
/// row: levels, food, toolbelt and overrides, Hunting method, journal entry and the row's rates.
/// </summary>
public sealed class SimOdds(GameData data, double hours = 400, int runs = 4, int seed = 1, int deaths = 400) : IWorldOdds
{
    private readonly ConcurrentDictionary<string, ActivityOdds> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Enemy, string? Item, CombatChances Chances), ActivityOdds> _combat = new();
    private readonly ConcurrentDictionary<(string Enemy, string Item, double Double, double Bury), CombatDrop?> _drops = new();

    public int Measured { get; private set; }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ThievingStats,
        ConcurrentDictionary<string, StackDistribution?>> _theft = new();

    public Func<PlanRow, StackDistribution?>? StacksFor(string skillKey, string item) =>
        skillKey == WorldSims.Thieving ? row =>
        {
            if (row.Thieving is not { } stats || data.Get("ThievingRecipe", row.RowId) is not { } recipe) return null;
            return _theft.GetValue(stats, static _ => new(StringComparer.Ordinal))
                .GetOrAdd(item, id => ThievingDrop.For(recipe, stats, id));
        } : null;

    public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row)
    {
        if (row.EnemyId is { } enemy && row.Chances is { } chances)
            return _combat.GetOrAdd((enemy, WorldCombat.DropOf(skillKey), chances), k =>
            {
                // A change in mortality or kill speed does not reroll a pending stack.
                var drop = k.Item is null || !k.Chances.DropsLoot ? null :
                    _drops.GetOrAdd((k.Enemy, k.Item, k.Chances.ItemDouble, k.Chances.BuryDouble),
                        d => CombatDrop.For(data, d.Enemy, d.Item, k.Chances));
                var means = new Dictionary<string, double>(StringComparer.Ordinal);
                if (drop is not null) means[drop.Item] = drop.Mean / drop.Chance;
                var life = k.Chances.Life?.Value;
                return new ActivityOdds(means, k.Chances.DeathsPerHour, (life?.Count * life?.Mean) ?? 0, life?.Count ?? 0,
                    life is { } t ? new TimeDist(t.Mean, t.Variance) : null) { Loot = drop };
            });
        if (WorldSims.EntityOf(skillKey) is not { } entity) return ActivityOdds.None;
        string key = Key(world, skillKey, entity, row);
        return _cache.GetOrAdd(key, _ => Measure(world, skillKey, row));
    }

    private static string Key(WorldSnapshot world, string skillKey, string entity, PlanRow row)
    {
        int Lv(string e) => ExperienceTable.SkillLevel(world.Xp.TryGetValue(e, out var f) ? f.Value : 0);
        string belt = world.Toolbelts.TryGetValue(entity, out var b) ? string.Join(",", b.Select(kv => kv.Key + "=" + kv.Value.Item)) : "";
        string changes = row.SimToolbelt is null ? "" : string.Join(",", row.SimToolbelt
            .OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value));
        string journal = skillKey == WorldSims.Hunting && world.Journal.TryGetValue(row.RowId, out var entry)
            ? entry.Discovered + "/" + entry.Xp.Value.ToString("R", CultureInfo.InvariantCulture) : "";
        return string.Join("|", skillKey, row.RowId, row.Variant, row.Hunt?.Trap, row.Hunt?.Trapless, row.Hunt?.Bait, journal,
            Lv(entity), Lv("MelvorBase:Hitpoints"), world.Food.GetValueOrDefault(entity), belt, changes,
            row.XpPerHour.ToString("R", CultureInfo.InvariantCulture), row.ActionsPerHour.ToString("R", CultureInfo.InvariantCulture));
    }

    private ActivityOdds Measure(WorldSnapshot world, string skillKey, PlanRow row)
    {
        Measured++;
        double atRisk = 0;
        int died = 0;
        var gained = new Dictionary<string, double>(StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var deathTimes = new List<double>();
        int started = 0;
        var loadout = new SimLoadout(row.RowId, Toolbelt: row.SimToolbelt, Trap: row.Hunt?.Trap, Trapless: row.Hunt?.Trapless == true,
            Bait: row.Hunt?.Bait is not null, Unlimited: true);
        for (int i = 0; atRisk < hours * (1 - 1e-9) && died < deaths && i < 100_000; i++)
        {
            var build = WorldSims.Build(data, world, skillKey, loadout,
                new SimStop(StopKind.Hours, Math.Min(hours / runs, hours - atRisk)), seed + i);
            if (build is null) return ActivityOdds.None;
            var r = build.Sim.Run();
            started++;
            atRisk += r.Hours;
            int d = r.Occurrences.GetValueOrDefault("death");
            died += d;
            if (d > 0) deathTimes.Add(r.Hours);
            var drops = build.Sim is HuntingSim hunting ? hunting.Stacks : r.Occurrences;
            foreach (var (id, n) in drops)
                if (id != "death" && r.Gained.TryGetValue(id, out var q))
                {
                    gained[id] = gained.GetValueOrDefault(id) + q;
                    seen[id] = seen.GetValueOrDefault(id) + n;
                }
        }
        var mean = seen.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => gained[kv.Key] / kv.Value, StringComparer.Ordinal);
        TimeDist? deathTime = null;
        if (deathTimes.Count >= 20 && deathTimes.Count >= 0.9 * started)
        {
            double m = deathTimes.Average();
            deathTime = new TimeDist(m, deathTimes.Sum(x => (x - m) * (x - m)) / (deathTimes.Count - 1));
        }
        return new ActivityOdds(mean, atRisk > 0 ? died / atRisk : 0, atRisk, died, deathTime);
    }
}
