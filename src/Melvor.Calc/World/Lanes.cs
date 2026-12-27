// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;

namespace Melvor.Calc.World;

/// <summary>
/// What a lane sees when asked for its next event or to fire one: the snapshot, the run hour, the run's start time
/// (lane timers are absolute times in the snapshot) and whether the player is online (a harvest or a replant by hand
/// needs them there).
/// </summary>
public sealed record LaneView(WorldSnapshot World, double Hours, DateTime Start, bool Online)
{
    internal bool ReportCosts { get; init; }
    internal GuildProgress? GuildProgress { get; init; }
    /// <summary>Run hours of an absolute time.</summary>
    public double HoursAt(DateTime at) => (at - Start).TotalHours;

    /// <summary>The absolute time of a run hour (to the 100 ns tick).</summary>
    public DateTime TimeAt(double hours) => Start + TimeSpan.FromTicks((long)Math.Round(hours * TimeSpan.TicksPerHour));
}

/// <summary>A lane event's effect: the new snapshot and the inputs it touched (bank, XP, plots…).</summary>
public sealed record LaneOutcome(WorldSnapshot World, IReadOnlySet<WorldInput> Touched)
{
    internal IReadOnlyDictionary<string, double>? Costs { get; init; }
    /// <summary>Finish this synchronous transition before checking goals or advancing another timer.</summary>
    internal LaneEvent? Automatic { get; init; }
    public static LaneOutcome Same(WorldSnapshot w) => new(w, ImmutableHashSet<WorldInput>.Empty);

    internal LaneOutcome WithProgressSince(WorldSnapshot before)
    {
        if (World.Guild == before.Guild && World.GuildTasks == before.GuildTasks && World.Statistics == before.Statistics)
            return this;
        var touched = Touched.ToImmutableHashSet();
        if (World.Guild != before.Guild) touched = touched.Add(WorldInput.Guild);
        if (World.GuildTasks != before.GuildTasks) touched = touched.Add(WorldInput.GuildTasks);
        if (World.Statistics != before.Statistics) touched = touched.Add(WorldInput.Statistics);
        return this with { Touched = touched };
    }
}

/// <summary>
/// Something that runs on its own clock beside the one active action (EVENT_WORLD_MODEL §4.3): farming plots, the
/// ranching timers. Its state lives in the snapshot; between its events it changes nothing (products come at a
/// harvest or a tick), so the loop only asks for its next event and fires it.
/// </summary>
public interface ILane
{
    string Id { get; }

    /// <summary>The lane's next event at or after <see cref="LaneView.Hours"/> (run hours), or null for none.</summary>
    (double At, LaneEvent Event)? Next(LaneView view);

    /// <summary>Fires one of its events (a rewrite rule).</summary>
    LaneOutcome Fire(LaneEvent e, LaneView view);

    /// <summary>
    /// The lane's timers moved <paramref name="by"/> later: the game's timers are tick timers, and past the offline cap
    /// no ticks run, so they stand still until the player is back. Default: no timers.
    /// </summary>
    WorldSnapshot Delay(WorldSnapshot world, TimeSpan by) => world;
}
