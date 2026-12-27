// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

public class SharedSuppliesTests
{
    private static readonly WorldSnapshot Start = new() { Time = DateTime.UnixEpoch };
    private static readonly WorldGoal Goal = new WorldGoal.Actions(1) { RowIds = new HashSet<string> { "sword" } };

    private static WorldStretch Supply(string item, double made, string? cost = null, double used = 1) =>
        new("forge", item, item, null, 0, 1, 1, 1, 0, 1,
            new Dictionary<string, double> { [item] = made, ["byproduct"] = 1 },
            cost is null ? new Dictionary<string, double>() : new Dictionary<string, double> { [cost] = used }, true)
        { SupplyItem = item };

    private static TimedEvent Convert(string item, string recipe) => new(0, new Converted(recipe, item, item, 1)
    {
        Gives = new Dictionary<string, double> { [item] = 3 },
        Costs = new Dictionary<string, double> { ["ore"] = 2 },
    }, new HashSet<WorldInput>());

    [Fact]
    public void Shared_supplies_count_net_output_once_per_goal_and_round_after_leftovers()
    {
        var start = Start with { Bank = Start.Bank.Add("ore", 12) };
        start = start.ReserveStock(false, new Dictionary<string, long> { ["ore"] = 10 });
        var supplies = new SharedSupplies(start, new HashSet<string>());
        // Two batches in one goal are still just one order. One unit
        // is used by the source itself and 0.6 remains in the bank.
        var first = start with { Bank = start.Bank.SetItem("ore", .6) };
        supplies.Observe(1, "forge", Goal, new(start, first,
            [Supply("ore", 2, "ore"), Supply("ore", 1.4)], [], true, 2));
        Assert.Empty(supplies.Orders());
        var end = first with { Bank = first.Bank.SetItem("ore", 1.2) };
        supplies.Observe(3, "forge", Goal, new(first, end, [Supply("ore", 2.8)], [], true, 1));
        var order = Assert.Single(supplies.Orders());
        Assert.Equal("ore", order.Item);
        Assert.Equal(16, order.Target);
        Assert.Equal(new[] { 1, 3 }, order.Goals);
        // Later unrelated gains must not erase the earlier requirement.
        supplies.Observe(4, "forge", Goal, new(end, start, [], [], true, 0));
        Assert.Equal(16, Assert.Single(supplies.Orders()).Target);
    }

    [Fact]
    public void Shared_supplies_do_not_add_an_action_to_round_an_expected_yield_up()
    {
        var supplies = new SharedSupplies(Start, new HashSet<string>());
        var first = Start with { Bank = Start.Bank.Add("ore", 3.8478 - 2.82) };
        var end = Start with { Bank = Start.Bank.Add("ore", 7.6956 - 7.52) };
        supplies.Observe(1, "forge", Goal, new(Start, first, [Supply("ore", 3.8478)], [], true, 1));
        supplies.Observe(2, "forge", Goal, new(first, end, [Supply("ore", 3.8478)], [], true, 1));
        Assert.Equal(7, Assert.Single(supplies.Orders()).Target);
    }

    [Fact]
    public void Shared_supplies_include_conversions_in_dependency_order_and_exclude_unrelated_work()
    {
        var supplies = new SharedSupplies(Start, new HashSet<string> { "explicit" });
        var run = new WorldRun(Start, Start,
            [
                Supply("blade", 2, "bar"), Supply("ore", 2),
                Supply("sword", 1), Supply("explicit", 1), Supply("gear", 1) with { ForUpgrade = "equip" },
                Supply("incidental", 1) with { SupplyItem = null },
            ],
            [Convert("bar", "smelt"), Convert("purchase", Planner.BuySource)], true, 4);
        supplies.Observe(1, "forge", Goal, run);
        supplies.Observe(2, "forge", Goal, run);
        var orders = supplies.Orders();
        Assert.Equal(new[] { "ore", "bar", "blade" }, orders.Select(o => o.Item));
        Assert.Equal(new[] { 4, 6, 4 }, orders.Select(o => o.Target));
        Assert.All(orders, o => Assert.Equal(new[] { 1, 2 }, o.Goals));
        Assert.Equal("ore", Assert.Single(supplies.RawIngredients(orders)).Item);
    }
}
