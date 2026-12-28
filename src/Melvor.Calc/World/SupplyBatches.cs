// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>Time to the same goal at the selected luck level and changes of active work in each example.</summary>
public sealed record SupplyBatchComparison(int OriginalSwitches, int GroupedSwitches, double OriginalHours, double GroupedHours);

/// <summary>Compare supply policies on the winning route. Nothing is moved in a finished timeline.</summary>
public static class SupplyBatches
{
    // Use the same share as Following. During the initial solve no one has started
    // the old route, so the short-horizon minimum for abandoning a plan doesn't apply.
    internal static bool Prefer(SupplyBatchComparison pair) =>
        pair.GroupedSwitches < pair.OriginalSwitches && pair.OriginalHours > 0 && pair.GroupedHours > 0 &&
        double.IsFinite(pair.OriginalHours) && double.IsFinite(pair.GroupedHours) &&
        pair.GroupedHours <= pair.OriginalHours * (1 + TrackerOptions.DefaultDelta);

    // A level, a stock counter or a different reason for making the same
    // item can split a row without asking the player to change activity.
    internal static (int Switches, bool Repeated) Count(WorldRun run)
    {
        var seen = new HashSet<(string Skill, string Row)>();
        WorldStretch? previous = null;
        int switches = 0;
        bool repeated = false;
        foreach (var s in run.Stretches)
        {
            if (s.RowId is null || s.Hours <= 0) continue;
            if (previous is not null)
            {
                if (previous.Skill == s.Skill && previous.RowId == s.RowId && previous.Variant == s.Variant &&
                    previous.FightLoadout == s.FightLoadout && previous.HuntMethod == s.HuntMethod && previous.Meal == s.Meal) continue;
                switches++;
            }
            if (!seen.Add((s.Skill, s.RowId)) && (s.SupplyItem is not null || s.Ingredients?.Count > 0)) repeated = true;
            previous = s;
        }
        return (switches, repeated);
    }

    public static (SearchResult Search, SearchOptions Options) Compare(SearchResult search, WorldSnapshot start,
        IWorldRates rates, IUpgradeSource upgrades, string key, WorldGoal goal, IActivityPolicy policy, SearchOptions options)
    {
        var loop = options.Loop;
        if (!loop.HasSuppliers || loop.GroupRefills || loop.CraftOrders is not null || loop.FitSuppliesToHorizon || loop.Away.Count > 0 ||
            !double.IsFinite(search.BestScore) || search.BestScore <= 0 || search.WindowExample is not null ||
            search.Tree is { } prior && (options.Odds is null || prior.LootIncomplete || prior.Leaves.Any(l => l.Decisions.Count > 0)))
            return (search, options);
        var original = search.Timeline;
        if (!original.Reached || Count(original) is not (var before, true)) return (search, options);

        // Try the usual refill first. Only try a longer order if the same
        // main recipe still alternates with its suppliers on the best route.
        var grouped = loop with { GroupRefills = true };
        var chosen = Replay(grouped);
        int attempts = 1;
        if (loop.WholeActions && goal is WorldGoal.Xp { Work: null, FastestXp: false } xp && !goal.TrainsCombat &&
            Orders((chosen ?? search).Timeline, key, xp.Skill) is { Count: > 0 } orders)
        {
            var extended = (chosen is null ? loop : grouped) with { CraftOrders = orders };
            attempts++;
            if (Replay(extended) is { } alternative &&
                (chosen is null || alternative.Batching!.GroupedSwitches < chosen.Batching!.GroupedSwitches))
                (chosen, grouped) = (alternative, extended);
        }
        return ((chosen ?? search) with { Evaluated = search.Evaluated + attempts },
            chosen is null ? options : options with { Loop = grouped });

        // Each candidate must pass the same checks against the original plan.
        // Never stack the time allowance across successive replays.
        SearchResult? Replay(LoopOptions candidate)
        {
            options.Fork.Cancellation.ThrowIfCancellationRequested();
            var (run, points) = HorizonSearch.Evaluate(start, rates, upgrades, key, goal, policy.Branch(), search.Steps, candidate);
            if (search.Tree is null && !run.Reached) return null;
            // Keep scripted upgrades at their original decision points. A different
            // opening or branch needs its own search and explanations.
            // Regrouping adds the same durations in a different order.
            if (search.Choices.Any(c => c.Hours > 0 && !points.Any(p => Math.Abs(p - c.Hours) <= 1e-9))) return null;

            BranchTree? tree = null;
            if (options.Odds is { } odds && (search.Tree is not null || run.Stretches.Any(s =>
                    WorldCombat.DropOf(s.Skill) is not null || s.Skill == WorldSims.Thieving && s.StockTarget.HasValue)))
            {
                var follow = HorizonSearch.Follow(search.Steps, policy.Branch(), upgrades, rates.SkillEntity(key)!);
                tree = ForkLoop.Run(start, rates, odds, key, goal, follow, candidate, options.Fork);
                if (tree.LootIncomplete || tree.OutOfTime || tree.ReachedChance + 1e-12 < (search.Tree?.ReachedChance ?? 1))
                    return null;
            }
            var example = tree?.ExampleAt(options.Luck) ?? run;
            double hours = tree?.HoursAt(options.Luck) ?? run.Hours;
            var comparison = new SupplyBatchComparison(before, Count(example).Switches, search.BestScore, hours);
            if (!example.Reached || !Prefer(comparison)) return null;
            // Fewer clicks cannot justify introducing a fight with observed deaths.
            if (example.Stretches.Any(s => s.DeathsPerHour > 0) && !original.Stretches.Any(s => s.DeathsPerHour > 0))
                return null;

            return search with
            {
                Best = run, BestScore = hours, Tree = tree, SelectedLuck = options.Luck, Batching = comparison,
                Choices = [.. search.Choices.Select(c => c with { SavesHours = c.SavesHours + (search.BestScore - hours) })],
            };
        }
    }

    internal sealed record CraftOrder(string Row, string? Variant, double FromXp, double ToXp, bool Repeated);

    // Bound orders by earned XP, including any from making ingredients in
    // this skill. A recipe can change in the middle of a level. Keep the
    // intervening recipes too, so early stock cannot displace them.
    private static List<CraftOrder> Orders(WorldRun run, string key, string entity)
    {
        var orders = new List<CraftOrder>();
        double xp = run.Start.Xp.GetValueOrDefault(entity).Value, from = xp;
        bool gathering = false;
        foreach (var s in run.Stretches)
        {
            if (s.RowId is null || s.Hours <= 0) continue;
            if (s.Skill == key) xp += s.Hours * s.XpPerHour;
            if (s.SupplyItem is not null)
            {
                gathering = true;
                continue;
            }
            if (s.Skill == key && s.Ingredients is { Count: > 0 } && xp > from)
            {
                if (orders.Count > 0 && orders[^1] is var prior && prior.Row == s.RowId && prior.Variant == s.Variant && prior.ToXp == from)
                {
                    orders[^1] = prior with { ToXp = xp, Repeated = prior.Repeated || gathering };
                }
                else orders.Add(new(s.RowId, s.Variant, from, xp, false));
            }
            from = xp;
            gathering = false;
        }
        return orders.Any(o => o.Repeated) ? orders : [];
    }
}
