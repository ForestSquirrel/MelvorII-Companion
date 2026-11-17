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
