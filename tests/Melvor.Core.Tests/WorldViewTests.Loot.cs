// SPDX-License-Identifier: MIT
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

    // A promotion can split the hunt. Check the requested weapon on
    // both sides of any rank change and the total across all fights.
    private static void CheckCowhideFights(WorldPlanResultDto plan, string weapon, bool usable)
    {
        Assert.All(plan.Stretches, step =>
        {
            if (step.Kind == "get")
            {
                Assert.StartsWith("guild:", step.RowId);
                Assert.Equal(step.From, step.To);
                return;
            }
            var loot = Assert.IsType<WorldLootDto>(step.Loot);
            Assert.Equal("MelvorBase:MagicCowhide", loot.Target.Item.Id);
            Assert.Equal(usable, loot.Loadout?.Equipment.Values.Contains(weapon) == true);
        });
        Assert.Equal(3, plan.Stretches.Sum(step => step.Loot?.Target.Quantity ?? 0));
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
            CheckCowhideFights(result, weapon, useWeapon);
            var step = result.Stretches[0];
            var loot = Assert.IsType<WorldLootDto>(step.Loot);
            var track = w.Track();
            Assert.Equal(result.Next, track.CombatStep);
            Assert.Equal(JsonSerializer.Serialize(loot, Json), JsonSerializer.Serialize(track.CombatLoot, Json));
            Assert.Equal(result.BestHours!.Value, track.PlanHours!.Value, 8);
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
            var timing = Assert.IsType<CombatTiming>(kills.CombatTiming);
            Assert.Equal(timing, w.Track().CombatTiming);
            Assert.InRange(timing.Uninterrupted.Completed, 1, timing.Samples - 1);
            Assert.True(timing.Uninterrupted.AtLuckHours >= timing.AtLuckHours);
            Assert.True(timing.Uninterrupted.ByFinish >= timing.Chance * timing.Samples);
            Load(1, 695);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(15)));
            var after = w.Track();
            Assert.Equal(695, after.CombatRisk!.StartHp);
            Assert.True(after.CombatRisk.DeathChance > risk.DeathChance);
            Assert.Equal(risk.Kills, after.CombatRisk.Kills);
            var current = Assert.IsType<CombatTiming>(after.CombatTiming);
            Assert.True(current.Uninterrupted.Completed < timing.Uninterrupted.Completed);
            Assert.True(current.Uninterrupted.ByLuck < current.SuppliedByLuck);
            Assert.True(current.Uninterrupted.Completed < current.Chance * current.Samples);
            Assert.Null(current.Uninterrupted.AtLuckHours);
            Assert.Null(current.Uninterrupted.ByFinish);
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
            // The chosen recipe needs a blocked ingredient. Verify the
            // warning and the manual top-up when we cannot make a batch.
            var request = new WorldPlanRequestDto("kills", Enemy: "MelvorBase:RedSlime", Kills: 50, Loadout: new("none"),
                ProtectLocked: true, Luck: "VerySafe", Sources: Via(arrow, WorldSources.Row("fletching", arrow)),
                Blacklist: ["MelvorBase:IronArrowtips"]);
            var plan = Wait(w, w.Start(request));
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            var check = Assert.IsType<WorldCombatStockDto>(plan.CombatStock);
            Assert.Equal(0.95, check.Chance);
            Assert.Equal(50, check.Kills);
            Assert.Equal(0, check.Covered);
            Assert.True(check.CoveredWithRefills > 0);
            var time = Assert.IsType<CombatTiming>(plan.CombatTiming);
            Assert.Equal(time, w.Track().CombatTiming);
            Assert.Equal(0, time.SuppliedByLuck);
            Assert.True(time.ByLuck >= time.Samples * check.Chance);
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
            Assert.Equal(time.MedianHours, free.CombatTiming!.MedianHours);
            Assert.Null(free.CombatTiming.SuppliedByLuck);
            Assert.Equal(free.CombatTiming, w.Track().CombatTiming);
            Assert.NotNull(free.CombatRisk);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Loot_gear_enemies_apply_to_suppliers_throughout_the_list()
    {
        const string cow = "MelvorBase:MagicCow";
        var gear = new PlanLoadoutDto("none", "none", true);
        var request = new WorldPlanRequestDto("drops", Loadout: gear, BestLoadout: [cow]);
        Assert.Equal(gear, WorldView.SearchLoadout(request));
        Assert.False(request.RateSettings().AlwaysBestLoadout);
        Assert.Equal(cow, Assert.Single(request.RateSettings().EnemiesToSearch()));
        var list = request with { Mode = "sequence", Sequence = [Level("smithing", 80), Have("MelvorBase:MagicCowhide", 1)] };
        Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(list));
        list = list with { CombatSuppliers = true };
        Assert.Equal(gear, WorldView.SearchLoadout(list));
        foreach (var entry in list.Sequence!)
        {
            var step = entry.Request(list);
            Assert.Equal(gear, WorldView.SearchLoadout(step));
            Assert.Equal(cow, Assert.Single(step.RateSettings().EnemiesToSearch()));
        }
        // The old Planner takes the union of per-goal choices.
        var old = new PlanRequestDto([new("one", "item", BestLoadout: [cow]),
            new("two", "action", BestLoadout: [cow, "MelvorBase:GiantChicken"])]);
        Assert.True(old.EnemiesToSearch().SetEquals([cow, "MelvorBase:GiantChicken"]));
    }

    [GameDataFact]
    public void Named_loot_enemies_get_separate_choices_and_never_change_a_replayed_fight()
    {
        const string cow = "MelvorBase:MagicCow", monster = "MelvorBase:Golbin", bone = "MelvorBase:Bone";
        using var watch = SyntheticPlanner(out var planner, ListSave(95, new() { ["MelvorBase:ViciousStabsDagger"] = 1 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var req = new WorldPlanRequestDto("drops", Item: bone, Quantity: 10, BestLoadout: [cow, cow],
            Loadout: new("none", "none", true));
        var selected = new WorldPlanRates(planner, req.RateSettings());
        string key = WorldCombat.DropPrefix + bone;
        var rows = selected.Rows(world, key);
        Assert.True(selected.SearchLoot);
        Assert.Contains(rows, r => r.EnemyId == monster && r.FightLoadout is null);
        Assert.Contains(rows, r => r.EnemyId == cow && r.FightLoadout is null);
        Assert.Contains(rows, r => r.EnemyId == cow && r.FightLoadout is not null);
        Assert.All(rows.Where(r => r.FightLoadout is not null), r => Assert.Equal(cow, r.EnemyId));
        Assert.All(selected.SavedRates.Rows(world, key), r => Assert.Null(r.FightLoadout));
        Assert.All(selected.ForObservation("MelvorBase:Combat").Rows(world, key), r => Assert.Null(r.FightLoadout));
        var prayer = selected.PrayerSupplies(world, bone);
        Assert.Contains(prayer, r => r.EnemyId == cow && r.FightLoadout is not null);
        Assert.DoesNotContain(prayer, r => r.EnemyId != cow && r.FightLoadout is not null);
        Assert.All(prayer, r => Assert.Equal(0, r.Prayer.BaseCost));

        var pinned = new WorldPlanRates(planner, req.RateSettings())
            { Sources = new Dictionary<string, string> { [bone] = WorldSources.Enemy(monster) } };
        var other = pinned.Rows(world, key);
        Assert.NotEmpty(other);
        Assert.All(other, r =>
        {
            Assert.Equal(monster, r.EnemyId);
            Assert.Null(r.FightLoadout);
        });

        var automatic = new WorldPlanRates(planner, (req with { AlwaysBestLoadout = true, BestLoadout = null }).RateSettings());
        var first = automatic.Rows(world, key).Where(r => r.FightLoadout is not null).ToList();
        var searched = first.Select(r => r.EnemyId!).Distinct().ToList();
        Assert.Equal(4, searched.Count);
        var extra = rows.First(r => r.EnemyId is not null && !searched.Contains(r.EnemyId)).EnemyId!;
        var extended = new WorldPlanRates(planner,
            (req with { AlwaysBestLoadout = true, BestLoadout = [extra, extra, searched[0]] }).RateSettings());
        var choices = extended.Rows(world, key).Where(r => r.FightLoadout is not null).ToList();
        Assert.True(choices.Select(r => r.EnemyId!).ToHashSet().SetEquals([.. searched, extra]));
        Assert.Equal(first.Count, choices.Count(r => r.EnemyId != extra));
    }

    [GameDataFact]
    public void Specific_loot_searches_preserve_choices_through_checklists_and_respect_stock_protection()
    {
        const string cow = "MelvorBase:MagicCow", weapon = "MelvorBase:ViciousStabsDagger", hide = "MelvorBase:MagicCowhide";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [weapon] = 1 }, new HashSet<string> { weapon }));
        var (w, _) = Setup(out _, source: watch);
        var ids = new[] { cow };
        var req = new WorldPlanRequestDto("sequence", Sequence: [Note("Prepare gear"), Have(hide, 3)],
            BestLoadout: ids, CombatSuppliers: true, FreeInputs: true, Loadout: new("none", "none", true));
        var job = w.Start(req);
        ids[0] = "MelvorBase:GiantChicken";
        var result = Wait(w, job);
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        var hunt = Assert.Single(result.Stretches, r => r.Loot is not null);
        Assert.Contains(weapon, hunt.Loot!.Loadout!.Equipment.Values);
        var resumed = w.CompleteNote(w.Track().NoteId!.Value);
        Assert.Equal(2, resumed.Sequence!.Position);
        Assert.Contains(weapon, resumed.CombatLoot!.Loadout!.Equipment.Values);
        Assert.Equal(result.Parts![1].Hours!.Value, resumed.PlanHours!.Value, 7);

        var drop = new WorldPlanRequestDto("drops", Item: hide, Quantity: 3, BestLoadout: [cow], FreeInputs: true,
            Loadout: req.Loadout);
        foreach (var restricted in new[] { drop with { ProtectLocked = true }, drop with { Blacklist = [weapon] },
            drop with { Keep = new Dictionary<string, long> { [weapon] = 1 } } })
        {
            var route = Wait(w, w.Start(restricted));
            Assert.True(route.Reached, route.OutOfReach);
            Assert.DoesNotContain(route.Stretches, s => s.Loot?.Loadout?.Equipment.Values.Contains(weapon) == true);
            Assert.False(w.Track().CombatLoot?.Loadout?.Equipment.Values.Contains(weapon) == true);
        }
    }

    [GameDataFact]
    public void Loot_enemy_choices_are_validated_before_the_current_plan_can_be_replaced()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        Assert.True(Wait(w, w.Start(new("sequence", Sequence: [Note("Keep this plan")]))).Tracking);
        var active = w.Track();
        foreach (var id in new[] { "", "MelvorBase:MagicCowhide", "MelvorBase:Unknown", "MagicCow" })
            Assert.Throws<InvalidOperationException>(() => w.Start(new("drops", Item: "MelvorBase:MagicCowhide", Quantity: 1, BestLoadout: [id])));
        Assert.Throws<InvalidOperationException>(() => w.Start(new("goal", "fishing", 50, BestLoadout: ["MelvorBase:MagicCow"])));
        Assert.Equal(active, w.Track());
    }

    [GameDataFact]
    public void Following_replays_only_the_drops_left_even_if_the_loot_was_sold()
    {
        const string item = "MelvorBase:Cowhide", arrow = "MelvorBase:IronArrows";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int looted, int bank)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var combat = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(100),
                ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(990); }),
                ["Statistics"] = FormatTests.CombatStatistics(new Dictionary<string, double> { [item] = looted },
                    new Dictionary<string, IReadOnlyDictionary<string, double>>()),
            };
            File.WriteAllBytes(path, ListSave(99, new() { [item] = bank, [arrow] = 1000 },
                character: character, timestamp: time, combat: combat));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 25, 100);
            var (w, _) = Setup(out _, source: watch);
            var result = Wait(w, w.Start(new("drops", Item: item, Quantity: 30)));
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            var time = Assert.IsType<CombatTiming>(result.CombatTiming);
            Assert.Equal(30, time.Drop!.Quantity);
            Assert.Equal(item, time.Drop.Item);
            Assert.Equal(Assert.Single(result.Stretches).Loot!.Kills, (double)time.Kills, 7);
            Assert.Equal(time, w.Track().CombatTiming);
            Assert.Equal(30, result.CombatStock!.Drop!.Quantity);
            Assert.Null(result.CombatStock.Kills);
            Assert.Equal(time.Samples, result.CombatStock.Samples);
            Load(1, 45, 1);
            var changed = GroupReport(w, 1);
            Assert.Equal(20, changed.DropsDone);
            Assert.Equal(10, changed.CombatTiming!.Drop!.Quantity);
            Assert.True(changed.CombatTiming.AtLuckHours < time.AtLuckHours);
            Assert.Equal(10, changed.CombatStock!.Drop!.Quantity);
            Load(2, 58, 1);
            var done = GroupReport(w, 2);
            Assert.Equal("complete", done.Status);
            Assert.Null(done.CombatTiming);
            Assert.Null(done.CombatStock);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Loot_timing_uses_the_goal_even_if_the_example_stack_overshoots_it()
    {
        const string arrow = "MelvorBase:IronArrows";
        var combat = new Dictionary<string, byte[]>
        {
            ["Equipment"] = SavedBow(51),
            ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(695); }),
        };
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [arrow] = 4 }, combat: combat));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("drops", Item: arrow, Quantity: 1, ProtectLocked: true);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.True(Assert.Single(plan.Stretches).Loot!.Target.Quantity > 1);
        Assert.Equal(1, plan.CombatTiming!.Drop!.Quantity);
        Assert.Equal(1, plan.CombatStock!.Drop!.Quantity);
        Assert.Equal(plan.CombatTiming, w.Track().CombatTiming);
        Assert.True(plan.CombatStock.Covered < plan.CombatStock.Samples * plan.CombatStock.Chance);
        var amount = Assert.Single(plan.CombatStock.Items);
        Assert.Equal(55, amount.Available);
        Assert.Equal(amount.Ready, Assert.Single(plan.CombatStock.Targets).Quantity);

        var split = Wait(w, w.Start(req with { Quantity = 10 }));
        Assert.True(split.Reached && split.Tracking, split.OutOfReach);
        Assert.True(split.Stretches.Count(s => s.Loot is not null) > 1);
        Assert.Null(split.CombatTiming);
        Assert.Null(w.Track().CombatTiming);
        Assert.Null(split.CombatStock!.Drop);

        var free = Wait(w, w.Start(req with { Quantity = 10, FreeInputs = true }));
        Assert.Equal(10, free.CombatTiming!.Drop!.Quantity);
        Assert.Null(free.CombatTiming.SuppliedByLuck);
        Assert.Null(free.CombatStock);
        Assert.Equal(free.CombatTiming, w.Track().CombatTiming);
    }

    [GameDataFact]
    public void Following_recognises_a_combat_loot_promotion_even_after_the_bones_were_spent()
    {
        const string bone = "MelvorBase:Bone";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int looted)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var combat = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(),
                ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(920); }),
                ["Statistics"] = FormatTests.CombatStatistics(new Dictionary<string, double> { [bone] = looted },
                    new Dictionary<string, IReadOnlyDictionary<string, double>>()),
            };
            File.WriteAllBytes(path, ListSave(92, new(), character: character, timestamp: time, combat: combat));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 1249);
            var (w, _) = Setup(out _, source: watch);
            var result = Wait(w, w.Start(new("drops", Item: bone, Quantity: 17)));
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            Assert.Equal(3, result.Stretches.Count);
            Assert.Equal(1, result.Stretches[0].Loot!.Kills, 8);
            var promotion = result.Stretches[1];
            Assert.Contains("Rank earned · Apprentice Prayer", promotion.Name);
            Assert.Equal(promotion.From, promotion.To);
            Assert.Equal(result.Stretches[0].To, promotion.From);
            Assert.Equal(16, result.Stretches[2].Loot!.Kills, 8);
            Assert.Null(result.CombatTiming);
            Load(1, 1250);
            var after = GroupReport(w, 1);
            Assert.Equal(1, after.DropsDone);
            Assert.Contains(after.Interrupts, i => i.Kind == "Milestone" && i.What.Contains("Apprentice Prayer"));
            Assert.DoesNotContain(after.Interrupts, i => i.Kind == "Deviation" && i.What.Contains("guild"));
            Assert.Equal(16, after.CombatTiming!.Drop!.Quantity);
            Load(2, 1266);
            Assert.Equal("complete", GroupReport(w, 2).Status);
        }
        finally { File.Delete(path); }
    }
}
