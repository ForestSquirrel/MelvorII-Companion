// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc.World;

/// <summary>Cost of the ingredients consumed in one hour of the final activity, starting with no supplies.</summary>
public readonly record struct SupplyCost(double Hours, double Gold)
{
    internal SupplyCost Plus(SupplyCost cost, double count) => new(Hours + cost.Hours * count, Gold + cost.Gold * count);
    internal double Value(double rate) => Hours * rate + Gold;
}

/// <summary>Only the final activity earns revenue. Its supplies are made or bought, never also sold.</summary>
public sealed record GoldEstimate(PlanRow Row, double Raw, double Sales, SupplyCost? Supplies)
{
    public string? Missing { get; init; }
    public double? NetPerHour => Supplies is { } cost ? (Raw + Sales - cost.Gold) / (1 + cost.Hours) : null;
}

public sealed record GoldComparison(IReadOnlyList<GoldEstimate> Rows, GoldEstimate? Best,
    IReadOnlyDictionary<string, double> UnitHours)
{
    public CurrencyHours? Price => Best?.NetPerHour is > 0 and var gp
        ? CurrencyHours.Gold(gp, $"{Best.Row.Name} ({gp:N0} GP/h including supplies)") : null;
}

/// <summary>Actual GP on the example route, including the income that can mask a purchase in a net balance.</summary>
public readonly record struct GoldFlow(double Start, double Earned, double Spent, double End)
{
    public static GoldFlow Of(WorldRun run)
    {
        double before = run.Start.Currencies.GetValueOrDefault(UnitCosts.Gold).Value;
        double after = run.End.Currencies.GetValueOrDefault(UnitCosts.Gold).Value;
        double paid = run.Events.Sum(e => e.Event switch
        {
            Converted c => c.GoldSpent,
            DetourEnds upgrade => upgrade.GoldSpent,
            _ => e.Supply?.Currencies.GetValueOrDefault(UnitCosts.Gold) ?? 0,
        });
        return new(before, Math.Max(0, after - before + paid), paid, after);
    }
}

/// <summary>GP selling prices and repeatable earning rates at one snapshot. No bank or wallet is changed.</summary>
public static class WorldGold
{
    // ItemSaleComponentStats.GetPricePerItem truncates before the stack size is applied.
    public static long SellGp(GameData data, string itemId, ModifierSet? mods = null)
    {
        if (data.Get("Item", itemId) is not { } item ||
            !item.Json.TryGetProperty("SellsFor", out var sale) || sale.ValueKind != JsonValueKind.Object ||
            ActionCtx.Str(sale, "Currency") != UnitCosts.Gold) return 0;
        double amount = ActionCtx.Num(sale, "Quantity");
        if (mods is null) return Math.Max(0, (long)amount);
        var context = new HashSet<string>(StringComparer.Ordinal)
        {
            ModifierSet.ComponentKey("MelvorBase:Bank", "ItemSales"), $"Item={itemId}", $"Currency={UnitCosts.Gold}",
        };
        double Stat(string name) => mods.QueryTotal("MelvorBase:ItemSale", name, context);
        return Math.Max(0, (long)(amount * (1 + Stat("PercentPricePerItem")) + Stat("FlatPricePerItem")));
    }

    private sealed record Source(IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs,
        SupplyCost Own);

    /// <summary>
    /// At a trial GP/h, choose each input by work × GP/h + shop fees. Reprice at the winner's actual net GP/h
    /// until stable. Start with the smallest possible cash bill. A gross-rate trial could pick a quick but
    /// loss-making purchase and miss a slower profitable route. Keep work and fees separate throughout.
    /// </summary>
    public static GoldComparison Compare(IEnumerable<PlanRow> rows, Func<string, long> sell,
        Func<string, IReadOnlyList<PlanRecipe>> recipes, CancellationToken cancel = default, IEnumerable<string>? priceItems = null)
    {
        var methods = new List<GoldEstimate>();
        var sources = new List<Source>();
        var needs = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        void Add(Source source)
        {
            sources.Add(source);
            foreach (var (id, quantity) in source.Costs)
                if (quantity > 0 && id != UnitCosts.Gold && needs.Add(id)) queue.Enqueue(id);
        }

        foreach (var row in rows)
        {
            if (!row.Unlocked) continue;
            double raw = row.Earns?.GetValueOrDefault(UnitCosts.Gold) ?? 0;
            double sales = row.Gives.Where(x => x.Value > 0).Sum(x => x.Value * sell(x.Key));
            if (raw + sales > 0 && double.IsFinite(raw + sales)) methods.Add(new(row, raw, sales, null));
            // An unsellable product such as a Sightings Log can be essential to another activity.
            var outputs = row.Gives;
            if (row.Earns?.GetValueOrDefault(PrayerRules.Points) is > 0 and var points)
                outputs = new Dictionary<string, double>(outputs, StringComparer.Ordinal) { [PrayerRules.Points] = points };
            Add(new(outputs, row.Costs, new(1, 0)));
        }

        // A plan may also spend an ingredient none of the income methods need.
        if (priceItems is not null)
            foreach (var id in priceItems)
                if (id != UnitCosts.Gold && needs.Add(id)) queue.Enqueue(id);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (queue.TryDequeue(out var id))
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var r in recipes(id))
            {
                if (!r.Available || r.MaxUses is not null || !seen.Add(r.Key) ||
                    r.Kind is not (PlanRecipe.Shop or PlanRecipe.Open or PlanRecipe.Upgrade or PlanRecipe.Bury) ||
                    r.Currencies.Any(c => c.Key != UnitCosts.Gold && c.Value > 0)) continue;
                Add(new(r.Gives, r.Costs, new(0, r.Currencies.GetValueOrDefault(UnitCosts.Gold))));
            }
        }

        double trial = 0;
        var units = new Dictionary<string, double>(StringComparer.Ordinal);
        GoldEstimate? best = null;
        for (int pass = 0; pass < 32; pass++)
        {
            var prices = Price(sources, needs, trial, cancel);
            best = null;
            for (int i = 0; i < methods.Count; i++)
            {
                var m = methods[i];
                var cost = Cost(m.Row.Costs, prices);
                m = methods[i] = m with
                {
                    Supplies = cost,
                    Missing = cost is null ? m.Row.Costs.FirstOrDefault(c =>
                        c.Value > 0 && c.Key != UnitCosts.Gold && !prices.ContainsKey(c.Key)).Key : null,
                };
                if (m.NetPerHour > (best?.NetPerHour ?? 0)) best = m;
            }
            if (best?.NetPerHour is not { } rate) break;
            if (Math.Abs(rate - trial) <= 1e-10 * rate || pass == 31)
            {
                units[UnitCosts.Gold] = 1 / rate;
                foreach (var (item, path) in prices) units[item] = path.Cost.Hours + path.Cost.Gold / rate;
                break;
            }
            trial = rate;
        }
        return new(methods, best, units);
    }

    // Only expand already funded inputs. An unseeded cycle cannot start. Even with a second
    // producer, a chain must never go round a loop to keep making its own unit price cheaper.
    private sealed record Path(SupplyCost Cost, Source Source, HashSet<string> Inputs);

    private static Dictionary<string, Path> Price(List<Source> sources, HashSet<string> needs, double trial, CancellationToken cancel)
    {
        var prices = new Dictionary<string, Path>(StringComparer.Ordinal);
        for (int depth = 0; depth <= needs.Count; depth++)
        {
            cancel.ThrowIfCancellationRequested();
            bool changed = false;
            foreach (var s in sources)
            {
                if (Cost(s.Costs, prices) is not { } inputs) continue;
                var total = s.Own.Plus(inputs, 1);
                HashSet<string>? path = null;
                foreach (var (item, qty) in s.Gives)
                {
                    if (!(qty > 0) || !needs.Contains(item)) continue;
                    var unit = new SupplyCost(total.Hours / qty, total.Gold / qty);
                    if (!double.IsFinite(unit.Value(trial)) ||
                        prices.TryGetValue(item, out var old) && (old.Cost.Value(trial), old.Cost.Hours)
                            .CompareTo((unit.Value(trial), unit.Hours)) <= 0) continue;
                    if (path is null)
                    {
                        path = new(StringComparer.Ordinal);
                        foreach (var (id, amount) in s.Costs)
                            if (amount > 0 && id != UnitCosts.Gold && path.Add(id)) path.UnionWith(prices[id].Inputs);
                    }
                    if (path.Contains(item)) continue;
                    prices[item] = new(unit, s, path);
                    changed = true;
                }
            }
            if (!changed) break;
        }
        return prices;
    }

    private static SupplyCost? Cost(IReadOnlyDictionary<string, double> costs, Dictionary<string, Path> prices)
    {
        SupplyCost total = default;
        Dictionary<Source, double>? batches = null;
        foreach (var (id, qty) in costs)
        {
            if (qty <= 0) continue;
            if (!double.IsFinite(qty)) return null;
            if (id == UnitCosts.Gold) total = total with { Gold = total.Gold + qty };
            else if (!prices.TryGetValue(id, out var path)) return null;
            else if (costs.Count > 1 && path.Source.Gives.Count > 1)
            {
                // A single fishing spot or chest can supply two ingredients. Count only
                // the extra batches after crediting what this very same source yields.
                batches ??= new(ReferenceEqualityComparer.Instance);
                double per = path.Source.Gives[id], used = batches.GetValueOrDefault(path.Source);
                if (qty / per <= used) continue;
                total = total.Plus(path.Cost, qty - used * per);
                batches[path.Source] = qty / per;
            }
            else total = total.Plus(path.Cost, qty);
        }
        return double.IsFinite(total.Hours + total.Gold) ? total : null;
    }
}
