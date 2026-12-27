// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Concurrent;
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Opening bills at one luck level. Reuse identical hunts in the same search and its supply trials.</summary>
public sealed class HuntingOrders(LuckLevel luck)
{
    private readonly ConcurrentDictionary<HuntSupplies, IReadOnlyList<HuntingStockLine>> _quotes = new();

    internal IReadOnlyList<HuntingStockLine> Quote(HuntSupplies hunt)
    {
        if (_quotes.TryGetValue(hunt, out var saved)) return saved;
        var lines = HuntingStock.Estimate(hunt, luck.Quantile())?.Items ?? [];
        // Cap retained histories on long searches. A miss just recomputes.
        if (_quotes.Count < 8192) _quotes.TryAdd(hunt, lines);
        return lines;
    }
}

/// <summary>Expected time and opening supplies for a run with one method as the animal's journal advances.</summary>
internal sealed class HuntingBatch
{
    internal double Hours { get; private set; }
    private readonly Dictionary<string, (double Spent, double Needed)> _items = new(StringComparer.Ordinal);

    internal double Need(string item) => _items.GetValueOrDefault(item).Needed;

    // Only the opening bill changes. The world still spends the row's
    // average costs and can put the rest toward a later hunt.
    internal string? Refill { get; private set; }

    internal static HuntingBatch? Price(IWorldRates rates, WorldSnapshot w, PlanRow first, double amount,
        Func<PlanRow, double> rate, double budget = double.PositiveInfinity, HuntingOrders? orders = null,
        Func<string, bool>? free = null, Func<string, double, bool>? canSupply = null, bool projectJournal = true)
    {
        if (first.Hunt is null || !(amount > 0) || !double.IsFinite(amount)) return null;
        List<HuntGroup>? groups = orders is not null && first.Trapping is not null ? [] : null;
        var opening = groups is not null ? HuntSupplies.Opening(w, first.Hunt, groups, free) : null;
        var entry = w.Journal.GetValueOrDefault(first.RowId, new JournalEntry(true, default));
        double xp = entry.Xp.Value;
        int level = projectJournal ? MoreProgressReader.JournalLevel(xp) : MoreProgressReader.JournalLevelCap;
        if (opening is null && (first.JournalXpPerCatch <= 0 || level >= MoreProgressReader.JournalLevelCap)) return null;
        var batch = new HuntingBatch();
        var row = first;
        while (true)
        {
            double progress = rate(row);
            if (!(progress > 0) || !(row.ActionsPerHour > 0)) return null;
            double count = Math.Max(1, Math.Ceiling(amount * row.ActionsPerHour / progress - 1e-9));
            if (level < MoreProgressReader.JournalLevelCap && row.JournalXpPerCatch > 0)
            {
                double left = MoreProgressReader.JournalXpFor(level + 1) - xp;
                count = Math.Min(count, Math.Max(1, Math.Ceiling(left / row.JournalXpPerCatch - 1e-9)));
            }
            double hours = count / row.ActionsPerHour;
            batch.Hours += hours;
            if (batch.Hours >= budget) return batch;
            if (groups is not null)
            {
                if (row.Trapping is { } chances && count <= int.MaxValue) groups.Add(new(chances, (int)count));
                else groups = null;
            }
            foreach (var (id, use) in row.Costs)
            {
                var (spent, needed) = batch._items.GetValueOrDefault(id);
                // A trap preserved on a prior catch can be used again.
                batch._items[id] = (spent + hours * use, Math.Max(needed, spent + row.InputBill(id, use, hours)));
            }
            amount -= progress * hours;
            if (amount <= 1e-9 || level >= MoreProgressReader.JournalLevelCap || row.JournalXpPerCatch <= 0) break;
            xp = Math.Max(xp + row.JournalXpPerCatch * count, MoreProgressReader.JournalXpFor(level + 1));
            level = MoreProgressReader.JournalLevel(xp);
            row = rates.JournalRows(w, first.RowId, entry with { Xp = new Flow(xp) }).FirstOrDefault(r =>
                r.RowId == first.RowId && r.Variant == first.Variant && r.Hunt == first.Hunt);
            if (row is null) return null;
        }
        if (groups is not null && opening is not null && orders is not null)
            foreach (var line in orders.Quote(opening))
            {
                var (spent, needed) = batch._items.GetValueOrDefault(line.Item);
                double quantity = Math.Max(needed, line.Ready);
                double missing = quantity - Math.Max(0, w.Stock(line.Item));
                if (missing <= 1e-9 || canSupply?.Invoke(line.Item, missing) == false) continue;
                batch._items[line.Item] = (spent, quantity);
                batch.Refill ??= line.Item;
            }
        return batch;
    }
}
