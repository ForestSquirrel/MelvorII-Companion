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

/// <summary>
/// Joint combat targets on the event core (EVENT_WORLD_MODEL Phase 4d): one fight at a time, each target a counter
/// advancing at the fight's rate for its measure; a target reaching its count fires <see cref="TargetComplete"/> (a
/// decision: the policy picks again), all of them <see cref="GoalReached"/>. Lanes (farming, ranching) run beside on
/// their own clocks. The fights' own effects on the world (XP, loot, supplies) are not applied here yet: only the
/// counters advance.
/// </summary>
public static class CombatLoop
{
    private const double TieTolerance = 1e-9;
    public const string GoalName = "combat";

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
            foreach (var e in batch)
            {
                switch (e)
                {
                    case TargetComplete tc:
                        left[tc.GoalId] = 0;
                        events.Add(new TimedEvent(t, e, none));
                        break;
                    case LaneEvent le when lanes.TryGetValue(le.Lane, out var lane):
                        var outcome = lane.Fire(le, new LaneView(s, t, start.Time, true));
                        s = outcome.World;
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
