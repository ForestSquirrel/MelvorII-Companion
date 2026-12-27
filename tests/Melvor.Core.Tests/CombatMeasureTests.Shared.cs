// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;

namespace Melvor.Core.Tests;

public partial class CombatMeasureTests
{
    private const string PairKey = WorldCombat.TaskPrefix + "A+B";
    private const string Bat = "T:Bat", Stab = "T:Stab", Slash = "T:Slash", Melee = "T:Melee";
    private static readonly PlanCombatSource Golem = Base with { Style = Melee, Stance = Stab };

    private static WorldGoal.Combat Guild(string id, double target, string measure = "kills", string? style = null, string? stance = null,
        int? threshold = null, string[]? enemies = null, GuildTaskCounter? linked = null) =>
        new(new CombatTarget(id, target, measure, (enemies ?? [Enemy]).ToHashSet(StringComparer.Ordinal), style, stance, threshold),
            new GuildTaskCounter(id, target, linked));

    private static PairedFightPlan SolvePair(PairedFights tasks, WorldSnapshot save, params PlanCombatSource[] fights)
        => SolvePair(tasks, save, new PlanRatesWorld(new Rates(fights)));

    private static PairedFightPlan SolvePair(PairedFights tasks, WorldSnapshot save, IWorldRates rates)
    {
        var opts = new SearchOptions { Loop = new LoopOptions { Suppliers = ["runecraft"] } };
        var plan = CombatLoop.PlanPair(save, rates, PairKey, tasks, opts);
        var replay = HorizonSearch.Evaluate(save, rates, new AnyUpgrades(), PairKey, plan.Goal, plan.Policy, plan.Search.Steps, opts.Loop).Run;
        Assert.Equal(plan.Search.Best.Reached, replay.Reached);
        Assert.Equal(plan.Search.Best.Hours, replay.Hours, 8);
        Assert.Equal(plan.Search.Best.End.Hash, replay.End.Hash);
        return plan;
    }

    [Fact]
    public void One_fight_credits_kills_and_damage_but_charges_the_world_once()
    {
        var save = Start(("rune", 30), ("pie", 10));
        var goal = new PairedFights(Guild("A", 10, style: Melee), Guild("B", 2200, "damage", stance: Stab));
        var plan = SolvePair(goal, save, Golem with
        {
            EnemyHpDamagePerHour = 2200, Costs = D(("rune", 30)), FoodHp = new PlanFoodNeed(100, "pie", 20),
        });
        Assert.True(plan.CanShare);
        var run = plan.Search.Best;
        Assert.True(run.Reached);
        Assert.Equal(1, run.Hours, 7);
        Assert.Equal(3, plan.Search.Baseline.Hours, 7); // Two fights and another batch of 30 runes.
        Assert.Equal(2, plan.Search.SavedHours, 7);
        var fight = Assert.Single(run.Merged());
        Assert.Equal(10, fight.CombatAdvances!["A"], 7);
        Assert.Equal(2200, fight.CombatAdvances["B"], 7);
        Assert.Equal(10, fight.Actions, 7);
        Assert.Equal(30, fight.Costs["rune"], 7);
        Assert.Equal(5, fight.Costs["pie"], 7);
        Assert.Equal(20, fight.Gives["ore"], 7);
        Assert.Equal(300, fight.FightXp![Hp], 7);
        Assert.Equal(900, fight.FightXp[Magic], 7);
        Assert.Equal(0, run.End.Bank["rune"].Value, 7);
        Assert.Equal(5, run.End.Bank["pie"].Value, 7);
        Assert.Equal(20, run.End.Bank["ore"].Value, 7);
        Assert.Equal(300, run.End.Xp[Hp].Value, 7);
        Assert.Equal(900, run.End.Xp[Magic].Value, 7);
        Assert.Equal(save.Time.AddHours(1), run.End.Time);
        Assert.Equal(["A", "B"], run.Events.Select(e => e.Event).OfType<TargetComplete>().Select(e => e.GoalId));
        Assert.All(run.End.GuildTasks.Values, t => Assert.True(t.GoalComplete));
        Assert.Empty(save.GuildTasks);
    }

    [Fact]
    public void Reconsider_the_enemy_at_each_completion_and_never_credit_the_wrong_enemy()
    {
        var goal = new PairedFights(Guild("A", 5), Guild("B", 35, "evades", enemies: [Enemy, Bat]));
        var bat = Golem with { EnemyId = Bat, Name = "Bat", EvadesPerHour = 70 };
        var plan = SolvePair(goal, Start(), bat, Golem);
        var run = plan.Search.Best;
        Assert.True(run.Reached);
        Assert.Equal(0.75, run.Hours, 7);
        Assert.Equal(1, plan.Search.Baseline.Hours, 7);
        var steps = run.Merged();
        Assert.Equal([Enemy, Bat], steps.Select(s => s.EnemyId));
        Assert.Equal(5, steps[0].CombatAdvances!["A"], 7);
        Assert.Equal(17.5, steps[0].CombatAdvances!["B"], 7);
        Assert.Equal(17.5, Assert.Single(steps[1].CombatAdvances!).Value, 7);
        Assert.Equal(0.5, run.Events.First(e => e.Event is TargetComplete).Hours, 7);
    }

    [Fact]
    public void Linked_tiers_start_with_the_larger_counter_and_a_kill_is_never_added_twice()
    {
        var a = Guild("A", 10);
        var b = Guild("B", 20, linked: a.GuildTask);
        var state = Start();
        var save = state with { GuildTasks = state.GuildTasks.Add("A", new(6, false, false)).Add("B", new(2, false, false)) };
        var goal = new PairedFights(b.Remaining(6), a.Remaining(6));
        var plan = SolvePair(goal, save, Golem);
        var run = plan.Search.Best;
        Assert.True(run.Reached);
        Assert.Equal(1.4, run.Hours, 7);
        Assert.Equal(1.8, plan.Search.Baseline.Hours, 7);
        var steps = run.Merged();
        Assert.Equal(2, steps.Count);
        Assert.Equal(4, steps[0].CombatAdvances!["A"], 7);
        Assert.Equal(4, steps[0].CombatAdvances!["B"], 7);
        Assert.Equal(10, steps[1].CombatAdvances!["B"], 7);
        Assert.DoesNotContain("A", steps[1].CombatAdvances!.Keys);
        Assert.Equal(14, steps.Sum(s => s.Actions), 7);
        Assert.Equal(10, run.End.GuildTasks["A"].Progress);
        Assert.Equal(20, run.End.GuildTasks["B"].Progress);
    }

    [Fact]
    public void A_loadout_credits_each_damage_threshold_at_its_own_measured_rate()
    {
        var goal = new PairedFights(Guild("A", 10, "hits", threshold: 70), Guild("B", 4, "hits", threshold: 100));
        var fight = Golem with { HitRates = new CombatHitRates(new Dictionary<int, long> { [10] = 45, [80] = 6, [100] = 4 }, 1) };
        var plan = SolvePair(goal, Start(), fight);
        var row = Assert.Single(plan.Search.Best.Merged());
        Assert.Equal(10, row.CombatAdvances!["A"], 7);
        Assert.Equal(4, row.CombatAdvances!["B"], 7);
        Assert.Equal(1, row.Hours, 7);
        Assert.Equal(2, plan.Search.Baseline.Hours, 7);
        Assert.True(plan.CanShare);
    }

    [Fact]
    public void Separate_fights_can_also_use_a_loadout_discovered_for_the_other_threshold()
    {
        var goal = new PairedFights(Guild("A", 10, "hits", threshold: 70), Guild("B", 4, "hits", threshold: 100));
        var common = Golem with { HitRates = new CombatHitRates(new Dictionary<int, long> { [80] = 6, [100] = 4 }, 1) };
        var costly = Golem with
        {
            Loadout = "arrows", Costs = D(("arrow", 10)),
            HitRates = new CombatHitRates(new Dictionary<int, long> { [100] = 8 }, 1),
        };
        var rates = new PlanRatesWorld(new Rates(common, costly)
        {
            Shortlisted = (row, threshold) => threshold == 70 ? row == common : row == costly,
        });
        var plan = SolvePair(goal, Start(), rates);
        Assert.True(plan.Search.Baseline.Reached);
        Assert.Equal(2, plan.Search.Baseline.Hours, 7);
        Assert.All(plan.Search.Baseline.Merged(), s => Assert.Single(s.CombatAdvances!));
        Assert.Equal(1, plan.Search.Best.Hours, 7);
        Assert.Equal(2, Assert.Single(plan.Search.Best.Merged()).CombatAdvances!.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Incompatible_stances_or_styles_require_different_loadouts_on_the_same_enemy(bool stances)
    {
        var a = stances ? Guild("A", 10, stance: Stab) : Guild("A", 10, style: Melee);
        var b = stances ? Guild("B", 5, stance: Slash) : Guild("B", 5, style: Magic);
        var other = Golem with { Stance = Slash, Style = stances ? Melee : Magic, Loadout = "other" };
        var plan = SolvePair(new PairedFights(a, b), Start(), Golem, other);
        Assert.False(plan.CanShare);
        Assert.True(plan.Search.Best.Reached);
        Assert.Equal(1.5, plan.Search.Best.Hours, 7);
        Assert.Equal(plan.Search.Best.Hours, plan.Search.Baseline.Hours, 7);
        var steps = plan.Search.Best.Merged();
        Assert.Equal(2, steps.Count);
        foreach (var s in steps)
            Assert.Equal(s.FightLoadout == "best" ? "A" : "B", Assert.Single(s.CombatAdvances!).Key);
        Assert.False(SolvePair(new PairedFights(a, b), Start(), Golem).Search.Best.Reached);
    }

    [Fact]
    public void Unrestricted_optimization_cannot_lend_the_wrong_style_to_a_second_goal()
    {
        var goal = new PairedFights(Guild("A", 10), Guild("B", 20, "hits", Magic, threshold: 70));
        var magic = Golem with { Style = Magic, Stance = "T:Magic", Loadout = "magic", KillsPerHour = 4, BigHitsPerHour = 20 };
        var plan = SolvePair(goal, Start(), Golem with { BigHitsPerHour = 200 }, magic);
        Assert.True(plan.CanShare);
        Assert.Equal(1.6, plan.Search.Best.Hours, 7);
        Assert.Equal(2, plan.Search.Baseline.Hours, 7);
        var fight = Assert.Single(plan.Search.Best.Merged(), s => s.FightLoadout == "magic");
        Assert.Equal(4, fight.CombatAdvances!["A"], 7);
        Assert.Equal(20, fight.CombatAdvances!["B"], 7);
    }

    [Fact]
    public void Refill_ammo_only_to_the_next_target_then_switch_to_the_cheaper_fight()
    {
        var goal = new PairedFights(Guild("A", 5, stance: Stab), Guild("B", 10));
        var first = Golem with { Costs = D(("rune", 30)) };
        var other = Golem with { Stance = Slash, Loadout = "free", KillsPerHour = 20 };
        var plan = SolvePair(goal, Start(("rune", 6)), first, other);
        Assert.True(plan.Search.Best.Reached);
        Assert.Equal(1.05, plan.Search.Best.Hours, 7); // 0.5 h fighting, 0.3 h runes, 0.25 h fighting.
        var steps = plan.Search.Best.Merged();
        Assert.Equal(9, Assert.Single(steps, s => s.Skill == "runecraft").Gives["rune"], 7);
        Assert.Equal(15, steps.Sum(s => s.Costs.GetValueOrDefault("rune")), 7);
        Assert.Equal(10, steps.Where(s => s.EnemyId is not null).Sum(s => s.Actions), 7);
        Assert.Equal(0, plan.Search.Best.End.Bank["rune"].Value, 7);
    }

    [Fact]
    public void Keep_craftable_ammo_and_compare_a_replacement_with_skipping_the_utility()
    {
        var first = Golem with { Costs = D(("feather", 10), ("rune", 30)) };
        var replacement = Golem with { Loadout = "jar", Costs = D(("jar", 3), ("rune", 30)) };
        var bare = Golem with { Loadout = "bare", Costs = D(("rune", 30)) };
        var variants = PairedFights.SupplyChoices(first, D(("feather", 2)), id => id != "feather", excluded =>
        {
            Assert.Contains("feather", excluded);
            Assert.DoesNotContain("rune", excluded);
            return excluded.Contains("jar") ? bare : replacement;
        }).ToList();
        Assert.Equal([replacement, bare], variants);

        // Even when the shortlist knows a source for jars, the actual plan needs an unlocked producer.
        var goal = new PairedFights(Guild("A", 10), Guild("B", 35, "evades"));
        var plan = SolvePair(goal, Start(), [first, .. variants]);
        Assert.True(plan.Search.Best.Reached);
        Assert.Equal(2, plan.Search.Best.Hours, 7);
        // A Runecrafting level can split the batch. Every fight must use the affordable loadout.
        var fights = plan.Search.Best.Merged().Where(s => s.EnemyId is not null).ToList();
        Assert.All(fights, fight =>
        {
            Assert.Equal("bare", fight.FightLoadout);
            Assert.Equal(2, fight.CombatAdvances!.Count);
        });
        Assert.Equal(30, fights.Sum(s => s.Costs["rune"]), 7);
    }

    [Fact]
    public void No_extra_search_when_the_bank_or_a_single_supply_strategy_is_enough()
    {
        var first = Golem with { Costs = D(("feather", 10), ("rune", 30)) };
        PlanCombatSource? Unexpected(IReadOnlySet<string> _) => throw new InvalidOperationException("Redundant loadout search.");
        Assert.Empty(PairedFights.SupplyChoices(first, D(("feather", 10)), id => id == "rune", Unexpected));
        Assert.Empty(PairedFights.SupplyChoices(first, D(), _ => true, Unexpected));
        Assert.Empty(PairedFights.SupplyChoices(first, D(), _ => false, Unexpected));
    }

    [Fact]
    public void Mixed_rates_and_limited_ammo_preserve_every_counter_and_never_lose_to_separate_fights()
    {
        var rng = new Random(191);
        for (int i = 0; i < 48; i++)
        {
            double arrows = rng.Next(0, 20);
            int kills = rng.Next(3, 25), evades = rng.Next(4, 60);
            var goal = new PairedFights(Guild("A", kills, enemies: [Enemy, Bat]), Guild("B", evades, "evades", enemies: [Enemy, Bat]));
            var bat = Golem with
            {
                EnemyId = Bat, Name = "Bat", Loadout = "bow", KillsPerHour = rng.Next(8, 41),
                EvadesPerHour = rng.Next(2, 60), Costs = D(("arrow", rng.Next(4, 20))),
            };
            var golem = Golem with { KillsPerHour = rng.Next(3, 18), EvadesPerHour = rng.Next(4, 48) };
            var plan = SolvePair(goal, Start(("arrow", arrows)), golem, bat);
            var run = plan.Search.Best;
            Assert.True(run.Reached && plan.Search.Baseline.Reached);
            Assert.True(run.Hours <= plan.Search.Baseline.Hours + 1e-8, $"Case {i} took {run.Hours} vs {plan.Search.Baseline.Hours}");
            double used = 0, a = 0, b = 0;
            foreach (var s in run.Merged())
            {
                var f = s.EnemyId == Bat ? bat : golem;
                used += f.Costs.GetValueOrDefault("arrow") * s.Hours;
                a = Math.Min(kills, a + s.Hours * f.KillsPerHour);
                b = Math.Min(evades, b + s.Hours * f.EvadesPerHour);
            }
            Assert.Equal(kills, a, 7);
            Assert.Equal(evades, b, 7);
            Assert.Equal(a, run.Stretches.Sum(s => s.CombatAdvances!.GetValueOrDefault("A")), 7);
            Assert.Equal(b, run.Stretches.Sum(s => s.CombatAdvances!.GetValueOrDefault("B")), 7);
            Assert.InRange(used, 0, arrows + 1e-8);
            Assert.Equal(arrows - used, run.End.Bank.GetValueOrDefault("arrow").Value, 7);
        }
    }

    private static Observation PairSave(double hour, double first, double second, string enemy = Enemy, double offline = 0, double runes = 0)
    {
        var obs = Save(hour, "EnemyKilled", 10000 * hour, enemy, offline);
        return obs with { World = obs.World with
        {
            GuildTasks = obs.World.GuildTasks.Add("A", new(first, false, false)).Add("B", new(second, false, false)),
            Bank = Start(("rune", runes)).Bank,
        } };
    }

    [Theory]
    [InlineData(0.1)] // early
    [InlineData(0.65)] // later than the first completion
    [InlineData(40)] // both estimated finish times passed
    public void Replan_from_each_absolute_Guild_counter_on_return_even_if_the_fight_did_not_change(double hour)
    {
        var goal = new PairedFights(Guild("A", 10).Remaining(5), Guild("B", 70, "evades", enemies: [Enemy, Bat]).Remaining(35));
        var bat = Golem with { EnemyId = Bat, Name = "Bat", EvadesPerHour = 70 };
        var rates = new PlanRatesWorld(new Rates(Golem, bat));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), PairKey, goal, new RunnablePolicy());
        var opening = tracker.Adopt(PairSave(0, 5, 35), []);
        Assert.Equal("Golem", opening.Next);
        Assert.Equal(0.75, opening.PlanHours, 7);
        var back = PairSave(hour, 10, 49, offline: Math.Min(24, hour));
        var update = tracker.Observe(back);
        Assert.True(update.Replanned);
        Assert.False(update.Has(InterruptKind.Deviation));
        Assert.Equal("Bat", update.Next);
        Assert.Equal(0.3, update.PlanHours, 7);
        Assert.Equal(10, tracker.PairDone!["A"]);
        Assert.Equal(49, tracker.PairDone["B"]);
        Assert.False(tracker.Complete);
        Assert.False(tracker.Observe(back).Replanned);
        var done = tracker.Observe(PairSave(hour + 0.4, 10, 100, Bat, Math.Min(24, hour + 0.4)));
        Assert.True(tracker.Complete);
        Assert.False(done.Replanned);
        Assert.False(done.Has(InterruptKind.Deviation));
        Assert.Equal(70, tracker.PairDone["B"]);
        Assert.Equal("done", done.Next);
        Assert.Equal(1, tracker.Searches);
    }

    [Fact]
    public void Later_than_the_first_forecast_does_not_skip_an_unfinished_counter()
    {
        var goal = new PairedFights(Guild("A", 5), Guild("B", 35, "evades", enemies: [Enemy, Bat]));
        var rates = new PlanRatesWorld(new Rates(Golem, Golem with { EnemyId = Bat, Name = "Bat", EvadesPerHour = 70 }));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), PairKey, goal, new RunnablePolicy());
        tracker.Adopt(PairSave(0, 0, 0), []);
        var partial = tracker.Observe(PairSave(0.6, 4, 20, offline: 0.6));
        Assert.False(partial.Has(InterruptKind.Deviation));
        Assert.Equal("Golem", partial.Next);
        Assert.Equal(4, tracker.PairDone!["A"]);
        Assert.Equal(20, tracker.PairDone["B"]);
        Assert.Equal(0.1 + 11.5 / 70, partial.PlanHours, 7);
    }

    [Fact]
    public void Restock_or_switch_as_soon_as_the_actual_bank_runs_out()
    {
        var goal = new PairedFights(Guild("A", 10), Guild("B", 20));
        var stocked = Golem with { Loadout = "stocked", KillsPerHour = 5, BankSupplies = true };
        var rates = new PlanRatesWorld(new Rates(Golem with { Costs = D(("rune", 10)), Stocked = stocked }));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), PairKey, goal, new RunnablePolicy());
        tracker.Adopt(PairSave(0, 0, 0, runes: 20), []);
        Assert.Equal("best", tracker.Run!.Stretches[0].FightLoadout);
        var switched = tracker.Observe(PairSave(0.1, 1, 1));
        Assert.True(switched.Replanned);
        Assert.Equal("stocked", tracker.Run.Stretches[0].FightLoadout);
        Assert.Equal(3.8, switched.PlanHours, 7);
        Assert.False(tracker.Observe(PairSave(0.2, 2, 2)).Replanned);
    }

    [Fact]
    public void A_late_save_can_complete_both_linked_tiers_without_another_search()
    {
        var a = Guild("A", 10);
        var goal = new PairedFights(a, Guild("B", 20, linked: a.GuildTask));
        var tracker = new PlanTracker(new PlanRatesWorld(new Rates(Golem)), new AnyUpgrades(), PairKey, goal, new RunnablePolicy());
        tracker.Adopt(PairSave(0, 0, 0), []);
        var result = tracker.Observe(new Observation(PairSave(40, 10, 20, offline: 24).World, null, null));
        Assert.True(tracker.Complete);
        Assert.False(result.Replanned);
        Assert.Equal(2, result.Interrupts.Count(i => i.What.Contains("completed Guild task", StringComparison.Ordinal)));
        Assert.Equal(0, tracker.Searches);
    }
}
