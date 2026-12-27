namespace Melvor.Calc.World;

/// <summary>Finish on the planned supplies without a death. Counts use all trials, including failures.</summary>
public sealed record CombatFinish(int Completed, int ByEstimate, int ByLuck, double? AtLuckHours, int? ByFinish);

/// <summary>Time from starting combat through the last kill. Supplies and time use the very same fights.</summary>
public sealed record CombatTiming(string Enemy, long Kills, int Samples, double Chance, double EstimateHours,
    double MedianHours, double AtLuckHours, int ByEstimate, int ByLuck, int? SuppliedByEstimate, int? SuppliedByLuck,
    CombatFinish Uninterrupted)
{
    public static CombatTiming? Measure(int? savedHp, WorldStretch step, LuckLevel luck, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        // Loot waits, supplies and paired counters can have a sampled
        // kill count of their own. They are not a fixed kill goal.
        if (step.FightProgress is null || step.EnemyId is not { } id || step.Replay is not { } replay ||
            CombatWindow.For(step) is not { Kills: { } kills } window) return null;
        var trials = CombatStock.Trials(savedHp, replay, step.FightFood, window, step.Hours, cancel);
        return trials is null ? null : Summarize(replay.Input.Enemy.DisplayName ?? step.Name ?? id,
            kills, window.Ticks, trials, luck.Quantile(), step.OpeningSupplies, replay.Ammo);
    }

    internal static CombatTiming Summarize(string enemy, long kills, long estimate, CombatSupplyTrace[] trials,
        double chance, IReadOnlyDictionary<string, long>? stock, string? ammo)
    {
        var ticks = trials.Select(t => t.Ticks).Order().ToArray();
        int n = ticks.Length, rank = CombatStock.Rank(n, chance);
        long median = ticks[CombatStock.Rank(n, 0.5) - 1], target = ticks[rank - 1];
        int byEstimate = 0, byLuck = 0, paidEstimate = 0, paidLuck = 0;
        bool check = stock is { Count: > 0 };
        var finishes = new List<long>(n);
        foreach (var t in trials)
        {
            if (t.Ticks <= estimate) byEstimate++;
            if (t.Ticks <= target) byLuck++;
            // The slower trials can also be the ones that run short.
            if (stock is not null && stock.Any(p => CombatStock.Need(t, p.Key, ammo, null) > p.Value)) continue;
            if (t.Ticks <= estimate) paidEstimate++;
            if (t.Ticks <= target) paidLuck++;
            if (!t.Died) finishes.Add(t.Ticks);
        }
        const double hour = CombatEngine.TicksPerHour;
        // Death stops combat even with Protect Item. A stop or an unpaid attack is
        // a missed deadline at any time, so use the rank from the full sample.
        finishes.Sort();
        long? finish = finishes.Count >= rank ? finishes[rank - 1] : null;
        var uninterrupted = new CombatFinish(finishes.Count, finishes.Count(t => t <= estimate),
            finishes.Count(t => t <= target), finish / hour, finish is { } end ? finishes.Count(t => t <= end) : null);
        return new(enemy, kills, n, chance, estimate / hour, median / hour, target / hour,
            byEstimate, byLuck, check ? paidEstimate : null, check ? paidLuck : null, uninterrupted);
    }
}
