// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldTrainingTests
{
    // Ten kills per hour. Damage yields 6 Ranged XP and 3 HP XP per
    // average kill. The killing blow pays the other 4 and 2 respectively.
    private static PlanRow Armoured(string weapon = Bow, string enemy = Enemy)
    {
        var row = Fight(weapon, 100 / LevelTwo, enemy, side: 50, ammo: "arrows");
        return row with
        {
            Training = row.Training! with
            {
                Run = row.Training!.Run with { XpOnKill = new Dictionary<string, double> { [Ranged] = 4, [Hp] = 2 } },
            },
            Gives = new Dictionary<string, double> { ["bone"] = 20 },
            Earns = new Dictionary<string, double> { [UnitCosts.Gold] = 250 },
        };
    }

    private static WorldSnapshot Quiver => Start with { Bank = Start.Bank.Add("arrows", new Flow(200)) };

    [Theory]
    [InlineData(3, 0.05, 0, 3)]
    [InlineData(6, 0.10, 1, 10)]
    [InlineData(9, 0.10, 1, 10)]
    [InlineData(10, 0.10, 1, 10)]
    [InlineData(13, 0.15, 1, 13)]
    [InlineData(28, 0.30, 3, 30)]
    public void Ranged_training_pays_bonus_XP_and_loot_on_death(double target, double hours, int kills, double xp)
    {
        var run = EventLoop.Run(Quiver, new Rates(_ => [Armoured()]), "ranged", new WorldGoal.Xp(Ranged, target), new RunnablePolicy());
        Assert.True(run.Reached);
        var step = Assert.Single(run.Merged());
        Assert.Equal(hours, run.Hours, 9);
        Assert.Equal(xp, run.End.Xp[Ranged].Value, 9);
        Assert.Equal(xp * 0.5, run.End.Xp[Hp].Value, 9);
        Assert.Equal(xp, step.FightXp![Ranged], 9);
        Assert.Equal(xp * 0.5, step.FightXp[Hp], 9);
        Assert.Equal(xp, step.XpPerHour * step.Hours, 9);
        Assert.Equal(kills, step.Actions);
        Assert.Equal(2 * kills, run.End.Stock("bone"), 9);
        Assert.Equal(25 * kills, step.FightGold, 9);
        Assert.Equal(25 * kills, run.End.Currencies.GetValueOrDefault(UnitCosts.Gold).Value, 9);
        Assert.Equal(200 - 100 * hours, run.End.Stock("arrows"), 9);
        Assert.Null(CombatWindow.For(step)!.Value.Kills);
    }

    [Theory]
    [InlineData(Enemy, null, 0.1, 1, 10)]
    [InlineData(Enemy, "Test:OtherArea", 7d / 60, 0, 7)]
    [InlineData("Test:Treant", null, 7d / 60, 0, 7)]
    public void A_gear_change_preserves_a_partial_kill_only_on_the_same_enemy_in_the_same_area(
        string next, string? area, double hours, int kills, double xp)
    {
        var before = Armoured();
        var after = Armoured(Crossbow, next) with { FightArea = area };
        var rates = new Rates(w => w.Xp[Hp].Value >= LevelTwo ? [after] : [before]);
        // Hitpoints levels halfway through the first enemy, before any kill bonus.
        var start = Quiver with { Xp = Quiver.Xp.SetItem(Hp, new Flow(LevelTwo - 1.5)) };
        var run = EventLoop.Run(start, rates, "ranged", new WorldGoal.Xp(Ranged, 7), new RunnablePolicy());
        Assert.True(run.Reached);
        var plan = run.Merged();
        Assert.Equal(2, plan.Count);
        Assert.Equal(0.05, plan[0].Hours, 9);
        Assert.Equal(0, plan[0].Actions);
        Assert.Equal(3, plan[0].FightXp![Ranged], 9);
        Assert.Equal(Crossbow, plan[1].Variant);
        Assert.Equal(hours, run.Hours, 9);
        Assert.Equal(kills, plan[1].Actions);
        Assert.Equal(2 * kills, run.End.Stock("bone"), 9);
        Assert.Equal(xp, run.End.Xp[Ranged].Value, 9);
        Assert.Equal(xp, plan.Sum(p => p.FightXp![Ranged]), 9);
    }

    private static PlanRow Replenish(string item) =>
        new("make:" + item, item, true, 0, 0, 10, new Dictionary<string, double> { [item] = 150 }, new Dictionary<string, double>());

    [Theory]
    [InlineData(1, 2, 6)]
    [InlineData(14, 1, 4)]
    public void Replenish_ammo_and_potions_together_in_whole_crafts(double potions, int crafts, double remaining)
    {
        var row = Armoured() with { Costs = new Dictionary<string, double> { ["arrows"] = 100, ["potion"] = 100 } };
        var world = Start with { Bank = Start.Bank.Add("arrows", new Flow(1)).Add("potion", new Flow(potions)) };
        var rates = new Rates(_ => [row], Replenish("arrows"), Replenish("potion"));
        var run = EventLoop.Run(world, rates, "ranged", new WorldGoal.Xp(Ranged, 23), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["workshop"] });
        Assert.True(run.Reached);
        var plan = run.Merged();
        Assert.Equal(["make:arrows", "make:potion", row.RowId], plan.Select(x => x.RowId));
        Assert.Equal(2, plan[0].Actions);
        Assert.Equal(crafts, plan[1].Actions);
        Assert.Equal(2, plan[2].Actions);
        Assert.Equal(0.25, plan[2].Hours, 9);
        Assert.Equal(0.45 + 0.1 * crafts, run.Hours, 9);
        Assert.Equal(6, run.End.Stock("arrows"), 9);
        Assert.Equal(remaining, run.End.Stock("potion"), 9);
        Assert.Equal(23, run.End.Xp[Ranged].Value, 9);
    }

    [Fact]
    public void A_short_training_target_that_fits_does_not_trigger_a_refill()
    {
        var world = Start with { Bank = Start.Bank.Add("arrows", new Flow(5)) };
        var rates = new Rates(_ => [Armoured()], Replenish("arrows"));
        var run = EventLoop.Run(world, rates, "ranged", new WorldGoal.Xp(Ranged, 3), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["workshop"] });
        Assert.True(run.Reached);
        Assert.Equal(0.05, run.Hours, 9);
        Assert.Equal(0, Assert.Single(run.Merged()).Actions);
        Assert.Equal(0, run.End.Stock("arrows"), 9);
    }

    [Theory]
    [InlineData(1, Crossbow, 0.625)]
    [InlineData(67, Bow, 0.5)]
    public void One_ready_burial_does_not_make_an_entire_level_free(int bones, string weapon, double hours)
    {
        const string points = PrayerRules.Points;
        var active = WorldCombat.WithPrayers(Fight(), new(14, 8, 1400, 800));
        var world = Start with { Bank = Start.Bank.Add("bone", new Flow(bones)) };
        var rates = new Rates(_ => [active, Fight(Crossbow, 0.8)], Replenish("bone"))
        {
            Conversions = [new("bury:bone", PlanRecipe.Bury, "Bury bone",
                new Dictionary<string, double> { [points] = 6 }, new Dictionary<string, double> { ["bone"] = 1 },
                new Dictionary<string, double>(), true, null, null, new Dictionary<string, double>())],
        };
        var run = EventLoop.Run(world, rates, "ranged", new WorldGoal.Xp(Ranged, 0.5 * LevelTwo), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["workshop"] });
        Assert.True(run.Reached);
        Assert.Equal(weapon, Assert.Single(run.Merged()).Variant);
        Assert.Equal(hours, run.Hours, 9);
        Assert.Equal(weapon == Bow ? 2 : 0, run.End.Stock(points), 9);
        Assert.Equal(weapon == Bow ? 0 : bones, run.End.Stock("bone"), 9);
    }

    [Fact]
    public void A_refill_can_wait_when_stock_covers_the_current_enemy_after_a_level()
    {
        const string master = "Test:Master";
        var task = new SlayerTask(master, Enemy, 50, 0, false, false, []);
        var row = Armoured() with { Slayer = [new SlayerReward(master, 12, 4, 0)] };
        var world = Start with
        {
            Xp = Start.Xp.SetItem(Hp, new Flow(LevelTwo - 2.4)),
            Bank = Start.Bank.Add("arrows", new Flow(10)),
            SlayerTasks = Start.SlayerTasks.Add(master, task),
        };
        var run = EventLoop.Run(world, new Rates(_ => [row], Replenish("arrows")), "ranged",
            new WorldGoal.Xp(Ranged, 17), new RunnablePolicy(), new LoopOptions { Suppliers = ["workshop"] });
        Assert.True(run.Reached);
        var plan = run.Merged();
        // Hitpoints levels 80% of the way through the first enemy. The
        // remaining two arrows pay for the rest of the kill before crafting.
        Assert.Equal(0.1, plan[0].Hours, 9);
        Assert.Equal(1, plan[0].Actions);
        Assert.Equal(10, plan[0].FightXp![Ranged], 9);
        Assert.Equal(12, plan[0].FightXp![TrainingObjective.Slayer], 9);
        Assert.Equal("make:arrows", plan[1].RowId);
        Assert.Equal(0.3, run.Hours, 9);
        Assert.Equal(2, run.End.SlayerTasks[master].Progress);
        Assert.Equal(8, run.End.Currencies[CombatEngine.SlayerCoins].Value, 9);
        Assert.Equal(4, run.End.Stock("bone"), 9);
    }

    [Fact]
    public void Gathering_after_using_stock_keeps_damage_XP_but_starts_a_new_enemy()
    {
        var world = Start with { Bank = Start.Bank.Add("arrows", new Flow(5)) };
        var rates = new Rates(_ => [Armoured()], Replenish("arrows"));
        var run = EventLoop.Run(world, rates, "ranged", new WorldGoal.Xp(Ranged, 7), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["workshop"], StockFirst = true });
        Assert.True(run.Reached);
        var plan = run.Merged();
        Assert.Equal(3, plan.Count);
        Assert.Equal(3, plan[0].FightXp![Ranged], 9);
        Assert.Equal(1, plan[1].Actions);
        Assert.Equal("make:arrows", plan[1].RowId);
        Assert.Equal(4, plan[2].FightXp![Ranged], 9);
        Assert.Equal(0.1 + 7d / 60, run.Hours, 9);
        Assert.Equal(0, run.End.Stock("bone"), 9);
        Assert.Equal(7, run.End.Xp[Ranged].Value, 9);
    }

    [Fact]
    public void Replenishing_ammo_does_not_replace_food_the_bank_can_cover()
    {
        var row = Armoured() with { Eats = new PlanFoodNeed(1000, "fish", 20) };
        var world = Start with
        {
            Bank = Start.Bank.Add("arrows", new Flow(1)).Add("fish", new Flow(2)).Add("bread", new Flow(1)),
        };
        var rates = new Rates(_ => [row], Replenish("arrows"), Replenish("fish"), Replenish("bread"))
        {
            Menu = [new("fish", 20), new("bread", 30)],
        };
        var run = EventLoop.Run(world, rates, "ranged", new WorldGoal.Xp(Ranged, 3), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["workshop"] });
        Assert.True(run.Reached);
        Assert.Equal(0.15, run.Hours, 9);
        Assert.Equal("make:arrows", Assert.Single(run.Stretches, s => s.EnemyId is null).RowId);
        Assert.Equal(0, run.End.Stock("fish"), 9);
        Assert.Equal(2d / 3, run.End.Stock("bread"), 9);
        Assert.Equal(3, run.End.Xp[Ranged].Value, 9);
    }

    [Fact]
    public void Following_reprices_an_unfinished_fight_from_saved_hit_XP()
    {
        var rates = new Rates(_ => [Armoured()]);
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "ranged", new WorldGoal.Xp(Ranged, 7), new RunnablePolicy());
        Observation Seen(int hour, double ranged) => new(Quiver with
        {
            Time = Start.Time.AddHours(hour), Xp = Quiver.Xp.SetItem(Ranged, new Flow(ranged)),
        }, null, null);
        tracker.Adopt(Seen(0, 0), []);
        Assert.Equal(1, Assert.Single(tracker.Run!.Merged()).Actions);
        var changed = tracker.Observe(Seen(1, 3));
        Assert.False(tracker.Complete);
        Assert.Equal(4d / 60, changed.PlanHours, 9);
        var next = Assert.Single(tracker.Run!.Merged());
        Assert.Equal(0, next.Actions);
        Assert.Equal(0, next.FightGold);
        Assert.Empty(next.Gives);
        Assert.Equal(4, next.FightXp![Ranged], 9);
        tracker.Observe(Seen(2, 10));
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void Combat_XP_thresholds_match_counting_one_enemy_at_a_time()
    {
        const double rate = 13.75;
        foreach (double damage in new[] { 0, 0.25, 30, 65.75 })
        foreach (double bonus in new[] { 0, 0.5, 4.25, 100 })
        foreach (double phase in new[] { 0, 0.125, 0.5, 0.99 })
        {
            if (damage + bonus == 0) continue;
            var xp = new CombatXp(rate * (damage + bonus), rate, bonus);
            double elapsed = 0, earned = 0;
            for (int i = 0; i < 20; i++)
            {
                double left = i == 0 ? 1 - phase : 1;
                if (damage > 0)
                    Assert.Equal(elapsed + left / (2 * rate), xp.Until(earned + left * damage / 2, phase), 9);
                earned += left * damage;
                elapsed += left / rate;
                if (bonus > 0) Assert.Equal(elapsed, xp.Until(earned + bonus / 2, phase), 9);
                earned += bonus;
                Assert.Equal(elapsed, xp.Until(earned, phase), 9);
                Assert.Equal(earned, xp.Earned(elapsed, i + 1), 9);
            }
        }
    }

    [Theory]
    [InlineData(3, Crossbow, 3d / 90)]
    [InlineData(8, Crossbow, 8d / 90)]
    [InlineData(10, Bow, 0.1)]
    public void Training_compares_time_to_the_actual_target_including_the_last_bonus(double target, string choice, double hours)
    {
        // The armoured enemy pays 100 XP/h overall but only 60 XP/h before death.
        var rates = new Rates(_ => [Armoured(), Fight(Crossbow, 90 / LevelTwo, "Test:Wolf")]);
        var run = EventLoop.Run(Quiver, rates, "ranged", new WorldGoal.Xp(Ranged, target), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(choice, Assert.Single(run.Merged()).Variant);
        Assert.Equal(hours, run.Hours, 9);
    }

    [Fact]
    public void Comparing_setups_after_a_side_level_counts_the_nearly_dead_enemy()
    {
        var row = Armoured();
        var rates = new Rates(w => w.Xp[Hp].Value >= LevelTwo ? [row, Fight(Crossbow, 120 / LevelTwo, "Test:Wolf")] : [row]);
        var start = Quiver with { Xp = Quiver.Xp.SetItem(Hp, new Flow(LevelTwo - 2.4)) };
        // At 80% of a kill, 5.2 XP takes 0.02 h here or ~0.043 h elsewhere.
        var run = EventLoop.Run(start, rates, "ranged", new WorldGoal.Xp(Ranged, 10), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(0.1, run.Hours, 9);
        Assert.Equal(1, Assert.Single(run.Merged()).Actions);
        Assert.Equal(2, run.End.Stock("bone"), 9);
    }

    [Fact]
    public void Shared_training_compares_the_remaining_skills_kill_bonus()
    {
        var rates = new Rates(_ => [Armoured(), Fight(Crossbow, 0, "Test:Wolf", side: 40)]);
        var start = Quiver with { Xp = Quiver.Xp.SetItem(Ranged, new Flow(7)) };
        var run = EventLoop.Run(start, rates, "ranged", new CombatLevelSet([Ranged, Hp], 2), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(0.05, run.Hours, 9);
        Assert.Equal(Crossbow, Assert.Single(run.Merged()).Variant);
        Assert.Equal(2, run.End.Xp[Hp].Value, 9);
    }

    [Fact]
    public void Shared_training_waits_for_the_kill_that_pays_the_second_skill()
    {
        var run = EventLoop.Run(Quiver, new Rates(_ => [Armoured()]), "ranged",
            new CombatLevelSet([Ranged, Hp], 4), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(0.1, run.Hours, 9);
        Assert.Equal(10, run.End.Xp[Ranged].Value, 9);
        Assert.Equal(5, run.End.Xp[Hp].Value, 9);
        Assert.Equal(1, Assert.Single(run.Merged()).Actions);
        Assert.Equal(2, run.End.Stock("bone"), 9);
        Assert.Contains(run.Events, e => e.Event is TrainingTargetReached { Skill: Ranged } && Math.Abs(e.Hours - 4d / 60) < 1e-9);
    }
}
