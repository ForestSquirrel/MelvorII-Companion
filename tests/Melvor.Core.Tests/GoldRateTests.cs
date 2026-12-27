// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Xunit;

namespace Melvor.Core.Tests;

public class GoldRateTests
{
    private static Dictionary<string, double> Qty(params (string Item, double N)[] quantities) =>
        quantities.ToDictionary(q => q.Item, q => q.N);

    private static PlanRow Row(string name, Dictionary<string, double> gives, Dictionary<string, double>? costs = null, double raw = 0) =>
        new(name, name, true, 1, 0, 100, gives, costs ?? [], Earns: Qty((UnitCosts.Gold, raw)));

    private static PlanRecipe Shop(string item, double gold, int pack = 1) =>
        new("shop:" + item, PlanRecipe.Shop, item, Qty((item, pack)), Qty(), Qty((UnitCosts.Gold, gold)), true, null, null, Qty());

    private static GoldComparison Quote(PlanRow[] rows, params PlanRecipe[] recipes) =>
        WorldGold.Compare(rows, id => id == "sale" ? 10 : id == "other" ? 2 : 0,
            item => recipes.Where(r => r.Gives.ContainsKey(item)).ToList());

    [Fact]
    public void Full_chain_uses_the_specific_method_and_prices_both_sales_and_coins_over_the_same_time()
    {
        var q = Quote([
            Row("craft", Qty(("sale", 24), ("other", 30)), Qty(("ore", 6), ("coal", 3)), raw: 100),
            Row("ore", Qty(("ore", 6)), Qty(("log", 10))),
            Row("study", Qty(("log", 10))),
            Row("coal", Qty(("coal", 3))),
            Row("another producer", Qty(("sale", 7))),
        ]);
        var best = Assert.IsType<GoldEstimate>(q.Best);
        Assert.Equal("craft", best.Row.Name);
        Assert.Equal(300, best.Sales);
        Assert.Equal(100, best.Raw);
        Assert.Equal(new SupplyCost(3, 0), best.Supplies);
        Assert.Equal(100, best.NetPerHour);
        Assert.Equal(70, q.Rows.Last().NetPerHour);
        Assert.Equal(1, q.Price!.HoursFor(UnitCosts.Gold, 100));
        Assert.Contains("craft", q.Price.Basis);
        Assert.Equal(1.0 / 3, q.UnitHours["ore"], 10);
        Assert.Equal(.01, q.UnitHours[UnitCosts.Gold]);
    }

    [Theory]
    [InlineData(30, 70, 0, 30)]
    [InlineData(60, 50, 1, 0)]
    [InlineData(110, 50, 1, 0)]
    public void A_higher_gross_rate_can_choose_the_wrong_supplier_until_GP_is_repriced(double fee, double rate, double time, double paid)
    {
        var q = Quote([
            Row("final", Qty(("sale", 10)), Qty(("product", 2))),
            Row("gather", Qty(("material", 3))),
            Row("locked", Qty(("material", 15))) with { Unlocked = false },
        ], Shop("material", fee, 3), Shop("product", 0, 2) with { Kind = PlanRecipe.Upgrade, Costs = Qty(("material", 3)) });
        Assert.Equal(rate, q.Best!.NetPerHour);
        Assert.Equal(new SupplyCost(time, paid), q.Best.Supplies);
        Assert.Equal((time + paid / rate) / 2, q.UnitHours["product"], 10);
    }

    [Fact]
    public void A_source_that_can_only_run_once_an_outside_order_and_an_unseeded_cycle_cannot_fund_sales()
    {
        var q = Quote([
            Row("sell", Qty(("sale", 1)), Qty(("a", 1))),
            Row("cycle", Qty(("a", 15)), Qty(("b", 1))),
            Row("cycle back", Qty(("b", 1)), Qty(("a", 1))),
        ], Shop("a", 1) with { MaxUses = 100 }, Shop("a", 1) with { Key = "unavailable", Available = false },
            Shop("b", 1) with { Key = "outside", Kind = "outside" },
            Shop("a", 1) with { Key = "other", Currencies = Qty(("token", 2)) });
        Assert.Null(q.Best);
        Assert.Null(q.Price);
        Assert.Null(Assert.Single(q.Rows).NetPerHour);
        Assert.Equal("a", q.Rows.Single().Missing);
    }

    [Fact]
    public void A_gain_cycle_never_discounts_its_own_seed_and_row_order_does_not_hide_a_real_source()
    {
        PlanRow[] rows = [
            Row("sell", Qty(("sale", 2)), Qty(("a", 1))),
            Row("cycle", Qty(("a", 15)), Qty(("b", 1))),
            Row("cycle back", Qty(("b", 1)), Qty(("a", 1))),
            Row("source", Qty(("a", 1))),
        ];
        Assert.Equal(10, Quote(rows).Best!.NetPerHour);
        Assert.Equal(10, Quote([.. rows.Reverse()]).Best!.NetPerHour);
    }

    [Fact]
    public void Prayer_points_can_come_from_burying_or_firemaking_and_are_never_counted_as_GP()
    {
        PlanRow[] rows = [
            Row("fight", Qty(), Qty((PrayerRules.Points, 12)), 120),
            Row("fire", Qty()) with { Earns = Qty((PrayerRules.Points, 4)) },
            Row("bones", Qty(("bone", 6))),
        ];
        var bury = Shop(PrayerRules.Points, 0, 2) with { Kind = PlanRecipe.Bury, Costs = Qty(("bone", 1)) };
        var q = Quote(rows, bury);
        Assert.Equal(60, Assert.Single(q.Rows).NetPerHour);
        Assert.Equal(30, Quote(rows).Best!.NetPerHour);
    }

    [Fact]
    public void Losses_stay_visible_without_creating_a_negative_or_free_currency_price()
    {
        var q = Quote([Row("costly", Qty(("sale", 1)), Qty((UnitCosts.Gold, 21)))]);
        Assert.Equal(-11, Assert.Single(q.Rows).NetPerHour);
        Assert.Null(q.Best);
        Assert.Null(q.Price);
        Assert.Empty(q.UnitHours);
    }

    [GameDataFact]
    public void Bank_sale_modifiers_respect_component_item_and_currency_and_truncate_each_unit()
    {
        const string item = "MelvorBase:IronsteelPlatebody", stat = "MelvorBase:ItemSale";
        long price = WorldGold.SellGp(TestEnv.Data, item);
        Assert.True(price > 0);
        var source = new ModifierSource("Guild", "Test");
        var mods = new ModifierSet();
        ModifierEntry Entry(string name, double value, params string[] context) =>
            new(source, stat, name, context.ToHashSet(), value, false, null, null);
        mods.AddRange([
            Entry("PercentPricePerItem", .125, ModifierSet.ComponentKey("MelvorBase:Bank", "ItemSales")),
            Entry("FlatPricePerItem", 2.75, "Item=" + item, "Currency=" + UnitCosts.Gold),
            Entry("FlatPricePerItem", 500, "Item=MelvorBase:Coal"),
            Entry("PercentPricePerItem", 1, "Currency=" + PrayerRules.Points),
            Entry("PercentPricePerItem", 10, ModifierSet.ComponentKey("MelvorBase:Bank", "ItemBurying")),
        ]);
        Assert.Equal((long)(price * 1.125 + 2.75), WorldGold.SellGp(TestEnv.Data, item, mods));
        Assert.Equal(0, WorldGold.SellGp(TestEnv.Data, UnitCosts.Gold, mods));
        mods.AddRange([Entry("FlatPricePerItem", -2 * price)]);
        Assert.Equal(0, WorldGold.SellGp(TestEnv.Data, item, mods));
    }

    [Fact]
    public void A_loss_making_shop_does_not_hide_a_slow_but_profitable_source()
    {
        var quote = Quote([
            Row("craft", Qty(("sale", 10)), Qty(("ore", 3))),
            Row("mine", Qty(("ore", 1))),
        ], Shop("ore", 50));
        Assert.Equal(25, quote.Best!.NetPerHour);
    }

    [Fact]
    public void Two_ingredients_from_the_same_catch_share_supply_time_and_expenses()
    {
        var quote = Quote([
            Row("cook", Qty(("sale", 10)), Qty(("large", 4), ("small", 6))),
            Row("fish", Qty(("small", 6), ("large", 2)), Qty(("bait", 2))),
        ], Shop("bait", 5));
        Assert.Equal(new SupplyCost(2, 20), quote.Best!.Supplies);
        Assert.Equal(80.0 / 3, quote.Best.NetPerHour!.Value, 9);
    }
}
