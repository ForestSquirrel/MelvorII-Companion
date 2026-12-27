// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>A Slayer master's task mix: one kill of each enemy in turn, each fought in its own area.</summary>
public class SlayerMixTests
{
    private static RunSummary Run(double kph, double xp, double food, IReadOnlyDictionary<string, double>? drops = null, double deaths = 0) =>
        new(kph, 0, xp, new Dictionary<string, double> { ["MelvorBase:Slayer"] = xp }, 0, food, deaths, 0,
            new Dictionary<string, double>(), drops ?? new Dictionary<string, double>(), new Dictionary<string, double>(), 1, null);

    [Fact]
    public void Mix_weights_every_enemy_by_equal_kills_not_equal_time()
    {
        // 100 kills/h and 25 kills/h: one of each takes 0.01 + 0.04 h, so 2 kills per 0.05 h = 40 kills/h (not the 62.5 mean).
        var merged = CombatFight.MergeMix([
            Run(100, 1000, 10, new Dictionary<string, double> { ["MelvorBase:GoldPieces"] = 500 }),
            Run(25, 2000, 50),
        ]);
        Assert.Equal(40, merged.KillsPerHour, 6);
        // Per kill: 10 + 80 XP over 0.05 h; food 0.1 + 2 over 0.05 h; gold 5 over 0.05 h.
        Assert.Equal(1800, merged.XpBySkill["MelvorBase:Slayer"], 6);
        Assert.Equal(1800, merged.XpPerHour, 6);
        Assert.Equal(42, merged.FoodPerHour, 6);
        Assert.Equal(100, merged.DropsPerHour["MelvorBase:GoldPieces"], 6);
        Assert.Equal(2, merged.Hours, 6);
    }

    [Fact]
    public void Mix_stalls_when_one_enemy_never_dies()
    {
        var merged = CombatFight.MergeMix([Run(100, 1000, 10), Run(0, 0, 0) with { CantAttack = "out of runes" }]);
        Assert.Equal(0, merged.KillsPerHour);
        Assert.Equal("out of runes", merged.CantAttack);
    }

    [GameDataFact]
    public void Mix_search_fights_each_enemy_in_its_own_area()
    {
        // Sand Scorpion in Desert Plains (its passive applies Desert Heat, which the Desert Hat avoids) mixed with a Golbin in
        // Golbin Forest: the hat must still count, and each part runs in its own area.
        var data = TestEnv.Data;
        var desert = data.Get("CombatArea", "MelvorBase:DesertPlains")!;
        var forest = data.Get("CombatArea", "MelvorBase:GolbinForest")!;
        var scorpion = data.Get("Enemy", "MelvorBase:SandScorpion")!;
        var golbin = data.Get("Enemy", "MelvorBase:Golbin")!;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var input = new OptimizerInput(data, levels, new ModifierSet(), golbin, forest,
            [new OptimizerSlot(CombatOptimizer.ToolbeltPrefix + "MelvorBase:CombatUtility1", "MelvorBase:CombatUtility", ["MelvorBase:DesertHat"])],
            new Dictionary<string, string?> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, new Dictionary<string, string>(),
            "MelvorBase:Slash", null, null, [])
        {
            Mix = [new MixFight(golbin, forest), new MixFight(scorpion, desert)],
            Objective = new TrainingObjective([TrainingObjective.Slayer]),
            SlayerTargets = new Dictionary<string, IReadOnlyList<string>> { [golbin.Id] = ["MelvorBase:Kuren"], [scorpion.Id] = ["MelvorBase:Feriken"] },
            FinalKills = 300, FinalTop = 3,
        };
        var best = CombatOptimizer.Find(input).Best;
        Assert.NotEmpty(best);
        var c = best[0];
        Assert.Equal("MelvorBase:DesertHat", c.Toolbelt.GetValueOrDefault("MelvorBase:CombatUtility1"));
        Assert.NotNull(c.Parts);
        Assert.Equal(2, c.Parts!.Count);
        Assert.Same(desert, c.Parts.Single(p => p.Enemy == scorpion).Area);
        Assert.Same(forest, c.Parts.Single(p => p.Enemy == golbin).Area);
        // The merged rate is the equal-kills mix of the parts, and on task: Slayer XP from both.
        double time = c.Parts.Sum(p => 1 / p.Run.KillsPerHour);
        Assert.Equal(2 / time, c.Run.KillsPerHour, 6);
        Assert.True(c.Run.XpBySkill.GetValueOrDefault(TrainingObjective.Slayer) > 0);
    }
}
