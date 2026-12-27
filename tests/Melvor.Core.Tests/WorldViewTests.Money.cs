// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Full_chain_prices_sightings_log_consumption_and_uses_just_the_final_actions_sales()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99));
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var calc = new CalcView(lk, watch);
        var world = calc.Live!;
        var money = new MoneyView(lk) { Calc = calc, Planner = planner }.Get();
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]));
        var mine = rates.Rows(world, "mining").Single(r => r.Unlocked && r.RowId == "MelvorBase:GoldenFallenStar");
        var log = Assert.Single(mine.Costs);
        var study = rates.Rows(world, "astrology").Where(r => r.Unlocked && r.Costs.Count == 0)
            .Max(r => r.Gives.GetValueOrDefault(log.Key));
        var star = money.Rows.Single(r => r.Id == mine.RowId && r.Skill == "Mining");
        Assert.True(study > 0 && log.Value > 0);
        Assert.Equal(log.Value / study, star.SupplyHours!.Value, 8);
        Assert.Equal(mine.Gives.Sum(x => x.Value * WorldGold.SellGp(lk.Data, x.Key)), star.SellGp, 6);
        Assert.Equal(star.SellGp / (1 + log.Value / study), star.ChainGp!.Value, 6);
        var rift = money.Rows.Single(r => r.Id == "MelvorBase:GlowingRift");
        Assert.True(rift.Sells.Count > 1);
        Assert.Equal(rift.Sells.Sum(s => s.GpPerHour), rift.ChainGp!.Value, 6);
        var chest = money.Rows.Single(r => r.Id == "MelvorBase:LockedThugChest");
        Assert.True(chest.RawGp > 0 && chest.SellGp > 0 && chest.SupplyHours > 0);
        Assert.Equal((chest.RawGp + chest.SellGp - chest.SupplyGp!.Value) / (1 + chest.SupplyHours!.Value),
            chest.ChainGp!.Value, 6);
    }

    [Fact]
    public void Money_making_charges_combat_food_prayer_and_every_ammo_stack_exactly_once()
    {
        ItemRateDto Item(string id, double rate) => new(new ObjectRefDto(id, "Item", id, null), rate, 1, 1, "used");
        var stats = new Dictionary<string, double?> { ["gp"] = 100, ["food"] = 7, ["prayer"] = 32, ["kills"] = 70 };
        var e = new CombatEnemyRowDto("enemy", "Enemy", null, null, 5, 10, stats, null, [Item("loot", 35)],
            [], [], true, [], [Item("bolt", 4), Item("bolt", 23), Item("rune", 18)], []);
        var row = MoneyView.Fight(e, "fish");
        Assert.Equal(100, row.Earns![UnitCosts.Gold]);
        Assert.Equal(35, row.Gives["loot"]);
        Assert.Equal(4, row.Costs.Count);
        Assert.Equal(27, row.Costs["bolt"]);
        Assert.Equal(18, row.Costs["rune"]);
        Assert.Equal(7, row.Costs["fish"]);
        Assert.Equal(32, row.Costs[PrayerRules.Points]);
    }
}
