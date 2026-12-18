using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>Combat mastery tasks: the enemies they can be done on, and enemy loot the save never found.</summary>
public class MasteryEnemiesTests
{
    private static (MasteryView Mastery, EnemyView Enemies, Lookups Lk) Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var items = new ItemView(lk, null);
        var enemies = new EnemyView(lk, items);
        return (new MasteryView(lk, null, enemies), enemies, lk);
    }

    // AttackTask9: "Kill enemies · Enemy level 1–9 · Enemy uses Ranged style".
    [GameDataFact]
    public void Eligible_enemies_match_the_tasks_enemy_level_and_style()
    {
        var (mastery, enemies, lk) = Setup();
        var list = mastery.TaskEnemies("MelvorBase:AttackTask9");
        Assert.NotNull(list);
        Assert.NotEmpty(list);
        foreach (var e in list)
        {
            Assert.InRange(e.CombatLevel, 1, 9);
            var obj = lk.Data.Get("Enemy", e.Id)!;
            var stances = obj.Json.GetProperty("Stances").EnumerateArray().Select(s => s.GetProperty("Stance").GetString()!);
            Assert.Contains(stances, s => lk.Data.Get("AttackStance", s)?.Json.GetProperty("CombatStyle").GetString() == "MelvorBase:Ranged");
            Assert.Null(e.Unfound); // no save
        }
        // Every fightable enemy left out fails one of the two conditions.
        var ids = list.Select(e => e.Id).ToHashSet();
        Assert.DoesNotContain(lk.Data.OfType("Enemy"), x => !ids.Contains(x.Id) && enemies.CombatLevel(x) is >= 1 and <= 9
            && lk.Locations.AreasOf(x.Id).Count > 0
            && x.Json.GetProperty("Stances").EnumerateArray()
                .Any(s => lk.Data.Get("AttackStance", s.GetProperty("Stance").GetString()!)?.Json.GetProperty("CombatStyle").GetString() == "MelvorBase:Ranged"));
    }

    [GameDataFact]
    public void Only_combat_goals_on_enemies_list_enemies()
    {
        var (mastery, _, _) = Setup();
        Assert.Null(mastery.TaskEnemies("MelvorBase:WoodcuttingTask1"));
        var attack = mastery.Detail("MelvorBase:Attack");
        Assert.NotNull(attack);
        Assert.Contains(attack.Tasks, t => t.HasEnemies);
    }

    [GameDataFact]
    public void Unfound_loot_lists_every_item_drop_when_nothing_is_found_and_none_when_all_are()
    {
        var (_, enemies, _) = Setup();
        var golbin = "MelvorBase:Golbin";
        var none = enemies.UnfoundLoot(golbin, new HashSet<string>());
        Assert.Contains(none, d => d.Item.Id == "MelvorBase:Bone" && d.Chance is null);
        Assert.Contains(none, d => d.Item.Id == "MelvorBase:StoneSword" && d.Chance is > 0 and < 1);
        Assert.DoesNotContain(none, d => d.Item.Id == "MelvorBase:GoldPieces");
        var all = none.Select(d => d.Item.Id).ToHashSet();
        Assert.Empty(enemies.UnfoundLoot(golbin, all));
    }
}

/// <summary>"Equip it to complete" only for items the save can equip (GitHub #2).</summary>
public class MasteryEquipTests
{
    // An item whose equip level the save hasn't reached says what it needs; one it has reached says nothing.
    [SaveFact]
    public void Equip_block_names_the_unmet_level_and_is_null_when_met()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        using var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        var state = new Melvor.Core.Progress.PlayerState(watch.Current!, TestEnv.Data);
        var mastery = new MasteryView(lk, watch, new EnemyView(lk, new ItemView(lk, watch)));
        // Equipment with exactly one requirement, a skill level: above the save's level (blocked) or at most it (fine).
        var levelled = TestEnv.Data.OfType("Item").Select(i => (Item: i, Req: OneLevel(i))).Where(x => x.Req is not null).ToList();
        var blocked = levelled.FirstOrDefault(x => state.Level(x.Req!.Value.Skill) < x.Req!.Value.Level);
        var fine = levelled.FirstOrDefault(x => state.Level(x.Req!.Value.Skill) >= x.Req!.Value.Level);
        if (blocked.Item is not null)
        {
            string? needs = mastery.EquipBlock(blocked.Item.Id);
            Assert.NotNull(needs);
            Assert.Contains(blocked.Req!.Value.Level.ToString(System.Globalization.CultureInfo.InvariantCulture), needs);
        }
        if (fine.Item is not null) Assert.Null(mastery.EquipBlock(fine.Item.Id));
        Assert.True(blocked.Item is not null || fine.Item is not null);
    }

    private static (string Skill, int Level)? OneLevel(Melvor.Core.Data.GameObject item)
    {
        if (!item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != System.Text.Json.JsonValueKind.Object
            || !caps.TryGetProperty("MelvorBase:Equipment", out var eq) || !eq.TryGetProperty("Requirements", out var rq)
            || rq.ValueKind != System.Text.Json.JsonValueKind.Array || rq.GetArrayLength() != 1) return null;
        var r = rq[0];
        if (r.GetProperty("Type").GetString() != "MelvorBase:Level") return null;
        var d = r.GetProperty("Data");
        return (d.GetProperty("Component").GetProperty("Entity").GetString()!, d.GetProperty("Level").GetInt32());
    }
}
