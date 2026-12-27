// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>One group of catches with the same chances. The miss counter resets at every catch.</summary>
internal readonly record struct HuntGroup(TrapChances Chances, int Count);

/// <summary>Usable stock at the start of the hunt and the rate changes inside the displayed step.</summary>
internal sealed record HuntSupplies(string? Trap, long Traps, string? Bait, long Baits, IReadOnlyList<HuntGroup> Groups)
{
    public bool Equals(HuntSupplies? other) => other is not null &&
        Trap == other.Trap && Bait == other.Bait && Traps == other.Traps && Baits == other.Baits && Groups.SequenceEqual(other.Groups);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Trap); hash.Add(Traps);
        hash.Add(Bait); hash.Add(Baits);
        foreach (var group in Groups) hash.Add(group);
        return hash.ToHashCode();
    }

    internal static HuntSupplies? Opening(WorldSnapshot world, PlanRow row, double actions, Func<string, bool> free)
    {
        if (row.Hunt is not { } method || row.Trapping is not { } odds ||
            !double.IsFinite(actions) || actions <= 0.5 || actions > int.MaxValue ||
            Math.Abs(actions - Math.Round(actions)) > 1e-8) return null;
        return Opening(world, method, [new(odds, (int)Math.Round(actions))], free);
    }

    internal static HuntSupplies? Opening(WorldSnapshot world, HuntingMethod method, IReadOnlyList<HuntGroup> groups,
        Func<string, bool>? free)
    {
        string? Paid(string? id) => id is null || free?.Invoke(id) == true ? null : id;
        long Have(string? id) => id is null ? 0 : Math.Max(0, (long)Math.Floor(world.Stock(id) + 1e-8));
        string? trap = Paid(method.Trap), bait = Paid(method.Bait);
        return trap is null && bait is null ? null : new(trap, Have(trap), bait, Have(bait), groups);
    }

    internal static HuntSupplies? Merge(WorldStretch first, WorldStretch next)
    {
        if (first.Actions == 0) return next.HuntSupplies;
        if (next.Actions == 0) return first.HuntSupplies;
        if (first.HuntSupplies is not { } a || next.HuntSupplies is not { } b ||
            a.Trap != b.Trap || a.Bait != b.Bait) return null;
        return a with { Groups = [.. a.Groups, .. b.Groups] };
    }
}

public sealed record HuntingStockLine(string Item, long Available, long Ready);

/// <summary>Chance both paid supplies last for a whole number of catches with one method.</summary>
public sealed record HuntingStock(int Catches, double Chance, double Covered, double Prepared, IReadOnlyList<HuntingStockLine> Items)
{
    public static HuntingStock? Measure(WorldStretch step, LuckLevel luck, CancellationToken cancel) =>
        step.HuntSupplies is { } hunt ? Estimate(hunt, luck.Quantile(), cancel) : null;

    internal static HuntingStock? Estimate(HuntSupplies hunt, double chance, CancellationToken cancel = default)
    {
        if (hunt.Trap is null && hunt.Bait is null || hunt.Groups.Count == 0) return null;
        var attempts = HuntingAttempts.For(hunt.Groups, cancel);
        if (attempts is null) return null;
        long available = hunt.Trap is null ? attempts.Max : Math.Min(hunt.Traps, attempts.Max);
        long bait = hunt.Bait is null ? attempts.Max : Math.Min(hunt.Baits, attempts.Max);
        double keep = hunt.Groups[0].Chances.Preservation;
        if (hunt.Trap is not null && hunt.Groups.Any(g => g.Chances.Preservation != keep)) return null;

        double Covered(long t, long b)
        {
            double value = attempts.Covered(t, b, keep);
            // The difference of log-gammas can put an exact tie just
            // below the target, e.g. 499 losses in 999 fair rolls.
            return Math.Abs(value - chance) < 1e-10 ? chance : value;
        }
        long Minimum(Func<long, bool> enough)
        {
            long lo = 1, hi = attempts.Max;
            while (lo < hi)
            {
                long mid = lo + (hi - lo) / 2;
                if (enough(mid)) hi = mid;
                else lo = mid + 1;
            }
            return lo;
        }

        // Start by splitting the risk equally. Trade surplus stock for
        // a smaller order of the other item. Tighten each quantity using
        // the joint probability, including ties at a whole unit.
        long b = hunt.Bait is null ? attempts.Max : Math.Max(bait, Minimum(n => attempts.By(n) >= Math.Sqrt(chance)));
        long t = hunt.Trap is null ? attempts.Max : Math.Max(available, Minimum(n => Covered(n, b) >= chance));
        if (hunt.Bait is not null) b = Minimum(n => Covered(t, n) >= chance);
        if (hunt.Trap is not null) t = Minimum(n => Covered(n, b) >= chance);
        var items = new List<HuntingStockLine>(2);
        if (hunt.Trap is { } trap) items.Add(new(trap, hunt.Traps, t));
        if (hunt.Bait is { } baitId) items.Add(new(baitId, hunt.Baits, b));
        return new(hunt.Groups.Sum(g => g.Count), chance, Covered(available, bait), Covered(t, b), items);
    }
}
