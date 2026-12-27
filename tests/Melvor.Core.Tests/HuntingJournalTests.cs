// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class HuntingJournalTests
{
    private static HuntingStats Stats(int journal, bool discovered = true) => new(
        1000, 1000, 1000, 1000, 1000, 1, 1, 1, 0, discovered, journal,
        1, 0, 0, 0, 0, 0, 0, 0, journal >= 2 ? 1 : 0, journal >= 2 ? 1 : 0, 0, journal >= 2 ? 100 : 1,
        1, 10, [new ProductRoll("fur", 1, 1)], [], [("rare", 1)], "trap", null, false);

    private static HuntingSim Hunt(double xp, bool discovered = true, int? target = null) =>
        new((_, jl, _, _) => Stats(jl, discovered), 0, xp, 100, 0, id => id,
            _ => ("Rare", [("medal", 1, 1, true)]), new SimStop(StopKind.Hours, 15.0 / 3600), 5)
        {
            JournalTarget = target, FindAny = new HashSet<string> { "medal" },
        };

    [Fact]
    public void Tracking_can_finish_a_level_before_a_trap_or_apply_the_level_to_this_species_roll()
    {
        double need = MoreProgressReader.JournalXpFor(2);
        var reached = Hunt(need - 1, target: 2);
        var track = reached.Run();
        Assert.Equal(need, reached.JournalXp);
        Assert.Equal(2, track.Hours * 3600, 9);
        Assert.Equal(0, track.XpGained);
        Assert.Equal(1, reached.RequiredTraps);
        Assert.Empty(track.Spent);
        Assert.Empty(track.Gained);
        var rare = Hunt(need - 1);
        var catchResult = rare.Run();
        Assert.Equal(3, catchResult.Hours * 3600, 9);
        Assert.Equal("medal", rare.Found);
        Assert.Equal(1, catchResult.Occurrences["rare"]);
        Assert.Equal(1, catchResult.Occurrences["medal"]);
        Assert.Equal(2, catchResult.Gained["medal"]);
        Assert.Equal(1, catchResult.Spent["trap"]);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 6)]
    public void Catch_awards_journal_xp_even_if_undiscovered_and_uses_the_new_rewards(bool discovered, int seconds)
    {
        double need = MoreProgressReader.JournalXpFor(2);
        var sim = Hunt(need - 10, discovered, 2);
        var caught = sim.Run();
        Assert.Equal(seconds, caught.Hours * 3600, 9);
        Assert.Equal(need + (discovered ? 1 : 0), sim.JournalXp);
        Assert.InRange(caught.XpGained, 52, 132);
        Assert.Equal(2, caught.Gained["fur"]);
        Assert.Empty(caught.Occurrences);
    }

    [Fact]
    public void Tracking_after_a_failed_attempt_needs_another_trap_even_when_the_level_finishes_before_the_catch()
    {
        var sim = new HuntingSim((_, jl, _, _) => Stats(jl) with { TrapBase = 0 },
            0, MoreProgressReader.JournalXpFor(2) - 2, 2, 0, id => id, _ => ("", []),
            new SimStop(StopKind.Hours, 1), 5) { JournalTarget = 2 };
        var result = sim.Run();
        Assert.Equal(2, sim.RequiredTraps);
        Assert.Equal(4, result.Hours * 3600, 9);
        Assert.Equal(1, result.Spent["trap"]);
        Assert.Equal(1, result.Counters["Missed attempts"]);
        Assert.Equal(2, result.Counters["Tracking steps"]);
        Assert.Empty(result.Gained);
    }

    private const string Entity = Hunting.Entity, Key = WorldSims.Hunting;
    private const string Chicken = "MelvorBase:WildChicken", Caribou = "MelvorBase:WildCaribou";
    private const string Tame = "MelvorBase:TameCaribou", Snare = "MelvorBase:BasicSnare", Craft = "MelvorBase:Crafting";
    private const string Egg = "MelvorBase:GoldenEggCollectable", Golden = "MelvorBase:GoldenChicken";

    private static WorldSnapshot World(int level = 86) => new()
    {
        Time = DateTime.UnixEpoch,
        Xp = WorldSnapshot.Empty<Flow>().Add(Entity, new Flow(ExperienceTable.XpForLevel(level))),
    };

    private static HuntingGoal Named() => HuntingGoal.Create(TestEnv.Data, "task", GuildMeasure.NamedSpecies, 1, species: Tame)!;
    private static SearchOptions Options(int count = 1, bool free = false, bool craft = false) => new()
    {
        Fork = new ForkOptions { HuntingSamples = count },
        Loop = new LoopOptions { IsFree = free ? _ => true : null, Suppliers = craft ? ["crafting"] : [] },
    };

    private sealed class Rates(int craftLevel = 1, bool chicken = false) : IWorldRates
    {
        public PlanLists Lists { get; init; } = PlanLists.None;
        public string? SkillEntity(string key) => key switch
        {
            Key => Entity, "crafting" => Craft, ProductGoal.Inventory => ProductGoal.BankEntity, _ => null,
        };
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var empty = WorldSnapshot.Empty<double>();
            if (key == Key)
            {
                var animals = new List<PlanRow>
                {
                    new(Caribou, "Wild Caribou", ExperienceTable.SkillLevel(w.Xp[Entity].Value) >= 80, 80, 100, 1, empty, empty),
                };
                if (chicken) animals.Add(new(Chicken, "Wild Chicken", true, 1, 100, 1, empty, empty));
                return animals;
            }
            if (key != "crafting") return [];
            bool unlocked = ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(Craft).Value) >= craftLevel;
            return [
                new("practice", "Practice", true, 1, 83, 1, empty, empty),
                new(Snare, "Snares", unlocked, craftLevel, 0, 100, empty.Add(Snare, 100), empty),
            ];
        }
    }

    [GameDataFact]
    public void All_seventeen_Guild_conditions_bind_to_configured_journals_or_distinct_saved_discoveries()
    {
        var data = TestEnv.Data;
        var lk = new Lookups(data, TestEnv.Index);
        var tasks = new WorldSkillTasks(lk, new CalcView(lk, null),
            new MasteryView(lk, null, new EnemyView(lk, new ItemView(lk, null))));
        var world = World() with
        {
            Journal = WorldSnapshot.Empty<JournalEntry>()
                .Add(Chicken, new(true, new Flow(MoreProgressReader.JournalXpFor(20))))
                .Add(Caribou, new(true, new Flow(MoreProgressReader.JournalXpFor(20) - 1))),
            JournalCounts = new JournalCounts(2, 1),
            Statistics = WorldSnapshot.Empty<double>().Add(HuntingGoal.SpeciesKey(Golden), 20)
                .Add(HuntingGoal.SpeciesKey(Tame), 1).Add(HuntingGoal.ItemKey(Egg), 80)
                .Add(HuntingGoal.ItemKey("MelvorBase:Dreamleaf"), 600)
                .Add(HuntingGoal.ItemKey("MelvorBase:AdamantPlatelegsCollectable"), 1)
                .Add(HuntingGoal.SpeciesKey("T:Unknown"), 20),
        };
        var all = new MasteryGuild(data).AnalyzeSkill(Entity, world.GuildTasks, world.State(data))!.Tasks;
        var journal = all.Where(t => tasks.Supports(t.TaskId)).Select(t => (saved: t, task: tasks.Resolve(world, new("skilltask", TaskId: t.TaskId))))
            .Where(x => x.task.Info.JournalTask).ToList();
        Assert.Equal(17, journal.Count);
        foreach (var (saved, task) in journal)
        {
            var goal = Assert.IsType<HuntingGoal>(task.Goal(world));
            var work = goal.Target;
            Assert.Equal(saved.ConditionMax, work.Max);
            Assert.Equal(Math.Min(work.Max, saved.ConditionProgress!.Value), work.Read(world));
            Assert.Equal(work.Read(world), task.Info.Progress);
            Assert.Equal(saved.Complete, work.Left(world) == 0);
            Assert.Null(task.Info.Unavailable);
            Assert.Equal(work.Read(world), work.Read(world with { JournalCounts = new(70, 32) }));
        }
        var book = HuntingBook.For(data);
        Assert.Equal(44, book.Animals.Count);
        Assert.Equal(71, book.SpeciesCounters.Count);
        Assert.Equal(35, book.CollectableCounters.Count);
        Assert.Equal(6, journal.Count(x => x.task.Work!.Measure == GuildMeasure.JournalLevels));
        Assert.Equal(5, journal.Count(x => x.task.Work!.Measure == GuildMeasure.RareSpecies));
        Assert.Equal(4, journal.Count(x => x.task.Work!.Measure == GuildMeasure.Collectables));
        Assert.Equal(2, journal.Count(x => x.task.Work!.Measure == GuildMeasure.NamedSpecies));
        Assert.Null(HuntingGoal.Create(data, "x", GuildMeasure.JournalLevels, 1, 26));
        Assert.Null(HuntingGoal.Create(data, "x", GuildMeasure.RareSpecies, 72));
        Assert.Null(HuntingGoal.Create(data, "x", GuildMeasure.NamedSpecies, 1, species: Egg));
    }

    [GameDataFact]
    public void A_named_species_matches_each_seeded_tick_run_including_its_timing_rewards_journal_and_trap_cost()
    {
        var world = World() with { Bank = WorldSnapshot.Empty<Flow>().Add(Snare, new Flow(50000)) };
        var forecast = HuntingForecast.Solve(world, new Rates(), Named(), Options(12));
        var sample = HuntingForecast.Prepare(world, new Rates(), Named(), Options(12), 12);
        var times = new List<double>();
        Assert.Equal(12, forecast.Times.Count);
        Assert.Equal(1, forecast.ReachedChance, 9);
        for (int i = 0; i < forecast.Times.Count; i++)
        {
            var sim = WorldSims.Build(TestEnv.Data, world, Key, new SimLoadout(Caribou),
                new SimStop(StopKind.Event, 1, Tame), seed: 71237 + i * 1000003)!.Sim.WithAurora(null);
            var expected = sim.Run();
            var run = sample(i);
            times.Add(expected.Hours);
            var step = Assert.Single(run.Stretches);
            Assert.Equal(Tame, step.Hunt!.Found);
            Assert.Equal(Snare, step.Hunt.Trap);
            Assert.Equal(1, step.TaskProgress);
            Assert.Equal(expected.Hours, run.Hours);
            Assert.Equal(expected.XpGained, run.End.Xp[Entity].Value - world.Xp[Entity].Value, 6);
            Assert.Equal(Assert.IsType<HuntingSim>(sim).JournalXp, run.End.Journal[Caribou].Xp.Value);
            Assert.Equal(expected.Spent[Snare], world.Stock(Snare) - run.End.Stock(Snare));
            Assert.Equal(expected.Counters["Catches"], step.Actions);
            Assert.Equal(expected.Counters["Tracking steps"], step.Hunt.Tracks);
            Assert.Equal(expected.Counters["Trap attempts"], step.Hunt.Attempts);
            Assert.Equal(expected.Gained.Count, step.Gives.Count);
            foreach (var (id, quantity) in expected.Gained)
            {
                Assert.Equal(quantity, run.End.Stock(id));
                Assert.Equal(quantity, step.Gives[id]);
                Assert.Contains(id, run.End.Found);
            }
            Assert.Equal(1, run.End.Statistics[HuntingGoal.SpeciesKey(Tame)]);
        }
        Assert.Equal(times.Order(), forecast.Times);
        Assert.Equal(times.Order().ElementAt(10), forecast.HoursAt(.84));
        Assert.Equal(times[forecast.ExampleIndex], forecast.Example.Hours);
        Assert.Equal(forecast.Hours, forecast.Example.Hours);
        Assert.Equal(11d / 12, forecast.ChanceBy(forecast.Hours), 9);
    }

    [GameDataFact]
    public void Missing_traps_need_funding_and_can_require_training_before_crafting()
    {
        var world = World();
        var goal = Named();
        var noTraps = HuntingForecast.Solve(world, new Rates(), goal, Options());
        var failed = noTraps.Example;
        Assert.False(failed.Reached);
        Assert.Empty(failed.Stretches);
        Assert.Contains("Snare", Assert.IsType<Stuck>(failed.Events.Last().Event).Why);
        var paid = HuntingForecast.Solve(world, new Rates(2), goal, Options(craft: true)).Example;
        Assert.True(paid.Reached);
        Assert.Equal("practice", paid.Stretches[0].RowId);
        Assert.Equal(83, paid.End.Xp[Craft].Value);
        Assert.Equal(1, paid.Stretches[0].Hours);
        var hunt = Assert.Single(paid.Stretches, s => s.Hunt is not null);
        var crafted = paid.Stretches.Sum(s => s.Gives.GetValueOrDefault(Snare));
        Assert.Equal(hunt.Hunt!.RequiredTraps, crafted, 9);
        Assert.Equal(crafted - hunt.Costs[Snare], paid.End.Stock(Snare), 9);
        Assert.Equal(1 + crafted / 100 + hunt.Hours, paid.Hours, 9);
        Assert.Equal(paid.Hours, (paid.End.Time - world.Time).TotalHours, 8);
        Assert.Equal(0, goal.Target.Left(paid.End));
    }

    [GameDataFact]
    public void Trapless_requires_both_levels_and_uses_no_inventory()
    {
        var world = World(95);
        var goal = Named();
        var below = world with { Xp = world.Xp.Add("MelvorBase:Strength", new Flow(ExperienceTable.XpForLevel(92) - 1)) };
        Assert.False(HuntingForecast.Solve(below, new Rates(), goal, Options()).Example.Reached);
        var ready = world with { Xp = world.Xp.Add("MelvorBase:Strength", new Flow(ExperienceTable.XpForLevel(92))) };
        var route = HuntingForecast.Solve(ready, new Rates(), goal, Options()).Example;
        Assert.True(route.Reached);
        var hunt = Assert.Single(route.Stretches);
        Assert.Null(hunt.Hunt!.Trap);
        Assert.Equal(0, hunt.Hunt.RequiredTraps);
        Assert.Equal(Tame, hunt.Hunt.Found);
        Assert.Empty(hunt.Costs);
    }

    [GameDataFact]
    public void Unlock_training_stops_at_the_named_animal_and_preserves_every_gain()
    {
        var world = World();
        world = world with { Xp = world.Xp.SetItem(Entity, new Flow(ExperienceTable.XpForLevel(80) - 0.1)) };
        var route = HuntingForecast.Solve(world, new Rates(chicken: true), Named(), Options(free: true)).Example;
        Assert.True(route.Reached);
        var train = route.Stretches.First();
        Assert.True(train.Hunt!.Training);
        Assert.Equal(Chicken, train.RowId);
        Assert.Equal(1, train.Actions);
        Assert.Equal(0, train.TaskProgress);
        Assert.Equal(80, train.ToLevel);
        Assert.Equal(Tame, route.Stretches.Last().Hunt!.Found);
        Assert.Equal(2, route.End.Journal.Count);
        Assert.Equal(route.Stretches.Sum(s => s.Hours * s.XpPerHour), route.End.Xp[Entity].Value - world.Xp[Entity].Value, 6);
        Assert.Contains(route.Events, e => e.Event is LevelUp { Level: 80 });
    }

    [GameDataFact]
    public void A_journal_milestone_can_require_a_trap_but_no_completed_catch()
    {
        var start = World() with
        {
            Journal = WorldSnapshot.Empty<JournalEntry>()
                .Add(Caribou, new(true, new Flow(MoreProgressReader.JournalXpFor(20) - 0.1))),
        };
        var goal = HuntingGoal.Create(TestEnv.Data, "task", GuildMeasure.JournalLevels, 1, 20)!;
        var run = HuntingForecast.Solve(start, new Rates(), goal, Options(craft: true)).Example;
        Assert.True(run.Reached);
        var step = run.Stretches.Last();
        Assert.Equal(0, step.Actions);
        Assert.Equal(1, step.Hunt!.Tracks);
        Assert.Equal(0, step.Hunt.Attempts);
        Assert.Equal(20, step.Hunt.ToLevel);
        Assert.Equal(1, step.Hunt.RequiredTraps);
        Assert.Equal(1, run.End.Stock(Snare), 9);
        Assert.Equal(start.Xp[Entity].Value, run.End.Xp[Entity].Value);
        Assert.Equal(1, step.TaskProgress);
        Assert.Empty(step.Costs);
    }

    [GameDataFact]
    public void A_collectable_requires_the_extra_drop_and_repeats_cannot_finish_the_next_goal()
    {
        const string antler = "MelvorBase:FrostcrownAntlerCollectable", frost = "MelvorBase:FrostcrownCaribou";
        var world = World() with
        {
            Statistics = WorldSnapshot.Empty<double>().Add(HuntingGoal.SpeciesKey(frost), 10),
            JournalCounts = new JournalCounts(1, 0),
        };
        var goal = HuntingGoal.Create(TestEnv.Data, "task", GuildMeasure.Collectables, 1)!;
        var trials = Enumerable.Range(0, 10).Select(HuntingForecast.Prepare(world, new Rates(), goal, Options(free: true), 10)).ToList();
        Assert.Contains(trials, l => l.End.Statistics[HuntingGoal.SpeciesKey(frost)] > 11);
        for (int i = 0; i < trials.Count; i++)
        {
            var run = trials[i];
            var step = Assert.Single(run.Stretches);
            Assert.True(run.Reached);
            Assert.Equal(antler, step.Hunt!.Found);
            Assert.Equal(1, step.TaskProgress);
            Assert.Equal(1, run.End.JournalCounts.Collectables);
            Assert.Equal(step.Gives[antler], run.End.Statistics[HuntingGoal.ItemKey(antler)]);
            Assert.InRange(step.Gives[antler], 1, 2);
            var expected = WorldSims.Build(TestEnv.Data, world, Key, new SimLoadout(Caribou, Unlimited: true),
                new SimStop(StopKind.Event, 1, antler), seed: 71237 + i * 1000003)!.Sim;
            Assert.Equal(expected.WithAurora(null).Run().Hours, step.Hours);
        }
        var end = trials[0].End with { Bank = WorldSnapshot.Empty<Flow>() };
        var next = HuntingGoal.Create(TestEnv.Data, "task", GuildMeasure.Collectables, 2)!;
        Assert.Equal(1, next.Target.Read(end));
        var blocked = HuntingForecast.Solve(end, new Rates(), next, Options(free: true));
        Assert.Equal(0, blocked.ReachedChance);
        Assert.Empty(blocked.Example.Stretches);
    }

    [GameDataFact]
    public void The_journal_stops_for_cancellation_and_does_not_report_dates_past_the_clock_limit()
    {
        var options = Options(8, free: true);
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => HuntingForecast.Solve(World(), new Rates(), Named(),
            options with { Fork = options.Fork with { Cancellation = cancel.Token } }, (_, _) => cancel.Cancel()));
        var world = World() with { Time = DateTime.MaxValue.AddSeconds(-1) };
        var result = HuntingForecast.Solve(world, new Rates(), Named(), Options(free: true));
        Assert.True(result.Incomplete);
        Assert.Equal(0, result.ReachedChance);
        Assert.Equal(Stuck.DateLimit, Assert.IsType<Stuck>(result.Example.Events.Last().Event).Why);
    }

    [GameDataFact]
    public void The_journal_can_change_trap_or_go_trapless_when_the_usual_supplies_are_excluded()
    {
        const string other = "MelvorBase:ReinforcedSnare";
        var world = World(95) with { Bank = WorldSnapshot.Empty<Flow>().Add(Snare, new Flow(5000)) };
        var free = Options(free: true);
        var normal = HuntingForecast.Solve(world, new Rates(), Named(), free).Example;
        Assert.Equal(Snare, Assert.Single(normal.Stretches).Hunt!.Trap);
        var exclude = new HashSet<string> { Snare };
        var limited = new Rates { Lists = new PlanLists(PlanLists.None.Free, exclude) };
        var changed = HuntingForecast.Solve(world, limited, Named(), free).Example;
        Assert.True(changed.Reached);
        Assert.Equal(other, Assert.Single(changed.Stretches).Hunt!.Trap);
        Assert.Equal(5000, changed.End.Stock(Snare));
        var all = Hunting.TrapsOfType(TestEnv.Data, "MelvorBase:Snare").Select(t => t.Id).ToHashSet();
        var noSnares = new Rates { Lists = new PlanLists(PlanLists.None.Free, all) };
        Assert.False(HuntingForecast.Solve(world, noSnares, Named(), free).Reached);
        var ready = world with { Xp = world.Xp.Add("MelvorBase:Strength", new Flow(ExperienceTable.XpForLevel(92))) };
        var fallback = HuntingForecast.Solve(ready, noSnares, Named(), free).Example;
        Assert.True(fallback.Reached);
        Assert.Null(Assert.Single(fallback.Stretches).Hunt!.Trap);
    }
}
