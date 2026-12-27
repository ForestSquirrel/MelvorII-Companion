// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class AstrologyEventTests
{
    private const string Entity = Astrology.Entity, Starfall = "MelvorBase:Starfall", Golden = "MelvorBase:GoldenStarfall";
    private const string Deedree = "MelvorBase:Deedree", Slot = "MelvorBase:AstrologyPotion";

    private static WorldSnapshot World(int level = 99) => new()
    {
        Time = new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>()
            .Add(Entity, new Flow(ExperienceTable.XpForLevel(level)))
            .Add("MelvorBase:Woodcutting", new Flow(ExperienceTable.XpForLevel(8))),
    };

    private static WorldSnapshot WithPotion(WorldSnapshot w, string potion, int doses) => w with
    {
        Toolbelts = w.Toolbelts.SetItem(Entity, WorldSnapshot.Empty<ToolSlot>().Add(Slot, new ToolSlot(potion, doses))),
        Bank = w.Bank.Add(potion, new Flow(doses)),
    };

    private static string Key(string id) => ObservationGoal.Statistic + "|" + id;

    // Reference quantiles from the binomial tail sum using exact integer
    // binomial coefficients. Old item-stack waits are orders of magnitude shorter.
    [Theory]
    [InlineData(1, .03 / 98, 2264, 5986, 15042)]
    [InlineData(1, .12 / 98, 566, 1496, 3759)]
    [InlineData(91, .003, 30222, 33484, 38205)]
    [InlineData(1541, .003, 513556, 526657, 544550)]
    [InlineData(4, .000025, 146883, 236150, 401802)]
    [InlineData(19, .000025, 746709, 931730, 1223236)]
    [InlineData(40, .000075, 528896, 616793, 748851)]
    [InlineData(2250, .002, 1124834, 1148558, 1180852)]
    public void The_first_whole_study_to_cross_the_requested_chance_is_used(int need, double p, int median, int practical, int safe)
    {
        var wait = new ObservationWait(need, 1.25, p, 216000d / 166);
        Assert.Equal(0, wait.ChanceBy(1.25));
        Assert.Equal(median, wait.StudiesAt(.5));
        Assert.Equal(practical, wait.StudiesAt(.84));
        Assert.Equal(safe, wait.StudiesAt(.99));
        foreach (var level in Enum.GetValues<LuckLevel>())
        {
            double q = level.Quantile();
            int n = wait.StudiesAt(q);
            Assert.True(wait.ChanceBy(wait.Hours(n)) >= q);
            Assert.True(wait.ChanceBy(wait.Hours(n) - .01 / wait.Rate) < q);
        }
    }

    [Fact]
    public void A_finite_potion_matches_every_path_through_its_last_charge_and_the_following_studies()
    {
        // TickTimer restarts before the last dose is consumed. The fourth
        // study still takes half the normal time and rolls at normal odds.
        var wait = new ObservationWait(3, 5, .15, 2, 3, .7, 4);
        Assert.Equal(6, wait.Hours(4));
        Assert.Equal(6.5, wait.Hours(5));
        for (int n = 0; n <= 12; n++)
        {
            double expected = 0;
            for (int path = 0; path < 1 << n; path++)
            {
                double probability = 1;
                int count = 0;
                for (int i = 0; i < n; i++)
                {
                    bool hit = (path & (1 << i)) != 0;
                    double p = i < 3 ? .7 : .15;
                    probability *= hit ? p : 1 - p;
                    if (hit) count++;
                }
                if (count >= 3) expected += probability;
            }
            Assert.Equal(expected, wait.ByStudy(n), 12);
            Assert.Equal(expected, wait.ChanceBy(wait.Hours(n)), 12);
        }
        var certain = wait with { BoostChance = 1 };
        Assert.Equal(3, certain.StudiesAt(.99));
        Assert.Equal(1, certain.ByStudy(4));
        var delayed = wait with { BoostChance = 0, Chance = 1 };
        Assert.Equal(6, delayed.StudiesAt(.99));
    }

    [GameDataFact]
    public void The_twenty_conditions_bind_to_saved_leaf_events_and_never_to_sighting_logs_or_timed_bonuses()
    {
        var data = TestEnv.Data;
        var lk = new Lookups(data, TestEnv.Index);
        var tasks = new WorldSkillTasks(lk, new CalcView(lk, null),
            new MasteryView(lk, null, new EnemyView(lk, new ItemView(lk, null))));
        var world = World() with
        {
            Statistics = WorldSnapshot.Empty<double>().Add(Key(Starfall), 709).Add(Key(Golden), 6)
                .Add(Key("MelvorBase:MeteorShower"), 20).Add(Key("MelvorBase:IridanObservation1"), 1)
                .Add("MelvorBase:BankItemFound|MelvorBase:GoldenStarfallSightingsLog", 99999),
        };
        var all = new MasteryGuild(data).AnalyzeSkill(Entity, world.GuildTasks, world.State(data))!.Tasks;
        var events = all.Where(t => tasks.Supports(t.TaskId)).Select(t => (saved: t, task: tasks.Resolve(world, new("skilltask", TaskId: t.TaskId))))
            .Where(x => x.task.Info.ObservationTask).ToList();
        Assert.Equal(20, events.Count);
        Assert.Equal(4, events.Count(x => x.task.Study is ObservationGoal { Constellation: not null }));
        foreach (var (saved, task) in events)
        {
            var goal = Assert.IsType<ObservationGoal>(task.Goal(world));
            var work = goal.Work!;
            Assert.Equal(GuildMeasure.AstrologyEvent, work.Measure);
            Assert.Equal(Key(work.Subject!), work.Statistic);
            Assert.Equal(saved.ConditionMax, work.Max);
            Assert.Equal(Math.Min(work.Max, saved.ConditionProgress!.Value), work.Read(world));
            Assert.Equal(work.Read(world), task.Info.Progress);
            Assert.Equal(saved.Complete, work.Left(world) == 0);
            Assert.Equal("sightings", task.Info.Unit);
            Assert.False(task.Info.NodeTask);
        }
        var ten = events.Single(t => t.saved.TaskId == "MelvorBase:AstrologyTask127").task;
        Assert.Equal(4, ten.Work!.Left(world));
        Assert.Null(ObservationGoal.Create(data, "x", "MelvorBase:AstrologyAurora", 1));
        Assert.Null(ObservationGoal.Create(data, "x", "MelvorBase:GoldenStarfallSightingsLog", 1));
        Assert.Null(ObservationGoal.Create(data, "x", "MelvorBase:HydenObservation", 1));
        Assert.Null(ObservationGoal.Create(data, "x", Starfall, 1.25));
    }

    [GameDataFact]
    public void Named_observations_require_their_constellation_and_exact_weight()
    {
        Check("Iridan", "Smithing", 45, 1, 1);
        Check("Arachi", "Magic", 70, 6, 1);
        Check("Hyden", "Prayer", 80, 1, 4);
        Check("Vale", "Cooking", 85, 1, 4);
    }

    private static void Check(string name, string skill, int level, int number, int weight)
    {
        var goal = ObservationGoal.Create(TestEnv.Data, "task", $"MelvorBase:{name}Observation{number}", 1)!;
        Assert.Equal(name, goal.Constellation);
        var start = World(level - 1);
        Assert.Contains(skill, goal.Blocked(start));
        Assert.False(goal.Forecast(start, Luck.Default).Run.Reached);
        start = start with
        {
            Xp = start.Xp.Add("MelvorBase:" + skill, new Flow(ExperienceTable.XpForLevel(8)))
                .SetItem(Entity, new Flow(ExperienceTable.XpForLevel(level) - .5)),
        };
        var (run, wait) = goal.Forecast(start, Luck.Default);
        Assert.True(run.Reached);
        Assert.Equal(.03 * weight / 98, wait!.Chance, 14);
        var steps = run.Merged();
        Assert.Equal(2, steps.Count);
        Assert.Null(steps[0].ObservationChance);
        Assert.Equal(1, steps[0].Actions);
        Assert.Equal(level, steps[0].ToLevel);
        Assert.Equal(steps[0].To, wait.TrainingHours);
        Assert.Equal("MelvorBase:" + name, steps[1].RowId);
        Assert.Equal(weight == 1 ? 5986 : 1496, steps[1].Actions);
        Assert.Equal(wait.Chance, steps[1].ObservationChance);
        Assert.Equal(wait.Hours((int)steps[1].Actions), run.Hours, 10);
        Assert.Equal(0, goal.Work!.Read(run.End));
    }

    [GameDataFact]
    public void Only_useful_equipped_doses_count_and_the_first_unboosted_roll_keeps_the_started_timer()
    {
        const string potion = "MelvorBase:SuperAstrologyPotionP2B";
        var world = WithPotion(World(), potion, 1000);
        var goal = ObservationGoal.Create(TestEnv.Data, "task", Golden, 1)!;
        var (run, wait) = goal.Forecast(world, LuckLevel.Cautious);
        var steps = run.Merged();
        Assert.True(run.Reached);
        Assert.Equal(2, steps.Count);
        Assert.Equal(1000, wait!.Charges);
        Assert.Equal(1000, steps[0].Actions);
        Assert.Equal(1000, steps[0].Costs[potion], 10);
        Assert.Equal(.000025, steps[0].ObservationChance!.Value, 12);
        Assert.Equal(.00002, steps[1].ObservationChance!.Value, 12);
        Assert.Contains("Super Astrology Potion P2-B", steps[0].Name);
        Assert.Empty(steps[1].Costs);
        Assert.Equal(1000, world.Stock(potion));
        Assert.Equal(0, run.End.Stock(potion));
        Assert.Empty(run.End.Toolbelts[Entity]);
        Assert.Contains(run.Events, e => e.Event is InputRunsOut { Item: potion });
        int n = (int)steps.Sum(s => s.Actions);
        Assert.Equal(1000 * 175 / 216000d, steps[0].Hours, 10);
        Assert.Equal((1001 * 175 + (n - 1001) * 180) / 216000d, run.Hours, 10);
        Assert.Equal(n, wait.StudiesAt(.9));
        Assert.True(wait.ChanceBy(run.Hours) >= .9);
        Assert.True(wait.ChanceBy(run.Hours - .0001) < .9);
        Assert.Equal(0, goal.Work!.Read(run.End));
        Assert.True(run.End.Stock("MelvorBase:GoldenStarfallSightingsLog") > 1000);

        var doubled = WithPotion(World(), "MelvorBase:AstrologyPotionP2A", 500);
        var baseline = goal.Forecast(World(), LuckLevel.Cautious);
        var itemOnly = goal.Forecast(doubled, LuckLevel.Cautious);
        Assert.Equal(0, itemOnly.Wait!.Charges);
        Assert.Equal(baseline.Run.Hours, itemOnly.Run.Hours);
        Assert.All(itemOnly.Run.Stretches, s => Assert.Empty(s.Costs));
        Assert.True(run.Hours < baseline.Run.Hours);
        Assert.Throws<OperationCanceledException>(() => goal.Forecast(world, Luck.Default, new CancellationToken(true)));
    }

    [GameDataFact]
    public void A_potion_cannot_boost_the_wrong_event_or_borrow_doses_from_the_bank()
    {
        const string potion = "MelvorBase:AstrologyPotionP2B";
        var world = WithPotion(World(), potion, 200);
        world = world with { Bank = world.Bank.SetItem(potion, new Flow(200000)) };
        var stars = ObservationGoal.Create(TestEnv.Data, "task", Starfall, 10)!;
        var showers = ObservationGoal.Create(TestEnv.Data, "task", "MelvorBase:MeteorShower", 10)!;
        var active = stars.Forecast(world, Luck.Default);
        Assert.Equal(200, active.Wait!.Charges);
        Assert.Equal(199800, active.Run.End.Stock(potion), 7);
        Assert.Equal(.0025, active.Wait.BoostChance, 12);
        Assert.Equal(.002, active.Wait.Chance);
        var unchanged = showers.Forecast(world, Luck.Default);
        Assert.Equal(0, unchanged.Wait!.Charges);
        Assert.Equal(.00005, unchanged.Wait.Chance);
        Assert.All(unchanged.Run.Stretches, s => Assert.Empty(s.Costs));
    }

    [GameDataFact]
    public void The_level_up_study_and_all_virtual_levels_use_capped_item_quantities_but_continue_earning_xp()
    {
        const string log = "MelvorBase:GoldenStarfallSightingsLog";
        var goal = ObservationGoal.Create(TestEnv.Data, "x", Golden, 25)!;
        var start = World(98);
        start = start with { Xp = start.Xp.SetItem(Entity, new Flow(ExperienceTable.XpForLevel(99) - .25)) };
        var first = goal.Forecast(start, Luck.Default).Run;
        Assert.True(first.Reached);
        var step = first.Stretches.First();
        Assert.Equal(1, step.Actions);
        Assert.Equal(98, step.FromLevel);
        Assert.Equal(99, step.ToLevel);
        Assert.Equal((250 + 15 * 99 / 2d) * .00002, step.Gives[log], 12);
        Assert.Single(first.Events, e => e.Event is LevelUp);
        Assert.True(first.End.Xp[Entity].Value > ExperienceTable.XpForLevel(100));
        var again = goal.Forecast(first.End, Luck.Default).Run;
        var atCap = Assert.Single(again.Stretches);
        Assert.Equal(99, atCap.FromLevel);
        Assert.Equal(99, atCap.ToLevel);
        Assert.Equal(step.Gives[log], atCap.Gives[log] / atCap.Actions, 12);
        Assert.DoesNotContain(again.Events, e => e.Event is LevelUp);
    }
}
