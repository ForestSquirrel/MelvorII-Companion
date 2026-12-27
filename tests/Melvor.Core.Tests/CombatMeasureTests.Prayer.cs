// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class CombatMeasureTests
{
    private const string Points = PrayerRules.Points;
    private static PlanCombatSource Praying => Golem with { Prayer = new(14, 8, 1400, 800) };

    private static WorldSnapshot Wallet(double points, params (string Id, double Value)[] bank)
    {
        var world = Start(bank);
        return world with { Currencies = world.Currencies.Add(Points, new Flow(points)) };
    }

    private sealed class PrayerRates(PlanCombatSource source, bool bury = false, bool burn = false, PlanCombatSource? supplier = null,
        PlanCombatSource? alternative = null) : IWorldRates
    {
        private readonly Rates _rates = alternative is null ? new(source) : new(source, alternative);
        public string? SkillEntity(string key) => key switch
        {
            "firemaking" => "T:Firemaking",
            "runes" => "T:Runecrafting",
            _ => WorldCombat.Entity(key),
        };
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> PrayerSupplies(WorldSnapshot w, string item, CancellationToken cancel = default) =>
            supplier is not null && supplier.Gives.ContainsKey(item) && WorldCombat.Fight(supplier, null) is { } fight ? [fight] : [];
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
            burn && key == "firemaking" ? [new("burn", "Blessed log", true, 1, 200, 200, D(), D(("log", 200)), Earns: D((Points, 400)))]
            : key == "runes" ? [new("air", "Air Rune", true, 1, 0, 20, D(("air", 20)), D()),
                new("body", "Body Rune", true, 1, 0, 20, D(("body", 20)), D())]
            : key == "prayer" ? [WorldCombat.Fight(source, null)! with { XpPerHour = 10, XpTo = null }] : [];
        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot w, CombatTarget target) => WorldCombat.TaskRows(_rates, target, null, default);
        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) =>
            bury && id == Points ? [new("bury:bone", PlanRecipe.Bury, "Bury bone", D((Points, 6)), D(("bone", 1)), D(), true, null, null, D())] : [];
    }

    private static WorldRun Spend(WorldSnapshot world, IWorldRates rates, bool free = false, double need = 1400, bool fights = false)
    {
        var goal = Goal("prayerPoints", need);
        var options = new LoopOptions { Suppliers = ["firemaking"], IsFree = free ? _ => true : null, CombatSuppliers = fights };
        return EventLoop.Run(world, rates, Key, goal with { Target = goal.Target with { MinPrayerCost = 1 } }, new RunnablePolicy(options.IsFree), options);
    }

    [Fact]
    public void Prayer_points_use_the_wallet_and_a_shared_fight_pays_only_once()
    {
        var a = Guild("A", 1400, "prayerPoints");
        var b = Guild("B", 2000, "damage");
        var pair = new PairedFights(a with { Target = a.Target with { MinPrayerCost = 1 } },
            b with { Target = b.Target with { MinPrayerCost = 14 } });
        var plan = SolvePair(pair, Wallet(800), Praying);
        Assert.True(plan.CanShare);
        var run = plan.Search.Best;
        Assert.True(run.Reached);
        var fight = Assert.Single(run.Merged());
        Assert.Equal(1400, fight.CombatAdvances!["A"], 7);
        Assert.Equal(2000, fight.CombatAdvances["B"], 7);
        Assert.Equal(800, fight.Costs[Points], 7);
        Assert.Equal(0, run.End.Stock(Points), 7);
        Assert.DoesNotContain(Points, run.End.Bank.Keys);
    }

    [Fact]
    public void Prayer_points_stop_at_the_wallet_limit_and_free_inputs_need_no_stock()
    {
        var rates = new PrayerRates(Praying);
        var paid = Spend(Wallet(200), rates);
        Assert.False(paid.Reached);
        var fight = Assert.Single(paid.Merged(), s => s.EnemyId is not null);
        Assert.Equal(350, fight.FightProgress!.Value, 7);
        Assert.Equal(200, fight.Costs[Points], 7);
        Assert.Equal(0, paid.End.Stock(Points), 7);
        var empty = Assert.Single(paid.Events, e => e.Event is InputRunsOut { Item: Points });
        Assert.Equal(WorldInput.Currencies, Assert.Single(empty.Touched));
        Assert.DoesNotContain(Points, paid.End.Bank.Keys);
        var free = Spend(Wallet(0), rates, free: true);
        Assert.True(free.Reached);
        Assert.Equal(1, free.Hours, 7);
        Assert.Equal(0, free.End.Stock(Points));
    }

    [Fact]
    public void Prayer_points_bury_whole_bones_and_keep_the_excess_in_the_wallet()
    {
        var run = Spend(Wallet(200, ("bone", 105)), new PrayerRates(Praying, bury: true), need: 1401);
        Assert.True(run.Reached);
        var action = Assert.Single(run.Events.Select(e => e.Event).OfType<Converted>());
        Assert.Equal(101, action.Uses);
        Assert.Equal(606, action.Gives![Points]);
        Assert.Equal(4, run.End.Stock("bone"), 7);
        Assert.Equal(806 - 800 * 1401.0 / 1400, run.End.Stock(Points), 7);
        Assert.DoesNotContain(Points, run.End.Bank.Keys);
    }

    [Fact]
    public void Even_preserved_prayers_must_be_affordable_before_the_fight()
    {
        var source = Praying with { Prayer = new(14, 8, 1400, 0) };
        var rates = new PrayerRates(source, bury: true);
        Assert.False(Spend(Wallet(7), rates).Reached);
        var run = Spend(Wallet(7, ("bone", 1)), rates);
        Assert.True(run.Reached);
        Assert.Equal(1, run.Hours, 7);
        Assert.Equal(13, run.End.Stock(Points), 7);
        Assert.Equal(0, run.End.Stock("bone"), 7);
        Assert.Equal(8, Spend(Wallet(8), rates).End.Stock(Points), 7);
    }

    [Fact]
    public void Prayer_points_can_be_supplied_by_Firemaking_without_becoming_items()
    {
        var run = Spend(Wallet(200, ("log", 320)), new PrayerRates(Praying, burn: true));
        Assert.True(run.Reached);
        Assert.Equal(2.5, run.Hours, 7);
        Assert.Equal(20, run.End.Stock("log"), 7);
        Assert.Equal(0, run.End.Stock(Points), 7);
        Assert.Equal(300, run.End.Xp["T:Firemaking"].Value, 7);
        var ready = Assert.Single(run.Events, e => e.Event is StockReached { Item: Points });
        Assert.Equal(WorldInput.Currencies, Assert.Single(ready.Touched));
        Assert.DoesNotContain(Points, run.End.Bank.Keys);
    }

    [GameDataFact]
    public void Prayer_points_from_burial_include_the_guild_bonus_and_round_down_per_item()
    {
        var data = TestEnv.Data;
        var empty = Start();
        var rows = ItemRecipes.Burials(data, empty, empty.State(data));
        Assert.Equal(8, rows.Count);
        Assert.Equal(1, rows.First().Gives[Points]);
        var bone = data.Get("Item", "MelvorBase:BigBone")!;
        var bonus = data.Get("MasteryGuildBonus", "MelvorBase:PrayerRank4")!;
        var mods = new ModifierSet();
        Assert.Equal(6, PrayerRules.BuryReward(bone, mods));
        mods.Add(new ModifierSource("Guild", bonus.Id), bonus.Json.GetProperty("Rewards").GetProperty("Bonuses"));
        Assert.Equal(7, PrayerRules.BuryReward(bone, mods));
    }

    [Fact]
    public void Following_switches_both_fights_when_the_wallet_runs_out_early()
    {
        var goal = new PairedFights(Guild("A", 10), Guild("B", 20));
        var stocked = Golem with { Loadout = "stocked", KillsPerHour = 5, BankSupplies = true };
        var rates = new PlanRatesWorld(new Rates(Praying with { Stocked = stocked }));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), PairKey, goal, new RunnablePolicy());
        var opening = PairSave(0, 0, 0);
        tracker.Adopt(opening with { World = opening.World with { Currencies = Wallet(1600).Currencies } }, []);
        Assert.Equal("best", tracker.Run!.Stretches[0].FightLoadout);
        var switched = tracker.Observe(PairSave(0.1, 1, 1));
        Assert.True(switched.Replanned);
        Assert.Contains(switched.Interrupts, i => i.Kind == InterruptKind.Milestone && i.What == "Prayer Points ran out");
        Assert.Equal("stocked", tracker.Run.Stretches[0].FightLoadout);
        Assert.Equal(3.8, switched.PlanHours, 7);
        Assert.False(tracker.Observe(PairSave(0.2, 2, 2)).Replanned);
    }

    [GameDataFact]
    public void Prayer_choices_respect_pins_and_never_let_two_copies_meet_a_cost()
    {
        const string first = "pr:1", second = "pr:2";
        const string a = "MelvorBase:Chivalry", b = "MelvorBase:Retribution", c = "MelvorBase:Guard";
        var data = TestEnv.Data;
        var pools = new Dictionary<string, List<string?>> { [first] = [a], [second] = [null, a, c, b] };
        var choices = new PrayerChoices(data, pools, 1);
        var selected = Assert.Single(choices.Starts);
        Assert.Collection(selected, id => Assert.Equal(a, id), id => Assert.Equal(b, id));
        var gear = new Dictionary<string, string> { [first] = a, [second] = a };
        Assert.False(choices.Meets(gear));
        choices.Apply(gear, selected);
        Assert.True(choices.Meets(gear));
        Assert.False(new PrayerChoices(data, pools, 16).Meets(gear));
        pools[second] = [null];
        Assert.Empty(new PrayerChoices(data, pools, 8).Starts);
        var one = new PrayerChoices(data, pools, 7);
        one.Apply(gear, Assert.Single(one.Starts));
        Assert.Equal(a, gear[first]);
        Assert.DoesNotContain(second, gear.Keys);
        Assert.True(one.Meets(gear));
    }

    [GameDataFact]
    public void Base_point_credit_is_only_a_Guild_measure()
    {
        var request = new WorldPlanRequestDto("kills", Enemy: "MelvorBase:Golbin", Count: 1, Measure: "prayerPoints");
        var ex = Assert.Throws<InvalidOperationException>(() => WorldView.EnemyTarget(TestEnv.Data, request));
        Assert.Contains("kills, damage, hits or evades", ex.Message);
        var cost = Guild("A", 20, "damage");
        Assert.Null(WorldCombat.Counter(cost.Target with { MinPrayerCost = 2 }));
    }

    [Fact]
    public void Prayer_supply_fights_pay_their_own_runes_and_do_not_advance_the_Guild_counter()
    {
        var supply = Golem with { Name = "Bat", EnemyId = Bat, Gives = D(("log", 100)), Costs = D(("rune", 10)) };
        var rates = new PrayerRates(Praying, burn: true, supplier: supply);
        var start = Wallet(0, ("rune", 40));
        Assert.False(Spend(start, rates).Reached);
        var run = Spend(start, rates, fights: true);
        Assert.True(run.Reached);
        Assert.Equal(7, run.Hours, 7);
        Assert.Equal(0, run.End.Stock("rune"), 7);
        Assert.Equal(0, run.End.Stock(Points), 7);
        Assert.Equal(1400, run.Stretches.Sum(s => s.FightProgress ?? 0), 7);
        var supplier = Assert.Single(run.Merged(), s => s.EnemyId == Bat);
        Assert.Equal(400, supplier.Gives["log"], 7);
        Assert.Null(supplier.FightProgress);
        Assert.Equal(0, supplier.Prayer.BaseCost);
        Assert.Equal(400, supplier.StockTarget);
        Assert.False(Spend(Wallet(0), rates, fights: true).Reached);
        var needsPoints = new PrayerRates(Praying, burn: true, supplier: supply with { Prayer = Praying.Prayer });
        Assert.False(Spend(start, needsPoints, fights: true).Reached);
    }

    [Fact]
    public void Paired_prayer_tasks_can_fight_for_bones_when_both_require_active_prayers()
    {
        var supply = Golem with { Name = "Bat", EnemyId = Bat, Gives = D(("bone", 10)) };
        var rates = new PrayerRates(Praying, bury: true, supplier: supply);
        var goal = Guild("A", 1400, "prayerPoints");
        var damage = Guild("B", 2000, "damage");
        var tasks = new PairedFights(goal with { Target = goal.Target with { MinPrayerCost = 1 } },
            damage with { Target = damage.Target with { MinPrayerCost = 14 } });
        var opts = new LoopOptions { Suppliers = ["firemaking"], CombatSuppliers = true };
        WorldRun Run(PairedFights pair) => EventLoop.Run(Wallet(0), rates, PairKey, pair, new RunnablePolicy(), opts);
        var run = Run(tasks);
        Assert.True(run.Reached);
        Assert.Equal(14.4, run.Hours, 7);
        Assert.Equal(4, run.End.Stock(Points), 7);
        Assert.All(run.Stretches.Where(s => s.EnemyId == Bat), s => Assert.Null(s.CombatAdvances));
        Assert.Equal(1400, run.Stretches.Sum(s => s.CombatAdvances?.GetValueOrDefault("A") ?? 0), 7);
        Assert.Equal(2000, run.Stretches.Sum(s => s.CombatAdvances?.GetValueOrDefault("B") ?? 0), 7);
        Assert.False(Run(new PairedFights(tasks.Tasks[0], damage)).Reached);
    }

    [Fact]
    public void Prayer_training_can_start_with_a_supply_fight_and_follow_the_same_window()
    {
        const string skill = TrainingObjective.Prayer;
        var supply = Golem with { Name = "Bat", EnemyId = Bat, Gives = D(("bone", 134)), XpPerHour = D() };
        var rates = new PrayerRates(Praying, bury: true, supplier: supply);
        var start = Wallet(0);
        var policy = new RunnablePolicy();
        var shop = new AnyUpgrades();
        var level = new WorldGoal.Xp(skill, 10);
        var opts = new SearchOptions { MaxDepth = 0, Loop = new LoopOptions { CombatSuppliers = true, Suppliers = ["firemaking"] } };
        var choice = AdvanceSearch.Solve(start, rates, shop, ["prayer"], 2, policy, opts, [new("prayer", skill, 10)]).Best!;
        Assert.Equal(1, choice.Saved, 7);
        var run = choice.Search.Timeline;
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 7);
        Assert.Equal(4, run.End.Stock(Points), 7);
        var actual = new ObservedFight(WorldCombat.Fight(supply with { Prayer = Praying.Prayer }, null)!, null, 0, 0);
        var tracker = new PlanTracker(rates, shop, "prayer", level, policy,
            new TrackerOptions { Search = opts, ReviewHours = 2, Fight = (_, _) => actual });
        var first = tracker.Adopt(new Observation(start, null, null), choice.Search.Steps);
        Assert.Equal(run.Hours, first.PlanHours, 7);
        Assert.Equal(Bat, tracker.Run!.Stretches[0].EnemyId);
        var next = Wallet(0, ("bone", 67)) with { Time = start.Time.AddHours(0.5) };
        var seen = tracker.Observe(new Observation(next, CombatFight.Entity, WorldCombat.EnemyPrefix + Bat)
            { Combat = new CombatActivity("Test:Area", Bat, null, false) });
        Assert.Contains(seen.Interrupts, i => i.Kind == InterruptKind.Deviation && i.What.Contains("turn off prayers"));
        Assert.Equal(1.5, seen.PlanHours, 7);
    }

    [Fact]
    public void A_prayer_warning_preserves_the_saved_task_counter()
    {
        var task = Guild("A", 2000, "damage");
        var goal = task with { Target = task.Target with { MinPrayerCost = 14 } };
        var rates = new PlanRatesWorld(new Rates(Praying));
        var actual = new ObservedFight(WorldCombat.Fight(Golem, null)!, null, 0, 0);
        var tracker = new PlanTracker(rates, new AnyUpgrades(), WorldCombat.TaskPrefix + "A", goal, new RunnablePolicy(),
            new TrackerOptions { Fight = (_, _) => actual });
        tracker.Adopt(new Observation(Wallet(800), null, null), []);
        var obs = PairSave(0.5, 1000, 0);
        var sync = tracker.Observe(obs with { World = obs.World with { Currencies = Wallet(400).Currencies } });
        Assert.Contains(sync.Interrupts, i => i.Kind == InterruptKind.Deviation && i.What.Contains("requires at least 14"));
        Assert.Equal(1000, tracker.CombatDone);
        Assert.Equal(0.5, sync.PlanHours, 6);
    }

    [Theory]
    [InlineData(0, 1.25, 0)]
    [InlineData(400, 1.125, 400)]
    [InlineData(800, 1, 800)]
    public void Optional_prayers_compare_whole_routes_and_replay_the_same_wallet_limit(int points, double expected, int spent)
    {
        var world = Wallet(points, ("log", 1000));
        var goal = Goal("kills", 10);
        var bare = Golem with { Loadout = "bare", KillsPerHour = 8 };
        var rates = new PrayerRates(Praying, burn: true, alternative: bare);
        var shop = new AnyUpgrades();
        var loop = new LoopOptions { Suppliers = ["firemaking"] };
        var rows = goal.Rows(rates, world, Key);
        var policy = new RunnablePolicy();
        var original = EventLoop.Run(world, new PrayerRates(Praying, burn: true), Key, goal, policy, loop);
        var search = new SearchResult(original, original, [], [], 1, 0, 0, 0, TimeSpan.Zero, false)
            { BestScore = original.Hours, BaselineScore = original.Hours };
        var plan = CombatLoop.ComparePrayers(world, rates, shop, Key, goal, rows, loop, search, [], policy, default);
        Assert.True(plan.Search.Best.Reached);
        Assert.Equal(expected, plan.Search.BestScore, 8);
        Assert.Equal(1000, plan.Search.Best.End.Stock("log"));
        Assert.Equal(spent, plan.Search.Best.Stretches.Sum(s => s.Costs.GetValueOrDefault(Points)), 7);
        Assert.Equal(points > 0 ? 2 : 1, plan.Alternatives.Count);
        var replay = HorizonSearch.Evaluate(world, rates, shop, Key, goal, plan.Policy, plan.Search.Steps, loop).Run;
        Assert.Equal(plan.Search.Best.End.Hash, replay.End.Hash);
        Assert.Equal(plan.Search.Best.Hours, replay.Hours);
        var required = goal with { Target = goal.Target with { MinPrayerCost = 1 } };
        Assert.Same(search, CombatLoop.ComparePrayers(world, rates, shop, Key, required, rows, loop, search, [], policy, default).Search);
        Assert.Same(search, CombatLoop.ComparePrayers(world, rates, shop, Key, goal, rows, loop with { IsFree = _ => true },
            search, [], policy, default).Search);
    }

    [Fact]
    public void The_extra_gear_search_uses_remaining_Guild_credit_and_respects_required_prayers_and_deaths()
    {
        var target = Guild("A", 600, "bleed").Target;
        var paid = Praying with { Guild = new(0, 0, 200, 0, 0), Chances = new CombatChances(0, 0, 0) };
        var kills = paid with { KillsPerHour = 50, Guild = default };
        var risky = paid with { Guild = new(0, 0, 999, 0, 0), Chances = new CombatChances(1, 0, 0) };
        var slower = paid with { Prayer = default, Guild = new(0, 0, 120, 0, 0) };
        PlanCombatSource[] offers = [kills, risky, slower, paid];
        Assert.Same(paid, WorldFightSearch.PrayerRetry(target, offers, 2399));
        Assert.Null(WorldFightSearch.PrayerRetry(target, offers, 2400));
        Assert.Null(WorldFightSearch.PrayerRetry(target with { Need = 200 }, offers, 800));
        Assert.Null(WorldFightSearch.PrayerRetry(target with { MinPrayerCost = 1 }, offers, 0));
        Assert.Null(WorldFightSearch.PrayerRetry(target with { Measure = "prayerPoints" }, offers, 0));
        Assert.Null(WorldFightSearch.PrayerRetry(target, [kills], 0));
        var preserved = paid with { Prayer = paid.Prayer with { SpentPerHour = 0 } };
        Assert.Same(preserved, WorldFightSearch.PrayerRetry(target, [preserved], 7));
        Assert.Null(WorldFightSearch.PrayerRetry(target, [preserved], 8));
    }

    [Fact]
    public void Shared_fights_only_advance_the_prayer_restricted_counter_while_prayers_are_active()
    {
        var a = Guild("A", 5);
        var b = Guild("B", 1800, "damage");
        var pair = new PairedFights(a with { Target = a.Target with { MinPrayerCost = 14 } }, b);
        var bare = Golem with { Loadout = "bare", KillsPerHour = 8 };
        var plan = SolvePair(pair, Wallet(400), Praying, bare);
        Assert.True(plan.Search.Best.Reached);
        var fights = plan.Search.Best.Merged();
        var active = Assert.Single(fights, f => f.Prayer.BaseCost > 0);
        Assert.Equal(5, active.CombatAdvances!["A"], 7);
        Assert.Equal(1000, active.CombatAdvances["B"], 7);
        Assert.Equal(400, active.Costs[Points], 7);
        var other = Assert.Single(fights, f => f.Prayer.BaseCost == 0);
        Assert.Equal(800, other.CombatAdvances!["B"], 7);
        Assert.DoesNotContain("A", other.CombatAdvances.Keys);
        Assert.DoesNotContain(Points, other.Costs.Keys);
        Assert.DoesNotContain(plan.Alternatives, x => x.Name.Contains("throughout"));
    }

    [Fact]
    public void Prayer_training_earns_hit_xp_and_spends_points_before_the_first_kill_but_cannot_bury_it()
    {
        var enemy = Praying with { Gives = D(("bone", 10)), GoldPerHour = 50 };
        var world = Wallet(79, ("bone", 0));
        var run = EventLoop.Run(world, new PrayerRates(enemy, bury: true), "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, 0.75), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["firemaking"] });
        Assert.True(run.Reached);
        Assert.Equal(0.075, run.Hours, 8);
        Assert.Equal(19, run.End.Stock(Points), 8);
        Assert.Equal(0.75, run.End.Xp[TrainingObjective.Prayer].Value, 8);
        var step = Assert.Single(run.Stretches);
        Assert.Equal(0, step.Actions);
        Assert.Equal(0, step.FightGold);
        Assert.Empty(step.Gives);
        Assert.Equal(0, run.End.Stock("bone"));
    }

    [Fact]
    public void Prayer_keeps_the_same_enemy_across_a_level_and_pays_loot_at_the_kill()
    {
        double next = ExperienceTable.XpForLevel(2);
        var start = Wallet(400);
        start = start with { Xp = start.Xp.SetItem(TrainingObjective.Prayer, new Flow(next - 0.6)) };
        var enemy = Praying with { Gives = D(("bone", 10)), GoldPerHour = 50 };
        var run = EventLoop.Run(start, new PrayerRates(enemy), "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, next + 0.6), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(0.12, run.Hours, 8);
        Assert.Equal([0d, 1d], run.Stretches.Select(s => s.Actions));
        Assert.Empty(run.Stretches[0].Gives);
        Assert.Equal(1, run.End.Stock("bone"), 8);
        Assert.Equal(5, run.Stretches[1].FightGold, 8);
        Assert.Equal(304, run.End.Stock(Points), 8);
    }

    [Fact]
    public void A_prayer_supply_fight_needs_the_entire_kill_and_keeps_the_surplus_bone()
    {
        var supply = Golem with
        {
            Name = "Bat", EnemyId = Bat, XpPerHour = D(), Gives = D(("bone", 30)), Costs = D(("rune", 20)),
        };
        var rates = new PrayerRates(Praying, bury: true, supplier: supply);
        var run = EventLoop.Run(Wallet(0, ("rune", 2)), rates, "prayer", new WorldGoal.Xp(TrainingObjective.Prayer, 0.05),
            new RunnablePolicy(), new LoopOptions { CombatSuppliers = true, Suppliers = ["firemaking"] });
        Assert.True(run.Reached);
        Assert.Equal(0.105, run.Hours, 8);
        Assert.Equal(1, run.Stretches[0].Actions, 8);
        Assert.Equal(0, run.End.Stock("rune"), 8);
        Assert.Equal(2, Assert.Single(run.Events.Select(e => e.Event).OfType<Converted>()).Uses);
        Assert.Equal(8, run.End.Stock(Points), 8);
        Assert.Equal(1, run.End.Stock("bone"), 8);
    }

    [Fact]
    public void Prayer_tops_up_a_short_wallet_before_returning_to_the_enemy()
    {
        var rates = new PrayerRates(Praying, burn: true);
        var run = EventLoop.Run(Wallet(10, ("log", 75)), rates, "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, 2), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["firemaking"] });
        Assert.True(run.Reached);
        Assert.Equal(0.575, run.Hours, 8);
        Assert.Equal(["burn", Praying.EnemyId], run.Merged().Select(s => s.EnemyId ?? s.RowId));
        Assert.Equal(2, run.Merged()[1].Actions, 8);
        Assert.Equal(4, run.End.Stock("ore"), 8);
        Assert.Equal(0, run.End.Stock(Points), 8);
        Assert.Equal(0, run.End.Stock("log"), 8);
    }

    [Fact]
    public void Prayer_spends_the_last_points_when_the_next_goal_fits_or_the_refill_is_unavailable()
    {
        var opts = new LoopOptions { Suppliers = ["firemaking"] };
        var rates = new PrayerRates(Praying, burn: true);
        WorldRun Fight(double points, double logs, double total) =>
            EventLoop.Run(Wallet(points, ("log", logs)), rates, "prayer",
                new WorldGoal.Xp(TrainingObjective.Prayer, total), new RunnablePolicy(), opts);
        var finish = Fight(10, 4, 0.1);
        Assert.True(finish.Reached);
        Assert.Equal(4, finish.End.Stock("log"));
        Assert.Equal(2, finish.End.Stock(Points), 8);
        var partial = Fight(10, 0, 0.2);
        Assert.False(partial.Reached);
        Assert.Equal(0.125, partial.End.Xp[TrainingObjective.Prayer].Value, 8);
        Assert.Equal(0, partial.End.Stock(Points), 8);
    }

    [Theory]
    [InlineData(41, true, 1, 41)]
    [InlineData(40.9, false, 0, 40)]
    public void Prayer_points_arrive_only_after_a_whole_burn(double logs, bool enough, double left, int burns)
    {
        var run = EventLoop.Run(Wallet(0, ("log", logs)), new PrayerRates(Praying, burn: true), "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, 81d / 80), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["firemaking"] });
        Assert.Equal(enough, run.Reached);
        Assert.Equal(burns, Assert.Single(run.Merged(), s => s.RowId == "burn").Actions, 8);
        Assert.Equal(burns, run.End.Xp["T:Firemaking"].Value, 8);
        Assert.Equal(logs - burns, run.End.Stock("log"), 8);
        Assert.Equal(left, run.End.Stock(Points), 8);
        Assert.Equal(burns / 200d + (2 * burns - left) / 800, run.Hours, 8);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public void Prayer_keeps_an_unfinished_kill_through_burial_but_loses_it_when_switching_to_Firemaking(bool bury, int kills)
    {
        const string master = "Test:Master";
        var enemy = Praying with
        {
            Gives = D(("bone", 100)), Slayer = [new SlayerReward(master, 3, 1, 0)],
        };
        var start = Wallet(125, ("log", 26));
        var task = new SlayerTask(master, enemy.EnemyId, 20, 0, false, false, []);
        var carry = WorldCombat.SlayerPrefix + enemy.EnemyId;
        start = start with
        {
            SlayerTasks = start.SlayerTasks.Add(master, task),
            CombatProgress = start.CombatProgress.SetItem(carry, 0.6),
        };
        var run = EventLoop.Run(start, new PrayerRates(enemy, bury: bury, burn: true), "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, 2.2), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["firemaking"] });
        Assert.True(run.Reached);
        Assert.Equal(0.22 + (bury ? 0 : 0.13), run.Hours, 8);
        Assert.Equal(kills, run.Stretches.Where(s => s.EnemyId is not null).Sum(s => s.Actions), 8);
        Assert.Equal(kills, run.End.SlayerTasks[master].Progress);
        Assert.DoesNotContain(carry, run.End.CombatProgress.Keys);
        Assert.Equal(3 * kills, SlayerGoal.Experience(run.End), 8);
        Assert.Equal(10 * kills - (bury ? 9 : 0), run.End.Stock("bone"), 8);
        Assert.Equal(bury ? 26 : 0, run.End.Stock("log"), 8);
        Assert.Equal(bury ? 3 : 1, run.End.Stock(Points), 8);
    }

    [Fact]
    public void Following_reprices_the_prayer_refill_from_the_saved_bones_wallet_and_hit_xp()
    {
        var enemy = Praying with { Gives = D(("bone", 10)) };
        var rates = new PrayerRates(enemy, bury: true, burn: true);
        var opts = new SearchOptions { MaxDepth = 0, Loop = new LoopOptions { Suppliers = ["firemaking"] } };
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, 2.2), new RunnablePolicy(), new TrackerOptions { Search = opts });
        var start = Wallet(125, ("log", 50));
        tracker.Adopt(new(start, null, null), []);
        Assert.Equal(1, Assert.Single(tracker.Run!.Events.Select(e => e.Event).OfType<Converted>()).Uses);
        var next = Wallet(5, ("bone", 2), ("log", 50)) with
        {
            Time = start.Time.AddHours(0.15), Xp = start.Xp.SetItem(TrainingObjective.Prayer, new Flow(1.5)),
        };
        var report = tracker.Observe(new(next, null, null));
        var run = tracker.Run!;
        Assert.True(run.Reached);
        Assert.Equal(2, Assert.Single(run.Events.Select(e => e.Event).OfType<Converted>()).Uses);
        Assert.Equal(20, Assert.Single(run.Merged(), s => s.RowId == "burn").Actions, 8);
        Assert.Equal(0.17, report.PlanHours, 8);
        Assert.Equal(0, run.End.Stock("bone"), 8);
        Assert.Equal(30, run.End.Stock("log"), 8);
        Assert.Equal(1, run.End.Stock(Points), 8);
    }

    [Theory]
    [InlineData(7, 0.1, 1)]
    [InlineData(10, 0.15, 0)]
    public void Prayer_tops_up_only_the_unpaid_part_of_the_activation_or_next_charge(double wallet, double target, double left)
    {
        var run = EventLoop.Run(Wallet(wallet, ("log", 20)), new PrayerRates(Praying, burn: true), "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, target), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["firemaking"] });
        Assert.True(run.Reached);
        Assert.Equal(1, run.Merged()[0].Actions, 8);
        Assert.Equal(19, run.End.Stock("log"), 8);
        Assert.Equal(left, run.End.Stock(Points), 8);
    }

    [Fact]
    public void Prayer_collects_both_runes_before_trying_for_the_first_bone()
    {
        var supplier = Golem with
        {
            Name = "Bat", EnemyId = Bat, XpPerHour = D(), Gives = D(("bone", 30)),
            Costs = D(("air", 20), ("body", 20)),
        };
        var rates = new PrayerRates(Praying, bury: true, supplier: supplier);
        var run = EventLoop.Run(Wallet(0, ("body", 1)), rates, "prayer",
            new WorldGoal.Xp(TrainingObjective.Prayer, 0.05), new RunnablePolicy(),
            new LoopOptions { Suppliers = ["runes"], CombatSuppliers = true, MaxEvents = 30 });
        Assert.True(run.Reached);
        Assert.Equal(0.255, run.Hours, 8);
        Assert.Equal(["air", "body", Bat, Praying.EnemyId], run.Merged().Select(s => s.EnemyId ?? s.RowId));
        Assert.Equal(1, Assert.Single(run.Merged(), s => s.EnemyId == Bat).Actions, 8);
        Assert.Equal(0, run.End.Stock("air"), 8);
        Assert.Equal(0, run.End.Stock("body"), 8);
        Assert.Equal(1, run.End.Stock("bone"), 8);
    }
}
