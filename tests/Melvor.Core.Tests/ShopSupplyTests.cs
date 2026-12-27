// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

public class ShopSupplyTests
{
    private const string Skill = "Test:Smithing", Key = "smithing", Station = "Test:Station";
    private const string Bars = "Test:Bars", Ore = "Test:Ore", Gold = UnitCosts.Gold;
    private static readonly Dictionary<string, double> Empty = [];
    private static readonly Upgrade Order = new(Station, "Station", new Dictionary<string, double> { [Bars] = 5 },
        new Dictionary<string, double> { [Gold] = 100 });
    private static readonly SearchStep.Run Train = new("work", null, "Work");
    private static readonly SearchOptions Options = new()
    {
        Loop = new LoopOptions { EquipmentSuppliers = [Key], WholeActions = true },
        // A price can be wrong or missing. The chosen order needs the actual items.
        UnitHours = new Dictionary<string, double?> { [Bars] = 3 },
    };

    private static WorldSnapshot Start(double bars = 3, double ore = 1, double gold = 100) => new()
    {
        Time = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, default),
        Currencies = WorldSnapshot.Empty<Flow>().Add(Gold, new Flow(gold)),
        Bank = WorldSnapshot.Empty<Flow>().Add(Bars, new Flow(bars)).Add(Ore, new Flow(ore)),
    };

    private sealed class Shop(Upgrade? purchase = null) : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string skill) =>
            w.ShopPurchases.ContainsKey(Station) ? [] : [purchase ?? Order];
    }

    private sealed class Rates(bool packets = false) : IWorldRates
    {
        public string? SkillEntity(string key) => key == Key ? Skill : null;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
        [
            new("work", "Work", true, 1, w.ShopPurchases.ContainsKey(Station) ? 100 : 10, 10, Empty, Empty),
            new("smelt", "Smelt", true, 1, 10, 10, new Dictionary<string, double> { [Bars] = 20 },
                new Dictionary<string, double> { [Ore] = 10 }) { RecipeInputs = new Dictionary<string, double> { [Ore] = 1 } },
        ];
        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot w) =>
            packets && itemId == Bars ? [new PlanRecipe("shop:packet", PlanRecipe.Shop, "Shop: Packet",
                new Dictionary<string, double> { [Bars] = 2 }, Empty,
                new Dictionary<string, double> { [Gold] = 20 }, true, null, null, Empty)] : [];
    }

    private static WorldRun Play(WorldSnapshot world, int target = 51, bool packets = false, LoopOptions? loop = null) =>
        HorizonSearch.Evaluate(world, new Rates(packets), new Shop(), Key, new WorldGoal.Xp(Skill, target),
            new FastestPolicy(), [new SearchStep.Buy(Order, 6), Train], loop ?? Options.Loop).Run;

    [Fact]
    public void The_station_is_paid_after_smelting_and_the_work_earns_XP()
    {
        var world = Start();
        var run = Play(world);
        Assert.True(run.Reached);
        Assert.Equal(0.6, run.Hours, 9);
        Assert.Equal(["smelt", "work"], run.Stretches.Select(t => t.RowId));
        Assert.Equal(Station, run.Stretches[0].ForUpgrade);
        Assert.Equal(1, run.Stretches[0].Actions);
        Assert.Equal(51, run.End.Xp[Skill].Value);
        Assert.Equal(0, run.End.Stock(Bars));
        Assert.Equal(0, run.End.Stock(Ore));
        Assert.Equal(1, run.End.ShopPurchases[Station]);
        Assert.Equal(new GoldFlow(100, 0, 100, 0), GoldFlow.Of(run));
        var paid = Assert.Single(run.Events, e => e.Event is ActionTaken { Id: Station, Hours: 0 });
        Assert.Equal(0.1, paid.Hours, 9);
        Assert.Equal(3, world.Stock(Bars));
        Assert.Equal(100, world.Currencies[Gold].Value);
    }

    [Fact]
    public void The_order_keeps_locked_stock_and_leaves_the_extra_bar()
    {
        var world = Start(4, 3) with { LockedBank = Start().LockedBank.Add(Bars, 4) };
        var run = Play(world.ReserveStock(true, null), 53);
        Assert.True(run.Reached);
        Assert.Equal(3, run.Stretches[0].Actions);
        Assert.Equal(1, run.End.Stock(Bars));
        Assert.Equal(4, run.End.ReservedBank[Bars]);
        Assert.Equal(0, run.End.Stock(Ore));
        Assert.Equal(0.8, run.Hours, 9);
    }

    [Fact]
    public void Missing_bars_can_be_made_without_a_quote_but_a_short_wallet_cannot_buy()
    {
        var search = Options with { UnitHours = new Dictionary<string, double?>() };
        var world = Start();
        Assert.Equal(0, search.OpeningPrice(world, Order));
        var buy = search.Buy(world, Order, 0);
        Assert.True(buy.Gather);
        Assert.Contains("buy", HorizonSearch.Describe(buy));
        Assert.DoesNotContain("equip", HorizonSearch.Describe(buy));
        Assert.Null(search.OpeningPrice(Start(gold: 99), Order));
        Assert.Null((Options with { Money = CurrencyHours.Gold(10) }).OpeningPrice(Start(gold: 99), Order));
        Assert.Null((search with { StockedUpgradesOnly = true }).OpeningPrice(world, Order));
        Assert.False(search.Buy(Start(5), Order, 0).Gather);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 99)]
    [InlineData(0, 119)]
    public void A_missing_payment_never_grants_the_bonus_or_takes_the_remaining_stock(int ore, int gold)
    {
        var run = Play(Start(ore: ore, gold: gold), packets: true);
        Assert.False(run.Reached);
        Assert.Empty(run.End.ShopPurchases);
        Assert.Equal(3, run.End.Stock(Bars));
        Assert.Equal(ore, run.End.Stock(Ore));
        Assert.Equal(gold, run.End.Currencies[Gold].Value);
        Assert.DoesNotContain(run.Events, e => e.Event is ActionTaken or Converted);
    }

    [Theory]
    [InlineData(119, false, 19)]
    [InlineData(120, true, 0)]
    public void The_supplier_can_spend_only_the_coins_over_the_shop_price(int gold, bool packet, int left)
    {
        var run = Play(Start(gold: gold), packet ? 50 : 51, packets: true);
        Assert.True(run.Reached);
        Assert.Equal(1, run.End.ShopPurchases[Station]);
        Assert.Equal(packet, run.Events.Any(e => e.Event is Converted { Id: "shop:packet" }));
        Assert.Equal(packet ? 1 : 0, run.End.Stock(Ore));
        Assert.Equal(new GoldFlow(gold, 0, gold - left, left), GoldFlow.Of(run));
        Assert.Equal(packet ? 0.5 : 0.6, run.Hours, 9);
    }

    [Fact]
    public void Unlimited_action_inputs_do_not_waive_the_shop_bill_and_early_XP_stops_before_payment()
    {
        var free = Options.Loop with { IsFree = _ => true };
        var run = Play(Start(ore: 0), target: 1, loop: free);
        Assert.True(run.Reached);
        Assert.Equal(0.1, run.Hours, 9);
        Assert.Equal(5, run.End.Stock(Bars));
        Assert.Empty(run.End.ShopPurchases);
        Assert.Equal(100, run.End.Currencies[Gold].Value);
        Assert.DoesNotContain(run.Events, e => e.Event is ActionTaken);
        var paid = Play(Start(ore: 0), loop: free);
        Assert.Equal(0, paid.End.Stock(Bars));
        Assert.Equal(0, paid.End.Currencies[Gold].Value);
        Assert.Equal(1, paid.End.ShopPurchases[Station]);
    }

    [Fact]
    public void Following_keeps_the_order_until_the_save_shows_the_purchase()
    {
        var initial = Start(1, 2);
        var tracker = new PlanTracker(new Rates(), new Shop(), Key, new WorldGoal.Xp(Skill, 52), new FastestPolicy(),
            new TrackerOptions { Search = Options, GapSeconds = double.PositiveInfinity });
        SearchStep[] script = [Options.Buy(initial, Order, 12), Train];
        var first = tracker.Adopt(new Observation(initial, Skill, "smelt"), script);
        Assert.Equal("Smelt", first.Next);
        Assert.Equal(0.7, first.PlanHours, 9);
        var latest = initial;
        for (int i = 1; i <= 2; i++)
        {
            latest = Start(1 + i * 2, 2 - i) with
            {
                Time = initial.Time.AddMinutes(6 * i),
                Xp = initial.Xp.SetItem(Skill, new Flow(i)),
            };
            var report = tracker.Observe(new Observation(latest, Skill, "smelt"));
            Assert.Equal(0.7 - 0.1 * i, report.PlanHours, 9);
            Assert.Equal(i == 1 ? "Smelt" : "buy Station", report.Next);
            Assert.Contains(tracker.Steps, step => step is SearchStep.Buy);
        }
        var paid = Upgrades.Buy(latest, Order) with { Time = latest.Time.AddSeconds(1) };
        var training = tracker.Observe(new Observation(paid, Skill, "work"));
        Assert.Equal("Work", training.Next);
        Assert.Equal(0.5, training.PlanHours, 9);
        Assert.DoesNotContain(tracker.Steps, step => step is SearchStep.Buy);
        Assert.Equal(1, tracker.Run!.End.ShopPurchases[Station]);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void A_currency_only_purchase_needs_the_entire_wallet_when_replayed(int coins, bool paid)
    {
        const string slayer = "MelvorBase:SlayerCoins";
        var world = Start();
        world = world with { Currencies = world.Currencies.Add(slayer, new Flow(coins)) };
        var order = Order with
        {
            Items = Empty,
            Currencies = new Dictionary<string, double> { [Gold] = 50, [slayer] = 10 },
        };
        var run = HorizonSearch.Evaluate(world, new Rates(), new Shop(order), Key, new WorldGoal.Xp(Skill, 50),
            new FastestPolicy(), [new SearchStep.Buy(order, 0), Train], Options.Loop).Run;
        Assert.Equal(paid, run.Reached);
        Assert.Equal(paid, run.End.ShopPurchases.ContainsKey(Station));
        Assert.Equal(paid ? 50 : 100, run.End.Currencies[Gold].Value);
        Assert.Equal(paid ? 0 : coins, run.End.Currencies[slayer].Value);
    }

    [Fact]
    public void A_partial_order_leaves_the_coins_and_materials_in_the_bank_until_the_purchase()
    {
        var world = Start(1, 2);
        var run = Play(world, 52, loop: Options.Loop with { HorizonHours = 0.15 });
        Assert.False(run.Reached);
        Assert.Empty(run.End.ShopPurchases);
        Assert.Equal(100, run.End.Currencies[Gold].Value);
        Assert.Equal(3, run.End.Stock(Bars));
        Assert.Equal(1, run.End.Stock(Ore));
        Assert.Equal(1, run.End.Xp[Skill].Value);
        Assert.DoesNotContain(run.Events, e => e.Event is ActionTaken);
        var resumed = Play(run.End, 52);
        Assert.Equal(0.6, resumed.Hours, 9);
        Assert.Equal(1, resumed.End.ShopPurchases[Station]);
        Assert.Equal(0, resumed.End.Stock(Bars));
        Assert.Equal(0, resumed.End.Currencies[Gold].Value);
    }
}
