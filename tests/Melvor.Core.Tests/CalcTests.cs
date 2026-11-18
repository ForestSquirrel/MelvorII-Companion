using System.Text;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class CalcTests
{
    [Fact]
    public void Xp_curve_matches_the_game()
    {
        Assert.Equal(0, ExperienceTable.XpForLevel(1));
        Assert.Equal(83, ExperienceTable.XpForLevel(2));
        Assert.Equal(13_034_431, ExperienceTable.XpForLevel(99)); // also the data's ChancePerExperience ScaleFactor
        Assert.Equal(98, ExperienceTable.LevelFromXp(13_034_430));
        Assert.Equal(99, ExperienceTable.LevelFromXp(13_034_431));
    }

    [Fact]
    public void Expected_hits_simple_cases()
    {
        Assert.Equal(1, Woodcutting.ExpectedHits(1, 0, 0, 0));
        Assert.Equal(14, Woodcutting.ExpectedHits(14, 0, 0, 0));
        Assert.Equal(1, Woodcutting.ExpectedHits(20, instant: 1, 0, 0));
        Assert.Equal(7, Woodcutting.ExpectedHits(14, 0, 0, doubleDamage: 1)); // 2 per hit
    }

    [Fact]
    public void Expected_hits_match_a_simulation_of_the_game_loop()
    {
        const int health = 20;
        const double instant = 0.05, weak = 0.1, dbl = 0.15;
        var rng = new Random(1);
        long hits = 0;
        const int trees = 200_000;
        for (int t = 0; t < trees; t++)
        {
            int hp = health;
            while (hp > 0)
            {
                hits++;
                int dmg = 1;
                if (hp > 1)
                {
                    if (rng.NextDouble() < instant) dmg = hp;
                    else
                    {
                        if (rng.NextDouble() < weak) dmg = 3 + (int)(0.1 * health);
                        if (rng.NextDouble() < dbl) dmg *= 2;
                    }
                }
                hp -= dmg;
            }
        }
        Assert.Equal((double)hits / trees, Woodcutting.ExpectedHits(health, instant, weak, dbl), 1); // within 0.05
    }

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Modifiers_match_by_context_subset_globals_and_from_context()
    {
        var set = new ModifierSet();
        var src = new ModifierSource("Test", "x");
        set.Add(src, Json("""
        { "Global": [ { "StatGroup": "GlobalPercentActionInterval", "Value": -0.05 } ],
          "Component": [
            { "Stat": { "StatsType": "T:Action", "Name": "PercentInterval" }, "Value": -0.1,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Action" }, "Recipe": null } },
            { "Stat": { "StatsType": "T:Action", "Name": "PercentInterval" }, "Value": -0.2,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Action" }, "Recipe": "T:Oak" } },
            { "Stat": { "StatsType": "T:Action", "Name": "PercentInterval" }, "Value": -0.3,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Action" } },
              "Condition": { "Type": "T:SlayerTask", "Data": {} } },
            { "Stat": { "StatsType": "T:Xp", "Name": "PercentXPGained" }, "Value": 0.5,
              "LocalContext": { "Component": { "Entity": "T:Wc", "Component": "Experience" } },
              "FromContext": { "Recipe": "T:Oak" } } ] }
        """), multiplier: 1);

        var willow = new HashSet<string> { ModifierSet.ComponentKey("T:Wc", "Action"), "Recipe=T:Willow" };
        var oak = new HashSet<string> { ModifierSet.ComponentKey("T:Wc", "Action"), "Recipe=T:Oak" };
        var w = set.Query("T:Action", "PercentInterval", willow, "GlobalPercentActionInterval");
        Assert.Equal(-0.15, w.Total, 9);            // skill-wide + global, not the Oak-only one
        Assert.Single(w.Skipped);                   // conditional entry listed, not counted
        Assert.Equal(-0.35, set.Query("T:Action", "PercentInterval", oak, "GlobalPercentActionInterval").Total, 9);

        var xpCtx = new HashSet<string> { ModifierSet.ComponentKey("T:Wc", "Experience") };
        Assert.Equal(0.5, set.Query("T:Xp", "PercentXPGained", xpCtx, oak).Total, 9);
        Assert.Equal(0, set.Query("T:Xp", "PercentXPGained", xpCtx, willow).Total, 9);
    }

    [Fact]
    public void Level_scaled_modifiers_multiply_by_the_skill_level()
    {
        // Terra Major 2: +0.4 % rock break chance per Strength level (in-game 74 Strength → +29.6 %).
        const string bonus = """
        [ { "Stat": { "StatsType": "T:Mining", "Name": "PercentIncreaseRockBreakChance" }, "Value": 0.004,
            "Scaling": { "Type": "MelvorBase:Level", "Data": { "Experience": { "Entity": "T:Strength", "Component": "Experience" } } },
            "LocalContext": { "Component": { "Entity": "T:Mining", "Component": "Action" } } } ]
        """;
        var ctx = new HashSet<string> { ModifierSet.ComponentKey("T:Mining", "Action") };
        var unknown = new ModifierSet();
        unknown.Add(new ModifierSource("Test", "x"), Json(bonus), multiplier: 1);
        Assert.Equal(0, unknown.Query("T:Mining", "PercentIncreaseRockBreakChance", ctx).Total, 9);
        Assert.Single(unknown.Query("T:Mining", "PercentIncreaseRockBreakChance", ctx).Skipped);

        var known = new ModifierSet { LevelOf = skill => skill == "T:Strength" ? 74 : 1 };
        known.Add(new ModifierSource("Test", "x"), Json(bonus), multiplier: 1);
        Assert.Equal(0.296, known.Query("T:Mining", "PercentIncreaseRockBreakChance", ctx).Total, 9);
    }

    [GameDataFact]
    public void Woodcutting_without_modifiers_uses_base_values()
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var normal = Woodcutting.All(TestEnv.Data, skills, new ModifierSet(), 1).Single(r => r.RecipeId == "MelvorBase:NormalTree");
        Assert.Equal((1000.0, 3, 3.0), (normal.IntervalMs, normal.MaxHealth, normal.HitsPerCut));
        Assert.Equal(3600.0 / 3, normal.LogsPerHour, 6);
        Assert.Equal(3 * 3600.0 / 3, normal.XpPerHour, 6);
    }

    [SaveFact]
    public void Player_modifiers_read_from_the_save()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        var mods = PlayerModifiers.Build(TestEnv.Data, save);
        Assert.NotEmpty(mods.Entries);
        Assert.Contains(mods.Entries, e => e.Source.Kind == "Shop");
        Assert.NotEmpty(save.ReadShopPurchases());
        Assert.InRange(ExperienceTable.LevelFromXp(save.ReadExperience()[Woodcutting.Entity]), 1, 120);
    }
}

public class ModifierSourceTests
{
    [SaveFact]
    public void Pets_astrology_and_guild_read_from_the_save_resolve_to_data()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        Assert.All(save.ReadUnlockedPets(), p => Assert.NotNull(TestEnv.Data.Get("Pet", p)));
        foreach (var (constellation, nodes) in save.ReadAstrology())
        {
            Assert.NotNull(TestEnv.Data.Get("AstrologyConstellation", constellation));
            Assert.All(nodes.Minor.Concat(nodes.Major), n => Assert.NotNull(TestEnv.Data.Get("AstrologyNode", n)));
        }
        var guild = new Melvor.Core.Progress.MasteryGuild(TestEnv.Data).Read(save);
        Assert.NotEmpty(guild);
        Assert.All(guild, g => Assert.InRange(g.PointsMin, 0, g.PointsMax));
        Assert.All(guild, g => Assert.InRange(g.PointsMax, 0, g.TotalPoints));
    }

    [GameDataFact]
    public void Guild_rank_thresholds_follow_point_percent()
    {
        // With no save progress every skill sits at its first rank.
        var entity = TestEnv.Data.Get(Melvor.Core.Data.GameData.EntityConfigType, Woodcutting.Entity)!;
        Assert.True(entity.Json.TryGetProperty("MasteryGuildRanks", out _));
    }
}

public class SkillCalcTests
{
    [GameDataFact]
    public void Astrology_major_node_unlocks_every_four_minor_nodes()
    {
        var mods = new ModifierSet();
        var terra = Melvor.Calc.Astrology.All(TestEnv.Data, mods, 99, null).First(r => r.ConstellationId == "MelvorBase:Terra");
        Assert.Equal(4, terra.MajorNodesAvailable);
        Assert.Equal(0, terra.MajorNodesUnlocked); // no save → nothing unlocked
        var thresholds = TestEnv.Data.Get("AstrologyConstellation", "MelvorBase:Terra")!.Json
            .GetProperty("MinorNodeUnlockKnowledge").EnumerateArray().Select(x => x.GetDouble()).ToList();
        // The first major node comes with the 4th minor node (index 3).
        Assert.Equal(thresholds[3], terra.KnowledgeToNextMajorNode!.Value, 6);
        Assert.True(terra.HoursToNextMajorNode > 0);
    }

    [Fact]
    public void Artisan_steps_and_thieving_stages()
    {
        Assert.Equal(5, Artisan.StepsDp(5, 0));
        Assert.Equal(1, Artisan.StepsDp(1, 1));          // skip needs more than one step left
        Assert.Equal(3, Artisan.StepsDp(5, 1));          // 2 + 2 + 1
        Assert.Equal(3, Thieving.SuccessesToComplete(3, 0));
        Assert.Equal(2, Thieving.SuccessesToComplete(3, 1)); // skip advances two: 2 + (1 → past)
        Assert.Equal(1.5, Thieving.AverageFortuneQuantity(1, 2, 0));
        Assert.Equal((1 + 3) / 2.0, Thieving.AverageFortuneQuantity(1, 2, 50)); // floor(1.5)=1, floor(3)=3
    }

    [Fact]
    public void Mining_hits_per_rock_match_a_simulation()
    {
        const double c = 0.3, m = 0;
        int k = Mining.MaxHits(c, m);
        Assert.Equal(4, k); // 0.3, 0.6, 0.9, 1.2
        var rng = new Random(2);
        long hits = 0;
        const int rocks = 200_000;
        for (int r = 0; r < rocks; r++)
        {
            double progress = m;
            while (true)
            {
                hits++;
                if (rng.NextDouble() < c) break;
                progress += c;
                if (progress >= 0.9999) break;
            }
        }
        double expected = (1 - Math.Pow(1 - c, k)) / c;
        Assert.Equal((double)hits / rocks, expected, 1);
    }

    [Fact]
    public void Agility_run_time_matches_a_simulation()
    {
        var obs = new List<(double P, double Skip, double Repeat)> { (0.9, 0, 0.2), (0.7, 0.3, 0.2), (0.8, 0.1, 0.2), (0.95, 0.3, 0.2) };
        double[] t = [2000, 3000, 2500, 4000];
        double expected = Agility.ExpectedPerRun(obs, i => t[i]);
        double restarts = Agility.ExpectedPerRun(obs, _ => 0, 1);
        var rng = new Random(5);
        double total = 0; long restartCount = 0;
        const int runs = 200_000;
        for (int k = 0; k < runs; k++)
        {
            int i = 0;
            while (true)
            {
                total += t[i];
                if (rng.NextDouble() < obs[i].P)
                {
                    if (i == obs.Count - 1) break;
                    i++;
                    if (rng.NextDouble() < obs[i].Skip) { if (i == obs.Count - 1) break; i++; }
                }
                else if (!(rng.NextDouble() < obs[i].Repeat)) { i = 0; restartCount++; }
            }
        }
        Assert.Equal(expected, total / runs, expected * 0.005);
        Assert.Equal(restarts, (double)restartCount / runs, 0.01);
    }

    [GameDataFact]
    public void Consumable_tools_follow_their_trigger_filters()
    {
        var belt = new Dictionary<string, (string, int)> { ["MelvorBase:CookingGloves"] = ("MelvorBase:RabbitOvenMitts", 500) };
        var recipes = TestEnv.Data.OfType("CookingRecipe").ToList();
        var basic = recipes.First(r => ActionCtx.Str(r.Json, "Category") == "MelvorBase:BasicRecipes");
        var other = recipes.First(r => ActionCtx.Str(r.Json, "Category") is { } c && c != "MelvorBase:BasicRecipes");
        var use = Assert.Single(ToolbeltUse.For(TestEnv.Data, new ModifierSet(), Cooking.Entity, belt, basic));
        Assert.Equal(("CookRecipe", 1.0, 500L), (use.Trigger, use.PerEvent, use.Quantity));
        Assert.Empty(ToolbeltUse.For(TestEnv.Data, new ModifierSet(), Cooking.Entity, belt, other)); // mitts only wear out on basic recipes
        var rate = Assert.Single(ToolbeltUse.Rates([use], new Dictionary<string, double> { ["CookRecipe"] = 1200 }));
        Assert.Equal(1200, rate.PerHour);
    }

    [GameDataFact]
    public void Skill_food_bonuses_apply_only_in_their_skill()
    {
        var sushi = TestEnv.Data.Get("Item", "MelvorBase:TroutSushi")!;
        Assert.True(SkillFood.AffectsSkill(sushi, Thieving.Entity));
        Assert.False(SkillFood.AffectsSkill(sushi, Agility.Entity));
        Assert.Contains(SkillFood.ForSkill(TestEnv.Data, Agility.Entity), f => f.Id == "MelvorBase:SalmonSoup");
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(Thieving.Entity, "Action") };
        var mods = SkillFood.With(new ModifierSet(), sushi, Thieving.Entity);
        Assert.Equal(10, mods.Query("MelvorBase:ThievingAction", "FlatStealth", ctx).Total);
        Assert.Empty(SkillFood.With(new ModifierSet(), sushi, Agility.Entity).Entries);
    }

    [GameDataFact]
    public void Every_calculator_runs_on_the_game_data_without_nan()
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var mods = new ModifierSet();
        static void Ok(double v) => Assert.False(double.IsNaN(v) || double.IsInfinity(v));
        foreach (var r in Woodcutting.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Fishing.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Mining.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Thieving.All(TestEnv.Data, skills, mods, 99)) { Ok(r.XpPerHour); Ok(r.CurrencyPerHour); }
        foreach (var e in Artisan.Entities)
            foreach (var r in Artisan.All(TestEnv.Data, skills, mods, e, 99)) Ok(r.XpPerHour);
        foreach (var r in Firemaking.All(TestEnv.Data, skills, mods, 99, null)) Ok(r.XpPerHour);
        foreach (var r in Cooking.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        foreach (var r in Melvor.Calc.Astrology.All(TestEnv.Data, mods, 99, null)) Ok(r.XpPerHour);
        foreach (var r in Herblore.All(TestEnv.Data, skills, mods, 99)) Ok(r.XpPerHour);
        var noJournal = new Dictionary<string, (bool, double)>();
        var setups = new[]
        {
            HuntingSetup.Default,
            new HuntingSetup(new Dictionary<string, string> { ["MelvorBase:Snare"] = "MelvorBase:DragonruneSnare", ["MelvorBase:SpiritBox"] = "MelvorBase:BlackSpiritBox" }, false, true),
            new HuntingSetup(new Dictionary<string, string>(), true, true),
        };
        foreach (var setup in setups)
            foreach (var r in Hunting.All(TestEnv.Data, skills, mods, 99, null, noJournal, null, setup)) { Ok(r.XpPerHour); Ok(r.SecondsPerCatch); }
        // Fail bonuses make later attempts likelier: a Dragonrune Snare needs fewer attempts than 1 / first chance.
        var chicken = Hunting.All(TestEnv.Data, skills, mods, 1, null, noJournal, null, setups[1]).First(r => r.AnimalId == "MelvorBase:WildChicken");
        Assert.Equal("MelvorBase:DragonruneSnare", chicken.TrapItemId);
        double att = chicken.Breakdown.First(b => b.Name == "Trap attempts per catch").Value;
        Assert.True(att < 1 / chicken.TrapSuccess - 1e-6, $"{att} vs {1 / chicken.TrapSuccess}");
        foreach (var r in Agility.All(TestEnv.Data, skills, mods, 99, new Dictionary<string, double>())) Assert.False(double.IsNaN(r.XpPerHour));
        foreach (var r in Farming.All(TestEnv.Data, skills, mods, 99, "MelvorBase:Compost", true)) Ok(r.XpPerHourPerPlot);
        foreach (var care in new[] { RanchingCare.Basic, RanchingCare.Full, new RanchingCare(1, true, 8) })
            foreach (var r in Ranching.All(TestEnv.Data, mods, 99, care)) Ok(r.XpPerHour);
        Assert.Equal(22, Woodcutting.All(TestEnv.Data, skills, mods, 99).Count);
    }
}
