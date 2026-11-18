using Melvor.Calc;
using Melvor.Core.Modifiers;

namespace Melvor.Core.Tests;

public class CombatTests
{
    [Fact]
    public void Attacks_to_kill_with_fixed_damage()
    {
        var ten = new List<(int, double)> { (10, 1.0) };
        Assert.Equal(3, CombatFight.AttacksToKill(25, 1, ten, 10), 9);   // 10 + 10 + 5
        Assert.Equal(6, CombatFight.AttacksToKill(25, 0.5, ten, 10), 9); // every other attack lands
        // A negated half of the hits doubles the attacks.
        var half = new List<(int, double)> { (10, 0.5) };
        Assert.Equal(6, CombatFight.AttacksToKill(25, 1, half, 5), 9);
    }

    [GameDataFact]
    public void Player_stats_follow_the_game_formulas()
    {
        var levels = TestEnv.Data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var loadout = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, "MelvorBase:Slash", null, [], null);
        var mods = new ModifierSet();
        var p = CombatModel.Compute(TestEnv.Data, CombatFight.PlayerSetup(TestEnv.Data, levels, loadout, mods, 0));
        // Iron Sword: slash attack 33, melee strength 20, 2700 ms.
        Assert.Equal((int)Math.Floor((99 + 9) * (33 + 64.0)), p.AccuracyRating);
        Assert.Equal((int)Math.Floor(22 + 99 + (99 + 17) * 20 / 64.0), p.MaxHit);
        Assert.Equal(2700, p.AttackInterval);
        Assert.Equal(990, p.MaxHitpoints);
        // Equal accuracy and evasion: 50 % to hit.
        Assert.Equal(0.5, CombatModel.HitChance(p, p with { EvasionRatings = new Dictionary<string, int> { ["MelvorBase:Slash"] = p.AccuracyRating } }, mods), 9);
    }
}
