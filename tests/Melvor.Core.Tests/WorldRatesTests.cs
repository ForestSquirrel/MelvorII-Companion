// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using System.Text.Json;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>World model Phase 2: the calculators read their side inputs from a snapshot, so a changed snapshot is a what-if.</summary>
public class WorldRatesTests
{
    private static (CalcView Calc, SaveWatcher Watch) Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = TestEnv.Watch();
        return (new CalcView(lk, watch), watch);
    }

    private static readonly Dictionary<string, string?> None = [];

    [SaveFact]
    public void The_live_snapshot_passed_explicitly_gives_the_same_tables()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            foreach (var (key, _) in CalcView.SkillKeys)
                Assert.Equal(JsonSerializer.Serialize(calc.Table(key, None)), JsonSerializer.Serialize(calc.Table(key, None, world: live)));
        }
        finally { watch.Dispose(); }
    }

    [SaveFact]
    public void Levels_in_a_what_if_snapshot_change_the_table()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            const string wc = "MelvorBase:Woodcutting";
            double xp99 = ExperienceTable.XpForLevel(99);
            var what = live with { Xp = live.Xp.SetItem(wc, new Flow(xp99)) };
            var t = calc.Table("woodcutting", None, world: what)!;
            Assert.Equal(99, t.Level);
            Assert.All(t.Rows.Where(r => r.LevelRequired <= 99 && r.Requirement is null), r => Assert.True(r.Unlocked, r.Name));
            Assert.Equal(ExperienceTable.LevelFromXp(live.Xp.GetValueOrDefault(wc).Value), calc.Table("woodcutting", None)!.Level); // live unchanged
        }
        finally { watch.Dispose(); }
    }

    [SaveFact]
    public void A_tool_added_in_a_snapshot_matches_the_toolbelt_option()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            const string entity = "MelvorBase:Woodcutting";
            // A woodcutting row's numbers with an empty probe slot either way: snapshot path vs the UI's "tb:" option path.
            var viaOption = calc.Table("woodcutting", new Dictionary<string, string?> { ["tb:WmProbe"] = "none" })!;
            var viaWorld = calc.Table("woodcutting", None, world: live.WithToolbelt(entity, new Dictionary<string, string?> { ["WmProbe"] = null }))!;
            Assert.Equal(viaOption.Rows.Select(r => (r.Id, r.Values.GetValueOrDefault("xp"))), viaWorld.Rows.Select(r => (r.Id, r.Values.GetValueOrDefault("xp"))));
        }
        finally { watch.Dispose(); }
    }

    // ---- declared inputs (Phase 2c) ---------------------------------------------------------------------------------

    /// <summary>A change to one input that keeps every other one as it is (a derived input's raw source moved within its level).</summary>
    private static WorldSnapshot Perturb(WorldSnapshot s, WorldInput input) => input switch
    {
        WorldInput.Xp => s with { Xp = s.Xp.ToImmutableSortedDictionary(kv => kv.Key, kv => new Flow(ExperienceTable.XpForLevel(ExperienceTable.LevelFromXp(kv.Value.Value)) is var start && start == kv.Value.Value ? start + 1e-3 : start), StringComparer.Ordinal) },
        WorldInput.Techniques => s with { Techniques = s.Techniques.ToImmutableSortedDictionary(kv => kv.Key, kv => new Flow(MoreProgressReader.TechniqueXpFor(MoreProgressReader.TechniqueLevel(kv.Value.Value, 999)) is var start && start == kv.Value.Value ? start + 1e-3 : start), StringComparer.Ordinal) },
        WorldInput.Journal => s with { Journal = s.Journal.ToImmutableSortedDictionary(kv => kv.Key, kv => kv.Value with { Xp = new Flow(MoreProgressReader.JournalXpFor(MoreProgressReader.JournalLevel(kv.Value.Xp.Value)) is var start && start == kv.Value.Xp.Value ? start + 1e-3 : start) }, StringComparer.Ordinal) },
        WorldInput.Bank => s with { Bank = WorldSnapshot.Empty<Flow>() },
        WorldInput.Currencies => s with { Currencies = WorldSnapshot.Empty<Flow>() },
        WorldInput.Found => s with { Found = [] },
        WorldInput.Plots => s with { Plots = WorldSnapshot.Empty<FarmingPlotSave>() },
        WorldInput.GrainMill => s with { GrainMill = null },
        WorldInput.Pastures => s with { Pastures = WorldSnapshot.Empty<RanchingLandSave>() },
        WorldInput.Overgrowth => s with { Overgrowth = WorldSnapshot.Empty<ImmutableSortedDictionary<string, int>>() },
        WorldInput.FishingPriorities => s with { FishingPriorities = WorldSnapshot.Empty<string>() },
        WorldInput.Food => s with { Food = WorldSnapshot.Empty<string>() },
        WorldInput.CurrentHitpoints => s with { CurrentHitpoints = s.CurrentHitpoints == 1 ? 2 : 1 },
        WorldInput.Auroras => s with { Auroras = WorldSnapshot.Empty<RareEventsState>() },
        WorldInput.Stances => s with { Stances = WorldSnapshot.Empty<string>() },
        WorldInput.Prayers => s with { Prayers = WorldSnapshot.Empty<string>() },
        WorldInput.Spell => s with { Spell = new SpellChoice("x", "y", "z") },
        WorldInput.SlayerTasks => s with { SlayerTasks = WorldSnapshot.Empty<SlayerTask>() },
        _ => s, // declared by every skill (the player's inputs): not perturbed here
    };

    private static readonly Dictionary<string, string?>[] OptionSets = [[], new() { ["tb:WmProbe"] = "none" }];

    /// <summary>
    /// Soundness of the declared inputs: for every skill, changing any input it does not declare leaves its table as it
    /// was (raw XP moved within its level, bank emptied, plots cleared…).
    /// </summary>
    [SaveFact]
    public void Undeclared_inputs_do_not_change_any_table()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            int compared = 0;
            foreach (var (key, _) in CalcView.SkillKeys)
                foreach (var options in OptionSets)
                {
                    var declared = CalcView.InputsOf(key, options);
                    string expected = JsonSerializer.Serialize(calc.Table(key, options, world: live));
                    foreach (var input in Enum.GetValues<WorldInput>().Where(i => !declared.Contains(i)))
                    {
                        var changed = Perturb(live, input);
                        if (ReferenceEquals(changed, live)) continue;
                        Assert.True(expected == JsonSerializer.Serialize(calc.Table(key, options, world: changed)),
                            $"{key} ({string.Join(",", options.Keys)}): changing {input} changed the table but it is not declared");
                        compared++;
                    }
                }
            Assert.True(compared > 200, $"only {compared} comparisons");
        }
        finally { watch.Dispose(); }
    }

    [SaveFact]
    public void Cached_tables_hit_on_undeclared_changes_and_miss_on_declared_ones()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            var t1 = calc.CachedTable("woodcutting", None, live);
            Assert.Equal(JsonSerializer.Serialize(calc.Table("woodcutting", None, world: live)), JsonSerializer.Serialize(t1));
            Assert.Equal((0, 1), (calc.TableCacheStats.Hits, calc.TableCacheStats.Misses));

            // The bank and raw XP within a level are not woodcutting inputs: same entry.
            var moreLogs = live with { Bank = live.Bank.SetItem("MelvorBase:Oak_Logs", new Flow(1e6)) };
            Assert.Same(t1, calc.CachedTable("woodcutting", None, moreLogs));
            Assert.Same(t1, calc.CachedTable("woodcutting", None, Perturb(live, WorldInput.Xp)));
            Assert.Equal(2, calc.TableCacheStats.Hits);

            // A level-up is: a new entry, and its table has the new level.
            const string wc = "MelvorBase:Woodcutting";
            int level = ExperienceTable.LevelFromXp(live.Xp.GetValueOrDefault(wc).Value);
            var up = live with { Xp = live.Xp.SetItem(wc, new Flow(ExperienceTable.XpForLevel(Math.Min(level + 1, 120)))) };
            var t2 = calc.CachedTable("woodcutting", None, up);
            Assert.Equal(2, calc.TableCacheStats.Misses);
            if (level < 120) Assert.Equal(level + 1, t2!.Level);

            // Other options are another function.
            calc.CachedTable("woodcutting", new Dictionary<string, string?> { ["overgrowth"] = "on" }, live);
            Assert.Equal(3, calc.TableCacheStats.Misses);
        }
        finally { watch.Dispose(); }
    }

    [Fact]
    public void Reusing_immutable_level_maps_keeps_technique_skill_and_journal_thresholds_separate()
    {
        var shared = WorldSnapshot.Empty<Flow>().Add("x", 100);
        var journal = WorldSnapshot.Empty<JournalEntry>().Add("y", new(false, MoreProgressReader.JournalXpFor(2) - 1));
        var w = new WorldSnapshot { Xp = shared, Techniques = shared, Journal = journal };
        string Key(WorldSnapshot state) => DeclaredInputs.Key(state, DeclaredInputs.Player);
        var before = Key(w);
        Assert.Equal(before, Key(w with { Techniques = shared.SetItem("x", 99) }));
        Assert.Equal(before, Key(w with { Xp = shared.SetItem("x", 99) }));
        Assert.NotEqual(before, Key(w with { Techniques = shared.SetItem("x", MoreProgressReader.TechniqueXpFor(2)) }));
        Assert.NotEqual(before, Key(w with { Journal = journal.SetItem("y", new(true, journal["y"].Xp)) }));
        Assert.NotEqual(before, Key(w with { Journal = journal.SetItem("y", new(false, MoreProgressReader.JournalXpFor(2))) }));
        Assert.Equal(before, Key(w));
    }

    [Fact]
    public void Declared_input_key_ignores_other_inputs_and_raw_xp_within_a_level()
    {
        var a = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().SetItem("s", new Flow(ExperienceTable.XpForLevel(10) + 5)),
            Bank = WorldSnapshot.Empty<Flow>().SetItem("i", new Flow(1)),
        };
        var sameLevel = a with { Xp = a.Xp.SetItem("s", new Flow(ExperienceTable.XpForLevel(10) + 50)) };
        var nextLevel = a with { Xp = a.Xp.SetItem("s", new Flow(ExperienceTable.XpForLevel(11))) };
        var otherBank = a with { Bank = a.Bank.SetItem("i", new Flow(2)) };
        WorldInput[] levels = [WorldInput.Levels];
        Assert.Equal(DeclaredInputs.Key(a, levels), DeclaredInputs.Key(sameLevel, levels));
        Assert.Equal(DeclaredInputs.Key(a, levels), DeclaredInputs.Key(otherBank, levels));
        Assert.NotEqual(DeclaredInputs.Key(a, levels), DeclaredInputs.Key(nextLevel, levels));
        Assert.NotEqual(DeclaredInputs.Key(a, [WorldInput.Xp]), DeclaredInputs.Key(sameLevel, [WorldInput.Xp]));
        Assert.Equal(DeclaredInputs.Key(a, [WorldInput.Bank, WorldInput.Levels]), DeclaredInputs.Key(a, [WorldInput.Levels, WorldInput.Bank, WorldInput.Bank]));
    }

    [GameDataFact]
    public void Thieving_checks_the_selected_tool_as_well_as_the_location_and_recipe()
    {
        const string thieving = "MelvorBase:Thieving";
        var calc = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), null);
        var high = new Flow(ExperienceTable.XpForLevel(99));
        var world = new WorldSnapshot().WithToolbelt(thieving, new Dictionary<string, string?> { ["MelvorBase:ThievingTool"] = "MelvorBase:Lockpick" });
        world = world with { Xp = world.Xp.SetItem(thieving, high) };
        CalcRowDto Row(WorldSnapshot w, string name, string? tool = null)
        {
            var options = new Dictionary<string, string?> { ["tb:MelvorBase:ThievingTool"] = tool };
            return calc.Table("thieving", options, w.State(TestEnv.Data), w)!.Rows.Single(r => r.Id == "MelvorBase:" + name);
        }
        Assert.True(Row(world, "LockedThugChest").Unlocked);
        Assert.False(Row(world, "LockedThugChest", "none").Unlocked);
        Assert.False(Row(world, "LockedThugChest", "MelvorBase:BankChestKey").Unlocked);
        Assert.True(Row(world, "LockedThugChest", "MelvorBase:ThugChestKey").Unlocked);
        Assert.False(Row(world, "LockedBeastChest").Unlocked);
        Assert.True(Row(world with { Xp = world.Xp.SetItem("MelvorBase:Hunting", high) }, "LockedBeastChest").Unlocked);

        var locked = Row(world, "WizardScholar");
        Assert.False(locked.Unlocked);
        Assert.Contains("Fire Wizard Hat", locked.Requirement);
        Assert.Contains("Fire Wizard Robe", locked.Requirement);
        world = world.WithToolbelt(thieving, new Dictionary<string, string?> { ["MelvorBase:ThievingHelmet"] = "MelvorBase:FireWizardHat" });
        Assert.False(Row(world, "WizardScholar").Unlocked);
        world = world.WithToolbelt(thieving, new Dictionary<string, string?> { ["MelvorBase:ThievingTorso"] = "MelvorBase:FireWizardRobes" });
        Assert.True(Row(world, "WizardScholar").Unlocked);
    }

    [GameDataFact]
    public void Virtual_xp_keeps_real_requirements_combat_stats_modifiers_and_rate_keys_at_99()
    {
        var data = TestEnv.Data;
        var calc = new CalcView(new Lookups(data, TestEnv.Index), null);
        const string attack = "MelvorBase:Attack";
        var all = CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct();
        WorldSnapshot At(int level) => new()
        {
            Xp = all.ToImmutableSortedDictionary(id => id, _ => new Flow(ExperienceTable.XpForLevel(level)), StringComparer.Ordinal),
        };
        var cap = At(99);
        var above = At(120);
        var state = above.State(data);
        Assert.Equal(120, ExperienceTable.LevelFromXp(state.Xp[attack]));
        Assert.Equal(99, state.Level(attack));
        Assert.Equal(99, above.Modifiers(data).LevelOf!(attack));
        var combat = above.CombatLevels(data);
        Assert.Equal(6, combat.Count);
        Assert.All(combat.Values, value => Assert.Equal(99, value));
        Assert.Equal(DeclaredInputs.Key(cap, [WorldInput.Levels]), DeclaredInputs.Key(above, [WorldInput.Levels]));
        Assert.NotEqual(DeclaredInputs.Key(cap, [WorldInput.Xp]), DeclaredInputs.Key(above, [WorldInput.Xp]));
        var requires100 = JsonSerializer.SerializeToElement(new
        {
            Type = "MelvorBase:Level", Data = new { Component = new { Entity = attack }, Level = 100 },
        });
        Assert.False(state.Check(requires100));
        Assert.Equal(99, new GuildWork("id", "attack", GuildMeasure.Level, 100) { Subject = attack }.Read(above));

        foreach (var key in new[] { "astrology", "cooking", "thieving", "agility" })
        {
            var a = calc.Table(key, None, world: cap)!;
            var b = calc.Table(key, None, world: above)!;
            Assert.Equal(99, b.Level);
            Assert.NotEmpty(a.Rows);
            Assert.Equal(JsonSerializer.Serialize(a.Rows), JsonSerializer.Serialize(b.Rows));
        }
    }

    [Fact]
    public void Player_rate_lookups_share_values_by_inputs_across_concurrent_requests_and_derived_snapshots()
    {
        var world = new WorldSnapshot { Xp = WorldSnapshot.Empty<Flow>().Add("farm", 100) };
        var cache = new RateCache<int>();
        int computes = 0;
        int Read(WorldSnapshot w, string fn = "production", IEnumerable<WorldInput>? inputs = null) =>
            cache.GetOrAdd(w, fn, inputs ?? DeclaredInputs.Player, () => Interlocked.Increment(ref computes));
        var results = new int[128];
        Parallel.For(0, results.Length, i => results[i] = Read(world));
        Assert.All(results, n => Assert.Equal(1, n));
        Assert.Equal(1, computes);
        Assert.Equal(1, cache.Misses);
        Assert.Equal(127, cache.Hits);
        var otherBank = world with { Bank = world.Bank.SetItem("wood", 500) };
        Assert.Equal(1, Read(otherBank));
        Assert.Equal(1, Read(world, inputs: DeclaredInputs.Player.Reverse()));
        Assert.Equal(2, Read(world, "maintenance"));
        Assert.Equal(3, Read(world with { Pets = world.Pets.Add("pet") }));
        Assert.Equal(4, Read(world with { Xp = world.Xp.SetItem("farm", ExperienceTable.XpForLevel(50)) }));
        Assert.Equal(5, Read(world, inputs: [.. DeclaredInputs.Player, WorldInput.Bank]));
        Assert.Equal(6, Read(otherBank, inputs: [.. DeclaredInputs.Player, WorldInput.Bank]));
        Assert.Equal(6, cache.Count);
        cache.Clear();
        Assert.Equal(7, Read(world));
        Assert.Equal(7, cache.Misses);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void A_previous_player_key_matches_a_full_check_across_changes_to_levels_and_modifiers()
    {
        var w = new WorldSnapshot { Xp = WorldSnapshot.Empty<Flow>().Add("cook", 0).Add("farm", 100) };
        var first = DeclaredInputs.PlayerKey(w);
        var next = w with { Bank = w.Bank.Add("grain", 20), Xp = w.Xp.SetItem("farm", 101) };
        Assert.True(DeclaredInputs.SamePlayer(next, w));
        Assert.Equal(first, DeclaredInputs.PlayerKey(next));
        WorldSnapshot[] changes =
        [
            next with { Xp = next.Xp.SetItem("farm", ExperienceTable.XpForLevel(50)) },
            next with { Xp = next.Xp.Add("fish", 0) },
            next with { Xp = next.Xp.Remove("cook").Add("fry", 0) },
            next with { Techniques = next.Techniques.Add("track", 200) },
            next with { Journal = next.Journal.Add("cat", new JournalEntry(true, 1)) },
            next with { JournalCounts = new(0, 1) },
            next with { Worn = next.Worn.Add("hand", new WornSlot("glove", 1, false)) },
            next.WithToolbelt("farm", new Dictionary<string, string?> { ["tool"] = "scythe" }),
            next with { Pets = next.Pets.Add("pet") },
            next with { ShopPurchases = next.ShopPurchases.Add("shop", 1) },
            next with { Statistics = next.Statistics.Add("eggs", 1) },
            next with { Bonfire = "oak" },
        ];
        Parallel.ForEach(changes, updated =>
        {
            Assert.False(DeclaredInputs.SamePlayer(updated, next));
            var key = DeclaredInputs.PlayerKey(updated);
            Assert.Equal(DeclaredInputs.Key(updated, DeclaredInputs.Player), key);
            Assert.NotEqual(first, key);
        });
    }
}
