// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string GroupGolbin = "MelvorBase:Golbin", GroupChicken = "MelvorBase:GiantChicken";

    private static void GroupSave(SequenceSaves saves, int hour, int cow, int goblin, int chicken)
    {
        var stats = FormatTests.CombatStatistics(new Dictionary<string, double>(),
            new Dictionary<string, IReadOnlyDictionary<string, double>>
            {
                ["MelvorBase:CombatEnemyKilled"] = new Dictionary<string, double>
                    { [ListCow] = cow, [GroupGolbin] = goblin, [GroupChicken] = chicken },
                ["MelvorBase:CombatDamageDealtToEnemy"] = new Dictionary<string, double>
                    { [ListCow] = cow * 100, [GroupGolbin] = goblin * 20, [GroupChicken] = chicken * 1000 },
            });
        saves.Load(hour, 94, 40, 1000, 40, combatStats: stats);
    }

    private static WorldTrackDto GroupReport(WorldView w, int saves)
    {
        Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == saves, TimeSpan.FromSeconds(20)),
            $"Expected save {saves}. Last report was {w.Track().Status} after {w.Track().Saves} saves.");
        return w.Track();
    }

    [GameDataFact]
    public void Enemy_groups_compare_fights_and_follow_every_selected_enemy_once()
    {
        using var saves = new SequenceSaves();
        GroupSave(saves, 1, 13, 150, 100);
        var w = saves.View;
        var req = new WorldPlanRequestDto("kills", Count: 10, FreeInputs: true, Loadout: new("none", "none", true));
        var cow = Wait(w, w.Start(req with { Enemies = [ListCow, ListCow] }));
        Assert.Equal(WorldCombat.EnemyPrefix + ListCow, cow.Skill);
        Assert.Null(cow.Combat!.Enemies);
        var goblin = Wait(w, w.Start(req with { Enemy = GroupGolbin }));
        var group = Wait(w, w.Start(req with { Enemy = ListCow, Enemies = [ListCow, GroupGolbin, GroupGolbin] }));
        Assert.True(group.Reached && group.Tracking, group.OutOfReach);
        Assert.Equal(Math.Min(cow.BestHours!.Value, goblin.BestHours!.Value), group.BestHours!.Value, 7);
        Assert.Equal(WorldCombat.EnemiesPrefix + GroupGolbin + "," + ListCow, group.Skill);
        Assert.Equal("Golbin or Magic Cow", group.SkillName);
        Assert.Equal([GroupGolbin, ListCow], group.Combat!.Enemies!.Select(e => e.Id));
        Assert.Equal(2, group.Combat.SearchLimit);
        Assert.Equal(10, group.Kills);
        var step = Assert.Single(group.Stretches, s => s.Fight is not null);
        Assert.NotNull(step.Fight!.Loadout);
        Assert.Equal(10, step.Fight.Kills, 7);
        Assert.Equal(WorldCombat.EnemyPrefix + (cow.BestHours < goblin.BestHours ? ListCow : GroupGolbin), step.RowId);
        var before = w.Track();
        Assert.Equal(group.SkillName, before.SkillName);
        Assert.Equal(group.Next, before.CombatStep);
        Assert.Equal(10, before.TargetKills);
        Assert.Equal(group.BestHours.Value, before.PlanHours!.Value, 7);

        GroupSave(saves, 2, 14, 152, 300);
        var partial = GroupReport(w, 1);
        Assert.Equal(3, partial.KillsDone);
        Assert.Equal(new WorldCombatProgressDto("kills", 10, 3), partial.Combat);
        GroupSave(saves, 3, 25, 152, 300);
        var done = GroupReport(w, 2);
        Assert.Equal("complete", done.Status);
        Assert.Equal(10, done.KillsDone);
    }

    [GameDataFact]
    public void Enemy_groups_share_only_the_intersection_of_two_simultaneous_counters()
    {
        using var saves = new SequenceSaves();
        GroupSave(saves, 1, 13, 150, 100);
        var w = saves.View;
        var req = new WorldPlanRequestDto("kills", Count: 10, Enemies: [ListCow, GroupGolbin],
            SecondFight: new(Count: 20, Enemies: [GroupGolbin, GroupChicken]), FreeInputs: true, Loadout: new("none", "none", true));
        var r = Wait(w, w.Start(req));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        var pair = r.CombatPair!;
        Assert.True(pair.CanShare && pair.SharedHours > 0);
        Assert.Equal(pair.Goals, w.Track().CombatGoals);
        Assert.Contains("Golbin or Magic Cow", pair.Goals[0].Name);
        Assert.Contains("Giant Chicken", pair.Goals[1].Name);
        foreach (var g in pair.Goals)
        {
            Assert.Null(g.Enemy);
            Assert.Equal(2, g.Combat!.Enemies!.Count);
            var fights = r.Stretches.Where(s => s.Fight?.CombatAdvances?.GetValueOrDefault(g.Id) > 0).ToArray();
            Assert.Equal(g.Max, fights.Sum(s => s.Fight!.CombatAdvances![g.Id]), 7);
            Assert.All(fights, s => Assert.Contains(g.Combat.Enemies, e => e.Id == WorldCombat.EnemyOf(s.RowId!)));
        }
        GroupSave(saves, 2, 15, 154, 101);
        Assert.Equal([6d, 5d], GroupReport(w, 1).CombatGoals!.Select(g => g.Progress));
        GroupSave(saves, 3, 26, 155, 110);
        Assert.Equal([10d, 15d], GroupReport(w, 2).CombatGoals!.Select(g => g.Progress));
        GroupSave(saves, 4, 26, 160, 110);
        Assert.Equal("complete", GroupReport(w, 3).Status);
    }

    [GameDataFact]
    public void Enemy_groups_in_a_list_begin_on_the_handoff_save_and_copy_the_request()
    {
        using var saves = new SequenceSaves();
        GroupSave(saves, 1, 13, 150, 100);
        var w = saves.View;
        string[] enemies = [ListCow, GroupGolbin];
        var req = new WorldPlanRequestDto("sequence", FreeInputs: true, Loadout: new("none", "none", true),
            Sequence: [Have(Coal, 10), FightCow(2), new("kills", Count: 200, Measure: "damage", Enemies: enemies)]);
        var job = w.Start(req);
        enemies[1] = GroupChicken;
        var plan = Wait(w, job);
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(0, plan.Parts![0].Hours);
        Assert.Equal([GroupGolbin, ListCow], plan.Parts[2].Combat!.Enemies!.Select(e => e.Id));
        Assert.Equal(0, saves.Seen(0, 2).KillsDone);
        GroupSave(saves, 2, 17, 200, 125);
        var next = saves.Seen(1, 3);
        Assert.Equal("Golbin or Magic Cow", next.SkillName);
        Assert.Equal(new WorldCombatProgressDto("damage", 200, 0), next.Combat);
        GroupSave(saves, 3, 18, 201, 140);
        var progress = saves.Seen(2, 3);
        Assert.Equal(120, progress.Sequence!.Goals[2].Combat!.Done);
        Assert.Null(progress.KillsDone);
        GroupSave(saves, 4, 18, 205, 140);
        Assert.Equal("complete", saves.Seen(3, 3).Status);
    }

    [GameDataFact]
    public void Enemy_groups_validate_all_members_and_keep_tracking_during_estimates()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("kills", Count: 10, FreeInputs: true, Loadout: new("none", "none", true),
            Enemies: [ListCow, GroupGolbin]);
        var first = Wait(w, w.Start(req));
        Assert.True(first.Reached && first.Tracking, first.OutOfReach);
        var before = w.Track();
        foreach (var invalid in new[] { req with { Enemies = [] }, req with { Enemies = [ListCow, "missing"] },
            req with { Enemy = "" }, req with { SecondFight = new(Count: 3, Enemies: [ListCow, "missing"]) },
            req with { Mode = "goal", Skill = "mining", TargetLevel = 95 },
            new WorldPlanRequestDto("sequence", Sequence: [FightCow(2), FindHides(2) with { Enemies = [ListCow] }]) })
            Assert.Throws<InvalidOperationException>(() => w.Start(invalid));
        var estimate = Wait(w, w.Start(req with { Style = "MelvorBase:Melee" }));
        Assert.True(estimate.Reached, estimate.OutOfReach);
        Assert.False(estimate.Tracking);
        Assert.Contains("Estimate only", estimate.Combat!.TrackingNote);
        var hits = new WorldSequenceGoalDto("kills", Count: 2, Measure: "hits", MinHit: 1, Enemies: req.Enemies);
        var blocked = Wait(w, w.Start(new("sequence", Sequence: [Have(Coal, 99), hits], Blacklist: [Coal])));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Equal(first.Combat!.Enemies, blocked.Parts![1].Combat!.Enemies);
        Assert.Contains("Estimate only", blocked.Parts[1].Combat!.TrackingNote);
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void Enemy_groups_count_every_enemy_even_when_gear_searches_are_limited()
    {
        using var saves = new SequenceSaves();
        string[] ids = [ListCow, GroupChicken, GroupGolbin, "MelvorBase:GolbinScout", "MelvorBase:MindGolbin",
            "MelvorBase:GolbinAmbusher", "MelvorBase:EvilPlant"];
        void Load(int hour) => saves.Load(hour, 94, 40, 1000, 40, combatStats: FormatTests.CombatStatistics(
            new Dictionary<string, double>(), new Dictionary<string, IReadOnlyDictionary<string, double>>
            {
                ["MelvorBase:CombatEnemyKilled"] = ids.ToDictionary(id => id, _ => 40d + hour),
                ["MelvorBase:CombatEvadedEnemy"] = ids.ToDictionary(id => id, _ => 300d + hour),
            }));
        Load(1);
        var w = saves.View;
        var req = new WorldPlanRequestDto("kills", Count: ids.Length, Enemies: ids,
            FreeInputs: true, Loadout: new("none", "none", true));
        var kills = Wait(w, w.Start(req));
        Assert.True(kills.Reached && kills.Tracking, kills.OutOfReach);
        Assert.Equal(4, kills.Combat!.SearchLimit);
        Load(2);
        Assert.Equal("complete", GroupReport(w, 1).Status);
        var evades = Wait(w, w.Start(req with { Enemies = [.. ids.Reverse()], Measure = "evades" }));
        Assert.True(evades.Reached && evades.Tracking, evades.OutOfReach);
        Assert.Equal(5, evades.Combat!.SearchLimit);
        Assert.Equal(kills.Skill, evades.Skill);
        Assert.Equal(kills.Combat.Enemies, evades.Combat.Enemies);
        Load(3);
        Assert.Equal("complete", GroupReport(w, 1).Status);
    }
}
