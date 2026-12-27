// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Calc.World;

namespace Melvor.Core.Tests;

/// <summary>Joint combat targets on the event core (EVENT_WORLD_MODEL Phase 4d) and Gate 5 against <see cref="CombatSchedule.Solve"/>.</summary>
public class CombatLoopTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

    private static CombatTarget Kills(string id, double need, params string[] enemies) =>
        new(id, need, "kills", enemies.ToHashSet(StringComparer.Ordinal), null, null);

    private static CombatConfig Fight(string enemy, double kph, string? style = null) =>
        new($"{enemy}|{style}", enemy, style, null, null, kph, kph * 10, 0, 0);

    private static WorldSnapshot World => new() { Time = T0 };

    private static void SameAsSolve(IReadOnlyList<CombatTarget> targets, IReadOnlyList<CombatConfig> configs, CombatRun run)
    {
        var plan = CombatSchedule.Solve(targets, configs);
        var blocks = run.Blocks();
        Assert.Equal(plan.Blocks.Select(b => b.Config.Key), blocks.Select(b => b.Config.Key));
        foreach (var (a, b) in plan.Blocks.Zip(blocks))
        {
            Assert.Equal(a.Hours, b.Hours, 9);
            Assert.Equal(a.Advances.Keys.Order(StringComparer.Ordinal), b.Advances.Keys.Order(StringComparer.Ordinal));
            foreach (var (g, v) in a.Advances) Assert.Equal(v, b.Advances[g], 6);
        }
        Assert.Equal(plan.Unreachable, run.Unreachable);
        Assert.Equal(plan.Blocks.Sum(b => b.Hours), run.Hours, 9);
    }

    // A shared enemy first (it counts for both), then what is left of the other; each completion is a decision.
    [Fact]
    public void Joint_targets_take_the_shared_fight_first()
    {
        var targets = new[] { Kills("a", 100, "cow", "chicken"), Kills("b", 50, "cow", "goblin") };
        var configs = new[] { Fight("cow", 50), Fight("chicken", 100), Fight("goblin", 40) };
        var run = CombatLoop.Run(World, targets, configs, new GreedyCombatPolicy());
        Assert.True(run.Reached);
        // cow: 50/h counts for a (50/100) and b (50/50): 1.5, above chicken (1) and goblin (0.8); b done after 1 h; then
        // chicken for the 50 a still needs (0.5 h).
        Assert.Equal(["cow|", "chicken|"], run.Stretches.Select(s => s.Config.Key));
        Assert.Equal(1.5, run.Hours, 9);
        var done = run.Events.Where(e => e.Event is TargetComplete).Select(e => (((TargetComplete)e.Event).GoalId, e.Hours)).ToList();
        Assert.Equal([("b", 1.0), ("a", 1.5)], done);
        Assert.Equal(EventKind.Decision, run.Events[0].Event.Kind);
        Assert.IsType<GoalReached>(run.Events[^1].Event);
        SameAsSolve(targets, configs, run);
    }

    // A target no fight advances is reported, the rest are still met; Reached is false.
    [Fact]
    public void Unreachable_targets_are_reported()
    {
        var targets = new[] { Kills("a", 10, "cow"), Kills("z", 5, "dragon") };
        var run = CombatLoop.Run(World, targets, [Fight("cow", 10)], new GreedyCombatPolicy());
        Assert.Equal(["z"], run.Unreachable);
        Assert.False(run.Reached);
        Assert.Equal(1, run.Hours, 9);
    }

    /// <summary>A lane that fires every <paramref name="every"/> hours and changes nothing combat reads.</summary>
    private sealed class Tick(double every) : ILane
    {
        private int _n;
        public string Id => "tick";
        public (double At, LaneEvent Event)? Next(LaneView view) => ((_n + 1) * every, new Ping());
        public LaneOutcome Fire(LaneEvent e, LaneView view)
        {
            _n++;
            return LaneOutcome.Same(view.World);
        }

        private sealed record Ping() : LaneEvent("tick")
        {
            public override EventKind Kind => EventKind.RateChange;
        }
    }

    // Lanes beside the fights fire their events, and the fights' blocks are unchanged (Gate 3 for combat).
    [Fact]
    public void Lanes_run_beside_without_changing_the_fights()
    {
        var targets = new[] { Kills("a", 100, "cow", "chicken"), Kills("b", 50, "cow", "goblin") };
        var configs = new[] { Fight("cow", 50), Fight("chicken", 100), Fight("goblin", 40) };
        var run = CombatLoop.Run(World, targets, configs, new GreedyCombatPolicy(), new LoopOptions { Lanes = [new Tick(0.3)] });
        Assert.Equal(5, run.Events.Count(e => e.Event is LaneEvent));
        Assert.Equal(2, run.Stretches.Count); // split by lane events, joined again
        SameAsSolve(targets, configs, run);
    }

    // Gate 5: on random instances (overlapping enemy sets, styles, measures, factors) the run's fights, hours and
    // advances equal CombatSchedule.Solve's blocks.
    [Fact]
    public void Gate5_matches_the_joint_schedule_on_random_instances()
    {
        var rng = new Random(20261220);
        string[] enemies = ["e0", "e1", "e2", "e3", "e4", "e5"];
        string?[] styles = [null, "melee", "ranged"];
        string[] measures = ["kills", "damage", "hits", "evades"];
        for (int n = 0; n < 300; n++)
        {
            var targets = Enumerable.Range(0, rng.Next(1, 6)).Select(i => new CombatTarget($"g{i}", rng.Next(1, 500), measures[rng.Next(measures.Length)],
                enemies.Where(_ => rng.NextDouble() < 0.4).DefaultIfEmpty(enemies[rng.Next(enemies.Length)]).ToHashSet(StringComparer.Ordinal),
                styles[rng.Next(styles.Length)], null)).ToList();
            var configs = Enumerable.Range(0, rng.Next(1, 10)).Select(i =>
            {
                string e = enemies[rng.Next(enemies.Length)];
                var style = styles[rng.Next(styles.Length)];
                return new CombatConfig($"c{i}|{e}|{style}", e, style, null, null, rng.NextDouble() * 100, rng.NextDouble() * 1000,
                    rng.NextDouble() * 50, rng.NextDouble() * 20, rng.NextDouble() < 0.3 ? rng.NextDouble() : 1);
            }).ToList();
            var run = CombatLoop.Run(World, targets, configs, new GreedyCombatPolicy());
            SameAsSolve(targets, configs, run);
        }
    }

    // The horizon cuts the run: the fight's counters advance to it and the run is not reached.
    [Fact]
    public void Horizon_stops_the_run()
    {
        var run = CombatLoop.Run(World, [Kills("a", 100, "cow")], [Fight("cow", 10)], new GreedyCombatPolicy(), new LoopOptions { HorizonHours = 4 });
        Assert.False(run.Reached);
        Assert.Equal(60, run.Left["a"], 9);
        Assert.Equal(4, run.Hours, 9);
    }
}
