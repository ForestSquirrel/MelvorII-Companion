// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Concurrent;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A threshold on earned points, including credit from earlier goals and suppliers.</summary>
public sealed record GuildRankGoal(string Entity, string RankId, int Target) : WorldGoal
{
    public int Points(WorldSnapshot w) => (int)w.Guild[Entity].Points.Min;
}

/// <summary>Guild events for ordinary activities, including work done as a supplier.
/// Compiled from the same definitions as the Guild task picker. One instance per search.</summary>
public sealed partial class GuildProgress
{
    public sealed record Rule(string Entity, GuildWork Work, IReadOnlySet<string>? Rows, int Points);

    private readonly GameData _data;
    private readonly GuildRateInputs _inputs;

    /// <summary>A cache key only. Always build the rates from the actual snapshot.</summary>
    public WorldSnapshot ForRates(WorldSnapshot w) => _inputs.ForRates(w);
    private readonly Dictionary<string, Rule[]> _bySkill;
    private readonly ConcurrentDictionary<(string Entity, string Row), Rule[]> _byRow = new();
    private readonly Dictionary<string, IReadOnlyList<GameObject>> _ranks;

    public GuildProgress(GameData data, IEnumerable<Rule> rules, Func<string, IEnumerable<FightRule>>? fights = null)
    {
        _data = data;
        _inputs = new(data);
        _fights = fights;
        var byLane = rules.ToLookup(r => r.Work.Key == "farming");
        var crops = byLane[true];
        _farmLevels = Conditions(crops, GuildMeasure.Level);
        _farmItems = Conditions(crops, GuildMeasure.ItemGained);
        _harvests = crops.Where(r => r.Work.Measure == GuildMeasure.Harvest && r.Work.Counter is not null)
            .ToLookup(r => r.Work.Subject!, StringComparer.Ordinal);
        var groups = byLane[false].ToLookup(r => WorldCombat.IsTraining(r.Work.Key));
        _bySkill = groups[false].Where(r => r.Work.Counter is not null ||
                r.Work.Measure is GuildMeasure.Action or GuildMeasure.ItemGained or GuildMeasure.Level or
                    GuildMeasure.Technique or GuildMeasure.Techniques)
            .GroupBy(r => r.Entity).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        _combatLevels = Conditions(groups[true], GuildMeasure.Level);
        _combatItems = Conditions(groups[true], GuildMeasure.CombatLoot);
        _assignments = Conditions(groups[true], GuildMeasure.Assignments);
        _ranks = _bySkill.Keys.Concat(groups[true].Select(r => r.Entity)).Concat(crops.Select(r => r.Entity))
            .Concat(fights is null ? [] : WorldCombat.Skills.Select(s => s.Entity)).Distinct()
            .ToDictionary(k => k, k => MasteryGuild.OrderedRanks(data, k), StringComparer.Ordinal);
    }

    private Rule[] Rules(string entity, PlanRow row) =>
        _byRow.GetOrAdd((entity, row.RowId), static (key, all) =>
            [.. all[key.Entity].Where(r => r.Rows is null || r.Rows.Contains(key.Row))], _bySkill);

    internal bool Tracks(WorldSnapshot w, string entity) => _bySkill.ContainsKey(entity) && w.Guild.ContainsKey(entity);

    internal (double Hours, RecipeThreshold Event)? NextRecipe(WorldSnapshot w, string entity,
        PlanRow row, IReadOnlyList<PlanRow> choices) =>
        Tracks(w, entity) ? _inputs.NextRecipe(w, entity, row, choices) : null;

    // Estimate all thresholds reachable on this row. Overlapping tasks share
    // the same actions. Reprice after each completion, level or setup change.
    internal List<(double Hours, double Points)> Thresholds(WorldSnapshot w, string entity, PlanRow row)
    {
        var due = new List<(double Hours, double Points)>();
        if (!Tracks(w, entity)) return due;
        foreach (var rule in Rules(entity, row))
        {
            var work = rule.Work;
            if (work.Left(w) <= 0 || work.Rate(row) is not (> 0 and var rate)) continue;
            double hours;
            if (work.Measure == GuildMeasure.Level)
                hours = (ExperienceTable.XpForLevel((int)work.Max) - w.Xp.GetValueOrDefault(entity).Value) / rate;
            else if (work.Measure == GuildMeasure.Technique)
                hours = (MoreProgressReader.TechniqueXpFor((int)work.Max) - w.Techniques.GetValueOrDefault(work.Subject!).Value) / rate;
            else if (work.Measure == GuildMeasure.Techniques)
            {
                // A course may train only a subset. Value the remaining
                // techniques proportionally, without granting partial points.
                if (row.Progress is null) continue;
                foreach (var (id, xp) in work.Units!)
                {
                    double left = xp - w.Techniques.GetValueOrDefault(id).Value;
                    if (left > 0 && row.Progress.GetValueOrDefault(id) is > 0 and var pace)
                        due.Add((left / pace, rule.Points / work.Left(w)));
                }
                continue;
            }
            else hours = work.Left(w) / rate;
            if (hours > 0 && double.IsFinite(hours)) due.Add((hours, rule.Points));
        }
        due.Sort();
        return due;
    }

    private (int Need, string Name)? NextRank(WorldSnapshot w, string entity)
    {
        if (!w.Guild.TryGetValue(entity, out var standing) || !_ranks.TryGetValue(entity, out var ranks)) return null;
        foreach (var rank in ranks)
        {
            int need = MasteryGuild.PointsForRank(_data, rank.Id, standing.TotalPoints) - (int)standing.Points.Min;
            if (need > 0) return (need, rank.DisplayName ?? rank.Id);
        }
        return null;
    }

    // Only interrupt an activity for a new rank. Levels and technique changes
    // have their own events. A sampled drop must actually arrive before it counts.
    internal (double Hours, string Rank)? Next(WorldSnapshot w, string entity, PlanRow row, bool rolled)
    {
        if (!_bySkill.ContainsKey(entity) || NextRank(w, entity) is not { } next) return null;
        int need = next.Need;
        List<(double Hours, int Points)>? due = null;
        int possible = 0;
        foreach (var rule in Rules(entity, row))
        {
            var work = rule.Work;
            if (work.Measure is GuildMeasure.Level or GuildMeasure.Technique or GuildMeasure.Techniques ||
                rolled && work.Measure is (GuildMeasure.ItemGained or GuildMeasure.Value)) continue;
            if (work.Rate(row) is not (> 0 and var rate) || work.Left(w) is not (> 1e-9 and var left)) continue;
            (due ??= []).Add((left / rate, rule.Points));
            possible += rule.Points;
        }
        if (possible < need || due is null) return null;
        due.Sort();
        foreach (var (hours, points) in due)
            if ((need -= points) <= 0) return (hours, next.Name);
        return null;
    }

    internal WorldSnapshot Credit(WorldSnapshot before, WorldSnapshot w, string entity, PlanRow row, double hours, LootRolls.Batch? paid, List<string>? completed = null)
    {
        var saved = w.GuildTasks;
        var stats = w.Statistics.ToBuilder();
        bool unlock = false;
        void Gain(string key, double quantity)
        {
            double from = stats.TryGetValue(key, out double current) ? current : 0;
            double to = from + quantity;
            double whole = Math.Round(to);
            if (Math.Abs(whole - to) < 1e-9) to = whole;
            stats[key] = to;
            unlock |= _inputs.ChangesRates(key, from, to);
        }
        // The game publishes one completion per course, shared across
        // its paths. Only some courses also have an associated Guild task.
        if (entity == Agility.Entity && row.RowId.IndexOf('/') is > 0 and var slash)
            Gain(Agility.Entity + "CourseCompleted" + WorldSnapshot.StatisticKeySeparator + row.RowId[..slash],
                row.ActionsPerHour * hours);
        foreach (var (item, rate) in row.Gives)
        {
            double quantity = paid?.Amount(item, rate * hours) ?? rate * hours;
            if (quantity > 0)
                Gain(entity + "ItemGained" + WorldSnapshot.StatisticKeySeparator + item, quantity);
        }
        var rules = Rules(entity, row);
        foreach (var rule in rules)
        {
            var work = rule.Work;
            if (work.Counter is not { } counter) continue;
            // Read every linked counter before applying any of the gains.
            // One action can qualify for several tasks but never twice for one.
            double current = counter.Read(before.GuildTasks);
            if (current >= counter.Max) continue;
            double gain = work.Measure == GuildMeasure.Value && paid is not null
                ? row.Gives.Sum(item => paid.Amount(item.Key, item.Value * hours) * work.Units!.GetValueOrDefault(item.Key))
                : work.Rate(row) * hours;
            if (!(gain > 0)) continue;
            double value = current + gain;
            bool complete = value + 1e-9 >= counter.Max;
            saved = saved.SetItem(counter.TaskId, new SavedMasteryTask(complete ? counter.Max : value, complete,
                saved.GetValueOrDefault(counter.TaskId)?.TriggerMet == true));
        }
        var updated = stats.ToImmutable();
        if (!unlock) _inputs.SameRates(w.Statistics, updated);
        w = w with { GuildTasks = saved, Statistics = updated };
        // The game awards base points once, on completion. Every compiled
        // rule has one verifiable requirement. Unknown tasks remain unknown.
        int earned = 0, done = 0;
        foreach (var rule in rules)
        {
            var work = rule.Work;
            if (work.Read(w) < work.Max || work.Read(before) >= work.Max) continue;
            completed?.Add(work.Id);
            earned += rule.Points;
            done++;
        }
        return Award(w, entity, earned, done);
    }

    private WorldSnapshot Award(WorldSnapshot w, string entity, int earned, int done)
    {
        if (done == 0) return w;
        var old = w.Guild[entity];
        int low = (int)old.Points.Min + earned, high = (int)old.Points.Max + earned;
        var ranks = _ranks[entity];
        var standing = old with
        {
            Points = new Interval(low, high), TasksDone = old.TasksDone + done,
            RankMin = MasteryGuild.RankFor(ranks, old.TotalPoints, low),
            RankMax = MasteryGuild.RankFor(ranks, old.TotalPoints, high),
        };
        var standings = w.Guild.SetItem(entity, standing);
        _inputs.Points(w.Guild, standings, entity);
        return w with { Guild = standings };
    }

    internal string Name(string rank) => _data.Get("MasteryGuildRank", rank)?.DisplayName ?? rank;
}
