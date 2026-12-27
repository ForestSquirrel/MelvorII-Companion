// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

public class ProductGoalTests
{
    private const string Skill = "crafting", Product = "bow", Ingredient = "log", Money = "coins";
    private static readonly DateTime Epoch = new(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Dictionary<string, double> Empty = [];
    private static WorldSnapshot Stock(double bows = 0, double logs = 0, double coins = 0, int gains = 0) => new()
    {
        Time = Epoch,
        Bank = WorldSnapshot.Empty<Flow>().Add(Product, new Flow(bows)).Add(Ingredient, new Flow(logs)),
        Currencies = WorldSnapshot.Empty<Flow>().Add(Money, new Flow(coins)),
        Statistics = WorldSnapshot.Empty<double>().Add("MelvorBase:BankItemFound|" + Product, gains),
    };

    private static PlanRow Row(string item, double perHour, string? material = null, double cost = 0) =>
        new(item, item, true, 1, 0, 10, new Dictionary<string, double> { [item] = perHour },
            material is null ? Empty : new Dictionary<string, double> { [material] = cost });

    private static PlanRecipe Recipe(string product, double output, string? input = null, double cost = 0, double price = 0,
        int? max = null, string kind = PlanRecipe.Shop) =>
        new(kind + ":" + product, kind, "Make " + product, new Dictionary<string, double> { [product] = output },
            input is null ? Empty : new Dictionary<string, double> { [input] = cost },
            price == 0 ? Empty : new Dictionary<string, double> { [Money] = price }, true, null, max, Empty);

    private sealed class Rates(IReadOnlyList<PlanRow> rows, params PlanRecipe[] recipes) : IWorldRates
    {
        public string? SkillEntity(string key) => key == ProductGoal.Inventory ? ProductGoal.BankEntity : "Craft";
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == Skill ? rows : [];
        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot w) =>
            [.. recipes.Where(r => r.Gives.ContainsKey(itemId)).Select(r => r.MaxUses is { } limit
                ? r with { MaxUses = limit - w.ShopPurchases.GetValueOrDefault(itemId) } : r)];
    }

    private static readonly LoopOptions Loop = new() { Suppliers = [Skill], WholeActions = true };
    private static WorldRun Run(WorldSnapshot w, Rates rates, ProductGoal goal, LoopOptions? options = null) =>
        EventLoop.Run(w, rates, goal.Recipe is null ? Skill : ProductGoal.Inventory, goal,
            new ProductionPolicy(options?.IsFree, goal), options ?? Loop);

    [Fact]
    public void Stock_stays_in_the_bank_and_suppliers_pay_only_for_the_shortfall()
    {
        var rates = new Rates([Row(Ingredient, 10), Row(Product, 20, Ingredient, 30), Row("other", 1000)]);
        var plan = Run(Stock(5, 2), rates, new(Product, 10));
        Assert.True(plan.Reached);
        Assert.Equal(1, plan.Hours, 8);
        Assert.Equal(11, plan.End.Bank[Product].Value);
        Assert.Equal(0, plan.End.Bank[Ingredient].Value);
        Assert.Equal([Ingredient, Product], plan.Merged().Select(s => s.RowId));
        Assert.Equal(0, Run(Stock(10), rates, new(Product, 10)).Hours);
        var gain = Run(Stock(5, 2), rates, new(Product, 10, Gain: true));
        Assert.True(gain.Reached);
        Assert.Equal(1.8, gain.Hours, 8);
        Assert.Equal(15, gain.End.Bank[Product].Value, 8);
    }

    [Fact]
    public void A_product_used_by_its_own_source_is_net_for_stock_and_gross_for_gain()
    {
        var rates = new Rates([Row(Product, 30, Product, 10)]);
        var stock = Run(Stock(3), rates, new(Product, 15));
        Assert.True(stock.Reached);
        Assert.Equal(0.6, stock.Hours, 8);
        Assert.Equal(15, stock.End.Bank[Product].Value, 8);
        var gross = Run(Stock(3), rates, new(Product, 15, Gain: true));
        Assert.True(gross.Reached);
        Assert.Equal(0.5, gross.Hours, 8);
        Assert.Equal(13, gross.End.Bank[Product].Value, 8);
        var free = Run(Stock(3), rates, new(Product, 15), new LoopOptions { IsFree = _ => true, WholeActions = true });
        Assert.True(free.Reached);
        Assert.Equal(0.4, free.Hours, 8);
        Assert.False(Run(Stock(0), rates, new(Product, 15)).Reached);
    }

    [Fact]
    public void A_purchase_uses_whole_packs_and_respects_the_balance_and_remaining_buy_limit()
    {
        var rates = new Rates([], Recipe(Product, 5, price: 2, max: 3));
        var goal = new ProductGoal(Product, 11, Recipe: "shop:" + Product);
        var enough = Run(Stock(coins: 20), rates, goal);
        Assert.True(enough.Reached);
        Assert.Empty(enough.Stretches);
        Assert.Equal(0, enough.Hours);
        Assert.Equal(14, enough.End.Currencies[Money].Value);
        Assert.Equal(3, enough.End.ShopPurchases[Product]);
        var purchase = Assert.IsType<Converted>(enough.InitialAction());
        Assert.Equal(3, purchase.Uses);
        Assert.Equal(15, purchase.Gives![Product]);
        Assert.Equal(6, purchase.Currencies![Money]);
        Assert.False(Run(Stock(coins: 5), rates, goal).Reached);
        var limited = Run(Stock(coins: 50), rates, goal with { Quantity = 16 });
        Assert.False(limited.Reached);
        Assert.Equal(15, limited.End.Bank[Product].Value);
    }

    [Fact]
    public void An_upgrade_gathers_missing_materials_before_converting_and_keeps_leftovers()
    {
        var rates = new Rates([Row(Ingredient, 10)], Recipe(Product, 2, Ingredient, 3, kind: PlanRecipe.Upgrade));
        var plan = Run(Stock(2, 4), rates, new ProductGoal(Product, 7, Recipe: "upgrade:" + Product));
        Assert.True(plan.Reached);
        Assert.Equal(0.5, plan.Hours, 8);
        Assert.Equal(Ingredient, Assert.Single(plan.Merged()).RowId);
        Assert.Equal(8, plan.End.Bank[Product].Value);
        Assert.Equal(0, plan.End.Bank[Ingredient].Value);
        Assert.Equal(9, plan.Events.Select(e => e.Event).OfType<Converted>().Sum(c => c.Costs![Ingredient]));
    }

    [Fact]
    public void Conversions_can_fund_each_other_but_never_manufacture_stock_in_a_cycle()
    {
        var recipe = Recipe(Product, 0.25, Ingredient, 1, kind: PlanRecipe.Open);
        var rates = new Rates([], recipe, Recipe(Ingredient, 5, price: 2));
        var goal = new ProductGoal(Product, 2, true, "open:" + Product);
        var plan = Run(Stock(100, 0, 4), rates, goal);
        Assert.True(plan.Reached);
        Assert.Equal(0, plan.Hours);
        Assert.Equal(102, plan.End.Bank[Product].Value);
        Assert.Equal(2, plan.End.Bank[Ingredient].Value);
        Assert.Equal(0, plan.End.Currencies[Money].Value);
        Assert.False(Run(Stock(), new Rates([], recipe, Recipe(Ingredient, 1, Product, 1)), goal).Reached);
    }

    [Fact]
    public void Following_counts_stock_changes_or_all_found_items_even_after_spending()
    {
        var rates = new Rates([Row(Product, 10)]);
        static Observation At(int hour, int amount, int lifetime) =>
            new(Stock(amount, gains: lifetime) with { Time = Epoch.AddHours(hour) }, null, null);
        PlanTracker Start(bool gain)
        {
            var goal = new ProductGoal(Product, 10, gain);
            var tracker = new PlanTracker(rates, new AnyUpgrades(), Skill, goal,
                new ProductionPolicy(product: goal), new TrackerOptions { Search = new SearchOptions { Loop = Loop } });
            tracker.Adopt(At(0, 4, 800), []);
            return tracker;
        }
        var keep = Start(false);
        var earn = Start(true);
        Assert.Equal(4, keep.ProductDone);
        Assert.Equal(0, earn.ProductDone);
        Assert.Equal(0.2, keep.Observe(At(1, 8, 804)).PlanHours, 8);
        Assert.Equal(0.6, earn.Observe(At(1, 8, 804)).PlanHours, 8);
        Assert.Equal(1, keep.Observe(At(2, 0, 808)).PlanHours, 8);
        Assert.Equal(0.2, earn.Observe(At(2, 0, 808)).PlanHours, 8);
        Assert.False(keep.Complete);
        Assert.False(earn.Complete);
        earn.Observe(At(3, 0, 811));
        Assert.True(earn.Complete);
        Assert.Equal(10, earn.ProductDone);
        keep.Observe(At(4, 11, 812));
        Assert.True(keep.Complete);
    }

    [Fact]
    public void An_instant_purchase_is_still_the_next_step_until_confirmed_in_the_bank()
    {
        var rates = new Rates([], Recipe(Product, 1, price: 2));
        var goal = new ProductGoal(Product, 2, Recipe: "shop:" + Product);
        var tracker = new PlanTracker(rates, new AnyUpgrades(), ProductGoal.Inventory, goal, new ProductionPolicy(product: goal));
        var initial = tracker.Start(new Observation(Stock(coins: 4), null, null));
        Assert.Equal(0, initial.PlanHours);
        Assert.Contains("Make bow", initial.Next);
        Assert.False(tracker.Complete);
        var final = tracker.Observe(new Observation(Stock(2) with { Time = Epoch.AddMinutes(1) }, null, null));
        Assert.Equal("done", final.Next);
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void Free_inputs_apply_to_alternative_sources_that_spend_the_target_item()
    {
        var rates = new Rates([Row(Product, 10, Product, 20)]);
        var goal = new ProductGoal(Product, 3);
        var options = new SearchOptions { Loop = Loop with { IsFree = _ => true } };
        var ways = HorizonSearch.Alternatives(Stock(), rates, new AnyUpgrades(), Skill, goal,
            new ProductionPolicy(options.Loop.IsFree, goal), options);
        var way = Assert.Single(ways);
        Assert.True(way.Reached);
        Assert.Equal(0.3, way.Hours, 8);
    }

    [Fact]
    public void A_stock_goal_already_met_does_not_buy_missing_supplies()
    {
        var rates = new Rates([Row(Product, 20, Ingredient, 30)], Recipe(Ingredient, 1, price: 2));
        var full = Stock(3, coins: 6);
        var run = Run(full, rates, new ProductGoal(Product, 3));
        Assert.True(run.Reached);
        Assert.Empty(run.Stretches);
        Assert.DoesNotContain(run.Events, e => e.Event is Converted);
        Assert.Equal(6, run.End.Currencies[Money].Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keep_the_requested_containers_instead_of_opening_them_for_ingredients(bool gain)
    {
        var rates = new Rates([Row(Ingredient, 10), Row(Product, 10, Ingredient, 10)],
            Recipe(Ingredient, 20, Product, 1, kind: PlanRecipe.Open));
        var plan = Run(Stock(1), rates, new(Product, 3, Gain: gain));
        Assert.True(plan.Reached);
        Assert.Equal([Ingredient, Product], plan.Merged().Select(s => s.RowId));
        Assert.Equal(gain ? 4 : 3, plan.End.Bank[Product].Value);
        Assert.DoesNotContain(plan.Events, e => e.Event is Converted);
    }

    [Fact]
    public void A_guild_level_goal_keeps_the_shop_quantities_for_its_supply_steps()
    {
        var row = Row(Product, 10, Ingredient, 10) with { XpPerHour = 100 };
        var rates = new Rates([row], Recipe(Ingredient, 10, price: 5));
        var goal = new WorldGoal.Xp("Craft", 100) { Work = new GuildWork("task", Skill, GuildMeasure.Level, 2) { Subject = "Craft" } };
        var run = EventLoop.Run(Stock(coins: 5), rates, Skill, goal, new RunnablePolicy(), new LoopOptions { Suppliers = [Skill] });
        Assert.True(run.Reached);
        var order = Assert.Single(run.Events.Select(e => e.Event).OfType<Converted>());
        Assert.Empty(order.Costs!);
        Assert.Equal(5, order.Currencies![Money]);
        Assert.Equal(10, order.Gives![Ingredient]);
        Assert.Equal(100, run.Stretches.Sum(s => s.TaskProgress)!.Value, 8);
    }
}
