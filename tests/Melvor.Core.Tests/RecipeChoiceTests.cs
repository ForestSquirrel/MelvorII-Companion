// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

public class RecipeChoiceTests
{
    private const string Skill = "fletching", Entity = "MelvorBase:Fletching";
    private const string Item = "tip", Other = "shaft", Chest = "chest";
    private static readonly Dictionary<string, double> Empty = [];

    private sealed class Rates(PlanRecipe[] recipes, double shafts, string? choice) : IWorldRates
    {
        public string? SkillEntity(string key) => Entity;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyDictionary<string, string>? Sources { get; } = choice is null ? null :
            new Dictionary<string, string> { [Item] = choice };

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
        [
            new("arrows", "Arrows", true, 1, 10, 10, new Dictionary<string, double> { ["arrows"] = 10 },
                new Dictionary<string, double> { [Item] = 10, [Other] = shafts * 10 }),
        ];

        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) =>
            id != Item ? [] : recipes.Select(r => r.Kind == PlanRecipe.Shop && r.MaxUses is { } limit
                ? r with { MaxUses = limit - w.ShopPurchases.GetValueOrDefault(r.Key.Split(':')[1]) }
                : r).ToList();
    }

    private static PlanRecipe Make(string kind, string ingredient, double gives = 1, double cost = 1) =>
        new(kind + ":" + ingredient, kind, kind + " " + ingredient,
            new Dictionary<string, double> { [Item] = gives },
            new Dictionary<string, double> { [ingredient] = cost }, Empty, true, null, null, Empty);

    private static WorldRun Run(int count, PlanRecipe[] recipes, Dictionary<string, double> stock,
        double shafts = 0, string? choice = null, Dictionary<string, double?>? prices = null, string? free = null,
        double coins = 0)
    {
        Func<string, bool>? unlimited = free is null ? null : id => id == free;
        var world = new WorldSnapshot
        {
            Time = DateTime.UnixEpoch,
            Xp = WorldSnapshot.Empty<Flow>().Add(Entity, default),
            Bank = WorldSnapshot.Empty<Flow>().AddRange(stock.Select(kv => new KeyValuePair<string, Flow>(kv.Key, new(kv.Value)))),
            Currencies = WorldSnapshot.Empty<Flow>().Add(UnitCosts.Gold, new(coins)),
        };
        var goal = new WorldGoal.Actions(count) { RowIds = new HashSet<string> { "arrows" } };
        return EventLoop.Run(world, new Rates(recipes, shafts, choice), Skill, goal,
            new ProductionPolicy(unlimited), new LoopOptions
            {
                Suppliers = [Skill], WholeActions = true, ReplacementHours = prices, IsFree = unlimited,
            });
    }

    private static Converted[] Payments(WorldRun run) => [.. run.Events.Select(e => e.Event).OfType<Converted>()];

    [Fact]
    public void The_funded_route_preserves_ingredients_of_the_consumer()
    {
        var spend = Make(PlanRecipe.Upgrade, Other);
        var open = Make(PlanRecipe.Open, Chest, 3);
        Dictionary<string, double> stock = new() { [Other] = 3, [Chest] = 1 };
        var run = Run(3, [spend, open], stock, shafts: 1);
        Assert.True(run.Reached);
        Assert.Equal(open.Key, Assert.Single(Payments(run)).Id);
        Assert.Equal(0, run.End.Stock(Other));
        Assert.Equal(3, run.End.Stock("arrows"));
        Assert.Equal(.3, run.Hours, 8);

        var pinned = Run(3, [spend, open], stock, shafts: 1, choice: spend.Key);
        Assert.False(pinned.Reached);
        Assert.DoesNotContain(Payments(pinned), p => p.Id == open.Key);
    }

    [Theory]
    [InlineData(1, "upgrade:shaft", 1)]
    [InlineData(2, "upgrade:shaft", 2)]
    [InlineData(3, "open:chest", 1)]
    [InlineData(10, "open:chest", 1)]
    [InlineData(20, "open:chest", 2)]
    public void The_better_payment_depends_on_whole_pack_cost_and_batch_size(int count, string key, int uses)
    {
        var single = Make(PlanRecipe.Upgrade, Other);
        var pack = Make(PlanRecipe.Open, Chest, 10);
        Dictionary<string, double?> prices = new() { [Other] = 2, [Chest] = 5 };
        Dictionary<string, double> stock = new() { [Other] = 100, [Chest] = 10 };
        foreach (var choices in new[] { new[] { single, pack }, new[] { pack, single } })
        {
            var run = Run(count, choices, stock, prices: prices);
            Assert.True(run.Reached);
            var paid = Assert.Single(Payments(run));
            Assert.Equal(key, paid.Id);
            Assert.Equal(uses, paid.Uses);
            Assert.Equal(count / 10.0, run.Hours, 8);
            Assert.Equal(count, run.End.Stock("arrows"));
            Assert.Equal(uses * (key == single.Key ? 1 : 10) - count, run.End.Stock(Item));
        }
    }

    [Fact]
    public void Unpriced_stock_is_conserved_and_free_ingredients_cost_nothing()
    {
        var rare = Make(PlanRecipe.Upgrade, Other);
        var pack = Make(PlanRecipe.Open, Chest);
        Dictionary<string, double> stock = new() { [Other] = 3, [Chest] = 10 };
        Assert.Equal(pack.Key, Assert.Single(Payments(Run(3, [rare, pack], stock))).Id);
        Dictionary<string, double?> prices = new() { [Other] = 2, [Chest] = null };
        Assert.Equal(rare.Key, Assert.Single(Payments(Run(3, [rare, pack], stock, prices: prices))).Id);
        var free = Run(3, [rare, pack], stock, prices: prices, free: Chest);
        Assert.Equal(pack.Key, Assert.Single(Payments(free)).Id);
        Assert.Equal(10, free.End.Stock(Chest));
        var limited = Run(3, [rare, pack], new() { [Other] = 2 }, prices: prices);
        Assert.False(limited.Reached);
        // A whole-action goal with no funded route leaves the stock intact.
        Assert.Empty(Payments(limited));
        Assert.Equal(2, limited.End.Stock(Other));
    }

    [Theory]
    [InlineData(100, 1, 90)]
    [InlineData(10, 4, 0)]
    public void Shop_uses_stop_at_the_limit_or_wallet_before_switching(double coins, int limit, double left)
    {
        var spend = Make(PlanRecipe.Upgrade, Other);
        var shop = Make(PlanRecipe.Shop, "tips", 2) with
        {
            Costs = Empty, MaxUses = limit, Currencies = new Dictionary<string, double> { [UnitCosts.Gold] = 10 },
        };
        var run = Run(5, [spend, shop], new() { [Other] = 10 },
            prices: new() { [Other] = 3, [UnitCosts.Gold] = .1 }, coins: coins);
        Assert.True(run.Reached);
        var payments = Payments(run);
        Assert.Equal([shop.Key, spend.Key], payments.Select(p => p.Id));
        Assert.Equal(1, payments[0].Uses);
        Assert.Equal(3, payments[1].Uses);
        Assert.Equal(7, run.End.Stock(Other));
        Assert.Equal(left, run.End.Currencies[UnitCosts.Gold].Value, 8);
        Assert.Equal(1, run.End.ShopPurchases["tips"]);
        Assert.Equal(.5, run.Hours, 8);
    }

    [Fact]
    public void Two_partial_payments_can_supply_a_batch_but_cannot_spend_the_same_material_twice()
    {
        var first = Make(PlanRecipe.Upgrade, Other, 4);
        var second = Make(PlanRecipe.Open, Chest, 3);
        var run = Run(7, [first, second], new() { [Other] = 1, [Chest] = 1 });
        Assert.True(run.Reached);
        Assert.Equal(7, run.End.Stock("arrows"));
        Assert.Equal(0, run.End.Stock(Chest));
        Assert.Equal(0, run.End.Stock(Other));
        Assert.Equal(2, Payments(run).Length);

        var overlap = Make(PlanRecipe.Shop, Other, 3);
        var blocked = Run(7, [first, overlap], new() { [Other] = 1 });
        Assert.False(blocked.Reached);
        Assert.Empty(Payments(blocked));
        Assert.Equal(1, blocked.End.Stock(Other));
    }

    [Theory]
    [InlineData(8, 95)]
    [InlineData(11, 119)]
    [InlineData(12, 140)]
    [InlineData(14, 148)]
    [InlineData(15, 169)]
    [InlineData(16, 172)]
    [InlineData(17, 172)]
    public void Whole_packs_can_be_combined_with_smaller_payments_to_avoid_waste(int need, double cost)
    {
        Dictionary<string, double?> prices = new() { ["one"] = 21, ["seven"] = 74, ["ten"] = 98 };
        var run = Run(need, [Make(PlanRecipe.Open, "one"), Make(PlanRecipe.Open, "seven", 7), Make(PlanRecipe.Open, "ten", 10)],
            new() { ["one"] = 25, ["seven"] = 4, ["ten"] = 2 }, prices: prices);
        Assert.True(run.Reached);
        Assert.Equal(cost, RecipeCost.Total(run, prices, null).Hours);
        Assert.Equal(need / 10.0, run.Hours, 8);
        Assert.Equal(need, run.End.Stock("arrows"));
    }

    [Fact]
    public void Whole_payment_combinations_match_exhaustive_small_inventories()
    {
        var random = new Random(915);
        for (int t = 0; t < 120; t++)
        {
            int a = random.Next(1, 5), b = random.Next(1, 5), c = random.Next(1, 5);
            int x = random.Next(1, 8), y = random.Next(1, 8), z = random.Next(1, 8);
            int px = random.Next(1, 30), py = random.Next(1, 30), pz = random.Next(1, 30);
            int goal = random.Next(1, Math.Min(50, a * x + b * y + c * z) + 1);
            int cheapest = int.MaxValue;
            for (int i = 0; i <= a; i++)
            for (int j = 0; j <= b; j++)
            for (int k = 0; k <= c; k++)
                if (i * x + j * y + k * z >= goal)
                    cheapest = Math.Min(cheapest, i * px + j * py + k * pz);
            Dictionary<string, double?> prices = new() { ["x"] = px, ["y"] = py, ["z"] = pz };
            var run = Run(goal, [Make(PlanRecipe.Upgrade, "x", x), Make(PlanRecipe.Open, "y", y), Make(PlanRecipe.Shop, "z", z)],
                new() { ["x"] = a, ["y"] = b, ["z"] = c }, prices: prices);
            Assert.True(run.Reached);
            Assert.Equal(cheapest, RecipeCost.Total(run, prices, null).Hours);
            Assert.Equal(cheapest, (a - run.End.Stock("x")) * px + (b - run.End.Stock("y")) * py + (c - run.End.Stock("z")) * pz, 8);
            Assert.Equal(goal, run.End.Stock("arrows"), 8);
        }
    }
}
