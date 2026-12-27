// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// Replacement work for supplies already in the bank. This only ranks
/// instant payments. It never adds gathering time to the player's clock.
/// </summary>
public readonly record struct RecipeCost(double UnpricedShare, double Hours, double StockShare) : IComparable<RecipeCost>
{
    public int CompareTo(RecipeCost other) =>
        (UnpricedShare, Hours, StockShare).CompareTo((other.UnpricedShare, other.Hours, other.StockShare));

    internal RecipeCost Plus(RecipeCost other, double count) =>
        new(UnpricedShare + count * other.UnpricedShare, Hours + count * other.Hours, StockShare + count * other.StockShare);

    public static RecipeCost Total(WorldRun run, IReadOnlyDictionary<string, double?>? prices, Func<string, bool>? free)
    {
        RecipeCost total = default;
        foreach (var e in run.Events)
            if (e.Event is Converted { Costs: { } items, Currencies: { } currencies })
            {
                var price = Of(items, currencies, run.Start, prices, free, 1);
                total = total.Plus(price, 1);
            }
        return total;
    }

    internal static RecipeCost Of(IReadOnlyDictionary<string, double> items, IReadOnlyDictionary<string, double> currencies,
        WorldSnapshot w, IReadOnlyDictionary<string, double?>? prices,
        Func<string, bool>? free, double uses)
    {
        double unknown = 0, hours = 0, stock = 0;
        foreach (var (id, q) in items)
            if (q > 0 && free?.Invoke(id) != true) Add(id, q, w.Stock(id));
        foreach (var (id, q) in currencies)
            if (q > 0) Add(id, q, w.Currencies.GetValueOrDefault(id).Value);
        return new(unknown * uses, hours * uses, stock * uses);

        void Add(string id, double quantity, double held)
        {
            // An ingredient without a known way to replace it is scarce.
            // Compare the share of spendable stock when no rate is known.
            double share = quantity / Math.Max(held, quantity);
            stock += share;
            if (prices?.GetValueOrDefault(id) is { } unit && unit > 0 && double.IsFinite(unit))
                hours += unit * quantity;
            else unknown += share;
        }
    }
}

/// <summary>A whole number of affordable conversions at this snapshot.</summary>
internal readonly record struct ReadyRecipe(PlanRecipe Recipe, double Uses)
{
    public double Yield(string item) => Uses * Recipe.Gives[item];

    // Independent payments can all be made. A shared stack or wallet
    // must cover the combined bill before we promise the whole output.
    public static double Coverage(ReadyRecipe[] choices, string item, WorldSnapshot w, Func<string, bool> free) =>
        Coverage(choices, item, w, free, out _);

    private static double Coverage(ReadyRecipe[] choices, string item, WorldSnapshot w, Func<string, bool> free, out bool overlap)
    {
        overlap = false;
        if (choices.Length == 0) return 0;
        if (choices.Length == 1) return choices[0].Yield(item);
        double total = 0, largest = 0;
        var bill = new Dictionary<string, double>(StringComparer.Ordinal);
        bool sharedShortfall = false;
        foreach (var option in choices)
        {
            double output = option.Yield(item);
            total += output;
            largest = Math.Max(largest, output);
            foreach (var (id, cost) in option.Recipe.Costs)
                if (cost > 0 && !free(id)) Add(id, cost * option.Uses, w.Stock(id));
            foreach (var (id, cost) in option.Recipe.Currencies)
                if (cost > 0) Add(id, cost * option.Uses, w.Currencies.GetValueOrDefault(id).Value);
        }
        overlap = sharedShortfall;
        return sharedShortfall ? largest : total;

        void Add(string id, double amount, double held)
        {
            double sum = bill.GetValueOrDefault(id) + amount;
            bill[id] = sum;
            if (sum > held + 1e-9) sharedShortfall = true;
        }
    }

    public static ReadyRecipe Choose(ReadyRecipe[] choices, string item, double shortage, WorldSnapshot w,
        IReadOnlyDictionary<string, double?>? prices, Func<string, bool> free, PlanRow? consumer, double hours,
        IReadOnlyDictionary<string, double>? later)
    {
        if (choices.Length == 1) return choices[0].Limit(item, shortage);
        ReadyRecipe best = default;
        (bool Conflict, RecipeCost Cost, double Excess) rank = default;
        var offers = new List<Offer>(choices.Length);
        foreach (var option in choices)
        {
            var paid = option.Limit(item, shortage);
            double available = paid.Uses;
            if (consumer is not null || later is not null)
                foreach (var (id, cost) in paid.Recipe.Costs)
                {
                    if (cost <= 0 || free(id) || id == item) continue;
                    // Spending a sibling ingredient can strand an otherwise
                    // fully funded batch. Keep enough for the consumer.
                    double needed = consumer?.InputBill(id, hours) ?? 0;
                    double reserved = (later?.GetValueOrDefault(id) ?? 0) - w.ReservedBank.GetValueOrDefault(id);
                    double spare = w.Stock(id) - Math.Max(needed, reserved);
                    available = Math.Min(available, Math.Floor(Math.Max(0, spare) / cost + 1e-10));
                }
            if (available > 0) paid = paid with { Uses = available };
            double amount = paid.Yield(item);
            // Compare whole packs per useful unit, including a partial
            // payment when the purchase limit or current stock binds.
            var price = RecipeCost.Of(paid.Recipe.Costs, paid.Recipe.Currencies, w, prices, free, 1);
            if (available >= 1) offers.Add(new(paid, paid.Recipe.Gives[item], price));
            var costPerItem = default(RecipeCost).Plus(price, paid.Uses / Math.Min(shortage, amount));
            var candidate = (available < 1, costPerItem, Math.Max(0, amount - shortage));
            if (best.Uses == 0 || candidate.CompareTo(rank) < 0 ||
                candidate == rank && string.CompareOrdinal(paid.Recipe.Key, best.Recipe.Key) < 0)
                (best, rank) = (paid, candidate);
        }
        if (offers.Count < 2) return best;
        double covered = Coverage([.. offers.Select(o => o.Payment)], item, w, free, out bool overlap);
        if (overlap || covered < shortage - 1e-9) return best;
        return FirstPayment(offers, shortage) is { Uses: > 0 } payment ? payment : best;
    }

    private readonly record struct Offer(ReadyRecipe Payment, double Output, RecipeCost Cost)
    {
        public RecipeCost UnitCost => default(RecipeCost).Plus(Cost, 1 / Output);
    }

    // Compare mixtures of independent whole packs. Start with the cheapest
    // per unit, then replace its last pack(s) with smaller ones. Fractional
    // payment at the remaining rates bounds how much that could save.
    // Keep only the first order. The next decision uses the actual stock.
    private static ReadyRecipe FirstPayment(List<Offer> offers, double shortage)
    {
        offers.Sort(static (a, b) =>
        {
            int order = a.UnitCost.CompareTo(b.UnitCost);
            return order != 0 ? order : string.CompareOrdinal(a.Payment.Recipe.Key, b.Payment.Recipe.Key);
        });
        ReadyRecipe best = default;
        RecipeCost price = default;
        int remaining = 512;
        Visit(0, shortage, default, default);
        return best;

        void Visit(int index, double left, RecipeCost spent, ReadyRecipe first)
        {
            var o = offers[index];
            double count = Math.Min(o.Payment.Uses, Math.Ceiling(left / o.Output - 1e-10));
            for (; count >= 0 && remaining-- > 0; count--)
            {
                double gap = left - count * o.Output;
                var cost = spent.Plus(o.Cost, count);
                var start = first.Uses > 0 ? first : o.Payment with { Uses = count };
                if (gap <= 1e-9)
                {
                    if (best.Uses == 0 || cost.CompareTo(price) < 0) (best, price) = (start, cost);
                    continue;
                }
                if (index + 1 == offers.Count) break;
                double need = gap;
                var bound = cost;
                for (int i = index + 1; i < offers.Count && need > 1e-9; i++)
                {
                    var next = offers[i];
                    double n = Math.Min(next.Payment.Uses, need / next.Output);
                    need -= n * next.Output;
                    bound = bound.Plus(next.Cost, n);
                }
                if (need > 1e-9 || best.Uses > 0 && bound.CompareTo(price) >= 0) break;
                Visit(index + 1, gap, cost, start);
            }
        }
    }

    private ReadyRecipe Limit(string item, double shortage) =>
        this with { Uses = Math.Min(Uses, Math.Max(1, Math.Ceiling(shortage / Recipe.Gives[item] - 1e-10))) };
}
