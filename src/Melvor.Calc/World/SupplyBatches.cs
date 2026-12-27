// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>Time to the same goal at the selected luck level and changes of active work in each example.</summary>
public sealed record SupplyBatchComparison(int OriginalSwitches, int GroupedSwitches, double OriginalHours, double GroupedHours);

/// <summary>Try one additional supply policy on the winning route. Nothing is moved in a finished timeline.</summary>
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
        if (!loop.HasSuppliers || loop.GroupRefills || loop.FitSuppliesToHorizon || loop.Away.Count > 0 ||
            !double.IsFinite(search.BestScore) || search.BestScore <= 0 || search.WindowExample is not null ||
            search.Tree is { } prior && (options.Odds is null || prior.LootIncomplete || prior.Leaves.Any(l => l.Decisions.Count > 0)))
            return (search, options);
        var original = search.Timeline;
        if (!original.Reached || Count(original) is not (var before, true)) return (search, options);

        // Replay the same choices from the same bank. The event loop still pays
        // the first full bill and observes levels, unlocks and other supplies.
        var cancel = options.Fork.Cancellation;
        cancel.ThrowIfCancellationRequested();
        var grouped = loop with { GroupRefills = true };
        var (run, points) = HorizonSearch.Evaluate(start, rates, upgrades, key, goal, policy.Branch(), search.Steps, grouped);
        var tried = search with { Evaluated = search.Evaluated + 1 };
        if (search.Tree is null && !run.Reached) return (tried, options);
        // Keep scripted upgrades at their original decision points. A different
        // opening or branch needs its own search and explanations.
        if (search.Choices.Any(c => c.Hours > 0 && !points.Contains(c.Hours))) return (tried, options);

        BranchTree? tree = null;
        if (options.Odds is { } odds && (search.Tree is not null || run.Stretches.Any(s =>
                WorldCombat.DropOf(s.Skill) is not null || s.Skill == WorldSims.Thieving && s.StockTarget.HasValue)))
        {
            var follow = HorizonSearch.Follow(search.Steps, policy.Branch(), upgrades, rates.SkillEntity(key)!);
            tree = ForkLoop.Run(start, rates, odds, key, goal, follow, grouped, options.Fork);
            if (tree.LootIncomplete || tree.OutOfTime || tree.ReachedChance + 1e-12 < (search.Tree?.ReachedChance ?? 1))
                return (tried, options);
        }
        var example = tree?.ExampleAt(options.Luck) ?? run;
        double hours = tree?.HoursAt(options.Luck) ?? run.Hours;
        var comparison = new SupplyBatchComparison(before, Count(example).Switches, search.BestScore, hours);
        if (!example.Reached || !Prefer(comparison)) return (tried, options);
        // Fewer clicks cannot justify introducing a fight with observed deaths.
        if (example.Stretches.Any(s => s.DeathsPerHour > 0) && !original.Stretches.Any(s => s.DeathsPerHour > 0))
            return (tried, options);

        return (tried with
        {
            Best = run, BestScore = hours, Tree = tree, SelectedLuck = options.Luck, Batching = comparison,
            Choices = [.. search.Choices.Select(c => c with { SavesHours = c.SavesHours + (search.BestScore - hours) })],
        }, options with { Loop = grouped });
    }
}
