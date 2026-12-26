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
        var unarmed = Assert.IsType<WorldLootDto>(Assert.Single(before.Stretches).Loot);
        Assert.Null(unarmed.Loadout);
        Assert.True(unarmed.DeathsPerHour > 0);
        Assert.Empty(Assert.IsType<WorldDeathPenaltyDto>(unarmed.DeathPenalty).Items);
        Assert.Equal(JsonSerializer.Serialize(unarmed, Json), JsonSerializer.Serialize(w.Track().CombatLoot, Json));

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

    private static byte[] SavedBow(int arrows = 100_000) => FormatTests.Region(w =>
    {
        w.Write(2);
        foreach (var (slot, item, count) in new[] { ("Weapon", "OakBow", 1), ("Ammo", "IronArrows", arrows) })
        {
            w.Write("MelvorBase:" + slot);
            var part = FormatTests.Region(s => { s.Write(count); s.Write(false); s.Write(true); s.Write("MelvorBase:" + item); });
            w.Write(part.Length);
            w.Write(part);
        }
        w.Write(0); // Other equipment sets.
    });

    [GameDataFact]
    public void Following_warns_about_the_actual_equipment_on_a_risky_saved_or_optimized_fight()
    {
        var save = ListSave(99, new() { ["MelvorBase:IronArrows"] = 100_000 },
            combat: new Dictionary<string, byte[]> { ["Equipment"] = SavedBow() });
        using var watch = SyntheticPlanner(out _, save);
        var (w, _) = Setup(out _, source: watch);

        var plain = new WorldPlanRequestDto("drops", Item: "MelvorBase:FireWizardRobes", Quantity: 42);
        var drop = Wait(w, w.Start(plain));
        Assert.True(drop.Reached && drop.Tracking, drop.OutOfReach);
        var loot = Assert.IsType<WorldLootDto>(Assert.Single(drop.Stretches).Loot);
        Assert.Null(loot.Loadout);
        Assert.True(loot.DeathsPerHour > 0);
        var penalty = Assert.IsType<WorldDeathPenaltyDto>(loot.DeathPenalty);
        Assert.False(penalty.Protected);
        Assert.Equal(11, penalty.Slots);
        Assert.Collection(penalty.Items,
            x => { Assert.True(x.Stack); Assert.Equal("MelvorBase:IronArrows", x.Item.Id); },
            x => { Assert.False(x.Stack); Assert.Equal("MelvorBase:OakBow", x.Item.Id); });
        Assert.Equal(JsonSerializer.Serialize(loot, Json), JsonSerializer.Serialize(w.Track().CombatLoot, Json));

        var kills = Wait(w, w.Start(new("kills", Enemy: "MelvorBase:RainbowSlime", Kills: 100, Loadout: new("none"))));
        Assert.True(kills.Reached && kills.Tracking, kills.OutOfReach);
        var fight = Assert.IsType<WorldFightDto>(Assert.Single(kills.Stretches).Fight);
        Assert.True(fight.DeathsPerHour > 0);
        Assert.Equal(fight.Loadout!.DeathsPerHour, fight.DeathsPerHour, 8);
        Assert.Equal(JsonSerializer.Serialize(penalty, Json), JsonSerializer.Serialize(fight.DeathPenalty, Json));
        Assert.Equal(JsonSerializer.Serialize(fight, Json), JsonSerializer.Serialize(w.Track().CombatFight, Json));
    }

    [GameDataFact]
    public void Following_replays_the_next_fight_from_new_HP_without_changing_the_rate_or_claiming_extra_kills()
    {
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int hp)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var combat = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(),
                ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(hp); }),
            };
            File.WriteAllBytes(path, ListSave(99, new() { ["MelvorBase:IronArrows"] = 100_000 },
                character: character, timestamp: time, combat: combat));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 990);
            var (w, _) = Setup(out _, source: watch);
            var kills = Wait(w, w.Start(new("kills", Enemy: "MelvorBase:RainbowSlime", Kills: 5, Loadout: new("none"))));
            Assert.True(kills.Reached && kills.Tracking, kills.OutOfReach);
            var risk = Assert.IsType<CombatRisk>(kills.CombatRisk);
            Assert.Equal(990, risk.StartHp);
            Assert.Equal(5, risk.Kills);
            Assert.Equal(JsonSerializer.Serialize(risk, Json), JsonSerializer.Serialize(w.Track().CombatRisk, Json));
            Load(1, 695);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(15)));
            var after = w.Track();
            Assert.Equal(695, after.CombatRisk!.StartHp);
            Assert.True(after.CombatRisk.DeathChance > risk.DeathChance);
            Assert.Equal(risk.Kills, after.CombatRisk.Kills);
            Assert.Equal(kills.BestHours!.Value, after.PlanHours!.Value, 8);
            Assert.Equal(0, after.KillsDone);
            Assert.Equal(Assert.Single(kills.Stretches).Fight!.DeathsPerHour, after.CombatFight!.DeathsPerHour);

            // The short rate run survived. A longer run still has to start with the actual HP.
            var drop = Wait(w, w.Start(new("drops", Item: "MelvorBase:MagicCowhide", Quantity: 10)));
            Assert.True(drop.Reached && drop.Tracking, drop.OutOfReach);
            var fight = Assert.IsType<WorldLootDto>(Assert.Single(drop.Stretches).Loot);
            Assert.Equal(0, fight.DeathsPerHour);
            Assert.Equal(fight.Kills, (double)drop.CombatRisk!.Kills!.Value, 6);
            Assert.True(drop.CombatRisk.Deaths > 0);
            Assert.Equal(drop.CombatRisk.DeathChance, drop.LootForecast!.DeathChance);
            Assert.Equal(2, fight.DeathPenalty!.Items.Count);
            Assert.Equal(JsonSerializer.Serialize(fight, Json), JsonSerializer.Serialize(w.Track().CombatLoot, Json));
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Following_rechecks_unlocked_ammo_on_save_and_the_top_up_keeps_protected_copies()
    {
        const string arrow = "MelvorBase:IronArrows";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int arrows)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var combat = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(51),
                ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(990); }),
            };
            File.WriteAllBytes(path, ListSave(99, new() { [arrow] = arrows }, new HashSet<string> { arrow },
                character, time, combat));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 4);
            var (w, _) = Setup(out _, source: watch);
            var request = new WorldPlanRequestDto("kills", Enemy: "MelvorBase:RedSlime", Kills: 50, Loadout: new("none"),
                ProtectLocked: true, Luck: "VerySafe");
            var plan = Wait(w, w.Start(request));
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            var check = Assert.IsType<WorldCombatStockDto>(plan.CombatStock);
            Assert.Equal(0.95, check.Chance);
            Assert.Equal(50, check.Kills);
            Assert.Equal(0, check.Covered);
            Assert.True(check.CoveredWithRefills > 0);
            var ammo = Assert.Single(check.Items);
            Assert.Equal(arrow, ammo.Item.Id);
            Assert.True(ammo.Equip);
            Assert.Equal(51, ammo.Available);
            Assert.True(ammo.Ready > ammo.WithRefills && ammo.WithRefills > 51);
            Assert.Equal(ammo.Ready + 4, Assert.Single(check.Targets).Quantity);
            Assert.Equal(JsonSerializer.Serialize(check, Json), JsonSerializer.Serialize(w.Track().CombatStock, Json));

            // Keep the four protected at departure. A larger stack on return can fund the next fight.
            Load(1, 200);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(15)));
            var updated = Assert.IsType<WorldCombatStockDto>(w.Track().CombatStock);
            Assert.Equal(247, Assert.Single(updated.Items).Available);
            Assert.Empty(updated.Targets);
            Assert.Equal(updated.Samples, updated.Covered);
            Assert.Equal(check.Chance, updated.Chance);
            Assert.Equal(ammo.Ready, updated.Items[0].Ready);
            Assert.Equal(0, w.Track().KillsDone);

            var all = Wait(w, w.Start(request with { ProtectLocked = false }));
            Assert.Equal(251, Assert.Single(all.CombatStock!.Items).Available);
            var free = Wait(w, w.Start(request with { FreeInputs = true }));
            Assert.Null(free.CombatStock);
            Assert.Null(w.Track().CombatStock);
            Assert.NotNull(free.CombatRisk);
        }
        finally { File.Delete(path); }
    }
}
