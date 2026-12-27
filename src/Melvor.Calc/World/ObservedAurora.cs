// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;

namespace Melvor.Calc.World;

/// <summary>
/// A saved Aurora, replayed on the activity's own training clock. The game loads active bonuses before
/// running offline ticks. RareEventsComponent.Tick only advances the timer while its action is started.
/// New rolls stay held until the player activates them. No rolls or activations are assumed here.
/// </summary>
public sealed record ObservedAurora(string Entity, string EventId, double Hours) : ILane
{
    private const double TicksPerHour = 60 * 3600;
    public string Id => "aurora/" + Entity;

    public static ObservedAurora? From(WorldSnapshot w, string entity)
    {
        if (w.Auroras.GetValueOrDefault(entity) is not
            { IsActivated: true, EventId: { } id, ChargesLeft: > 0, WaitTicks: > 0 } a) return null;
        // A stopped timer restarts at load. Only the first charge may last less than a full period.
        double ticks = (a.ChargesLeft - 1d) * a.WaitTicks + (a.TimerRunning ? Math.Clamp(a.TicksLeft, 0, a.WaitTicks) : a.WaitTicks);
        return new ObservedAurora(entity, id, ticks / TicksPerHour);
    }

    private sealed record Expires(string Source) : LaneEvent(Source)
    {
        public override EventKind Kind => EventKind.RateChange;
    }

    public (double At, LaneEvent Event)? Next(LaneView view) =>
        view.World.Auroras.ContainsKey(Entity) ? (Hours, new Expires(Id)) : null;

    public LaneOutcome Fire(LaneEvent e, LaneView view) =>
        new(view.World with { Auroras = view.World.Auroras.Remove(Entity) }, ImmutableHashSet.Create(WorldInput.Auroras));
}
