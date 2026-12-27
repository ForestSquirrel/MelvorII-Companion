// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class RecipeInputTests
{
    private static Dictionary<string, double> Stock(string id, double value) => new() { [id] = value };

    private static WorldSnapshot Start(double ore) => new() { Bank = WorldSnapshot.Empty<Flow>().Add("ore", new(ore)) };

    // Ten ore per part, with ten percent preservation. An expected nine
    // consumed items still require a pile of ten at the start of the craft.
    private sealed class Rates(double spend = 9, bool alternative = false) : IWorldRates
    {
        public string SkillEntity(string key) => "T:" + key;
        public string SkillKey(string entity) => entity[2..];
        public int TechniqueCap(string id) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key switch
        {
            "make" => [
                new("part", "Part", true, 1, 100, 10, Stock("part", 10), Stock("ore", spend * 10)) { RecipeInputs = Stock("ore", 10) },
                new("slow", "Slow", alternative, 1, 50, 5, Stock("part", 5), Stock("ore", 5)) { RecipeInputs = Stock("ore", 1) },
            ],
            "mine" => [new("ore", "Ore", true, 1, 10, 10, Stock("ore", 10), new Dictionary<string, double>())],
            "assemble" => [new("frame", "Frame", true, 1, 10, 1, Stock("frame", 1), Stock("part", 2)) { RecipeInputs = Stock("part", 2) }],
            _ => [],
        };
    }

    [GameDataFact]
    public void The_game_truncates_ingredient_discounts_before_preserving_a_craft()
    {
        var mods = new ModifierSet();
        ModifierEntry Bonus(string stat, double amount) => new(new("Test", stat), "MelvorBase:ArtisanAction",
            stat, new HashSet<string>(), amount, false, null, null);
        mods.AddRange([Bonus("PercentIngredientCost", -0.15), Bonus("PreservationChance", 0.25)]);
        var recipe = TestEnv.Data.Get("ArtisanRecipe", "MelvorBase:CopperPlatebody")!;
        var craft = Artisan.Calculate(TestEnv.Data, recipe, mods, "MelvorBase:Smithing", 99);
        var bars = Assert.Single(craft.Ingredients);
        Assert.Equal(4, bars.Required); // 5 reduced to 4.25, truncated to 4.
        Assert.Equal(3, bars.PerAction);
        Assert.Equal(0, bars.HoursCoveredBy(3));
        Assert.Equal(1, bars.HoursCoveredBy(6) * craft.CraftsPerHour, 9);
        Assert.Equal(2, bars.HoursCoveredBy(7) * craft.CraftsPerHour, 9);
    }

    private sealed class Smithing : IWorldRates
    {
        public string SkillEntity(string key) => "T:smith";
        public string SkillKey(string entity) => "smith";
        public int TechniqueCap(string id) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
        [
            new("bar", "Bar", true, 1, 10, 10, Stock("bar", 15), new Dictionary<string, double>()),
            new("tool", "Tool", true, 1, 50, 10, Stock("tool", 10), Stock("bar", 25)) { RecipeInputs = Stock("bar", 3) },
        ];
    }

    [Fact]
    public void Whole_supplier_and_consumer_orders_match_individual_crafts_at_every_xp_boundary()
    {
        // Each smelt gives 1 XP and 1.5 expected bars. Tools award 5 XP,
        // need three bars in hand and use 2.5 on average. No level unlocks.
        foreach (int initial in new[] { 0, 1, 2 })
        for (int target = 1; target <= 80; target++)
        {
            int smelts = 0, tools = 0;
            double stock = initial;
            while (smelts + 5 * tools < target)
                if (stock < 3) { stock += 1.5; smelts++; }
                else { stock -= 2.5; tools++; }
            var goal = new WorldGoal.Xp("T:smith", target) { RowIds = new HashSet<string> { "tool" } };
            var start = new WorldSnapshot { Bank = WorldSnapshot.Empty<Flow>().Add("bar", new(initial)) };
            var result = EventLoop.Run(start, new Smithing(), "smith", goal, new RunnablePolicy(),
                new LoopOptions { Suppliers = ["smith"], WholeActions = true });
            Assert.True(result.Reached);
            Assert.Equal(tools, result.End.Stock("tool"), 8);
            Assert.Equal(stock, result.End.Stock("bar"), 8);
            Assert.Equal(smelts + 5 * tools, result.End.Xp["T:smith"].Value, 8);
            Assert.Equal((smelts + tools) / 10d, result.Hours, 8);
        }
    }

    private static WorldRun Order(WorldSnapshot w, bool whole, double spend = 9, bool gather = false, bool free = false) =>
        EventLoop.Run(w, new Rates(spend), "make", new WorldGoal.Actions(2) { RowIds = new HashSet<string> { "part" } },
            new ProductionPolicy(_ => free), new LoopOptions { WholeActions = whole, Suppliers = gather ? ["mine"] : [], IsFree = _ => free });

    [Theory]
    [InlineData(9, 0, 9)]
    [InlineData(10, 1, 1)]
    [InlineData(18, 1, 9)]
    [InlineData(19, 2, 1)]
    public void The_last_craft_needs_a_full_bill_but_spends_only_the_mean(double ore, int parts, double left)
    {
        foreach (bool whole in new[] { false, true })
        {
            var run = Order(Start(ore), whole);
            Assert.Equal(parts == 2, run.Reached);
            Assert.Equal(parts, run.End.Stock("part"), 8);
            Assert.Equal(left, run.End.Stock("ore"), 8);
            Assert.Equal(parts / 10d, run.Hours, 8);
        }
    }

    [Theory]
    [InlineData(0, 19)]
    [InlineData(9, 10)]
    [InlineData(18, 1)]
    [InlineData(19, 0)]
    public void Gathering_pays_only_for_the_shortfall_including_the_final_reserve(int ore, int mined)
    {
        foreach (bool whole in new[] { false, true })
        {
            var run = Order(Start(ore), whole, gather: true);
            Assert.True(run.Reached);
            Assert.Equal((mined + 2) / 10d, run.Hours, 8);
            Assert.Equal(1, run.End.Stock("ore"), 8);
            Assert.Equal(2, run.End.Stock("part"), 8);
        }
    }

    [Theory]
    [InlineData(0, 9, 2.1, 2)]
    [InlineData(0, 9, 2.0, 1)]
    [InlineData(9, 9, 1.2, 2)]
    [InlineData(9, 0, 0.3, 2)]
    [InlineData(9, 0, 0.15, 0)]
    public void Supply_time_is_reserved_for_the_full_bill_in_a_limited_window(int ore, int spend, double hours, int parts)
    {
        var world = Start(ore);
        var row = new Rates(spend).Rows(world, "make")[0];
        double available = EventLoop.WindowBatch(world, row, hours, null, _ => 0.1);
        Assert.Equal(parts, available * row.ActionsPerHour, 8);
    }

    [Fact]
    public void Guaranteed_preservation_still_needs_one_full_stack_and_keeps_it()
    {
        Assert.False(Order(Start(9), true, spend: 0).Reached);
        var run = Order(Start(9), true, spend: 0, gather: true);
        Assert.True(run.Reached);
        Assert.Equal(10, run.End.Stock("ore"), 8);
        Assert.Equal(0.3, run.Hours, 8);
        Assert.Equal(2, run.End.Stock("part"), 8);
    }

    [Fact]
    public void Protected_ore_cannot_qualify_a_recipe_and_free_inputs_need_no_stock()
    {
        var locked = Start(19) with { LockedBank = WorldSnapshot.Empty<long>().Add("ore", 10) };
        var blocked = Order(locked.ReserveStock(true, null), true);
        Assert.False(blocked.Reached);
        Assert.Equal(19, blocked.End.OwnedStock("ore"));
        Assert.Equal(0, blocked.End.Stock("part"));
        Assert.True(Order(locked.ReserveStock(false, null), true).Reached);
        var free = Order(Start(0), true, free: true);
        Assert.True(free.Reached);
        Assert.Equal(0, free.End.Stock("ore"));
    }

    [Fact]
    public void Training_and_production_can_choose_an_affordable_alternative()
    {
        var rates = new Rates(alternative: true);
        var w = Start(9);
        var xp = EventLoop.Run(w, rates, "make", new WorldGoal.Xp("T:make", 10), new RunnablePolicy());
        var parts = EventLoop.Run(w, rates, "make", new WorldGoal.Actions(1), new ProductionPolicy());
        foreach (var run in new[] { xp, parts })
        {
            Assert.True(run.Reached);
            Assert.Equal("slow", Assert.Single(run.Merged()).RowId);
            Assert.Equal(8, run.End.Stock("ore"), 8);
        }
    }

    [Theory]
    [InlineData(9, 19, 18)]
    [InlineData(0, 10, 0)]
    public void Merging_crafts_at_a_level_boundary_counts_the_final_reserve_once(double spend, int ready, int used)
    {
        var world = Start(ready) with { Xp = WorldSnapshot.Empty<Flow>().Add("T:make", new(78)) };
        var order = Order(world, true, spend);
        Assert.True(order.Reached);
        Assert.Equal(2, order.Stretches.Count);
        Assert.All(order.Stretches, step => Assert.Equal(10, step.Ingredients!["ore"]));
        var merged = Assert.Single(order.Merged());
        Assert.Equal(ready, merged.Ingredients!["ore"]);
        Assert.Equal(used, merged.Costs.GetValueOrDefault("ore"), 8);
        Assert.Equal(ready - used, order.End.Stock("ore"), 8);
        var free = Order(world, true, spend, free: true);
        Assert.Null(Assert.Single(free.Merged()).Ingredients);
    }

    [Fact]
    public void A_nested_supplier_gets_the_missing_ore_and_leaves_the_surplus()
    {
        var run = EventLoop.Run(Start(18), new Rates(), "assemble", new WorldGoal.Actions(1),
            new ProductionPolicy(), new LoopOptions { WholeActions = true, Suppliers = ["make", "mine"] });
        Assert.True(run.Reached);
        Assert.Equal(1.3, run.Hours, 8);
        Assert.Equal(1, run.End.Stock("ore"), 8);
        Assert.Equal(0, run.End.Stock("part"), 8);
        Assert.Equal(1, run.End.Stock("frame"), 8);
    }
}

public partial class WorldViewTests
{
    [GameDataFact]
    public void Materials_round_up_the_ready_stock_once_and_exclude_free_inputs()
    {
        // Iron Anvil grants 3% Smithing preservation. Each bar starts with
        // one of each ingredient. 34 crafts spend 32.98 but need 33.01.
        using var shop = new MemoryStream();
        using (var writer = new BinaryWriter(shop))
        {
            writer.Write(false); writer.Write(false); writer.Write(false);
            writer.Write(1); writer.Write(0);
            writer.Write(1); writer.Write(1); writer.Write("MelvorBase:IronAnvil");
        }
        byte[] save = FormatTests.SyntheticSave(version: 34,
            bankItems: new Dictionary<string, int> { [IronOre] = 34, [Coal] = 34 },
            extra: new Dictionary<string, (string, byte[])>
            {
                ["MelvorBase:Shop"] = ("Shop", shop.ToArray()),
                ["MelvorBase:Smithing"] = ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(50))),
            });
        using var watch = SyntheticPlanner(out _, save);
        var (view, _) = Setup(out _, source: watch);
        var order = new WorldPlanRequestDto("actions", "smithing", Count: 34, Rows: [Steel]);
        WorldProductionStepDto Step(WorldPlanRequestDto req)
        {
            var result = Wait(view, view.Start(req));
            Assert.True(result.Reached, result.OutOfReach);
            return Assert.Single(result.Stretches, s => s.RowId == Steel).Production!;
        }

        var paid = Step(order);
        Assert.Equal(34, paid.Actions);
        Assert.Equal(new[] { Coal, IronOre }.Order(), paid.RequiredIngredients!.Select(p => p.Item.Id).Order());
        Assert.All(paid.RequiredIngredients!, p => Assert.Equal(34, p.Quantity));
        Assert.Equal(2, paid.Supplies.Count);
        Assert.All(paid.Supplies, p => Assert.Equal(32.98, p.Quantity, 8));

        var partial = Step(order with { Whitelist = [Coal] });
        Assert.Equal(IronOre, Assert.Single(partial.RequiredIngredients!).Item.Id);
        Assert.Null(Step(order with { FreeInputs = true }).RequiredIngredients);
    }

    [GameDataFact]
    public void World_recipes_keep_the_full_game_quantities_separate_from_expected_consumption()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(95));
        var calc = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch);
        var world = calc.Snapshot(watch.Current!);
        var rates = new WorldPlanRates(planner, new([]));
        var seen = new HashSet<(string Type, string Id)>();
        foreach (var (key, _) in CalcView.SkillKeys)
        {
            var type = calc.SourceType(key);
            if (type is not ("ArtisanRecipe" or "HerbloreRecipe" or "CookingRecipe" or "FiremakingRecipe")) continue;
            foreach (var row in rates.Rows(world, key))
            {
                var recipe = TestEnv.Data.Get(type, row.RowId)!;
                var items = recipe.Json.GetProperty("Ingredients").GetProperty("Items").EnumerateArray();
                var bill = items.ToDictionary(i => i.GetProperty("Item").GetString()!, i => i.GetProperty("Quantity").GetDouble());
                Assert.Equal(bill, row.RecipeInputs);
                foreach (var id in bill.Keys)
                {
                    Assert.True(row.Costs.ContainsKey(id));
                    Assert.InRange(row.Costs[id] / row.ActionsPerHour, 0, bill[id] + 1e-9);
                }
                seen.Add((type, row.RowId));
            }
        }
        string[] types = ["ArtisanRecipe", "HerbloreRecipe", "CookingRecipe", "FiremakingRecipe"];
        var unlisted = types.SelectMany(TestEnv.Data.OfType).Select(r => (r.Type, r.Id)).Except(seen);
        Assert.Equal(SkillAndStatisticsTests.UnlistedRecipes.Order(), unlisted.Select(r => $"{r.Type}:{r.Id}").Order());
        Assert.Equal(976, seen.Count);
    }
}
