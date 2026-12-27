using Melvor.Calc.World;

namespace Melvor.Host;

/// <summary>The example route's wallet. Replacement time is a comparison, never a delay in the plan.</summary>
public sealed record WorldGoldDto(double Start, double Earned, double Spent, double End, string? Method, double? GpPerHour)
{
    public double? ReplacementHours => Spent > 0 && GpPerHour > 0 ? Spent / GpPerHour : null;

    internal static WorldGoldDto? Combine(IEnumerable<WorldPartDto> parts)
    {
        var bills = parts.Select(p => p.Gold).OfType<WorldGoldDto>().ToList();
        return bills.Count == 0 ? null : bills[0] with
        {
            Earned = bills.Sum(b => b.Earned), Spent = bills.Sum(b => b.Spent), End = bills[^1].End,
        };
    }
}

/// <summary>One accounting rate at the starting save. All goals and alternatives share it.
/// No search can fill a short wallet by looking up its value in hours.</summary>
internal sealed class WorldPrices(MoneyView money, WorldSnapshot start)
{
    private GoldComparison? _book;

    private GoldComparison Book(CancellationToken cancel)
    {
        var cached = Volatile.Read(ref _book);
        if (cached is not null) return cached;
        var current = money.Compare(start, cancel);
        Volatile.Write(ref _book, current);
        return current;
    }

    public double? Hours(string id, CancellationToken cancel) =>
        Book(cancel).UnitHours.TryGetValue(id, out var hours) ? hours : null;

    public WorldGoldDto? Report(WorldRun run, CancellationToken cancel) => Report(GoldFlow.Of(run), cancel);

    public WorldGoldDto? Report(GoldFlow bill, CancellationToken cancel)
    {
        if (bill.Spent <= 0 && bill.Earned <= 0 && Volatile.Read(ref _book) is null) return null;
        var best = Book(cancel).Best;
        return new(bill.Start, bill.Earned, bill.Spent, bill.End, best?.Row.Name, best?.NetPerHour);
    }
}
