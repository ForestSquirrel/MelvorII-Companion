using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class RecipeTrainingTests
{
    private static Dictionary<string, double> Qty(string id, double q) => new() { [id] = q };

    private static WorldSnapshot Bank(params (string Item, int Qty)[] stock)
    {
        var bank = WorldSnapshot.Empty<Flow>().ToBuilder();
        foreach (var (id, count) in stock) bank[id] = new(count);
        return new WorldSnapshot { Bank = bank.ToImmutable() };
    }

    private static PlanRow Row(string name, double speed, string? cost, string product = "result") =>
        new(name, name, true, 1, speed, speed, Qty(product, speed), cost is null ? [] : Qty(cost, speed))
        {
            RecipeInputs = cost is null ? null : Qty(cost, 1),
        };

    private sealed class Rates(PlanRow[] main, params PlanRow[] suppliers) : IWorldRates
    {
        public string SkillEntity(string k) => "T:" + k;
        public string SkillKey(string entity) => entity[2..];
        public int TechniqueCap(string id) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k) => k switch
        {
            "make" => main,
            "supply" => suppliers,
            _ => [],
        };
    }

    private static readonly LoopOptions Loop = new() { WholeActions = true, Suppliers = ["supply"] };

    private static WorldRun Run(WorldSnapshot w, Rates rates, WorldGoal.Xp goal, LoopOptions? options = null) =>
        EventLoop.Run(w, rates, "make", goal, new RunnablePolicy(options?.IsFree, 1d / 60), options ?? Loop);

    [Fact]
    public void One_ready_craft_does_not_make_an_expensive_recipe_the_fastest_way_to_level()
    {
        var world = Bank(("ore", 1), ("wood", 60));
        var rates = new Rates([Row("fast", 1800, "ore"), Row("slow", 900, "wood")], Row("mine", 60, null, "ore"));
        var goal = new WorldGoal.Xp("T:make", 60);
        var run = Run(world, rates, goal);
        Assert.True(run.Reached);
        Assert.Equal("slow", Assert.Single(run.Merged()).RowId);
        Assert.Equal(4d / 60, run.Hours, 8);
        Assert.Equal(1, run.End.Stock("ore"));
        var free = Run(world, rates, goal, Loop with { IsFree = id => id == "ore" });
        Assert.Equal("fast", Assert.Single(free.Merged()).RowId);
        Assert.Equal(2d / 60, free.Hours, 8);
        var forced = Run(world, rates, goal with { FastestXp = true });
        Assert.True(forced.Reached);
        Assert.Equal(["fast", "mine", "fast"], forced.Merged().Select(s => s.RowId));
        Assert.Equal(59d / 60 + 2d / 60, forced.Hours, 8);
    }

    [Theory]
    [InlineData(5, false, 240)]
    [InlineData(45, true, 150)]
    public void Keep_the_stock_first_route_only_when_it_saves_enough_time(int ore, bool stockFirst, int seconds)
    {
        var world = Bank(("ore", ore), ("wood", 60));
        var rates = new Rates([Row("fast", 1800, "ore"), Row("slow", 900, "wood")]);
        var goal = new WorldGoal.Xp("T:make", 60);
        var options = new SearchOptions { Loop = Loop };
        var chosen = HorizonSearch.CompareSupplyOrders(world, rates, "make", goal, new RunnablePolicy(), options);
        Assert.Equal(stockFirst, chosen.Loop.StockFirst);
        var run = Run(world, rates, goal, chosen.Loop);
        Assert.True(run.Reached);
        Assert.Equal(seconds, run.Hours * 3600, 7);
        Assert.Equal(60, run.End.Stock("result"), 7);
        Assert.Equal(stockFirst ? 2 : 1, run.Merged().Count);
        Assert.Equal(ore, world.Stock("ore"));
    }

    [Fact]
    public void Gather_only_the_missing_ingredients_before_short_nested_runs()
    {
        var world = Bank(("part", 2), ("ore", 2));
        var rates = new Rates([Row("finish", 3600, "part")],
            Row("part", 3600, "ore", "part"), Row("mine", 3600, null, "ore"));
        var run = Run(world, rates, new("T:make", 10));
        Assert.True(run.Reached);
        var steps = run.Merged();
        Assert.Equal(["mine", "part", "finish"], steps.Select(s => s.RowId));
        Assert.Equal([6d, 8d, 10d], steps.Select(s => s.Actions));
        Assert.Equal(24, run.Hours * 3600, 8);
        Assert.Equal(0, run.End.Stock("part"), 8);
        Assert.Equal(0, run.End.Stock("ore"), 8);
    }

    [Fact]
    public void Two_available_partial_sources_can_pay_for_the_whole_order_together()
    {
        var world = Bank(("ore", 4), ("wood", 6));
        var rates = new Rates([Row("finish", 3600, "part")],
            Row("smelt", 3600, "ore", "part"), Row("carve", 1800, "wood", "part"));
        var run = Run(world, rates, new("T:make", 10));
        Assert.True(run.Reached);
        Assert.Equal(26, run.Hours * 3600, 8);
        Assert.Equal(10, run.End.Stock("result"), 8);
        Assert.Equal(0, run.End.Stock("wood"), 8);
        Assert.Equal(0, run.End.Stock("ore"), 8);
    }

    [Fact]
    public void Refilling_a_short_stack_must_not_consume_the_last_ingredient_for_a_ready_craft()
    {
        var world = Bank(("ore", 1), ("fuel", 1));
        var finish = Row("finish", 3600, "ore") with
        {
            Costs = new Dictionary<string, double> { ["ore"] = 3600, ["fuel"] = 3600 },
            RecipeInputs = new Dictionary<string, double> { ["ore"] = 1, ["fuel"] = 1 },
        };
        var run = Run(world, new Rates([finish], Row("refine", 3600, "fuel", "ore")), new("T:make", 2));
        Assert.False(run.Reached);
        Assert.Equal("finish", Assert.Single(run.Merged()).RowId);
        Assert.Equal(1, run.End.Stock("result"), 8);
    }

    [Fact]
    public void A_faster_supplier_needing_more_slow_mining_loses_to_one_with_enough_wood()
    {
        var world = Bank(("ore", 1), ("wood", 10));
        var rates = new Rates([Row("finish", 3600, "part"), Row("other", 7200, "wood")],
            Row("smelt", 3600, "ore", "part"), Row("carve", 1800, "wood", "part"), Row("mine", 60, null, "ore"));
        var goal = new WorldGoal.Xp("T:make", 10) { RowIds = new HashSet<string> { "finish" } };
        var run = Run(world, rates, goal);
        Assert.True(run.Reached);
        Assert.Equal(["carve", "finish"], run.Merged().Select(s => s.RowId));
        Assert.Equal(30, run.Hours * 3600, 8);
        Assert.Equal(1, run.End.Stock("ore"));
        Assert.Equal(0, run.End.Stock("wood"), 8);
    }

    [Fact]
    public void Starting_from_scratch_can_still_leave_valuable_stock_after_a_level()
    {
        double next = ExperienceTable.XpForLevel(2);
        var prepare = Row("prepare", 1, null) with
        {
            XpPerHour = next, Gives = new Dictionary<string, double> { ["ore"] = 45, ["wood"] = 60 },
        };
        var world = Bank();
        var rates = new Rates([Row("fast", 1800, "ore"), Row("slow", 900, "wood"), prepare]);
        var goal = new WorldGoal.Xp("T:make", next + 60);
        var options = new SearchOptions { Loop = Loop };
        var choice = HorizonSearch.CompareSupplyOrders(world, rates, "make", goal, new RunnablePolicy(), options);
        Assert.True(choice.Loop.StockFirst);
        var run = Run(world, rates, goal, choice.Loop);
        Assert.True(run.Reached);
        Assert.Equal(["prepare", "fast", "slow"], run.Merged().Select(s => s.RowId));
        Assert.Equal(3600 + 150, run.Hours * 3600, 7);
        Assert.Equal(45, run.End.Stock("wood"), 8);
    }

    [Fact]
    public void Blocked_recipes_name_unavailable_inputs_once_and_ignore_free_or_obtainable_stock()
    {
        var make = Row("mix", 360, "herb") with
        {
            Costs = new Dictionary<string, double> { ["vial"] = 360, ["water"] = 360, ["herb"] = 360 },
            RecipeInputs = new Dictionary<string, double> { ["vial"] = 1, ["water"] = 1, ["herb"] = 1 },
        };
        var rates = new Rates([make, make with { RowId = "other" }, Row("closed", 720, "locked") with { Unlocked = false }],
            Row("craft", 720, null, "vial"));
        var run = Run(Bank(), rates, new("T:make", 10), Loop with { IsFree = id => id == "water" });
        Assert.False(run.Reached);
        Assert.Empty(run.Stretches);
        Assert.Equal(["herb"], Assert.IsType<Stuck>(run.Events.Last().Event).UnavailableIngredients);
    }

    [Fact]
    public void Report_only_the_ingredient_that_runs_out_at_the_stop()
    {
        var world = Bank(("ore", 3));
        var rates = new Rates([Row("smelt", 60, "ore"), Row("carve", 120, "wood")]);
        var goal = new WorldGoal.Xp("T:make", 5) { RowIds = new HashSet<string> { "smelt" } };
        var run = Run(world, rates, goal);
        Assert.False(run.Reached);
        Assert.Equal(3, Assert.Single(run.Stretches).Actions);
        Assert.Equal(["ore"], Assert.IsType<Stuck>(run.Events.Last().Event).UnavailableIngredients);
    }
}
