// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Progress;

using Statistics = System.Collections.Immutable.ImmutableSortedDictionary<string, double>;

namespace Melvor.Calc.World;

/// <summary>A selected set of tasks. Progress lives in each branch's snapshot.</summary>
internal sealed class GuildRoute(GameData data, MasteryGuild guild, string entity, string id, string name, int points,
    IReadOnlyList<GuildRoute.Task> tasks, GuildRoute.Gains gains)
{
    // Sibling rollouts often do exactly the same crafts. Reuse the
    // immutable section so the player reader and rate cache can share
    // its decoded statistics and hash. A new save has a different key.
    internal sealed class Gains
    {
        private readonly ConditionalWeakTable<Statistics, ConcurrentDictionary<(string Key, double Value), Statistics>> _changes = new();

        public Statistics Add(Statistics current, string key, double quantity)
        {
            double value = current.GetValueOrDefault(key) + quantity;
            // Expected yields can fall a rounding sliver short of an integer task threshold.
            double whole = Math.Round(value);
            if (Math.Abs(whole - value) < 1e-9) value = whole;
            return _changes.GetOrCreateValue(current).GetOrAdd((key, value),
                static (update, prior) => prior.SetItem(update.Key, update.Value), current);
        }
    }

    internal sealed record Task(PlanRow Row, GuildWork Work, double Initial)
    {
        // The reader includes progress from linked tasks even if this
        // counter has no entry of its own in the save.
        public double Progress(WorldSnapshot world) => Math.Max(Initial, Work.Read(world));
        public double Left(WorldSnapshot world) => Work.Max - Progress(world);
    }

    public string Id => id;
    public string Name => name;
    public bool Earned(WorldSnapshot w) => w.Guild[entity].Points.Min >= points;

    // Use current rates after each level or supply stop. An unavailable
    // activity cannot be replaced with a different one for the same task.
    public PlanRow? Next(WorldSnapshot w, IReadOnlyList<PlanRow> rows)
    {
        if (tasks.FirstOrDefault(t => t.Left(w) > 1e-9) is not { } task) return null;
        return rows.FirstOrDefault(r => r.Unlocked && r.RowId == task.Row.RowId && r.Variant == task.Row.Variant
            && task.Work.Rate(r) > 0);
    }

    // One batch can pay several tasks. Stop at the last threshold for
    // this activity, with whole actions rounded by the event loop.
    public double Hours(WorldSnapshot w, PlanRow row)
    {
        double hours = 0;
        foreach (var task in tasks)
            if (task.Row.RowId == row.RowId && task.Row.Variant == row.Variant && task.Left(w) is var left and > 1e-9 &&
                task.Work.Rate(row) is var rate and > 0)
                hours = Math.Max(hours, left / rate);
        return hours;
    }

    // XP and inventory have already moved. Count the full item gain even
    // if a subsequent recipe uses it. Read every shared counter before
    // applying any new progress so a linked task cannot count twice.
    public WorldSnapshot Credit(WorldSnapshot w, PlanRow row, double hours)
    {
        if (!(hours > 0)) return w;
        var saved = w.GuildTasks;
        foreach (var task in tasks)
        {
            if (task.Work.Counter is not { } counter || task.Row.RowId != row.RowId) continue;
            double before = task.Progress(w);
            if (before >= counter.Max || task.Work.Rate(row) is not (> 0 and var rate)) continue;
            double progress = before + hours * rate;
            bool complete = progress + 1e-9 >= counter.Max;
            saved = saved.SetItem(counter.TaskId, new SavedMasteryTask(complete ? counter.Max : progress,
                complete, saved.GetValueOrDefault(counter.TaskId)?.TriggerMet == true));
        }
        var stats = w.Statistics;
        foreach (var (item, rate) in row.Gives)
        {
            if (!(rate > 0)) continue;
            string key = entity + "ItemGained" + WorldSnapshot.StatisticKeySeparator + item;
            stats = gains.Add(stats, key, hours * rate);
        }
        return w with { GuildTasks = saved, Statistics = stats };
    }

    public WorldSnapshot Refresh(WorldSnapshot w)
    {
        var info = guild.AnalyzeSkill(entity, w.GuildTasks, w.State(data))!;
        return w with { Guild = w.Guild.SetItem(entity, GuildRank.From(MasteryGuild.Standing(info))) };
    }
}
