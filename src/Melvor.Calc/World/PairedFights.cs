// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Progress;

namespace Melvor.Calc.World;

/// <summary>
/// Two combat goals on one timeline. The search can choose any eligible loadout, including one
/// optimized for the intersection. Each damage, kill or evade rate is tested against both goals.
/// </summary>
public sealed record PairedFights : WorldGoal
{
    public IReadOnlyList<Combat> Tasks { get; private init; }
    public IReadOnlyList<CombatTarget> Searches { get; }
    private bool Separate { get; init; }
    private bool Ordered { get; init; }

    public PairedFights(Combat first, Combat second)
    {
        if (first.GuildTask is { } a && a.TaskId != first.Target.GoalId ||
            second.GuildTask is { } b && b.TaskId != second.Target.GoalId ||
            first.Target.GoalId == second.Target.GoalId)
            throw new ArgumentException("Each combat goal needs a distinct counter ID.");
        Tasks = [first, second];
        var searches = Tasks.Where(t => t.Target.Need > 0).Select(t => t.Target).ToList();
        if (searches.Count == 2)
        {
            foreach (var target in Joint(searches[0], searches[1]))
                if (!searches.Any(t => t.Style == target.Style && t.Stance == target.Stance && t.MinHit == target.MinHit &&
                    t.Measure == target.Measure && t.Dungeon == target.Dungeon &&
                    t.RequiresSlayer == target.RequiresSlayer && t.MinPrayerCost == target.MinPrayerCost
                    && t.Enemies.SetEquals(target.Enemies)))
                    searches.Add(target);
        }
        Searches = searches;
    }

    // The host supplies the style implied by each stance before constructing the pair.
    private static bool Compatible(CombatTarget a, CombatTarget b) =>
        a.Dungeon?.Id == b.Dungeon?.Id &&
        (a.Style is null || b.Style is null || a.Style == b.Style) &&
        (a.Stance is null || b.Stance is null || a.Stance == b.Stance);

    /// <summary>Possible shared fights before testing the player's gear, damage and supplies.</summary>
    public static int CommonEnemies(CombatTarget a, CombatTarget b) =>
        Compatible(a, b) ? b.Enemies.Count(a.Enemies.Contains) : 0;

    /// <summary>
    /// A bank-only retry can discard the weapon and potion along with a scarce utility item.
    /// Keep the original inputs we can make. If a replacement introduces another short supply,
    /// compare making it with leaving it out too. The event loop still pays for every input.
    /// </summary>
    public static IEnumerable<PlanCombatSource> SupplyChoices(PlanCombatSource primary, IReadOnlyDictionary<string, double> stock,
        Func<string, bool> hasSource, Func<IReadOnlySet<string>, PlanCombatSource?> without)
    {
        var original = Short(primary);
        if (original.Count < 2) yield break;
        var exclude = original.Where(id => !hasSource(id)).ToHashSet(StringComparer.Ordinal);
        if (exclude.Count == 0 || exclude.Count == original.Count) yield break;
        for (int round = 0; round < 3; round++)
        {
            if (without(exclude) is not { KillsPerHour: > 0 } candidate) yield break;
            if (candidate.Costs.Keys.Any(exclude.Contains)) yield break;
            var more = Short(candidate);
            if (more.All(hasSource)) yield return candidate;
            more.ExceptWith(original);
            if (more.Count == 0) yield break;
            exclude.UnionWith(more);
        }

        // Use the same one-hour stock test as the bank-only loadout search.
        HashSet<string> Short(PlanCombatSource f) => f.Costs.Where(kv => kv.Value > stock.GetValueOrDefault(kv.Key))
            .Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<CombatTarget> Joint(CombatTarget a, CombatTarget b)
    {
        if (!Compatible(a, b)) yield break;
        var enemies = a.Enemies.Intersect(b.Enemies, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (enemies.Count == 0) yield break;
        // The intersection can have a different best evade, damage or hit loadout. Keep
        // both objectives, even when their style, stance and set of enemies coincide.
        foreach (var t in new[] { a, b })
            yield return new CombatTarget("joint", 1, t.Measure, enemies, a.Style ?? b.Style, a.Stance ?? b.Stance, t.MinHit)
                { Dungeon = t.Dungeon, RequiresSlayer = a.RequiresSlayer || b.RequiresSlayer, MinPrayerCost = Math.Max(a.MinPrayerCost, b.MinPrayerCost) };
    }

    // Both comparisons can pick any of the same loadouts, including one found for a different threshold.
    internal PairedFights InOrder(bool reverse, bool separate) => this with
    {
        Tasks = reverse ? [Tasks[1], Tasks[0]] : Tasks,
        Ordered = true,
        Separate = separate,
    };

    public bool Trackable => Tasks.All(t => t.GuildTask is not null || WorldCombat.Counter(t.Target) is not null);

    internal PairedFights Remaining(Func<Combat, double> done) => this with
    {
        Tasks = [.. Tasks.Select(t => t.Remaining(done(t)))],
    };

    // Inheritance is applied once on load. During play the game advances each active goal by
    // events. Reading one tier after writing another would pass the same kill through twice.
    internal WorldSnapshot Begin(WorldSnapshot save)
    {
        var counters = save.GuildTasks;
        foreach (var t in Tasks)
        {
            if (t.GuildTask is not { } guild) continue;
            var id = t.Target.GoalId;
            double done = guild.Read(save.GuildTasks);
            counters = counters.SetItem(id, new SavedMasteryTask(done, done >= t.Total, counters.GetValueOrDefault(id)?.TriggerMet ?? false));
        }
        // Manual targets are remaining amounts for this run. They never write the game's lifetime statistics.
        return save with { GuildTasks = counters, CombatProgress = WorldSnapshot.Empty<double>() };
    }

    public static double Left(WorldSnapshot w, Combat t) => Math.Max(0, t.Total - (t.GuildTask is null
        ? w.CombatProgress.GetValueOrDefault(t.Target.GoalId)
        : w.GuildTasks.GetValueOrDefault(t.Target.GoalId)?.Progress ?? 0));

    internal bool Reached(WorldSnapshot w) => Tasks.All(t => Left(w, t) <= 1e-9);

    /// <summary>Active counters' hourly rates in their own units. A supplier never earns goal credit.</summary>
    internal IEnumerable<(Combat Task, double Left, double Rate)> Rates(WorldSnapshot w, PlanRow row)
    {
        if (row.Skill is not null || row.FightConfig is not { } config) yield break;
        foreach (var t in Tasks)
        {
            double left = Left(w, t);
            if (left <= 1e-9) continue;
            double rate = t.Target.RequiresSlayer && !WorldSlayer.Qualifies(w, row) ? 0 : CombatSchedule.Rate(config, t.Target);
            if (rate is > 0 and < double.PositiveInfinity) yield return (t, left, rate);
            if (Separate) yield break;
        }
    }

    internal IReadOnlyList<PlanRow> Fights(IWorldRates rates, WorldSnapshot w)
    {
        var rows = new List<PlanRow>();
        var seen = new HashSet<(string, string)>();
        var focus = Ordered ? Tasks.FirstOrDefault(t => Left(w, t) > 1e-9) : null;
        foreach (var search in Searches)
        {
            foreach (var row in WorldSlayer.TaskRows(rates, w, search))
            {
                if (row.FightConfig is not { } c) continue;
                // The same enemy can have multiple stances and both normal and bank-supplied loadouts.
                string variant = $"{c.Key}|{c.Style}|{c.Stance}|{c.MinHit}|{row.Variant}";
                if (!seen.Add((row.RowId, variant))) continue;
                // Only the choice of activity uses the normalized score. Never add unlike units to a counter.
                double score = focus is null ? Rates(w, row).Sum(r => r.Rate / Math.Max(1, r.Task.Target.Need))
                    : focus.Target.RequiresSlayer && !WorldSlayer.Qualifies(w, row) ? 0 : CombatSchedule.Rate(c, focus.Target);
                rows.Add(row with { Variant = variant, FightProgressPerHour = score, Unlocked = row.Unlocked && score is > 0 and < double.PositiveInfinity });
            }
        }
        return rows;
    }

    internal (WorldSnapshot World, IReadOnlyDictionary<string, double> Advances) Advance(WorldSnapshot w, PlanRow row, double hours)
    {
        var advances = new Dictionary<string, double>(StringComparer.Ordinal);
        var counters = w.GuildTasks;
        var manual = w.CombatProgress;
        foreach (var (task, left, rate) in Rates(w, row))
        {
            string id = task.Target.GoalId;
            double amount = Math.Min(left, rate * hours);
            if (left - amount <= 1e-9) amount = left;
            if (amount <= 0) continue;
            advances[id] = amount;
            if (task.GuildTask is null)
            {
                manual = manual.SetItem(id, amount == left ? task.Total : manual.GetValueOrDefault(id) + amount);
                continue;
            }
            var old = counters[id];
            counters = counters.SetItem(id, old with
            {
                Progress = amount == left ? task.Total : old.Progress + amount,
                GoalComplete = amount == left,
            });
        }
        return (w with { GuildTasks = counters, CombatProgress = manual }, advances);
    }
}
