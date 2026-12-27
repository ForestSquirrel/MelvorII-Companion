// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

public sealed partial class GuildProgress
{
    // One kill can train several skills, add Prayer loot and finish an assignment.
    // These are conditions on absolute values, independent of the selected goal.
    private sealed record Milestones(string Entity, string? Statistic, (double At, int Points)[] Steps);
    private readonly Dictionary<string, Milestones> _combatLevels, _combatItems, _assignments;

    private static Dictionary<string, Milestones> Conditions(IEnumerable<Rule> rules, GuildMeasure measure) =>
        rules.Where(r => r.Work.Measure == measure && r.Work.Subject is not null)
            .GroupBy(r => r.Work.Subject!).ToDictionary(g => g.Key, g =>
                new Milestones(g.First().Entity, g.First().Work.Statistic,
                    [.. g.OrderBy(r => r.Work.Max).Select(r =>
                        (measure == GuildMeasure.Level ? ExperienceTable.XpForLevel((int)r.Work.Max) : r.Work.Max, r.Points))]),
                StringComparer.Ordinal);

    private WorldSnapshot Crossed(WorldSnapshot w, Milestones group, double from, double to)
    {
        if (to <= from || to < group.Steps[0].At || from >= group.Steps[^1].At || !w.Guild.ContainsKey(group.Entity))
            return w;
        int points = 0, count = 0;
        foreach (var (at, value) in group.Steps)
            if (from < at && at <= to) { points += value; count++; }
        return Award(w, group.Entity, points, count);
    }

    internal WorldSnapshot CombatLevels(WorldSnapshot before, WorldSnapshot w)
    {
        if (before.Xp == w.Xp) return w;
        foreach (var (skill, group) in _combatLevels)
            w = Crossed(w, group, before.Xp.GetValueOrDefault(skill).Value, w.Xp.GetValueOrDefault(skill).Value);
        return w;
    }

    internal WorldSnapshot Assignment(WorldSnapshot before, WorldSnapshot w, string master) =>
        _assignments.TryGetValue(master, out var group)
            ? Crossed(w, group, before.Statistics.GetValueOrDefault(group.Statistic!), w.Statistics.GetValueOrDefault(group.Statistic!))
            : w;

    internal WorldSnapshot CombatItems(WorldSnapshot w, PlanRow row, double lootHours, LootRolls.Batch? paid)
    {
        if (_combatItems.Count == 0) return w;
        foreach (var (item, rate) in row.Gives)
        {
            if (!_combatItems.TryGetValue(item, out var group) || !w.Guild.ContainsKey(group.Entity)) continue;
            // The combat ItemGained statistic counts the full stack before spending or burial.
            double gain = paid?.Amount(item, rate * lootHours) ?? rate * lootHours;
            if (!(gain > 0)) continue;
            w = ItemGained(w, group, gain);
        }
        return w;
    }

    private WorldSnapshot ItemGained(WorldSnapshot w, Milestones group, double gain)
    {
        var key = group.Statistic!;
        double from = w.Statistics.GetValueOrDefault(key);
        double to = from + gain;
        if (Math.Abs(to - Math.Round(to)) < 1e-9) to = Math.Round(to);
        var stats = w.Statistics.SetItem(key, to);
        if (!_inputs.ChangesRates(key, from, to)) _inputs.SameRates(w.Statistics, stats);
        return Crossed(w with { Statistics = stats }, group, from, to);
    }

    // A kill goal can span several secondary levels without stopping.
    // A level task can combine with loot and combat events to earn a rank.
    internal int? NextCombatLevel(WorldSnapshot w, string skill, PlanRow? row = null)
    {
        if (!_combatLevels.TryGetValue(skill, out var group)) return null;
        double xp = w.Xp.GetValueOrDefault(skill).Value;
        if (xp >= group.Steps[^1].At || NextRank(w, group.Entity) is not { } rank) return null;
        int need = rank.Need;
        if (row is not null)
        {
            foreach (var fight in Groups(row))
                if (fight.Entity == group.Entity)
                    foreach (var m in fight.Counters)
                        if (m.Active(w, row) && m.Rule.Counter.Read(w.GuildTasks) < m.Rule.Counter.Max)
                            need -= m.Rule.Points;
            foreach (var (item, rate) in row.Gives)
                if (rate > 0 && _combatItems.TryGetValue(item, out var loot) && loot.Entity == group.Entity)
                {
                    double owned = w.Statistics.GetValueOrDefault(loot.Statistic!);
                    foreach (var (at, points) in loot.Steps)
                        if (at > owned) need -= points;
                }
        }
        foreach (var (at, points) in group.Steps)
            if (at > xp && (need -= points) <= 0) return ExperienceTable.SkillLevel(at);
        return null;
    }

    // Between level and assignment events, stop at the item that earns a rank.
    internal (double Left, string Rank)? CombatItemRank(WorldSnapshot w, string item)
    {
        if (!_combatItems.TryGetValue(item, out var group)) return null;
        double current = w.Statistics.GetValueOrDefault(group.Statistic!);
        if (current >= group.Steps[^1].At || NextRank(w, group.Entity) is not { } rank) return null;
        int need = rank.Need;
        foreach (var (at, points) in group.Steps)
            if (at > current && (need -= points) <= 0) return (at - current, rank.Name);
        return null;
    }
}
