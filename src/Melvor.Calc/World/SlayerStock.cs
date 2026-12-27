// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// A time-only shortcut for long samples. The fastest row is a lower bound. If starting stock can pay for
/// every such row without using a single drop, the bound is attained. Otherwise replay the ordinary loop.
/// The displayed route always goes through the full loop, including supplies, loot, food and levels.
/// </summary>
internal sealed class SlayerStock(WorldSnapshot start, IWorldRates rates, SlayerGoal goal, LoopOptions options)
{
    private readonly Dictionary<string, PlanRow?> _fastest = new(StringComparer.Ordinal);
    private readonly HashSet<string> _missing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double?> _prices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _food = rates.Foods().Where(f => f.Hp > 0 && double.IsFinite(f.Hp))
        .DistinctBy(f => f.ItemId).ToDictionary(f => f.ItemId, f => f.Hp, StringComparer.Ordinal);
    private readonly Func<string, bool> _free = options.IsFree ?? (_ => false);

    // Lower bound on gathering time for a missing input. Assume unlimited raw materials for production
    // and no restrictions or currency costs on recipes. A chest that cannot itself be made is no source.
    private double? Price(string item) => Price(item, 0);

    private double? Price(string item, int depth)
    {
        if (_prices.TryGetValue(item, out var known)) return known;
        _missing.Add(item);
        _prices[item] = 0; // Optimistic at cycles or the recipe depth limit.
        if (depth > 3) return 0;
        double best = double.PositiveInfinity;
        foreach (var key in options.Suppliers)
        {
            if (WorldCombat.Entity(key) is not null) return 0;
            foreach (var r in rates.Rows(start, key))
                if (r.Unlocked && r.Gives.GetValueOrDefault(item) - r.Costs.GetValueOrDefault(item) is var rate and > 0 &&
                    rates.AllowsSource(item, key, r))
                    best = Math.Min(best, 1 / rate);
        }
        foreach (var recipe in rates.SelectedRecipes(item, start))
        {
            if (!(recipe.Gives.GetValueOrDefault(item) is var yield and > 0)) continue;
            double hours = 0;
            foreach (var (id, count) in recipe.Costs)
            {
                if (id == item || count <= 0 || _free(id) || start.Bank.GetValueOrDefault(id).Value >= count) continue;
                hours += count * (Price(id, depth + 1) ?? double.PositiveInfinity);
            }
            best = Math.Min(best, hours / yield);
        }
        return _prices[item] = double.IsFinite(best) ? best : null;
    }

    private PlanRow? Fastest(SlayerTask task)
    {
        if (_fastest.TryGetValue(task.EnemyId!, out var cached)) return cached;
        var state = start with { SlayerTasks = start.SlayerTasks.SetItem(goal.Master, task) };
        var rows = goal.Fights(rates, state);
        foreach (var row in rows)
            foreach (var (id, rate) in row.Costs)
                if (rate > 0 && !_free(id) && start.Bank.GetValueOrDefault(id).Value <= 1e-9) _missing.Add(id);
        var choice = new Choice(state, 0, goal.Key, rows, null, [], false);
        var best = new RunnablePolicy(_free).Choose(choice with { Gather = options.HasSuppliers ? Price : null, FightShopping = options.FightShopping });
        return _fastest[task.EnemyId!] = best;
    }

    public double? Hours(SlayerDraws draws, CancellationToken cancel)
    {
        if (options.Away.Count > 0 || options.Lanes.Count > 0 || double.IsFinite(options.HorizonHours) ||
            options.WholeActions || start.CombatProgress.Count > 0 || !start.SlayerTasks.TryGetValue(goal.Master, out var task))
            return null;

        var stock = new Dictionary<string, double>(StringComparer.Ordinal);
        var drops = new HashSet<string>(StringComparer.Ordinal);
        // Keep one of each food in reserve. The normal chooser can start a new stack only at one full item.
        double food = _food.Any(p => _free(p.Key)) ? double.PositiveInfinity
            : _food.Sum(p => Math.Max(0, start.Bank.GetValueOrDefault(p.Key).Value - 1) * p.Value);
        double xp = SlayerGoal.Experience(start), coins = SlayerGoal.Balance(start), completed = goal.Completed(start);
        double total = 0;
        // Allow for HP level-ups in the loop's event guard. No other events are needed if the proof succeeds.
        for (int ordinal = 0; ordinal < options.MaxEvents - ExperienceTable.SkillCap; ordinal++)
        {
            cancel.ThrowIfCancellationRequested();
            if (task?.EnemyId is null) return double.PositiveInfinity;
            var row = Fastest(task);
            // A drop could now remove a gathering penalty or fund a previously inaccessible recipe.
            if (row is null) return null;
            foreach (var (id, rate) in row.Gives)
                if (rate > 0) drops.Add(id);
            if (_missing.Overlaps(drops)) return null;
            // In this shortcut all inputs come from starting stock. Direct GP cannot change
            // the target or pay for a refill. The full example still credits every kill.
            if (row.Slayer is not [var reward] || reward.Master != goal.Master || reward.DoubleChance is not (0 or 1)
                || row.Progress is { Count: > 0 } || row.Earns?.Keys.Any(k => k != UnitCosts.Gold) == true) return null;
            int points = reward.DoubleChance == 1 ? 2 : 1;
            int kills = (task.Length - task.Progress + points - 1) / points;
            if (goal.Measure != SlayerMeasure.Tasks)
            {
                double gap = goal.Target - (goal.Measure == SlayerMeasure.Coins ? coins : xp);
                double perKill = points * (goal.Measure == SlayerMeasure.Coins ? reward.Coins : reward.Xp);
                kills = WorldSlayer.UntilTarget(kills, gap, perKill);
            }

            double hours = kills / row.ActionsPerHour;
            foreach (var (id, rate) in row.Costs)
            {
                if (rate <= 0 || _free(id)) continue;
                // Food can also appear as a regular cost. Let the full loop handle competing uses.
                if (_food.ContainsKey(id)) return null;
                if (!stock.TryGetValue(id, out double have)) have = start.Bank.GetValueOrDefault(id).Value;
                if (have - hours * rate <= 1e-8) return null;
                stock[id] = have - hours * rate;
            }
            if (row.Eats is { PerHour: > 0 } eat && (food -= hours * eat.PerHour) <= 1e-8) return null;

            total += hours;
            xp += reward.Xp * points * kills;
            coins += reward.Coins * points * kills;
            if ((goal.Measure switch
            {
                SlayerMeasure.Tasks => completed + ordinal + 1,
                SlayerMeasure.Coins => coins,
                _ => xp,
            }) >= goal.Target - 1e-9) return total;

            int level = ExperienceTable.SkillLevel(xp);
            task = draws.Draw(task, row.FightArea, reward.LengthModifier, level, ordinal, goal.Master).Next;
        }
        return null;
    }
}
