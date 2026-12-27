// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>A proposed stock target and the one-based goals that would otherwise gather it.</summary>
public sealed record SharedOrder(string Item, int Target, IReadOnlyList<int> Goals);

/// <summary>
/// Measure repeated supply work in one ordered example. This proposes a different
/// order for the search to try. It never credits a theoretical time saving.
/// </summary>
public sealed class SharedSupplies(WorldSnapshot start, IReadOnlySet<string> targets)
{
    private sealed class Ingredient
    {
        public List<int> Goals { get; } = [];
        public SortedSet<string> Inputs { get; } = new(StringComparer.Ordinal);
        public double Made;
        public double Needed;
    }

    private readonly Dictionary<string, Ingredient> _items = new(StringComparer.Ordinal);

    /// <summary>Call once for each goal allowed to spend the shared stock.</summary>
    public void Observe(int number, string key, WorldGoal goal, WorldRun run)
    {
        void Made(string item, IReadOnlyDictionary<string, double> gives, IReadOnlyDictionary<string, double> costs)
        {
            if (item == PrayerRules.Points || targets.Contains(item)) return;
            double amount = gives.GetValueOrDefault(item) - costs.GetValueOrDefault(item);
            if (!(amount > 1e-9)) return;
            if (!_items.TryGetValue(item, out var entry)) _items[item] = entry = new();
            if (entry.Goals.Count == 0 || entry.Goals[^1] != number) entry.Goals.Add(number);
            entry.Made += amount;
            foreach (var (id, count) in costs)
                if (id != item && count > 0) entry.Inputs.Add(id);
        }

        foreach (var step in run.Stretches)
        {
            if (step.SupplyItem is not { } item || step.ForUpgrade is not null) continue;
            // A selected action may also be supplying another selected
            // action. Moving it before the goal would lose its credit.
            if (goal is WorldGoal.Actions { RowIds: { } rows } && step.Skill == key && rows.Contains(step.RowId!)) continue;
            Made(item, step.Gives, step.Costs);
        }
        foreach (var e in run.Events)
            if (e.Event is Converted { Id: not Planner.BuySource, Gives: { } gives, Costs: { } costs } c)
                Made(c.Item, gives, costs);

        // A whole batch can leave extras. Keep the largest shortfall so
        // far, allowing later goals to spend those extras before rounding.
        foreach (var (item, entry) in _items)
            entry.Needed = Math.Max(entry.Needed, entry.Made - Math.Max(0, run.End.Stock(item)));
    }

    /// <summary>Ingredients first. Existing copies, including protected stock, still count toward a Have goal.</summary>
    public IReadOnlyList<SharedOrder> Orders()
    {
        var orders = new List<SharedOrder>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string item)
        {
            if (!_items.TryGetValue(item, out var entry) || !seen.Add(item)) return;
            foreach (var id in entry.Inputs) Visit(id);
            if (entry.Goals.Count < 2 || entry.Needed <= 1e-9) return;
            // The original actions might yield 7.7 copies for a cost of
            // 7.5. Asking for eight forces an extra action. Aim for the
            // seven whole copies those actions cover and let the full
            // rerun pay for any shortfall, just like a fresh save.
            double owned = start.OwnedStock(item);
            double target = Math.Min(Math.Ceiling(owned + entry.Needed - 1e-8),
                Math.Floor(owned + entry.Made + 1e-8));
            if (target <= owned) return;
            if (target > 0 && target <= int.MaxValue) orders.Add(new(item, (int)target, entry.Goals.ToArray()));
        }
        foreach (string item in _items.Keys) Visit(item);
        return orders;
    }

    /// <summary>Try gathering the raw ingredients together but crafting only when needed.</summary>
    public IReadOnlyList<SharedOrder> RawIngredients(IReadOnlyList<SharedOrder> orders) =>
        [.. orders.Where(o => !_items[o.Item].Inputs.Any(_items.ContainsKey))];
}
