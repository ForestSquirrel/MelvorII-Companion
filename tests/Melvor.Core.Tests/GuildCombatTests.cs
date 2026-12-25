using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class GuildCombatTests
{
    private static MasteryView Mastery(Lookups lk) => new(lk, null, new EnemyView(lk, new ItemView(lk, null)));

    [Fact]
    public void Linked_counters_restore_completion_then_inherit_the_larger_value_capped_at_each_tier()
    {
        var counter = new GuildTaskCounter("last", 100, new("middle", 20, new("first", 10)));
        var saved = new Dictionary<string, SavedMasteryTask>();
        Assert.Equal(0, counter.Read(saved));
        saved["first"] = new(3, false, false);
        Assert.Equal(3, counter.Read(saved));
        saved["first"] = new(0, true, false);
        Assert.Equal(10, counter.Read(saved));
        saved["middle"] = new(9, false, true);
        saved["last"] = new(7, false, false);
        Assert.Equal(10, counter.Read(saved));
        saved["middle"] = new(120, false, false);
        Assert.Equal(20, counter.Read(saved));
        saved["last"] = new(32, false, false);
        Assert.Equal(32, counter.Read(saved));
        saved["last"] = new(0, true, false);
        Assert.Equal(100, counter.Read(saved));
    }

    [GameDataFact]
    public void Catalogue_keeps_the_configured_measure_links_and_both_sides_of_the_fight()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tasks = Mastery(lk).CombatTasks();
        Assert.Equal(801, tasks.Count);
        Assert.Equal(561, tasks.Values.Count(t => t.Counter.Linked is not null));
        Assert.Equal(514, tasks.Values.Count(t => t.Fight.Measure == "kills"));
        Assert.Equal(182, tasks.Values.Count(t => t.Fight.Measure == "damage"));
        Assert.Equal(34, tasks.Values.Count(t => t.Fight.Measure == "hits"));
        Assert.Equal(71, tasks.Values.Count(t => t.Fight.Measure == "evades"));
        Assert.All(tasks.Values.Where(t => t.Unsupported is null), t => Assert.Empty(t.Fight.Unplanned));

        var kills = tasks["MelvorBase:AttackTask9"];
        Assert.Equal("MelvorBase:Attack", kills.Skill);
        Assert.Equal("MelvorBase:Melee", kills.Fight.Style);
        Assert.Contains("MelvorBase:GolbinScout", kills.Fight.Enemies);
        Assert.DoesNotContain("MelvorBase:Golbin", kills.Fight.Enemies);
        Assert.DoesNotContain("MelvorBase:MangroveStrider", kills.Fight.Enemies);
        Assert.Equal(new GuildTaskCounter("MelvorBase:AttackTask17", 2000, new("MelvorBase:AttackTask16", 600,
            new("MelvorBase:AttackTask15", 80))), tasks["MelvorBase:AttackTask17"].Counter);

        var hits = tasks["MelvorBase:StrengthTask75"];
        Assert.Equal(50, hits.Counter.Max);
        Assert.Equal("hits", hits.Fight.Measure);
        Assert.Equal(70, hits.Fight.MinHit);
        Assert.Equal("MelvorBase:Crush", hits.Fight.Stance);
        Assert.DoesNotContain("MelvorBase:Golbin", hits.Fight.Enemies); // Only 20 HP. Overkill does not count.
        Assert.Contains("MelvorBase:SavageDireWolf", hits.Fight.Enemies);
        Assert.All(tasks.Values.Where(t => t.Fight.MinHit.HasValue), task =>
            Assert.All(task.Fight.Enemies, id => Assert.True(EnemyView.BaseHitpoints(lk.Data.Get("Enemy", id)!) >= task.Fight.MinHit)));
        var armour = tasks["MelvorBase:StrengthTask122"].Fight;
        Assert.Contains("MelvorBase:BlackstoneGolem", armour.Enemies);
        Assert.DoesNotContain("MelvorBase:Golbin", armour.Enemies);
        Assert.Equal("MelvorBase:LongRange", tasks["MelvorBase:DefenceTask46"].Fight.Stance);
        var evades = tasks["MelvorBase:DefenceTask111"].Fight;
        Assert.Equal("evades", evades.Measure);
        Assert.Equal("MelvorBase:Melee", evades.Style);
        Assert.Contains("MelvorBase:Golbin", evades.Enemies);
        var damage = tasks["MelvorBase:HitpointsTask13"];
        Assert.Equal(300000, damage.Counter.Max);
        Assert.Equal("damage", damage.Fight.Measure);
    }

    [GameDataFact]
    public void Named_goal_reads_the_latest_save_and_never_uses_an_amount_or_style_from_the_client()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tasks = new WorldCombatTasks(lk, Mastery(lk));
        const string id = "MelvorBase:AttackTask10";
        var req = new WorldPlanRequestDto("task", TaskId: id);
        var world = new WorldSnapshot();
        world = world with { GuildTasks = world.GuildTasks.Add("MelvorBase:AttackTask9", new(100, true, false)) };
        var first = tasks.Resolve(world, req);
        Assert.Equal(800, first.Goal.Total);
        Assert.Equal(700, first.Goal.Target.Need);
        Assert.Equal(100, first.Info.Progress);
        Assert.Equal("MelvorBase:Melee", first.Goal.Target.Style);
        Assert.Contains("MelvorBase:GolbinScout", first.Goal.Target.Enemies);
        Assert.Equal(first.Goal.Target.Enemies.Count, first.Info.OpenEnemies);
        Assert.Equal(first.Info, tasks.Unfinished(world).Single(t => t.Id == id));
        world = world with { GuildTasks = world.GuildTasks.Add(id, new(723, false, false)) };
        Assert.Equal(77, tasks.Resolve(world, req).Goal.Target.Need);
        Assert.Throws<InvalidOperationException>(() => tasks.Resolve(world, req with { Count = 200 }));
        Assert.Throws<InvalidOperationException>(() => tasks.Resolve(world, req with { Style = "MelvorBase:Magic" }));
        Assert.Throws<InvalidOperationException>(() => tasks.Resolve(world, req with { TaskId = null }));
        Assert.Throws<InvalidOperationException>(() => tasks.Resolve(world, req with { TaskId = "MelvorBase:WoodcuttingTask1" }));
        world = world with { GuildTasks = world.GuildTasks.SetItem(id, new(800, false, false)) };
        Assert.DoesNotContain(tasks.Unfinished(world), t => t.Id == id);
        Assert.Equal(0, tasks.Resolve(world, req).Goal.Target.Need);
    }

    [GameDataFact]
    public void Paired_picker_excludes_an_incompatible_stance_even_when_the_enemy_is_open_to_both()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tasks = new WorldCombatTasks(lk, Mastery(lk));
        var world = new WorldSnapshot();
        const string first = "MelvorBase:AttackTask13", linked = "MelvorBase:AttackTask14", ranged = "MelvorBase:StrengthTask15";
        var request = new WorldPlanRequestDto("task", TaskId: first, SecondTaskId: linked);
        var choices = tasks.Unfinished(world, first).ToDictionary(t => t.Id);
        Assert.Null(choices[first].CommonEnemies);
        Assert.Equal(choices[first].OpenEnemies, choices[linked].CommonEnemies);
        var pair = tasks.ResolvePair(world, request with { SecondTaskId = ranged });
        var target = pair.Goal.Tasks[1].Target;
        Assert.Equal("MelvorBase:Powerful", target.Stance);
        Assert.Equal("MelvorBase:Ranged", target.Style);
        Assert.True(pair.Goal.Tasks[0].Target.Enemies.Overlaps(target.Enemies));
        Assert.Equal(0, choices[ranged].CommonEnemies);
        Assert.Throws<InvalidOperationException>(() => tasks.ResolvePair(world, request with { SecondTaskId = first }));
        Assert.Throws<InvalidOperationException>(() => tasks.ResolvePair(world, request with { TaskId = null }));
        Assert.Throws<InvalidOperationException>(() => tasks.ResolvePair(world, request with { Mode = "kills" }));
        Assert.Throws<InvalidOperationException>(() => tasks.ResolvePair(world, request with { SecondTaskId = "unknown" }));
        Assert.Throws<InvalidOperationException>(() => tasks.ResolvePair(world, request with { Count = 5 }));
        Assert.Throws<InvalidOperationException>(() => tasks.ResolvePair(world, request with { SecondTaskId = "MelvorBase:PrayerTask60" }));

        var later = world with { GuildTasks = world.GuildTasks.Add(first, new(0, true, false)) };
        var rerun = tasks.ResolvePair(later, request);
        Assert.Equal(0, rerun.Goal.Tasks[0].Target.Need);
        Assert.Equal(600 - 90, rerun.Goal.Tasks[1].Target.Need);
        Assert.Equal(linked, Assert.Single(rerun.Goal.Searches).GoalId);
        Assert.All(tasks.Unfinished(later, first), t => Assert.Null(t.CommonEnemies));
    }

    [GameDataFact]
    public void Pair_requests_resolve_each_goal_separately_and_reject_ambiguous_or_invalid_seconds()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tasks = new WorldCombatTasks(lk, Mastery(lk));
        const string guild = "MelvorBase:AttackTask13", enemy = "MelvorBase:Golbin";
        var world = new WorldSnapshot();
        var second = new WorldEnemyRequestDto(enemy, "damage", 120);
        var request = new WorldPlanRequestDto("kills", Enemy: enemy, Kills: 6, SecondFight: second);
        var pair = tasks.ResolvePair(world, request);
        Assert.True(pair.Goal.Trackable);
        Assert.StartsWith(WorldCombat.PairPrefix, pair.Key);
        Assert.Equal(["manual:1", "manual:2"], pair.Goals.Select(g => g.Id));
        Assert.Equal([6.0, 120.0], pair.Goals.Select(g => g.Max));
        Assert.Equal(["kills", "damage"], pair.Goals.Select(g => g.Measure));
        Assert.All(pair.Goals, g => Assert.Equal(enemy, g.Enemy!.Id));
        var restricted = tasks.ResolvePair(world, request with { SecondFight = second with { Stance = "MelvorBase:Powerful" } });
        Assert.False(restricted.Goal.Trackable);
        Assert.Equal("MelvorBase:Ranged", restricted.Goal.Tasks[1].Target.Style);
        Assert.NotNull(restricted.Goals[1].Combat!.TrackingNote);

        var later = world with { GuildTasks = world.GuildTasks.Add(guild, new(7, false, false)) };
        foreach (var mixed in new[] { request with { SecondFight = null, SecondTaskId = guild },
            new WorldPlanRequestDto("task", TaskId: guild, SecondFight: second) })
        {
            var resolved = tasks.ResolvePair(later, mixed);
            Assert.True(resolved.Goal.Trackable);
            Assert.Equal(mixed.Mode, resolved.Mode);
            Assert.Equal(7, Assert.Single(resolved.Goals, g => g.Id == guild).Progress);
            Assert.Equal(0, Assert.Single(resolved.Goals, g => g.Guild is null).Progress);
        }
        foreach (var invalid in new[] { request with { Mode = "advance" }, request with { TaskId = guild },
            request with { SecondTaskId = guild }, request with { SecondFight = null },
            request with { SecondFight = second with { Count = 0 } }, request with { SecondFight = second with { Enemy = "unknown" } },
            request with { SecondFight = second with { Measure = "hits" } }, request with { SecondFight = second with { MinHit = 1 } },
            request with { SecondFight = second with { Stance = "MelvorBase:Powerful", Style = "MelvorBase:Melee" } } })
            Assert.Throws<InvalidOperationException>(() => tasks.ResolvePair(world, invalid));
    }

    [GameDataFact]
    public void Blocked_requirements_are_explained_and_cannot_turn_into_generic_fights()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tasks = new WorldCombatTasks(lk, Mastery(lk));
        var world = new WorldSnapshot();
        var list = tasks.Unfinished(world).ToDictionary(t => t.Id);
        foreach (var (id, reason) in new[] { ("MelvorBase:AttackTask117", "dungeon"),
            ("MelvorBase:SlayerTask45", "slayer"), ("MelvorBase:PrayerTask60", "prayers") })
        {
            var req = new WorldPlanRequestDto("task", TaskId: id);
            Assert.Contains(reason, list[id].Unavailable, StringComparison.OrdinalIgnoreCase);
            var error = Assert.Throws<InvalidOperationException>(() => tasks.Resolve(world, req));
            Assert.Equal(list[id].Unavailable, error.Message);
            var completed = world with { GuildTasks = world.GuildTasks.Add(id, new(0, true, false)) };
            var done = tasks.Resolve(completed, req);
            Assert.Equal(0, done.Goal.Target.Need);
            Assert.Null(done.Info.Unavailable);
            Assert.Equal(done.Info.Max, done.Info.Progress);
        }
    }

    [GameDataFact]
    public void On_task_damage_needs_an_active_assignment_in_range_and_the_games_combat_style()
    {
        const string master = "MelvorBase:Kuren", enemy = "MelvorBase:JackOLantern";
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var mastery = Mastery(lk);
        var tasks = new WorldCombatTasks(lk, mastery);
        var assigned = mastery.CombatTasks().Values.Where(t => t.Fight.RequiresSlayer).ToList();
        Assert.Equal(54, assigned.Count);
        Assert.All(assigned, t =>
        {
            Assert.Null(t.Unsupported);
            Assert.Equal("damage", t.Fight.Measure);
            Assert.Contains(t.Fight.Style, new[] { "MelvorBase:Melee", "MelvorBase:Ranged", "MelvorBase:Magic" });
            Assert.Contains("while on a slayer task", mastery.CombatGoal(t.Counter.TaskId)!.Unplanned);
        });
        var empty = new WorldSnapshot();
        var active = empty with { SlayerTasks = empty.SlayerTasks.Add(master, new(master, enemy, 15, 13, false, false, [])) };
        var options = tasks.Unfinished(active).ToDictionary(t => t.Id);
        foreach (var t in assigned)
        {
            var info = options[t.Counter.TaskId];
            Assert.True(info.RequiresSlayer);
            Assert.Equal(t.Fight.Enemies.Contains(enemy) ? 1 : 0, info.OpenEnemies);
            Assert.Equal(info.OpenEnemies == 0, info.Unavailable is not null);
        }
        var pick = assigned.First(t => options[t.Counter.TaskId].OpenEnemies == 1);
        var req = new WorldPlanRequestDto("task", TaskId: pick.Counter.TaskId);
        var target = tasks.Resolve(active, req).Goal.Target;
        Assert.True(target.RequiresSlayer);
        Assert.Equal(pick.Fight.Style, target.Style);
        var finished = active with { SlayerTasks = active.SlayerTasks.SetItem(master, active.SlayerTasks[master] with { Progress = 15 }) };
        Assert.Throws<InvalidOperationException>(() => tasks.Resolve(finished, req));
    }
}
