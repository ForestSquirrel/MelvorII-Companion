// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using Melvor.Core.Progress;

namespace Melvor.Calc.World;

public sealed partial class GuildProgress
{
    private readonly Dictionary<string, Milestones> _farmItems, _farmLevels;
    private readonly ILookup<string, Rule> _harvests;

    internal TimedEvent? PassiveRank(WorldSnapshot before, WorldSnapshot w, double at)
    {
        if (w.Guild == before.Guild) return null;
        foreach (var skill in _farmLevels.Keys)
            if (w.Guild.GetValueOrDefault(skill)?.RankMin is { } rank && rank != before.Guild.GetValueOrDefault(skill)?.RankMin)
                return Promotion(skill, "guild:" + rank, Name(rank), at);
        return null;
    }

    internal static TimedEvent Promotion(string skill, string id, string name, double at) =>
        new(at, new ActionTaken(id, name + " (Mastery Guild)", 0) { GuildSkill = skill }, ImmutableHashSet.Create(WorldInput.Guild));

    // ActiveFarmingPlot.Harvest adds the stack before AddStatsXp. The
    // item can earn an XP bonus on this harvest. Its quantity was set
    // when the crop grew and the doubling roll has already happened.
    internal WorldSnapshot FarmProduct(WorldSnapshot w, string skill, string? item, double quantity)
    {
        if (item is null || !(quantity > 0) || !_farmItems.TryGetValue(item, out var group) ||
            group.Entity != skill || !w.Guild.ContainsKey(skill)) return w;
        return ItemGained(w, group, quantity);
    }

    internal WorldSnapshot FarmLevel(WorldSnapshot before, WorldSnapshot w, string skill) =>
        _farmLevels.TryGetValue(skill, out var group)
            ? Crossed(w, group, before.Xp.GetValueOrDefault(skill).Value, w.Xp.GetValueOrDefault(skill).Value)
            : w;

    // RecipeHarvested fires once after any synchronous replant. All
    // linked tiers see the same pre-harvest progress.
    internal WorldSnapshot Harvest(WorldSnapshot w, string skill, string recipe)
    {
        if (!w.Guild.ContainsKey(skill)) return w;
        var saved = w.GuildTasks;
        int earned = 0, count = 0;
        foreach (var rule in _harvests[recipe])
        {
            if (rule.Entity != skill || rule.Work.Counter is not { } counter) continue;
            double from = counter.Read(w.GuildTasks);
            if (from >= counter.Max) continue;
            double next = Math.Min(counter.Max, from + 1);
            saved = saved.SetItem(counter.TaskId, new SavedMasteryTask(next, next >= counter.Max,
                saved.GetValueOrDefault(counter.TaskId)?.TriggerMet == true));
            if (next < counter.Max) continue;
            earned += rule.Points;
            count++;
        }
        if (saved == w.GuildTasks) return w;
        return Award(w with { GuildTasks = saved }, skill, earned, count);
    }
}
