// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>A watched activity between two events. A null drop means the whole window elapsed without one.</summary>
public sealed record DropWindow(double From, double Until, string RowId, string Name, string? Variant,
    IReadOnlyList<string> Items, string? Dropped)
{
    // Evidence from a save during a gap. The next decision is still at the return.
    internal bool Observed { get; init; }
}

/// <summary>One decision after observing some drops or the end of their windows, possibly upon returning online.</summary>
public sealed record ForkDecision(double Hours, IReadOnlyList<DropWindow> Windows, IReadOnlyList<SearchStep> Steps, bool Changed,
    double RemainingHours, bool OnReturn, WorldStretch? Next)
{
    public SearchStep Step => Steps.FirstOrDefault() ?? SearchStep.Same;
    internal IReadOnlyList<WorldEvent> Cause { get; init; } = [];
}

/// <summary>
/// A choice compares alternative continuations of the same state. Each alternative has its own leaves
/// with the same incoming probability. Resolve the last choices first, so an earlier choice compares
/// distributions that already include the best response to each subsequent observation (§4.8).
/// </summary>
internal sealed class ForkChoices(IWorldRates rates, IUpgradeSource upgrades, SearchOptions options, Func<bool> expired)
{
    internal sealed record Trial(IReadOnlyList<SearchStep> Steps, List<BranchLeaf> Leaves);
    private sealed record Decision(List<BranchLeaf> Parent, IReadOnlyList<DropWindow> Windows, double At, List<Trial> Trials,
        IReadOnlyList<WorldEvent> Cause, bool Changed = false);
    private readonly List<Decision> _decisions = [];

    public bool Expired => expired();
    public bool CanChoose(int depth) => depth < options.MaxDepth && options.Beam > 1 && !Expired;

    /// <summary>The unchanged script always has a place. A replacement starts with one chosen action, then the default policy.</summary>
    public List<Trial> Expand(EventLoop.Runner r, Choice c, List<BranchLeaf> parent, IReadOnlyList<DropWindow> windows, int room)
    {
        var incumbent = Priced(HorizonSearch.PendingSteps(r.Policy), r);
        var trials = new List<Trial> { new(incumbent, []) };
        var current = incumbent.FirstOrDefault() ?? SearchStep.Same;
        var fallback = HorizonSearch.Fallback(r.Policy);
        foreach (var step in Candidates(c, r.Goal, r.Entity!, current, windows, fallback).Take(Math.Min(options.Beam - 1, room)))
            trials.Add(new Trial([step], []));
        _decisions.Add(new Decision(parent, windows, r.T, trials, c.Cause));
        return trials;
    }

    // Re-score a recorded choice without generating alternatives. Its detour and the rows
    // after it depend on the inventory and equipment the player actually has now.
    public Trial Replay(EventLoop.Runner r, Choice c, List<BranchLeaf> parent, IReadOnlyList<DropWindow> windows, ForkDecision choice)
    {
        var trial = new Trial(Priced(choice.Steps, r), []);
        _decisions.Add(new Decision(parent, windows, r.T, [trial], c.Cause, choice.Changed));
        return trial;
    }

    private IReadOnlyList<SearchStep> Priced(IReadOnlyList<SearchStep> steps, EventLoop.Runner r) =>
        steps.FirstOrDefault() is SearchStep.Buy buy
            ? [buy.At(r.S, upgrades, r.Entity!) ?? SearchStep.Same, .. steps.Skip(1)] : steps;

    public IActivityPolicy Follow(Trial trial, EventLoop.Runner r) =>
        HorizonSearch.Follow(trial.Steps, HorizonSearch.Fallback(r.Policy), upgrades, r.Entity!);

    private IEnumerable<SearchStep> Candidates(Choice c, WorldGoal goal, string entity, SearchStep incumbent,
        IReadOnlyList<DropWindow> windows, IActivityPolicy fallback)
    {
        if (incumbent is not SearchStep.Default) yield return SearchStep.Same;
        var pick = fallback.Choose(c);
        bool Feasible(PlanRow row) => row.Unlocked && row.Costs.All(p => p.Value <= 0 || options.Loop.IsFree?.Invoke(p.Key) == true
            || c.World.Bank.GetValueOrDefault(p.Key).Value > 1e-9 || c.SupplyHours(row, p.Key) is not null);
        // Use the unstripped production rates when ranking rows for a goal whose item is itself watched.
        var rows = goal is WorldGoal.Made ? rates.Rows(c.World, c.Skill) : c.Rows;
        double Rate(PlanRow row) => HorizonSearch.GoalRate(goal, row, entity);
        var activities = rows.Where(r => Feasible(r) && Rate(r) > 0 && (r.RowId != pick?.RowId || r.Variant != pick.Variant)
                && !(incumbent is SearchStep.Run run && run.RowId == r.RowId && run.Variant == r.Variant))
            .OrderByDescending(Rate).Take(options.TopRows).ToList();

        // Price every upgrade from this child's actual bank. Give the purchases affected by the
        // observation first access to the beam, including when a miss leaves a priced detour.
        var watched = windows.SelectMany(w => w.Items).ToHashSet(StringComparer.Ordinal);
        var buys = new List<SearchStep.Buy>();
        if (options.TopUpgrades > 0 && !expired())
        {
            foreach (var u in upgrades.Available(c.World, entity)
                .OrderByDescending(u => u.Items.Keys.Any(watched.Contains))
                .ThenBy(u => u.WorkHours).ThenBy(u => u.Id, StringComparer.Ordinal))
            {
                if (expired() || buys.Count >= options.TopUpgrades) break;
                if (incumbent is SearchStep.Buy b && b.Upgrade.Id == u.Id) continue;
                if (options.Price(c.World, u) is not { } hours || hours + c.Hours >= options.Loop.HorizonHours) continue;
                buys.Add(options.Buy(c.World, u, hours));
            }
        }
        // Interleave the two kinds of choice so that an assortment of gear cannot crowd out switching rows.
        for (int i = 0; i < Math.Max(buys.Count, activities.Count) && !expired(); i++)
        {
            if (i < buys.Count) yield return buys[i];
            if (i < activities.Count)
            {
                var r = activities[i];
                yield return new SearchStep.Run(r.RowId, r.Variant, r.Name);
            }
        }
    }

    /// <summary>Exclude elapsed time and its variance from the luck threshold at this observed state.</summary>
    private double Score(Trial trial, Decision decision)
    {
        double mass = trial.Leaves.Sum(l => l.Probability);
        if (!(mass > 0)) throw new InvalidOperationException("A fork continuation has no probability.");
        var reached = trial.Leaves.Where(l => l.Run.Reached).ToList();
        double chance = reached.Sum(l => l.Probability) / mass;
        double p = options.Luck.Quantile();
        if (chance < p - 1e-12) return double.PositiveInfinity;
        var distribution = TimeDist.Mix(reached.Select(l =>
        {
            double known = l.Path.Where(f => f.Hours <= decision.At).Sum(f => f.TimeVariance);
            return (l.Probability, new TimeDist(Math.Max(0, l.Time.Mean - decision.At), Math.Max(0, l.Time.Variance - known)));
        }));
        return distribution.Quantile(Math.Min(p / chance, 1 - 1e-12));
    }

    public void Resolve()
    {
        for (int i = _decisions.Count - 1; i >= 0; i--)
        {
            var d = _decisions[i];
            var winner = d.Trials[0];
            double score = Score(winner, d);
            foreach (var alternative in d.Trials.Skip(1))
            {
                double hours = Score(alternative, d);
                if (hours >= score - 1e-9) continue;
                score = hours;
                winner = alternative;
            }
            var next = winner.Leaves.SelectMany(l => l.Run.Stretches).FirstOrDefault(s => s.Running && s.From >= d.At - 1e-9);
            var choice = new ForkDecision(d.At, d.Windows, winner.Steps, d.Changed || winner != d.Trials[0], score,
                d.Cause.Any(e => e is SessionStarts), next) { Cause = d.Cause };
            foreach (var leaf in winner.Leaves)
                d.Parent.Add(leaf with { Decisions = [choice, .. leaf.Decisions] });
        }
    }
}
