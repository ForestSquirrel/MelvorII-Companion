// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

public sealed partial class SavedSupplies
{
    /// <summary>Suggest online repairs at the game's maintenance warning.</summary>
    public bool RepairPastures { get; init; }
    /// <summary>Source missing food and, if enabled, repair materials for pasture products.</summary>
    public bool GatherUpkeep { get; init; }

    private EnclosureRepair? Quote(RanchingLandSave land) =>
        RepairPastures && land.Purchased && land.Enclosure is not null &&
        land.Animals.Count > 0 && land.Maintenance < .75 ? ranch.Repair(land) : null;

    // Repair one land at a time. A product order should never spend
    // the last log on an enclosure unrelated to that product. For XP,
    // all occupied enclosures with a production timer contribute.
    internal EnclosureRepair? NextRepair(LaneView view, string? item = null)
    {
        if (!RepairPastures || !view.Online || view.World.RanchClock?.Product is not { } tick) return null;
        var paid = Funded(view.World);
        return Repairs(paid, item, tick).FirstOrDefault(r => RanchLane.CanPay(paid, r.Items, r.Currencies));
    }

    private IEnumerable<EnclosureRepair> Repairs(WorldSnapshot paid, string? item, DateTime tick)
    {
        foreach (var (id, land) in _herd.InOrder(paid))
        {
            if (land.Maintenance >= .75 || !land.Animals.Any(a =>
                (item is null || Producer(paid, id, a, item) is not null) &&
                (a.DiesAt is null || a.DiesAt >= tick || land.AutoBuy.Contains(a.Animal)))) continue;
            if (Quote(land) is { } repair) yield return repair;
        }
    }

    /// <summary>Source picker amounts before subtracting available stock and mill output.</summary>
    public (IReadOnlyDictionary<string, double> Feed, IReadOnlyDictionary<string, double> Repairs)
        PastureCosts(WorldSnapshot w, string item)
    {
        Dictionary<string, double> repairs = [];
        if (RepairPastures && w.RanchClock?.Product is { } tick)
            foreach (var order in Repairs(w, item, tick))
                foreach (var (id, count) in order.Items) repairs[id] = repairs.GetValueOrDefault(id) + count;
        return (FeedFor(w, item), repairs);
    }

    // The full requirement through the last relevant animal includes
    // earlier enclosures eating the same food. Later or unrelated meals
    // can still use whatever remains in the bank. Fire pays the real costs.
    private Dictionary<string, double> FeedFor(WorldSnapshot w, string item, double ahead = 0, DateTime? product = null)
    {
        Dictionary<string, double> all = [], needed = [];
        Dictionary<string, double>? expires = null;
        if (w.RanchClock?.Food is not { } meal) return needed;
        // The menu quotes the next feeding. Order supplies only for animals
        // that could still produce after it. Products fire before feeding,
        // and before expiration, even when all three clocks tie.
        long next = product?.Ticks ?? 0;
        if (product is { } tick && tick <= meal)
            next += (1 + (meal.Ticks - next) / TimeSpan.TicksPerHour) * TimeSpan.TicksPerHour;
        // A daily treat can change output, as can an animal changing
        // phase, asking for attention or dying. Combine meals only while
        // the herd and its requirements are stable.
        void Until(DateTime? at)
        {
            if (at is { } stop) ahead = Math.Min(ahead, (stop - meal).TotalHours);
        }
        Until(w.RanchClock.Treat);
        foreach (var (id, land) in _herd.InOrder(w))
        {
            if (land.Enclosure is null) continue;
            foreach (var a in land.Animals)
            {
                if (a.DiesAt < meal && !land.AutoBuy.Contains(a.Animal)) continue;
                if (ranch.Animal(w, id, a.Animal, a.Variant) is not { Eats.Count: > 0 } rate) continue;
                bool selected = (product is null || land.Maintenance > 0 &&
                    (a.DiesAt is null || a.DiesAt.Value.Ticks >= next || land.AutoBuy.Contains(a.Animal))) &&
                    Producer(w, id, a, item) is not null;
                if (selected)
                {
                    if (a.Hunger < 1 || a.Safety < .75 || rate.FoodKeep > 0) ahead = 0;
                    Until(a.GrowsAt);
                    Until(a.DiesAt);
                    Until(a.WantsPetsAt);
                    if (ahead > 0 && w.RanchClock.Maintenance is { } wear)
                    {
                        double ticks = Math.Floor((land.Maintenance - .75) * 100 + 1e-9);
                        ahead = Math.Min(ahead, (wear - meal).TotalHours + ticks * ranch.MaintenanceHours(w));
                    }
                }
                foreach (var (food, cost) in rate.Eats)
                {
                    all[food] = all.GetValueOrDefault(food) + cost;
                    if (selected) needed[food] = all[food];
                    else if (ahead > 0 && a.DiesAt is { } end && !land.AutoBuy.Contains(a.Animal))
                    {
                        // Only an earlier animal eating this same food can
                        // lower the next order when its lifespan runs out.
                        expires ??= [];
                        expires[food] = Math.Min(expires.GetValueOrDefault(food, ahead), (end - meal).TotalHours);
                    }
                }
            }
        }
        if (needed.Count == 0 || ahead <= 0 || ranch.FoodHours(w) is not (> 0 and var interval)) return needed;
        var mill = _mill.Available(w)?.Product;
        foreach (var (food, cost) in needed)
        {
            // Later enclosures would eat a reserve intended for the
            // next feeding. A live mill can change what must be gathered.
            if (all[food] != cost || food == mill) continue;
            // Secure the next meal first. A large order can send the
            // supplier away to make its own equipment or food for hours.
            if (w.Stock(food) + 1e-9 < cost && sources.GetValueOrDefault(food) != Planner.BuySource) continue;
            double hours = Math.Min(ahead, expires?.GetValueOrDefault(food, ahead) ?? ahead);
            needed[food] = cost * Math.Max(1, Math.Ceiling(hours / interval - 1e-9));
        }
        return needed;
    }

    // Count only paid batches that will reach the bank before the meal.
    // The mill wins a tie with Ranching. It never uses bank ingredients.
    private double Incoming(WorldSnapshot w, string food, DateTime meal)
    {
        if (w.GrainMill is not { Due: { } due } mill || due > meal ||
            _mill.Available(w) is not { } recipe || recipe.Product != food || recipe.IntervalTicks <= 0) return 0;
        double batches = 1 + Math.Floor((meal - due).TotalSeconds * 60 / recipe.IntervalTicks + 1e-9);
        return recipe.Quantity * Math.Min(batches, recipe.Batches(mill.Storage));
    }

    private Provision? PastureSupplies(WorldSnapshot w, string item, double need)
    {
        if (w.RanchClock?.Product is not { } tick) return null;
        if (RepairPastures)
        {
            foreach (var repair in Repairs(w, item, tick))
            {
                if (repair.Items.Keys.Any(lists.Banned.Contains) ||
                    repair.Currencies.Any(kv => w.Currencies.GetValueOrDefault(kv.Key).Value + 1e-9 < kv.Value)) continue;
                var costs = repair.Items.Where(kv => !lists.Free.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                if (costs.Any(kv => w.Stock(kv.Key) + 1e-9 < kv.Value))
                    return new(repair.Land, repair.Label, costs, 1, 1);
                // Let the player repair now, then recheck the food and output.
                return null;
            }
        }
        if (w.RanchClock.Food is not { } meal) return null;
        // The last product tick comes before feeding. Don't gather another
        // meal solely to cover time after the requested items arrive.
        var quantity = _herd.Produce(w).Items.GetValueOrDefault(item);
        double ahead = quantity > 0 ? (tick - meal).TotalHours + Math.Ceiling((need - 1e-9) / quantity) - 1 : 0;
        if (quantity > 0 && ahead <= 0) return null;
        Dictionary<string, double> food = [];
        foreach (var (id, cost) in FeedFor(w, item, ahead, tick))
        {
            if (lists.Free.Contains(id) || lists.Banned.Contains(id) || id == item) continue;
            double target = cost - Incoming(w, id, meal);
            if (target > w.Stock(id) + 1e-9) food[id] = target;
        }
        return food.Count == 0 ? null : new(RanchLane.LaneId, "Animal feed", food, 1, 1);
    }

    /// <summary>Absolute goals before this run, including stock already spent or protected.</summary>
    public Stuck? RepairShortfall(WorldSnapshot start, WorldSnapshot end, string item)
    {
        if (!RepairPastures || sources.GetValueOrDefault(item) != Pastures) return null;
        var paid = Funded(end);
        foreach (var (id, land) in _herd.InOrder(paid))
        {
            if (land.Maintenance > 0 || !land.Animals.Any(a => Producer(paid, id, a, item) is not null) ||
                Quote(land) is not { } repair) continue;
            List<string> missing = [];
            Dictionary<string, double> targets = [];
            bool excluded = false;
            foreach (var (key, cost) in repair.Items)
            {
                if (lists.Banned.Contains(key))
                {
                    excluded = true;
                    missing.Add($"{itemName(key)} is excluded");
                    continue;
                }
                double gap = Math.Ceiling(cost - paid.Stock(key) - 1e-9);
                if (gap <= 0) continue;
                missing.Add($"{gap:N0} × {itemName(key)}");
                targets[key] = Math.Ceiling(start.OwnedStock(key)) + gap;
            }
            foreach (var (key, cost) in repair.Currencies)
            {
                double gap = cost - paid.Currencies.GetValueOrDefault(key).Value;
                if (gap > 0) missing.Add($"{gap:N0} {(key == UnitCosts.Gold ? "GP" : itemName(key))}");
            }
            if (missing.Count > 0)
                return new Stuck($"{repair.Label}. Missing supplies · {string.Join(", ", missing)}.")
                    { StockTargets = !excluded && targets.Count > 0 ? targets : null };
        }
        return null;
    }
}
