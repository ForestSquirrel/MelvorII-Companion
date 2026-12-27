// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    private const string IronAmmo = "MelvorBase:IronArrows", Red = "MelvorBase:RedSlime";
    private const string ShotKey = WorldCombat.EnemyPrefix + Red;

    private sealed class KillRates(params PlanCombatSource[] fights) : IWorldRates, IUpgradeSource
    {
        public IReadOnlyList<PlanRow> Activities { get; init; } = [];
        public string? SkillEntity(string key) => key == "craft" ? Craft : WorldCombat.Entity(key);
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == "craft" ? Activities : [];
        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot w, CombatTarget target) => WorldCombat.Fights(fights, target: target);
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string entity) => [];
    }

    private static PlanCombatSource Measured(CombatSetupInput input)
    {
        var run = CombatFight.Summarize(input, 500, 20);
        return new PlanCombatSource(input.Enemy.Id, input.Enemy.Id, run.KillsPerHour,
            run.XpBySkill, run.DropsPerHour, run.UsedPerHour) { Replay = run.Replay, Prayer = run.Prayer };
    }

    private static PlanCombatSource SlimeBow() => Measured(BowFight() with { Enemy = TestEnv.Data.Get("Enemy", Red)! });
    private static WorldGoal.Combat KillGoal(string enemy, int count) =>
        new(new CombatTarget(enemy, count, "kills", new HashSet<string> { enemy }, null, null));
    private static LoopOptions ShopKills => new() { FightShopping = ShopForFight, KillSupplies = new(Luck.Default) };

    [GameDataFact]
    public void Kill_orders_buy_once_keep_the_margin_and_reuse_it_for_the_next_goal()
    {
        var fight = SlimeBow();
        var rates = new KillRates(fight);
        var world = Start((IronAmmo, 51)) with { CurrentHitpoints = 990 };
        var first = EventLoop.Run(world, rates, ShotKey, KillGoal(Red, 50), new RunnablePolicy(), ShopKills);
        Assert.True(first.Reached);
        var step = Assert.Single(first.Merged());
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, step, Luck.Default));
        var ammo = Assert.Single(check.Items);
        Assert.True(check.Covered >= check.Chance * check.Samples);
        Assert.Equal(ammo.Ready - 51, Receipts(first)[IronAmmo]);
        Assert.Equal(0, Assert.Single(first.Events, e => e.Event is Converted).Hours);
        double expected = 50 / fight.KillsPerHour;
        Assert.Equal(expected, first.Hours, 8);
        Assert.Equal(fight.Costs[IronAmmo] * expected, step.Costs[IronAmmo], 8);
        double left = ammo.Ready + step.Gives[IronAmmo] - step.Costs[IronAmmo];
        Assert.Equal(left, first.End.Stock(IronAmmo), 8);

        var second = EventLoop.Run(first.End, rates, ShotKey, KillGoal(Red, 50), new RunnablePolicy(), ShopKills);
        Assert.True(second.Reached);
        Assert.Equal(ammo.Ready - Math.Floor(left), Receipts(second)[IronAmmo]);
        Assert.Equal(left + Receipts(second)[IronAmmo] + step.Gives[IronAmmo] - step.Costs[IronAmmo],
            second.End.Stock(IronAmmo), 8);
    }

    [GameDataFact]
    public void Kill_orders_stop_at_the_assignment_and_do_not_shop_in_a_gap()
    {
        const string master = "master";
        var fight = SlimeBow() with { Slayer = [new SlayerReward(master, 10, 2)] };
        var rates = new KillRates(fight);
        var world = Start((IronAmmo, 3)) with
        {
            CurrentHitpoints = 990,
            SlayerTasks = WorldSnapshot.Empty<SlayerTask>().Add(master, new(master, Red, 75, 50, false, false, [])),
        };
        var goal = KillGoal(Red, 50);
        goal = goal with { Target = goal.Target with { RequiresSlayer = true } };
        var run = EventLoop.Run(world, rates, ShotKey, goal, new RunnablePolicy(), ShopKills);
        Assert.False(run.Reached);
        var step = Assert.Single(run.Merged());
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, step, Luck.Default));
        Assert.Equal(25, check.Kills);
        Assert.Equal(Assert.Single(check.Items).Ready - 3, Receipts(run)[IronAmmo]);
        var gap = new AwayPeriod(0, 1) { InProgress = (new HoldPolicy(ShotKey, null), 0) };
        var away = ShopKills with { Away = [gap], HorizonHours = .5 };
        var offline = EventLoop.Run(world, rates, ShotKey, goal, new RunnablePolicy(), away);
        Assert.NotEmpty(offline.Stretches);
        Assert.False(offline.Reached);
        Assert.Empty(Receipts(offline));
    }

    [GameDataFact]
    public void Kill_orders_allow_previous_rune_drops_and_respect_free_inputs_and_missing_health()
    {
        const string rune = "MelvorBase:AirRune", mind = "MelvorBase:MindRune", enemy = "MelvorBase:MindGolbin";
        var data = TestEnv.Data;
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:AirStaff" };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        var fight = Measured(BowFight() with
        {
            PlayerMods = mods, Loadout = new(gear, "MelvorBase:Offensive", "MelvorBase:AirStrike", [], null),
            Enemy = data.Get("Enemy", enemy)!,
        });
        var rates = new KillRates(fight)
        {
            Activities = [new("runecraft", "Craft runes", true, 1, 0, 100, D((rune, 100)), D())],
        };
        var world = Start((rune, 197)) with { CurrentHitpoints = 990 };
        var options = ShopKills with { IsFree = id => id == mind };
        WorldRun Run(WorldSnapshot w, LoopOptions opts) => EventLoop.Run(w, rates, WorldCombat.EnemyPrefix + enemy,
            KillGoal(enemy, 100), new RunnablePolicy(opts.IsFree), opts);
        var plan = Run(world, options);
        Assert.True(plan.Reached);
        var step = Assert.Single(plan.Merged());
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, step, Luck.Default));
        var line = Assert.Single(check.Items);
        Assert.Equal(rune, line.Item);
        Assert.True(line.Ready < step.Costs[rune]);
        Assert.Equal(line.Ready - 197, Assert.Single(Receipts(plan)).Value);
        Assert.Equal(line.Ready + step.Gives[rune] - step.Costs[rune], plan.End.Stock(rune), 8);
        var paid = Run(world, MakeArrows with { IsFree = options.IsFree });
        Assert.True(paid.Reached);
        Assert.Equal(new[] { "runecraft", WorldCombat.EnemyPrefix + enemy }, paid.Merged().Select(s => s.RowId));
        Assert.Equal(line.Ready - 197, paid.Merged()[0].Actions, 8);
        Assert.Equal(plan.End.Stock(rune), paid.End.Stock(rune), 8);
        Assert.Equal(plan.Hours + (line.Ready - 197) / 100d, paid.Hours, 8);
        var old = Run(world, options with { KillSupplies = null });
        var unknown = Run(world with { CurrentHitpoints = null }, options);
        Assert.Equal(Receipts(old), Receipts(unknown));
        Assert.Equal(old.End.Bank, unknown.End.Bank);
        Assert.Throws<OperationCanceledException>(() =>
            Run(world, options with { KillSupplies = new(Luck.Default, new CancellationToken(true)) }));
    }

    private static LoopOptions MakeArrows => new() { Suppliers = ["craft"], KillSupplies = new(Luck.Default) };

    private static KillRates Quiver(PlanCombatSource fight, double speed = 600) => new(fight)
    {
        Activities = [
            new("tips", "Make tips", true, 1, 0, speed, D(("tips", speed * 5)), D()),
            new("arrows", "Make arrows", true, 1, 0, speed, D((IronAmmo, speed * 7)), D(("tips", speed * 3)))
                { RecipeInputs = D(("tips", 3)) },
        ],
    };

    [GameDataFact]
    public void Kill_refill_finishes_whole_crafts_before_the_first_attack_and_carries_leftovers()
    {
        var fight = SlimeBow();
        var rates = Quiver(fight);
        var world = Start((IronAmmo, 51), ("tips", 1)) with { CurrentHitpoints = 990 };
        var goal = KillGoal(Red, 50);
        var run = EventLoop.Run(world, rates, ShotKey, goal, new RunnablePolicy(), MakeArrows);
        Assert.True(run.Reached);
        var steps = run.Merged();
        Assert.Equal(new[] { "tips", "arrows", ShotKey }, steps.Select(s => s.RowId));
        var last = steps.Last();
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, last, Luck.Default));
        Assert.True(check.Covered >= check.Chance * check.Samples);
        var ammo = Assert.Single(check.Items);
        double crafts = Math.Ceiling((ammo.Ready - 51) / 7d);
        double tips = Math.Ceiling((crafts * 3 - 1) / 5d);
        Assert.Equal(tips, steps[0].Actions, 8);
        Assert.Equal(crafts, steps[1].Actions, 8);
        Assert.Equal(51 + crafts * 7, ammo.Available);
        Assert.Equal(1 + tips * 5 - crafts * 3, run.End.Stock("tips"), 8);
        Assert.Equal(ammo.Available + last.Gives[IronAmmo] - last.Costs[IronAmmo], run.End.Stock(IronAmmo), 8);
        Assert.Equal((tips + crafts) / 600 + 50 / fight.KillsPerHour, run.Hours, 8);
        Assert.Empty(Receipts(run));
    }

    [GameDataFact]
    public void Kill_refill_charges_the_work_when_comparing_a_faster_bow_with_a_stocked_alternative()
    {
        var bow = SlimeBow();
        var fight = bow with
        {
            Stocked = new(Red, "No ammo", bow.KillsPerHour * 0.8, D(), D(), D()),
        };
        var world = Start((IronAmmo, 51)) with { CurrentHitpoints = 990 };
        var goal = KillGoal(Red, 50);
        var choose = new RunnablePolicy();
        var options = new SearchOptions { Loop = MakeArrows };
        SearchResult Compare(KillRates rates)
        {
            var baseline = HorizonSearch.Solve(world, rates, rates, ShotKey, goal, choose, options);
            var alternatives = HorizonSearch.Alternatives(world, rates, rates, ShotKey, goal, choose, options);
            Assert.Equal(2, alternatives.Count);
            Assert.All(alternatives, a => Assert.True(a.Run?.Reached));
            return HorizonSearch.IncludeAlternatives(baseline, alternatives);
        }

        var slow = Compare(Quiver(fight, 20));
        Assert.Equal(WorldCombat.Stocked, Assert.Single(slow.Best.Merged()).Variant);
        Assert.Equal(50 / fight.Stocked.KillsPerHour, slow.BestScore, 8);
        var fast = Compare(Quiver(fight, 6000));
        Assert.True(fast.BestScore > 50 / fight.KillsPerHour && fast.BestScore < slow.BestScore);
        Assert.Equal("tips", fast.Best.Merged().First().RowId);
        Assert.Null(fast.Best.Merged().Last().Variant);
    }

    [GameDataFact]
    public void Kill_refill_can_burn_for_prayers_but_a_wallet_only_route_must_switch_when_points_run_out()
    {
        const string points = PrayerRules.Points;
        var bow = BowFight();
        var prayer = Measured(bow with
        {
            Enemy = TestEnv.Data.Get("Enemy", Red)!,
            Loadout = bow.Loadout with { Prayers = ["MelvorBase:Rigour"] },
        });
        Assert.True(prayer.Prayer.SpentPerHour > 0);
        var bare = SlimeBow() with { Loadout = "bare", KillsPerHour = prayer.KillsPerHour * 0.8 };
        var world = Start((IronAmmo, 10000), ("log", 10000)) with { CurrentHitpoints = 990 };
        double hours = 50 / prayer.KillsPerHour;
        double half = Math.Floor(prayer.Prayer.SpentPerHour * hours / 2);
        world = world with { Currencies = world.Currencies.Add(points, new Flow(half)) };
        var rates = new KillRates(prayer, bare)
        {
            Activities = [new("burn", "Burn", true, 1, 0, 100, D(), D(("log", 100)), Earns: D((points, 500)))],
        };
        var goal = KillGoal(Red, 50);
        var policy = new RunnablePolicy();
        var options = new SearchOptions { Loop = MakeArrows };
        var full = EventLoop.Run(world, rates, ShotKey, goal, policy, MakeArrows);
        Assert.True(full.Reached);
        var burn = full.Merged().First();
        Assert.Equal("burn", burn.RowId);
        var stock = Assert.IsType<CombatStock>(CombatStock.Measure(990, full.Merged().Last(), Luck.Default));
        var paid = Assert.Single(stock.Items, i => i.Item == points);
        Assert.Equal(Math.Ceiling((paid.Ready - half) / 5), burn.Actions);
        Assert.Equal(half + 5 * burn.Actions, paid.Available);
        Assert.Equal(paid.Available - prayer.Prayer.SpentPerHour * hours, full.End.Stock(points), 7);
        Assert.Equal(10000 - burn.Actions, full.End.Stock("log"));
        Assert.False(full.End.Bank.ContainsKey(points));

        var search = HorizonSearch.Solve(world, rates, rates, ShotKey, goal, policy, options);
        var choice = CombatLoop.ComparePrayers(world, rates, rates, ShotKey, goal, goal.Rows(rates, world, ShotKey),
            MakeArrows, search, [], policy, default);
        var best = choice.Search.Best;
        Assert.True(best.Reached);
        Assert.True(best.Hours > hours && best.Hours < 50 / bare.KillsPerHour);
        Assert.Equal(10000, best.End.Stock("log"));
        Assert.Equal(0, best.End.Stock(points), 7);
        Assert.Equal(new string?[] { null, "bare" }, best.Merged().Select(s => s.Variant));
        var replay = HorizonSearch.Evaluate(world, rates, rates, ShotKey, goal, choice.Policy, choice.Search.Steps, MakeArrows).Run;
        Assert.Equal(best.End.Hash, replay.End.Hash);
    }

    [GameDataFact]
    public void Kill_refill_prepares_food_and_ammo_together_and_leaves_the_surplus_in_the_bank()
    {
        const string enemy = "MelvorBase:MangroveMantis", meal = "MelvorBase:Lasagna";
        var bow = BowFight();
        var input = bow with
        {
            Enemy = bow.Data.Get("Enemy", enemy)!,
            Food = new(meal, null, bow.PlayerMods),
            PlayerMods = SkillFood.With(bow.PlayerMods, bow.Data.Get("Item", meal), CombatFight.Entity),
            Loadout = bow.Loadout with { FoodId = meal },
        };
        var measured = CombatFight.Summarize(input, 100, 10);
        Assert.True(measured.FoodPerHour > 0 && measured.KillsPerHour > 0);
        var food = SurvivalInfo.FoodStats(input.PlayerMods, CombatFight.Entity, input.Data.Get("Item", meal)!);
        double heal = food.HealPerFood / (1 - food.Preservation);
        var fight = new PlanCombatSource(enemy, enemy, measured.KillsPerHour, D(), measured.DropsPerHour, measured.UsedPerHour,
            FoodHp: new(measured.FoodPerHour * heal, meal, heal)) { Replay = measured.Replay };
        var rates = new KillRates(fight)
        {
            Activities = [
                new("cook", "Cook", true, 1, 0, 100, D((meal, 100)), D()),
                new("ammo", "Make arrows", true, 1, 0, 200, D((IronAmmo, 800)), D()),
            ],
        };
        var world = Start((IronAmmo, 5), (meal, 1)) with { CurrentHitpoints = 990 };
        var run = EventLoop.Run(world, rates, WorldCombat.EnemyPrefix + enemy, KillGoal(enemy, 10), new RunnablePolicy(), MakeArrows);
        Assert.True(run.Reached);
        var steps = run.Merged();
        Assert.Equal(3, steps.Count);
        var last = steps.Last();
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, last, Luck.Default));
        Assert.Equal(2, check.Items.Count);
        Assert.True(check.Covered >= check.Chance * check.Samples);
        foreach (var line in check.Items)
        {
            var supply = Assert.Single(steps, s => s.SupplyItem == line.Item);
            Assert.Equal(Math.Ceiling((line.Ready - world.Stock(line.Item)) / (line.Item == meal ? 1 : 4)), supply.Actions);
            Assert.Equal(world.Stock(line.Item) + supply.Gives[line.Item], line.Available, 8);
            Assert.Equal(line.Available + last.Gives.GetValueOrDefault(line.Item) - last.Costs[line.Item],
                run.End.Stock(line.Item), 8);
        }
    }

    [GameDataFact]
    public void Kill_refill_falls_back_to_expected_use_when_the_stock_trials_cannot_fit()
    {
        const int count = 200000;
        var fight = SlimeBow();
        var rates = new KillRates(fight);
        var world = Start((IronAmmo, 51)) with { CurrentHitpoints = 990 };
        var goal = KillGoal(Red, count);
        var row = Assert.Single(goal.Rows(rates, world, ShotKey));
        Assert.Null(CombatStock.ForKills(world, row, count, _ => false, new(Luck.Default)));
        var options = ShopKills with { HorizonHours = double.PositiveInfinity };
        WorldRun Run(LoopOptions o) => EventLoop.Run(world, rates, ShotKey, goal, new RunnablePolicy(), o);
        var baseline = Run(options with { KillSupplies = null });
        var plan = Run(options);
        Assert.True(plan.Reached);
        Assert.Equal(Receipts(baseline), Receipts(plan));
        Assert.Equal(baseline.Hours, plan.Hours, 8);
        Assert.Equal(baseline.End.Hash, plan.End.Hash);
    }
}
