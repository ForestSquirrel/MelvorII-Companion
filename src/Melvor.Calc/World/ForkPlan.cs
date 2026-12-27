// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>The winning responses below one observed history. Sibling leaves share their decision objects.</summary>
internal sealed class ForkPlan(IReadOnlyList<BranchLeaf> leaves, int depth = 0)
{
    public IReadOnlyList<ForkDecision> Choices { get; } = leaves.Where(l => l.Decisions.Count > depth)
        .Select(l => l.Decisions[depth]).Distinct().ToList();

    public ForkDecision? Miss => Choices.FirstOrDefault(d => d.Windows.All(v => v.Dropped is null));

    // A branch can still contain chance events (e.g. a later death) beyond the
    // last optimized response, including when the search reached its depth limit.
    public bool HasFutureEvents => Choices.Count > 0 ||
        leaves.Any(l => l.Path.Any(f => f.Hours > (depth == 0 ? 0 : l.Decisions[depth - 1].Hours)));

    public ForkPlan After(ForkDecision? choice) => new(choice is null ? [] :
        leaves.Where(l => l.Decisions.Count > depth && l.Decisions[depth] == choice).ToList(), depth + 1);

    // Replaying the same activity can split a window at different times (e.g. closer
    // to the next level). Match the outcome, using the old end time to break ties.
    public ForkDecision? Match(IReadOnlyList<DropWindow> windows, bool onReturn, double elapsed)
    {
        static IEnumerable<string> Hits(IReadOnlyList<DropWindow> ws) => ws.Select(w => w.Dropped).OfType<string>();
        var last = windows[^1];
        return Choices.Where(d => d.OnReturn == onReturn && d.Windows[^1].RowId == last.RowId
                && d.Windows[^1].Variant == last.Variant && Hits(d.Windows).SequenceEqual(Hits(windows)))
            .MinBy(d => Math.Abs(d.Windows[^1].Until - elapsed - last.Until));
    }
}

/// <summary>Responses confirmed by one save, their descendants, and any evidence awaiting the return online.</summary>
internal sealed record ForkObservation(ForkPlan Remaining, IReadOnlyList<ForkDecision> Taken, ImmutableList<DropWindow> Pending)
{
    public static ForkObservation Read(BranchTree tree, Observation before, Observation after, string entity, double hours, LoopOptions loop)
    {
        var plan = new ForkPlan(tree.Leaves);
        var taken = new List<ForkDecision>();
        var b = before.World;
        var w = after.World;
        var spent = SaveClock.Spent(b, w, entity);
        bool ran = !SaveClock.Has(w, entity) || spent.Total > 0;
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        double earlier = 0;

        double Gained(string item)
        {
            string key = entity + "ItemGained" + WorldSnapshot.StatisticKeySeparator + item;
            double gain = w.Statistics.TryGetValue(key, out var end) ? end - b.Statistics.GetValueOrDefault(key)
                : w.Bank.GetValueOrDefault(item).Value - b.Bank.GetValueOrDefault(item).Value;
            return gain - used.GetValueOrDefault(item);
        }

        bool Source(Observation a, DropWindow v) =>
            a.Entity == entity && a.RowId == v.RowId && (a.Variant is null || a.Variant == v.Variant);

        // Use the actual trigger where the save can tell us whether it happened.
        // A level or a stall can come early or late.
        bool Closed(ForkDecision d)
        {
            bool? reached = null;
            foreach (var e in d.Cause)
            {
                if (e is LevelUp l && w.Xp.TryGetValue(l.Skill, out var xp))
                    reached = reached == true || xp.Value >= ExperienceTable.XpForLevel(l.Level);
                if (e is InputRunsOut r && !loop.WholeActions)
                    reached = reached == true || w.Bank.GetValueOrDefault(r.Item).Value <= 1e-9;
            }
            return reached ?? hours >= d.Hours - 1e-9;
        }

        bool Possible(ForkDecision d)
        {
            var window = d.Windows[0];
            if (!Source(before, window) && !Source(after, window) && taken.LastOrDefault()?.Next?.RowId != window.RowId) return false;
            if (!ran && !window.Observed && !(d.OnReturn && hours >= d.Hours - 1e-9)) return false;
            if (hours + earlier < window.From - 1e-9) return false;
            var hits = d.Windows.Where(v => !v.Observed && v.Dropped is not null).ToList();
            // A single real item is evidence even when the simulated mean stack is larger.
            return hits.All(v => hours + earlier >= v.From - 1e-9)
                && hits.GroupBy(v => v.Dropped!).All(g => Gained(g.Key) >= g.Count());
        }

        while (plan.Choices.Count > 0)
        {
            // A hit can arrive anywhere inside the window. Several windows may have passed
            // since the last save. Prefer a witnessed hit to an inferred miss, and spend its
            // evidence just once even when the next decision watches the same item.
            var choice = plan.Choices.Where(Possible)
                .OrderByDescending(d => d.Windows.Count(v => v.Dropped is not null))
                .ThenByDescending(d => d.Windows.LastOrDefault(v => v.Dropped is not null)?.From)
                .FirstOrDefault();
            if (choice is null) break;
            bool hit = choice.Windows.Any(v => v.Dropped is not null);
            if (!hit && choice.Windows.SelectMany(v => v.Items).Any(item => Gained(item) >= 1)) break;
            if (choice.OnReturn && hours < choice.Hours - 1e-9 && spent.Offline <= 0)
            {
                // Preserve evidence through another save in the gap, even if the
                // activity has stalled and cannot produce another watched event.
                var pending = choice.Windows.Where(v => v.Observed || v.Dropped is not null || v.Until <= hours)
                    .Select(v => v with { From = 0, Until = 0, Observed = true }).ToImmutableList();
                return new ForkObservation(plan, taken, pending);
            }
            if (!hit && !choice.OnReturn && !Closed(choice)) break;
            // A subsequent window can start sooner than forecast. The parent drop
            // could have arrived at the start of its window, before the simulated mean.
            if (choice.OnReturn) earlier = Math.Max(0, choice.Hours - hours);
            else if (hit) earlier += choice.Hours - choice.Windows[^1].From;
            else earlier = Math.Max(earlier, choice.Hours - hours);
            foreach (var v in choice.Windows)
                if (!v.Observed && v.Dropped is { } item) used[item] = used.GetValueOrDefault(item) + 1;
            taken.Add(choice);
            plan = plan.After(choice);
        }
        return new ForkObservation(plan, taken, []);
    }
}
