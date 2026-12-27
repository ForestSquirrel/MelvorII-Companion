// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>The saved Grain Mill timer fired. The transaction can still fail if the mill is empty.</summary>
public sealed record MillTimerFired() : LaneEvent(GrainMillLane.LaneId)
{
    public override EventKind Kind => EventKind.RateChange;
}

/// <summary>Simulates the running recipe until its own storage runs short. The bank only receives output.</summary>
public sealed class GrainMillLane(IFarmRates rates) : ILane
{
    public const string LaneId = "mill";
    public string Id => LaneId;

    public (double At, LaneEvent Event)? Next(LaneView view) =>
        view.World.GrainMill?.Due is { } due ? (Math.Max(view.Hours, view.HoursAt(due)), new MillTimerFired()) : null;

    internal GrainBatch? Available(WorldSnapshot w) =>
        w.GrainMill is { Due: not null, Recipe: { } recipe } mill &&
        rates.Mill(w, recipe) is { } batch && batch.Batches(mill.Storage) > 0 ? batch : null;

    public LaneOutcome Fire(LaneEvent e, LaneView view) => Complete(view, out _);

    internal LaneOutcome Complete(LaneView view, out GrainBatch? paid)
    {
        var w = view.World;
        paid = Available(w);
        if (w.GrainMill is not { Due: not null } mill) return LaneOutcome.Same(w);
        if (paid is null)
            return new(w with { GrainMill = mill with { Due = null } }, ImmutableHashSet.Create(WorldInput.GrainMill));

        var storage = mill.Storage;
        foreach (var (item, cost) in paid.Costs) storage = storage.SetItem(item, storage[item] - cost);
        var stock = w.Bank.GetValueOrDefault(paid.Product);
        var xp = w.Xp.GetValueOrDefault(rates.Skill);
        var next = w with
        {
            Bank = w.Bank.SetItem(paid.Product, stock with { Value = stock.Value + paid.Quantity }),
            Xp = w.Xp.SetItem(rates.Skill, xp with { Value = xp.Value + paid.Xp }),
        };
        if (view.GuildProgress is { } progress) next = progress.FarmLevel(w, next, rates.Skill);
        // AddStatsXp precedes the affordability check and restart in the game.
        var following = ExperienceTable.SkillLevel(xp.Value) == ExperienceTable.SkillLevel(xp.Value + paid.Xp)
            ? paid : rates.Mill(next, mill.Recipe!);
        DateTime? due = following?.Batches(storage) > 0
            ? view.TimeAt(view.Hours).AddTicks((long)following.IntervalTicks * TimeSpan.TicksPerSecond / 60) : null;
        return new LaneOutcome(next with { GrainMill = mill with { Storage = storage, Due = due } },
            ImmutableHashSet.Create(WorldInput.GrainMill, WorldInput.Bank, WorldInput.Xp)).WithProgressSince(w);
    }

    public WorldSnapshot Delay(WorldSnapshot world, TimeSpan by) => world.GrainMill is { Due: { } at } mill
        ? world with { GrainMill = mill with { Due = at + by } } : world;
}
