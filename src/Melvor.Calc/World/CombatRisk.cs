// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Runtime.CompilerServices;

namespace Melvor.Calc.World;

/// <summary>Stop at the requested drop or kill count, otherwise at the last allowed tick.</summary>
internal readonly record struct CombatWindow(long Ticks, long? Kills, CombatDropTarget? Drop = null)
{
    internal bool Timed => Kills is null && Drop is null;

    internal static CombatWindow? For(WorldStretch s) => For(s.Hours, s.CountKills ? s.Actions : null);

    internal static CombatWindow? For(double hours, double? actions)
    {
        double ticks = Math.Floor(hours * CombatEngine.TicksPerHour + 1e-8);
        if (!double.IsFinite(ticks) || ticks >= long.MaxValue || ticks < 0) return null;
        long? kills = actions is { } n && n >= 1 - 1e-8 && n <= int.MaxValue &&
            Math.Abs(n - Math.Round(n)) < 1e-8 ? (long)Math.Round(n) : null;
        return new((long)ticks, kills);
    }
}

/// <summary>
/// First deaths in a fixed example route. LossChance includes surviving trials in the
/// denominator. Each fatal trial contributes the exact chance of a loss with that gear.
/// </summary>
public sealed record CombatRisk(int SavedHp, int StartHp, int MaxHp, int Steps, int Samples, int Deaths, double? LossChance, long? Kills)
{
    public double DeathChance => (double)Deaths / Samples;

    // A long route or low starting HP can expose danger in a setup with no deaths in the rate table.
    private Dictionary<int, CombatDeathPenalty> Penalties { get; init; } = [];
    public CombatDeathPenalty? PenaltyAt(int fight) => Penalties.GetValueOrDefault(fight);

    // Following checks the next fight on each save and often needs the same answer as the plan.
    // Keep at most one measurement per setup. A changed duration or HP requires a fresh run.
    private sealed record Measurement(int Hp, long Ticks, long? Kills, int Samples, CombatRisk? Risk);
    private sealed class Last { public volatile Measurement? Value; }
    private static readonly ConditionalWeakTable<CombatSetupInput, Last> Cache = new();
    private readonly record struct Fight(CombatSetupInput Setup, long Ticks, long? Kills, CombatDeathPenalty? Penalty);

    /// <summary>
    /// Replay whole kill targets and rolled loot counts to the kill. If any step uses a
    /// different measure or a fraction of a kill, use the displayed times for the whole route.
    /// Each switch starts a new encounter carrying the remaining HP. Do not heal for a detour.
    /// A partial set of trials would favour short, lethal runs, so discard it on either limit.
    /// </summary>
    public static CombatRisk? Measure(int? savedHp, IEnumerable<WorldStretch> steps, CancellationToken cancel = default)
    {
        if (savedHp is not > 0) return null;
        cancel.ThrowIfCancellationRequested();
        const int maxStarts = 1_024, maxEvents = 200_000;
        var fights = new List<Fight>();
        double events = 0;
        foreach (var s in steps)
        {
            if (s.EnemyId is null) continue;
            if (s.CombatSetup is not { Supplies: null } setup || fights.Count >= maxStarts) return null;
            if (CombatWindow.For(s) is not { } window) return null;
            fights.Add(new(setup, window.Ticks, window.Kills, s.DeathPenalty));
            events += s.Replay!.EventsPerHour * (s.DeathsPerHour > 0 ? Math.Min(s.Hours, 2 / s.DeathsPerHour) : s.Hours);
        }
        if (fights.Count == 0) return null;

        // Choose the sample count before drawing any outcomes, using the rate run's event density.
        int trials = 256;
        while (trials > 16 && (events * trials > maxEvents * 0.8 || fights.Count * trials > maxStarts)) trials /= 2;
        if (fights.Count != 1) return Simulate(savedHp.Value, fights, trials, maxEvents, maxStarts, cancel);
        var first = fights[0];
        var last = Cache.GetOrCreateValue(first.Setup);
        if (last.Value is { } m && m.Hp == savedHp && m.Ticks == first.Ticks && m.Kills == first.Kills && m.Samples == trials) return m.Risk;
        var risk = Simulate(savedHp.Value, fights, trials, maxEvents, maxStarts, cancel);
        last.Value = new(savedHp.Value, first.Ticks, first.Kills, trials, risk);
        return risk;
    }

    private static CombatRisk? Simulate(int savedHp, List<Fight> fights, int trials, long eventsLeft, int startsLeft, CancellationToken cancel)
    {
        int died = 0, startHp = 0, maxHp = 0;
        double? losses = 0;
        long? totalKills = fights.All(f => f.Kills.HasValue) ? fights.Sum(f => f.Kills!.Value) : null;
        var penalties = new Dictionary<int, CombatDeathPenalty>();
        for (int i = 0; i < trials; i++)
        {
            int hp = savedHp;
            for (int j = 0; j < fights.Count; j++)
            {
                cancel.ThrowIfCancellationRequested();
                if (eventsLeft <= 0 || --startsLeft < 0) return null;
                var (setup, ticks, kills, penalty) = fights[j];
                var engine = new CombatEngine(setup, 2389 + i * 8191 + j * 1_000_003, hp);
                if (i == 0 && j == 0) (startHp, maxHp) = (engine.CurrentHitpoints, engine.MaxHitpoints);
                engine.RunUntilDeath(ticks, eventsLeft, cancel, totalKills is null ? null : kills);
                eventsLeft -= engine.Tally.Events;
                if (engine.Tally.Deaths != 0)
                {
                    if ((penalty ?? penalties.GetValueOrDefault(j) ?? engine.Chances.Penalty) is { Slots: > 0 } p)
                    {
                        penalties[j] = p;
                        losses += (double)p.Items.Count / p.Slots;
                    }
                    else losses = null;
                    died++;
                    break;
                }
                if (engine.OutOfSupplies || (totalKills is null ? engine.Tick < ticks : engine.Tally.Kills < kills)) return null;
                hp = engine.CurrentHitpoints;
            }
        }
        return new(savedHp, startHp, maxHp, fights.Count, trials, died, losses / trials, totalKills) { Penalties = penalties };
    }
}
