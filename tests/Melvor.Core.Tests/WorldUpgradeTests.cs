// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class WorldUpgradeTests
{
    private const string Wood = "MelvorBase:Woodcutting", Con = "MelvorBase:Deedree", Node = "MelvorBase:DeedreeA1";
    private static readonly Dictionary<string, double> None = new();

    [Fact]
    public void Equipment_checks_slot_and_item_requirements_and_returns_a_displaced_item_once()
    {
        using var data = new GameData();
        data.AddPackage("""
          {"Namespace":"Test","Objects":{
            "EquipmentSlot":[{"Id":"Right","FitsType":"Test:Hand","UnlockRequirements":[{"Type":"MelvorBase:PetUnlocked","Data":{"Pet":"Test:Pet"}}]},
                             {"Id":"Left","FitsType":"Test:Hand"}],
            "Item":[{"Id":"Sickle","Capabilities":{"MelvorBase:Equipment":{
              "Type":"Test:Hand","OccupiesSlots":["Test:Left"],
              "Requirements":[{"Type":"MelvorBase:Level","Data":{"Component":{"Entity":"MelvorBase:Woodcutting"},"Level":10}}],
              "Bonuses":{"Global":[{"StatGroup":"GlobalPercentXpGained","Value":0.1}]}
            }}}]}}
          """u8.ToArray());
        var gear = new GearUpgrades(data, new ToolbeltUpgrades(data));
        var w = new WorldSnapshot
        {
            Worn = WorldSnapshot.Empty<WornSlot>().Add("Test:Right", new("Test:Old", 1, false)).Add("Test:Left", new("Test:Old", 0, true)),
            Xp = WorldSnapshot.Empty<Flow>().Add(Wood, new(ExperienceTable.XpForLevel(10))),
        };
        Assert.Empty(gear.Available(w, Wood));
        w = w with { Pets = w.Pets.Add("Test:Pet") };
        Assert.Empty(gear.Available(w with { Xp = w.Xp.Clear() }, Wood));
        var u = Assert.Single(gear.Available(w, Wood));
        Assert.Null(Upgrades.DetourHours(w, u, new Dictionary<string, double?>(), CurrencyHours.Free));
        Assert.Equal(0.5, Upgrades.DetourHours(w, u, new Dictionary<string, double?> { ["Test:Sickle"] = 0.5 }, CurrencyHours.Free));
        var after = Upgrades.Buy(w, u);
        Assert.Equal(1, after.Bank["Test:Old"].Value);
        Assert.Equal(new WornSlot("Test:Sickle", 1, false), after.Worn["Test:Right"]);
        Assert.True(after.Worn["Test:Left"].IsOccupied);
        Assert.Empty(gear.Available(after, Wood));
        Assert.NotEqual(WorldPlanRates.Shape(w), WorldPlanRates.Shape(after));
        Assert.Empty(w.Bank);
    }

    [GameDataFact]
    public void Three_skilling_outfit_pieces_on_one_belt_activate_the_set_once()
    {
        var data = TestEnv.Data;
        var gear = new GearUpgrades(data, new ToolbeltUpgrades(data));
        var w = new WorldSnapshot();
        var u = gear.Available(w, Wood).First(x => x.Id.StartsWith("gear:MelvorBase:EliteWoodcuttingGear:", StringComparison.Ordinal));
        Assert.Equal(3, u.Items.Count);
        w = w with { Bank = w.Bank.AddRange(u.Items.Select(kv => KeyValuePair.Create(kv.Key, new Flow(1)))) };
        Assert.Equal(0, Upgrades.DetourHours(w, u, new Dictionary<string, double?>(), CurrencyHours.Free));
        var after = Upgrades.Buy(w, u);
        Assert.All(u.Items.Keys, id => Assert.Equal(0, after.Bank[id].Value));
        var belt = after.Toolbelts[Wood];
        Assert.Equal(3, belt.Count);
        Assert.Single(after.Modifiers(data).Entries, e => e.Name == "InstantCutChance" && e.Source.Kind.EndsWith("toolbelt set", StringComparison.Ordinal));
        var partial = after with { Toolbelts = after.Toolbelts.SetItem(Wood, belt.Remove(belt.Keys.First())) };
        Assert.DoesNotContain(partial.Modifiers(data).Entries, e => e.Source.Kind.EndsWith("toolbelt set", StringComparison.Ordinal));
        Assert.DoesNotContain(gear.Available(after, Wood), g => g.Id == u.Id);
    }

    [GameDataFact]
    public void Astrology_charges_studies_once_and_checks_levels_and_major_points()
    {
        var data = TestEnv.Data;
        var src = new AstrologyUpgrades(data);
        var w = new WorldSnapshot();
        Assert.Empty(src.Available(w, Wood)); // Deedree needs Woodcutting 8 or Farming 6
        w = w with { Xp = w.Xp.Add(Wood, new Flow(ExperienceTable.XpForLevel(8))) };
        var first = src.Available(w, Wood);
        Assert.DoesNotContain(first, u => u.Id.EndsWith("A2", StringComparison.Ordinal) || u.Id.Contains("Major", StringComparison.Ordinal));
        var u = Assert.Single(first, x => x.Id == "astrology:" + Node);
        Assert.Equal(12 * 3 / 3600.0, u.WorkHours, 9);
        var after = Upgrades.Buy(w, u);
        Assert.Equal(12, after.Astrology[Con].Knowledge);
        Assert.Equal(48, after.Xp[Astrology.Entity].Value);
        Assert.Equal([Node], after.Astrology[Con].Minor);
        Assert.DoesNotContain(src.Available(after, Wood), x => x.Id == u.Id);
        Assert.NotEqual(WorldPlanRates.Shape(w), WorldPlanRates.Shape(after));
        var tree = data.Get("WoodcuttingRecipe", "MelvorBase:NormalTree")!;
        Assert.True(Woodcutting.Calculate(tree, after.Modifiers(data), 8).XpPerHour > Woodcutting.Calculate(tree, w.Modifiers(data), 8).XpPerHour);
        var banked = w with { Astrology = w.Astrology.Add(Con, new([], [], 65896)) };
        var restricted = new AstrologyUpgrades(data, new HashSet<string> { "other" });
        Assert.DoesNotContain(restricted.Available(w, Wood), x => x.Id == u.Id);
        Assert.Contains(restricted.Available(banked, Wood), x => x.Id == u.Id && x.WorkHours == 0);
        Assert.Contains(new AstrologyUpgrades(data, new HashSet<string> { Con }).Available(w, Wood), x => x.Id == u.Id);
        var free = src.Available(banked, Wood);
        Assert.All(free, x => Assert.Equal(0, x.WorkHours));
        Assert.DoesNotContain(free, x => x.Id.Contains("Major", StringComparison.Ordinal));
        var four = banked with { Astrology = banked.Astrology.SetItem(Con, new([Node, "MelvorBase:DeedreeA2", "MelvorBase:DeedreeA3", "MelvorBase:DeedreeB1"], [], 65896)) };
        var major = src.Available(four, Wood).First(x => x.Id.Contains("Major", StringComparison.Ordinal));
        Assert.DoesNotContain(src.Available(Upgrades.Buy(four, major), Wood), x => x.Id.Contains("Major", StringComparison.Ordinal));
    }

    private sealed class WoodRates : IWorldRates
    {
        public string? SkillEntity(string key) => key == "wood" ? Wood : null;
        public string? SkillKey(string entity) => entity == Wood ? "wood" : null;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
            [new("Test:Tree", "Tree", true, 1, w.Guild[Wood].RankMin == "Test:Next" ? 200 : 100, 10,
                new Dictionary<string, double> { ["Test:Log"] = 10 }, None)];
    }

    [Fact]
    public void Rank_is_earned_on_the_remaining_work_only_and_unknown_conditions_stay_unknown()
    {
        using var data = new GameData();
        data.AddPackage("""
          {"Namespace":"Test","EntityConfig":{"MelvorBase:Woodcutting":{
            "MasteryGuildTasks":[{"Id":"Test:Cut"},{"Id":"Test:Unknown"}],
            "MasteryGuildRanks":[{"Id":"Test:First"},{"Id":"Test:Next"},{"Id":"Test:Last"}]}},
           "Objects":{"MasteryGuildCategory":[{"Id":"Test","BasePoints":1}],
            "MasteryGuildRank":[{"Id":"First","PointPercentRequired":0},{"Id":"Next","PointPercentRequired":0.5},{"Id":"Last","PointPercentRequired":1}],
            "MasteryGuildTask":[
              {"Id":"Cut","Category":"Test:Test","Goal":{"Type":"MelvorBase:WoodcuttingCutTree","Data":{"Recipe":"Test:Tree","MaxProgress":20}}},
              {"Id":"Unknown","Category":"Test:Test","ConditionGoal":{"Type":"Test:Opaque","Data":{}}}]}}
          """u8.ToArray());
        var rates = new WoodRates();
        var guild = new GuildUpgrades(data, rates, new Dictionary<string, double?>());
        var w = new WorldSnapshot
        {
            GuildTasks = WorldSnapshot.Empty<SavedMasteryTask>().Add("Test:Cut", new SavedMasteryTask(15, false, false)),
            Guild = WorldSnapshot.Empty<GuildRank>().Add(Wood, new GuildRank(new Interval(0, 1), "Test:First", "Test:Next", 0, 1, 2)),
        };
        var u = Assert.Single(guild.Available(w, Wood));
        var restricted = new GuildUpgrades(data, rates, new Dictionary<string, double?>(), trainingRows: new HashSet<string> { "other" });
        Assert.Empty(restricted.Available(w, Wood));
        var allowed = new GuildUpgrades(data, rates, new Dictionary<string, double?>(), trainingRows: new HashSet<string> { "Test:Tree" });
        Assert.Equal(u.Id, Assert.Single(allowed.Available(w, Wood)).Id);
        Assert.Equal(0.5, u.WorkHours);
        Assert.Contains("Tree ×5", u.Name);
        var after = Upgrades.Buy(w, u);
        Assert.Equal("Test:Next", after.Guild[Wood].RankMin);
        Assert.Equal("Test:Last", after.Guild[Wood].RankMax);
        Assert.Equal(new Interval(1, 2), after.Guild[Wood].Points);
        Assert.Equal(5, after.Bank["Test:Log"].Value);
        Assert.Equal(50, after.Xp[Wood].Value);
        Assert.True(after.GuildTasks["Test:Cut"].GoalComplete);
        Assert.Empty(guild.Available(after, Wood));
        Assert.NotEqual(WorldPlanRates.Shape(w), WorldPlanRates.Shape(after));
        var goal = new WorldGoal.Xp(Wood, 1000);
        var result = HorizonSearch.Solve(w, rates, guild, "wood", goal, new FastestPolicy());
        Assert.Equal(5.25, result.Best.Hours, 8);
        Assert.Contains(result.Choices, choice => choice.What.StartsWith("earn", StringComparison.Ordinal));
        var part = HorizonSearch.Evaluate(w, rates, guild, "wood", goal, new FastestPolicy(), result.Steps, new LoopOptions { HorizonHours = 0.25 });
        Assert.Equal("Test:First", part.Run.End.Guild[Wood].RankMin);
        Assert.Empty(part.Run.End.Xp);
        var shortGoal = HorizonSearch.Evaluate(w, rates, guild, "wood", new WorldGoal.Xp(Wood, 40), new FastestPolicy(), result.Steps);
        Assert.True(shortGoal.Run.Reached);
        Assert.Equal(0.5, shortGoal.Run.Hours);
    }

    [GameDataFact]
    public void Slayer_level_detours_skip_currency_only_gear_and_keep_damage_bonuses()
    {
        var tools = new ToolbeltUpgrades(TestEnv.Data);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>()
                .Add(TrainingObjective.Slayer, new Flow(ExperienceTable.XpForLevel(82)))
                .Add(TrainingObjective.Hitpoints, new Flow(ExperienceTable.XpForLevel(60))),
        };
        var any = new GearUpgrades(TestEnv.Data, tools).Available(world, TrainingObjective.Slayer);
        var levels = new GearUpgrades(TestEnv.Data, tools, forLevels: true).Available(world, TrainingObjective.Slayer);
        Assert.Contains(any, u => u.Items.ContainsKey("MelvorBase:GoldRubyRing"));
        Assert.DoesNotContain(levels, u => u.Items.ContainsKey("MelvorBase:GoldRubyRing"));
        Assert.Contains(levels, u => u.Items.ContainsKey("MelvorBase:BeastslayerGloves"));
    }

    [Fact]
    public void Replacing_a_lantern_does_not_duplicate_charges_already_counted_in_stock()
    {
        using var data = new GameData();
        data.AddPackage("""
          {"Namespace":"Test","Objects":{
            "EquipmentSlot":[{"Id":"Offhand"}],
            "Item":[{"Id":"Lantern","Capabilities":{"MelvorBase:Equipment":{
              "Type":"Test:Offhand","CanEquipQuantity":true,"ConsumesOn":[{"Type":"MelvorBase:CharacterDefended"}]
            }}},{"Id":"Sickle","Capabilities":{"MelvorBase:Equipment":{
              "Type":"Test:Offhand","Bonuses":{"Global":[{"StatGroup":"GlobalPercentXpGained","Value":0.1}]}
            }}}]}}
          """u8.ToArray());
        var world = new WorldSnapshot
        {
            Worn = WorldSnapshot.Empty<WornSlot>().Add("Test:Offhand", new("Test:Lantern", 17, false)),
            Bank = WorldSnapshot.Empty<Flow>().Add("Test:Lantern", new(24)),
        };
        var pooled = new GearUpgrades(data, new ToolbeltUpgrades(data), wornCounted: true);
        var separate = new GearUpgrades(data, new ToolbeltUpgrades(data));
        var after = Upgrades.Buy(world, Assert.Single(pooled.Available(world, Wood)));
        Assert.Equal(24, after.Stock("Test:Lantern"));
        Assert.Equal("Test:Sickle", after.Worn["Test:Offhand"].Item);
        Assert.Equal(41, Upgrades.Buy(world, Assert.Single(separate.Available(world, Wood))).Stock("Test:Lantern"));
    }
}
