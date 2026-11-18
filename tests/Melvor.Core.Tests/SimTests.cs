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
    public void Astrology_sim_matches_the_calculator()
    {
        var con = TestEnv.Data.Get("AstrologyConstellation", "MelvorBase:Deedree")!;
        var calc = Melvor.Calc.Astrology.Calculate(TestEnv.Data, con, NoMods, 99, null, Melvor.Calc.Astrology.GlobalEvents(TestEnv.Data));
        var r = new AstrologySim(TestEnv.Data, (_, _) => calc.Stats!, ExperienceTable.XpForLevel(99), _ => true, new SimStop(StopKind.Hours, 500), seed: 3).Run();
        Assert.InRange(r.XpGained / r.Hours, calc.XpPerHour * 0.99, calc.XpPerHour * 1.01);
        var starfall = calc.Items.First(i => i.ItemId == "MelvorBase:StarfallSightingsLog");
        Assert.InRange(r.Gained[starfall.ItemId] / r.Hours, starfall.PerHour * 0.9, starfall.PerHour * 1.1);
    }

    [GameDataFact]
    public void Aurora_rolls_every_minute_and_lasts_its_charges()
    {
        var con = TestEnv.Data.Get("AstrologyConstellation", "MelvorBase:Deedree")!;
        var calc = Melvor.Calc.Astrology.Calculate(TestEnv.Data, con, NoMods, 99, null, Melvor.Calc.Astrology.GlobalEvents(TestEnv.Data));
        var fast = calc.Stats! with { Xp = calc.Stats!.Xp * 2 };
        // Chance 1, 10 charges: starts at minute 1, its 10th charge goes at minute 11, the next one starts at minute 12…
        var r = new AstrologySim(TestEnv.Data, (_, au) => au ? fast : calc.Stats!, ExperienceTable.XpForLevel(99), _ => true,
            new SimStop(StopKind.Hours, 11.0 / 60 * 30), seed: 1).WithAurora(new SimAurora("A", "Aurora", 1, 10)).Run();
        Assert.Equal(30, r.Counters["Auroras"]);
        // 10 of every 11 minutes at double XP.
        Assert.InRange(r.XpGained / r.Hours, calc.XpPerHour * (1 + 10.0 / 11) * 0.97, calc.XpPerHour * (1 + 10.0 / 11) * 1.03);
    }
}
