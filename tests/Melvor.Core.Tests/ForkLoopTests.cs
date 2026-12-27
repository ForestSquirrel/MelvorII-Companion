// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>Stochastic forks on the event loop (EVENT_WORLD_MODEL Phase 5c) on hand-made rates.</summary>
public class ForkLoopTests
{
    private const string Skill = "S:Skill";

    /// <summary>One row, "dig": <paramref name="xp"/> XP per hour, 10 actions per hour, <paramref name="gems"/> gems per hour.</summary>
    private sealed class Rates(double xp, double gems) : IWorldRates
    {
        public string? SkillEntity(string skillKey) => skillKey == "skill" ? Skill : null;
        public int TechniqueCap(string techniqueId) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey) =>
            [new("dig", "Dig", true, 1, xp, 10, new Dictionary<string, double> { ["gem"] = gems, ["dirt"] = 10 }, new Dictionary<string, double>())];
    }

    private sealed class StubOdds(double quantity = 1, double deaths = 0, TimeDist? deathTime = null) : IWorldOdds
    {
        public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) =>
            new(new Dictionary<string, double> { ["gem"] = quantity }, deaths, DeathTime: deathTime);
    }

    private sealed class Dig : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => c.Rows.FirstOrDefault();
    }

    private static readonly WorldSnapshot Start = new()
    {
        Time = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, new Flow(0)),
    };

    [Fact]
    public void Without_forkable_events_it_is_the_deterministic_run()
    {
        var rates = new Rates(100, 0.5);
        var goal = new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(12));
        var plain = EventLoop.Run(Start, rates, "skill", goal, new Dig());
        var tree = ForkLoop.Run(Start, rates, new StubOdds(), "skill", goal, new Dig());
        var leaf = Assert.Single(tree.Leaves);
        Assert.Equal(1, leaf.Probability);
        Assert.Equal(plain.Hours, leaf.Run.Hours);
        Assert.Equal(plain.Stretches.Select(x => (x.RowId, x.From, x.To, x.FromLevel, x.ToLevel, x.Actions)),
            leaf.Run.Stretches.Select(x => (x.RowId, x.From, x.To, x.FromLevel, x.ToLevel, x.Actions)));
        Assert.Equal(plain.End.Bank["gem"].Value, leaf.Run.End.Bank["gem"].Value);
        Assert.Equal(0, tree.Forks);
    }

    [Fact]
    public void Waiting_for_drops_alone_is_erlang()
    {
        // No XP: nothing deterministic happens, only the drops.
        var tree = ForkLoop.Run(Start, new Rates(0, 0.5), new StubOdds(), "skill", new WorldGoal.Made("gem", 3), new Dig());
        var leaf = Assert.Single(tree.Leaves);
        Assert.True(leaf.Run.Reached);
        Assert.Equal(3, leaf.Path.Count);
        Assert.All(leaf.Path, f => Assert.IsType<RareDrop>(f.Event));
        Assert.Equal(6, tree.Time.Mean, 9);
        Assert.Equal(12, tree.Time.Variance, 9);
        foreach (LuckLevel level in Enum.GetValues<LuckLevel>())
            Assert.Equal(Erlang.Quantile(3, 0.5, level.Quantile()), tree.HoursAt(level), 6);
        Assert.Equal(3, leaf.Run.End.Bank["gem"].Value);
    }

    [Fact]
    public void A_drop_of_several_items_arrives_less_often()
    {
        // 1 gem an hour in drops of 2: a drop every 2 hours; 4 gems are 2 drops.
        var tree = ForkLoop.Run(Start, new Rates(0, 1), new StubOdds(quantity: 2), "skill", new WorldGoal.Made("gem", 4), new Dig());
        Assert.Equal(Erlang.Dist(2, 0.5).Mean, tree.Time.Mean, 9);
        Assert.Equal(Erlang.Dist(2, 0.5).Variance, tree.Time.Variance, 9);
    }

    [Fact]
    public void Forks_at_deterministic_events_keep_the_mean_and_all_the_probability()
    {
        // Level-ups every hour or so split the waiting; the mean time to 3 drops at 0.5 an hour is still 6 h.
        var tree = ForkLoop.Run(Start, new Rates(100, 0.5), new StubOdds(), "skill", new WorldGoal.Made("gem", 3), new Dig(),
            fork: new ForkOptions { Epsilon = 1e-4, MaxDepth = 10 });
        Assert.Equal(1, tree.TotalProbability, 9);
        Assert.Equal(1, tree.ReachedChance, 9);
        Assert.True(tree.Forks > 3);
        Assert.Equal(6, tree.Time.Mean, 6);
        // The variance is approximate (arrival variances added along each path), close to Erlang's 12.
        Assert.InRange(tree.Time.Variance, 12 * 0.85, 12 * 1.15);
        Assert.InRange(tree.HoursAt(LuckLevel.Practical), Erlang.Quantile(3, 0.5, 0.84) * 0.95, Erlang.Quantile(3, 0.5, 0.84) * 1.05);
        // Each leaf holds exactly the gems it dropped.
        Assert.All(tree.Leaves.Where(l => !l.Folded), l => Assert.Equal(3, l.Run.End.Bank["gem"].Value));
    }

    [Fact]
    public void Size_controls_fold_branches_but_keep_their_probability()
    {
        var opts = new ForkOptions { MaxNodes = 150, Epsilon = 1e-6, MaxDepth = 40 };
        var tree = ForkLoop.Run(Start, new Rates(100, 2), new StubOdds(), "skill", new WorldGoal.Made("gem", 30), new Dig(), fork: opts);
        Assert.InRange(tree.Nodes, 1, opts.MaxNodes);
        Assert.Equal(1, tree.TotalProbability, 9);
        Assert.True(tree.FoldedChance > 0);
        Assert.Equal(1, tree.ReachedChance, 9);
        // Folded branches made the rest from expected flows: the mean stays 15 h.
        Assert.Equal(15, tree.Time.Mean, 6);

        var shallow = ForkLoop.Run(Start, new Rates(100, 2), new StubOdds(), "skill", new WorldGoal.Made("gem", 30), new Dig(),
            fork: new ForkOptions { MaxDepth = 2 });
        Assert.True(shallow.MaxDepth <= 2);
        Assert.Equal(1, shallow.TotalProbability, 9);
        // A folded leaf still carries the Erlang variance of the drops it made from expected flows: 30 drops at 2 an hour, 30/4.
        Assert.InRange(shallow.Time.Variance, 7.5 * 0.9, 7.5 * 1.1);
    }

    [Fact]
    public void A_death_in_a_gap_stops_the_activity_until_the_player_is_back()
    {
        // Away for the first 10 h; 0.2 deaths an hour; 100 XP an hour to 3,000 XP (30 h online).
        var rates = new Rates(100, 0);
        var goal = new WorldGoal.Xp(Skill, 3_000);
        var o = new LoopOptions { Away = [new AwayPeriod(0, 10)] };
        var tree = ForkLoop.Run(Start, rates, new StubOdds(deaths: 0.2), "skill", goal, new Dig(), o);
        Assert.Equal(1, tree.TotalProbability, 9);
        // Expected hours lost: E[(10 − τ)⁺] = 10 − (1 − e^−2)/0.2.
        double lost = 10 - (1 - Math.Exp(-2)) / 0.2;
        Assert.Equal(30 + lost, tree.Time.Mean, 6);
        Assert.Equal(1 - Math.Exp(-2), tree.Leaves.Where(l => l.Path.Any(f => f.Event is Died)).Sum(l => l.Probability), 9);
        // A death branch stands still in the gap after its death, then runs again on return.
        var died = tree.Leaves.First(l => l.Path.Any(f => f.Event is Died));
        double at = died.Path.First(f => f.Event is Died).Hours;
        Assert.Contains(died.Run.Stretches, s => !s.Running && s.From >= at - 1e-9 && s.To <= 10 + 1e-9);
        Assert.All(died.Run.Stretches.Where(s => s.From >= 10 - 1e-9), s => Assert.True(s.Running));
        // Online, no deaths fork.
        Assert.All(tree.Leaves.SelectMany(l => l.Path), f => Assert.True(f.Hours <= 10 + 1e-9));
    }

    [Fact]
    public void A_death_that_wears_health_down_comes_once_per_gap_at_its_measured_time()
    {
        // Death about 4 h (SD 1 h) from full health; away 10 h from the start, so it nearly surely comes in the gap.
        var dt = new TimeDist(4, 1);
        var o = new LoopOptions { Away = [new AwayPeriod(0, 10)] };
        var tree = ForkLoop.Run(Start, new Rates(100, 0), new StubOdds(deathTime: dt), "skill", new WorldGoal.Xp(Skill, 3_000), new Dig(), o);
        Assert.Equal(1, tree.TotalProbability, 9);
        double died = dt.Cdf(10);
        Assert.Equal(died, tree.Leaves.Where(l => l.Path.Any(f => f.Event is Died)).Sum(l => l.Probability), 9);
        Assert.All(tree.Leaves, l => Assert.True(l.Path.Count(f => f.Event is Died) <= 1));
        // Lost hours ≈ 10 − E[D]: the four slices' midpoints average close to the mean of 4.
        Assert.InRange(tree.Time.Mean, 30 + 6 - 0.15, 30 + 6 + 0.15);
        // Each death is at its slice's time and the activity stands still from then to the return.
        foreach (var l in tree.Leaves.Where(l => l.Path.Any(f => f.Event is Died)))
        {
            double at = l.Path.Single(f => f.Event is Died).Hours;
            Assert.Contains(l.Run.Events, e => e.Event is Died && Math.Abs(e.Hours - at) < 1e-9 && e.Deferred);
            Assert.Contains(l.Run.Stretches, x => !x.Running && Math.Abs(x.From - at) < 1e-9 && Math.Abs(x.To - 10) < 1e-9);
        }

        // A short gap: mostly no death at all.
        var shortGap = ForkLoop.Run(Start, new Rates(100, 0), new StubOdds(deathTime: dt), "skill", new WorldGoal.Xp(Skill, 3_000), new Dig(),
            new LoopOptions { Away = [new AwayPeriod(0, 2)] });
        Assert.Equal(1 - dt.Cdf(2), shortGap.Leaves.Where(l => !l.Path.Any()).Sum(l => l.Probability), 9);
    }

    [Fact]
    public void Branches_in_the_same_state_merge()
    {
        // Two watched items, each drop worth nothing to the goal: "a then b" and "b then a" meet only if their times match,
        // so instead check the merge on a clone: same state, same key.
        var rates = new Rates(100, 0.5);
        var r = new EventLoop.Runner(Start, rates, "skill", new WorldGoal.Xp(Skill, 1000), new Dig(), new LoopOptions());
        Assert.Equal(r.StateKey(), r.Clone().StateKey());
        var step = r.Prepare()!;
        var c = r.Clone();
        r.Apply(step);
        Assert.NotEqual(r.StateKey(), c.StateKey());
        c.Apply(step);
        Assert.Equal(r.StateKey(), c.StateKey());
    }
}
