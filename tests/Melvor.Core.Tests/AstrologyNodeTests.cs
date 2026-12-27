// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class AstrologyNodeTests
{
    private const string Skill = "astrology", Entity = Astrology.Entity, Deedree = "MelvorBase:Deedree", Terra = "MelvorBase:Terra";
    private static readonly DateTime Epoch = new(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);

    private static WorldSnapshot Start(int level = 99, int woodcutting = 99, int farming = 99) => new()
    {
        Time = Epoch,
        Xp = WorldSnapshot.Empty<Flow>()
            .Add(Entity, new Flow(ExperienceTable.XpForLevel(level)))
            .Add("MelvorBase:Woodcutting", new Flow(ExperienceTable.XpForLevel(woodcutting)))
            .Add("MelvorBase:Farming", new Flow(ExperienceTable.XpForLevel(farming))),
    };

    private static WorldSnapshot Known(WorldSnapshot w, double knowledge, params string[] minor) => w with
    {
        Astrology = w.Astrology.SetItem(Deedree, new([.. minor.Select(m => Deedree + m)], [], knowledge)),
    };

    private static NodeGoal Goal(int target, bool major = false, string? star = Deedree) =>
        new(TestEnv.Data, new GuildWork("task", Skill, major ? GuildMeasure.MajorNodes : GuildMeasure.MinorNodes, target) { Subject = star });

    private static List<ActionTaken> Unlocks(WorldRun run) => [.. run.Events.Select(e => e.Event).OfType<ActionTaken>()];

    [GameDataFact]
    public void The_catalogue_names_96_constellation_counts_and_12_Guild_totals()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tasks = new WorldSkillTasks(lk, new CalcView(lk, null),
            new MasteryView(lk, null, new EnemyView(lk, new ItemView(lk, null))));
        var world = Known(Start(), 290, "A1", "B1", "C1", "D1");
        world = world with { Astrology = world.Astrology
            .SetItem(Deedree, world.Astrology[Deedree] with { Major = [Deedree + "Major3"] })
            .SetItem(Terra, new([Terra + "A1"], [], 66)) };
        var guild = new MasteryGuild(lk.Data);
        var all = guild.AnalyzeSkill(Entity, world.GuildTasks, world.State(lk.Data))!.Tasks;
        var goals = new List<GuildWork>();
        foreach (var t in all.Where(t => tasks.Supports(t.TaskId)))
        {
            var task = tasks.Resolve(world, new("skilltask", TaskId: t.TaskId));
            if (!task.Info.NodeTask) continue;
            var goal = Assert.IsType<NodeGoal>(task.Goal(world));
            var work = goal.Work!;
            Assert.Equal(t.ConditionMax, work.Max);
            Assert.Equal(Math.Min(work.Max, t.ConditionProgress!.Value), work.Read(world));
            Assert.Equal(work.Read(world), task.Info.Progress);
            Assert.Equal(work.Measure == GuildMeasure.MinorNodes ? "minor nodes" : "major nodes", task.Info.Unit);
            goals.Add(work);
        }
        Assert.Equal(108, goals.Count);
        foreach (var group in goals.GroupBy(g => g.Measure))
        {
            Assert.Equal(6, group.Count(g => g.Subject is null));
            var targeted = group.Where(g => g.Subject is not null).GroupBy(g => g.Subject).ToList();
            Assert.Equal(12, targeted.Count);
            foreach (var star in targeted)
                Assert.Equal(group.Key == GuildMeasure.MinorNodes ? [2d, 6, 10, 16] : new[] { 1d, 2, 3, 4 }, star.Select(g => g.Max).Order());
        }
        Assert.Equal(5, Goal(8, star: null).Work!.Read(world));
        Assert.Equal(1, Goal(4, true, null).Work!.Read(world));
        var request = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:AstrologyTask19");
        foreach (var req in new[] { request with { Count = 2 }, request with { Rows = [Terra] },
            request with { Skill = Skill }, request with { MasterId = "other" }, request with { TargetLevel = 99 } })
            Assert.Throws<InvalidOperationException>(() => tasks.Resolve(world, req));
    }

    [GameDataFact]
    public void Four_available_minor_points_must_be_spent_before_the_major_point()
    {
        var start = Known(Start(), 290);
        var goal = Goal(1, true);
        var run = goal.Plan(start);
        Assert.True(run.Reached);
        Assert.Equal(0, goal.Work!.Read(start));
        Assert.Equal(0, run.Hours);
        Assert.Empty(run.Stretches);
        Assert.Equal(5, Unlocks(run).Count);
        Assert.Equal(5, Unlocks(run).Select(a => a.Id).Distinct().Count());
        Assert.Contains("major", Unlocks(run)[^1].Label);
        Assert.All(Unlocks(run).Take(4), a => Assert.Contains("minor", a.Label));
        Assert.All(Unlocks(run), a => Assert.Equal("unlock", Upgrades.Verb(a.Id)));
        Assert.Equal(290, run.End.Astrology[Deedree].Knowledge);
        Assert.Equal(4, run.End.Astrology[Deedree].Minor.Count);
        Assert.Equal(1, goal.Work.Read(run.End));
        Assert.Empty(Unlocks(goal.Plan(run.End)));
        Assert.Empty(start.Astrology[Deedree].Minor);
    }

    [GameDataFact]
    public void The_study_timer_rounds_each_interval_and_never_extends_a_potion_indefinitely()
    {
        var world = Start().WithToolbelt(Entity, new Dictionary<string, string?>
        {
            ["MelvorBase:AstrologyTool"] = "MelvorBase:Astrolabe",
            ["MelvorBase:AstrologyPotion"] = "MelvorBase:SuperAstrologyPotionP2B",
        });
        var run = Goal(1).Plan(world);
        Assert.True(run.Reached);
        var study = Assert.Single(run.Stretches);
        // The tool gives 1.1 knowledge per study and changes 3,000 ms to
        // 2,940 ms. The timer rounds to 176 ticks for each of the 11 studies.
        Assert.Equal(11, study.Actions);
        Assert.Equal(11 * 176 / 216000d, run.Hours, 12);
        Assert.Empty(study.Costs);
    }

    [GameDataFact]
    public void Studies_stop_at_the_first_whole_action_and_recalculate_knowledge_after_every_point()
    {
        const string potion = "MelvorBase:AstrologyPotionP1A", slot = "MelvorBase:AstrologyPotion";
        var world = Start().WithToolbelt(Entity, new Dictionary<string, string?> { [slot] = potion });
        var goal = Goal(1, true);
        var run = goal.Plan(world);
        Assert.True(run.Reached);
        Assert.Equal(4, run.Merged().Count);
        Assert.Equal(5, Unlocks(run).Count);
        Assert.Equal(potion, run.End.Toolbelts[Entity][slot].Item);
        double knowledge = 0, xp = world.Xp[Entity].Value;
        int n = 0;
        foreach (int threshold in new[] { 12, 66, 178, 290 })
        {
            var step = run.Merged()[n];
            var point = Assert.IsType<StudyKnowledge>(step.Knowledge);
            Assert.Equal(knowledge, point.From);
            Assert.Empty(step.Costs);
            var active = Astrology.All(TestEnv.Data, world.Modifiers(TestEnv.Data), 99, world.State(TestEnv.Data))
                .Single(c => c.ConstellationId == Deedree);
            double count = 0;
            while ((int)knowledge < threshold)
            {
                knowledge += active.KnowledgePerStudy;
                xp += active.XpPerStudy;
                count++;
            }
            Assert.Equal(active.XpPerHour, step.XpPerHour);
            Assert.Equal(count, step.Actions);
            Assert.Equal(count / active.StudiesPerHour, step.Hours, 9);
            Assert.Equal(knowledge, point.To);
            var node = run.End.Astrology[Deedree].Minor[n++];
            world = world with
            {
                Xp = world.Xp.SetItem(Entity, new Flow(xp)),
                Astrology = world.Astrology.SetItem(Deedree, new([.. run.End.Astrology[Deedree].Minor.Take(n)], [], knowledge)),
            };
            var earned = new MasteryGuild(TestEnv.Data).AnalyzeSkill(Entity, world.GuildTasks, world.State(TestEnv.Data))!;
            world = world with { Guild = world.Guild.SetItem(Entity, GuildRank.From(MasteryGuild.Standing(earned))) };
            Assert.Equal("astrology:" + node, Unlocks(run)[n - 1].Id);
        }
        // Apprentice Astrologer adds 10% XP to subsequent studies.
        Assert.Equal(run.Stretches[0].XpPerHour * 1.1, run.Stretches[1].XpPerHour, 8);
        Assert.Equal(xp, run.End.Xp[Entity].Value);
        Assert.Equal(knowledge, run.End.Astrology[Deedree].Knowledge);
        Assert.Equal(1, goal.Work!.Read(run.End));
        Assert.True(run.End.Guild[Entity].TasksDone > 0);
    }

    [GameDataFact]
    public void A_total_uses_points_in_different_constellations_but_each_major_needs_four_minors_in_one()
    {
        var world = Known(Start(), 178, "A1", "B1", "C1");
        world = world with { Astrology = world.Astrology.Add(Terra, new([Terra + "A1"], [], 66)) };
        var minor = Goal(5, star: null).Plan(world);
        Assert.True(minor.Reached);
        Assert.Equal(0, minor.Hours);
        Assert.Contains("Terra", Assert.Single(Unlocks(minor)).Label);
        var major = Goal(1, true, null).Plan(world);
        Assert.True(major.Reached);
        Assert.True(major.Hours > 0);
        Assert.All(major.Stretches, s => Assert.Equal(Deedree, s.RowId));
        Assert.Single(major.End.Astrology[Deedree].Major);
        Assert.Empty(major.End.Astrology[Terra].Major);
    }

    [GameDataFact]
    public void A_secondary_skill_or_a_saved_point_gives_access_but_every_node_needs_its_own_levels()
    {
        var blocked = Start(woodcutting: 7, farming: 5);
        var minor = Goal(2);
        Assert.Contains("Woodcutting 8 or Farming 6", minor.Blocked(blocked));
        Assert.False(minor.Plan(blocked).Reached);
        var granted = minor.Plan(Known(blocked, 66));
        Assert.True(granted.Reached);
        Assert.Equal(0, granted.Hours);
        Assert.True(minor.Plan(Start(woodcutting: 7, farming: 6)).Reached);
        Assert.True(minor.Plan(Start(woodcutting: 8, farming: 5)).Reached);

        var limited = Start(woodcutting: 79, farming: 69);
        var major = Goal(4, true);
        var run = major.Plan(Known(limited, 65896));
        Assert.False(run.Reached);
        var why = Assert.IsType<Stuck>(Assert.Single(run.Events).Event).Why;
        Assert.Contains("3 of 4 major nodes", why);
        Assert.Contains("Woodcutting 80", why);
        Assert.Contains("Farming 70", why);
        var full = major.Plan(Known(Start(woodcutting: 80, farming: 70), 65896));
        Assert.True(full.Reached);
        Assert.Equal(20, Unlocks(full).Count);
        Assert.Equal(0, full.Hours);
    }

    [GameDataFact]
    public void Unlock_training_stops_at_the_level_and_preserves_surplus_xp_and_knowledge()
    {
        var world = Start(level: 9);
        world = world with { Xp = world.Xp.Add("MelvorBase:Mining", new Flow(ExperienceTable.XpForLevel(8)))
            .SetItem(Entity, new Flow(ExperienceTable.XpForLevel(10) - .25)) };
        var run = Goal(2, star: Terra).Plan(world);
        Assert.True(run.Reached);
        var study = run.Stretches.First();
        Assert.Equal(Deedree, study.RowId);
        Assert.Equal(1, study.Actions);
        Assert.Equal(10, study.ToLevel);
        Assert.Equal(1, run.End.Astrology[Deedree].Knowledge);
        Assert.Empty(run.End.Astrology[Deedree].Minor);
        Assert.Equal(2, run.End.Astrology[Terra].Minor.Count);
        Assert.True(run.End.Astrology[Terra].Knowledge >= 66);
        Assert.True(run.End.Xp[Entity].Value > ExperienceTable.XpForLevel(10));
        Assert.Contains(run.Events, e => e.Event is LevelUp { Level: 10 });
        Assert.All(run.Stretches.Skip(1), s => Assert.Equal(Terra, s.RowId));
        Assert.Throws<OperationCanceledException>(() => Goal(2, star: Terra).Plan(world, new CancellationToken(true)));
    }

    [GameDataFact]
    public void Following_replans_after_overshooting_a_point_and_accepts_a_different_unlock()
    {
        var goal = Goal(1, true);
        var tracker = new PlanTracker(new StudyRates(), new AnyUpgrades(), Skill, goal, new ProductionPolicy());
        var world = Start();
        var first = tracker.Start(new(world, null, null));
        Assert.Equal("Study Deedree", first.Next);
        SyncReport At(WorldSnapshot w, int day) => tracker.Observe(new(w with { Time = Epoch.AddDays(day) }, null, null));
        var after = At(Known(world, 300), 1);
        Assert.True(after.Replanned);
        Assert.True(tracker.ReadyToUnlock);
        Assert.Equal(0, after.PlanHours);
        Assert.StartsWith("unlock a minor", after.Next);
        Assert.False(tracker.Complete);
        var other = Known(world, 300, "D1");
        var chosen = At(other, 2);
        Assert.Equal(4, Unlocks(tracker.Run!).Count);
        Assert.DoesNotContain(Unlocks(tracker.Run!), a => a.Id.EndsWith("D1", StringComparison.Ordinal));
        Assert.StartsWith("unlock a minor", chosen.Next);
        var four = Known(world, 300, "D1", "A1", "C1", "B1");
        var ready = At(four, 3);
        Assert.StartsWith("unlock a major", ready.Next);
        Assert.Equal(0, tracker.GuildDone);
        Assert.False(tracker.Complete);
        var done = At(four with { Astrology = four.Astrology.SetItem(Deedree,
            four.Astrology[Deedree] with { Major = [Deedree + "Major4"] }) }, 4);
        Assert.Equal("done", done.Next);
        Assert.Equal(1, tracker.GuildDone);
        Assert.True(tracker.Complete);
        Assert.False(tracker.ReadyToUnlock);
    }

    private sealed class StudyRates : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Entity;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<Melvor.Calc.Planning.PlanRow> Rows(WorldSnapshot w, string key) => throw new InvalidOperationException();
    }
}
