// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Runtime.CompilerServices;
using Melvor.Calc.Planning;
using Melvor.Core.Progress;

namespace Melvor.Calc.World;

public sealed partial class GuildProgress
{
    public sealed record FightRule(string Entity, GuildTaskCounter Counter, CombatTarget Target, int Points);

    private readonly Func<string, IEnumerable<FightRule>>? _fights;
    private readonly ConditionalWeakTable<CombatConfig, FightGroup[]> _measured = new();
    private sealed record FightGroup(string Entity, Meter[] Counters)
    {
        internal int Total { get; } = Counters.Sum(m => m.Rule.Points);
    }
    private sealed record Meter(FightRule Rule, double Rate)
    {
        internal string Id => Rule.Counter.TaskId;
        internal bool OnKill => Rule.Target.Measure == "kills";

        internal bool Active(WorldSnapshot w, PlanRow row)
        {
            if (Rule.Target.RequiresSlayer && !WorldSlayer.Qualifies(w, row)) return false;
            // Another meal changes both auto-eat timing and actual healing.
            if (Rule.Target.Measure == "autoEat" && row.FightFood is { } meal && row.Eats?.Food != meal) return false;
            return true;
        }
    }

    // One measurement serves the whole route and its sampled alternatives.
    // Assignment and food choices can change while the combat setup is reused.
    private FightGroup[] Measure(CombatConfig config) => _fights!(config.EnemyId)
        .Select(t => new Meter(t, CombatSchedule.Rate(config, t.Target)))
        .Where(m => m.Rate is > 0 and < double.PositiveInfinity)
        .GroupBy(m => m.Rule.Entity)
        .Select(g => new FightGroup(g.Key, g.ToArray())).ToArray();

    private FightGroup[] Groups(PlanRow row) =>
        _fights is not null && row.FightConfig is { } config
            ? _measured.TryGetValue(config, out var saved) ? saved : _measured.GetValue(config, Measure)
            : [];

    private static bool Selected(WorldGoal goal, string id)
    {
        if (goal is WorldGoal.Combat single) return single.GuildTask?.TaskId == id;
        if (goal is PairedFights pair)
            foreach (var t in pair.Tasks)
                if (t.GuildTask?.TaskId == id) return true;
        return false;
    }

    // Damage and evades can arrive during an attack. Kills and training
    // loot always wait for a death, including across a level or timer.
    internal readonly record struct FightClock(double Phase, LoopOptions Timing, LoopOptions Whole, bool DropOnKill, string? Rolled)
    {
        internal double At(PlanRow row, double hours, bool onKill) =>
            EventLoop.Until(hours, 1, row.ActionsPerHour, onKill ? Whole : Timing, Phase);

        internal double Item(PlanRow row, double hours)
        {
            if (!DropOnKill && !Timing.WholeActions && row.ActionsPerHour > 0) hours += Phase / row.ActionsPerHour;
            return At(row, hours, true);
        }
    }

    internal (double Hours, string Name)? NextFight(WorldSnapshot w, PlanRow row, WorldGoal goal, FightClock clock)
    {
        (double Hours, string Name)? next = null;
        var groups = Groups(row);
        // Between level and assignment events, combine all counters that
        // award points in the same Guild. The loot-only case also works
        // when a row has no measured tasks at all.
        foreach (var (item, rate) in row.Gives)
            if (rate > 0 && item != clock.Rolled && CombatItemRank(w, item) is { } earned)
                Consider(clock.Item(row, earned.Left / rate), earned.Rank);

        List<(double Hours, int Points)>? due = null;
        foreach (var group in groups)
        {
            if (NextRank(w, group.Entity) is not { } rank) continue;
            int need = rank.Need, possible = 0;
            due?.Clear();
            foreach (var (item, rate) in row.Gives)
            {
                if (!(rate > 0) || !_combatItems.TryGetValue(item, out var loot) || loot.Entity != group.Entity) continue;
                double from = w.Statistics.GetValueOrDefault(loot.Statistic!);
                foreach (var (at, points) in loot.Steps)
                {
                    if (at <= from) continue;
                    if (item == clock.Rolled)
                    {
                        // The next completed task may lower the number of
                        // drops needed. Recheck then. Only paid stacks count.
                        need -= points;
                        continue;
                    }
                    (due ??= []).Add((clock.Item(row, (at - from) / rate), points));
                    possible += points;
                }
            }
            if (possible + group.Total < need) continue;
            foreach (var meter in group.Counters)
            {
                var rule = meter.Rule;
                if (Selected(goal, meter.Id) || !meter.Active(w, row)) continue;
                double left = rule.Counter.Max - rule.Counter.Read(w.GuildTasks);
                if (!(left > 1e-9)) continue;
                (due ??= []).Add((clock.At(row, left / meter.Rate, meter.OnKill), rule.Points));
                possible += rule.Points;
            }
            if (possible < need || due is null) continue;
            due.Sort();
            foreach (var (hours, points) in due)
                if ((need -= points) <= 0) { Consider(hours, rank.Name); break; }
        }
        return next;

        void Consider(double at, string name)
        {
            if (next is null || at < next.Value.Hours) next = (at, name);
        }
    }

    internal WorldSnapshot CombatEvents(WorldSnapshot before, WorldSnapshot w, PlanRow row, WorldGoal goal,
        double working, double killHours)
    {
        var groups = Groups(row);
        if (groups.Length == 0) return w;
        var saved = w.GuildTasks;
        foreach (var group in groups)
        {
            if (!w.Guild.ContainsKey(group.Entity)) continue;
            int earned = 0, done = 0;
            foreach (var meter in group.Counters)
            {
                var rule = meter.Rule;
                bool selected = Selected(goal, meter.Id);
                if (selected && goal is PairedFights)
                {
                    // Advance already wrote these counters, including the
                    // comparison where the second task must wait its turn.
                    if (before.GuildTasks[meter.Id].GoalComplete || !saved[meter.Id].GoalComplete) continue;
                }
                else
                {
                    if (!meter.Active(before, row)) continue;
                    // Every link reads the same pre-fight values. A lower
                    // tier's new progress cannot also pay the higher one.
                    double from = rule.Counter.Read(before.GuildTasks);
                    if (from >= rule.Counter.Max) continue;
                    double gain = selected
                        ? row.Skill is null ? (row.FightProgressPerHour ?? 0) * working : 0
                        : meter.Rate * (meter.OnKill ? killHours : working);
                    if (!(gain > 0)) continue;
                    double value = from + gain;
                    bool complete = value + 1e-9 >= rule.Counter.Max;
                    saved = saved.SetItem(meter.Id, new SavedMasteryTask(complete ? rule.Counter.Max : value, complete,
                        saved.GetValueOrDefault(meter.Id)?.TriggerMet == true));
                    if (!complete) continue;
                }
                earned += rule.Points;
                done++;
            }
            w = Award(w, group.Entity, earned, done);
        }
        return saved == w.GuildTasks ? w : w with { GuildTasks = saved };
    }
}
