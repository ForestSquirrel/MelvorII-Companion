using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>Single-enemy tasks use the same fight for goal progress, supplies, kills, loot and XP.</summary>
public class CombatMeasureTests
{
    private const string Hp = "MelvorBase:Hitpoints", Magic = "MelvorBase:Magic", Combat = "MelvorBase:Combat";
    private const string Enemy = "T:Golem", Key = WorldCombat.EnemyPrefix + Enemy;

    private static Dictionary<string, double> D(params (string Id, double Value)[] pairs) =>
        pairs.ToDictionary(x => x.Id, x => x.Value, StringComparer.Ordinal);

    private static readonly PlanCombatSource Base = new(Enemy, "Golem", 10, D((Hp, 300), (Magic, 900)),
        D(("ore", 20)), D(), "best", Hitpoints: 200, BigHitsPerHour: 24) { EvadesPerHour = 35 };

    private sealed class Rates(params PlanCombatSource[] sources) : IPlanRates
    {
        public List<(string Enemy, string? Style, string? Stance, bool Damage, int? Threshold)> Searches { get; } = [];

        public IReadOnlyList<PlanCombatSource> TaskFights(IReadOnlyList<string> enemies, string? style, string? stance, bool damage,
            Action<string, int, int>? progress, CancellationToken cancel, int? minHit = null)
        {
            Searches.Add((enemies.Single(), style, stance, damage, minHit));
            return sources;
        }

        public string ItemName(string itemId) => itemId;
        public string SkillName(string skill) => skill;
        public string? SkillEntity(string key) => key == "runecraft" ? "T:Runecrafting" : null;
        public IReadOnlyList<PlanRow> Rows(string key, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null) =>
            key == "runecraft" ? [new("rune", "Rune", true, 1, 100, 30, D(("rune", 30)), D())] : [];
        public IReadOnlyList<PlanFood> Foods() => [new("pie", 20)];
        public IReadOnlyList<PlanProducer> Producers(string id) => [];
        public double? UnitHours(string id) => null;
        public IReadOnlyList<PlanCombatSource> CombatSources(string id, Action<string, int, int>? progress, CancellationToken cancel) =>
            throw new InvalidOperationException("A combat task must use TaskFights.");
        public PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
            Action<string, int, int>? progress, CancellationToken cancel) => throw new InvalidOperationException("No training spot needed.");
    }

    private static WorldSnapshot Start(params (string Id, double Value)[] stock) => new()
    {
        Time = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc),
        Bank = D(stock).ToImmutableSortedDictionary(p => p.Key, p => new Flow(p.Value), StringComparer.Ordinal),
    };

    private static WorldGoal.Combat Goal(string measure, double count, string? style = null, string? stance = null) =>
        new(new CombatTarget("task", count, measure, new HashSet<string> { Enemy }, style, stance, measure == "hits" ? 70 : null));

    [Theory]
    [InlineData("kills", 20, 2)]
    [InlineData("damage", 3550, 1.775)]
    [InlineData("hits", 30, 1.25)]
    [InlineData("evades", 63, 1.8)]
    public void The_planner_and_the_world_agree_on_progress_and_every_fight_flow(string measure, int count, double hours)
    {
        var rates = new Rates(Base with { Costs = D(("rune", 30)), FoodHp = new PlanFoodNeed(100, "pie", 20) });
        var start = Start(("rune", 90), ("pie", 17));
        var goal = Goal(measure, count, Magic, "T:Stance");
        var world = new PlanRatesWorld(rates);
        var run = EventLoop.Run(start, world, Key, goal, new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(hours, run.Hours, 6);
        Assert.Equal((Enemy, Magic, "T:Stance", measure == "damage", goal.Target.MinHit), Assert.Single(rates.Searches));
        var planner = new Planner(rates, D(), start.Bank.ToDictionary(p => p.Key, p => p.Value.Value));
        var kill = new KillGoal("task", [Enemy], count, Magic, "T:Stance", measure == "damage", null)
            { MinHit = goal.Target.MinHit, Evades = measure == "evades" };
        var step = Assert.Single(planner.Run([kill]).Steps);
        var fight = Assert.Single(run.Merged());
        Assert.True(step.Reached);
        Assert.Equal(step.Hours, run.Hours, 6);
        Assert.Equal(count, fight.FightProgress!.Value, 6);
        Assert.Equal("best", fight.FightLoadout);
        Assert.Equal(10 * hours, fight.Actions, 6);
        Assert.Equal(step.Kills, fight.Actions, 6);
        Assert.Equal(step.Produced["ore"], fight.Gives["ore"], 6);
        Assert.Equal(step.Consumed["rune"], fight.Costs["rune"], 6);
        Assert.Equal(step.Consumed["pie"], fight.Costs["pie"], 6);
        Assert.Equal(2, step.Skills.Count);
        foreach (var s in step.Skills)
        {
            Assert.Equal(s.XpGained, run.End.Xp[s.Skill].Value, 6);
            Assert.Equal(s.XpGained, fight.FightXp![s.Skill], 6);
        }
    }

    [Theory]
    [InlineData("hits")]
    [InlineData("evades")]
    public void A_slower_killer_with_no_hp_xp_can_have_the_best_yield(string measure)
    {
        var stocked = Base with { KillsPerHour = 5, XpPerHour = D(), BigHitsPerHour = 50, EvadesPerHour = 50, Loadout = "stocked" };
        var rates = new PlanRatesWorld(new Rates(Base with { Stocked = stocked }));
        var goal = Goal(measure, 25);
        var run = EventLoop.Run(Start(), rates, Key, goal, new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(0.5, run.Hours, 6);
        Assert.Equal(WorldCombat.Stocked, Assert.Single(run.Merged()).Variant);
        Assert.Equal(2.5, run.Merged()[0].Actions, 6);
        var alts = HorizonSearch.Alternatives(Start(), rates, new AnyUpgrades(), Key, goal, new RunnablePolicy(), topRows: 1);
        Assert.Equal(0.5, Assert.Single(alts).Hours, 6);
    }

    [Fact]
    public void The_damage_goal_counts_hp_lost_again_after_healing_in_both_planners()
    {
        var rates = new Rates(Base with { EnemyHpDamagePerHour = 2400 });
        var run = EventLoop.Run(Start(), new PlanRatesWorld(rates), Key, Goal("damage", 1200), new RunnablePolicy());
        var step = Assert.Single(new Planner(rates, D(), D()).Run([new KillGoal("g", [Enemy], 1200, null, null, true, null)]).Steps);
        Assert.True(run.Reached && step.Reached);
        Assert.Equal(0.5, run.Hours, 6);
        Assert.Equal(run.Hours, step.Hours, 6);
        Assert.Equal(5, step.Kills, 6);
        Assert.Equal(5, Assert.Single(run.Merged()).Actions, 6);
    }

    [Fact]
    public void Exclude_ineligible_or_nonproductive_fights_and_keep_the_stocked_alternative()
    {
        var rates = new PlanRatesWorld(new Rates(Base with { EnemyId = "other" }, Base with { KillsPerHour = 0 },
            Base with { BigHitsPerHour = double.PositiveInfinity }, Base with { BigHitsPerHour = 0, Stocked = Base }));
        var only = Assert.Single(rates.TaskRows(Start(), Goal("hits", 10).Target));
        Assert.Equal(WorldCombat.Stocked, only.Variant);
        var stalled = new PlanRatesWorld(new Rates(Base with { BigHitsPerHour = 0, EvadesPerHour = 0, Hitpoints = 0 }));
        foreach (string measure in new[] { "damage", "hits", "evades" })
            Assert.False(EventLoop.Run(Start(), stalled, Key, Goal(measure, 1), new RunnablePolicy()).Reached);
    }

    [Fact]
    public void Gathering_inputs_does_not_count_as_damage_and_whole_actions_still_mean_kills()
    {
        var rates = new PlanRatesWorld(new Rates(Base with { Costs = D(("rune", 30)) }));
        var run = EventLoop.Run(Start(), rates, Key, Goal("damage", 1000), new RunnablePolicy(), new LoopOptions { Suppliers = ["runecraft"] });
        Assert.True(run.Reached);
        Assert.Equal(1, run.Hours, 6);
        Assert.All(run.Stretches.Where(s => s.Skill == "runecraft"), s => Assert.Null(s.FightProgress));
        Assert.Equal(5, run.Stretches.Where(s => s.EnemyId == Enemy).Sum(s => s.Actions), 6);
        var whole = EventLoop.Run(Start(("rune", 99)), rates, Key, Goal("damage", 1001), new RunnablePolicy(), new LoopOptions { WholeActions = true });
        Assert.True(whole.Reached);
        var s = Assert.Single(whole.Merged());
        Assert.Equal(6, s.Actions);
        Assert.Equal(1200, s.FightProgress);
        Assert.Equal(18, s.Costs["rune"], 6);
    }

    private static Observation Save(double hour, string stat, double? total, string enemy = Enemy, double offline = 0)
    {
        var w = Start();
        var stats = WorldSnapshot.Empty<double>()
            .Add(Combat + "OnlineTimeSpent", (hour - offline) * 3.6e6)
            .Add(Combat + "OfflineTimeSpent", offline * 3.6e6)
            .Add(Combat + stat + "|T:Other", hour * 10000)
            .Add(Combat + "WardDamageDealtToEnemy|" + Enemy, hour * 9000)
            .Add(Combat + "EnemyMissed|" + Enemy, hour * 8000)
            .Add(Combat + "EnemyHit|" + Enemy, hour * 7000);
        if (total.HasValue) stats = stats.Add(Combat + stat + "|" + Enemy, total.Value);
        return new Observation(w with { Time = w.Time.AddHours(hour), Statistics = stats }, Combat, WorldCombat.EnemyPrefix + enemy)
            { Combat = new CombatActivity("T:Area", enemy, null, false) };
    }

    [Theory]
    [InlineData("kills", "EnemyKilled", 10)]
    [InlineData("damage", "DamageDealtToEnemy", 2000)]
    [InlineData("evades", "EvadedEnemy", 35)]
    public void Tracking_uses_only_the_actual_counter_since_the_first_save_even_across_replanning(string measure, string stat, int rate)
    {
        var rates = new Rates(Base);
        var tracker = new PlanTracker(new PlanRatesWorld(rates), new AnyUpgrades(), Key, Goal(measure, 2 * rate), new RunnablePolicy());
        Assert.Equal(2, tracker.Adopt(Save(0, stat, 700), []).PlanHours, 6);
        Assert.Equal(0, tracker.CombatDone);
        Assert.Equal(measure == "kills" ? 20d : (double?)null, tracker.TargetKills);
        var during = Save(1, stat, 700 + rate, offline: 0.9);
        Assert.Equal(1, tracker.Observe(during).PlanHours, 6);
        Assert.Equal(rate, tracker.CombatDone);
        Assert.Equal(1, tracker.Observe(during).PlanHours, 6);
        var switched = tracker.Observe(Save(2, stat, 700 + rate, "T:Other", 0.9));
        Assert.True(switched.Replanned);
        Assert.Equal(1, switched.PlanHours, 6);
        Assert.False(tracker.Complete);
        Assert.Equal(rate, tracker.CombatDone);
        var finished = tracker.Observe(new Observation(Save(3, stat, 700 + 3 * rate).World, null, null));
        Assert.True(tracker.Complete);
        Assert.True(finished.Has(InterruptKind.Milestone));
        Assert.False(finished.Has(InterruptKind.Deviation));
        Assert.Equal(2 * rate, tracker.CombatDone);
        Assert.Equal(0, finished.PlanHours);
        Assert.Single(rates.Searches);
    }

    [Fact]
    public void Damage_can_complete_before_a_kill_with_no_previous_counter()
    {
        const string stat = "DamageDealtToEnemy";
        var tracker = new PlanTracker(new PlanRatesWorld(new Rates(Base)), new AnyUpgrades(), Key, Goal("damage", 50), new RunnablePolicy());
        tracker.Start(Save(0, stat, null));
        Assert.Equal(30.0 / 2000, tracker.Observe(Save(0.01, stat, 20)).PlanHours, 6);
        Assert.False(tracker.Complete);
        Assert.Equal(0, tracker.Observe(Save(0.02, stat, 50)).PlanHours);
        Assert.True(tracker.Complete);
        Assert.Null(tracker.KillsDone);
    }

    [Fact]
    public void Never_claim_a_threshold_or_a_restricted_goal_from_an_unfiltered_counter()
    {
        foreach (var goal in new[] { Goal("hits", 10), Goal("kills", 10, Magic), Goal("damage", 10, stance: "T:Stance"), Goal("evades", 10, Magic) })
        {
            Assert.Null(WorldCombat.Counter(goal.Target));
            var tracker = new PlanTracker(new PlanRatesWorld(new Rates(Base)), new AnyUpgrades(), Key, goal, new RunnablePolicy());
            Assert.Throws<InvalidOperationException>(() => tracker.Adopt(Save(0, "EnemyKilled", 100), []));
        }
    }

    [GameDataFact]
    public void Validate_enemy_criteria_before_search_and_accept_saved_kill_requests()
    {
        var data = TestEnv.Data;
        var legacy = new WorldPlanRequestDto("kills", Enemy: "MelvorBase:Golbin", Kills: 123);
        var fromSaved = WorldView.EnemyTarget(data, legacy);
        Assert.Equal("kills", fromSaved.Measure);
        Assert.Equal(123, fromSaved.Need);
        var hits = legacy with { Kills = null, Measure = "hits", Count = 5, MinHit = 20, Style = "MelvorBase:Melee", Stance = "MelvorBase:Slash" };
        var target = WorldView.EnemyTarget(data, hits);
        Assert.Equal("hits", target.Measure);
        Assert.Equal(20, target.MinHit);
        Assert.Equal(hits.Style, target.Style);
        Assert.Equal(hits.Stance, target.Stance);
        foreach (var req in new[]
        {
            hits with { Enemy = null }, hits with { Measure = "misses" }, hits with { Count = 0 }, hits with { MinHit = null },
            hits with { MinHit = 0 }, hits with { Measure = "evades" }, hits with { Style = "unknown" }, hits with { Stance = "unknown" },
            hits with { Style = Magic }, legacy with { Measure = "damage" },
        }) Assert.Throws<InvalidOperationException>(() => WorldView.EnemyTarget(data, req));
    }
}
