// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>What a combat policy is asked: the state, the run hour, the targets, what each still needs, and why now.</summary>
public sealed record CombatChoice(WorldSnapshot World, double Hours, IReadOnlyList<CombatTarget> Targets, IReadOnlyDictionary<string, double> Left,
    IReadOnlyList<CombatConfig> Configs, CombatConfig? Current, IReadOnlyList<WorldEvent> Cause);

/// <summary>Chooses the fight for joint combat targets.</summary>
public interface ICombatPolicy
{
    CombatConfig? Choose(CombatChoice choice);
}

/// <summary>Today's planner's joint schedule: <see cref="CombatSchedule.Pick"/>, the greedy covering step.</summary>
public sealed class GreedyCombatPolicy : ICombatPolicy
{
    public CombatConfig? Choose(CombatChoice c) => CombatSchedule.Pick(c.Targets, c.Left, c.Configs)?.Config;
}

/// <summary>One fight's time in a combat run and what it advanced per goal id (in each goal's measure).</summary>
public sealed record CombatStretch(CombatConfig Config, double From, double To, IReadOnlyDictionary<string, double> Advances)
{
    public double Hours => To - From;
}

/// <summary>A combat run: end state, the fights in order, events, the targets no fight advances, and whether all were met.</summary>
public sealed record CombatRun(WorldSnapshot End, IReadOnlyList<CombatStretch> Stretches, IReadOnlyList<TimedEvent> Events,
    IReadOnlyList<string> Unreachable, IReadOnlyDictionary<string, double> Left, bool Reached, double Hours)
{
    /// <summary>Hours and advances per fight, in the order each first ran (the shape of <see cref="CombatSchedule.Solve"/>'s blocks).</summary>
    public IReadOnlyList<CombatBlock> Blocks()
    {
        var order = new List<CombatConfig>();
        var hours = new Dictionary<string, double>(StringComparer.Ordinal);
        var adv = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var s in Stretches)
        {
            if (!hours.ContainsKey(s.Config.Key))
            {
                order.Add(s.Config);
                adv[s.Config.Key] = new Dictionary<string, double>(StringComparer.Ordinal);
            }
            hours[s.Config.Key] = hours.GetValueOrDefault(s.Config.Key) + s.Hours;
            foreach (var (g, a) in s.Advances) adv[s.Config.Key][g] = adv[s.Config.Key].GetValueOrDefault(g) + a;
        }
        return order.Select(c => new CombatBlock(c, hours[c.Key], adv[c.Key])).ToList();
    }
}

/// <summary>The selected goal and steps replay the winning route. The baseline runs the two tasks separately.</summary>
public sealed record PairedFightPlan(PairedFights Goal, SearchResult Search, IReadOnlyList<Alternative> Alternatives,
    bool CanShare, IActivityPolicy Policy);

/// <summary>Joint combat targets. Guild plans use the full event loop for XP, loot, supplies and the task counters.</summary>
public static class CombatLoop
{
    private const double TieTolerance = 1e-9;
    public const string GoalName = "combat";

    // Choosing an opening fight without prayers does not stop a later supply decision
    // from spending hours gathering bones. Compare the full route under each rule.
    private sealed class LimitPrayers(IActivityPolicy fallback, bool wallet) : IActivityPolicy
    {
        public PlanRow? Choose(Choice c)
        {
            bool Allowed(PlanRow r) => r.FightConfig is null || r.PrayerActivation == 0 ||
                wallet && !EventLoop.MissingPrayer(r, c.World, null) &&
                (!r.Costs.TryGetValue(PrayerRules.Points, out double rate) ||
                 EventLoop.HasInput(c.World, PrayerRules.Points, rate, r.ActionsPerHour, c.WholeActions));
            return fallback.Choose(c with
            {
                Rows = c.Rows.Where(Allowed).ToList(),
                Supplying = c.Supplying is { } held && Allowed(held) ? held : null
            });
        }

        public bool UseOnlyAvailablePrayer => wallet;
        public IActivityPolicy Branch() => new LimitPrayers(fallback.Branch(), wallet);
    }

    public static (SearchResult Search, IReadOnlyList<Alternative> Alternatives, IActivityPolicy Policy) ComparePrayers(
        WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades, string key, WorldGoal goal,
        IReadOnlyList<PlanRow> rows, LoopOptions options, SearchResult search, IReadOnlyList<Alternative> alternatives,
        IActivityPolicy fallback, CancellationToken cancel)
    {
        if (options.IsFree?.Invoke(PrayerRules.Points) == true ||
            !rows.Any(r => r.Unlocked && r.PrayerActivation > 0) || !rows.Any(r => r.Unlocked && r.PrayerActivation == 0) ||
            goal is WorldGoal.Combat { Target.MinPrayerCost: > 0 } ||
            goal is PairedFights pair && pair.Tasks.Any(t => t.Target.MinPrayerCost > 0))
            return (search, alternatives, fallback);

        var offers = alternatives.ToList();
        var best = search;
        var policy = fallback;
        foreach (bool wallet in new[] { false, true })
        {
            if (wallet && start.Stock(PrayerRules.Points) <= 0) continue;
            cancel.ThrowIfCancellationRequested();
            var limited = new LimitPrayers(fallback, wallet);
            var run = HorizonSearch.Evaluate(start, rates, upgrades, key, goal, limited, [], options).Run;
            best = best with { Evaluated = best.Evaluated + 1 };
            if (!run.Reached || run.Stretches.FirstOrDefault(s => s.Skill == key && s.EnemyId is not null)
                is not { RowId: { } id, Name: { } name } first) continue;
            string rule = wallet ? "Use only available Prayer Points" : "Keep prayers off throughout";
            var step = new SearchStep.Run(id, first.Variant, name);
            offers.Add(new Alternative(step, $"{name} · {rule}", run.Hours, true, null));
            if (run.Hours >= best.BestScore - TieTolerance) continue;
            policy = limited;
            best = best with
            {
                Best = run, BestScore = run.Hours, Steps = [],
                Choices = [new PlannedChoice(0, step, rule, search.BaselineScore - run.Hours)]
            };
        }
        return (best, offers, policy);
    }

    /// <summary>
    /// Compare shared credit with doing the tasks one at a time in either order. Each comparison starts
    /// with the same inventory and uses one continuous run, including time making supplies between fights.
    /// </summary>
    public static PairedFightPlan PlanPair(WorldSnapshot start, IWorldRates rates, string key, PairedFights goal,
        SearchOptions options, CancellationToken cancel = default)
    {
        var policy = new RunnablePolicy(options.Loop.IsFree);
        var upgrades = new AnyUpgrades();
        var initial = goal.Begin(start);
        var rows = goal.Fights(rates, initial);
        bool shared = rows.Any(r => goal.Rates(initial, r).Count() > 1);
        var opts = options with { TopRows = Math.Max(options.TopRows, rows.Count), Budget = options.Budget / 2 };
        var best = HorizonSearch.Solve(start, rates, upgrades, key, goal, policy, opts);
        cancel.ThrowIfCancellationRequested();
        var alternatives = HorizonSearch.Alternatives(initial, rates, upgrades, key, goal, policy, opts, rows.Count);
        best = HorizonSearch.IncludeAlternatives(best, alternatives);
        var selected = goal;
        IActivityPolicy selectedPolicy = policy;
        int evaluated = best.Evaluated + alternatives.Count;
        WorldRun? separate = null;
        foreach (bool reverse in new[] { false, true })
        {
            cancel.ThrowIfCancellationRequested();
            var oneAtATime = goal.InOrder(reverse, separate: true);
            var isolated = HorizonSearch.Solve(start, rates, upgrades, key, oneAtATime, policy, opts with { Budget = opts.Budget / 2 });
            var trial = ComparePrayers(start, rates, upgrades, key, oneAtATime, rows, opts.Loop, isolated, [], policy, cancel);
            isolated = trial.Search;
            evaluated += isolated.Evaluated;
            if (separate is null || isolated.BestScore < Cost(separate)) separate = isolated.Best;
            if (isolated.BestScore >= best.BestScore - 1e-9) continue;

            // A greedy joint pick can use scarce supplies on the wrong task. Try the cheaper order,
            // but still credit all qualifying events and stop as soon as both counters are full.
            var ordered = goal.InOrder(reverse, separate: false);
            var run = HorizonSearch.Evaluate(start, rates, upgrades, key, ordered, trial.Policy, isolated.Steps, opts.Loop).Run;
            evaluated++;
            if (Cost(run) >= best.BestScore - 1e-9) continue;
            best = best with { Best = run, BestScore = run.Hours, Steps = isolated.Steps, Choices = [] };
            selected = ordered;
            selectedPolicy = trial.Policy;
        }
        best = best with { Baseline = separate!, BaselineScore = Cost(separate!), Evaluated = evaluated };
        var joint = ComparePrayers(start, rates, upgrades, key, goal, rows, opts.Loop, best, alternatives, policy, cancel);
        if (joint.Search.BestScore < best.BestScore) (selected, selectedPolicy) = (goal, joint.Policy);
        return new PairedFightPlan(selected, joint.Search, joint.Alternatives, shared, selectedPolicy);

        static double Cost(WorldRun run) => run.Reached ? run.Hours : double.PositiveInfinity;
    }

    /// <summary>Counter-only reference for comparing the schedule with the original Planner on fixed configurations.</summary>
    public static CombatRun Run(WorldSnapshot start, IReadOnlyList<CombatTarget> targets, IReadOnlyList<CombatConfig> configs, ICombatPolicy policy,
        LoopOptions? options = null)
    {
        var o = options ?? new LoopOptions();
        var left = targets.ToDictionary(t => t.GoalId, t => Math.Max(0, t.Need), StringComparer.Ordinal);
        var unreachable = CombatSchedule.Unreachable(targets, configs);
        foreach (var id in unreachable) left[id] = 0;
        var events = new List<TimedEvent>();
        var stretches = new List<CombatStretch>();
        var none = ImmutableHashSet<WorldInput>.Empty;
        var s = start;
        double t = 0;
        CombatConfig? fight = null;
        IReadOnlyList<WorldEvent> cause = [];
        bool choose = true;
        for (int guard = 0; ; guard++)
        {
            if (guard > o.MaxEvents)
            {
                events.Add(new TimedEvent(t, new Stuck("too many events"), none));
                break;
            }
            if (left.Values.All(v => v <= 1e-9))
            {
                events.Add(new TimedEvent(t, new GoalReached(GoalName), none));
                return new CombatRun(s, stretches, events, unreachable, left, unreachable.Count == 0, t);
            }
            if (choose)
            {
                fight = policy.Choose(new CombatChoice(s, t, targets, left, configs, fight, cause));
                choose = false;
            }

            var view = new LaneView(s, t, start.Time, true);
            var due = new List<(double Dt, WorldEvent Event)>();
            if (fight is not null)
                foreach (var g in targets)
                    if (left[g.GoalId] > 1e-9 && CombatSchedule.Rate(fight, g) is var r and > 0)
                        due.Add((left[g.GoalId] / r, new TargetComplete(g.GoalId)));
            var lanes = new Dictionary<string, ILane>(StringComparer.Ordinal);
            foreach (var lane in o.Lanes)
                if (lane.Next(view) is { } next)
                {
                    due.Add((Math.Max(0, next.At - t), next.Event));
                    lanes[lane.Id] = lane;
                }
            if (due.Count == 0)
            {
                events.Add(new TimedEvent(t, new Stuck(fight is null ? "no fight advances the targets left" : $"{fight.Key} advances nothing left"), none));
                break;
            }
            double dt = due.Min(d => d.Dt);
            if (double.IsFinite(o.HorizonHours) && dt > o.HorizonHours - t)
            {
                Fight(fight, o.HorizonHours - t);
                t = o.HorizonHours;
                break;
            }
            var batch = due.Where(d => d.Dt - dt <= TieTolerance * Math.Max(1, dt)).Select(d => d.Event).ToList();
            batch.Sort(WorldEvent.Compare);
            Fight(fight, dt);
            t += dt;
            var fired = new List<WorldEvent>();
            LaneEvent? automatic = null;
            for (int i = 0; i < batch.Count || automatic is not null;)
            {
                var e = automatic ?? batch[i++];
                automatic = null;
                switch (e)
                {
                    case TargetComplete tc:
                        left[tc.GoalId] = 0;
                        events.Add(new TimedEvent(t, e, none));
                        break;
                    case LaneEvent le when lanes.TryGetValue(le.Lane, out var lane):
                        var outcome = lane.Fire(le, new LaneView(s, t, start.Time, true));
                        s = outcome.World;
                        automatic = outcome.Automatic;
                        events.Add(new TimedEvent(t, e, outcome.Touched));
                        break;
                }
                fired.Add(e);
            }
            if (fired.Any(e => e.Kind == EventKind.Decision))
            {
                choose = true;
                cause = fired;
            }
        }
        return new CombatRun(s, stretches, events, unreachable, left, false, t);

        void Fight(CombatConfig? c, double hours)
        {
            if (c is null || hours <= 0) return;
            var adv = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var g in targets)
                if (left[g.GoalId] > 1e-9 && CombatSchedule.Rate(c, g) is var r and > 0)
                {
                    double done = Math.Min(left[g.GoalId], r * hours);
                    left[g.GoalId] -= done;
                    adv[g.GoalId] = done;
                }
            if (stretches.Count > 0 && stretches[^1].Config.Key == c.Key && Math.Abs(stretches[^1].To - t) < 1e-12)
            {
                var last = stretches[^1];
                var merged = new Dictionary<string, double>(last.Advances, StringComparer.Ordinal);
                foreach (var (g, a) in adv) merged[g] = merged.GetValueOrDefault(g) + a;
                stretches[^1] = last with { To = t + hours, Advances = merged };
            }
            else stretches.Add(new CombatStretch(c, t, t + hours, adv));
        }
    }
}
