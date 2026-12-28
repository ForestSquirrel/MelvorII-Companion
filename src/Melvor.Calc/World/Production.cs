// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// A general item goal. Stock includes what is already owned and shrinks on use.
/// A gain goal counts positive receipts from any source, even if later spent.
/// Recipe fixes a particular instant conversion while its ingredients can still
/// come from any permitted supplier.
/// </summary>
public sealed record ProductGoal(string Item, double Quantity, bool Gain = false, string? Recipe = null) : WorldGoal
{
    public const string Inventory = "inventory";
    /// <summary>Combine different immediately affordable recipes for one item.</summary>
    public const string CombinedRecipes = "inventory:combine";
    /// <summary>Prefer keeping these totals when several instant payments are possible.</summary>
    public IReadOnlyDictionary<string, double>? LaterStock { get; init; }
    public const string BankEntity = "MelvorBase:Bank";

    /// <summary>For a Guild trigger the timed part ends when a copy is available. The next save must confirm the equip.</summary>
    public GuildEquipment? Equip { get; init; }

    public double Owned(WorldSnapshot w) => Equip?.Ready(w) == true ? 1 : Math.Max(0, Equip is null ? w.OwnedStock(Item) : w.Stock(Item));

    public double Found(WorldSnapshot w) =>
        w.Statistics.GetValueOrDefault(BankEntity + "ItemFound" + WorldSnapshot.StatisticKeySeparator + Item);

    internal double Current(WorldSnapshot w, double gained) => Gain ? gained : Owned(w);

    internal double Rate(PlanRow row, Func<string, bool>? free = null) =>
        Work?.Rate(row) ?? row.Gives.GetValueOrDefault(Item) - (Gain || free?.Invoke(Item) == true ? 0 : row.Costs.GetValueOrDefault(Item));
}

/// <summary>Compare the time to finish the requested work, including only input shortfalls.</summary>
public sealed class ProductionPolicy(Func<string, bool>? free = null, ProductGoal? product = null, GuildWork? work = null,
    WorldGoal.Technique? technique = null, GuildRankGoal? rank = null, GuildProgress? guild = null) : IActivityPolicy
{
    public PlanRow? Choose(Choice c)
    {
        double Rate(PlanRow row) => row.Unlocked && row.ActionsPerHour > 0
            ? product?.Rate(row, free) ?? technique?.Rate(row) ?? work?.Rate(row) ?? row.ActionsPerHour : 0;
        double Price(PlanRow row, double rate, double fastest, out bool stockingHunt, bool firstAvailable = false, bool oneAction = false, double? durationHours = null)
        {
            double hours = durationHours ?? (oneAction || c.AmountLeft <= 0 ? 1 / row.ActionsPerHour : c.AmountLeft / rate);
            if (c.WholeActions) hours = Math.Ceiling(hours * row.ActionsPerHour - 1e-9) / row.ActionsPerHour;
            var hunt = oneAction ? null : c.HuntOrder?.Invoke(c, row, c.AmountLeft, fastest);
            stockingHunt = hunt?.Refill is not null;
            if (hunt is not null) hours = hunt.Hours;
            if (hours >= fastest) return double.PositiveInfinity;
            double total = hours;
            // Each missing input must fit in the remaining time. A cutoff
            // applies to this row only, even when two rows need the same item.
            double? UnitHours(string id, double quantity) => c.FightShopping?.Covers(row, id) == true ? 0
                : c.BatchUnitHours is { } price
                ? price(id, quantity, (fastest - total) / quantity, firstAvailable)
                : c.Gather?.Invoke(id);
            if (EventLoop.MissingMeal(row, c.World, free) is { } meal)
            {
                total += UnitHours(meal, 1) ?? double.PositiveInfinity;
                if (total >= fastest) return double.PositiveInfinity;
            }
            foreach (var (item, use) in row.Costs)
            {
                if (free?.Invoke(item) == true) continue;
                double duration = product?.Item == item && row.Gives.GetValueOrDefault(item) >= use ? 1 / row.ActionsPerHour : hours;
                double needed = hunt?.Need(item) ?? row.InputBill(item, use, duration);
                double missing = needed - Math.Max(0, c.World.Bank.GetValueOrDefault(item).Value);
                if (missing <= 1e-9) continue;
                if (UnitHours(item, missing) is not { } price) return double.PositiveInfinity;
                total += missing * price;
                if (total >= fastest) return double.PositiveInfinity;
            }
            return total;
        }

        if (rank is not null)
        {
            PlanRow? pick = null;
            double unitCost = double.PositiveInfinity;
            double need = rank.Target - rank.Points(c.World);
            foreach (var row in c.Rows)
            {
                if (!row.Unlocked || row.ActionsPerHour <= 0) continue;
                double points = 0;
                foreach (var (hours, credit) in guild!.Thresholds(c.World, rank.Entity, row))
                {
                    points = Math.Min(need, points + credit);
                    if (points > 0 && hours < unitCost * points)
                    {
                        double cost = Price(row, 1, unitCost * points, out _, durationHours: hours);
                        if (cost < unitCost * points)
                        {
                            pick = row;
                            unitCost = cost / points;
                            if (ReferenceEquals(c.Supplying, row)) return row;
                        }
                    }
                    if (points >= need) break;
                }
            }
            return pick;
        }

        // Finish a supply chain before repricing other activities. Switching
        // on interim stock can consume the same ingredients over and over.
        if (c.Supplying is { } held && Rate(held) is var speed and > 0 &&
            double.IsFinite(Price(held, speed, double.PositiveInfinity, out _, firstAvailable: true))) return held;
        PlanRow? best = null, partial = null;
        double fastest = double.PositiveInfinity, partialRate = 0;
        // A paid hunt can cross many journal levels. Its remaining time
        // bounds the other methods before their supply trees are priced.
        // Keep the original row order for ties, including the current row.
        PlanRow? incumbent = null;
        double incumbentHours = double.PositiveInfinity;
        if (c.HuntOrder is not null && c.Rows.Count > 1 && c.Current is { } current &&
            c.ContinuesHunt(current) && Rate(current) is var pace and > 0 && c.Rows.Any(r => ReferenceEquals(r, current)))
        {
            incumbentHours = Price(current, pace, double.PositiveInfinity, out _);
            if (double.IsFinite(incumbentHours))
            {
                incumbent = current;
                fastest = Math.BitIncrement(incumbentHours);
            }
        }
        foreach (var row in c.Rows)
        {
            double rate = Rate(row);
            if (!(rate > 0)) continue;
            bool stockingHunt = false;
            double total = ReferenceEquals(row, incumbent) ? incumbentHours : Price(row, rate, fastest, out stockingHunt);
            if (total < fastest) { best = row; fastest = total; }
            // The chosen food can run out before the last kill. When no full
            // route is priced, allow another meal after a funded first fight.
            // Likewise a hunt may be playable even if the extra stock for
            // misses cannot be supplied. Prefer a fully covered method.
            else if (best is null && rate > partialRate && (RunnablePolicy.CanRun(row, c.World, free, c.WholeActions)
                || c.WholeActions && (row.Eats is not null || stockingHunt) && double.IsFinite(Price(row, rate, fastest, out _, oneAction: true))))
            {
                partial = row;
                partialRate = rate;
            }
        }
        // Several limited stacks may cover the goal together.
        return best ?? partial;
    }
}
