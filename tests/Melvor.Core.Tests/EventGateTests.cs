// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>
/// The Phase 3 equivalence gate (EVENT_WORLD_MODEL §6): for every calculator skill, "train to level X" on the event loop
/// gives the same hours and steps as today's planner, on the live save and the planner's own rates. Inputs are free (the
/// whitelist holds every item), so the planner's sub-steps for inputs stay out: the gate is about the level loop.
/// </summary>
public class EventGateTests(ITestOutputHelper output)
{
    private const int Levels = 10;

    private static PlannerView Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = TestEnv.Watch();
        var view = new ItemView(lk, watch);
        var enemies = new EnemyView(lk, view);
        var calc = new CalcView(lk, watch);
        view.Calc = calc;
        var combat = new CombatView(lk, enemies, watch);
        var sim = new SimView(lk, watch, combat, enemies) { Calc = calc };
        var mastery = new MasteryView(lk, watch, enemies);
        return new PlannerView(lk, watch, calc, view, sim, mastery, combat);
    }

    private static ImmutableSortedDictionary<string, Flow> Flows(IReadOnlyDictionary<string, double> values) =>
        WorldSnapshot.Empty<Flow>().AddRange(values.Select(kv => KeyValuePair.Create(kv.Key, new Flow(kv.Value))));

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

    [SaveFact]
    public void Train_to_level_matches_todays_planner_for_every_skill()
    {
        var planner = Setup();
        var ctx = planner.Context(new PlanRequestDto([]));
        var free = TestEnv.Data.OfType("Item").Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var lists = new PlanLists(free, new HashSet<string>());
        var world = new WorldSnapshot { Xp = Flows(ctx.Xp), Bank = Flows(ctx.Bank), Techniques = Flows(ctx.Techniques) };
        var rates = new PlanRatesWorld(ctx.Rates);
        var continuous = new LoopOptions { IsFree = free.Contains, Techniques = TechniqueEvents.GoalOnly };
        var whole = continuous with { WholeActions = true };
        var problems = new List<string>();
        int compared = 0;
        // Planner segments describe XP levels. The game uses capped skill
        // levels for rates and unlocks, even while XP continues to accrue.
        static int Gameplay(int level) => Math.Min(level, ExperienceTable.SkillCap);

        foreach (var (key, entity) in CalcView.SkillKeys)
        {
            int level = ExperienceTable.LevelFromXp(ctx.Xp.GetValueOrDefault(entity), Planner.LevelCap);
            if (level >= Planner.LevelCap) continue;
            int target = Math.Min(Planner.LevelCap, level + Levels);
            double goalXp = ExperienceTable.XpForLevel(target);
            var result = new Planner(ctx.Rates, ctx.Xp, ctx.Bank, lists: lists, techniqueXp: ctx.Techniques)
                .Run([new SkillLevelGoal("g", key, target, LevelMethod.Fastest, [])]);
            var step = Assert.Single(result.Steps);
            var goal = new WorldGoal.Xp(entity, goalXp);

            var fastest = EventLoop.Run(world, rates, key, goal, new FastestPolicy(), continuous);
            var script = EventLoop.Run(world, rates, key, goal, new ScriptPolicy(entity, step.Segments), continuous);
            var rounded = EventLoop.Run(world, rates, key, goal, new ScriptPolicy(entity, step.Segments), whole);
            compared++;
            output.WriteLine($"{key} {level}→{target}: planner {step.Hours:0.####} h in {step.Segments.Count} stretches ({step.Reached}); " +
                $"loop {fastest.Hours:0.####} h, whole actions {rounded.Hours:0.####} h; {fastest.Events.Count} events");

            Same("fastest", fastest);
            Same("script", script);
            if (step.Reached)
            {
                Assert.Equal(level, step.Segments[0].FromLevel);
                Assert.Equal(target, step.Segments[^1].ToLevel);
            }
            foreach (var run in new[] { fastest, script, rounded })
                Assert.All(run.Events.Select(e => e.Event).OfType<LevelUp>(),
                    e => Assert.InRange(e.Level, 1, ExperienceTable.SkillCap));

            // Whole actions may overshoot the XP threshold by part of one action.
            var m = rounded.Merged();
            if (rounded.Reached != step.Reached) problems.Add($"{key} whole: reached {rounded.Reached} vs {step.Reached}");
            else if (step.Reached)
            {
                double xp = rounded.End.Xp.GetValueOrDefault(entity).Value;
                if (xp < goalXp && !Close(xp, goalXp)) problems.Add($"{key} whole: {xp} XP short of {goalXp}");
                if (!m.Select(x => (x.RowId, x.Variant, x.FromLevel, x.ToLevel)).SequenceEqual(
                    step.Segments.Select(x => ((string?)x.RowId, x.Variant, Gameplay(x.FromLevel), Gameplay(x.ToLevel)))))
                    problems.Add($"{key} whole: rows/levels {Rows(m)} vs {Rows(step.Segments)}");
                // One action's time per event at most (an action's leftover XP carries on, so a slower next row can even gain).
                double slack = rounded.Stretches.Where(x => x.Running && x.Actions > 0).Sum(x => x.Hours / x.Actions);
                if (Math.Abs(rounded.Hours - step.Hours) > slack + 1e-9)
                    problems.Add($"{key} whole: {rounded.Hours} h vs {step.Hours} h (slack {slack})");
            }

            void Same(string name, WorldRun run)
            {
                if (run.Reached != step.Reached)
                {
                    problems.Add($"{key} {name}: reached {run.Reached} vs {step.Reached} ({string.Join("; ", step.Notes)})");
                    return;
                }
                if (!Close(run.Hours, step.Hours)) problems.Add($"{key} {name}: {run.Hours} h vs {step.Hours} h");
                var merged = run.Merged();
                if (merged.Count != step.Segments.Count)
                {
                    problems.Add($"{key} {name}: {Rows(merged)} vs {Rows(step.Segments)}");
                    return;
                }
                for (int i = 0; i < merged.Count; i++)
                {
                    var (a, b) = (merged[i], step.Segments[i]);
                    if (a.RowId != b.RowId || a.Variant != b.Variant || a.FromLevel != Gameplay(b.FromLevel) || a.ToLevel != Gameplay(b.ToLevel)
                        || !Close(a.Hours, b.Hours) || !Close(a.Actions, b.Actions) || !Close(a.XpPerHour, b.XpPerHour))
                        problems.Add($"{key} {name} stretch {i}: {a.RowId}/{a.Variant} {a.FromLevel}-{a.ToLevel} {a.Hours} h {a.Actions} " +
                            $"vs {b.RowId}/{b.Variant} {b.FromLevel}-{b.ToLevel} {b.Hours} h {b.Actions}");
                }
                double xp = run.End.Xp.TryGetValue(entity, out var f) ? f.Value : 0;
                if (step.Reached && !Close(xp, goalXp)) problems.Add($"{key} {name}: {xp} XP vs target {goalXp}");
                double gained = step.Skills.FirstOrDefault(sk => sk.Skill == entity)?.XpGained ?? 0;
                if (!Close(xp - ctx.Xp.GetValueOrDefault(entity), gained)) problems.Add($"{key} {name}: XP gained {xp - ctx.Xp.GetValueOrDefault(entity)} vs {gained}");
                foreach (var (id, d) in result.BankChange)
                    if (!Close(run.End.Bank.TryGetValue(id, out var bf) ? bf.Value - ctx.Bank.GetValueOrDefault(id) : -ctx.Bank.GetValueOrDefault(id), d))
                        problems.Add($"{key} {name}: bank {id} changed differently ({d} in the planner)");
            }
        }
        Assert.True(compared > 10, $"only {compared} skills compared");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>
    /// Gate 3 (Phase 4): the save's farming plots and pastures running beside the active action change nothing about it.
    /// For every skill but Farming and Ranching (whose XP the lanes add to), "train +10 levels" with the lanes gives the
    /// same stretches (rows, variants, levels, hours, actions) as without; inputs are free, so what the lanes bring to
    /// the bank cannot matter. The lanes' own events are counted.
    /// </summary>
    [SaveFact]
    public void Lanes_beside_leave_the_active_action_unchanged()
    {
        var planner = Setup();
        var ctx = planner.Context(new PlanRequestDto([]));
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = TestEnv.Watch();
        var calc = new CalcView(lk, watch);
        var live = calc.Live!;
        var free = TestEnv.Data.OfType("Item").Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var world = live with { Xp = Flows(ctx.Xp), Bank = Flows(ctx.Bank), Techniques = Flows(ctx.Techniques) };
        var rates = new PlanRatesWorld(ctx.Rates);
        var farm = new WorldFarmRates(lk, calc);
        var lanes = live.Plots.Keys.Select(id => (ILane)new FarmLane(id, farm)).Append(new RanchLane(new WorldRanchRates(lk, calc))).ToList();
        // Every technique level-up is an event, so a course's rates don't depend on where other events split it.
        var bare = new LoopOptions { IsFree = free.Contains, Techniques = TechniqueEvents.All };
        var beside = bare with { Lanes = lanes, MaxEvents = 200_000 };
        var problems = new List<string>();
        int compared = 0;
        foreach (var (key, entity) in CalcView.SkillKeys)
        {
            if (entity is "MelvorBase:Farming" or "MelvorBase:Ranching") continue;
            int level = ExperienceTable.LevelFromXp(ctx.Xp.GetValueOrDefault(entity), Planner.LevelCap);
            if (level >= Planner.LevelCap) continue;
            var goal = new WorldGoal.Xp(entity, ExperienceTable.XpForLevel(Math.Min(Planner.LevelCap, level + Levels)));
            var alone = EventLoop.Run(world, rates, key, goal, new FastestPolicy(), bare);
            var with = EventLoop.Run(world, rates, key, goal, new FastestPolicy(), beside);
            compared++;
            int laneEvents = with.Events.Count(e => e.Event is LaneEvent);
            output.WriteLine($"{key}: {alone.Hours:0.###} h alone, {with.Hours:0.###} h with {laneEvents} lane events");
            if (with.Reached != alone.Reached || !Close(with.Hours, alone.Hours)) problems.Add($"{key}: {with.Hours} h vs {alone.Hours} h alone");
            var (a, b) = (alone.Merged(), with.Merged());
            if (a.Count != b.Count) problems.Add($"{key}: {Rows(b)} vs {Rows(a)}");
            else
                for (int i = 0; i < a.Count; i++)
                    if (a[i].RowId != b[i].RowId || a[i].Variant != b[i].Variant || a[i].FromLevel != b[i].FromLevel || a[i].ToLevel != b[i].ToLevel
                        || !Close(a[i].Hours, b[i].Hours) || !Close(a[i].Actions, b[i].Actions))
                        problems.Add($"{key} stretch {i}: {b[i].RowId} {b[i].FromLevel}-{b[i].ToLevel} {b[i].Hours} h vs {a[i].RowId} {a[i].FromLevel}-{a[i].ToLevel} {a[i].Hours} h");
            if (alone.End.Xp.TryGetValue(entity, out var x0) && with.End.Xp.TryGetValue(entity, out var x1) && !Close(x0.Value, x1.Value))
                problems.Add($"{key}: XP {x1.Value} vs {x0.Value}");
        }
        Assert.True(compared > 10, $"only {compared} skills compared");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static string Rows(IEnumerable<WorldStretch> s) => string.Join(", ", s.Select(x => $"{x.RowId}/{x.Variant} {x.FromLevel}-{x.ToLevel}"));
    private static string Rows(IEnumerable<PlanSegment> s) => string.Join(", ", s.Select(x => $"{x.RowId}/{x.Variant} {x.FromLevel}-{x.ToLevel}"));
}
