using Melvor.Calc;
using Melvor.Core.Data;
using Xunit.Abstractions;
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

public class CombatEngineTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static (CombatLoadout L, Dictionary<string, int> Levels) Melee99(string weapon = "MelvorBase:IronSword")
    {
        var levels = TestEnv.Data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        return (new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = weapon }, "MelvorBase:Slash", null, [], null), levels);
    }

    [GameDataFact]
    public void Engine_matches_the_exact_kill_rate_without_effects()
    {
        var (l, levels) = Melee99();
        // An enemy with no armour, ward, passives or special attacks: the closed form is exact.
        var data = TestEnv.Data;
        var enemy = data.OfType("Enemy").First(e =>
            CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet()) is var s
            && CombatModel.Compute(data, s) is var st && st.Armour == 0 && st.MaxWard == 0 && st.MaxHitpoints > 200
            && !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0)
            && !(e.Json.TryGetProperty("Attacks", out var a) && a.GetArrayLength() > 0)
            && CombatFight.EnemyStances(e).Count == 1);
        var mods = new ModifierSet();
        var exact = CombatFight.Fight(data, enemy, levels, l, mods, null, 1);
        var food = new CombatFood("MelvorBase:Shark", null, mods);
        var sim = CombatFight.Simulate(exact, new CombatSetupInput(data, levels, l, mods, enemy, null, food), 3000, 50);
        output.WriteLine($"{enemy.Id}: exact {exact.KillsPerHour:0.0} kills/h, {exact.AttacksPerKill:0.00} attacks, taken {exact.DamageTakenPerHour:0}; sim {sim.KillsPerHour:0.0}, {sim.AttacksPerKill:0.00}, taken {sim.DamageTakenPerHour:0}, deaths {sim.DeathsPerHour:0.00}/h ({sim.SimulatedHours:0.0} h)");
        Assert.Equal(0, sim.DeathsPerHour);
        Assert.InRange(sim.AttacksPerKill / exact.AttacksPerKill, 0.97, 1.03);
        // Kill time: the closed form counts attack intervals; each fight also loses the turn that started it.
        Assert.InRange(sim.KillsPerHour / exact.KillsPerHour, 0.95, 1.05);
        Assert.InRange(sim.XpPerHour / exact.XpPerHour, 0.95, 1.05);
    }

    [GameDataFact]
    public void Engine_runs_every_enemy_quickly()
    {
        var (l, levels) = Melee99("MelvorBase:DragonSword");
        var data = TestEnv.Data;
        var mods = new ModifierSet();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int n = 0;
        var slow = new List<(string, double)>();
        System.Threading.Tasks.Parallel.ForEach(data.OfType("Enemy"), enemy =>
        {
            var c = System.Diagnostics.Stopwatch.StartNew();
            var exact = CombatFight.Fight(data, enemy, levels, l, mods, null, 1);
            var sim = CombatFight.Simulate(exact, new CombatSetupInput(data, levels, l, mods, enemy, null, new CombatFood("MelvorBase:Shark", null, mods)), 300, 3);
            lock (slow) { n++; slow.Add((enemy.Id + $" {exact.KillsPerHour:0}→{sim.KillsPerHour:0} kills/h, taken {exact.DamageTakenPerHour:0}→{sim.DamageTakenPerHour:0}, deaths {sim.DeathsPerHour:0.0}", c.Elapsed.TotalMilliseconds)); }
        });
        output.WriteLine($"{n} enemies in {clock.ElapsedMilliseconds} ms");
        foreach (var (id, ms) in slow.OrderByDescending(x => x.Item2).Take(15)) output.WriteLine($"  {ms:0} ms {id}");
    }

    private static ModifierSet WithOnHit(string type, string effect, double chance)
    {
        var m = new ModifierSet();
        string json = "{\"CombatEffect\":[{\"Character\":{\"Entity\":\"MelvorBase:Combat\",\"Component\":\"Player\"},"
            + "\"Modifier\":{\"Effect\":{\"Type\":\"MelvorBase:" + type + "\",\"Data\":{\"Effect\":\"MelvorBase:" + effect + "\",\"Configuration\":{}}},"
            + "\"Trigger\":{\"Type\":\"MelvorBase:OnAttack\",\"Data\":{\"Type\":\"OnHit\"}},\"AppliesTo\":\"Target\"},"
            + "\"Chance\":" + chance.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"Condition\":null,\"Scaling\":null}]}";
        m.Add(new ModifierSource("Test", effect), System.Text.Json.JsonDocument.Parse(json).RootElement);
        return m;
    }

    private static GameObject PlainEnemy() => TestEnv.Data.OfType("Enemy").First(e =>
        CombatModel.Compute(TestEnv.Data, CombatFight.EnemySetup(e, CombatFight.EnemyStances(e)[0].Stance, new ModifierSet())) is var st
        && st.Armour == 0 && st.MaxWard == 0 && st.MaxHitpoints > 200
        && !(e.Json.TryGetProperty("Passives", out var p) && p.GetArrayLength() > 0)
        && !(e.Json.TryGetProperty("Attacks", out var a) && a.GetArrayLength() > 0));

    private static CombatTally Run(ModifierSet mods, GameObject enemy)
    {
        var (l, levels) = Melee99();
        var engine = new CombatEngine(new CombatSetupInput(TestEnv.Data, levels, l, mods, enemy, null, new CombatFood("MelvorBase:Shark", null, mods)), 7);
        engine.Run(e => e.Tally.Kills >= 1500, (long)(50 * CombatEngine.TicksPerHour));
        return engine.Tally;
    }

    [GameDataFact]
    public void Stun_on_every_hit_slows_the_enemy_until_staggered_wears_off()
    {
        var enemy = PlainEnemy();
        var plain = Run(new ModifierSet(), enemy);
        var stun = Run(WithOnHit("Stun", "Stun", 1), enemy);
        double perKillPlain = (double)plain.EnemyAttacks / plain.Kills, perKillStun = (double)stun.EnemyAttacks / stun.Kills;
        output.WriteLine($"enemy attacks per kill: {perKillPlain:0.00} → {perKillStun:0.00}; stunned turns {stun.EnemyStunnedTurns}, stuns {stun.Applied.GetValueOrDefault("enemy:MelvorBase:Stun")}, staggered {stun.Applied.GetValueOrDefault("enemy:MelvorBase:Staggered")}");
        Assert.True(perKillStun < perKillPlain * 0.9);
        // Each stun ends in Staggered (stun immunity), so stuns ≈ staggers.
        Assert.InRange(stun.Applied.GetValueOrDefault("enemy:MelvorBase:Staggered"), stun.Applied["enemy:MelvorBase:Stun"] - stun.Kills, stun.Applied["enemy:MelvorBase:Stun"]);
        Assert.True(stun.EnemyStunnedTurns > 0);
    }

    [GameDataFact]
    public void Bleed_adds_damage_over_time_that_gives_no_xp()
    {
        var enemy = PlainEnemy();
        var plain = Run(new ModifierSet(), enemy);
        var bleed = Run(WithOnHit("DamageOverTime", "Bleed", 1), enemy);
        double bleedDamage = bleed.DamageDealt.GetValueOrDefault("Bleed");
        output.WriteLine($"kills/h {plain.Kills / plain.Hours:0.0} → {bleed.Kills / bleed.Hours:0.0}; bleed share {bleedDamage / bleed.DamageDealt.Values.Sum():P1}; xp/kill {plain.Xp.Values.Sum() / plain.Kills:0.0} → {bleed.Xp.Values.Sum() / bleed.Kills:0.0}");
        Assert.True(bleedDamage > 0);
        Assert.True(bleed.Kills / bleed.Hours > plain.Kills / plain.Hours);
        // XP comes from attack damage only: with part of each kill done by Bleed, XP per kill drops.
        Assert.True(bleed.Xp.Values.Sum() / bleed.Kills < plain.Xp.Values.Sum() / plain.Kills * 0.99);
    }

    [GameDataFact]
    public void Dungeon_runs_give_their_rewards_once_per_completion_and_enemies_drop_nothing()
    {
        var data = TestEnv.Data;
        var (l, levels) = Melee99("MelvorBase:DragonSword");
        var dungeon = data.Get("Dungeon", "MelvorBase:HobgolbinCamp")!;
        var first = data.Get("Enemy", "MelvorBase:Golbin")!;
        var mods = new ModifierSet();
        var engine = new CombatEngine(new CombatSetupInput(data, levels, l, mods, first, dungeon, new CombatFood("MelvorBase:Shark", null, mods)), 3);
        engine.Run(e => e.Tally.Dungeons >= 50, (long)(20 * CombatEngine.TicksPerHour));
        var t = engine.Tally;
        Assert.Equal(50, t.Dungeons);
        Assert.Equal(50, t.Drops.GetValueOrDefault("MelvorBase:HobgolbinChest"));
        // 5 enemies a run: kills = 5 × runs plus the run in progress.
        Assert.InRange(t.Kills, 250, 254);
        Assert.Equal(new[] { "MelvorBase:GoldPieces", "MelvorBase:HobgolbinChest" }, t.Drops.Keys.Order().ToArray());
    }

    [GameDataFact]
    public void Imbuements_only_count_in_a_magic_stance_with_a_weapon_of_their_element()
    {
        var data = TestEnv.Data;
        var imb = data.OfType("Imbuement").First();
        string element = ActionCtx.Str(imb.Json, "Element")!;
        var staff = data.OfType("Item").First(i => i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
            && c.TryGetProperty("MelvorBase:Weapon", out var w) && ActionCtx.Str(w, "Type") == "MelvorBase:Staff"
            && w.TryGetProperty("Elements", out var e) && e.EnumerateArray().Any(x => x.GetString() == element));
        var magic = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = staff.Id }, "MelvorBase:Offensive", null, [], null);
        Assert.NotNull(CombatFight.ActiveImbuement(data, magic, imb.Id));
        Assert.Null(CombatFight.ActiveImbuement(data, magic with { Equipment = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, StanceId = "MelvorBase:Slash" }, imb.Id));
    }
}
