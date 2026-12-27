using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Expected time and opening supplies for a run with one method as the animal's journal advances.</summary>
internal sealed class HuntingBatch
{
    internal double Hours { get; private set; }
    private readonly Dictionary<string, (double Spent, double Needed)> _items = new(StringComparer.Ordinal);

    internal double Need(string item) => _items.GetValueOrDefault(item).Needed;

    internal static HuntingBatch? Price(IWorldRates rates, WorldSnapshot w, PlanRow first, double amount,
        Func<PlanRow, double> rate, double budget = double.PositiveInfinity)
    {
        if (first.JournalXpPerCatch <= 0 || first.Hunt is null || !(amount > 0) || !double.IsFinite(amount)) return null;
        var entry = w.Journal.GetValueOrDefault(first.RowId, new JournalEntry(true, default));
        double xp = entry.Xp.Value;
        int level = MoreProgressReader.JournalLevel(xp);
        if (level >= MoreProgressReader.JournalLevelCap) return null;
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
            foreach (var (id, use) in row.Costs)
            {
                var (spent, needed) = batch._items.GetValueOrDefault(id);
                // A trap preserved on a prior catch can be used again.
                batch._items[id] = (spent + hours * use, Math.Max(needed, spent + row.InputBill(id, use, hours)));
            }
            amount -= progress * hours;
            if (amount <= 1e-9 || level >= MoreProgressReader.JournalLevelCap || row.JournalXpPerCatch <= 0) return batch;
            xp = Math.Max(xp + row.JournalXpPerCatch * count, MoreProgressReader.JournalXpFor(level + 1));
            level = MoreProgressReader.JournalLevel(xp);
            var next = w with { Journal = w.Journal.SetItem(first.RowId, entry with { Xp = new Flow(xp) }) };
            row = rates.Rows(next, WorldSims.Hunting).FirstOrDefault(r =>
                r.RowId == first.RowId && r.Variant == first.Variant && r.Hunt == first.Hunt);
            if (row is null) return null;
        }
    }
}
