// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Xunit;

namespace Melvor.Core.Tests;

public class HuntingOrderTests
{
    private static Dictionary<string, double> Qty(string id, double value) => new() { [id] = value };
    private static readonly PlanRow Animal = new("hare", "Hare", true, 1, 10, 10, Qty("meat", 10), Qty("trap", 15))
    {
        Hunt = new("trap", false, null, "Trap"), Trapping = new(0.5, 0.5, 0), RecipeInputs = Qty("trap", 1),
    };

    private static readonly PlanRow Make = new("make", "Make traps", true, 1, 0, 1, Qty("trap", 1), new Dictionary<string, double>());

    private sealed class Rates(PlanRow[] main, params PlanRow[] suppliers) : IWorldRates
    {
        public string SkillEntity(string k) => "T:" + k;
        public string SkillKey(string entity) => entity[2..];
        public int TechniqueCap(string id) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k) => k switch
        {
            "hunting" => main,
            "supply" => suppliers,
            _ => [],
        };
    }

    private static readonly LoopOptions Loop = new()
    {
        WholeActions = true, Suppliers = ["supply"], HuntingOrders = new(LuckLevel.Practical),
    };
    private static readonly WorldSnapshot Start = new()
    {
        Bank = WorldSnapshot.Empty<Flow>().Add("trap", new(15)),
    };

    private static WorldRun Hunt(Rates rates, LoopOptions options) =>
        EventLoop.Run(Start, rates, "hunting", new WorldGoal.Actions(10) { RowIds = new HashSet<string> { "hare" } },
            new ProductionPolicy(options.IsFree), options);

    [Fact]
    public void The_extra_order_covers_misses_even_on_a_hunt_without_journal_xp()
    {
        // Ten catches cost 10 plus the number of misses in ten fair rolls.
        // P(cost <= 16) = 848/1024, so the 84th percentile needs 17.
        var rates = new Rates([Animal], Make);
        var plan = Hunt(rates, Loop);
        Assert.True(plan.Reached);
        var craft = Assert.Single(plan.Stretches, s => s.RowId == "make");
        Assert.Equal(2, craft.Actions);
        var hunt = Assert.Single(plan.Stretches, s => s.RowId == "hare");
        Assert.Equal(15, hunt.Costs["trap"]);
        Assert.Equal(2, plan.End.Stock("trap"));
        Assert.Equal(3, plan.Hours);
        var stock = HuntingStock.Measure(hunt, LuckLevel.Practical, default)!;
        Assert.Equal(17, Assert.Single(stock.Items).Available);
        Assert.True(stock.Covered >= stock.Chance);
        Assert.Equal(1, Hunt(rates, Loop with { HuntingOrders = null }).Hours);
        Assert.Equal(1, Hunt(rates, Loop with { HuntingOrders = new(LuckLevel.Optimistic) }).Hours);
    }

    [Fact]
    public void A_hunt_can_still_start_if_only_the_extra_traps_are_unavailable()
    {
        var plan = Hunt(new Rates([Animal]), Loop);
        Assert.True(plan.Reached);
        var hunt = Assert.Single(plan.Stretches);
        Assert.Equal("hare", hunt.RowId);
        Assert.Equal(0, plan.End.Stock("trap"));
        var stock = HuntingStock.Measure(hunt, LuckLevel.Practical, default)!;
        var line = Assert.Single(stock.Items);
        Assert.Equal(17, line.Ready);
        Assert.Equal(15, line.Available);
        Assert.True(stock.Covered < stock.Chance);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Paid_stock_can_change_the_fastest_method_for_actions_and_xp(bool levels)
    {
        var slow = Animal with
        {
            Variant = "bare", ActionsPerHour = 8, XpPerHour = 8, Hunt = new(null, true, null, "Trapless"),
            Costs = new Dictionary<string, double>(), RecipeInputs = new Dictionary<string, double>(),
        };
        var rates = new Rates([Animal, slow], Make);
        WorldRun Run(LoopOptions options) => levels
            ? EventLoop.Run(Start, rates, "hunting", new WorldGoal.Xp("T:hunting", 10), new RunnablePolicy(), options)
            : Hunt(rates, options);
        var stocked = Run(Loop);
        Assert.True(stocked.Reached);
        Assert.Equal(1.25, stocked.Hours);
        Assert.Equal(15, stocked.End.Stock("trap"));
        var average = Run(Loop with { HuntingOrders = null });
        Assert.True(average.Reached);
        Assert.Equal(1, average.Hours);
        Assert.Equal(0, average.End.Stock("trap"));
    }

    [Fact]
    public void Reused_orders_match_fresh_joint_estimates_for_each_stock_level_and_journal_history()
    {
        var orders = new HuntingOrders(LuckLevel.Cautious);
        var cases = (from t in new[] { 0, 10, 19, 40 }
                     from b in new[] { 0, 12, 24, 50 }
                     from n in new[] { 2, 8 }
                     select new HuntSupplies("trap", t, "bait", b,
                         [new(new(0.4, 0.1, 0.35), n), new(new(0.65, 0.05, 0.35), 12)])).ToArray();
        foreach (var hunt in cases.Concat(cases.Reverse()))
        {
            var input = hunt with { Groups = [.. hunt.Groups] };
            Assert.Equal(HuntingStock.Estimate(hunt, 0.90)!.Items, orders.Quote(input));
        }
    }

    [Fact]
    public void The_trap_index_picks_up_an_additional_package_without_changing_data_order()
    {
        using var data = new GameData();
        data.AddPackage("""{"Namespace":"A","Objects":{"Item":[{"Id":"first","Capabilities":{"MelvorBase:HuntingTrap":{"TrapType":"A:type"}}}]}}"""u8.ToArray());
        Assert.Equal("A:first", Assert.Single(Hunting.TrapsOfType(data, "A:type")).Id);
        data.AddPackage("""{"Namespace":"B","Objects":{"Item":[{"Id":"second","Capabilities":{"MelvorBase:HuntingTrap":{"TrapType":"A:type"}}}]}}"""u8.ToArray());
        Assert.Equal(["A:first", "B:second"], Hunting.TrapsOfType(data, "A:type").Select(x => x.Id));
        Assert.Empty(Hunting.TrapsOfType(data, "Other"));
    }

    [Fact]
    public void A_continuing_hunt_bounds_the_other_time_quotes_but_the_first_equal_method_still_wins()
    {
        var slower = Animal with { ActionsPerHour = 5, Costs = Qty("expensive", 10), Variant = "slow" };
        var tied = Animal with { Variant = "earlier" };
        var choice = new Choice(Start, 1, "hunting", [slower, tied, Animal], Animal, [new JournalLevelUp(Animal.RowId, 3)], false)
        {
            WholeActions = true, AmountLeft = 10, HuntOrder = (_, _, _, _) => null,
            BatchUnitHours = (_, _, _, _) => throw new InvalidOperationException("The slower animal already takes twice as long."),
        };
        var policy = new ProductionPolicy();
        Assert.Same(tied, policy.Choose(choice));
        Assert.Same(Animal, policy.Choose(choice with { Rows = [slower, Animal, tied] }));
    }

    [Fact]
    public void Compare_prefers_the_method_that_can_actually_be_stocked_at_the_selected_luck()
    {
        var steady = Animal with
        {
            Variant = "other", Hunt = new("other", false, null, "Steady trap"), Trapping = new(1, 0, 0),
            ActionsPerHour = 8, XpPerHour = 8, Costs = Qty("other", 8), RecipeInputs = Qty("other", 1),
        };
        var rates = new Rates([Animal, steady], Make with { Gives = Qty("other", 10) });
        var plan = Hunt(rates, Loop);
        Assert.True(plan.Reached);
        Assert.Equal(15, plan.End.Stock("trap"));
        Assert.Equal(2.25, plan.Hours);
        var stock = HuntingStock.Measure(plan.Stretches[^1], LuckLevel.Practical, default)!;
        Assert.Equal(1, stock.Covered);
        var average = Hunt(rates, Loop with { HuntingOrders = null });
        Assert.Equal(1, average.Hours);
    }
}
