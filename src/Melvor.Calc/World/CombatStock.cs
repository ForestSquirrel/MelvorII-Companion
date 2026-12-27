// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Runtime.CompilerServices;
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>Starting quantities for a fight. Only equipped ammunition can require manual refills from drops.</summary>
public sealed record CombatStockLine(string Item, bool Equip, long Available, long Ready, int Reserve, long? WithRefills);

/// <summary>Prepare for a known number of kills at the goal's chosen chance of having enough supplies.</summary>
public sealed record KillSupplies(LuckLevel Luck, CancellationToken Cancellation = default)
{
    /// <summary>Defer checks for alternatives with enough stock for the expected spend.</summary>
    public bool Preview { get; init; }
}

/// <summary>
/// How often all checked items lasted together. The check is conditional on the example fight.
/// The selected luck level applies to the whole list, including items spent together on a cast.
/// </summary>
public sealed record CombatStock(double Chance, int Samples, long? Kills, int Covered, int CoveredWithRefills, int Prepared,
    IReadOnlyList<CombatStockLine> Items)
{
    /// <summary>Show the full first attack when expected spending alone would be short.</summary>
    public static IReadOnlyDictionary<string, double>? FirstAttack(WorldStretch step)
    {
        if (step.OpeningSupplies is not { } paid || step.Replay?.FirstAttack is not { } first ||
            !first.Any(p => paid.ContainsKey(p.Key) && p.Value > step.Costs.GetValueOrDefault(p.Key) + 1e-9)) return null;
        return first.Where(p => paid.ContainsKey(p.Key)).ToDictionary();
    }

    // Capture only the inputs at the start of a stretch. A merged stretch keeps the opening
    // stock, before any kills pay. The world has already set aside reserves and included ammo.
    internal static IReadOnlyDictionary<string, long>? Opening(WorldSnapshot world, CombatReplay replay, string? meal, Func<string, bool> free)
    {
        Dictionary<string, long>? stock = null;
        void Include(string? id)
        {
            if (id is null || free(id)) return;
            stock ??= new(StringComparer.Ordinal);
            stock[id] = Math.Max(0, (long)Math.Floor(world.Stock(id) + 1e-8));
        }
        Include(replay.Ammo);
        Include(meal ?? replay.Input.Food?.ItemId);
        if (replay.PrayerActivation > 0) Include(PrayerRules.Points);
        foreach (var id in replay.Charges) Include(id);
        foreach (var r in replay.Runes) Include(r.ItemId);
        foreach (var r in replay.ImbuementRunes) Include(r.ItemId);
        return stock;
    }

    // A changed bank balance, reserve or luck level only needs a recount.
    private sealed record Measurement(int Hp, CombatWindow Window, CombatSupplyTrace[]? Trials);
    private sealed class Last { public volatile Measurement? Value; }
    private static readonly ConditionalWeakTable<CombatSetupInput, Last> Cache = new();
    // Keep an over-budget loot wait separate from the fallback stock check for the example kills.
    private static readonly ConditionalWeakTable<CombatSetupInput, Last> LootCache = new();

    public static CombatStock? Measure(int? savedHp, WorldStretch step, LuckLevel luck, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (step.OpeningSupplies is not { Count: > 0 } stock || step.Replay is not { } replay ||
            CombatWindow.For(step) is not { } window) return null;
        return Measure(savedHp, replay, step.FightFood, stock, window, step.Hours, step.Loot?.Item, luck, cancel);
    }

    internal static CombatStock? ForKills(WorldSnapshot world, PlanRow row, double kills, Func<string, bool> free, KillSupplies order)
    {
        order.Cancellation.ThrowIfCancellationRequested();
        if (world.CurrentHitpoints is not > 0 || row.Replay is not { } replay || !(row.ActionsPerHour > 0)) return null;
        double hours = kills / row.ActionsPerHour;
        if (order.Preview && row.Costs.All(p => free(p.Key) || world.Stock(p.Key) >= row.InputBill(p.Key, p.Value, hours))) return null;
        if (CombatWindow.For(hours, kills) is not { Kills: not null } window ||
            Opening(world, replay, row.FightFood, free) is not { Count: > 0 } stock) return null;
        return Measure(world.CurrentHitpoints, replay, row.FightFood, stock, window, hours, null, order.Luck, order.Cancellation);
    }

    private static CombatStock? Measure(int? savedHp, CombatReplay replay, string? food,
        IReadOnlyDictionary<string, long> stock, CombatWindow window, double hours, string? target, LuckLevel luck, CancellationToken cancel) =>
        Trials(savedHp, replay, food, window, hours, cancel) is { } trials
            ? Estimate(trials, window.Kills, luck.Quantile(), stock, replay.Ammo, target) : null;

    internal static CombatSupplyTrace[]? Trials(int? savedHp, CombatReplay replay, string? food,
        CombatWindow window, double hours, CancellationToken cancel)
    {
        if (savedHp is not > 0 || replay.WithFood(food) is not { Supplies: null } setup || setup.Food?.Count is not null) return null;
        var last = (window.Drop is null ? Cache : LootCache).GetOrCreateValue(setup);
        var m = last.Value;
        if (m is null || m.Hp != savedHp || m.Window != window)
        {
            var runs = Simulate(setup, savedHp.Value, window, replay.EventsPerHour * hours, cancel);
            last.Value = m = new(savedHp.Value, window, runs);
        }
        return m.Trials;
    }

    private static CombatSupplyTrace[]? Simulate(CombatSetupInput setup, int hp, CombatWindow window, double events, CancellationToken cancel)
    {
        // Count complete paths, including immediate restarts after death. Taking just the paths
        // that fit would bias the sample toward fights with fewer attacks and lower use.
        // Small samples on long kill orders can underestimate food and
        // Prayer Points together. Use the event allowance without rounding
        // down to a power of two. Leave headroom for longer random fights.
        long budget = window.Timed ? 600_000 : 2_400_000;
        long? minimumKills = window.Drop?.MinimumKills ?? window.Kills;
        int n = events > 0 ? (int)Math.Clamp(budget * 0.8 / events, 16, 256) : 256;
        long left = budget;
        var seeds = new Random(2389);
        var trials = new CombatSupplyTrace[n];
        for (int i = 0; i < n; i++)
        {
            cancel.ThrowIfCancellationRequested();
            // Each remaining kill needs at least one combat event.
            // Avoid burning the whole budget on an impossible sample.
            if (left <= 0 || minimumKills > left / (n - i)) return null;
            var engine = new CombatEngine(setup, seeds.Next(), hp);
            trials[i] = engine.RunForSupplies(window.Ticks, left, cancel, window.Kills, window.Drop);
            left -= engine.Tally.Events;
            if (engine.OutOfSupplies || window.Kills > engine.Tally.Kills ||
                window.Drop is { } drop && !drop.Reached(engine.Tally) ||
                window.Timed && engine.Tick < window.Ticks) return null;
        }
        return trials;
    }

    // Include the next observation in the rank. Even for a single
    // continuous cost, rank k out of n covers k / (n + 1) future draws.
    internal static int Rank(int n, double chance) => Math.Min(n, (int)Math.Ceiling((n + 1) * chance));

    internal static long Need(CombatSupplyTrace trial, string item, string? ammo, string? target) =>
        item == ammo || item == target ? trial.For(item).Gross : trial.For(item).Net;

    internal static CombatStock? Estimate(CombatSupplyTrace[] trials, long? kills, double chance,
        IReadOnlyDictionary<string, long> stock, string? ammo, string? target)
    {
        int n = trials.Length, wanted = Rank(n, chance);
        var rows = new List<(string Id, long Have, long[] Need, long[] Sorted)>();
        long[]? refill = null;
        foreach (var (id, have) in stock.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            // Loot plans have already sampled the target to determine the length of this fight.
            // A second independent roll of that same drop cannot be used to fund the example.
            var need = trials.Select(t => Need(t, id, ammo, target)).ToArray();
            if (need.All(q => q == 0)) continue;
            rows.Add((id, have, need, need.Order().ToArray()));
            if (id == ammo && id != target) refill = trials.Select(t => t.For(id).Net).ToArray();
        }
        if (rows.Count == 0) return null;

        int CoveredAt(int rank, bool reload = false, long[]? quantities = null)
        {
            int ok = 0;
            for (int i = 0; i < n; i++)
            {
                bool enough = true;
                for (int j = 0; j < rows.Count; j++)
                {
                    var r = rows[j];
                    long q = reload && r.Id == ammo && refill is not null ? refill[i] : r.Need[i];
                    if (q <= (quantities is not null ? quantities[j] : rank < 0 ? r.Have : r.Sorted[rank])) continue;
                    enough = false;
                    break;
                }
                if (enough) ok++;
            }
            return ok;
        }

        // Find the lowest common marginal rank that covers the requested fraction jointly.
        // Simply taking each item's 84th percentile can leave far fewer than 84% of runs funded.
        int lo = wanted - 1, hi = n - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (CoveredAt(mid) >= wanted) hi = mid;
            else lo = mid + 1;
        }
        // Remove rounding slack one item at a time, keeping the other thresholds fixed.
        // Compare reloading against the same set of qualifying trials as preloading.
        var limits = rows.Select(r => r.Sorted[lo]).ToArray();
        for (int j = 0; j < rows.Count; j++)
        {
            var eligible = Eligible(j);
            limits[j] = eligible.Select(i => rows[j].Need[i]).Order().ElementAt(wanted - 1);
        }

        IEnumerable<int> Eligible(int skip)
        {
            for (int i = 0; i < n; i++)
            {
                int j = 0;
                while (j < rows.Count && (j == skip || rows[j].Need[i] <= limits[j])) j++;
                if (j == rows.Count) yield return i;
            }
        }

        int covered = CoveredAt(-1);
        var lines = new List<CombatStockLine>(rows.Count);
        for (int j = 0; j < rows.Count; j++)
        {
            var r = rows[j];
            long ready = limits[j];
            long? reduced = null;
            if (r.Id == ammo && refill is not null)
            {
                long topUp = Eligible(j).Select(i => refill[i]).Order().ElementAt(wanted - 1);
                if (topUp < ready) reduced = topUp;
            }
            var first = trials[0].For(r.Id);
            lines.Add(new(r.Id, r.Id == ammo || first.Equip, r.Have, ready, first.Reserve, reduced));
        }
        return new(chance, n, kills, covered, refill is null ? covered : CoveredAt(-1, true), CoveredAt(-1, quantities: limits), lines);
    }
}
