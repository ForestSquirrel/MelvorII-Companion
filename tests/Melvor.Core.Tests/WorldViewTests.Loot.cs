using System.Text.Json;
using Melvor.Calc.World;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [Fact]
    public void Gear_options_for_loot_only_apply_when_asking_to_compare_setups()
    {
        var gear = new PlanLoadoutDto("none", "none", true);
        var drop = new WorldPlanRequestDto("drops", Loadout: gear);
        Assert.False(drop.RateSettings().AlwaysBestLoadout);
        Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(drop));
        var searched = drop with { AlwaysBestLoadout = true };
        Assert.True(searched.RateSettings().AlwaysBestLoadout);
        Assert.Equal(gear, WorldView.SearchLoadout(searched));
        foreach (var mode in new[] { "goal", "item", "actions", "advance" })
        {
            var request = searched with { Mode = mode, Skill = "woodcutting" };
            Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(request));
            Assert.Equal(gear, WorldView.SearchLoadout(request with { CombatSuppliers = true }));
        }
        Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(searched with
            { Mode = "goal", Skill = "prayer", CombatSuppliers = true }));
    }

    [GameDataFact]
    public void Drop_and_item_results_follow_the_chosen_weapon_and_recheck_exclusions()
    {
        const string item = "MelvorBase:MagicCowhide", weapon = "MelvorBase:ViciousStabsDagger";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [weapon] = 1 }));
        var (w, _) = Setup(out var planner, source: watch);
        var plain = new WorldPlanRequestDto("drops", Item: item, Quantity: 3, FreeInputs: true);
        var compare = plain with { AlwaysBestLoadout = true, Loadout = new("none", "none", true) };
        var before = Wait(w, w.Start(plain));
        Assert.True(before.Reached, before.OutOfReach);
        Assert.Null(Assert.Single(before.Stretches).Loot!.Loadout);
        Assert.Null(w.Track().CombatLoot);

        void Check(WorldPlanRequestDto request, bool useWeapon)
        {
            var result = Wait(w, w.Start(request));
            Assert.True(result.Reached && result.Tracking, result.OutOfReach);
            var step = Assert.Single(result.Stretches);
            var loot = Assert.IsType<WorldLootDto>(step.Loot);
            Assert.Equal(item, loot.Target.Item.Id);
            Assert.True(loot.Target.Quantity >= 3);
            var track = w.Track();
            Assert.Equal(result.Next, track.CombatStep);
            Assert.Equal(JsonSerializer.Serialize(loot, Json), JsonSerializer.Serialize(track.CombatLoot, Json));
            Assert.Equal(result.BestHours!.Value, track.PlanHours!.Value, 8);
            Assert.Equal(useWeapon, loot.Loadout?.Equipment.Values.Contains(weapon) == true);
            if (!useWeapon) return;
            var gear = Assert.IsType<OptimizeCandidateDto>(loot.Loadout);
            Assert.Empty(gear.Prayers);
            Assert.Null(gear.Imbuement);
            Assert.Equal(0, loot.PrayerBaseCost);
            Assert.Equal(gear.KillsPerHour * (step.To - step.From), loot.Kills, 7);
            Assert.Equal(gear.DeathsPerHour, loot.DeathsPerHour, 8);
            Assert.Contains(gear.Items.Single(x => x.Id == weapon).Name, result.Next!.What);
            Assert.Contains(result.BestWays, a => a.Name.Contains("current gear", StringComparison.Ordinal));
            Assert.True(result.BestHours <= before.BestHours);
        }
        Check(compare, true);
        Check(compare with { Blacklist = [weapon] }, false);
        Check(compare with { Mode = "item", CombatSuppliers = true }, true);
        var rates = new WorldPlanRates(planner, compare.RateSettings());
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var key = WorldCombat.DropPrefix + item;
        Assert.All(rates.SavedRates.Rows(world, key), row => Assert.Null(row.FightLoadout));
        Assert.Contains(rates.Rows(world, key), row => row.FightLoadout is not null);
        rates.OnSave(world);
        rates.Training.Cancellation = new CancellationToken(canceled: true);
        Assert.ThrowsAny<OperationCanceledException>(() => rates.Rows(world, key));
    }
}
