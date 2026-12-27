// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

public class GoldSpendingTests
{
    private const string Skill = "test", Entity = "Test:Skill";
    private static readonly Dictionary<string, double> Empty = [];
    private static Dictionary<string, double> Amount(string item, double quantity) => new() { [item] = quantity };
    private static readonly Upgrade Tool = new("tool", "Tool", Empty, Amount(UnitCosts.Gold, 30));

    private static WorldSnapshot Start(double coins) => new()
    {
        Time = DateTime.UnixEpoch,
        Xp = WorldSnapshot.Empty<Flow>().Add(Entity, new(0)),
        Currencies = WorldSnapshot.Empty<Flow>().Add(UnitCosts.Gold, new(coins)),
        Bank = WorldSnapshot.Empty<Flow>().Add("chest", new(1)),
    };

    private sealed class Rates(bool supply = false) : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Entity;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string skillKey) =>
        [
            new("earn", "Earn", true, 1, 100, 1, Empty, supply ? Amount("tool", 1) : Empty,
                Earns: Amount(UnitCosts.Gold, 30)),
        ];

        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) => id == "tool" ?
        [
            new("open:chest", PlanRecipe.Open, "Open", Amount("tool", 1), Amount("chest", 1),
                Empty, true, null, null, Empty),
            new("shop:tool", PlanRecipe.Shop, "Buy", Amount("tool", 1), Empty,
                Amount(UnitCosts.Gold, 30), true, null, null, Empty),
        ] : [];
    }

    private sealed class Detour : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => c.Rows[0];
        public WorldAction? Act(Choice c) => c.World.ShopPurchases.ContainsKey(Tool.Id)
            ? null : new(Tool.Id, Tool.Name, 1, w => Upgrades.Buy(w, Tool));
    }

    [Theory]
    [InlineData(.5, 0, 0, 50)]
    [InlineData(2, 30, 30, 50)]
    public void Upgrade_is_paid_only_when_the_detour_ends_and_earning_the_price_back_does_not_hide_it(
        double horizon, double earned, double spent, double left)
    {
        var run = EventLoop.Run(Start(50), new Rates(), Skill, new WorldGoal.Xp(Entity, 100), new Detour(),
            new LoopOptions { HorizonHours = horizon });
        Assert.Contains(run.Events, e => e.Event is ActionTaken);
        Assert.Equal(new GoldFlow(50, earned, spent, left), GoldFlow.Of(run));
    }

    [Theory]
    [InlineData(100, 50, "shop:tool", 30)]
    [InlineData(10, 50, "open:chest", 0)]
    [InlineData(100, 29, "open:chest", 0)]
    public void Gold_value_changes_the_cheaper_payment_but_does_not_fund_a_missing_coin_or_delay_the_run(
        double income, double coins, string chosen, int paid)
    {
        var options = new LoopOptions
        {
            WholeActions = true, Suppliers = [Skill],
            ReplacementHours = new Dictionary<string, double?> { ["chest"] = 1, [UnitCosts.Gold] = 1 / income },
        };
        var goal = new WorldGoal.Actions(1) { RowIds = new HashSet<string> { "earn" } };
        var run = EventLoop.Run(Start(coins), new Rates(true), Skill, goal, new ProductionPolicy(), options);
        Assert.True(run.Reached);
        Assert.Equal(chosen, Assert.Single(run.Events.Select(e => e.Event).OfType<Converted>()).Id);
        Assert.Equal(new GoldFlow(coins, 30, paid, coins + 30 - paid), GoldFlow.Of(run));
        Assert.Equal(1, run.Hours);
        var search = new SearchOptions { Loop = options };
        Assert.Equal(coins >= 30 ? 0.0 : (double?)null, search.Price(Start(coins), Tool));
    }
}
