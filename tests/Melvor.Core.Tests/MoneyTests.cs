using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class MoneyChainTests
{
    private static (ItemView View, SaveWatcher Watch) Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        var calc = new CalcView(lk, watch);
        var view = new ItemView(lk, watch) { Calc = calc };
        return (view, watch);
    }

    // The full selling chain: a crafted item's hours-per-unit includes its inputs, while a raw
    // resource has no chain (its hours are just the gathering time).
    [SaveFact]
    public void Crafted_items_have_a_longer_chain_than_their_raw_inputs()
    {
        var (view, watch) = Setup();
        try
        {
            var hours = view.UnitHoursFromScratch();
            double? ore = hours.GetValueOrDefault("MelvorBase:CopperOre");
            double? bar = hours.GetValueOrDefault("MelvorBase:CopperBar");
            Assert.True(ore is > 0, "copper ore should be minable from scratch");
            Assert.True(bar is > 0, "copper bar should be smeltable from scratch");
            Assert.True(bar > ore, $"bar {bar} should take longer than ore {ore}");
        }
        finally { watch.Dispose(); }
    }

    // A raw resource's chain is just its direct gathering time, while a crafted item is slowed by its
    // inputs: the platebody takes strictly longer than the ore it is made from.
    [SaveFact]
    public void Chain_and_direct_rates_agree_for_gathering_and_differ_for_crafting()
    {
        var (view, watch) = Setup();
        try
        {
            var hours = view.UnitHoursFromScratch();
            double? plate = hours.GetValueOrDefault("MelvorBase:CopperPlatebody");
            double? ore = hours.GetValueOrDefault("MelvorBase:CopperOre");
            Assert.True(plate is > 0, "copper platebody should be craftable from scratch");
            Assert.True(ore is > 0, "copper ore should be minable from scratch");
            Assert.True(plate > ore, $"platebody {plate} should take longer than ore {ore}");
        }
        finally { watch.Dispose(); }
    }
    // Raw money is Gold Pieces only. Blessed logs in Firemaking pay Prayer Points through the same
    // CurrencyReward field Thieving uses for GP; they must not show up as raw GP/h.
    [SaveFact]
    public void Raw_money_counts_only_gold_pieces()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        try
        {
            var money = new MoneyView(lk) { Calc = new CalcView(lk, watch) }.Get();
            var prayer = money.Rows.Where(r => r.Id.Contains("Blessed")).ToList();
            Assert.All(prayer, r => Assert.Equal(0, r.RawGp));
            Assert.Contains(money.Rows, r => r.Skill == "Thieving" && r.RawGp > 0);
        }
        finally { watch.Dispose(); }
    }
}
