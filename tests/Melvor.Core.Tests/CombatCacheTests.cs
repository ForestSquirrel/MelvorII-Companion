// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public class CombatCacheTests
{
    private static string Sig(params SlayerTask[] tasks)
    {
        var r = new CombatView.Resolved(new Dictionary<string, int>(), new CombatLoadout(new Dictionary<string, string>(), null, null, [], null), [],
            new ModifierSet(), new ModifierSet(), null, null, null)
        {
            SlayerTasks = tasks.GroupBy(t => t.EnemyId!).ToDictionary(g => g.Key, g => g.ToList()),
        };
        return CombatView.Signature(new CombatRequest(null, null, null, null, null), r, 0);
    }

    private static SlayerTask Task(string enemy, int progress, int length = 133) => new("MelvorBase:Hans", enemy, length, progress, false, false, []);

    [Fact]
    public void A_slayer_kill_keeps_the_all_enemies_result_cached()
    {
        // Every kill on task moves its count and the save is re-read every few seconds: that must not recompute every enemy.
        Assert.Equal(Sig(Task("MelvorBase:Wyvern", 71)), Sig(Task("MelvorBase:Wyvern", 72)));
        Assert.NotEqual(Sig(Task("MelvorBase:Wyvern", 72)), Sig(Task("MelvorBase:Wyvern", 133)));
        Assert.NotEqual(Sig(Task("MelvorBase:Wyvern", 0)), Sig(Task("MelvorBase:Drake", 0)));
        Assert.NotEqual(Sig(), Sig(Task("MelvorBase:Wyvern", 0)));
    }

    [Fact]
    public void Equipment_spells_and_prayers_invalidate_even_with_identical_modifier_entries()
    {
        var empty = new CombatLoadout(new Dictionary<string, string>(), "stance", null, [], null);
        string Key(CombatLoadout loadout) => CombatView.Signature(new CombatRequest(null, null, null, null, null),
            new CombatView.Resolved(new Dictionary<string, int>(), loadout, [], new ModifierSet(), new ModifierSet(), null, null, null), 0);

        Assert.NotEqual(Key(empty), Key(empty with { Equipment = new Dictionary<string, string> { ["weapon"] = "sword" } }));
        Assert.NotEqual(Key(empty), Key(empty with { SpellId = "spell" }));
        Assert.NotEqual(Key(empty), Key(empty with { Prayers = ["prayer"] }));
    }

    [GameDataFact]
    public void Task_rows_simulate_only_missing_enemies_in_game_order_and_match_the_single_fight()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var combat = new CombatView(lk, new EnemyView(lk, new ItemView(lk, null)), null);
        const string goblin = "MelvorBase:Golbin", vines = "MelvorBase:CreeperVines", dragon = "MelvorBase:RedDragon";
        var ids = new HashSet<string> { vines, goblin };
        var calls = new System.Collections.Concurrent.ConcurrentBag<(int, int)>();
        var first = combat.TaskEnemies(ids, default, (n, total) => calls.Add((n, total)));
        Assert.Equal([(0, 2), (1, 2), (2, 2)], calls.Order());
        var enemy = TestEnv.Data.Get("Enemy", goblin)!;
        var row = first.Single(r => r.Id == goblin);
        Assert.NotNull(row.Measures?.Hits);
        var single = combat.SingleEnemy(enemy, default)!.Row;
        Assert.Equal(single.Values, row.Values);
        Assert.Equal(single.Measures!.EnemyHpDamagePerHour, row.Measures.EnemyHpDamagePerHour);
        Assert.Equal(single.Measures.EvadesPerHour, row.Measures.EvadesPerHour);

        calls.Clear();
        ids.Add(dragon);
        var more = combat.TaskEnemies(ids, default, (n, total) => calls.Add((n, total)));
        Assert.Equal([(0, 1), (1, 1)], calls.Order());
        Assert.Equal(TestEnv.Data.OfType("Enemy").Select(e => e.Id).Where(ids.Contains), more.Select(r => r.Id));
        Assert.Same(row, more.Single(r => r.Id == goblin));
        Assert.Equal(more, combat.TaskEnemies(ids, default, (_, _) => Assert.Fail("Recomputed cached fight")));
        Assert.Throws<OperationCanceledException>(() => combat.TaskEnemies(ids, new CancellationToken(true)));
    }

    [GameDataFact]
    public void Alternate_supply_fights_reuse_a_setup_only_at_the_matching_levels_and_area()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var combat = new CombatView(lk, new EnemyView(lk, new ItemView(lk, null)), null);
        const string enemy = "MelvorBase:Golbin", strength = "MelvorBase:Strength";
        var area = lk.Locations.LootAreasOf(enemy).First();
        var ids = new HashSet<string> { enemy };
        var snapshot = new WorldSnapshot();
        var weak = snapshot with { Xp = snapshot.Xp.Add(strength, new(ExperienceTable.XpForLevel(10))) };
        var strong = snapshot with { Xp = snapshot.Xp.Add(strength, new(ExperienceTable.XpForLevel(85))) };
        var low = Assert.Single(combat.TaskEnemies(ids, default, world: weak, areaFor: _ => area));
        var high = Assert.Single(combat.TaskEnemies(ids, default, world: strong, areaFor: _ => area));
        Assert.NotEqual(low.Values["kills"], high.Values["kills"]);
        var other = Assert.Single(combat.TaskEnemies(ids, default, world: weak, areaFor: _ => null));
        Assert.NotSame(low, other);
        var copy = weak with { Bank = weak.Bank.Add("food", new(34)) };
        Assert.Same(low, Assert.Single(combat.TaskEnemies(ids, default, (_, _) => Assert.Fail("Recomputed the original fight"),
            world: copy, areaFor: _ => area)));
        Assert.Same(high, Assert.Single(combat.TaskEnemies(ids, default, (_, _) => Assert.Fail("Recomputed the stronger setup"),
            world: strong, areaFor: _ => area)));
    }
}
