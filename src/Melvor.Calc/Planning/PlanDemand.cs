// SPDX-License-Identifier: MIT
namespace Melvor.Calc.Planning;

/// <summary>One goal's share of an item: needed (spent by its steps, plus what an item target asks for), taken from the
/// bank, made by its steps, and missing (bought / on the shopping list).</summary>
public sealed record PlanDemandShare(double Need, double Bank, double Make, double Buy);

/// <summary>An item across the plan's goals (goal key → its share), in order of first appearance.</summary>
public sealed record PlanDemandLine(string ItemId, IReadOnlyDictionary<string, PlanDemandShare> PerGoal)
{
    public double Need => PerGoal.Values.Sum(s => s.Need);
}

/// <summary>One goal's part of a shared step: hours, actions, kills and how many of the step's main item it makes.</summary>
public sealed record PlanSharedShare(double Hours, double Actions, double Kills, double Quantity);

/// <summary>
/// Steps of different goals that do the same thing (same calculator rows and variant, same enemy and loadout, same
/// training spot), merged: the key, a title, what it is about, and each goal's part.
/// </summary>
public sealed record PlanSharedStep(string Key, string Title, string? ItemId, string? Skill, string? RowId, string? Enemy, string? CombatSpot,
    IReadOnlyDictionary<string, PlanSharedShare> PerGoal)
{
    public double Hours => PerGoal.Values.Sum(s => s.Hours);
}

/// <summary>
/// Intersections of a computed plan across its goals: the demand table (item → each goal's need, bank, make, buy) and
/// the steps two or more goals share. A "goal" here is a key the caller gives per step goal id (the UI's goal tab:
/// a Mastery task's targets are one goal).
/// </summary>
public static class PlanDemand
{
    /// <summary>
    /// The demand table. Need: what each goal's steps spend, plus an item target's quantity (its root step). Bank and Buy
    /// are counted where the item is spent (an item step's own bank / missing line repeats what its consumer took), except
    /// at a target's root. Make: everything its steps produce. Lines with no need, make or buy are left out.
    /// </summary>
    public static IReadOnlyList<PlanDemandLine> Demand(IReadOnlyList<PlanStep> steps, Func<string, string> goalKey)
    {
        var order = new List<string>();
        var table = new Dictionary<string, Dictionary<string, double[]>>(StringComparer.Ordinal);
        double[] Cell(string item, string goal)
        {
            if (!table.TryGetValue(item, out var row))
            {
                table[item] = row = new Dictionary<string, double[]>(StringComparer.Ordinal);
                order.Add(item);
            }
            if (!row.TryGetValue(goal, out var cell)) row[goal] = cell = new double[4];
            return cell;
        }
        void Walk(PlanStep s, string goal, bool root)
        {
            foreach (var c in s.Children) Walk(c, goal, false);
            if (root && s.ItemId is { } target && s.Quantity > 0) Cell(target, goal)[0] += s.Quantity;
            foreach (var (id, q) in s.Consumed) Cell(id, goal)[0] += q;
            foreach (var (id, q) in s.FromBank) if (root || id != s.ItemId) Cell(id, goal)[1] += q;
            foreach (var (id, q) in s.Produced) Cell(id, goal)[2] += q;
            foreach (var (id, q) in s.Missing) if (root || id != s.ItemId) Cell(id, goal)[3] += q;
        }
        foreach (var s in steps) Walk(s, goalKey(s.GoalId), true);
        return order
            .Select(id => new PlanDemandLine(id, table[id]
                .Where(kv => kv.Value.Any(v => v > 1e-9))
                .ToDictionary(kv => kv.Key, kv => new PlanDemandShare(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3]), StringComparer.Ordinal)))
            .Where(l => l.PerGoal.Count > 0)
            .ToList();
    }

    /// <summary>What a step does itself, as a key for merging: its calculator rows (and variant), its enemy and loadout,
    /// or its training spot; null for steps that only group their children.</summary>
    public static string? StepKey(PlanStep s)
    {
        if (s.Segments.Count > 0)
            return "row:" + string.Join("+", s.Segments.Select(g => $"{g.Skill}/{g.RowId}{(g.Variant is null ? "" : "#" + g.Variant)}").Distinct().Order(StringComparer.Ordinal));
        if (s.Enemy is not null) return $"enemy:{s.Enemy}|{s.FightLoadout ?? "current"}";
        if (s.CombatSpot is not null) return "train:" + s.CombatSpot;
        return null;
    }

    /// <summary>Steps (at any depth) that two or more goals have, merged, in order of first appearance.</summary>
    public static IReadOnlyList<PlanSharedStep> Shared(IReadOnlyList<PlanStep> steps, Func<string, string> goalKey)
    {
        var order = new List<string>();
        var first = new Dictionary<string, PlanStep>(StringComparer.Ordinal);
        var parts = new Dictionary<string, Dictionary<string, double[]>>(StringComparer.Ordinal);
        void Walk(PlanStep s, string goal)
        {
            foreach (var c in s.Children) Walk(c, goal);
            if (StepKey(s) is not { } key) return;
            if (!parts.TryGetValue(key, out var byGoal))
            {
                parts[key] = byGoal = new Dictionary<string, double[]>(StringComparer.Ordinal);
                first[key] = s;
                order.Add(key);
            }
            if (!byGoal.TryGetValue(goal, out var p)) byGoal[goal] = p = new double[4];
            p[0] += s.Hours;
            p[1] += s.Segments.Sum(g => g.Actions);
            p[2] += s.Kills;
            p[3] += s.ItemId is { } item ? s.Produced.GetValueOrDefault(item) : s.Segments.Sum(g => g.Actions);
        }
        foreach (var s in steps) Walk(s, goalKey(s.GoalId));
        return order
            .Where(k => parts[k].Count >= 2)
            .Select(k =>
            {
                var s = first[k];
                string title = s.Segments.Count > 0 ? string.Join(" / ", s.Segments.Select(g => g.Name).Distinct()) : s.Title;
                var seg = s.Segments.FirstOrDefault();
                return new PlanSharedStep(k, title, s.ItemId, seg?.Skill, seg?.RowId, s.Enemy, s.CombatSpot,
                    parts[k].ToDictionary(kv => kv.Key, kv => new PlanSharedShare(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3]), StringComparer.Ordinal));
            })
            .ToList();
    }
}
