// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>Finish on the planned supplies without a death. Counts use all trials, including failures.</summary>
public sealed record CombatFinish(int Completed, int ByEstimate, int ByLuck, double? AtLuckHours, int? ByFinish);

/// <summary>For a loot goal, Kills is the plan's example. ByKills counts trials reaching the target by that kill.</summary>
public sealed record CombatDropTiming(string Item, string Name, int Quantity, int ByKills);

/// <summary>Time from starting combat through the last kill. Supplies and time use the very same fights.</summary>
public sealed record CombatTiming(string Enemy, long Kills, int Samples, double Chance, double EstimateHours,
    double MedianHours, double AtLuckHours, int ByEstimate, int ByLuck, int? SuppliedByEstimate, int? SuppliedByLuck,
    CombatFinish Uninterrupted)
{
    public CombatDropTiming? Drop { get; init; }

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

    /// <summary>Replay a single fight to the actual loot goal. A final stack can overshoot the requested amount.</summary>
    public static (CombatTiming Timing, CombatStock? Stock)? MeasureLoot(int? savedHp, WorldStretch step,
        int quantity, LuckLevel luck, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (quantity <= 0 || step.Loot is not { Max: > 0 } drop || WorldCombat.DropOf(step.Skill) != drop.Item ||
            step.EnemyId is not { } id || step.Replay is not { } replay || step.Dungeon is not null ||
            CombatWindow.For(step) is not { Kills: { } kills } example) return null;

        var goal = new CombatDropTarget(drop.Item, quantity, drop.Max);
        var window = new CombatWindow(example.Ticks, null, goal);
        var trials = CombatStock.Trials(savedHp, replay, step.FightFood, window, step.Hours, cancel);
        if (trials is null) return null;
        double chance = luck.Quantile();
        var timing = Summarize(replay.Input.Enemy.DisplayName ?? step.Name ?? id, kills, example.Ticks,
            trials, chance, step.OpeningSupplies, replay.Ammo);
        string name = replay.Input.Data.Get("Item", drop.Item)?.DisplayName ?? drop.Item;
        var target = new CombatDropTiming(drop.Item, name, quantity, trials.Count(t => t.Kills <= kills));
        // The very same drops determine both finishing and funding. A previous rune drop can be spent
        // even when counting runes. Ammo still needs a manual reload from the bank.
        var stock = step.OpeningSupplies is { Count: > 0 } have
            ? CombatStock.Estimate(trials, null, chance, have, replay.Ammo, null) : null;
        return (timing with { Drop = target }, stock);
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
