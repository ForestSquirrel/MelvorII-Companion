using Melvor.Calc;
using Melvor.Core.Modifiers;

namespace Melvor.Core.Tests;

public class GuildLoadoutTests
{
    private static OptimizerInput Input(string enemyId = "MelvorBase:RedDragon")
    {
        var data = TestEnv.Data;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        return new OptimizerInput(data, levels, new ModifierSet(), data.Get("Enemy", enemyId)!, null,
            [
                new("MelvorBase:Weapon", "MelvorBase:Weapon", ["MelvorBase:IronSword", "MelvorBase:DragonSword", "MelvorBase:LaceratingSwipesClaws"]),
                new("MelvorBase:Amulet", "MelvorBase:Amulet", ["MelvorBase:WolfFangAmulet", "MelvorBase:BloodhawkAmulet"]),
                new("MelvorBase:Cape", "MelvorBase:Cape", ["MelvorBase:DireWolfCloak"]),
                new("MelvorBase:Offhand", "MelvorBase:Offhand", ["MelvorBase:MantisDefender"]),
                new(CombatOptimizer.ToolbeltPrefix + "MelvorBase:CombatUtility1", "MelvorBase:CombatUtility", ["MelvorBase:StormInABottle"]),
            ],
            new Dictionary<string, string?>(), new Dictionary<string, string>(), null, "MelvorBase:Melee", "MelvorBase:Shark", []);
    }

    private static OptimizerSearchOptions Options(OptimizerInput input) => new(input.Pinned, input.Start,
        Style: input.Style, RecordHits: true, FinalKills: 180, FinalTop: 3);

    [GameDataFact]
    public void Sharing_fights_across_Guild_goals_preserves_every_finalist_and_their_event_and_supply_rates()
    {
        var input = Input();
        var pool = PreparedOptimizerPool.Build(input);
        var fight = PreparedFight.Build(input.Data, input.Enemy, null);
        var options = Options(input);
        var ordinary = CombatOptimizer.Find(pool, fight, options);
        var shared = new CombatOptimizer.GuildSearch(pool, fight, options);
        foreach (var measure in new[] { "lifesteal", "bleed", "stuns", "autoEat", "bleed" })
        {
            var direct = CombatOptimizer.Find(pool, fight, options with { GuildMeasure = measure });
            Assert.True(direct.Best.Count > 0, measure);
            var actual = shared.For(measure);
            Equal(direct, actual);
            Assert.All(actual.Best, c =>
            {
                Assert.True(c.Run.KillsPerHour > 0 && c.Run.Guild.Rate(measure) > 0);
                if (c.Equipment["MelvorBase:Weapon"] == "MelvorBase:LaceratingSwipesClaws")
                    Assert.DoesNotContain("MelvorBase:Offhand", c.Equipment.Keys);
            });
        }
        Assert.Empty(shared.For("ward").Best);
        Assert.Throws<ArgumentOutOfRangeException>(() => shared.For("kills"));
        Equal(ordinary, CombatOptimizer.Find(pool, fight, options));

        static void Equal(OptimizerResult expected, OptimizerResult result)
        {
            Assert.Equal(expected.Best.Count, result.Best.Count);
            foreach (var (a, b) in expected.Best.Zip(result.Best))
            {
                Assert.Equal(a.Equipment.OrderBy(p => p.Key), b.Equipment.OrderBy(p => p.Key));
                Assert.Equal(a.Toolbelt.OrderBy(p => p.Key), b.Toolbelt.OrderBy(p => p.Key));
                Assert.Equal((a.Stance, a.Spell, a.Imbuement), (b.Stance, b.Spell, b.Imbuement));
                Assert.Equal(a.Run.Guild, b.Run.Guild);
                Assert.Equal(a.Run.KillsPerHour, b.Run.KillsPerHour);
                Assert.Equal(a.Run.DeathsPerHour, b.Run.DeathsPerHour);
                Assert.Equal(a.Run.EnemyHpDamagePerHour, b.Run.EnemyHpDamagePerHour);
                Assert.Equal(a.Run.FoodPerHour, b.Run.FoodPerHour);
                Assert.Equal(a.Run.UsedPerHour.OrderBy(p => p.Key), b.Run.UsedPerHour.OrderBy(p => p.Key));
                Assert.Equal(a.Run.XpBySkill.OrderBy(p => p.Key), b.Run.XpBySkill.OrderBy(p => p.Key));
            }
        }
    }

    [GameDataFact]
    public void Guild_search_respects_excluded_items_and_pinned_empty_slots()
    {
        var input = CombatOptimizer.Without(Input("MelvorBase:WillOWisp"),
            new HashSet<string> { "MelvorBase:LaceratingSwipesClaws", "MelvorBase:StormInABottle" }) with
        {
            Pinned = new Dictionary<string, string?> { ["MelvorBase:Offhand"] = null }
        };
        var pool = PreparedOptimizerPool.Build(input);
        var search = new CombatOptimizer.GuildSearch(pool, PreparedFight.Build(input.Data, input.Enemy, null), Options(input));
        Assert.Empty(search.For("stuns").Best);
        Assert.Empty(search.For("bleed").Best);
        var best = search.For("ward").Best;
        Assert.NotEmpty(best);
        Assert.All(best, c => Assert.True(c.Run.Guild.Ward > 0 && !c.Equipment.ContainsKey("MelvorBase:Offhand")));
    }
}
