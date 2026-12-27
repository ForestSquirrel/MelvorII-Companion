// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;

namespace Melvor.Core.Tests;

public partial class CombatMeasureTests
{
    private const string ManualKey = WorldCombat.PairPrefix + "manual+other";

    private static WorldGoal.Combat Manual(string id, double target, string measure = "kills", string enemy = Enemy) =>
        new(new CombatTarget(id, target, measure, new HashSet<string> { enemy }, null, null, null));

    [Theory]
    [InlineData("kills", 20)]
    [InlineData("damage", 4000)]
    [InlineData("evades", 70)]
    public void Same_enemy_counter_caps_are_independent_and_supplies_match_the_single_Planner_fight(string measure, int count)
    {
        var start = Start(("rune", 60), ("pie", 10));
        var both = new PairedFights(Manual("a", 10), Manual("b", count, measure));
        var fight = Golem with { Costs = D(("rune", 30)), FoodHp = new PlanFoodNeed(100, "pie", 20) };
        var plan = SolvePair(both, start, fight);
        Assert.True(plan.CanShare && both.Trackable);
        var run = plan.Search.Best;
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 7);
        Assert.Empty(start.CombatProgress);
        Assert.Empty(run.End.GuildTasks);
        Assert.Equal(start.Statistics, run.End.Statistics);
        Assert.Equal(10, run.End.CombatProgress["a"]);
        Assert.Equal(count, run.End.CombatProgress["b"]);
        Assert.NotEqual(run.End.Hash, (run.End with { CombatProgress = start.CombatProgress }).Hash);

        var stretches = run.Merged();
        Assert.Equal(2, stretches.Count);
        Assert.Equal(10, stretches[0].CombatAdvances!["a"], 7);
        Assert.Equal(count / 2.0, stretches[0].CombatAdvances!["b"], 7);
        Assert.Equal("b", Assert.Single(stretches[1].CombatAdvances!).Key);
        Assert.Equal(count / 2.0, stretches[1].CombatAdvances!["b"], 7);

        var planner = new Planner(new Rates(fight), D(), D(("rune", 60), ("pie", 10)));
        var step = Assert.Single(planner.Run([new KillGoal("one", [Enemy], count, null, null, measure == "damage", null)
            { Evades = measure == "evades" }]).Steps);
        Assert.True(step.Reached);
        Assert.Equal(step.Hours, run.Hours, 7);
        Assert.Equal(step.Kills, stretches.Sum(x => x.Actions), 7);
        Assert.Equal(step.Produced["ore"], run.End.Bank["ore"].Value, 7);
        foreach (var item in new[] { "rune", "pie" })
            Assert.Equal(step.Consumed[item], stretches.Sum(x => x.Costs[item]), 7);
        foreach (var xp in step.Skills) Assert.Equal(xp.XpGained, run.End.Xp[xp.Skill].Value, 7);
    }

    [Fact]
    public void Different_enemies_require_a_switch_and_never_advance_the_other_counter()
    {
        var bat = Golem with { EnemyId = Bat, Name = "Bat", EvadesPerHour = 35 };
        var goal = new PairedFights(Manual("a", 10), Manual("b", 35, "evades", Bat));
        var plan = SolvePair(goal, Start(), Golem, bat);
        Assert.False(plan.CanShare);
        Assert.True(plan.Search.Best.Reached);
        Assert.Equal(2, plan.Search.Best.Hours, 7);
        foreach (var s in plan.Search.Best.Merged())
            Assert.Equal(s.EnemyId == Bat ? "b" : "a", Assert.Single(s.CombatAdvances!).Key);

        var rates = new PlanRatesWorld(new Rates(Golem, bat));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), ManualKey, goal, new RunnablePolicy());
        var first = Save(0, "EnemyKilled", 230);
        tracker.Adopt(first, []);
        var later = Save(40, "EnemyKilled", 240, Bat, 24);
        var report = tracker.Observe(later);
        Assert.True(report.Replanned);
        Assert.Equal("Bat", report.Next);
        Assert.Equal(1, report.PlanHours, 7);
        Assert.Equal(0, tracker.PairDone!["b"]);
        var done = Save(41, "EnemyKilled", 240, Bat, 24);
        tracker.Observe(done with { World = done.World with
            { Statistics = done.World.Statistics.Add(Combat + "EvadedEnemy|" + Bat, 40) } });
        Assert.True(tracker.Complete);
        Assert.Equal(35, tracker.PairDone!["b"]);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(40)]
    public void Two_manual_goals_keep_the_first_save_as_origin_across_replans(double hour)
    {
        var goal = new PairedFights(Manual("a", 10), Manual("b", 30));
        var tracker = new PlanTracker(new PlanRatesWorld(new Rates(Golem)), new AnyUpgrades(), ManualKey, goal, new RunnablePolicy());
        Assert.Equal(3, tracker.Adopt(Save(0, "EnemyKilled", 100), []).PlanHours, 7);
        var back = Save(hour, "EnemyKilled", 112, offline: Math.Min(24, hour));
        var report = tracker.Observe(back);
        Assert.True(report.Replanned);
        Assert.Equal(1.8, report.PlanHours, 7);
        Assert.Equal(10, tracker.PairDone!["a"]);
        Assert.Equal(12, tracker.PairDone["b"]);
        Assert.False(tracker.Complete);
        Assert.False(tracker.Observe(back).Replanned);
        Assert.Equal(0, tracker.Observe(Save(hour + 2, "EnemyKilled", 141, offline: Math.Min(24, hour))).PlanHours);
        Assert.True(tracker.Complete);
        Assert.Equal(30, tracker.PairDone!["b"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mixed_goals_use_linked_Guild_credit_and_only_new_manual_damage(bool guildFirst)
    {
        var guild = Guild("B", 15, linked: new GuildTaskCounter("A", 5)).Remaining(5);
        var manual = Manual("new", 2000, "damage");
        var goal = guildFirst ? new PairedFights(guild, manual) : new PairedFights(manual, guild);
        var tracker = new PlanTracker(new PlanRatesWorld(new Rates(Golem)), new AnyUpgrades(), ManualKey, goal, new RunnablePolicy());
        Observation At(double hour, double damage, double absolute)
        {
            var obs = Save(hour, "DamageDealtToEnemy", damage, offline: Math.Min(24, hour));
            return obs with { World = obs.World with
            {
                GuildTasks = obs.World.GuildTasks.Add("A", new(5, true, false)).Add("B", new(absolute, false, false)),
            } };
        }
        var first = At(0, 8000, 0);
        Assert.True(goal.Trackable);
        Assert.Equal(1, tracker.Adopt(first, []).PlanHours, 7);
        Assert.Equal(5, tracker.PairDone!["B"]);
        Assert.Equal(0, tracker.PairDone["new"]);
        var report = tracker.Observe(At(40, 10010, 0));
        Assert.False(tracker.Complete);
        Assert.True(report.Replanned);
        Assert.Equal(1, report.PlanHours, 7);
        Assert.Equal(5, tracker.PairDone!["B"]);
        Assert.Equal(2000, tracker.PairDone["new"]);
        Assert.Equal(0.5, tracker.Observe(At(40.5, 11000, 10)).PlanHours, 7);
        Assert.Equal(10, tracker.PairDone!["B"]);
        tracker.Observe(At(41, 12000, 15));
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void Restricted_manual_goals_are_estimates_even_when_the_other_counter_is_saved()
    {
        foreach (var estimate in new[] { Goal("hits", 24), Goal("kills", 10, Melee), Goal("evades", 35, stance: Stab) })
        {
            var goal = new PairedFights(Guild("other", 10), estimate);
            Assert.False(goal.Trackable);
            var rates = new PlanRatesWorld(new Rates(Golem));
            Assert.True(SolvePair(goal, Start(), rates).Search.Best.Reached);
            var tracker = new PlanTracker(rates, new AnyUpgrades(), ManualKey, goal, new RunnablePolicy());
            Assert.Throws<InvalidOperationException>(() => tracker.Adopt(Save(0, "EnemyKilled", 100), []));
        }
    }

    [Theory]
    [InlineData("kills", "EnemyKilled", 10)]
    [InlineData("damage", "DamageDealtToEnemy", 2000)]
    [InlineData("evades", "EvadedEnemy", 35)]
    public void Enemy_groups_sum_only_new_matching_counters_even_when_away_or_fighting_something_else(string measure, string stat, int rate)
    {
        const string second = "T:Drake";
        var target = new CombatTarget("both", 2 * rate, measure, new HashSet<string> { Enemy, second }, null, null);
        var goal = new WorldGoal.Combat(target);
        var rates = new Rates(Base, Base with { EnemyId = second, Name = "Drake", KillsPerHour = 5, EvadesPerHour = 10 });
        var tracker = new PlanTracker(new PlanRatesWorld(rates), new AnyUpgrades(), WorldCombat.EnemiesPrefix + "both", goal, new RunnablePolicy());
        Observation Both(double hour, double first, double other, string active)
        {
            var save = Save(hour, stat, 700 + first, active, Math.Max(0, hour - .25));
            return save with { World = save.World with
            {
                Statistics = save.World.Statistics.Add(Combat + stat + "|" + second, 1500 + other),
            } };
        }
        var initial = tracker.Adopt(Both(0, 0, 0, Enemy), []);
        Assert.Equal(2, initial.PlanHours, 6);
        Assert.Equal(measure == "kills" ? 20d : (double?)null, tracker.TargetKills);
        Assert.Equal(0, tracker.CombatDone);
        Assert.Contains(rates.Searches, s => s.Enemy == second);
        var off = Both(3, 1, rate - 1, second);
        Assert.Equal(1, tracker.Observe(off).PlanHours, 6);
        Assert.Equal(rate, tracker.CombatDone);
        Assert.Equal(measure == "kills" ? rate : (double?)null, tracker.KillsDone);
        // The helper adds a very large counter on T:Other every hour.
        Assert.Equal(1, tracker.Observe(Both(4, 1, rate - 1, "T:Other")).PlanHours, 6);
        Assert.Equal(rate, tracker.CombatDone);
        Assert.False(tracker.Complete);
        tracker.Observe(Both(5, 1, 3 * rate, second));
        Assert.True(tracker.Complete);
        Assert.Equal(2 * rate, tracker.CombatDone);
    }
}
