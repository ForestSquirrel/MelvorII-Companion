// SPDX-License-Identifier: MIT
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>Farming / Ranching / Firemaking toolbelt consumables in the calculators, picked through "tb:" options.</summary>
public class SkillingConsumableTests
{
    private static CalcTableDto Table(string skill, params (string Slot, string Item)[] tools)
    {
        var calc = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), null);
        var opts = tools.ToDictionary(t => "tb:MelvorBase:" + t.Slot, t => (string?)("MelvorBase:" + t.Item));
        return calc.Table(skill, opts)!;
    }

    private static double Val(CalcRowDto r, string key) => r.Values[key]!.Value;

    private static ItemRateDto[] Tools(CalcRowDto r) => r.Costs.Where(c => c.When.StartsWith("toolbelt", StringComparison.Ordinal)).ToArray();

    [GameDataFact]
    public void Super_farming_potion_is_spent_on_planting_and_on_each_grown_crop_as_one_cost()
    {
        var potato = Table("farming", ("FarmingPotion", "SuperFarmingPotionP1A")).Rows.Single(r => r.Id == "MelvorBase:Potato");
        var cost = Assert.Single(Tools(potato));
        Assert.Equal("MelvorBase:SuperFarmingPotionP1A", cost.Item.Id);
        Assert.Equal((1 + Val(potato, "harvests")) / Val(potato, "cycle"), cost.PerHour, 9);
        Assert.Contains("none owned", cost.When);
    }

    [GameDataFact]
    public void Flowers_never_become_grown_so_a_scarecrow_is_not_spent_on_them()
    {
        var t = Table("farming", ("FarmingUtility1", "NormalScarecrow"));
        var crop = t.Rows.First(r => Val(r, "harvests") > 0);
        Assert.Single(Tools(crop));
        Assert.All(t.Rows.Where(r => Val(r, "harvests") == 0), r => Assert.Empty(Tools(r)));
    }

    [GameDataFact]
    public void Fireflies_in_firemaking_are_spent_only_on_logs_that_give_prayer_points()
    {
        var t = Table("firemaking", ("FiremakingUtility1", "FirefliesinaJarFiremaking"));
        var blessed = t.Rows.Single(r => r.Id == "MelvorBase:BlessedLog");
        Assert.Equal(Val(blessed, "crafts"), Assert.Single(Tools(blessed)).PerHour, 9);
        Assert.Empty(Tools(t.Rows.Single(r => r.Id == "MelvorBase:NormalLog")));
    }

    [GameDataFact]
    public void Ranching_potion_honeycomb_and_repair_kit_follow_xp_feeding_and_products()
    {
        var sheep = Table("ranching", ("RanchingPotion", "RanchingPotionP1A"), ("RanchingUtility1", "GiantHoneycomb"), ("RanchingTool", "IronsteelRepairKit"))
            .Rows.Single(r => r.Id == "MelvorBase:Sheep");
        double PerHour(string item) => Tools(sheep).Single(c => c.Item.Id == "MelvorBase:" + item).PerHour;
        Assert.Equal(1, PerHour("RanchingPotionP1A"), 9);                      // XP once per hour
        Assert.Equal(1 / sheep.Breakdown.Single(b => b.Name == "Food").Value, PerHour("GiantHoneycomb"), 9);
        Assert.Equal(sheep.Items.Count(i => i.PerHour > 0), PerHour("IronsteelRepairKit"), 9);
    }

    [GameDataFact]
    public void An_emptied_slot_spends_nothing()
    {
        var calc = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), null);
        var none = calc.Table("farming", new Dictionary<string, string?> { ["tb:MelvorBase:FarmingPotion"] = "none" })!;
        Assert.All(none.Rows, r => Assert.Empty(Tools(r)));
    }
}
