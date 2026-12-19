using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>World model Phase 2d: the from-scratch cost pass in Calc, with currencies priced in hours.</summary>
public class UnitCostTests
{
    private sealed class FakeSources(Dictionary<string, List<WayCandidate>> ways) : IUnitSources
    {
        public IEnumerable<WayCandidate> Candidates(string itemId) => ways.GetValueOrDefault(itemId) ?? [];
    }

    private static WayCandidate Action(string id, double ownHours, string group, params (string Item, double Qty)[] inputs) =>
        new(new UnitWay("Action", id, null, ownHours, inputs.ToDictionary(i => i.Item, i => i.Qty)), group);

    private static WayCandidate Shop(string id, double gold, params (string Item, double Qty)[] inputs) =>
        new(new UnitWay("ShopPurchase", id, null, 0, inputs.ToDictionary(i => i.Item, i => i.Qty),
            new Dictionary<string, double> { [UnitCosts.Gold] = gold }), "group:Shop");

    // ore: mined (0.01 h); bar: smelted from 2 ore (0.02 h) or bought for 1000 GP; plate: 3 bars (0.05 h).
    private static FakeSources World() => new(new()
    {
        ["ore"] = [Action("mine", 0.01, "MelvorBase:Mining")],
        ["bar"] = [Action("smelt", 0.02, "MelvorBase:Smithing", ("ore", 2)), Shop("buybar", 1000)],
        ["plate"] = [Action("smith", 0.05, "MelvorBase:Smithing", ("bar", 3))],
        ["loopA"] = [Action("a", 1, "x", ("loopB", 1))],
        ["loopB"] = [Action("b", 1, "x", ("loopA", 1))],
    });

    private static readonly Dictionary<string, string> NoPrefs = [];

    [Fact]
    public void Free_gold_makes_buying_the_fastest_way()
    {
        var s = new UnitCostSolver(World(), NoPrefs);
        Assert.Equal(0, s.Hours("bar"));
        Assert.Equal("buybar", s.Ways["bar"].SourceId);
        Assert.Equal(0.05, s.Hours("plate")!.Value, 12);
    }

    [Fact]
    public void Priced_gold_adds_its_hours_and_can_change_the_way()
    {
        // 10 000 GP/h: a 1000 GP bar costs 0.1 h, more than smelting (0.02 + 2 × 0.01 = 0.04 h).
        var s = new UnitCostSolver(World(), NoPrefs, CurrencyHours.Gold(10_000));
        Assert.Equal(0.04, s.Hours("bar")!.Value, 12);
        Assert.Equal("smelt", s.Ways["bar"].SourceId);
        Assert.Equal(0.1, s.Options("bar").Single(o => o.Way.SourceId == "buybar").Hours, 12);
        Assert.Equal(0.05 + 3 * 0.04, s.Hours("plate")!.Value, 12);

        // 100 000 GP/h: buying (0.01 h) wins again.
        var rich = new UnitCostSolver(World(), NoPrefs, CurrencyHours.Gold(100_000));
        Assert.Equal(0.01, rich.Hours("bar")!.Value, 12);
        Assert.Equal("buybar", rich.Ways["bar"].SourceId);
    }

    [Fact]
    public void Cycles_and_missing_ways_have_no_hours()
    {
        var s = new UnitCostSolver(World(), NoPrefs);
        Assert.Null(s.Hours("loopA"));
        Assert.Null(s.Hours("nothing"));
    }

    [Fact]
    public void Preferences_pick_a_source_and_record_fallbacks()
    {
        var s = new UnitCostSolver(World(), new Dictionary<string, string>
        {
            ["bar"] = "MelvorBase:Smithing",
            ["ore"] = UnitCosts.FreeSource,
            ["plate"] = "group:Shop > MelvorBase:Smithing", // no shop way: the next source
        });
        s.Hours("plate"); // solves plate, bar and ore
        Assert.Equal("smelt", s.Ways["bar"].SourceId);
        Assert.Equal(0.02, s.Hours("bar")!.Value, 12); // ore free
        Assert.Same(UnitCosts.FreeWay, s.Ways["ore"]);
        Assert.Equal("smith", s.Ways["plate"].SourceId);
        Assert.Empty(s.Fallbacks);

        var none = new UnitCostSolver(World(), new Dictionary<string, string> { ["bar"] = "group:Openables", ["ore"] = UnitCosts.NoneSource });
        none.Hours("bar");
        Assert.Contains("bar", none.Fallbacks);       // preferred source has no way: fastest instead
        Assert.Same(UnitCosts.BankWay, none.Ways["ore"]);
    }

    [Fact]
    public void Currency_hours_signature_and_free()
    {
        Assert.Equal(0, CurrencyHours.Free.HoursFor(UnitCosts.Gold, 1e9));
        Assert.Same(CurrencyHours.Free, CurrencyHours.Gold(0));
        Assert.Equal(0.5, CurrencyHours.Gold(2000).HoursFor(UnitCosts.Gold, 1000), 12);
        Assert.NotEqual(CurrencyHours.Free.Signature, CurrencyHours.Gold(2000).Signature);
    }

    [SaveFact]
    public void Live_gp_bought_items_cost_time_once_gold_is_priced()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        try
        {
            var items = new ItemView(lk, watch) { Calc = new CalcView(lk, watch) };
            var free = items.UnitWays(NoPrefs);
            var priced = items.UnitWays(NoPrefs, money: CurrencyHours.Gold(50_000));
            Assert.NotSame(free, priced);
            // Every item is at least as slow with priced gold, and an item only the shop sells for GP now costs time.
            foreach (var (id, h) in free.Hours)
                if (h is { } f && priced.Hours[id] is { } p) Assert.True(p >= f - 1e-12, id);
            var bought = free.Ways.Where(kv => kv.Value.Currencies?.GetValueOrDefault(UnitCosts.Gold) > 0 && free.Hours[kv.Key] == 0).Select(kv => kv.Key).ToList();
            Assert.NotEmpty(bought);
            Assert.Contains(bought, id => priced.Hours[id] > 0);
        }
        finally { watch.Dispose(); }
    }
}
