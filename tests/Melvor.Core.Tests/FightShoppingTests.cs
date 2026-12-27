// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    private static readonly FightShopping ShopForFight = new(PlanLists.None, id => id);
    private static IReadOnlyDictionary<string, double> Receipts(WorldRun run) =>
        run.Events.Select(e => e.Event).OfType<Converted>().Where(c => c.Id == Planner.BuySource)
            .GroupBy(c => c.Item).ToDictionary(g => g.Key, g => g.Sum(c => c.Uses));

    [Fact]
    public void Fight_shopping_spends_the_bank_first_and_matches_the_Planner_with_steps_off()
    {
        var rates = new Rates(Cow);
        var w = Start(("rune", 15), ("potion", 1), ("pie", 5));
        var opts = new LoopOptions { Suppliers = ["runecraft", "cook"], FightShopping = ShopForFight };
        var world = Drops(rates, w, 40, opts);
        Assert.True(world.Reached);
        var old = new Planner(rates, D(), w.Bank.ToDictionary(p => p.Key, p => p.Value.Value), fightSupplies: false)
            .Run([new ItemGoal("g", "hide", 40, true)]);
        Assert.True(Assert.Single(old.Steps).Reached);
        Assert.Equal(2, world.Hours, 6);
        Assert.Equal(old.TotalHours, world.Hours, 6);
        var receipts = Receipts(world);
        Assert.Equal(45, receipts["rune"]);
        Assert.Equal(1, receipts["potion"]);
        Assert.Equal(5, receipts["pie"]);
        Assert.Equal(3, receipts.Count);
        Assert.Equal(receipts.Count, old.Shopping.Count);
        foreach (var line in old.Shopping)
        {
            Assert.Equal(line.Quantity, receipts[line.ItemId], 6);
            Assert.Equal(0, world.End.Stock(line.ItemId), 6);
        }
        Assert.Equal(.5, world.Events.First(e => e.Event is Converted).Hours, 6);
        Assert.Equal(40, world.End.Stock("hide"), 6);
        Assert.Equal(1800, world.End.Xp[Magic].Value, 6);
        Assert.All(world.Merged(), s => Assert.Equal("cow", s.EnemyId));
        Assert.False(Drops(rates, w, 40, opts with { FightShopping = null }).Reached);
    }

    [Fact]
    public void Fight_shopping_changes_the_winning_supplier_but_never_buys_the_skilling_ingredient()
    {
        var rates = new Rates(Cow);
        var options = new LoopOptions { Suppliers = ["hunt", "runecraft", "cook"], CombatSuppliers = true };
        var paid = MakeGloves(rates, Start(), options);
        Assert.True(paid.Reached);
        Assert.Equal("hunt", paid.Stretches.First().RowId);
        Assert.Empty(Receipts(paid));
        var world = MakeGloves(rates, Start(), options with { FightShopping = ShopForFight });
        Assert.True(world.Reached);
        Assert.Equal(["enemy:cow", "gloves"], world.Merged().Select(s => s.RowId));
        Assert.Equal(2, world.Hours, 6);
        var receipts = Receipts(world);
        Assert.Equal(30, receipts["rune"]);
        Assert.Equal(1, receipts["potion"]);
        Assert.Equal(5, receipts["pie"]);
        Assert.Equal(3, receipts.Count);
        Assert.Equal(0, world.End.Stock("hide"), 6);
        Assert.Equal(10, world.End.Stock("gloves"), 6);
        Assert.False(MakeGloves(rates, Start(), new LoopOptions { FightShopping = ShopForFight }).Reached);
    }

    [Fact]
    public void Fight_shopping_never_buys_prayer_points_banned_or_free_inputs()
    {
        var charged = Bare with { Costs = D((PrayerRules.Points, 10), ("arrows", 30)) };
        var shopping = new LoopOptions { FightShopping = ShopForFight };
        var noPoints = Drops(new Rates(charged), Start(), 20, shopping);
        Assert.False(noPoints.Reached);
        Assert.Empty(Receipts(noPoints));
        var arrows = new Rates(Bare with { Costs = D(("arrows", 30)) });
        var banned = new FightShopping(PlanLists.None with { Banned = new HashSet<string> { "arrows" } }, id => id);
        var excluded = Drops(arrows, Start(), 20, shopping with { FightShopping = banned });
        Assert.False(excluded.Reached);
        Assert.Empty(Receipts(excluded));
        var free = Drops(arrows, Start(), 20, shopping with { IsFree = item => item == "arrows" });
        Assert.True(free.Reached);
        Assert.Empty(Receipts(free));
        Assert.Equal(30, Assert.Single(free.Merged()).Costs["arrows"], 6);
    }

    [Fact]
    public void Fight_shopping_orders_whole_copies_only_when_online_and_keeps_leftovers()
    {
        var rates = new Rates(Bare with { Costs = D(("arrows", 17)) });
        var w = Start(("arrows", 5));
        var opts = new LoopOptions { WholeActions = true, FightShopping = ShopForFight, Away = [new(0, 1)] };
        var run = Drops(rates, w, 10, opts);
        Assert.True(run.Reached);
        var refill = Assert.Single(run.Events, e => e.Event is Converted);
        Assert.Equal(1, refill.Hours, 6);
        Assert.Equal(4, Receipts(run)["arrows"]);
        Assert.Equal(.5, run.End.Stock("arrows"), 6);
        Assert.Equal(1.3, run.Hours, 6);
        Assert.Equal(10, run.End.Stock("hide"), 6);
    }

    [Fact]
    public void Fight_shopping_does_not_count_refills_toward_new_finds()
    {
        // This enemy drops the same item that the weapon consumes.
        var rates = new Rates(Bare with { Costs = D(("hide", 25)) });
        var goal = new ProductGoal("hide", 40, Gain: true);
        var opts = new LoopOptions { FightShopping = ShopForFight };
        var world = EventLoop.Run(Start(), new PlanRatesWorld(rates), Key, goal, new ProductionPolicy(product: goal), opts);
        Assert.True(world.Reached);
        Assert.Equal(2, world.Hours, 6);
        Assert.Equal(1800, world.End.Xp[Magic].Value, 6);
        Assert.Equal(Receipts(world)["hide"] + 40 - 50, world.End.Stock("hide"), 6);
    }

    [Fact]
    public void Expected_returns_from_a_fight_cannot_cover_a_refill_while_offline()
    {
        // One hide initially, charged at 25/h with 20/h returned. The expected
        // balance runs out after 0.2 h. Shopping is unavailable until the return.
        var rates = new Rates(Bare with { Costs = D(("hide", 25)) });
        var goal = new ProductGoal("hide", 40, Gain: true);
        var options = new LoopOptions { FightShopping = ShopForFight, Away = [new(0, 1)], HorizonHours = .8 };
        var world = EventLoop.Run(Start(("hide", 1)), new PlanRatesWorld(rates), Key, goal,
            new ProductionPolicy(product: goal), options);
        Assert.False(world.Reached);
        Assert.Empty(Receipts(world));
        Assert.Equal(4, world.Stretches.Sum(s => s.Gives.GetValueOrDefault("hide")), 6);
        Assert.Equal(180, world.End.Xp[Magic].Value, 6);
        Assert.Equal(0, world.End.Stock("hide"), 6);
    }
}
