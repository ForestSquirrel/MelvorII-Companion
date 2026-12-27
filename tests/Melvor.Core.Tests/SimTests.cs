// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

/// <summary>The per-tick simulators agree with the calculators' expected values over long runs.</summary>
public class SimTests
{
    private static readonly ModifierSet NoMods = new();

    [GameDataFact]
    public void Thieving_sim_matches_the_calculator()
    {
        var recipe = TestEnv.Data.Get("ThievingRecipe", "MelvorBase:Herbalist")!;
        double xp = ExperienceTable.XpForLevel(99);
        var calc = Thieving.Calculate(TestEnv.Data, recipe, NoMods, 99);
        // Plenty of strong food so nobody dies; the damage per hour can then be compared too.
        var survival = SurvivalInfo.For(NoMods, Thieving.Entity, 99, "MelvorBase:Shark");
        var food = new SimFood("MelvorBase:Shark", long.MaxValue / 4, 10_000, 1, 0);
        var r = new ThievingSim(recipe, (_, _) => calc.Stats!, xp, survival, food, [], id => id, new SimStop(StopKind.Hours, 2000), seed: 7).Run();
        Assert.InRange(r.XpGained / r.Hours, calc.XpPerHour * 0.98, calc.XpPerHour * 1.02);
        Assert.InRange(r.Gained["MelvorBase:GoldPieces"] / r.Hours, calc.CurrencyPerHour * 0.97, calc.CurrencyPerHour * 1.03);
        Assert.InRange(r.Counters["Damage taken"] / r.Hours, calc.DamagePerHour * 0.95, calc.DamagePerHour * 1.05);
        // Interval snaps to 60 ticks per second: attempts per hour as the calculator says (intervals are whole ticks here).
        Assert.InRange(r.Counters["Attempts"] / r.Hours, calc.AttemptsPerHour * 0.98, calc.AttemptsPerHour * 1.02);
    }

    [GameDataFact]
    public void Hunting_sim_matches_the_calculator()
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        var animal = TestEnv.Data.Get("HuntingAnimal", "MelvorBase:WildChicken")!;
        var journal = new Dictionary<string, (bool, double)> { [animal.Id] = (true, MoreProgressReader.JournalXpFor(25)) };
        var setup = new HuntingSetup(new Dictionary<string, string> { ["MelvorBase:Snare"] = "MelvorBase:DragonruneSnare" }, false, false);
        var calc = Hunting.Calculate(TestEnv.Data, animal, NoMods, 99, null, journal, null, setup);
        // Journal 25 is past the last bonus tier, so the stats stay fixed during the run.
        var r = new HuntingSim((_, _, _, _) => calc.Stats!, ExperienceTable.XpForLevel(99), MoreProgressReader.JournalXpFor(25), long.MaxValue / 4, 0,
            id => id, _ => ("x", []), new SimStop(StopKind.Hours, 3000), seed: 11).Run();
        Assert.InRange(r.Counters["Catches"] / r.Hours, calc.CatchesPerHour * 0.98, calc.CatchesPerHour * 1.02);
        Assert.InRange(r.XpGained / r.Hours, calc.XpPerHour * 0.97, calc.XpPerHour * 1.03);
        foreach (var item in new[] { "MelvorBase:Bone", "MelvorBase:Feathers" })
        {
            double expected = calc.Items.Where(i => i.ItemId == item).Sum(i => i.PerHour);
            Assert.InRange(r.Gained[item] / r.Hours, expected * 0.96, expected * 1.04);
        }
    }

    [GameDataFact]
    public void Aurora_rolls_every_minute_and_lasts_its_charges()
    {
        var recipe = TestEnv.Data.Get("ThievingRecipe", "MelvorBase:Herbalist")!;
        var calc = Thieving.Calculate(TestEnv.Data, recipe, NoMods, 99);
        var fast = calc.Stats! with { XpPerCompletion = calc.Stats!.XpPerCompletion * 2 };
        var survival = SurvivalInfo.For(NoMods, Thieving.Entity, 99, "MelvorBase:Shark");
        var food = new SimFood("MelvorBase:Shark", long.MaxValue / 4, 10_000, 1, 0);
        // Chance 1, 10 charges: starts at minute 1, its 10th charge goes at minute 11, the next one starts at minute 12…
        var r = new ThievingSim(recipe, (_, au) => au ? fast : calc.Stats!, ExperienceTable.XpForLevel(99), survival, food, [], id => id,
            new SimStop(StopKind.Hours, 11.0 / 60 * 30), seed: 1).WithAurora(new SimAurora("A", "Aurora", 1, 10)).Run();
        Assert.Equal(30, r.Counters["Auroras"]);
        // 10 of every 11 minutes at double XP.
        Assert.InRange(r.XpGained / r.Hours, calc.XpPerHour * (1 + 10.0 / 11) * 0.95, calc.XpPerHour * (1 + 10.0 / 11) * 1.05);
    }

    private static ModifierSet KoMajor2()
    {
        var m = new ModifierSet();
        m.Add(new ModifierSource("Astrology", "KoMajor2"), TestEnv.Data.Get("AstrologyNode", "MelvorBase:KoMajor2")!.Json.GetProperty("Bonuses"));
        return m;
    }

    [GameDataFact]
    public void Same_area_pickpocketing_adds_the_other_npcs_loot()
    {
        var data = TestEnv.Data;
        var herbalist = data.Get("ThievingRecipe", "MelvorBase:Herbalist")!;
        var farmer = data.Get("ThievingRecipe", "MelvorBase:Farmer")!;
        var mods = KoMajor2();
        var with = Thieving.Calculate(data, herbalist, mods, 99);
        var without = Thieving.Calculate(data, herbalist, NoMods, 99);
        var f = Thieving.Calculate(data, farmer, mods, 99, sameArea: false);
        Assert.Equal(0.1, with.Stats!.SameAreaChance, 9);
        Assert.Equal(["MelvorBase:Farmer"], with.Stats.SameArea!.Select(t => t.Recipe.Id));
        // Only NPCs (not the market's stall or chest), and extra loot = successes × 10 % × Farmer's success × its loot per success.
        double rolls = without.AttemptsPerHour * without.SuccessChance * 0.1 * f.SuccessChance;
        double fSuccesses = f.AttemptsPerHour * f.SuccessChance;
        Assert.Equal(without.CurrencyPerHour + rolls * f.CurrencyPerHour / fSuccesses, with.CurrencyPerHour, 6);
        Assert.Contains(with.Items, i => i.When == "same area");
        // Fail-safe: the extra rolls never add damage or change XP.
        Assert.Equal(without.DamagePerHour, with.DamagePerHour, 9);
        Assert.Equal(without.XpPerHour, with.XpPerHour, 9);
        // Below the level of the other NPC there's nothing to steal from.
        Assert.Empty(Thieving.SameAreaRecipes(data, herbalist, 1));
    }

    [GameDataFact]
    public void Thieving_sim_matches_the_calculator_with_same_area_pickpocketing()
    {
        var recipe = TestEnv.Data.Get("ThievingRecipe", "MelvorBase:Herbalist")!;
        var mods = KoMajor2();
        var calc = Thieving.Calculate(TestEnv.Data, recipe, mods, 99);
        var survival = SurvivalInfo.For(mods, Thieving.Entity, 99, "MelvorBase:Shark");
        var food = new SimFood("MelvorBase:Shark", long.MaxValue / 4, 10_000, 1, 0);
        var r = new ThievingSim(recipe, (_, _) => calc.Stats!, ExperienceTable.XpForLevel(99), survival, food, [], id => id,
            new SimStop(StopKind.Hours, 2000), seed: 11).Run();
        Assert.InRange(r.Gained["MelvorBase:GoldPieces"] / r.Hours, calc.CurrencyPerHour * 0.97, calc.CurrencyPerHour * 1.03);
        Assert.InRange(r.Counters["Same-area pickpockets"] / r.Counters["Successes"], 0.095, 0.105);
        // Failed same-area rolls deal no damage: damage per hour is the main attempts' only.
        Assert.InRange(r.Counters["Damage taken"] / r.Hours, calc.DamagePerHour * 0.95, calc.DamagePerHour * 1.05);
        foreach (var item in calc.Items.Where(i => i.When == "same area" && i.PerHour > 5).Select(i => i.ItemId).Distinct())
        {
            double expected = calc.Items.Where(i => i.ItemId == item && i.When != "on completion").Sum(i => i.PerHour);
            Assert.InRange(r.Gained.GetValueOrDefault(item) / r.Hours, expected * 0.95, expected * 1.05);
        }
    }

    [GameDataFact]
    public void A_skill_sim_uses_level_99_stats_while_chasing_a_higher_xp_target()
    {
        var recipe = TestEnv.Data.Get("ThievingRecipe", "MelvorBase:Herbalist")!;
        var calc = Thieving.Calculate(TestEnv.Data, recipe, NoMods, 99);
        var survival = SurvivalInfo.For(NoMods, Thieving.Entity, 99, "MelvorBase:Shark");
        var food = new SimFood("MelvorBase:Shark", long.MaxValue / 4, 10_000, 1, 0);
        foreach (int target in new[] { 100, 120 })
        {
            var seen = new List<int>();
            double xp = ExperienceTable.XpForLevel(target) - 100;
            var result = new ThievingSim(recipe, (level, _) =>
            {
                seen.Add(level);
                return calc.Stats!;
            }, xp, survival, food, [], id => id, new SimStop(StopKind.Level, target), seed: 7).Run();
            Assert.NotEmpty(seen);
            Assert.All(seen, level => Assert.Equal(99, level));
            Assert.False(result.HitCap);
            Assert.True(result.XpGained >= 100);
            Assert.Equal(target - 1, result.StartLevel);
            Assert.Equal(target, result.EndLevel);
            Assert.Equal($"Reached virtual level {target}", result.StopReason);
        }
    }

    [Fact]
    public void A_level_stop_must_be_reachable_and_still_ahead()
    {
        SimStop.CheckLevel(119, 120);
        foreach (double goal in new[] { 0, 99, 110, 110.5, 121, double.NaN, double.PositiveInfinity })
            Assert.Throws<InvalidOperationException>(() => SimStop.CheckLevel(110, goal));
    }
}
