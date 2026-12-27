// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>The "Next steps" engine API (EVENT_WORLD_MODEL Phase 8) on the live save.</summary>
public partial class WorldViewTests(ITestOutputHelper output)
{
    private static (WorldView View, SaveWatcher Watch) Setup(string? driftLog = null) => Setup(out _, driftLog);

    private static (WorldView View, SaveWatcher Watch) Setup(out PlannerView planner, string? driftLog = null, SaveWatcher? source = null)
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = source ?? TestEnv.Watch();
        var view = new ItemView(lk, watch);
        var enemies = new EnemyView(lk, view);
        var calc = new CalcView(lk, watch);
        view.Calc = calc;
        var combat = new CombatView(lk, enemies, watch);
        var sim = new SimView(lk, watch, combat, enemies) { Calc = calc };
        var mastery = new MasteryView(lk, watch, enemies);
        planner = new PlannerView(lk, watch, calc, view, sim, mastery, combat);
        return (new WorldView(lk, watch, calc, planner, mastery, driftLog), watch);
    }

    private static WorldPlanResultDto Wait(WorldView w, JobStatusDto<WorldPlanResultDto> s)
    {
        var end = DateTime.UtcNow.AddMinutes(2);
        while (!s.Finished && DateTime.UtcNow < end)
        {
            Thread.Sleep(100);
            s = w.Status(s.JobId)!;
        }
        Assert.True(s.Finished, "job did not finish in 2 min");
        Assert.Null(s.Error);
        return s.Result!;
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    [Fact]
    public void Old_saved_questions_keep_the_planning_window_and_ignore_away_hours()
    {
        const string saved = """{"mode":"advance","hours":3,"awayHours":48,"luck":"Cautious","freeInputs":true}""";
        var request = JsonSerializer.Deserialize<WorldPlanRequestDto>(saved, JsonSerializerOptions.Web);
        Assert.Equal(new WorldPlanRequestDto("advance", Hours: 3, Luck: "Cautious", FreeInputs: true), request);
        Assert.DoesNotContain("awayHours", JsonSerializer.Serialize(request, JsonSerializerOptions.Web));
    }

    [SaveFact]
    public void Paired_Guild_requests_follow_both_saved_counters_and_keep_tracking_after_completed_reruns()
    {
        var (world, watch) = Setup();
        using var _ = watch;
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var definitions = new MasteryView(lk, watch, new EnemyView(lk, new ItemView(lk, watch))).CombatTasks();
        var picker = world.CombatTasks().ToDictionary(t => t.Id);
        Assert.All(picker.Values, t => Assert.Null(t.CommonEnemies));
        var request = new WorldPlanRequestDto("task");

        // Use the smallest open linked pair still available on this save, whatever the player is training.
        var linked = picker.Values.Where(t => t.Unavailable is null && t.Measure == "kills" &&
            definitions[t.Id].Counter.Linked is { } prior && picker.TryGetValue(prior.TaskId, out var first) && first.Unavailable is null)
            .OrderBy(t => t.OpenEnemies).ThenBy(t => t.Max - t.Progress).FirstOrDefault();
        if (linked is not null)
        {
            var first = picker[definitions[linked.Id].Counter.Linked!.TaskId];
            var matches = world.CombatTasks(first.Id).ToDictionary(t => t.Id);
            Assert.Null(matches[first.Id].CommonEnemies);
            Assert.True(matches[linked.Id].CommonEnemies > 0);
            var result = Wait(world, world.Start(request with { TaskId = first.Id, SecondTaskId = linked.Id }));
            var pair = Assert.IsType<WorldGuildPairDto>(result.GuildPair);
            Assert.Equal([first, linked], pair.Tasks);
            Assert.Null(result.GuildTask);
            Assert.Null(result.Combat);
            if (result.Reached)
            {
                Assert.True(pair.CanShare && pair.SharedHours > 0);
                Assert.True(result.Tracking);
                var tracking = world.Track();
                Assert.Equal(pair.Tasks, tracking.GuildTasks);
                Assert.Equal(result.Next, tracking.GuildStep);
                Assert.Equal(result.BestHours!.Value, tracking.PlanHours!.Value, 7);
                var fights = result.Stretches.Select(s => s.Fight).OfType<WorldFightDto>().ToList();
                Assert.All(fights, f => Assert.NotNull(f.Loadout));
                foreach (var t in pair.Tasks)
                    Assert.Equal(t.Max - t.Progress, fights.Sum(f => f.GuildAdvances!.GetValueOrDefault(t.Id)), 7);
            }
            else Assert.NotNull(result.OutOfReach);
        }

        var previous = world.Track();
        var completed = definitions.Keys.Where(id => !picker.ContainsKey(id)).Take(2).ToList();
        if (completed.Count == 2)
        {
            var done = Wait(world, world.Start(request with { TaskId = completed[0], SecondTaskId = completed[1] }));
            Assert.True(done.Reached);
            Assert.False(done.Tracking);
            Assert.Equal(0, done.BestHours);
            Assert.Empty(done.Stretches);
            Assert.All(done.GuildPair!.Tasks, task => Assert.Equal(task.Max, task.Progress));
            Assert.Equal(previous, world.Track());
        }
    }

    [SaveFact]
    public void Guild_picker_matches_saved_tasks_and_rerunning_a_completed_task_preserves_tracking()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var guild = new MasteryView(lk, watch, new EnemyView(lk, new ItemView(lk, watch)));
        var definitions = guild.CombatTasks();
        var goals = new MasteryGuild(lk.Data).Analyze(watch.Current!).SelectMany(g => g.Tasks)
            .Where(t => definitions.ContainsKey(t.TaskId)).ToList();
        var open = w.CombatTasks().ToDictionary(t => t.Id);
        Assert.Equal(definitions.Count, goals.Count);
        Assert.Equal(goals.Count(t => !t.GoalComplete), open.Count);
        foreach (var task in goals.Where(t => !t.GoalComplete))
        {
            var option = open[task.TaskId];
            Assert.Equal(task.GoalProgress, option.Progress);
            Assert.Equal(task.GoalMax, option.Max);
        }

        // Which tasks are still available and the gear the player owns both change as they play.
        var pick = open.Values.Where(t => t.Unavailable is null && t.Measure == "kills" && t.Progress > 0)
            .OrderBy(t => t.OpenEnemies).ThenByDescending(t => t.Progress / t.Max).FirstOrDefault();
        if (pick is not null)
        {
            var result = Wait(w, w.Start(new WorldPlanRequestDto("task", TaskId: pick.Id)));
            Assert.Equal(pick, result.GuildTask);
            Assert.Equal(pick.Max - pick.Progress, result.Combat!.Count);
            Assert.Null(result.Combat.TrackingNote);
            if (result.Reached)
            {
                Assert.True(result.Tracking);
                Assert.Equal(new WorldCombatProgressDto(pick.Measure, pick.Max, pick.Progress), w.Track().Combat);
            }
            else Assert.NotNull(result.OutOfReach);
        }

        var previous = w.Track();
        if (goals.FirstOrDefault(t => t.GoalComplete) is { } finished)
        {
            var result = Wait(w, w.Start(new WorldPlanRequestDto("task", TaskId: finished.TaskId)));
            Assert.True(result.Reached);
            Assert.False(result.Tracking);
            Assert.Equal(0, result.BestHours);
            Assert.Equal(0, result.Combat!.Count);
            Assert.Equal(finished.GoalMax, result.GuildTask!.Progress);
            Assert.Empty(result.Stretches);
            Assert.Equal(previous, w.Track());
        }
    }

    [SaveFact]
    public void Goal_plan_answers_next_why_alternatives_and_confidence_and_starts_tracking()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        int level = Melvor.Core.Saves.ExperienceTable.LevelFromXp(new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Live!.Xp["MelvorBase:Thieving"].Value,
            Melvor.Calc.Planning.Planner.LevelCap);
        var r = Wait(w, w.Start(new WorldPlanRequestDto("goal", "thieving", Math.Min(level + 3, 120), Luck: "Cautious")));
        output.WriteLine(JsonSerializer.Serialize(r with { Stretches = r.Stretches.Take(4).ToList() }, Json));
        Assert.True(r.Reached, r.OutOfReach);
        Assert.NotNull(r.Next);
        Assert.True(r.BestHours <= r.BaselineHours + 1e-9);
        Assert.NotEmpty(r.BestWays);
        Assert.NotNull(r.Confidence);
        Assert.True(r.Confidence!.AtLuckHours >= r.Confidence.MedianHours - 1e-9);
        Assert.True(r.Tracking);
        var t = w.Track();
        Assert.True(t.Tracking);
        // The plan UI supplies the verb from Kind, while Following receives
        // a single instruction. A conversion already includes its own verb.
        string instruction = r.Next!.Kind switch
        {
            "buy" or "equip" or "unlock" or "earn" => $"{r.Next.Kind} {r.Next.What}",
            "get" or "run" => r.Next.What,
            "done" => "done",
            _ => throw new InvalidOperationException($"Unexpected next step {r.Next.Kind}"),
        };
        Assert.Equal(instruction, t.Next);
        w.StopTracking();
        Assert.False(w.Track().Tracking);
    }

    [SaveFact]
    public void Advance_plan_ranks_skills_on_reference_goals()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        var goals = w.Goals();
        Assert.NotEmpty(goals);
        var r = Wait(w, w.Start(new WorldPlanRequestDto("advance", Hours: 3)));
        output.WriteLine($"{r.ReferenceGoals!.Count} goals, best {r.SkillName}: saves {r.BestHours:F2} h, next {r.Next?.What}; {r.SearchMs / 1000:F1} s");
        foreach (var s in r.Skills!) output.WriteLine($"  {s.SkillName,-14} {s.SavedHours,6:F2} h  next {s.Next}");
        Assert.NotNull(r.Skill);
        Assert.Equal(r.Skills![0].Skill, r.Skill);
        // The chosen skill's plan is the one followed.
        Assert.True(r.Tracking);
        Assert.Equal(r.Skill, w.Track().Skill);
        // Edited goals: only Woodcutting, 3 levels up.
        var wc = goals.First(g => g.Skill == "woodcutting");
        var only = Wait(w, w.Start(new WorldPlanRequestDto("advance", Hours: 3, Goals: [new WorldRefGoalDto("woodcutting", Math.Floor(wc.Level) - 4)])));
        Assert.Single(only.ReferenceGoals!);
        Assert.Equal("woodcutting", only.Skill);
    }

    [SaveFact]
    public void A_goal_list_plans_each_goal_from_where_the_one_before_ends()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        var one = Wait(w, w.Start(new WorldPlanRequestDto("goal", Skill: "fletching", TargetLevel: null)));
        int fl = one.FromLevel!.Value;
        var r = Wait(w, w.Start(new WorldPlanRequestDto("goal", Skill: "fletching", TargetLevel: fl + 1,
            Then: [new WorldThenDto("woodcutting", 1), new WorldThenDto("mining", 120)])));
        output.WriteLine($"{r.BestHours:F2} h; parts: " + string.Join(", ", r.Parts!.Select(p => $"{p.SkillName} {p.FromLevel}->{p.TargetLevel} at {p.StartHours:F2} for {p.Hours:F2} {p.OutOfReach}")));
        Assert.Equal(3, r.Parts!.Count);
        // Woodcutting 1: already there (0 h). Mining 120 is far, but reachable: the total is the sum of the parts.
        Assert.Equal(0, r.Parts[1].Hours);
        Assert.True(r.Reached);
        Assert.Equal(r.Parts.Sum(p => p.Hours ?? 0), r.BestHours!.Value, 6);
        Assert.Equal(r.Parts[2].StartHours, r.Parts[0].Hours!.Value, 6);
        // One timeline: stretches in order, the last ending at the total.
        Assert.True(r.Stretches.Zip(r.Stretches.Skip(1)).All(p => p.Second.From >= p.First.From - 1e-9));
        Assert.Equal(r.BestHours!.Value, r.Stretches[^1].To, 3);
    }

    [SaveFact]
    public void A_combat_skill_goal_trains_at_the_training_spot()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        var skill = Assert.Single(w.GoalSkills(), s => s.Key == "attack");
        Assert.True(skill.Combat);
        var r = Wait(w, w.Start(new WorldPlanRequestDto("goal", Skill: "attack", TargetLevel: skill.Level + 1)));
        output.WriteLine($"{r.BestHours:F2} h: " + string.Join(", ", r.Stretches.Select(s => $"{s.Name} {s.From:F2}-{s.To:F2}")));
        Assert.True(r.Reached, r.OutOfReach);
        Assert.Contains(r.Stretches, s => s.Kind == "run" && s.RowId == "fight:MelvorBase:Attack");
        Assert.True(r.Tracking);
        var tracked = w.Track();
        Assert.True(tracked.Tracking);
        Assert.Equal("attack", tracked.Skill);
        Assert.Equal(skill.Level + 1, tracked.TargetLevel);
        Assert.Null(tracked.TargetKills);
        Assert.NotNull(tracked.Next);
        Assert.Null(r.Confidence);
        Assert.Equal(r.Next, tracked.CombatStep);
        Assert.Equal(r.BestHours!.Value, tracked.PlanHours!.Value, 7);
        var fights = r.Stretches.Where(s => s.RowId == "fight:MelvorBase:Attack").ToList();
        foreach (var s in fights)
        {
            Assert.NotNull(s.Fight?.Loadout);
            Assert.Empty(s.Fight.Loadout.NotOwned);
            Assert.True(s.Fight.Kills > 0);
            Assert.Equal(s.XpPerHour * (s.To - s.From), Assert.Single(s.Fight.Xp, x => x.Skill.Id == "MelvorBase:Attack").Xp, 5);
        }
        if (r.Next?.Kind == "run" && r.Stretches.First() == fights.First())
        {
            var first = fights[0].Fight!;
            Assert.NotNull(tracked.CombatFight?.Loadout);
            Assert.Equal(first.Loadout!.Equipment, tracked.CombatFight.Loadout.Equipment);
            Assert.Equal(first.Supplies, tracked.CombatFight.Supplies);
            Assert.Equal(first.Kills, tracked.CombatFight.Kills, 7);
        }
        var done = Wait(w, w.Start(new WorldPlanRequestDto("goal", Skill: "attack", TargetLevel: skill.Level)));
        Assert.True(done.Reached);
        Assert.False(done.Tracking);
        Assert.Equal(0, done.Rollouts);
        Assert.Empty(done.Stretches);
        Assert.Equal(tracked.TargetLevel, w.Track().TargetLevel);

        var later = Wait(w, w.Start(new WorldPlanRequestDto("goal", Skill: "attack", TargetLevel: skill.Level,
            Then: [new WorldThenDto("attack", skill.Level + 1)])));
        Assert.True(later.Reached, later.OutOfReach);
        Assert.NotNull(later.Next);
        Assert.NotEqual("done", later.Next.Kind);
        Assert.Null(later.OutOfReach);
        Assert.Equal(0, later.Parts![0].Hours);
        Assert.Equal(later.Parts[1].Hours, later.BestHours);
        Assert.NotEmpty(later.Stretches);
        // The first part is already reached. Follow the first unfinished
        // target and its chosen equipment without replaying the completed leg.
        Assert.True(later.Tracking);
        var resumed = w.Track();
        Assert.Equal(2, resumed.LevelList!.Position);
        Assert.Equal(tracked.TargetLevel, resumed.TargetLevel);
        Assert.Equal(later.BestHours, resumed.PlanHours);
        Assert.Equal(later.Next, resumed.CombatStep);

        // A window can spend less time than it would take to reach the reference. Following
        // still works toward the same XP amount and starts with the proposed setup.
        var window = new WorldPlanRequestDto("advance", Hours: 0.5, CombatSuppliers: true,
            Goals: [new("attack", skill.Level + 1), new("attack", skill.Level)]);
        var advance = Wait(w, w.Start(window));
        Assert.True(advance.Reached, advance.OutOfReach);
        Assert.True(advance.Tracking);
        var reference = Assert.Single(advance.ReferenceGoals!);
        Assert.Equal("attack", reference.Skill);
        Assert.Equal(skill.Level + 1, reference.Level);
        Assert.True(reference.CombatXpPerHour > 0);
        Assert.Equal(advance.BestHours, reference.SavedHours);
        Assert.Equal(reference.SavedHours!.Value, reference.CreditedXp!.Value / reference.CombatXpPerHour.Value, 7);
        var xp = advance.Stretches.Where(s => s.Fight is not null).SelectMany(s => s.Fight!.Xp)
            .Where(x => x.Skill.Id == "MelvorBase:Attack").Sum(x => x.Xp);
        Assert.Equal(xp, reference.CreditedXp.Value, 5);
        Assert.InRange(advance.Stretches[^1].To, 0, window.Hours!.Value + 1e-8);
        var following = w.Track();
        Assert.Equal(advance.Next!.What, following.CombatStep!.What);
        Assert.Equal(reference.Level, following.ReferenceLevel);
        Assert.Equal(reference.Level, following.TargetLevel!.Value);

        // Completed, empty and invalid comparisons leave the current plan intact.
        var reached = Wait(w, w.Start(window with { Goals = [new("attack", skill.Level)] }));
        Assert.False(reached.Reached);
        Assert.False(reached.Tracking);
        Assert.Equal(0, reached.Rollouts);
        Assert.Contains("already reached", reached.OutOfReach);
        Assert.Throws<InvalidOperationException>(() => w.Start(window with { Goals = [] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(window with { Goals = [new("missing", 80)] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(window with { Goals = [new("attack", 121)] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(window with { Hours = double.PositiveInfinity }));
        Assert.Equal(following.ReferenceLevel, w.Track().ReferenceLevel);
    }

    [SaveFact]
    public void A_drop_goal_lists_combat_loot_and_follows_new_drops_with_the_current_setup()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        const string bone = "MelvorBase:Bone";
        var item = Assert.Single(w.DropItems(), i => i.Id == bone);
        Assert.Throws<InvalidOperationException>(() => w.Start(new WorldPlanRequestDto("drops", Item: "MelvorBase:Unknown", Quantity: 1)));
        Assert.Throws<InvalidOperationException>(() => w.Start(new WorldPlanRequestDto("drops", Item: bone, Quantity: 0)));
        Assert.Throws<InvalidOperationException>(() => w.Start(new WorldPlanRequestDto("drops", Quantity: 1)));
        var r = Wait(w, w.Start(new WorldPlanRequestDto("drops", Item: bone, Quantity: 150, FreeInputs: true)));
        Assert.True(r.Reached, r.OutOfReach);
        Assert.Equal("drops", r.Mode);
        Assert.Equal(150, r.Quantity);
        Assert.Null(r.Kills);
        Assert.Null(r.Confidence);
        Assert.Equal(item.Name, r.SkillName);
        Assert.NotEmpty(r.BestWays);
        var loot = r.Stretches.Select(s => s.Loot).OfType<WorldLootDto>().ToList();
        Assert.Equal(150, loot.Sum(s => s.Target.Quantity), 6);
        Assert.All(loot, s =>
        {
            Assert.Equal(bone, s.Target.Item.Id);
            Assert.True(s.Kills > 0);
            Assert.DoesNotContain(s.OtherDrops, d => d.Item.Id == bone);
            Assert.Contains(s.Xp, x => x.Skill.Id == "MelvorBase:Hitpoints" && x.Xp > 0);
        });
        Assert.True(r.Tracking);
        var tracked = w.Track();
        Assert.True(tracked.Tracking);
        Assert.Equal(item.Name, tracked.SkillName);
        Assert.Null(tracked.TargetLevel);
        Assert.Null(tracked.TargetKills);
        Assert.Equal(150, tracked.TargetDrops);
        Assert.Equal(0, tracked.DropsDone);
        Assert.Equal(r.Next!.What, tracked.Next);
        Assert.Equal(r.BestHours!.Value, tracked.PlanHours!.Value, 6);
    }

    [SaveFact]
    public void Manual_pairs_follow_both_goals_and_an_estimate_keeps_the_tracked_pair()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        const string enemy = "MelvorBase:Golbin";
        var second = new WorldEnemyRequestDto(enemy, "damage", 400);
        var req = new WorldPlanRequestDto("kills", Enemy: enemy, Count: 10, SecondFight: second);
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached, result.OutOfReach);
        Assert.True(result.Tracking);
        var pair = Assert.IsType<WorldCombatPairDto>(result.CombatPair);
        Assert.Null(result.GuildPair);
        Assert.Null(result.Combat);
        Assert.True(pair.CanShare && pair.SharedHours > 0);
        var fights = result.Stretches.Select(s => s.Fight).OfType<WorldFightDto>().ToList();
        Assert.Equal(20, fights.Sum(f => f.Kills), 6);
        Assert.All(fights, f => Assert.Null(f.GuildAdvances));
        foreach (var g in pair.Goals)
        {
            Assert.Equal(0, g.Progress);
            Assert.Equal(g.Max, fights.Sum(f => f.CombatAdvances!.GetValueOrDefault(g.Id)), 7);
        }
        var tracked = w.Track();
        Assert.Equal(pair.Goals, tracked.CombatGoals);
        Assert.Null(tracked.GuildTasks);
        Assert.Equal(result.Next, tracked.CombatStep);
        Assert.Equal(result.BestHours!.Value, tracked.PlanHours!.Value, 7);
        Assert.Contains("Goal 1", result.Next!.Until);
        Assert.NotNull(tracked.CombatFight!.Loadout);

        var estimate = Wait(w, w.Start(req with { SecondFight = new WorldEnemyRequestDto(enemy, "hits", 10, 1) }));
        Assert.True(estimate.Reached, estimate.OutOfReach);
        Assert.False(estimate.Tracking);
        Assert.NotNull(estimate.CombatPair!.Goals[1].Combat!.TrackingNote);
        Assert.Equal(pair.Goals, w.Track().CombatGoals);
    }

    [SaveFact]
    public void A_damage_plan_follows_the_save_and_a_hit_estimate_does_not_replace_it()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        const string enemy = "MelvorBase:Golbin";
        var req = new WorldPlanRequestDto("kills", Enemy: enemy, Measure: "damage", Count: 1111);
        var damage = Wait(w, w.Start(req));
        Assert.True(damage.Reached, damage.OutOfReach);
        Assert.True(damage.Tracking);
        Assert.Null(damage.Confidence);
        Assert.Null(damage.Kills);
        Assert.Equal("damage", damage.Combat!.Measure);
        var fights = damage.Stretches.Select(s => s.Fight).OfType<WorldFightDto>().ToList();
        Assert.Equal(1111, fights.Sum(f => f.Progress), 6);
        Assert.Equal(1111.0 / 20, fights.Sum(f => f.Kills), 6);
        Assert.All(fights, f => Assert.NotNull(f.Loadout));
        var expected = new WorldCombatProgressDto("damage", 1111, 0);
        var current = w.Track();
        Assert.Equal(expected, current.Combat);
        Assert.Equal(damage.Next, current.CombatStep);
        Assert.NotNull(current.CombatFight!.Loadout);
        Assert.Contains(current.CombatFight.Loadout.Stance.Name, current.CombatStep!.What);
        Assert.Equal(fights[0].Progress, current.CombatFight.Progress, 7);
        Assert.Null(current.TargetKills);
        var hits = Wait(w, w.Start(req with { Measure = "hits", MinHit = 1, Count = 5 }));
        Assert.True(hits.Reached, hits.OutOfReach);
        Assert.False(hits.Tracking);
        Assert.NotNull(hits.Combat!.TrackingNote);
        Assert.Equal(5, hits.Stretches.Sum(s => s.Fight?.Progress ?? 0), 6);
        Assert.Equal(expected, w.Track().Combat);
        var impossible = Wait(w, w.Start(req with { Measure = "hits", MinHit = 21, Count = 5 }));
        Assert.False(impossible.Reached);
        Assert.Contains("21 HP", impossible.OutOfReach);
        Assert.Equal(expected, w.Track().Combat);
    }

    [SaveFact]
    public void A_kill_goal_fights_the_enemy_until_the_kills_are_done()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        var r = Wait(w, w.Start(new WorldPlanRequestDto("kills", Enemy: "MelvorBase:Golbin", Kills: 100)));
        output.WriteLine($"{r.BestHours:F3} h: " + string.Join(", ", r.Stretches.Select(s => $"{s.Name} {s.From:F2}-{s.To:F2}")));
        Assert.True(r.Reached, r.OutOfReach);
        Assert.Equal(100, r.Kills);
        Assert.Contains(r.Stretches, s => s.Kind == "run" && s.RowId == "enemy:MelvorBase:Golbin");
        Assert.True(r.Tracking);
        var tracked = w.Track();
        Assert.True(tracked.Tracking);
        Assert.Equal(r.SkillName, tracked.SkillName);
        Assert.Null(tracked.TargetLevel);
        Assert.Equal(100, tracked.TargetKills);
        Assert.Equal(0, tracked.KillsDone);
        Assert.Equal(r.BestHours!.Value, tracked.PlanHours!.Value, 6);
        Assert.Throws<InvalidOperationException>(() => w.Start(new WorldPlanRequestDto("kills", Enemy: "MelvorBase:NoSuchEnemy", Kills: 1)));
    }

    [SaveFact]
    public void Slayer_requests_start_at_the_saved_assignment_and_an_already_met_target_preserves_tracking()
    {
        var (world, watch) = Setup();
        using var _ = watch;
        var current = watch.Current!;
        var list = world.SlayerAssignments();
        Assert.Equal(current.Header.SlayerCoins, list.Coins);
        var tasks = Melvor.Core.Saves.SlayerReader.ReadSlayerTasks(current);
        foreach (var a in list.Assignments)
        {
            var t = tasks.Single(t => t.MasterId == a.Master.Id);
            Assert.Equal(t.EnemyId, a.Enemy?.Id);
            Assert.Equal(t.Length - t.Progress, a.Length - a.Progress);
            Assert.Equal(t.Extended, a.Extended);
            Assert.Equal(t.AutoSlayer, a.AutoSlayer);
            Assert.DoesNotContain(a.Draws, d => t.BlockedEnemies.Contains(d.Enemy.Id));
            if (a.Draws.Count > 0) Assert.Equal(1, a.Draws.Sum(d => d.Chance), 9);
        }
        Assert.Throws<InvalidOperationException>(() => world.Start(new("slayer", MasterId: "unknown")));
        var pick = list.Assignments.Where(a => !a.Locked).MinBy(a => a.Length - a.Progress);
        if (pick is null) return;
        var req = new WorldPlanRequestDto("slayer", MasterId: pick.Master.Id, Count: 1, Measure: "tasks");
        foreach (var bad in new[] { req with { Count = 0 }, req with { Measure = "level" }, req with { Measure = "damage" },
            req with { TaskId = "other" }, req with { Enemy = pick.Enemy?.Id }, req with { Mode = "task" } })
            Assert.Throws<InvalidOperationException>(() => world.Start(bad));
        var answer = Wait(world, world.Start(req));
        var plan = Assert.IsType<WorldSlayerPlanDto>(answer.Slayer);
        Assert.Equal(pick.Completed + 1, plan.Status.Target);
        Assert.Equal(list.Coins, plan.Status.Coins);
        Assert.Equal(pick.Enemy?.Id, plan.Status.Assignment.Enemy?.Id);
        if (answer.Reached)
        {
            Assert.True(answer.Tracking);
            Assert.True(plan.CoinsGained > 0);
            Assert.True(plan.XpGained > 0);
            Assert.Equal(plan.CoinsGained, answer.Stretches.Sum(s => s.Fight?.Slayer?.Coins ?? 0), 6);
            Assert.True(plan.Kills <= pick.Length - pick.Progress + 1e-7);
            Assert.Equal(pick.Progress, world.Track().Slayer!.Assignment.Progress);
            Assert.Equal(pick.Master.Id, world.Track().Slayer!.Assignment.Master.Id);
            Assert.Equal(answer.BestHours, world.Track().PlanHours);
        }
        var previous = world.Track();
        var done = Wait(world, world.Start(req with { Measure = "level", Count = null, TargetLevel = list.Level }));
        Assert.True(done.Reached);
        Assert.Equal(0d, done.BestHours);
        Assert.False(done.Tracking);
        Assert.Equal(previous, world.Track());
        Assert.DoesNotContain("Infinity", JsonSerializer.Serialize(answer, JsonSerializerOptions.Web));
    }

    [SaveFact]
    public void Named_actions_and_item_quantities_use_different_units_and_keep_the_previous_tracker_on_invalid_requests()
    {
        var (world, watch) = Setup();
        using var _ = watch;
        const string stone = "MelvorBase:Stone";
        var action = new WorldPlanRequestDto("actions", "mining", Rows: [stone], Count: 25, FreeInputs: true);
        foreach (var bad in new[]
        {
            action with { Rows = [] }, action with { Rows = [" "] }, action with { Skill = "attack" },
            action with { Count = 0 }, action with { Count = null }, action with { SecondTaskId = "bad" },
            action with { Then = [new WorldThenDto("mining", 2)] },
            new WorldPlanRequestDto("item", Item: "MelvorBase:Missing", Quantity: 10),
            new WorldPlanRequestDto("item", Item: stone, Quantity: 0), new WorldPlanRequestDto("item", Quantity: 1),
        })
            Assert.Throws<InvalidOperationException>(() => world.Start(bad));

        var plan = Wait(world, world.Start(action));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.Equal(25, plan.Production!.Target);
        Assert.NotNull(plan.Production.TrackingNote);
        var work = plan.Stretches.Where(s => s.Production?.Main == true).ToList();
        Assert.All(work, step => Assert.Equal(stone, step.RowId));
        Assert.Equal(25, work.Sum(step => step.Production!.Actions), 8);
        Assert.Equal(plan.Production, world.Track().Production);
        Assert.Equal(plan.BestHours!.Value, world.Track().PlanHours!.Value, 7);

        var item = new WorldPlanRequestDto("item", Item: stone, Quantity: 25, FromScratch: true);
        var gain = Wait(world, world.Start(item));
        Assert.True(gain.Tracking && gain.Reached, gain.OutOfReach);
        Assert.Equal(stone, gain.Production!.Item);
        Assert.Equal(0, gain.Production.Done);
        Assert.True(gain.Stretches.Sum(s => s.Production?.Products.Where(p => p.Item.Id == stone).Sum(p => p.Quantity) ?? 0) >= 25 - 1e-8);
        Assert.Equal(gain.Production, world.Track().Production);
        Assert.Equal(gain.BestHours!.Value, world.Track().PlanHours!.Value, 7);

        var bank = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Live!.Bank;
        if (bank.FirstOrDefault(e => e.Value.Value >= 1 && TestEnv.Data.Get("Item", e.Key) is not null).Key is { } held)
        {
            var enough = Wait(world, world.Start(item with { Item = held, Quantity = 1, FromScratch = false }));
            Assert.True(enough.Reached);
            Assert.Equal(0, enough.BestHours);
            Assert.False(enough.Tracking);
            Assert.Empty(enough.Stretches);
            Assert.Equal(gain.Production, world.Track().Production);
        }
    }

    [SaveFact]
    public void Planner_and_world_require_lockpicks_except_for_the_equipped_keys_own_chest()
    {
        var (_, watch) = Setup(out var planner);
        using var lifetime = watch;
        const string thieving = "MelvorBase:Thieving", pick = "MelvorBase:Lockpick";
        var high = new Flow(ExperienceTable.XpForLevel(99));
        var world = new WorldSnapshot { Xp = WorldSnapshot.Empty<Flow>().Add(thieving, high).Add("MelvorBase:Hunting", high) };
        string[] chests = ["Thug", "Ranchers", "Bank", "Beast"];
        foreach (var tool in chests.Select(c => "MelvorBase:" + c + "ChestKey").Append(pick).Append(null))
        {
            var s = world.WithToolbelt(thieving, new Dictionary<string, string?> { ["MelvorBase:ThievingTool"] = tool });
            var rows = planner.RatesFor(s, new PlanRequestDto([])).Rows("thieving", s.XpNow());
            foreach (string chest in chests)
            {
                var row = Assert.Single(rows, r => r.RowId == "MelvorBase:Locked" + chest + "Chest");
                Assert.True(row.Unlocked, row.Name);
                if (tool == "MelvorBase:" + chest + "ChestKey") Assert.False(row.Costs.ContainsKey(pick));
                else Assert.True(row.Costs.GetValueOrDefault(pick) >= row.ActionsPerHour - 1e-8, row.Name);
            }
        }
    }

    [GameDataFact]
    public void Prayer_combat_loot_imports_the_saved_count_and_preserves_tracking_on_a_completed_rerun()
    {
        const string bone = "MelvorBase:Bone", logs = "MelvorBase:BlessedLog", id = "MelvorBase:PrayerTask101";
        var stats = new Dictionary<string, double> { [bone] = 241, [logs] = 3010 };
        using var watch = SyntheticPlanner(out _, FormatTests.SyntheticSave(combatLoot: stats));
        var (w, _) = Setup(out _, source: watch);
        var option = Assert.Single(w.SkillTasks(), t => t.Id == id);
        Assert.Equal(241, option.Progress);
        Assert.Equal(bone, option.CombatItem!.Id);
        var req = new WorldPlanRequestDto("skilltask", TaskId: id, FreeInputs: true);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached, plan.OutOfReach);
        Assert.Equal("skilltask", plan.Mode);
        Assert.Equal(option, plan.Production!.Guild);
        Assert.Equal(9, plan.Quantity);
        Assert.NotEmpty(plan.Stretches);
        Assert.True(plan.Stretches.Sum(s => s.Loot?.Target.Quantity ?? 0) >= 9);
        Assert.True(plan.Tracking);
        var previous = w.Track();
        Assert.Equal(9, previous.TargetDrops);
        Assert.Equal(0, previous.DropsDone);
        Assert.Equal(241, previous.Production!.Done);
        Assert.Equal(250, previous.Production.Target);
        Assert.Equal(plan.BestHours!.Value, previous.PlanHours!.Value, 6);
        var done = Wait(w, w.Start(req with { TaskId = "MelvorBase:PrayerTask113" }));
        Assert.True(done.Reached);
        Assert.False(done.Tracking);
        Assert.Empty(done.Stretches);
        Assert.Equal(3000, done.Production!.Done);
        Assert.Equal(previous, w.Track());
    }

    private static SaveWatcher SyntheticPlanner(out PlannerView planner, byte[]? save = null)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, save ?? FormatTests.SyntheticSave());
            var watch = new SaveWatcher(() => path);
            try
            {
                watch.Poll();
                Assert.NotNull(watch.Current);
                Setup(out planner, source: watch);
                return watch;
            }
            catch { watch.Dispose(); throw; }
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Plans_fund_the_selected_food_and_only_replay_applies_the_bank_check_to_rates()
    {
        const string skill = "MelvorBase:Thieving", food = "MelvorBase:CodSushi", id = "MelvorBase:StoneMason";
        using var watch = SyntheticPlanner(out var planner);
        var plan = new WorldPlanRates(planner, new PlanRequestDto([]));
        var replay = new WorldPlanRates(planner, new PlanRequestDto([]), skill);
        var empty = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(skill, new Flow(ExperienceTable.XpForLevel(78))),
            Food = WorldSnapshot.Empty<string>().Add(skill, food),
        };
        var fed = empty with { Bank = empty.Bank.Add(food, new Flow(34)) };
        var bare = replay.Rows(empty, "thieving").Single(r => r.RowId == id);
        var full = replay.Rows(fed, "thieving").Single(r => r.RowId == id);
        Assert.True(full.ActionsPerHour > bare.ActionsPerHour);
        Assert.Equal(bare.ActionsPerHour, replay.Rows(empty, "thieving").Single(r => r.RowId == id).ActionsPerHour);
        var charge = plan.Rows(empty, "thieving").Single(r => r.RowId == id);
        Assert.Equal(full.ActionsPerHour, charge.ActionsPerHour);
        Assert.Equal(food, charge.Meal?.Item);
        Assert.True(charge.Costs[food] > 0);
        Assert.Equal(charge.ActionsPerHour, plan.Rows(fed, "thieving").Single(r => r.RowId == id).ActionsPerHour);
        Assert.Equal(1, plan.Contexts);
        // Replay uses actual stock even with no active Aurora.
        var end = empty with { Time = empty.Time.AddHours(2 / charge.Costs[food]) };
        var none = ProgressCheck.Of(empty, end, plan, "thieving", id, null)!;
        Assert.All(none.Run.Stretches, s => Assert.DoesNotContain(food, s.Costs));
        Assert.Contains(none.Run.Stretches, s => s.Running);
        var one = empty with { Bank = empty.Bank.Add(food, new Flow(1)) };
        var last = ProgressCheck.Of(one, end, plan, "thieving", id, null)!;
        Assert.Equal(1, last.Run.Stretches.Sum(s => s.Costs.GetValueOrDefault(food)), 7);
        Assert.DoesNotContain(food, last.Run.Stretches[^1].Costs);
        Assert.True(last.Run.Stretches[^1].Running);
        Assert.Empty(last.Stops);

        var safe = plan.Rows(empty, "thieving").Where(r => r.RowId == "MelvorBase:Citizen").ToList();
        Assert.Contains(safe, r => r.Meal?.KeepOne == true && !r.Costs.ContainsKey(food));
        Assert.Contains(safe, r => r.Meal is null && r.Thieving?.SuccessChance == 1);
    }

    [SaveFact]
    public void Skilling_guild_tasks_match_the_save_and_follow_the_imported_id()
    {
        var (w, watch) = Setup();
        using var subscription = watch;
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var mastery = new MasteryView(lk, watch, new EnemyView(lk, new ItemView(lk, watch)));
        var skills = CalcView.SkillKeys.Select(s => s.Entity).ToHashSet();
        var save = watch.Current!;
        var pets = save.ReadUnlockedPets();
        var actual = new MasteryGuild(lk.Data).Analyze(save, new PlayerState(save, lk.Data))
            .Where(s => skills.Contains(s.Skill)).SelectMany(s => s.Tasks).ToList();
        var tasks = w.SkillTasks().Where(t => !t.Combat).ToDictionary(t => t.Id);
        Assert.Equal(actual.Count(t => t.Complete != true), tasks.Count);
        foreach (var t in actual.Where(t => t.Complete != true))
        {
            var option = tasks[t.TaskId];
            Assert.Equal(t.BasePoints, option.Points);
            if (option.Unavailable is not null) continue;
            if (option.Pet is { } pet)
            {
                // The save stores an unlock flag. Only the displayed task
                // progress turns that condition into a count out of one.
                Assert.True(t.HasCondition);
                Assert.False(t.HasTrigger);
                Assert.Null(t.ConditionMax);
                Assert.Equal(pets.Contains(pet.Id), t.ConditionMet);
                Assert.Equal(1, option.Max);
                Assert.Equal(t.ConditionMet == true ? 1 : 0, option.Progress);
                Assert.Null(option.EquipItem);
                continue;
            }
            Assert.Equal(t.HasTrigger ? 1 : t.GoalMax ?? t.ConditionMax, option.Max);
            Assert.Equal(t.HasTrigger ? t.TriggerMet ? 1 : 0 : Math.Min(option.Max, t.GoalProgress ?? t.ConditionProgress ?? 0), option.Progress);
            Assert.Equal(t.HasTrigger, option.EquipItem is not null || option.HerdSize is not null);
            if (option.HerdSize is { } size)
            {
                Assert.Null(option.EquipItem);
                var trigger = lk.Data.Get("MasteryGuildTask", t.TaskId)!.Json.GetProperty("TriggerGoal");
                Assert.Equal("MelvorBase:RanchingSameAnimalCount", trigger.GetProperty("Type").GetString());
                Assert.Equal(size, trigger.GetProperty("Data").GetProperty("MinimumCount").GetInt32());
                Assert.Equal(option.Animal!.Id, trigger.GetProperty("Data").GetProperty("Animal").GetString());
            }
        }

        // Entries and equipment move as the player plays. Exercise a reachable
        // task when one is available, without assuming the account is training it.
        var pick = tasks.Values.Where(t => t.Unavailable is null && t.Setup is null && t.Unit is "catches" or "actions")
            .OrderBy(t => t.Key == "fishing" ? 0 : 1).ThenBy(t => t.Max - t.Progress).FirstOrDefault();
        if (pick is not null)
        {
            var detail = w.WithTaskLinks(mastery.Detail(pick.Skill.Id)!);
            Assert.Equal("skilltask", detail.Tasks.Single(t => t.Id == pick.Id).WorldMode);
            var result = Wait(w, w.Start(new WorldPlanRequestDto("skilltask", TaskId: pick.Id, FreeInputs: true)));
            Assert.True(result.Reached, result.OutOfReach);
            Assert.True(result.Tracking);
            Assert.Equal(pick, result.Production!.Guild);
            Assert.True(result.Stretches.Sum(s => s.Production?.TaskProgress ?? 0) >= pick.Max - pick.Progress - 1e-6);
            Assert.Equal(pick, w.Track().Production!.Guild);
            Assert.Equal(result.BestHours!.Value, w.Track().PlanHours!.Value, 6);
            _ = JsonSerializer.Serialize(result);
        }
        var previous = w.Track();
        if (actual.FirstOrDefault(t => t.Complete is true && t.HasGoal) is { } finished)
        {
            var done = Wait(w, w.Start(new WorldPlanRequestDto("skilltask", TaskId: finished.TaskId)));
            Assert.True(done.Reached);
            Assert.False(done.Tracking);
            Assert.Equal(0, done.BestHours);
            Assert.Equal(finished.GoalMax, done.Production!.Done);
            Assert.Empty(done.Stretches);
            Assert.Equal(previous, w.Track());
        }
    }

    [Fact]
    public void The_first_step_ends_on_its_own_technique_level_even_when_a_later_unlock_is_a_decision()
    {
        static TimedEvent At(double h, WorldEvent e) => new(h, e, new HashSet<WorldInput>());
        var technique = new TechniqueLevelUp("evading", 35);
        var unlocked = new LevelUp("agility", 87, ["next"]);
        var goal = new GoalReached("all");
        TimedEvent[] events =
        [
            At(0.5, new LevelUp("agility", 86, [])), At(0.75, technique), At(2, unlocked),
            At(3, new TechniqueLevelUp("jumping", 35)), At(3, goal),
        ];
        Assert.Null(WorldView.StepEnd(events, 0.6));
        Assert.Same(technique, WorldView.StepEnd(events, 0.75));
        Assert.Same(unlocked, WorldView.StepEnd(events, 2));
        Assert.Same(goal, WorldView.StepEnd(events, 3));
    }

    [GameDataFact]
    public void Replaying_a_hunt_uses_the_saved_trap_and_bait_then_continues_when_the_last_bait_is_spent()
    {
        const string key = "hunting", skill = "MelvorBase:Hunting", basic = "MelvorBase:BasicSnare",
            better = "MelvorBase:ReinforcedSnare", bait = "MelvorBase:SeedBait", chicken = "MelvorBase:WildChicken";
        using var watch = SyntheticPlanner(out var planner);
        var plan = new WorldPlanRates(planner, new PlanRequestDto([]));
        var world = new WorldSnapshot
        {
            Time = DateTime.UnixEpoch,
            Xp = WorldSnapshot.Empty<Flow>().Add(skill, new Flow(ExperienceTable.XpForLevel(99))),
            Bank = WorldSnapshot.Empty<Flow>().Add(bait, new Flow(4)).Add(basic, new Flow(50)).Add(better, new Flow(50)),
        };
        var save = SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticHunt(true, false, true, true)));
        var obs = Observation.Of(save, world, plan, [key]);
        Assert.Equal(chicken, obs.RowId);
        var hunt = Assert.IsType<HuntingActivity>(obs.Hunt);
        var saved = plan.ForObservation(skill, hunt);
        var row = saved.Rows(world, key).Single(r => r.RowId == chicken);
        Assert.True(row.Costs[bait] > 0);
        Assert.True(row.Costs[basic] > 0);
        Assert.DoesNotContain(better, row.Costs);
        var swapped = saved.Rows(world with { Bank = world.Bank.Remove(basic) }, key).Single(r => r.RowId == chicken);
        Assert.Contains(better, swapped.Costs);
        var fixedTrap = plan.ForObservation(skill, hunt with { AutoSwap = false });
        Assert.Contains(basic, fixedTrap.Rows(world with { Bank = world.Bank.Remove(basic) }, key).Single(r => r.RowId == chicken).Costs);

        var to = world with { Time = world.Time.AddHours(8 / row.Costs[bait]) };
        var check = ProgressCheck.Of(world, to, plan, key, chicken, null, hunt: hunt)!;
        Assert.Empty(check.Stops);
        Assert.Equal(4, check.Run.Stretches.Sum(s => s.Costs.GetValueOrDefault(bait)), 7);
        Assert.True(check.Run.Stretches[^1].Running);
        Assert.DoesNotContain(bait, check.Run.Stretches[^1].Costs);
        var plannedBait = new WorldPlanRates(planner, new PlanRequestDto([]), preferredBait: true);
        Assert.Contains(bait, plannedBait.Rows(world, key).Single(r => r.RowId == chicken).Costs.Keys);
        var off = ProgressCheck.Of(world, to, plannedBait, key, chicken, null, hunt: hunt with { UseBait = false })!;
        Assert.All(off.Run.Stretches, s => Assert.DoesNotContain(bait, s.Costs));
    }

    [GameDataFact]
    public void Equipment_tasks_wait_for_the_Guild_event_and_leave_the_tracker_alone_on_completed_or_locked_reruns()
    {
        const string amulet = "MelvorBase:AmuletOfMelee", id = "MelvorBase:AttackTask144";
        const string completed = "MelvorBase:RangedTask157", locked = "MelvorBase:SlayerTask99";
        using var watch = SyntheticPlanner(out _, FormatTests.SyntheticSave(version: 34,
            bankItems: new Dictionary<string, int> { [amulet] = 1, ["MelvorBase:BasicSlayerGauntlet"] = 1 },
            triggered: new Dictionary<string, string[]> { ["MelvorBase:Ranged"] = [completed] }));
        var (w, _) = Setup(out _, source: watch);
        var tasks = w.SkillTasks();
        var entry = Assert.Single(tasks, t => t.Id == id);
        Assert.Equal(amulet, entry.EquipItem!.Id);
        Assert.Contains("Amulet of Melee", entry.Setup);
        Assert.DoesNotContain(tasks, t => t.Id == completed);
        var req = new WorldPlanRequestDto("skilltask", TaskId: id, CombatSuppliers: true);
        var r = Wait(w, w.Start(req));
        Assert.True(r.Reached, r.OutOfReach);
        Assert.True(r.Tracking);
        Assert.Equal(0, r.BestHours);
        Assert.Equal("equip", r.Next!.Kind);
        Assert.Equal(entry, r.Production!.Guild);
        var final = Assert.Single(r.Stretches);
        Assert.Equal("equip", final.Kind);
        Assert.Equal(amulet, final.RowId);
        var following = w.Track();
        Assert.Equal("ready to equip", following.Status);
        Assert.Equal(0, following.Production!.Done);
        Assert.Equal(final.Name, following.Next);
        Assert.Equal(0, following.PlanHours);
        var already = Wait(w, w.Start(req with { TaskId = completed }));
        Assert.True(already.Reached);
        Assert.Equal(1, already.Production!.Guild!.Progress);
        Assert.Equal("done", already.Next!.Kind);
        Assert.False(already.Tracking);
        Assert.Equal(following, w.Track());
        var needs = Wait(w, w.Start(req with { TaskId = locked }));
        Assert.False(needs.Reached);
        Assert.Contains("Slayer 20", needs.OutOfReach);
        Assert.False(needs.Tracking);
        Assert.Equal(following, w.Track());
    }

    [GameDataFact]
    public void Toolbelt_task_uses_the_item_upgrade_then_requires_the_actual_equip()
    {
        const string key = "MelvorBase:ThugChestKey";
        using var watch = SyntheticPlanner(out _, FormatTests.SyntheticSave(version: 34,
            bankItems: new Dictionary<string, int> { [key + "HalfA"] = 1, [key + "HalfB"] = 1 }));
        var (w, _) = Setup(out _, source: watch);
        var result = Wait(w, w.Start(new("skilltask", TaskId: "MelvorBase:ThievingTask92")));
        Assert.True(result.Reached, result.OutOfReach);
        Assert.True(result.Tracking);
        Assert.Equal(0, result.BestHours);
        Assert.Equal("get", result.Next!.Kind);
        Assert.Equal(["get", "equip"], result.Stretches.Select(s => s.Kind));
        var upgrade = result.Stretches[0].Production!;
        Assert.Equal(2, upgrade.Supplies.Count);
        Assert.Equal(key, Assert.Single(upgrade.Products).Item.Id);
        Assert.Contains("Thieving toolbelt", result.Stretches[1].Name);
        var track = w.Track();
        Assert.Equal(result.Next.What, track.Next);
        Assert.Equal(0, track.Production!.Done);
        Assert.Equal("on plan", track.Status);
    }

    [GameDataFact]
    public void Equipment_sources_explain_locked_key_halves_and_dungeon_rewards()
    {
        using var watch = SyntheticPlanner(out _);
        var (w, _) = Setup(out _, source: watch);
        var locked = Wait(w, w.Start(new("skilltask", TaskId: "MelvorBase:ThievingTask151")));
        Assert.False(locked.Reached);
        Assert.Contains("Hunter needs Thieving 94", locked.OutOfReach);
        Assert.Contains("Locked Beast Chest needs Thieving 90", locked.OutOfReach);
        Assert.False(w.Track().Tracking);

        var staff = new WorldPlanRequestDto("item", Item: "MelvorBase:HypnosisStaff", Quantity: 1);
        var paid = Wait(w, w.Start(staff));
        Assert.False(paid.Reached);
        Assert.Contains("Glowsquid Chest", paid.OutOfReach);
        Assert.Contains("Glowsquid Caverns", paid.OutOfReach);
        var free = Wait(w, w.Start(staff with { FreeInputs = true }));
        Assert.True(free.Reached, free.OutOfReach);
        Assert.Equal("get", free.Next!.Kind);
        Assert.Equal(0, free.BestHours);
    }

    [GameDataFact]
    public void Following_a_Guild_key_reads_the_same_character_across_assembly_and_equip()
    {
        const string key = "MelvorBase:ThugChestKey", id = "MelvorBase:ThievingTask92";
        var character = Guid.NewGuid();
        var start = new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minutes, Dictionary<string, int>? items, bool met = false)
        {
            var time = start.AddMinutes(minutes);
            var flags = met ? new Dictionary<string, string[]> { ["MelvorBase:Thieving"] = [id] } : null;
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, bankItems: items, triggered: flags,
                character: character, timestamp: time));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, new() { [key + "HalfA"] = 1, [key + "HalfB"] = 1 });
            var (w, _) = Setup(out _, source: watch);
            var r = Wait(w, w.Start(new("skilltask", TaskId: id)));
            Assert.True(r.Tracking);
            Assert.Equal("on plan", w.Track().Status);
            Load(1, new() { [key] = 1 });
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(10)));
            var held = w.Track();
            Assert.Equal("ready to equip", held.Status);
            Assert.Equal(0, held.Production!.Guild!.Progress);
            Assert.Equal(r.Stretches.Last().Name, held.Next);
            var afterAssembly = w.TrackWithRoute().Remaining!;
            Assert.Equal("equip", afterAssembly.Next!.Kind);
            Assert.Equal(held.Next, Assert.Single(afterAssembly.Stretches).Name);
            Assert.Empty(afterAssembly.Ledger.Materials);
            Load(2, null, met: true);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 2, TimeSpan.FromSeconds(10)));
            var done = w.Track();
            Assert.Equal("complete", done.Status);
            Assert.Equal(1, done.Production!.Guild!.Progress);
            Assert.Equal(1, done.Production.Done);
            Assert.Equal("done", done.Next);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Following_the_Astrology_Guild_waits_for_the_saved_unlock_even_when_the_study_time_is_zero()
    {
        const string id = "MelvorBase:AstrologyTask19";
        var character = Guid.NewGuid();
        var start = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, ConstellationNodes saved)
        {
            var time = start.AddHours(hour);
            File.WriteAllBytes(path, FormatTests.SyntheticAstrology(character, time, saved));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, new([], [], 11.5));
            var (w, _) = Setup(out var planner, source: watch);
            var entry = Assert.Single(w.SkillTasks(), t => t.Id == id);
            Assert.True(entry.NodeTask);
            Assert.Equal("Unlock 1 major node in Deedree", entry.Label);
            Assert.Null(entry.Unavailable);
            Assert.Equal(0, entry.Progress);
            Assert.Equal("major nodes", entry.Unit);
            Assert.Single(planner.MasteryTask(id)!.Goals, g => g.Text is not null);
            var req = new WorldPlanRequestDto("skilltask", TaskId: id);
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Tracking);
            Assert.True(plan.Reached);
            Assert.Null(plan.BaselineHours);
            Assert.Equal("Study Deedree", plan.Next!.What);
            Assert.Equal("you have a point to spend", plan.Next.Until);
            Assert.Equal(plan.Next.UntilHours, plan.Stretches.First().To, 8);
            Assert.Equal(5, plan.Stretches.Count(s => s.Kind == "get"));
            Assert.Contains("major", plan.Stretches.Last().Name);
            Assert.Equal(1, plan.Stretches.First().Production!.Actions);
            Assert.Equal(11.5, plan.Stretches.First().Production!.Knowledge!.From);
            Assert.Equal(plan.BestHours, w.Track().PlanHours);

            Load(1, new(["D1", "C1"], [], 300));
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(10)));
            var held = w.Track();
            Assert.Equal("ready to unlock", held.Status);
            Assert.StartsWith("unlock a minor", held.Next);
            Assert.Equal(0, held.PlanHours);
            Assert.Equal(0, held.Production!.Done);
            var ready = Wait(w, w.Start(req with { FreeInputs = true, CombatSuppliers = true }));
            Assert.True(ready.Tracking);
            Assert.Equal(0, ready.BestHours);
            Assert.Equal("unlock", ready.Next!.Kind);
            Assert.Equal(3, ready.Stretches.Count);
            Assert.All(ready.Stretches, s => Assert.Equal("get", s.Kind));
            Assert.Equal($"unlock {ready.Next.What}", w.Track().Next);
            var previous = w.Track();
            var blocked = Wait(w, w.Start(req with { TaskId = "MelvorBase:AstrologyTask26" }));
            Assert.False(blocked.Tracking);
            Assert.Contains("Woodcutting 80", blocked.OutOfReach);
            Assert.Equal(previous, w.Track());

            string[] minor = ["D1", "C1", "B1", "A1"];
            Load(2, new(minor, [], 300));
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(10)));
            Assert.StartsWith("unlock a major", w.Track().Next);
            Assert.Equal(0, w.Track().Production!.Done);
            Load(3, new(minor, ["Major3"], 300));
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 2, TimeSpan.FromSeconds(10)));
            Assert.Equal("complete", w.Track().Status);
            Assert.Equal(1, w.Track().Production!.Guild!.Progress);
            Assert.DoesNotContain(w.SkillTasks(), t => t.Id == id);
            var complete = Wait(w, w.Start(req));
            Assert.True(complete.Reached);
            Assert.False(complete.Tracking);
            Assert.Equal("done", complete.Next!.Kind);
            Assert.Equal(2, w.Track().Saves);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void A_blocked_Arena_order_quotes_the_full_batch_even_if_the_wallet_can_buy_some_tickets()
    {
        const string ticket = "MelvorBase:ArenaEntryTicket", gp = "MelvorBase:GoldPieces";
        const string id = "MelvorBase:AgilityTask56";
        foreach (int balance in new[] { 749, 2_400 })
        {
            var save = FormatTests.SyntheticSave(version: 34,
                wallet: new Dictionary<string, long> { [gp] = balance },
                bankItems: new Dictionary<string, int> { [ticket] = 3 },
                extra: new Dictionary<string, (string, byte[])>
                {
                    ["MelvorBase:Agility"] = ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(75))),
                });
            using var watch = SyntheticPlanner(out _, save);
            var (w, _) = Setup(out _, source: watch);
            var request = new WorldPlanRequestDto("skilltask", TaskId: id);
            var free = Wait(w, w.Start(request with { FreeInputs = true }));
            Assert.True(free.Reached, free.OutOfReach);
            var blocked = Wait(w, w.Start(request));
            Assert.False(blocked.Reached);
            Assert.False(blocked.Tracking);
            Assert.Contains("Arena Entry Ticket", blocked.OutOfReach);
            Assert.Contains("750 Gold Pieces", blocked.OutOfReach);
            Assert.Contains($"enough for {balance / 750}", blocked.OutOfReach);
            Assert.Equal(free.BestHours, w.Track().PlanHours);
        }
    }

    [GameDataFact]
    public void Following_Astrology_sightings_uses_saved_events_even_after_an_offline_gap_longer_than_the_plan()
    {
        const string id = "MelvorBase:AstrologyTask127";
        var character = Guid.NewGuid();
        var start = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, int golden, int logs)
        {
            var time = start.AddHours(hour);
            File.WriteAllBytes(path, FormatTests.SyntheticSightings(character, time, golden, logs, hour));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 6, 4000);
            var (w, _) = Setup(out _, source: watch);
            var entry = Assert.Single(w.SkillTasks(), t => t.Id == id);
            Assert.True(entry.ObservationTask);
            Assert.False(entry.NodeTask);
            Assert.Equal(6, entry.Progress);
            Assert.Equal(10, entry.Max);
            var req = new WorldPlanRequestDto("skilltask", TaskId: id, Luck: "Cautious", FreeInputs: true, CombatSuppliers: true);
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Tracking);
            Assert.True(plan.Reached);
            Assert.Null(plan.BaselineHours);
            Assert.Equal("Study Deedree", plan.Next!.What);
            Assert.Equal("Cautious", plan.Confidence!.Luck);
            var wait = new ObservationWait(4, 0, .00002, 1200);
            Assert.Equal(wait.Hours(wait.StudiesAt(.9)), plan.BestHours!.Value, 8);
            Assert.Equal(wait.Hours(wait.StudiesAt(.5)), plan.Confidence.MedianHours, 8);
            Assert.Equal(wait.Chance, Assert.Single(plan.Stretches).Production!.ObservationChance);
            Assert.Equal("waiting for sightings", w.Track().Status);

            Assert.True(plan.BestHours < 480);
            Load(480, 6, 12000);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(10)));
            var held = w.Track();
            Assert.Contains(held.Interrupts, i => i.Kind == "Gap");
            Assert.Equal("waiting for sightings", held.Status);
            Assert.Equal(6, held.Production!.Guild!.Progress);
            Assert.Equal(plan.BestHours, held.PlanHours);

            Load(481, 8, 1);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 2, TimeSpan.FromSeconds(10)));
            var closer = w.Track();
            var left = wait with { Need = 2 };
            Assert.Equal(8, closer.Production!.Guild!.Progress);
            Assert.Equal(left.Hours(left.StudiesAt(.9)), closer.PlanHours!.Value, 8);
            Assert.Contains(closer.Interrupts, i => i.Kind == "Milestone");
            var blocked = Wait(w, w.Start(req with { TaskId = "MelvorBase:AstrologyTask115" }));
            Assert.False(blocked.Tracking);
            Assert.Contains("Smithing 8", blocked.OutOfReach);
            Assert.Equal(closer, w.Track());

            Load(482, 14, 1);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 3, TimeSpan.FromSeconds(10)));
            Assert.Equal("complete", w.Track().Status);
            Assert.Equal(10, w.Track().Production!.Guild!.Progress);
            Assert.DoesNotContain(w.SkillTasks(), t => t.Id == id);
            var complete = Wait(w, w.Start(req));
            Assert.True(complete.Reached);
            Assert.False(complete.Tracking);
            Assert.Equal(3, w.Track().Saves);
        }
        finally { File.Delete(path); }
    }

    // A pickaxe order can run other skills for bars or shop currency.
    // Check every Mining row, even a supplier marked as a secondary step.
    private static WorldStretchDto[] MiningRuns(CalcView calc, IEnumerable<WorldStretchDto> steps)
    {
        var mining = calc.Table("mining", new Dictionary<string, string?>())!.Rows.Select(row => row.Id).ToHashSet();
        var runs = steps.Where(s => s.Kind == "run").ToArray();
        foreach (var run in runs.Where(s => !mining.Contains(s.RowId!)))
            Assert.False(run.Production!.Main);
        return runs.Where(s => mining.Contains(s.RowId!)).ToArray();
    }

    [GameDataFact]
    public void Following_a_virtual_level_waits_for_xp_and_preserves_the_level_cap_in_live_stats()
    {
        var character = Guid.NewGuid();
        var start = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, int level)
        {
            var time = start.AddHours(hour);
            var xp = CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
                .ToDictionary(id => id, id => ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(
                    id == "MelvorBase:Mining" ? level : 99))));
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: time, extra: xp));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 98);
            var lk = new Lookups(TestEnv.Data, TestEnv.Index);
            var calc = new CalcView(lk, watch);
            var live = new LiveView(lk, watch) { Calc = calc };
            var (w, _) = Setup(out var planner, source: watch);
            Assert.Equal(99, Assert.Single(w.Goals()).Level);
            Assert.True(live.Get()!.HoursToNextLevel > 0);
            var req = new WorldPlanRequestDto("goal", "mining", 101, FreeInputs: true);
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Reached, plan.OutOfReach);
            Assert.True(plan.Tracking);
            Assert.Equal(98, plan.FromLevel);
            Assert.Equal(101, plan.TargetLevel);
            Assert.Equal(101, w.Track().TargetLevel);
            Assert.All(plan.Stretches, step => Assert.InRange(step.ToLevel, 0, 99));

            Load(1, 100);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(10)));
            var after = w.Track();
            Assert.NotEqual("complete", after.Status);
            Assert.True(after.PlanHours > 0 && after.PlanHours < plan.BestHours);
            var activity = live.Get()!;
            Assert.Equal(99, activity.Level);
            Assert.Equal(ExperienceTable.XpForLevel(100), activity.Xp);
            Assert.Null(activity.HoursToNextLevel);
            Assert.Empty(w.Goals());
            Assert.Equal(100, Assert.Single(w.GoalSkills(), s => s.Key == "mining").Level);
            var rates = new WorldPlanRates(planner, new PlanRequestDto([]));
            var state = calc.Live!;
            var cap = state with { Xp = state.Xp.SetItem("MelvorBase:Mining", new Flow(ExperienceTable.XpForLevel(99))) };
            Assert.Equal(rates.SupplyLevels(cap), rates.SupplyLevels(state));
            double best = rates.Rows(state, "mining").Where(r => r.Unlocked).Max(r => r.XpPerHour);
            // The baseline holds the setup fixed. Following can choose a
            // pickaxe or an Astrology detour that improves the remaining rate.
            var fresh = Wait(w, w.Start(req));
            double baseline = (ExperienceTable.XpForLevel(101) - activity.Xp) / best;
            Assert.Equal(baseline, fresh.BaselineHours!.Value, 6);
            Assert.InRange(after.PlanHours!.Value, double.Epsilon, baseline + 1e-8);
            Assert.True(fresh.Tracking);
            Assert.Equal(100, fresh.FromLevel);
            Assert.Equal(fresh.BestHours, w.Track().PlanHours);
            Assert.Equal(ExperienceTable.XpForLevel(101) - activity.Xp,
                MiningRuns(calc, fresh.Stretches).Sum(s => (s.To - s.From) * s.XpPerHour), 5);

            Load(2, 101);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(10)));
            Assert.Equal("complete", w.Track().Status);
            Assert.Equal(0, w.Track().PlanHours);
            Assert.False(Wait(w, w.Start(req)).Tracking);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Upgrade_shortcuts_request_the_full_stock_of_only_the_missing_materials()
    {
        const string key = "MelvorBase:BankChestKey", logs = "MelvorBase:MagicLog";
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var start = new WorldSnapshot { Bank = WorldSnapshot.Empty<Flow>().Add(logs, new Flow(2)) };
        var needingKey = new ActionTaken("toolbelt:slot:" + key, "Bank Chest Key (toolbelt)", 3)
        {
            ItemCosts = new Dictionary<string, double> { [key] = 1 },
        };
        var get = WorldView.UpgradeStep(lk, start, needingKey);
        Assert.Equal("get", get.Kind);
        Assert.Equal("get and equip Bank Chest Key (toolbelt)", get.What);
        Assert.Equal(3, get.UntilHours);
        Assert.Equal(key, Assert.Single(get.NeededItems!).Item.Id);

        var withKey = start with { Bank = start.Bank.Add(key, new Flow(1)) };
        var equip = WorldView.UpgradeStep(lk, withKey, needingKey with { Hours = 0 });
        Assert.Equal("equip", equip.Kind);
        Assert.Null(equip.NeededItems);
        Assert.Equal("already in the bank", equip.Until);
        var upgrade = new ActionTaken("shop", "Shop purchase", 2)
        {
            ItemCosts = new Dictionary<string, double> { [key] = 1, [logs] = 5 },
        };
        var needed = Assert.Single(WorldView.UpgradeStep(lk, withKey, upgrade).NeededItems!);
        Assert.Equal(logs, needed.Item.Id);
        Assert.Equal(5, needed.Quantity);

        var held = withKey.ReserveStock(false, new Dictionary<string, long> { [logs] = 1, [key] = 1 });
        var targets = WorldView.UpgradeStep(lk, held, upgrade).NeededItems!;
        Assert.Equal(2, targets.Single(x => x.Item.Id == key).Quantity);
        Assert.Equal(6, targets.Single(x => x.Item.Id == logs).Quantity);
        Assert.Equal(4, targets.Single(x => x.Item.Id == logs).Quantity - held.OwnedStock(logs));
    }

    [GameDataFact]
    public void Following_the_Hunting_journal_uses_saved_discoveries_and_replans_after_missing_a_rare_species()
    {
        const string task = "MelvorBase:HuntingTask23";
        var character = Guid.NewGuid();
        var time = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, int tame, int level, int traps)
        {
            var stamp = time.AddHours(hour);
            var data = FormatTests.SyntheticJournal(character, stamp, tame, MoreProgressReader.JournalXpFor(level), traps);
            File.WriteAllBytes(path, data);
            File.SetLastWriteTimeUtc(path, stamp);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 0, 1, 20000);
            var (w, _) = Setup(out _, source: watch);
            var entries = w.SkillTasks();
            Assert.True(Assert.Single(entries, t => t.Id == task).JournalTask);
            Assert.Equal(1, Assert.Single(entries, t => t.Id == "MelvorBase:HuntingTask15").Progress);
            Assert.Equal(0, Assert.Single(entries, t => t.Id == "MelvorBase:HuntingTask19").Progress);
            var req = new WorldPlanRequestDto("skilltask", TaskId: task, Luck: "Cautious", FreeInputs: true);
            var result = Wait(w, w.Start(req));
            Assert.True(result.Tracking);
            Assert.True(result.Reached);
            Assert.Equal(1024, result.LootForecast!.Samples);
            Assert.Equal(result.BestHours, result.Confidence!.AtLuckHours);
            Assert.Equal("Cautious", result.Confidence.Luck);
            var hunt = Assert.Single(result.Stretches).Production!.Hunt!;
            Assert.Equal("MelvorBase:TameCaribou", hunt.Found!.Id);
            Assert.Equal("MelvorBase:BasicSnare", hunt.Trap!.Id);
            Assert.Equal(1, hunt.FromLevel);
            Assert.True(hunt.Attempts > 0);
            Assert.Contains("Tame Caribou", result.Next!.Until);
            Assert.Equal(result.Next.What, w.Track().Next);
            Assert.Equal(result.BestHours, w.Track().PlanHours);

            // The example ended long ago. The player advanced the journal,
            // spent traps and still hasn't found this particular species.
            Assert.True(result.BestHours < 480);
            Load(480, 0, 25, 1000);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(15)));
            var held = w.Track();
            Assert.Equal("following journal", held.Status);
            Assert.Equal(0, held.Production!.Done);
            Assert.Null(held.AheadHours);
            Assert.True(held.PlanHours > 0);
            Assert.NotEqual(result.BestHours, held.PlanHours);
            Assert.Contains(held.Interrupts, i => i.Kind == "Gap");
            var rerun = Wait(w, w.Start(req));
            Assert.Equal(held.PlanHours, rerun.BestHours);
            Assert.Equal(25, Assert.Single(rerun.Stretches).Production!.Hunt!.FromLevel);

            Load(481, 3, 25, 0);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Status == "complete", TimeSpan.FromSeconds(10)));
            var complete = w.Track();
            Assert.Equal(1, complete.Production!.Guild!.Progress);
            Assert.Equal(0, complete.PlanHours);
            Assert.DoesNotContain(w.SkillTasks(), t => t.Id == task);
            Assert.False(Wait(w, w.Start(req)).Tracking);
            Assert.Equal(complete, w.Track());
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Following_a_skill_pet_requires_the_saved_unlock_even_past_the_virtual_level_table()
    {
        const string id = "MelvorBase:Stanley", task = "MelvorBase:MiningPetTask1";
        var character = Guid.NewGuid();
        var time = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, double xp, bool unlocked)
        {
            var stamp = time.AddHours(hour);
            using var pets = new MemoryStream();
            using var writer = new BinaryWriter(pets);
            writer.Write(1);
            writer.Write(id);
            writer.Write(3);
            writer.Write(unlocked);
            writer.Write(false); // No active goal.
            writer.Write(false); // No obtained info.
            var components = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>
            {
                ["MelvorBase:Mining"] = new Dictionary<string, byte[]>
                    { ["Experience"] = BitConverter.GetBytes(xp), ["Pets"] = pets.ToArray() },
            };
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: stamp, components: components));
            File.SetLastWriteTimeUtc(path, stamp);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            double start = ExperienceTable.XpForLevel(120) + .25;
            Load(0, start, false);
            var (w, _) = Setup(out _, source: watch);
            var lk = new Lookups(TestEnv.Data, TestEnv.Index);
            var live = new LiveView(lk, watch) { Calc = new CalcView(lk, watch) };
            var activity = live.Get()!;
            var pet = Assert.Single(activity.Pets, p => p.Id == id);
            Assert.False(pet.Obtained);
            Assert.True(activity.XpPerHour > 0);
            Assert.Equal(1 - Math.Exp(-activity.XpPerHour!.Value / 13_034_431), pet.ChancePerHour!.Value, 12);
            Assert.Equal(Math.Exp(-start / 13_034_431), pet.ChanceMissing!.Value, 12);
            Assert.Equal(id, Assert.Single(w.SkillTasks(), t => t.Id == task).Pet!.Id);
            var req = new WorldPlanRequestDto("skilltask", TaskId: task, Luck: "Optimistic", FreeInputs: true);
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Reached, plan.OutOfReach);
            Assert.True(plan.Tracking);
            Assert.Null(plan.TargetLevel);
            var odds = plan.Production!.Pet!;
            Assert.Equal(.5, odds.Chance);
            Assert.Equal(Math.Ceiling(13_034_431 * Math.Log(2)), odds.AdditionalXp);
            Assert.Equal("waiting for pet", w.Track().Status);
            Assert.True(plan.BestHours is > 0 and < 2400);
            Assert.Equal(plan.BestHours, w.Track().PlanHours);

            Load(2400, start + odds.AdditionalXp * 2, false);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(30)));
            var dry = w.Track();
            Assert.Equal("waiting for pet", dry.Status);
            Assert.Equal(odds, dry.Production!.Pet);
            Assert.Equal(0, dry.Production.Done);
            Assert.Null(dry.AheadHours);
            Assert.True(dry.PlanHours > 0);

            Load(2401, start + odds.AdditionalXp * 2 + 1, true);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 2, TimeSpan.FromSeconds(10)));
            var done = w.Track();
            Assert.Equal("complete", done.Status);
            Assert.Equal(1, done.Production!.Done);
            Assert.Null(done.Production.Pet);
            Assert.Equal(0, done.PlanHours);
            Assert.DoesNotContain(w.SkillTasks(), t => t.Id == task);
            var found = Assert.Single(live.Get()!.Pets, p => p.Id == id);
            Assert.True(found.Obtained);
            Assert.Null(found.ChancePerHour);
            var again = Wait(w, w.Start(req));
            Assert.True(again.Reached);
            Assert.False(again.Tracking);
            Assert.Equal(0, again.BestHours);
            Assert.Equal(done, w.Track());
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Following_a_level_list_skips_saved_goals_and_restarts_the_clock_at_each_handoff()
    {
        var character = Guid.NewGuid();
        var start = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, int mining, int woodcutting, int fishing, double fraction = 0)
        {
            var time = start.AddHours(hour);
            var xp = CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
                .ToDictionary(id => id, id =>
                {
                    int level = id switch
                    {
                        "MelvorBase:Mining" => mining, "MelvorBase:Woodcutting" => woodcutting,
                        "MelvorBase:Fishing" => fishing, _ => 99,
                    };
                    double total = ExperienceTable.XpForLevel(level);
                    if (id == "MelvorBase:Mining") total += fraction * (ExperienceTable.XpForLevel(level + 1) - total);
                    return ("Experience", BitConverter.GetBytes(total));
                });
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: time, extra: xp));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 98, 98, 98);
            var (w, _) = Setup(out _, source: watch);
            var req = new WorldPlanRequestDto("goal", "mining", 99, FreeInputs: true,
                Then: [new("woodcutting", 99), new("fishing", 99), new("mining", 101)]);
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Reached, plan.OutOfReach);
            Assert.True(plan.Tracking);
            WorldTrackDto Seen(int saves)
            {
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == saves, TimeSpan.FromSeconds(30)));
                var t = w.Track();
                Assert.True(t.Tracking);
                Assert.Equal(4, t.LevelList!.Goals.Count);
                return t;
            }
            var first = Seen(0);
            Assert.Equal(1, first.LevelList!.Position);
            Assert.Equal(plan.Parts![0].Hours, first.PlanHours);
            Assert.Equal(98, first.LevelList.Goals[0].Level);

            // The player finished two goals and trained part of the fourth one.
            Load(500, 100, 99, 98, .5);
            var fish = Seen(1);
            Assert.Equal(3, fish.LevelList!.Position);
            Assert.Equal("fishing", fish.Skill);
            Assert.Equal(99, fish.TargetLevel);
            Assert.Equal([100, 99, 98, 100], fish.LevelList.Goals.Select(g => g.Level));
            Assert.True(fish.Replanned && fish.Switched);
            Assert.True(fish.PlanHours > 0);
            Assert.Equal(fish.PlanHours, fish.ExpectedHours);
            Assert.Equal(0, fish.AheadHours);
            Assert.NotNull(fish.Next);

            Load(530, 100, 99, 99, .5);
            var last = Seen(2);
            Assert.Equal(4, last.LevelList!.Position);
            Assert.Equal("mining", last.Skill);
            Assert.Equal(101, last.TargetLevel);
            Assert.True(last.PlanHours > 0);
            Assert.Equal(last.PlanHours, last.ExpectedHours);
            Assert.Equal(0, last.AheadHours);
            Load(531, 100, 99, 99, .9);
            var closer = Seen(3);
            Assert.True(closer.PlanHours > 0 && closer.PlanHours < last.PlanHours);
            Assert.Equal(Math.Max(0, last.PlanHours!.Value - 1), closer.ExpectedHours!.Value, 8);
            Load(532, 101, 99, 99);
            var done = Seen(4);
            Assert.Equal("complete", done.Status);
            Assert.All(done.LevelList!.Goals, g => Assert.True(g.Level >= g.TargetLevel));
            Assert.Equal(0, done.PlanHours);
            Assert.False(Wait(w, w.Start(req)).Tracking);
            Assert.Equal(done, w.Track());
            w.StopTracking();
            Assert.False(w.Track().Tracking);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Following_a_list_keeps_combat_choices_and_waits_for_missing_assignments()
    {
        var character = Guid.NewGuid();
        var start = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, int mining, int attack, int slayer)
        {
            var time = start.AddHours(hour);
            var xp = CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
                // A short final fight avoids a profitable Astrology detour
                // before the combat step whose equipment this test checks.
                .ToDictionary(id => id, id => ("Experience", BitConverter.GetBytes(
                    id == "MelvorBase:Attack" && attack == 75 ? ExperienceTable.XpForLevel(76) - 5 :
                    ExperienceTable.XpForLevel(id switch
                    {
                        "MelvorBase:Mining" => mining, "MelvorBase:Attack" => attack,
                        "MelvorBase:Slayer" => slayer, _ => 99,
                    }))));
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: time, extra: xp));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 98, 75, 35);
            var (w, _) = Setup(out _, source: watch);
            var req = new WorldPlanRequestDto("goal", "mining", 99, FreeInputs: true,
                Then: [new("attack", 76), new("slayer", 36), new("mining", 100)],
                Loadout: new("none", "none", true));
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Tracking);
            Assert.True(plan.Parts![1].Reached, plan.Parts[1].OutOfReach);
            Assert.False(plan.Parts[2].Reached);
            WorldTrackDto Next(int count)
            {
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == count, TimeSpan.FromSeconds(40)));
                return w.Track();
            }
            Load(12, 99, 75, 35);
            var fighting = Next(1);
            Assert.Equal(2, fighting.LevelList!.Position);
            Assert.Equal("attack", fighting.Skill);
            Assert.True(fighting.PlanHours > 0);
            Assert.True(fighting.CombatFight?.Loadout is not null,
                $"Expected a fight. Status {fighting.Status}, step {fighting.CombatStep}, next {fighting.Next}, fight {fighting.CombatFight}");
            var setup = fighting.CombatFight.Loadout;
            Assert.Empty(setup.Prayers);
            Assert.Null(setup.Imbuement);
            Assert.Empty(setup.NotOwned);

            Load(14, 99, 76, 35);
            var waiting = Next(2);
            Assert.Equal(3, waiting.LevelList!.Position);
            Assert.Equal("needs assignments", waiting.Status);
            Assert.Equal("slayer", waiting.Skill);
            Assert.Null(waiting.PlanHours);
            Assert.Null(waiting.ExpectedHours);

            // The assignment and its completion can both occur between saves.
            Load(20, 99, 76, 36);
            var again = Next(3);
            Assert.Equal("mining", again.Skill);
            Assert.Equal(4, again.LevelList!.Position);
            Assert.True(again.PlanHours > 0);
            w.StopTracking();
            Load(21, 100, 76, 36);
            Assert.False(w.Track().Tracking);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Following_processes_the_latest_save_in_a_burst_and_leaves_a_stopped_plan_alone()
    {
        const string id = "MelvorBase:AstrologyTask127";
        var character = Guid.NewGuid();
        var start = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, int seen)
        {
            var time = start.AddHours(hour);
            File.WriteAllBytes(path, FormatTests.SyntheticSightings(character, time, seen, 4000, hour));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 6);
            var (w, _) = Setup(out _, source: watch);
            var req = new WorldPlanRequestDto("skilltask", TaskId: id);
            Assert.True(Wait(w, w.Start(req)).Tracking);
            for (int hour = 1; hour <= 32; hour++) Load(hour, 6 + hour / 8);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Status == "complete", TimeSpan.FromSeconds(10)));
            var done = w.Track();
            Assert.Equal(10, done.Production!.Guild!.Progress);
            Assert.Equal(start.AddHours(32).ToString("o"), done.LastSave);
            Assert.InRange(done.Saves, 1, 32);

            Load(33, 6);
            Assert.True(Wait(w, w.Start(req)).Tracking);
            Load(34, 7);
            w.StopTracking();
            Load(35, 10);
            Assert.False(w.Track().Tracking);
        }
        finally { File.Delete(path); }
    }
}
