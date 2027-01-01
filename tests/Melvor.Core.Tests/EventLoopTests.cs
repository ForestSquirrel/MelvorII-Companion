// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>The deterministic event core (EVENT_WORLD_MODEL Phase 3) on hand-made rates.</summary>
public class EventLoopTests
{
    private const string Skill = "S:Skill";

    /// <summary>
    /// One skill, rows by level: "slow" from level 1 (100 XP/h, 10 actions/h), "fast" from level 3 (300 XP/h, 20
    /// actions/h, spends 2 ore/h), "late" from 5 (1000 XP/h). Unlocked follows the level.
    /// </summary>
    private sealed class Rates(bool withLate = false) : IWorldRates
    {
        public int Calls;
        public string? SkillEntity(string skillKey) => skillKey == "skill" ? Skill : null;
        public int TechniqueCap(string techniqueId) => 10;

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
        {
            Calls++;
            int level = ExperienceTable.LevelFromXp(world.Xp.TryGetValue(Skill, out var f) ? f.Value : 0);
            var none = new Dictionary<string, double>();
            var rows = new List<PlanRow>
            {
                new("slow", "Slow", true, 1, 100, 10, new Dictionary<string, double> { ["log"] = 10 }, none),
                new("fast", "Fast", level >= 3, 3, 300, 20, none, new Dictionary<string, double> { ["ore"] = 2 }),
            };
            if (withLate) rows.Add(new("late", "Late", level >= 5, 5, 1000, 50, none, none));
            return rows;
        }
    }

    private static WorldSnapshot At(double xp, double ore = 0) => new()
    {
        Time = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, new Flow(xp)),
        Bank = ore > 0 ? WorldSnapshot.Empty<Flow>().Add("ore", new Flow(ore)) : WorldSnapshot.Empty<Flow>(),
    };

    private sealed class Fixed(string rowId) : IActivityPolicy
    {
        public int Calls;
        public PlanRow? Choose(Choice c)
        {
            Calls++;
            return c.Rows.FirstOrDefault(r => r.RowId == rowId);
        }
    }

    // Closed form: a fixed row reaches the goal in (goal − XP) / rate hours, with a level-up event at every boundary.
    [Fact]
    public void Single_row_closed_form()
    {
        double goal = ExperienceTable.XpForLevel(4);
        var run = EventLoop.Run(At(0), new Rates(), "skill", new WorldGoal.Xp(Skill, goal), new Fixed("slow"));
        Assert.True(run.Reached);
        Assert.Equal(goal / 100, run.Hours, 9);
        Assert.Equal(goal, run.End.Xp[Skill].Value);
        var levels = run.Events.Select(e => e.Event).OfType<LevelUp>().Select(l => l.Level).ToList();
        Assert.Equal([2, 3, 4], levels);
        Assert.Equal(goal / 100 * 10, run.End.Bank["log"].Value, 9);
        // Each level-up is at its boundary's time.
        foreach (var e in run.Events.Where(e => e.Event is LevelUp))
            Assert.Equal(ExperienceTable.XpForLevel(((LevelUp)e.Event).Level) / 100, e.Hours, 9);
    }

    // Tie order: a goal on a level boundary fires after the level-up (so it sees the new level).
    [Fact]
    public void Level_up_fires_before_goal_at_the_same_time()
    {
        double goal = ExperienceTable.XpForLevel(2);
        var run = EventLoop.Run(At(0), new Rates(), "skill", new WorldGoal.Xp(Skill, goal), new Fixed("slow"));
        var last = run.Events.TakeLast(2).Select(e => e.Event).ToList();
        Assert.IsType<LevelUp>(last[0]);
        Assert.IsType<GoalReached>(last[1]);
        Assert.Equal(run.Events[^1].Hours, run.Events[^2].Hours);
        Assert.Equal(1, WorldEvent.Compare(new GoalReached("g"), new LevelUp(Skill, 2, [])));
    }

    // Whole actions: ⌈gap / XP per action⌉ actions; each level-up carries its leftover XP on.
    [Fact]
    public void Whole_actions_round_up_per_event()
    {
        double goal = ExperienceTable.XpForLevel(3); // 174 XP: level 2 at 83
        var o = new LoopOptions { WholeActions = true };
        var run = EventLoop.Run(At(0), new Rates(), "skill", new WorldGoal.Xp(Skill, goal), new Fixed("slow"), o);
        // 10 XP an action: 9 actions to level 2 (90 XP), then ⌈(174 − 90) / 10⌉ = 9 more.
        Assert.Equal(1.8, run.Hours, 12);
        Assert.Equal(0.9, run.Events.First(e => e.Event is LevelUp).Hours, 12);
        Assert.Equal(180, run.End.Xp[Skill].Value, 9);
        Assert.Equal(18, run.Stretches.Sum(s => s.Actions), 9);
        Assert.Equal(0.9, EventLoop.Until(83, 100, 10, o), 12);
        Assert.Equal(0.83, EventLoop.Until(83, 100, 10, new LoopOptions()), 12);
        Assert.Equal(0.5, EventLoop.Lasts(11, 20, 10, o), 12); // 2 a action: 5 whole actions
        Assert.Equal(0.55, EventLoop.Lasts(11, 20, 10, new LoopOptions()), 12);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Whole_action_training_switches_rows_when_a_fraction_of_an_input_is_all_that_remains(bool gather)
    {
        double start = ExperienceTable.XpForLevel(3);
        var goal = new WorldGoal.Xp(Skill, start + 35);
        var rates = new Rates();
        var options = new LoopOptions { WholeActions = true, Suppliers = gather ? ["other"] : [] };
        var run = EventLoop.Run(At(start, ore: .15), rates, "skill", goal, new RunnablePolicy(), options);
        Assert.True(run.Reached);
        Assert.Equal(["fast", "slow"], run.Stretches.Select(s => s.RowId));
        Assert.Equal(1, run.Stretches[0].Actions, 9);
        Assert.Equal(2, run.Stretches[1].Actions, 9);
        Assert.Equal(.05, run.End.Stock("ore"), 9);
        Assert.Equal(.25, run.Hours, 9);

        var continuous = EventLoop.Run(At(start, ore: .15), rates, "skill", goal, new RunnablePolicy(),
            options with { WholeActions = false });
        Assert.True(continuous.Reached);
        Assert.Equal(0, continuous.End.Stock("ore"), 9);
        Assert.Equal(.2, continuous.Hours, 9);
    }

    // An input running out stalls the activity at the closed-form time (whole actions: the last affordable one).
    [Fact]
    public void Input_runs_out_and_the_run_stalls()
    {
        double start = ExperienceTable.XpForLevel(3);
        var run = EventLoop.Run(At(start, ore: 5), new Rates(), "skill", new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(20)), new Fixed("fast"));
        Assert.False(run.Reached);
        var outEv = Assert.Single(run.Events, e => e.Event is InputRunsOut);
        Assert.Equal(2.5, outEv.Hours, 9);
        Assert.Equal(EventKind.Decision, outEv.Event.Kind);
        Assert.Contains(WorldInput.Bank, outEv.Touched);
        Assert.IsType<Stuck>(run.Events[^1].Event);
        Assert.Equal(0, run.End.Bank["ore"].Value, 9);

        var whole = EventLoop.Run(At(start, ore: 5), new Rates(), "skill", new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(20)), new Fixed("fast"),
            new LoopOptions { WholeActions = true });
        // 0.1 ore an action: 50 actions at 20 an hour.
        Assert.Equal(2.5, whole.Events.Single(e => e.Event is InputRunsOut).Hours, 9);

        // Free inputs never run out.
        var free = EventLoop.Run(At(start), new Rates(), "skill", new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(5)), new Fixed("fast"),
            new LoopOptions { IsFree = id => id == "ore" });
        Assert.True(free.Reached);
        Assert.False(free.End.Bank.ContainsKey("ore"));
    }

    // A level that unlocks an action is a decision event; the fastest policy switches there, and only there.
    [Fact]
    public void Unlock_is_a_decision_and_the_fastest_policy_switches()
    {
        var run = EventLoop.Run(At(0), new Rates(withLate: true), "skill", new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(7)), new FastestPolicy(),
            new LoopOptions { IsFree = _ => true });
        Assert.True(run.Reached);
        var ups = run.Events.Select(e => e.Event).OfType<LevelUp>().ToList();
        Assert.Equal(EventKind.Decision, ups.Single(u => u.Level == 3).Kind);
        Assert.Equal(["fast"], ups.Single(u => u.Level == 3).Unlocks);
        Assert.Equal(EventKind.RateChange, ups.Single(u => u.Level == 4).Kind);
        var merged = run.Merged();
        Assert.Equal(["slow", "fast", "late"], merged.Select(m => m.RowId).ToList());
        Assert.Equal((1, 3), (merged[0].FromLevel, merged[0].ToLevel));
        Assert.Equal((3, 5), (merged[1].FromLevel, merged[1].ToLevel));
        double expected = ExperienceTable.XpForLevel(3) / 100 + (ExperienceTable.XpForLevel(5) - ExperienceTable.XpForLevel(3)) / 300
            + (ExperienceTable.XpForLevel(7) - ExperienceTable.XpForLevel(5)) / 1000;
        Assert.Equal(expected, run.Hours, 9);
    }

    // Away: the activity chosen when leaving runs through the gap up to the offline cap; a decision in the gap waits
    // for the return (no choice is made), then the policy picks the better action.
    [Fact]
    public void Away_period_runs_to_the_cap_and_defers_decisions()
    {
        var policy = new CountingFastest();
        var o = new LoopOptions { IsFree = _ => true, Away = [new AwayPeriod(0, 30)], OfflineCapHours = 24 };
        var run = EventLoop.Run(At(0), new Rates(), "skill", new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(40)), policy, o);
        // Chosen once at the start (leaving now), then not again until the player is back at 30 h.
        Assert.True(policy.Leaving[0]);
        Assert.DoesNotContain(policy.Hours, h => h > 1e-9 && h < 30 - 1e-9);
        Assert.Contains(policy.Hours, h => Math.Abs(h - 30) < 1e-9);
        var cap = Assert.Single(run.Events, e => e.Event is OfflineCapReached);
        Assert.Equal(24, cap.Hours, 9);
        var unlock = run.Events.First(e => e.Event is LevelUp { Level: 3 });
        Assert.True(unlock.Deferred);
        // Slow ran the whole 24 h (the fast one unlocked at level 3 but nobody was there to switch), then nothing.
        var offline = run.Merged().Where(s => !s.Online).ToList();
        Assert.Equal("slow", offline[0].RowId);
        Assert.Equal(24, offline[0].Hours, 9);
        Assert.Null(offline[1].RowId);
        Assert.Equal(6, offline[1].Hours, 9);
        Assert.Equal(2400, run.Stretches.Where(s => s.To <= 24 + 1e-9).Sum(s => s.XpPerHour * s.Hours), 6);
        Assert.Equal("fast", run.Merged().First(s => s.Online).RowId);
        Assert.True(run.Reached);
    }

    private sealed class CraftRates : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Skill;
        public int TechniqueCap(string techniqueId) => 10;

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey) =>
        [
            new("amulet", "Amulet", true, 1, 200, 10, new Dictionary<string, double> { ["amulet"] = 10 },
                new Dictionary<string, double> { ["ore"] = 20, ["potion"] = 10 }),
            new("amulet", "Amulet", true, 1, 80, 8, new Dictionary<string, double> { ["amulet"] = 8 },
                new Dictionary<string, double> { ["ore"] = 16 }, PlanRow.NoPotion),
        ];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Offline_crafting_loses_the_potion_bonus_then_stalls_only_when_ore_runs_out(bool whole)
    {
        var start = At(0, ore: 26);
        start = start with { Bank = start.Bank.Add("potion", new Flow(5)) };
        var options = new LoopOptions { Away = [new AwayPeriod(0, 2)], HorizonHours = 2, WholeActions = whole };
        var run = EventLoop.Run(start, new CraftRates(), "skill", new WorldGoal.Xp(Skill, 1000), new HoldPolicy("amulet", null), options);

        // Five boosted crafts in half an hour, eight unboosted in the next hour, then idle.
        Assert.Equal(180, run.End.Xp[Skill].Value, 8);
        Assert.Equal(13, run.End.Stock("amulet"), 8);
        Assert.Equal(0, run.End.Stock("potion"), 8);
        Assert.Equal(0, run.End.Stock("ore"), 8);
        Assert.Equal(0.5, run.Events.Single(e => e.Event is InputRunsOut { Item: "potion" }).Hours, 8);
        Assert.Equal(1.5, run.Events.Single(e => e.Event is InputRunsOut { Item: "ore" }).Hours, 8);
        Assert.Equal(1, run.Stretches.Where(s => s.Variant == PlanRow.NoPotion && s.Running).Sum(s => s.Hours), 8);
    }

    private sealed class CountingFastest : IActivityPolicy
    {
        public List<double> Hours { get; } = [];
        public List<bool> Leaving { get; } = [];
        public PlanRow? Choose(Choice c)
        {
            Hours.Add(c.Hours);
            Leaving.Add(c.LeavingNow);
            return Planner.PickFastest(c.Rows);
        }
    }

    // An away period later in the run starts on time; without one the gap events never fire.
    [Fact]
    public void Away_period_later_and_horizon()
    {
        var o = new LoopOptions { IsFree = _ => true, Away = [new AwayPeriod(1, 2)] };
        var run = EventLoop.Run(At(0), new Rates(), "skill", new WorldGoal.Xp(Skill, 1e7), new Fixed("slow"), o with { HorizonHours = 5 });
        Assert.False(run.Reached);
        Assert.Equal(5, run.Hours, 9);
        Assert.Equal(1, run.Events.Single(e => e.Event is AwayStarts).Hours, 9);
        Assert.Equal(3, run.Events.Single(e => e.Event is SessionStarts).Hours, 9);
        Assert.DoesNotContain(run.Events, e => e.Event is OfflineCapReached);
        Assert.Equal(500, run.End.Xp[Skill].Value, 6);
        Assert.Equal(run.Start.Time.AddHours(5), run.End.Time);
    }

    // Same inputs, same run: events and the end snapshot match exactly.
    [Fact]
    public void Runs_are_deterministic()
    {
        var o = new LoopOptions { WholeActions = true, IsFree = _ => true, Away = [new AwayPeriod(0.5, 3)] };
        WorldRun Go() => EventLoop.Run(At(0), new Rates(withLate: true), "skill", new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(9)), new FastestPolicy(), o);
        var a = Go();
        var b = Go();
        Assert.Equal(a.Events.Select(e => (e.Hours, e.Event.GetType().Name, e.Event.Key)), b.Events.Select(e => (e.Hours, e.Event.GetType().Name, e.Event.Key)));
        Assert.Equal(a.End.Hash, b.End.Hash);
        Assert.Equal(a.End, b.End);
    }

    // Technique level-ups fire for every technique a course trains, or only the goal's (today's planner).
    [Fact]
    public void Technique_events_all_or_goal_only()
    {
        var rates = new TechRates();
        var goal = new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(10));
        var all = EventLoop.Run(At(0), rates, "skill", goal, new Fixed("course"));
        var only = EventLoop.Run(At(0), rates, "skill", goal, new Fixed("course"), new LoopOptions { Techniques = TechniqueEvents.GoalOnly });
        Assert.Contains(all.Events, e => e.Event is TechniqueLevelUp);
        Assert.DoesNotContain(only.Events, e => e.Event is TechniqueLevelUp);
        Assert.Equal(all.Hours, only.Hours, 9);
        Assert.True(all.End.Techniques["T:A"].Value > 0);
    }

    private sealed class TechRates : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Skill;
        public int TechniqueCap(string techniqueId) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey) =>
            [new("course", "Course", true, 1, 100, 10, new Dictionary<string, double>(), new Dictionary<string, double>(),
                Progress: new Dictionary<string, double> { ["T:A"] = 500 })];
    }

    [Fact]
    public void Offline_cap_from_modifiers()
    {
        Assert.Equal(24, OfflineCap.Hours(new ModifierSet()));
    }

    // The script policy replays a step's stretches by level.
    [Fact]
    public void Script_policy_follows_segments()
    {
        PlanSegment Seg(string row, int from, int to) => new("skill", row, row, from, to, 0, 0, 0);
        var policy = new ScriptPolicy(Skill, [Seg("slow", 1, 4), Seg("fast", 4, 6)]);
        var run = EventLoop.Run(At(0), new Rates(), "skill", new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(6)), policy,
            new LoopOptions { IsFree = _ => true });
        Assert.Equal([("slow", 1, 4), ("fast", 4, 6)], run.Merged().Select(m => (m.RowId!, m.FromLevel, m.ToLevel)).ToList());
    }

    // ---- lanes (Phase 4a) --------------------------------------------------------------------------------------

    /// <summary>A lane that every <see cref="Every"/> hours adds <see cref="Ore"/> ore and <see cref="Xp"/> XP to a skill.</summary>
    private sealed class Drip(string id, double every, double ore, string skill = "", double xp = 0) : ILane
    {
        public string Id => id;
        public int Fired;

        private sealed record Tick(string L) : LaneEvent(L)
        {
            public override EventKind Kind => EventKind.RateChange;
        }

        // Ticks at every, 2·every, … (a test lane keeps its count itself; real lanes keep theirs in the snapshot).
        public (double At, LaneEvent Event)? Next(LaneView view) => ((Fired + 1) * every, new Tick(id));

        public LaneOutcome Fire(LaneEvent e, LaneView view)
        {
            Fired++;
            var w = view.World;
            if (ore > 0) w = w with { Bank = w.Bank.SetItem("ore", new Flow((w.Bank.TryGetValue("ore", out var f) ? f.Value : 0) + ore)) };
            if (xp > 0) w = w with { Xp = w.Xp.SetItem(skill, new Flow((w.Xp.TryGetValue(skill, out var x) ? x.Value : 0) + xp)) };
            return new LaneOutcome(w, ImmutableHashSet.Create(WorldInput.Bank));
        }
    }

    // A stalled action restarts when a lane brings its input: InputRunsOut, then InputAvailable at the lane's tick.
    [Fact]
    public void Lane_brings_inputs_back()
    {
        double start = ExperienceTable.XpForLevel(3);
        var lane = new Drip("drip", 2, 3);
        var run = EventLoop.Run(At(start, ore: 1), new Rates(), "skill", new WorldGoal.Actions(1e6), new Fixed("fast"),
            new LoopOptions { Lanes = [lane], HorizonHours = 10 });
        var outs = run.Events.Where(e => e.Event is InputRunsOut).Select(e => e.Hours).ToList();
        var backs = run.Events.Where(e => e.Event is InputAvailable).Select(e => e.Hours).ToList();
        // 1 ore lasts 0.5 h; each tick at 2, 4, 6… brings 3 (1.5 h of work).
        Assert.Equal(0.5, outs[0], 9);
        Assert.Equal(2, backs[0], 9);
        Assert.Equal(3.5, outs[1], 9);
        Assert.Equal(4, backs[1], 9);
        // Working hours: 0.5 + 1.5 × 4 (ticks at 2, 4, 6, 8) = 6.5 at 20 actions/h by hour 10.
        Assert.Equal(20 * 6.5, run.Stretches.Sum(x => x.Actions), 6);
        Assert.Contains(run.Stretches, x => !x.Running && x.Hours > 0);
    }

    // XP a lane gives fires level-up events for each level it crosses.
    [Fact]
    public void Lane_xp_fires_level_ups()
    {
        var lane = new Drip("xp", 1, 0, "S:Other", ExperienceTable.XpForLevel(3));
        var run = EventLoop.Run(At(0), new Rates(), "skill", new WorldGoal.Xp(Skill, 1e9), new Fixed("slow"),
            new LoopOptions { Lanes = [lane], HorizonHours = 1.5, IsFree = _ => true });
        var ups = run.Events.Where(e => e.Event is LevelUp { Skill: "S:Other" }).Select(e => ((LevelUp)e.Event).Level).ToList();
        Assert.Equal([2, 3], ups);
        Assert.All(run.Events.Where(e => e.Event is LevelUp { Skill: "S:Other" }), e => Assert.Equal(1, e.Hours, 9));
    }

    // Whole actions stay whole when a lane event cuts into an action: level-ups land where they would without lanes.
    [Fact]
    public void Whole_actions_survive_lane_interruptions()
    {
        var goal = new WorldGoal.Xp(Skill, ExperienceTable.XpForLevel(6));
        var o = new LoopOptions { WholeActions = true, IsFree = _ => true };
        var plain = EventLoop.Run(At(0), new Rates(), "skill", goal, new Fixed("slow"), o);
        var cut = EventLoop.Run(At(0), new Rates(), "skill", goal, new Fixed("slow"), o with { Lanes = [new Drip("noop", 0.0137, 0)] });
        var a = plain.Events.Where(e => e.Event is LevelUp or GoalReached).Select(e => e.Hours).ToList();
        var b = cut.Events.Where(e => e.Event is LevelUp or GoalReached).Select(e => e.Hours).ToList();
        Assert.True(a.Count == b.Count, string.Join(", ", cut.Events.Where(e => e.Event is not LaneEvent).Select(e => $"{e.Hours:0.####} {e.Event}")));
        for (int i = 0; i < a.Count; i++) Assert.Equal(a[i], b[i], 9);
        Assert.Equal(plain.Hours, cut.Hours, 9);
        Assert.True(cut.Events.Count(e => e.Event is LaneEvent) > 100);
    }

    [Fact]
    public void Crossing_the_skill_cap_only_fires_real_level_events_and_still_reaches_a_virtual_xp_target()
    {
        double start = ExperienceTable.XpForLevel(99) - 25;
        double goal = ExperienceTable.XpForLevel(101);
        var run = EventLoop.Run(At(start), new Rates(true), "skill", new WorldGoal.Xp(Skill, goal), new Fixed("late"));
        Assert.True(run.Reached);
        Assert.Equal((goal - start) / 1000, run.Hours, 8);
        Assert.Equal(goal, run.End.Xp[Skill].Value, 7);
        Assert.Equal(99, Assert.Single(run.Events.Select(e => e.Event).OfType<LevelUp>()).Level);
        Assert.IsType<GoalReached>(run.Events[^1].Event);
        Assert.Equal(98, run.Stretches[0].FromLevel);
        Assert.Equal(99, run.Stretches[^1].ToLevel);
    }
}
