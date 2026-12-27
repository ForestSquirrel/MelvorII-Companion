// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;

namespace Melvor.Calc.World;

/// <summary>One passive event. A stack affects rates until its last charge is spent.</summary>
internal sealed class PassiveTools(WorldSnapshot start, string skill, IReadOnlyList<ToolUse> uses)
{
    // One event can contain several XP awards or feed attempts. Recompute
    // rates mid-event only when a stack expires, never for a smaller stack.
    public WorldSnapshot Rates { get; private set; } = start;
    public ImmutableSortedDictionary<string, ToolSlot>? Changed { get; private set; }

    public void Spend(string trigger, int count = 1)
    {
        if (count < 1) return;
        var belt = Changed ?? Rates.Toolbelts[skill];
        foreach (var use in uses)
        {
            if (use.Trigger != trigger || use.PerEvent <= 0 ||
                !belt.TryGetValue(use.SlotId, out var slot) || slot.Item != use.ItemId) continue;
            double total = slot.PartialUse + use.PerEvent * count;
            int whole = (int)Math.Floor(total + 1e-9);
            if (whole >= slot.Quantity)
            {
                belt = belt.Remove(use.SlotId);
                Rates = Rates with { Toolbelts = Rates.Toolbelts.SetItem(skill, belt) };
            }
            else
                belt = belt.SetItem(use.SlotId, slot with { Quantity = slot.Quantity - whole, PartialUse = Math.Max(0, total - whole) });
            Changed = belt;
        }
    }

    public static LaneOutcome Apply(LaneOutcome outcome, string entity, ImmutableSortedDictionary<string, ToolSlot>? belt)
    {
        if (belt is null) return outcome;
        var w = outcome.World;
        return outcome with
        {
            World = w with { Toolbelts = w.Toolbelts.SetItem(entity, belt) },
            Touched = outcome.Touched.Append(WorldInput.Toolbelts).ToImmutableHashSet(),
        };
    }

    public static IReadOnlyDictionary<string, double>? Spent(WorldSnapshot before, WorldSnapshot after, string skill)
    {
        if (ReferenceEquals(before.Toolbelts, after.Toolbelts) || !before.Toolbelts.TryGetValue(skill, out var old)) return null;
        var current = after.Toolbelts.GetValueOrDefault(skill);
        Dictionary<string, double>? spent = null;
        foreach (var (slot, tool) in old)
        {
            double cost = tool.Quantity - tool.PartialUse;
            if (current?.GetValueOrDefault(slot) is { } held && held.Item == tool.Item)
                cost -= held.Quantity - held.PartialUse;
            if (cost <= 1e-9) continue;
            spent ??= [];
            spent[tool.Item] = spent.GetValueOrDefault(tool.Item) + cost;
        }
        return spent;
    }
}
