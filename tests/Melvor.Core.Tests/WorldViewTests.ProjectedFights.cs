// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Projected_fights_see_whole_copies_and_recheck_ownership_on_save()
    {
        const string cow = "MelvorBase:MagicCow", weapon = "MelvorBase:ViciousStabsDagger", bone = "MelvorBase:Bone";
        using var watch = SyntheticPlanner(out var planner, ListSave(95));
        var empty = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var found = empty with { Bank = empty.Bank.SetItem(weapon, new Flow(1)) };
        var settings = new WorldPlanRequestDto("kills", Enemy: cow, Count: 3, Loadout: new("none", "none", true));
        var task = WorldView.EnemyTarget(TestEnv.Data, settings);
        var manual = new WorldPlanRates(planner, settings.RateSettings());
        var loot = new WorldPlanRates(planner, (settings with { BestLoadout = [cow] }).RateSettings())
            { Sources = Via(bone, WorldSources.Enemy(cow)) };

        bool UsesWeapon(IReadOnlyList<PlanRow> rows)
        {
            Assert.NotEmpty(rows);
            return rows.Any(r => planner.FightLoadout(r.FightLoadout)?.Equipment.Values.Contains(weapon) == true);
        }
        void Check(WorldSnapshot w, bool use)
        {
            manual.OnSave(w);
            loot.OnSave(w);
            Assert.Equal(use, UsesWeapon(manual.TaskRows(w, task)));
            Assert.Equal(use, UsesWeapon(loot.Rows(w, WorldCombat.DropPrefix + bone)));
            Assert.Equal(use, UsesWeapon(loot.PrayerSupplies(w, bone)));
        }
        Check(empty, false);
        Check(found, true);
        Check(found with { Bank = found.Bank.SetItem(weapon, new Flow(.95)) }, false);
        Check(found.ReserveStock(false, new Dictionary<string, long> { [weapon] = 1 }), false);
        var two = found with { Bank = found.Bank.SetItem(weapon, new Flow(2)) };
        Check(two.ReserveStock(false, new Dictionary<string, long> { [weapon] = 1 }), true);
        Check(empty, false);
    }

    [GameDataFact]
    public void Projected_fights_measure_saved_gear_and_levels_in_the_supplied_world()
    {
        const string cow = "MelvorBase:MagicCow", hide = "MelvorBase:MagicCowhide", weapon = "MelvorBase:ViciousStabsDagger";
        using var watch = SyntheticPlanner(out var planner, ListSave(95));
        var empty = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var armed = empty with { Worn = empty.Worn.SetItem("MelvorBase:Weapon", new WornSlot(weapon, 1, false)) };
        var lower = armed with { Xp = armed.Xp.SetItem("MelvorBase:Strength", new Flow(0)) };
        double SavedRate(WorldSnapshot snapshot)
        {
            var rates = new WorldPlanRates(planner, new PlanRequestDto([]));
            var row = Assert.Single(rates.Rows(snapshot, WorldCombat.DropPrefix + hide));
            Assert.Equal(cow, row.EnemyId);
            Assert.Null(row.FightLoadout);
            return row.ActionsPerHour;
        }
        var slow = SavedRate(empty);
        var fast = SavedRate(armed);
        Assert.True(fast > slow);
        Assert.True(fast > SavedRate(lower));
        Assert.Equal(fast, SavedRate(armed));
        Assert.Equal(slow, SavedRate(empty));
    }

    [GameDataFact]
    public void Later_loot_goals_can_use_a_weapon_crafted_earlier_in_the_list()
    {
        const string cow = "MelvorBase:MagicCow", hide = "MelvorBase:MagicCowhide", weapon = "MelvorBase:SteelDagger";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [Steel] = 2 }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("sequence", Sequence: [Work("smithing", weapon, 1), Have(hide, 2)],
            BestLoadout: [cow], CombatSuppliers: true, FreeInputs: true, Loadout: new("none", "none", true));
        var after = Wait(w, w.Start(req));
        Assert.True(after.Reached && after.Tracking, after.OutOfReach);
        var hunt = Assert.Single(after.Stretches, r => r.Loot is not null);
        Assert.Equal(2, hunt.GoalNumber);
        Assert.Contains(weapon, Assert.IsType<OptimizeCandidateDto>(hunt.Loot!.Loadout).Equipment.Values);

        // A preview must not lend later equipment to an earlier fight.
        var before = Wait(w, w.Start(req with { Sequence = [Have(hide, 2), Work("smithing", weapon, 1)] }));
        Assert.True(before.Reached && before.Tracking, before.OutOfReach);
        Assert.DoesNotContain(before.Stretches, r => r.Loot?.Loadout?.Equipment.Values.Contains(weapon) == true);
        Assert.True(after.Parts![1].Hours < before.Parts![0].Hours);
    }

    [GameDataFact]
    public void Projected_fights_keep_the_owned_weapon_when_starting_supplies_are_set_aside()
    {
        const string cow = "MelvorBase:MagicCow", weapon = "MelvorBase:ViciousStabsDagger", bone = "MelvorBase:Bone";
        using var watch = SyntheticPlanner(out var planner, ListSave(95, new() { [weapon] = 1, [bone] = 50 }));
        var full = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var available = WorldView.Available(full, full.Bank);
        var request = new WorldPlanRequestDto("item", Item: bone, Quantity: 5, CombatSuppliers: true,
            FromScratch: true, BestLoadout: [cow], Loadout: new("none", "none", true), Sources: Via(bone, WorldSources.Enemy(cow)));
        var rates = new WorldPlanRates(planner, request.RateSettings()) { Sources = request.Sources };
        rates.OnSave(available, full);
        var rows = rates.Rows(available, WorldCombat.DropPrefix + bone);
        Assert.Contains(rows, r => planner.FightLoadout(r.FightLoadout)?.Equipment.Values.Contains(weapon) == true);
        Assert.Empty(available.Bank);
        rates.OnSave(available, full with { Bank = full.Bank.Remove(weapon) });
        Assert.DoesNotContain(rates.Rows(available, WorldCombat.DropPrefix + bone),
            r => planner.FightLoadout(r.FightLoadout)?.Equipment.Values.Contains(weapon) == true);

        var (w, _) = Setup(out _, source: watch);
        var result = Wait(w, w.Start(request));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(0, result.Production!.Done);
        Assert.Contains(weapon, Assert.Single(result.Stretches).Loot!.Loadout!.Equipment.Values);
    }

    [GameDataFact]
    public void Projected_fights_cache_only_the_requested_droppers_and_honor_finished_assignments()
    {
        const string cow = "MelvorBase:MagicCow", bone = "MelvorBase:Bone", hide = "MelvorBase:MagicCowhide";
        using var watch = SyntheticPlanner(out var planner, ListSave(95));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var rates = new WorldPlanRates(planner, new PlanRequestDto([])) { Sources = Via(bone, WorldSources.Enemy(cow)) };
        var calls = new System.Collections.Concurrent.ConcurrentBag<(string, int, int)>();
        rates.LootProgress = (phase, done, total) => calls.Add((phase, done, total));
        var first = Assert.Single(rates.Rows(world, WorldCombat.DropPrefix + bone));
        Assert.Equal(cow, first.EnemyId);
        Assert.Equal([("fighting", 0, 1), ("fighting", 1, 1)], calls.Order());
        calls.Clear();
        var second = Assert.Single(rates.Rows(world, WorldCombat.DropPrefix + hide));
        Assert.Equal(first.ActionsPerHour, second.ActionsPerHour);
        Assert.Empty(calls);

        var assignment = new SlayerTask("MelvorBase:Kuren", cow, 15, 13, false, false, []);
        WorldSnapshot At(int n) => world with
        {
            SlayerTasks = world.SlayerTasks.SetItem(assignment.MasterId, assignment with { Progress = n }),
        };
        PlanRow Fight(int n) => Assert.Single(rates.Rows(At(n), WorldCombat.DropPrefix + hide));
        Assert.NotEmpty(Fight(13).Slayer);
        calls.Clear();
        Assert.NotEmpty(Fight(14).Slayer);
        Assert.Empty(calls);
        Assert.Empty(Fight(15).Slayer);
        Assert.Equal(2, calls.Count);
    }
}
