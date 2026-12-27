// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class WorldSnapshotTests
{
    private static ImmutableSortedDictionary<string, T> Map<T>(params (string Key, T Value)[] items) =>
        items.Aggregate(ImmutableSortedDictionary.Create<string, T>(StringComparer.Ordinal), (m, kv) => m.SetItem(kv.Key, kv.Value));

    private static readonly DateTime T0 = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    [GameDataFact]
    public void Snapshot_keeps_wallet_values_with_header_fallback_for_missing_currencies()
    {
        var wallet = new Dictionary<string, long> { ["MelvorBase:PrayerPoints"] = 172372, ["MelvorBase:GoldPieces"] = 1222 };
        var save = SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave(wallet: wallet)));
        var world = WorldSnapshot.FromSave(save, TestEnv.Data);
        Assert.Equal(172372, world.Currencies["MelvorBase:PrayerPoints"].Value);
        Assert.Equal(1222, world.Currencies["MelvorBase:GoldPieces"].Value);
        Assert.Equal(save.Header.SlayerCoins, world.Currencies["MelvorBase:SlayerCoins"].Value);
        Assert.DoesNotContain("MelvorBase:PrayerPoints", world.Bank.Keys);
    }

    private static WorldSnapshot Sample() => new()
    {
        Time = T0,
        Xp = Map(("MelvorBase:Woodcutting", new Flow(1000)), ("MelvorBase:Mining", new Flow(500, 20))),
        Bank = Map(("MelvorBase:Oak_Logs", new Flow(10)), ("MelvorBase:Copper_Ore", new Flow(3.5))),
        Guild = Map(("MelvorBase:Mining", new GuildRank(new Interval(10, 30), "MelvorBase:Rank1", "MelvorBase:Rank2", 4, 2))),
        Bonfire = "MelvorBase:OakBonfire",
        Found = ["MelvorBase:Oak_Logs"],
    };

    // ---- flows ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Flow_value_and_time_to_threshold_are_closed_form()
    {
        var f = new Flow(100, 50);
        Assert.Equal(200, f.At(2));
        Assert.Equal(3, f.HoursTo(250));
        Assert.Equal(0, f.HoursTo(100));
        Assert.Equal(double.PositiveInfinity, f.HoursTo(50));          // rate points away
        Assert.Equal(double.PositiveInfinity, new Flow(1).HoursTo(2)); // no rate
        Assert.Equal(2, new Flow(10, -5).HoursTo(0));                  // a stock running out
    }

    [Fact]
    public void Interval_containment_and_narrowing()
    {
        var wide = new Interval(10, 30);
        Assert.True(new Interval(12, 20).Within(wide));
        Assert.True(wide.Within(wide));
        Assert.False(new Interval(5, 20).Within(wide));
        Assert.True(Interval.Exact(7).IsExact);
        Assert.True(wide.Contains(30));
        Assert.False(wide.Contains(31));
    }

    // ---- hashing -------------------------------------------------------------------------------------------------

    [Fact]
    public void Hash_is_stable_and_ignores_insertion_order_and_time()
    {
        var a = Sample();
        var b = new WorldSnapshot
        {
            Time = T0.AddHours(5),
            Found = ["MelvorBase:Oak_Logs"],
            Bonfire = "MelvorBase:OakBonfire",
            Guild = a.Guild,
            Bank = Map(("MelvorBase:Copper_Ore", new Flow(3.5)), ("MelvorBase:Oak_Logs", new Flow(10))),
            Xp = Map(("MelvorBase:Mining", new Flow(500, 20)), ("MelvorBase:Woodcutting", new Flow(1000))),
        };
        Assert.Equal(a.Hash, a.Hash);
        Assert.Equal(32, a.Hash.Length);
        Assert.Equal(a.Hash, b.Hash);
        Assert.True(a.SameState(b));
        Assert.NotEqual(a, b); // equality also needs the same time
        Assert.Equal(a, a with { });
    }

    [Fact]
    public void Hash_changes_with_any_property_but_not_below_12_significant_digits()
    {
        var a = Sample();
        Assert.NotEqual(a.Hash, (a with { Bank = a.Bank.SetItem("MelvorBase:Oak_Logs", new Flow(11)) }).Hash);
        Assert.NotEqual(a.Hash, (a with { Xp = a.Xp.SetItem("MelvorBase:Mining", new Flow(500, 21)) }).Hash); // rates count
        Assert.NotEqual(a.Hash, (a with { Bonfire = null }).Hash);
        Assert.NotEqual(a.Hash, (a with { Found = a.Found.Add("MelvorBase:Copper_Ore") }).Hash);
        // An empty section and a missing key hash differently from a zero value.
        Assert.NotEqual(a.Hash, (a with { Bank = a.Bank.SetItem("MelvorBase:Iron_Ore", Flow.Zero) }).Hash);

        var noisy = a with { Xp = a.Xp.SetItem("MelvorBase:Woodcutting", new Flow(1000 + 1e-10)) };
        Assert.Equal(a.Hash, noisy.Hash);
        var negZero = a with { Bank = a.Bank.SetItem("MelvorBase:Copper_Ore", new Flow(3.5, -0.0)) };
        Assert.Equal(a.Hash, negZero.Hash);
    }

    [Fact]
    public void Same_name_in_different_sections_hashes_differently()
    {
        var x = new WorldSnapshot { Prayers = Map(("a", "b")) };
        var y = new WorldSnapshot { Stances = Map(("a", "b")) };
        Assert.NotEqual(x.Hash, y.Hash);
    }

    [Fact]
    public void With_shares_untouched_sections()
    {
        var a = Sample();
        var b = a with { Bank = a.Bank.SetItem("MelvorBase:Oak_Logs", new Flow(20)) };
        Assert.Same(a.Xp, b.Xp);
        Assert.Same(a.Guild, b.Guild);
        Assert.NotSame(a.Bank, b.Bank);
    }

    // ---- diff ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Diff_of_a_snapshot_with_itself_is_empty()
    {
        var a = Sample();
        Assert.Empty(WorldDiff.Diff(a, a));
        Assert.Empty(WorldDiff.Diff(a, a with { Time = T0.AddHours(1) })); // time is not a property
    }

    [Fact]
    public void Diff_lists_added_removed_and_changed_in_section_then_key_order()
    {
        var a = Sample();
        var b = a with
        {
            Xp = a.Xp.SetItem("MelvorBase:Woodcutting", new Flow(1500)),
            Bank = a.Bank.Remove("MelvorBase:Copper_Ore").SetItem("MelvorBase:Iron_Ore", new Flow(2)),
            Found = a.Found.Add("MelvorBase:Iron_Ore"),
            Bonfire = null,
        };
        var d = WorldDiff.Diff(a, b);
        Assert.Equal(
        [
            "xp/MelvorBase:Woodcutting:Changed",
            "bank/MelvorBase:Copper_Ore:Removed",
            "bank/MelvorBase:Iron_Ore:Added",
            "found/MelvorBase:Iron_Ore:Added",
            "bonfire/:Removed",
        ], d.Select(c => $"{c.Section}/{c.Key}:{c.Kind}"));
        var wc = d[0];
        Assert.Equal("{Rate:0,Value:1000}", wc.Before);
        Assert.Equal("{Rate:0,Value:1500}", wc.After);
        Assert.Equal("\"MelvorBase:OakBonfire\"", d[^1].Before);
        Assert.Null(d[^1].After);
    }

    [Fact]
    public void Diff_ignores_float_noise()
    {
        var a = Sample();
        var b = a with { Bank = a.Bank.SetItem("MelvorBase:Copper_Ore", new Flow(3.5 + 1e-13)) };
        Assert.Empty(WorldDiff.Diff(a, b));
    }

    [Fact]
    public void A_narrowing_guild_range_is_information_not_a_change()
    {
        var a = Sample();
        var narrowed = a with { Guild = a.Guild.SetItem("MelvorBase:Mining", new GuildRank(new Interval(15, 25), "MelvorBase:Rank1", "MelvorBase:Rank2", 4, 1)) };
        var d = Assert.Single(WorldDiff.Diff(a, narrowed));
        Assert.Equal(ChangeKind.Narrowed, d.Kind);
        Assert.Empty(WorldDiff.Changes(a, narrowed));

        // Outside the old range, or a task done: a change.
        var moved = a with { Guild = a.Guild.SetItem("MelvorBase:Mining", new GuildRank(new Interval(31, 31), "MelvorBase:Rank2", "MelvorBase:Rank2", 4, 0)) };
        Assert.Equal(ChangeKind.Changed, Assert.Single(WorldDiff.Diff(a, moved)).Kind);
        var done = a with { Guild = a.Guild.SetItem("MelvorBase:Mining", new GuildRank(new Interval(15, 25), "MelvorBase:Rank1", "MelvorBase:Rank2", 5, 1)) };
        Assert.Equal(ChangeKind.Changed, Assert.Single(WorldDiff.Diff(a, done)).Kind);
    }

    [Fact]
    public void Diff_compares_nested_records_by_value()
    {
        var plot = new FarmingPlotSave("MelvorBase:Plot1", FarmingPlotSave.Growing, "MelvorBase:Potato", 100, 50);
        var a = new WorldSnapshot { Plots = Map(("MelvorBase:Plot1", plot)) };
        var same = new WorldSnapshot { Plots = Map(("MelvorBase:Plot1", plot with { })) };
        Assert.Empty(WorldDiff.Diff(a, same));
        Assert.Equal(a.Hash, same.Hash);
        var grown = new WorldSnapshot { Plots = Map(("MelvorBase:Plot1", plot with { State = FarmingPlotSave.Grown, TicksLeft = 0 })) };
        Assert.Equal(ChangeKind.Changed, Assert.Single(WorldDiff.Diff(a, grown)).Kind);

        var tasks = new WorldSnapshot { SlayerTasks = Map(("m", new SlayerTask("m", "e", 10, 1, false, false, ["x", "y"]))) };
        var tasksCopy = new WorldSnapshot { SlayerTasks = Map(("m", new SlayerTask("m", "e", 10, 1, false, false, new List<string> { "x", "y" }))) };
        Assert.Empty(WorldDiff.Diff(tasks, tasksCopy)); // lists compared by content, not reference
    }

    // ---- the live save -------------------------------------------------------------------------------------------

    [SaveFact]
    public void Live_save_snapshot_round_trips_the_save_readers()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var s = WorldSnapshot.FromSave(save, TestEnv.Data);

        Assert.Equal(save.Header.Timestamp.Kind == DateTimeKind.Local ? save.Header.Timestamp.ToUniversalTime() : save.Header.Timestamp, s.Time);
        Assert.Equal(DateTimeKind.Utc, s.Time.Kind);
        Assert.Equal(save.ReadCurrentHitpoints(), s.CurrentHitpoints);
        Assert.Equal(save.ReadExperience().OrderBy(k => k.Key, StringComparer.Ordinal), s.Xp.Select(kv => KeyValuePair.Create(kv.Key, kv.Value.Value)));
        Assert.All(s.Xp.Values, f => Assert.Equal(0, f.Rate));
        Assert.Equal(save.ReadBank().OrderBy(k => k.Key, StringComparer.Ordinal), s.Bank.Select(kv => KeyValuePair.Create(kv.Key, (long)kv.Value.Value)));
        var stored = (save.ReadEquipment()?.Loadouts.Values.SelectMany(slots => slots) ?? [])
            .Where(slot => !slot.IsOccupied && slot.ItemId is not null).CountBy(slot => slot.ItemId!);
        Assert.Equal(stored.OrderBy(k => k.Key, StringComparer.Ordinal), s.StoredGear);
        Assert.Equal(save.Header.GP, (long)s.Currencies["MelvorBase:GoldPieces"].Value);
        Assert.Equal(save.ReadFoundItems().Order(StringComparer.Ordinal), s.Found.ToList());
        Assert.Equal(save.ReadShopPurchases().OrderBy(k => k.Key, StringComparer.Ordinal), s.ShopPurchases);
        Assert.Equal(save.ReadUnlockedPets().Order(StringComparer.Ordinal), s.Pets.ToList());
        Assert.Equal(save.ReadActiveBonfire(), s.Bonfire);
        Assert.Equal(save.ReadRareEvents().Where(e => e.EventId is not null).OrderBy(e => e.EntityId, StringComparer.Ordinal), s.Auroras.Values);
        Assert.Equal(save.ReadAgilityTechniques().Count, s.Techniques.Count);
        Assert.Equal(save.ReadFarmingPlots().Count, s.Plots.Count);
        Assert.Equal(save.ReadRanching().Count, s.Pastures.Count);
        Assert.Equal(save.ReadSlayerTasks().Count, s.SlayerTasks.Count);
        Assert.Equal(save.ReadQuests().Count, s.Quests.Count);

        // The same views PlayerState builds today.
        var state = new PlayerState(save, TestEnv.Data);
        Assert.Equal(state.ToolbeltItems.Order(StringComparer.Ordinal),
            s.Toolbelts.Values.SelectMany(b => b.Values.Select(t => t.Item)).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(state.WornItems.Order(StringComparer.Ordinal),
            s.Worn.Values.Where(w => w.Item is not null).Select(w => w.Item!).Distinct().Order(StringComparer.Ordinal));
        var stats = save.ReadAllStatistics();
        Assert.Equal(stats.Simple.Count + stats.Keyed.Sum(k => k.Value.Count), s.Statistics.Count);
        foreach (var g in state.Guild!.Values)
        {
            var r = s.Guild[g.Skill];
            Assert.Equal((g.PointsMin, g.PointsMax, g.RankMin, g.RankMax), ((int)r.Points.Min, (int)r.Points.Max, r.RankMin, r.RankMax));
        }

        // Stable: a second build from the same save is the same state.
        var again = WorldSnapshot.FromSave(save, TestEnv.Data);
        Assert.Equal(s.Hash, again.Hash);
        Assert.Equal(s, again);
        Assert.Empty(WorldDiff.Diff(s, again));
    }

    // ---- the player a snapshot describes (Phase 2) -----------------------------------------------------------------

    private static string Key(ModifierEntry e) => string.Join("|", e.Source.Kind, e.Source.Name, e.StatsType, e.Name,
        string.Join(",", e.Context.Order(StringComparer.Ordinal)), Canon.Number(e.Value), e.IsGlobal,
        e.FromContext is null ? "-" : string.Join(",", e.FromContext.Order(StringComparer.Ordinal)), e.Unevaluated,
        e.Conditional?.Condition.GetRawText(), e.Conditional?.IfMet);

    private static void AssertSameModifiers(ModifierSet expected, ModifierSet actual)
    {
        Assert.Equal(expected.Entries.Select(Key).Order(StringComparer.Ordinal), actual.Entries.Select(Key).Order(StringComparer.Ordinal));
        Assert.Equal(expected.CombatEffects.Select(c => c.Source + c.Key).Order(StringComparer.Ordinal),
            actual.CombatEffects.Select(c => c.Source + c.Key).Order(StringComparer.Ordinal));
        Assert.Equal(expected.Notes.Order(StringComparer.Ordinal), actual.Notes.Order(StringComparer.Ordinal));
        Assert.Equal(expected.Guild.OrderBy(g => g.Skill, StringComparer.Ordinal).Select(g => g with { UnknownConditions = [] }),
            actual.Guild.OrderBy(g => g.Skill, StringComparer.Ordinal).Select(g => g with { UnknownConditions = [] }));
        foreach (var skill in new[] { "MelvorBase:Woodcutting", "MelvorBase:Attack", "MelvorBase:Thieving" })
            Assert.Equal(expected.LevelOf!(skill), actual.LevelOf!(skill));
    }

    [SaveFact]
    public void Live_snapshot_gives_the_save_s_modifiers()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var s = WorldSnapshot.FromSave(save, TestEnv.Data);
        AssertSameModifiers(PlayerModifiers.Build(TestEnv.Data, save), s.Modifiers(TestEnv.Data));
    }

    [SaveFact]
    public void Live_snapshot_player_meets_the_same_requirements_as_the_save_s()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var fromSave = new PlayerState(save, TestEnv.Data);
        var fromSnapshot = WorldSnapshot.FromSave(save, TestEnv.Data).State(TestEnv.Data);
        int checkedCount = 0;
        foreach (var type in TestEnv.Data.Types)
            foreach (var o in TestEnv.Data.OfType(type))
                if (o.Json.ValueKind == System.Text.Json.JsonValueKind.Object && o.Json.TryGetProperty("Requirements", out var reqs))
                {
                    Assert.True(fromSave.AllMet(reqs) == fromSnapshot.AllMet(reqs), $"{type} {o.Id}");
                    checkedCount++;
                }
        Assert.True(checkedCount > 100, $"only {checkedCount} requirement lists");
        Assert.Equal(fromSave.Xp.OrderBy(k => k.Key, StringComparer.Ordinal), fromSnapshot.Xp.OrderBy(k => k.Key, StringComparer.Ordinal));
        Assert.Equal(fromSave.JournalLevels.Order(), fromSnapshot.JournalLevels.Order());
        Assert.Equal(fromSave.TechniqueLevels.OrderBy(k => k.Key, StringComparer.Ordinal), fromSnapshot.TechniqueLevels.OrderBy(k => k.Key, StringComparer.Ordinal));
    }

    /// <summary>What-if: an item put on in the snapshot gives the modifiers the save path gives with that item worn.</summary>
    [SaveFact]
    public void Wearing_an_item_in_the_snapshot_matches_the_save_with_that_item()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var s = WorldSnapshot.FromSave(save, TestEnv.Data);
        var item = TestEnv.Data.OfType("Item").First(i =>
        {
            if (s.Worn.Values.Any(w => w.Item == i.Id)) return false;
            var probe = new ModifierSet();
            PlayerModifiers.AddEquipment(TestEnv.Data, probe, new HashSet<string> { i.Id });
            return probe.Entries.Any(e => e.Source.Kind == "Equipment");
        });
        var worn = new Dictionary<string, string> { ["MelvorBase:Ring"] = item.Id };
        var what = s with { Worn = WorldSnapshot.Empty<WornSlot>().SetItem("MelvorBase:Ring", new WornSlot(item.Id, 1, false)) };
        var expected = PlayerModifiers.Build(TestEnv.Data, save, wornOverride: worn);
        var actual = what.Modifiers(TestEnv.Data, new PlayerState(save, TestEnv.Data)); // requirements as the save path sees them
        AssertSameModifiers(expected, actual);
        Assert.Contains(actual.Entries, e => e.Source.Kind == "Equipment" && e.Source.Name == (item.DisplayName ?? item.Id));
    }

    /// <summary>What-if: a tool put on a toolbelt slot in the snapshot matches the save path's toolbelt override.</summary>
    [SaveFact]
    public void A_tool_in_the_snapshot_matches_the_save_s_toolbelt_override()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var s = WorldSnapshot.FromSave(save, TestEnv.Data);
        var tool = TestEnv.Data.OfType("Item").First(i => i.Json.TryGetProperty("Capabilities", out var c)
            && c.TryGetProperty("MelvorBase:Toolbelt", out var tb) && tb.TryGetProperty("Bonuses", out _)
            && !s.Toolbelts.Values.Any(b => b.Values.Any(t => t.Item == i.Id)));
        const string entity = "MelvorBase:Woodcutting", slot = "WorldModelTestSlot";
        var over = new Dictionary<string, IReadOnlyDictionary<string, string?>> { [entity] = new Dictionary<string, string?> { [slot] = tool.Id } };
        var belt = s.Toolbelts.GetValueOrDefault(entity) ?? WorldSnapshot.Empty<ToolSlot>();
        var what = s with { Toolbelts = s.Toolbelts.SetItem(entity, belt.SetItem(slot, new ToolSlot(tool.Id, 1))) };
        var state = new PlayerState(save, TestEnv.Data);
        AssertSameModifiers(PlayerModifiers.Build(TestEnv.Data, save, toolbeltOverride: over), what.Modifiers(TestEnv.Data, state));
    }

    [Fact]
    public void Guild_bonuses_keep_data_order_and_recheck_rank_level_and_loaded_packages()
    {
        const string skill = "T:Astrology";
        using var data = new Melvor.Core.Data.GameData();
        data.AddPackage("""
        { "Namespace": "T", "EntityConfig": { "Astrology": {
            "MasteryGuildRanks": [{"Id":"T:Upper"},{"Id":"T:First"}]
        } }, "Objects": {
          "MasteryGuildRank": [
            {"Id":"Upper","PointPercentRequired":50},{"Id":"First","PointPercentRequired":10}
          ],
          "MasteryGuildBonus": [
            {"Id":"Both", "Requirements":[{"Data":{"Rank":"T:Upper"}},{"Data":{"Rank":"T:First"}}],
             "Rewards":{"Bonuses":{"Global":[{"StatGroup":"xp","Value":1}]}}},
            {"Id":"Starter", "Requirements":[{"Data":{"Rank":"T:First"}}],
             "Rewards":{"Bonuses":{"Global":[{"StatGroup":"xp","Value":2,
               "Scaling":{"Type":"MelvorBase:Level","Data":{"Experience":{"Entity":"T:Astrology"}}}}]}}}
          ]
        }}
        """u8.ToArray());

        double[] Values(string rank, int level)
        {
            var w = new WorldSnapshot
            {
                Time = T0, Xp = Map((skill, new Flow(ExperienceTable.XpForLevel(level)))),
                Guild = Map((skill, new GuildRank(new Interval(10, 10), rank, rank, 1, 0))),
            };
            return [.. w.Modifiers(data).Entries.Select(e => e.Value)];
        }

        Assert.Equal([2d], Values("T:First", 1));
        Assert.Equal([1d, 6d], Values("T:Upper", 3));
        Assert.Equal([1d, 8d], Values("T:Upper", 4));
        Assert.Empty(Values("T:Unknown", 1));
        data.AddPackage("""
        { "Namespace":"Extra", "Objects": { "MasteryGuildBonus": [
            {"Id":"Late", "Requirements":[{"Data":{"Rank":"T:First"}}],
             "Rewards":{"Bonuses":{"Global":[{"StatGroup":"xp","Value":7}]}}}
        ]}}
        """u8.ToArray());
        Assert.Equal([4d, 7d], Values("T:First", 2));
        Assert.Equal([1d, 8d, 7d], Values("T:Upper", 4));
    }

    [Fact]
    public void Bank_reserves_overlap_clamp_and_leave_fractional_progress_and_rates_intact()
    {
        var all = Sample() with
        {
            Bank = Map(("a", new Flow(10)), ("b", new Flow(3.5, 2)), ("c", new Flow(5))),
            LockedBank = Map(("a", 7L), ("c", 1L)),
        };
        Assert.Same(all, all.ReserveStock(false, null));
        var held = all.ReserveStock(true, Map(("a", 4L), ("b", 9L), ("c", 5L), ("missing", 10L)));
        Assert.Equal(3, held.Stock("a"));
        Assert.Equal(10, held.OwnedStock("a"));
        Assert.Equal(new Flow(0.5, 2), held.Bank["b"]);
        Assert.Equal(3.5, held.OwnedStock("b"));
        Assert.DoesNotContain("c", held.Bank.Keys);
        Assert.Equal(5, held.OwnedStock("c"));
        Assert.Equal(Map(("a", 7L), ("b", 3L), ("c", 5L)), held.ReservedBank);
        Assert.Equal(all, held.WithAllStock());
        Assert.Equal(all, held.ReserveStock(false, null));
        Assert.Equal(6, held.ReserveStock(false, Map(("a", 4L))).Stock("a"));
        var changed = held with { Bank = held.Bank.SetItem("a", new Flow(6)) };
        Assert.Equal(13, changed.WithAllStock().Stock("a"));
        Assert.Equal(10, all.Stock("a"));
        var unlocked = all with { LockedBank = WorldSnapshot.Empty<long>() };
        Assert.NotEqual(all.Hash, unlocked.Hash);
        Assert.All(WorldDiff.Diff(all, unlocked), c => Assert.Equal("lockedBank", c.Section));
        var spent = held with { ReservedBank = WorldSnapshot.Empty<long>() };
        Assert.NotEqual(held.Hash, spent.Hash);
        Assert.Equal(3, WorldDiff.Diff(held, spent).Count(c => c.Section == "reservedBank"));
    }

    [Fact]
    public void Shared_sections_cover_the_same_maps_sets_and_values_as_snapshot_hashes()
    {
        var a = Sample();
        Assert.True(a.SharesSections(a with { Time = a.Time.AddHours(1) }));
        Assert.False(a.SharesSections(a with { Xp = a.Xp.SetItem("farm", 1) }));
        Assert.False(a.SharesSections(a with { Bonfire = null }));
        Assert.False(a.SharesSections(a with { Found = a.Found.Add("fish") }));
        Assert.False(a.SharesSections(a with { JournalCounts = new(0, 1) }));
        Assert.False(a.SharesSections(a with { ActivePrayers = a.Prayers.Add("slot", "prayer") }));
        Assert.False(a.SharesSections(a with { ReservedBank = a.ReservedBank.Add("grain", 2) }));
        Assert.False(a.SharesSections(a with { Statistics = a.Statistics.Add("kills", 1) }));
        Assert.True(a.SharesSections(a with { CombatProgress = WorldSnapshot.Empty<double>() }));
    }

    [Fact]
    public void Player_health_reads_only_the_first_length_delimited_integer()
    {
        static int? Read(params int[] values)
        {
            var bytes = FormatTests.Region(w => { foreach (int i in values) w.Write(i); });
            var save = FormatTests.SyntheticSave(version: 34,
                extra: new Dictionary<string, (string, byte[])> { ["MelvorBase:Combat"] = ("Player", bytes) });
            return SaveFile.Parse(SaveFile.Decompress(save)).ReadCurrentHitpoints();
        }
        Assert.Equal(695, Read(4, 695, 900, 12));
        Assert.Equal(1, Read(4, 1));
        Assert.Null(Read(4));
        Assert.Null(Read(8, 41, 12));
        Assert.Null(Read(4, 0));
        Assert.Null(Read(4, -1));
        Assert.Null(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())).ReadCurrentHitpoints());
    }

    [GameDataFact]
    public void Current_health_changes_the_snapshot_and_the_diff()
    {
        var bytes = FormatTests.Region(w => { w.Write(4); w.Write(700); });
        var data = FormatTests.SyntheticSave(version: 34,
            extra: new Dictionary<string, (string, byte[])> { ["MelvorBase:Combat"] = ("Player", bytes) });
        var w = WorldSnapshot.FromSave(SaveFile.Parse(SaveFile.Decompress(data)), TestEnv.Data);
        Assert.Equal(700, w.CurrentHitpoints);
        Assert.True(w.SharesSections(w with { Time = w.Time.AddMinutes(2) }));
        foreach (int? hp in new int?[] { null, 640 })
        {
            var changed = w with { CurrentHitpoints = hp };
            Assert.NotEqual(w.Hash, changed.Hash);
            Assert.False(w.SharesSections(changed));
            Assert.Equal("hitpoints", Assert.Single(WorldDiff.Changes(w, changed)).Section);
        }
    }
}
