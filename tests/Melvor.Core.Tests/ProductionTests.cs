// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public class ProductionTests
{
    private const string Skill = "fletching", Entity = "MelvorBase:Fletching", Product = "Arrows", Input = "Shafts";
    private static readonly DateTime Epoch = new(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc);
    private static WorldSnapshot Start => new()
    {
        Time = Epoch,
        Xp = WorldSnapshot.Empty<Flow>().Add(Entity, default),
        Bank = WorldSnapshot.Empty<Flow>().Add(Input, new Flow(6)),
    };

    private static PlanRow Row(string name, double speed, string? item = null, double output = 0, double cost = 0, double xp = 1) =>
        new(name, name, true, 1, xp, speed, item is null ? new Dictionary<string, double>() : new() { [item] = output },
            cost > 0 ? new Dictionary<string, double> { [Input] = cost } : new Dictionary<string, double>());

    private static readonly PlanRow Shafts = Row(Input, 10, Input, 10);
    private static readonly PlanRow Arrows = Row(Product, 5, Product, 50, 15);
    private static readonly PlanRow Bolts = Row("Bolts", 3, "Bolts", 30, xp: 2);
    private static WorldGoal.Actions Do(double count, params string[] rows) =>
        new(count) { RowIds = rows.ToHashSet(StringComparer.Ordinal) };

    private sealed class Rates(params PlanRow[] rows) : IWorldRates
    {
        public string? SkillEntity(string key) => "MelvorBase:" + char.ToUpperInvariant(key[0]) + key[1..];
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => rows;
    }

    private static readonly SearchOptions Options = new() { Loop = new LoopOptions { Suppliers = [Skill] } };

    [Fact]
    public void The_same_skill_can_supply_the_selected_recipe_without_counting_supplier_actions()
    {
        var rates = new Rates(Shafts, Arrows, Bolts, Row("Wrong", 500, xp: 500));
        var goal = Do(10, Product);
        var s = HorizonSearch.Solve(Start, rates, new AnyUpgrades(), Skill, goal, new ProductionPolicy(), Options);
        Assert.True(s.Best.Reached);
        Assert.Equal(4.4, s.Best.Hours, 8);
        Assert.Equal(100, s.Best.End.Bank[Product].Value, 8);
        Assert.Equal(0, s.Best.End.Bank[Input].Value, 8);
        Assert.Equal(24, s.Best.Stretches.Where(x => x.RowId == Input).Sum(x => x.Actions), 8);
        Assert.Equal(10, s.Best.Stretches.Where(x => x.RowId == Product).Sum(x => x.Actions), 8);
        Assert.Equal(4.4, s.Best.End.Xp[Entity].Value, 8);
        var other = HorizonSearch.Alternatives(Start, rates, new AnyUpgrades(), Skill, goal, new ProductionPolicy(), Options);
        Assert.Equal(Product, Assert.Single(other).Name);
    }

    [Fact]
    public void Level_training_orders_only_the_supplies_needed_after_crediting_their_xp()
    {
        var goal = new WorldGoal.Xp(Entity, 4.4) { RowIds = new HashSet<string> { Product } };
        var rates = new Rates(Shafts, Arrows, Row("Wrong", 500, xp: 500));
        var s = HorizonSearch.Solve(Start, rates, new AnyUpgrades(), Skill, goal, new RunnablePolicy(), Options);
        Assert.True(s.Best.Reached);
        // Six shafts in stock, 24 made at 10/h and 30 used at 15/h.
        Assert.Equal(4.4, s.Best.Hours, 8);
        Assert.Equal(4.4, s.Best.End.Xp[Entity].Value, 8);
        Assert.Equal(0, s.Best.End.Bank[Input].Value, 8);
        Assert.Equal(100, s.Best.End.Bank[Product].Value, 8);
        Assert.Equal([Product, Input, Product], s.Best.Merged().Select(x => x.RowId));
        var free = EventLoop.Run(Start, rates, Skill, goal, new RunnablePolicy(_ => true), Options.Loop with { IsFree = _ => true });
        Assert.Equal(Product, Assert.Single(free.Merged()).RowId);
        Assert.Equal(6, free.End.Bank[Input].Value);
        Assert.Equal(220, free.End.Bank[Product].Value, 8);
    }

    [Fact]
    public void Replanning_counts_any_saved_xp_but_trains_only_on_the_selected_row()
    {
        var goal = new WorldGoal.Xp(Entity, 10) { RowIds = new HashSet<string> { Input } };
        var tracker = new PlanTracker(new Rates(Shafts, Bolts), new AnyUpgrades(), Skill, goal, new RunnablePolicy());
        Observation At(int day, double xp) => new(Start with
        {
            Time = Epoch.AddDays(day),
            Xp = Start.Xp.SetItem(Entity, new Flow(xp)),
        }, Entity, "Bolts");
        Assert.Equal(10, tracker.Adopt(At(0, 0), []).PlanHours, 8);
        var later = tracker.Observe(At(1, 6));
        Assert.True(later.Replanned);
        Assert.Equal(Input, later.Next);
        Assert.Equal(4, later.PlanHours, 8);
        Assert.Equal(Input, Assert.Single(tracker.Run!.Merged()).RowId);
        Assert.Equal(0, tracker.Observe(At(2, 12)).PlanHours);
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void A_level_target_counts_xp_from_each_tier_of_the_supply_chain_once()
    {
        const string log = "Log";
        var rates = new Rates(Row(log, 10, log, 10, xp: 3),
            Shafts with { Costs = new Dictionary<string, double> { [log] = 5 } }, Arrows);
        var goal = new WorldGoal.Xp(Entity, 8) { RowIds = new HashSet<string> { Product } };
        var run = EventLoop.Run(Start, rates, Skill, goal, new RunnablePolicy(), Options.Loop);
        Assert.True(run.Reached);
        // 1.2 h cutting 12 logs, 2.4 h making shafts and 2 h making arrows.
        Assert.Equal(5.6, run.Hours, 8);
        Assert.Equal(8, run.End.Xp[Entity].Value, 8);
        Assert.Equal(0, run.End.Bank[log].Value, 8);
        Assert.Equal(0, run.End.Bank[Input].Value, 8);
        Assert.Equal(100, run.End.Bank[Product].Value, 8);
    }

    [Fact]
    public void The_first_ingredient_accounts_for_training_on_a_partly_stocked_second_ingredient()
    {
        const string tips = "Arrowtips";
        var rates = new Rates(Row(tips, 10, tips, 10, xp: 0), Shafts,
            Arrows with { Costs = new Dictionary<string, double> { [tips] = 15, [Input] = 15 } });
        var goal = new WorldGoal.Xp(Entity, 4.4) { RowIds = new HashSet<string> { Product } };
        var run = EventLoop.Run(Start, rates, Skill, goal, new RunnablePolicy(), Options.Loop);
        Assert.True(run.Reached);
        Assert.Equal(7.4, run.Hours, 8);
        Assert.Equal(30, run.Stretches.Where(s => s.RowId == tips).Sum(s => s.Actions), 8);
        Assert.Equal(24, run.Stretches.Where(s => s.RowId == Input).Sum(s => s.Actions), 8);
        Assert.Equal(0, run.End.Bank[tips].Value, 8);
        Assert.Equal(0, run.End.Bank[Input].Value, 8);
        Assert.Equal(100, run.End.Bank[Product].Value, 8);
    }

    [Fact]
    public void Any_selected_row_counts_but_speed_also_depends_on_available_inputs()
    {
        var rates = new Rates(Shafts, Arrows, Bolts, Row("XP", 100, xp: 100));
        var goal = Do(10, Product, "Bolts");
        WorldRun Run(WorldSnapshot w, bool free = false) => EventLoop.Run(w, rates, Skill, goal,
            new ProductionPolicy(free ? _ => true : null), Options.Loop with { IsFree = free ? _ => true : null });
        var paid = Run(Start);
        Assert.Equal("Bolts", Assert.Single(paid.Merged()).RowId);
        Assert.Equal(10.0 / 3, paid.Hours, 8);
        var stocked = Run(Start with { Bank = Start.Bank.SetItem(Input, new Flow(30)) });
        Assert.Equal(Product, Assert.Single(stocked.Merged()).RowId);
        Assert.Equal(2, stocked.Hours, 8);
        var unlimited = Run(Start, true);
        Assert.Equal(2, unlimited.Hours, 8);
        Assert.Equal(6, unlimited.End.Bank[Input].Value);
    }

    [Fact]
    public void A_locked_or_missing_action_cannot_turn_into_generic_training()
    {
        var rates = new Rates(Shafts, Arrows with { Unlocked = false, LevelRequired = 50 });
        foreach (string id in new[] { Product, "absent" })
        {
            var run = EventLoop.Run(Start, rates, Skill, Do(5, id), new ProductionPolicy(), Options.Loop);
            Assert.False(run.Reached);
            Assert.Empty(run.Stretches);
        }
    }

    [Fact]
    public void The_tracker_uses_only_attributable_recipe_counts_and_stops_when_the_player_goes_idle()
    {
        var rates = new Rates(Shafts, Bolts);
        var tracker = new PlanTracker(rates, new AnyUpgrades(), Skill, Do(6, "Bolts"), new ProductionPolicy());
        static Observation At(int hour, string? row, int recipes) => new(Start with
        {
            Time = Epoch.AddHours(hour), Statistics = WorldSnapshot.Empty<double>().Add(Entity + "RecipesCreated", recipes),
        }, row is null ? null : Entity, row);
        Assert.Equal(2, tracker.Adopt(At(0, Input, 100), []).PlanHours, 8);
        tracker.Observe(At(1, Input, 102));
        Assert.Equal(0, tracker.Actions!.Done);
        tracker.Observe(At(2, "Bolts", 105));
        Assert.Equal(0, tracker.Actions.Done);
        Assert.True(tracker.Actions.Uncertain);
        var partial = tracker.Observe(At(3, "Bolts", 108));
        Assert.Equal(3, tracker.Actions.Done);
        Assert.Equal(1, partial.PlanHours, 8);
        tracker.Observe(At(3, "Bolts", 108));
        Assert.Equal(3, tracker.Actions.Done);
        var final = tracker.Observe(At(4, null, 112));
        Assert.Equal(6, tracker.Actions.Done);
        Assert.True(tracker.Complete);
        Assert.Equal(0, final.PlanHours);
        Assert.False(final.Replanned);
    }

    [Theory]
    [InlineData("hunting", "AnimalTrapped")]
    [InlineData("astrology", "TimesConstellationStudied")]
    public void Named_counters_can_finish_while_away_even_if_the_player_changed_activity(string skill, string suffix)
    {
        var rates = new Rates(Shafts, Bolts, Arrows);
        string entity = rates.SkillEntity(skill)!;
        Observation At(int day, int n) => new(Start with
        {
            Time = Epoch.AddDays(day),
            Xp = Start.Xp.SetItem(entity, default),
            Statistics = WorldSnapshot.Empty<double>().Add(entity + suffix + "|" + Input, n)
                .Add(entity + suffix + "|Bolts", n + 4).Add(entity + suffix + "|" + Product, 1000 * n),
        }, null, null);
        var tracker = new PlanTracker(rates, new AnyUpgrades(), skill, Do(10, Input, "Bolts"), new ProductionPolicy());
        tracker.Adopt(At(0, 101), []);
        tracker.Observe(At(1, 103));
        Assert.Equal(4, tracker.Actions!.Done);
        Assert.False(tracker.Actions.Uncertain);
        tracker.Observe(At(2, 106));
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void A_stage_success_does_not_count_an_incomplete_thieving_job()
    {
        const string key = "thieving", e = "MelvorBase:Thieving";
        var rates = new Rates(Row("Target", 4, xp: 40));
        var goal = Do(10, "Target");
        Observation At(int xp, int stages) => new(Start with
        {
            Xp = Start.Xp.SetItem(e, new Flow(xp)),
            Statistics = WorldSnapshot.Empty<double>().Add(e + "SuccessfulAction|Target", stages),
        }, e, "Target");
        var tally = new ActionProgress().Observe(goal, key, rates, At(0, 0), At(0, 2));
        Assert.Equal(0, tally.Done);
        tally = tally.Observe(goal, key, rates, At(0, 2), At(30, 12));
        Assert.Equal(3, tally.Done);
        Assert.NotNull(ActionProgress.TrackingNote(key));
    }

    [GameDataFact]
    public void Count_rocks_and_catches_from_their_duration_even_when_rewards_vary()
    {
        var calc = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), null);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add("MelvorBase:Mining", new Flow(13_034_431))
                .Add("MelvorBase:Hunting", new Flow(13_034_431)),
            Journal = WorldSnapshot.Empty<JournalEntry>().Add("MelvorBase:WildChicken", new JournalEntry(true, new Flow(150_000))),
        };
        var rocks = calc.Table("mining", new Dictionary<string, string?>(), world: world)!.Rows;
        Assert.NotEmpty(rocks);
        Assert.All(rocks, r => Assert.Equal(3_600_000 / (r.Values["interval"]!.Value * r.Values["hits"]!.Value),
            r.CompletionsPerHour!.Value, 8));
        var animals = calc.Table("hunting", new Dictionary<string, string?>(), world: world)!.Rows;
        Assert.Contains(animals, r => r.Values["size"] != 1 && r.CompletionsPerHour > 0);
        Assert.All(animals, r => Assert.Equal(3_600_000 / r.Values["cycle"]!.Value, r.CompletionsPerHour!.Value, 8));
    }

    [Theory]
    [InlineData("woodcutting", "Cuts")]
    [InlineData("mining", "RocksBroken")]
    [InlineData("fishing", "TotalCatches")]
    [InlineData("firemaking", "FiresLit")]
    [InlineData("cooking", "RecipesAttempted")]
    [InlineData("crafting", "RecipesCreated")]
    [InlineData("smithing", "RecipesCreated")]
    [InlineData("runecrafting", "RecipesCreated")]
    [InlineData("beastcrafting", "RecipesCreated")]
    public void A_skill_counter_alone_cannot_identify_the_recipe(string skill, string suffix)
    {
        var rates = new Rates(Bolts, Arrows);
        string entity = rates.SkillEntity(skill)!;
        var goal = Do(100, "Bolts");
        Observation At(int count, string? action) => new(Start with
        {
            Statistics = WorldSnapshot.Empty<double>().Add(entity + suffix, count),
        }, action is null ? null : entity, action);
        var tally = new ActionProgress().Observe(goal, skill, rates, At(100, null), At(102, "Bolts"));
        Assert.Equal(2, tally.Done);
        Assert.False(tally.Uncertain);
        tally = tally.Observe(goal, skill, rates, At(102, null), At(107, null));
        Assert.Equal(2, tally.Done);
        Assert.True(tally.Uncertain);
    }

    [Fact]
    public void An_agility_counter_counts_courses_once_and_cannot_distinguish_their_paths()
    {
        var rates = new Rates();
        var goal = Do(15, "A/1", "A/2");
        static Observation At(int runs, string path) => new(Start with
        {
            Statistics = WorldSnapshot.Empty<double>().Add("MelvorBase:AgilityCourseCompleted|A", runs)
                .Add("MelvorBase:AgilityCourseCompleted|B", 2 * runs),
        }, "MelvorBase:Agility", path);
        var tally = new ActionProgress().Observe(goal, "agility", rates, At(9, "A/1"), At(12, "A/2"));
        Assert.Equal(3, tally.Done);
        tally = tally.Observe(goal, "agility", rates, At(12, "A/2"), At(20, "A/3"));
        Assert.Equal(3, tally.Done);
        Assert.True(tally.Uncertain);
    }

    [Fact]
    public void A_long_chain_can_finish_but_a_cycle_cannot_supply_itself()
    {
        static PlanRow Produce(int level, int? needs) => Row($"work{level}", 10, $"item{level}", 10) with
        {
            Costs = needs is null ? new Dictionary<string, double>() : new Dictionary<string, double> { [$"item{needs}"] = 10 },
        };
        var chain = Enumerable.Range(1, 8).Select(i => Produce(i, i + 1)).ToList();
        WorldRun Run(PlanRow end) => EventLoop.Run(Start, new Rates([.. chain, end]), Skill, Do(5, "work1"),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });
        var made = Run(Produce(9, null));
        Assert.True(made.Reached);
        Assert.Equal(4.5, made.Hours, 8);
        Assert.Equal(5, made.End.Bank["item1"].Value);
        Assert.False(Run(Produce(9, 6)).Reached);
        // The dead end above also appears as a separate, much shorter request.
        var shorter = HorizonSearch.Solve(Start, new Rates([.. chain, Produce(9, 10), Produce(10, null)]), new AnyUpgrades(),
            Skill, Do(5, "work1", "work8"), new ProductionPolicy(), Options);
        Assert.True(shorter.Baseline.Reached);
        Assert.Equal(1.5, shorter.Baseline.Hours, 8);
    }

    [Fact]
    public void Making_an_input_counts_when_that_action_is_also_selected()
    {
        var rates = new Rates(Shafts, Arrows);
        var goal = Do(10, Product, Input);
        var run = HorizonSearch.Evaluate(Start, rates, new AnyUpgrades(), Skill, goal, new ProductionPolicy(),
            [new SearchStep.Run(Product, null, Product)], Options.Loop).Run;
        Assert.True(run.Reached);
        Assert.Equal(10, run.Stretches.Sum(s => s.Actions), 8);
        Assert.Contains(run.Stretches, s => s.RowId == Input);
    }

    [Fact]
    public void From_scratch_only_sets_aside_the_original_stack()
    {
        var held = Start.Bank;
        Assert.Empty(WorldView.Available(Start, held).Bank);
        var changed = Start with { Bank = Start.Bank.SetItem(Input, new Flow(10)).Add("new", new Flow(3)) };
        var later = WorldView.Available(changed, held);
        Assert.Equal(4, later.Bank[Input].Value);
        Assert.Equal(3, later.Bank["new"].Value);
        Assert.Equal(10, WorldView.Available(changed, null).Bank[Input].Value);
        Assert.Empty(WorldView.Available(Start with { Bank = Start.Bank.SetItem(Input, new Flow(2)) }, held).Bank);
    }

    [Fact]
    public void A_fraction_below_one_batch_cannot_pay_for_the_faster_supplier()
    {
        const string fuel = "fuel";
        var fast = Row("Fast", 30, Input, 90) with { Costs = new Dictionary<string, double> { [fuel] = 30 } };
        var rates = new Rates(fast, Shafts, Arrows);
        var world = Start with { Bank = WorldSnapshot.Empty<Flow>().Add(fuel, new Flow(0.9)) };
        var run = EventLoop.Run(world, rates, Skill, Do(1, Product), new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal([Input, Product], run.Merged().Select(s => s.RowId));
        Assert.Equal(0.5, run.Hours, 8);
        Assert.Equal(0.9, run.End.Bank[fuel].Value);
    }

    [Fact]
    public void A_smaller_stack_with_one_complete_action_beats_an_unusable_fast_stack()
    {
        var sharp = Row("Sharp", 10, cost: 50);
        var blunt = Row("Blunt", 5, cost: 10);
        var world = Start with { Bank = Start.Bank.SetItem(Input, new Flow(2)) };
        var run = EventLoop.Run(world, new Rates(sharp, blunt), Skill, Do(2, "Sharp", "Blunt"),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.False(run.Reached);
        Assert.Equal("Blunt", Assert.Single(run.Stretches).RowId);
        Assert.Equal(0, run.End.Bank.GetValueOrDefault(Input).Value);
    }

    [Fact]
    public void A_known_skill_with_an_unidentified_action_cannot_credit_the_aggregate_counter()
    {
        var before = new Observation(Start, Entity, null);
        var after = new Observation(Start with
        {
            Statistics = WorldSnapshot.Empty<double>().Add(Entity + "RecipesCreated", 3),
        }, Entity, "Bolts");
        var tally = new ActionProgress().Observe(Do(3, "Bolts"), Skill, new Rates(Bolts), before, after);
        Assert.Equal(0, tally.Done);
        Assert.True(tally.Uncertain);
    }

    [Fact]
    public void Make_the_first_meal_without_spending_it_to_get_its_own_ingredients()
    {
        const string meal = "meal", baseItem = "base";
        var hungry = Row("job", 1) with
        {
            Meal = new(meal, "safe"), Costs = new Dictionary<string, double> { [meal] = 3 },
        };
        var cook = Row("cook", 10, meal, 100) with { Costs = new Dictionary<string, double> { [baseItem] = 10 } };
        var bonus = Row("stall", 10, baseItem, 10) with { Meal = new(meal, null, KeepOne: true) };
        var plain = Row("stall", 1, baseItem, 1) with { Variant = "nofood" };
        var rapid = Row("chest", 100, baseItem, 100) with { Costs = new Dictionary<string, double> { [meal] = 1 } };
        WorldRun Run(WorldSnapshot w, params PlanRow[] sources) => EventLoop.Run(w, new Rates([hungry, cook, .. sources]),
            Skill, Do(1, "job"), new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.False(Run(Start, bonus, rapid).Reached);
        var made = Run(Start, bonus, rapid, plain);
        Assert.True(made.Reached);
        Assert.Equal(["stall", "cook", "job"], made.Stretches.Select(s => s.RowId));
        Assert.Equal("nofood", made.Stretches[0].Variant);
        Assert.Equal(7, made.End.Bank[meal].Value);
        Assert.Equal(3, made.Stretches[^1].Costs[meal]);
        var held = Run(Start with { Bank = Start.Bank.Add(meal, new Flow(1)) }, bonus, plain);
        Assert.True(held.Reached);
        Assert.True(held.Stretches.Single(s => s.RowId == "stall").Meal?.KeepOne);
        Assert.Equal(8, held.End.Bank[meal].Value);
    }

    [Fact]
    public void One_meal_cannot_make_a_supplier_that_needs_hundreds_look_faster()
    {
        const string meal = "meal";
        var job = Row("job", 1, cost: 1) with { Meal = new(meal, null, KeepOne: true) };
        var pricey = Row("fast", 20, Input, 20) with { Costs = new Dictionary<string, double> { [meal] = 20 } };
        var safe = Row("safe", 10, Input, 10);
        var kitchen = Row("cook", 1, meal, 1);
        WorldRun Run(int stock) => EventLoop.Run(Start with { Bank = WorldSnapshot.Empty<Flow>().Add(meal, new Flow(stock)) },
            new Rates(job, pricey, safe, kitchen), Skill, Do(100, "job"), new ProductionPolicy(), Options.Loop with { WholeActions = true });
        var scarce = Run(1);
        Assert.True(scarce.Reached);
        Assert.Equal(["safe", "job"], scarce.Merged().Select(s => s.RowId));
        Assert.Equal(1, scarce.End.Bank[meal].Value);
        Assert.Equal(110, scarce.Hours, 8);
        var plenty = Run(101);
        Assert.True(plenty.Reached);
        Assert.Equal(["fast", "job"], plenty.Merged().Select(s => s.RowId));
        Assert.Equal(1, plenty.End.Bank[meal].Value);
        Assert.Equal(105, plenty.Hours, 8);
    }

    [Fact]
    public void Optional_upgrades_cannot_buy_missing_goal_materials_by_time_alone()
    {
        var key = new Upgrade("toolbelt:key", "Chest key", new Dictionary<string, double> { ["key"] = 1 }, Upgrades.NoCost);
        var timed = new SearchOptions { UnitHours = new Dictionary<string, double?> { ["key"] = 0.1 } };
        var paid = timed with { StockedUpgradesOnly = true };
        Assert.Equal(0.1, timed.Price(Start, key));
        Assert.Null(paid.Price(Start, key));
        Assert.Equal(0, paid.Price(Start with { Bank = Start.Bank.Add("key", new Flow(1)) }, key));
    }

    [Fact]
    public void A_supplier_too_costly_for_one_route_can_still_fund_another()
    {
        var job = Row("job", 1, cost: 1);
        var costly = Row("costly", 2, Input, 2) with { Costs = new Dictionary<string, double> { ["ore"] = 2 } };
        var better = Row("better", 10, Input, 10) with { Costs = new Dictionary<string, double> { ["ore"] = 10 } };
        // One ore takes 0.6 hours. The first challenger has just 0.5 hours
        // left to beat the direct source. The next one has 0.9 hours.
        var rates = new Rates(job, Row("direct", 1, Input, 1), costly, better, Row("mine", 1 / 0.6, "ore", 1 / 0.6));
        var result = EventLoop.Run(Start with { Bank = WorldSnapshot.Empty<Flow>() }, rates,
            Skill, Do(1, "job"), new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.True(result.Reached);
        Assert.Equal(["mine", "better", "job"], result.Merged().Select(s => s.RowId));
        Assert.Equal(1.7, result.Hours, 8);
    }

    [Fact]
    public void An_activity_chosen_as_the_first_move_runs_after_its_ingredients_are_ready()
    {
        var noShafts = Start with { Bank = WorldSnapshot.Empty<Flow>() };
        var rates = new Rates(Shafts, Arrows, Bolts);
        var goal = Do(3, Product, "Bolts");
        var first = new SearchStep.Run(Arrows.RowId, Arrows.Variant, Arrows.Name);
        var second = new SearchStep.Run(Bolts.RowId, Bolts.Variant, Bolts.Name);
        var (run, points) = HorizonSearch.Evaluate(noShafts, rates, new AnyUpgrades(), Skill, goal,
            new ProductionPolicy(), [first, second], Options.Loop with { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal([Input, Product], run.Merged().Select(s => s.RowId));
        Assert.Equal(1.5, run.Hours, 8);
        Assert.Equal([0d], points);
    }

    private sealed class CookingRates(bool cache) : IWorldRates
    {
        public int TechniqueCap(string id) => 1;
        public string? SkillEntity(string key) => key == "cook" ? key : Entity;
        public string? SupplyLevels(WorldSnapshot w) => cache ? "fixed" : null;
        public int MenuChecks { get; private set; }
        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot w)
        {
            if (itemId == "unavailable") MenuChecks++;
            return [];
        }
        public IReadOnlyList<PlanFood> Foods() => [new("pie", 10), new("fish", 10), new("unavailable", 20)];
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == "cook"
            ? [
                Row("spice", 1, "spice", 1),
                Row("pie", 10, "pie", 10) with { Costs = new Dictionary<string, double> { ["spice"] = 20 } },
                Row("fish", 5, "fish", 5),
            ]
            : [
                Row("fight", 1, Product, 1, xp: Melvor.Core.Saves.ExperienceTable.XpForLevel(2)) with { Eats = new(10, "pie", 10) },
                Row("locked", 1, Product, 1) with { Unlocked = false, LevelRequired = 2 },
            ];
    }

    [Fact]
    public void Sampled_food_choices_share_only_matching_stock_levels_and_rates()
    {
        var rates = new CookingRates(true);
        var goal = new ProductGoal(Product, 2);
        var loop = new LoopOptions { Suppliers = ["cook"], WholeActions = true };
        var first = new EventLoop.Runner(Start, rates, Skill, goal, new ProductionPolicy(product: goal), loop);
        int checks = rates.MenuChecks;
        Assert.True(checks > 0);
        Assert.Equal("fish", first.Row?.RowId);

        string? Branch(int spice, CookingRates? other = null)
        {
            var branch = first.Clone();
            branch.Rates = other ?? rates;
            var after = branch.S with { Bank = branch.S.Bank.Add("spice", new Flow(spice)) };
            branch.Inject(new RareDrop("spice", spice), after, 0, false, new HashSet<WorldInput> { WorldInput.Bank });
            var fresh = new EventLoop.Runner(after, new CookingRates(false), Skill, goal, new ProductionPolicy(product: goal), loop);
            Assert.Equal(fresh.Row?.RowId, branch.Row?.RowId);
            return branch.Row?.RowId;
        }

        Assert.Equal("fish", Branch(1));
        Assert.Equal(checks, rates.MenuChecks);
        Assert.Equal("pie", Branch(2));
        Assert.True(rates.MenuChecks > checks);
        checks = rates.MenuChecks;
        Assert.Equal("pie", Branch(3));
        Assert.Equal("fish", Branch(1));
        Assert.Equal(checks, rates.MenuChecks);
        var changed = new CookingRates(true);
        Assert.Equal("pie", Branch(3, changed));
        Assert.True(changed.MenuChecks > 0);
        Assert.Equal("fish", first.Row?.RowId);
    }

    [Fact]
    public void Recheck_a_whole_meal_when_ingredients_fall_below_one_batch_but_stay_positive()
    {
        var start = Start with { Bank = WorldSnapshot.Empty<Flow>().Add("spice", new Flow(3)) };
        var goal = new ProductGoal(Product, 2);
        // A level boundary after the first fight splits the food order.
        WorldRun Run(bool cache) => EventLoop.Run(start, new CookingRates(cache), Skill, goal,
            new ProductionPolicy(product: goal), new LoopOptions { Suppliers = ["cook"], WholeActions = true });
        var result = Run(true);
        var reference = Run(false);
        Assert.True(result.Reached);
        Assert.Equal(["pie", "fight", "fish", "fight"], result.Merged().Select(s => s.RowId));
        Assert.Equal(1, result.End.Bank["spice"].Value);
        Assert.Equal(reference.End.Hash, result.End.Hash);
        Assert.Equal(reference.Hours, result.Hours);
    }

    private static PlanRow Needs(string name, string item, string cost, double speed = 10) =>
        Row(name, speed, item, speed) with { Costs = new Dictionary<string, double> { [cost] = speed } };

    private static IEnumerable<PlanRow> LinksToOre() =>
        Enumerable.Range(1, 7).Select(i => Needs($"link{i}", $"link{i}", i == 7 ? "ore" : $"link{i + 1}"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_short_supply_chain_gets_its_own_price_even_after_a_longer_one(bool deepFirst)
    {
        // At the last tier only the slow mine fits. From the other job there
        // is room for the fast two-step route to the very same unit of ore.
        var deep = Needs("deep", Product, "link1");
        var shallow = Needs("shallow", Product, "ore");
        var rates = new Rates([.. (deepFirst ? new[] { deep, shallow } : new[] { shallow, deep }),
            Row("direct", 1), .. LinksToOre(), Row("slow", 0.5, "ore", 0.5), Needs("refine", "ore", "raw"), Row("mine", 10, "raw", 10)]);
        var run = EventLoop.Run(Start, rates, Skill, Do(1, "deep", "shallow", "direct"),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal(["mine", "refine", "shallow"], run.Merged().Select(s => s.RowId));
        Assert.Equal(0.3, run.Hours, 8);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_maker_blocked_by_a_cycle_can_supply_another_route_at_the_same_depth(bool cyclicFirst)
    {
        // Refining ore needs flux. When pricing flux itself we must discard
        // that route. But when pricing a bar we can gather fresh flux first.
        var flux = Needs("use flux", Product, "flux", 1);
        var bar = Needs("use bar", Product, "bar");
        var rates = new Rates([.. (cyclicFirst ? new[] { flux, bar } : new[] { bar, flux }), Row("direct", 1),
            Needs("recover flux", "flux", "ore"), Row("gather", 10, "flux", 10), Needs("smelt", "bar", "ore"),
            Row("slow", 0.5, "ore", 0.5), Needs("refine", "ore", "flux")]);
        var run = EventLoop.Run(Start, rates, Skill, Do(1, "use flux", "use bar", "direct"),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal(["gather", "refine", "smelt", "use bar"], run.Merged().Select(s => s.RowId));
        Assert.Equal(0.4, run.Hours, 8);
    }

    [Fact]
    public void A_nested_supplier_must_fit_the_remaining_depth_when_running_the_plan()
    {
        // A fast refinery would need a ninth supplier. At this depth the
        // slower mine is the only one that can actually provide the ore.
        var rates = new Rates([Needs("job", Product, "link1"), .. LinksToOre(), Row("slow", 0.5, "ore", 0.5),
            Needs("refine", "ore", "raw"), Row("mine", 10, "raw", 10)]);
        var run = EventLoop.Run(Start, rates, Skill, Do(1, "job"),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal("slow", run.Stretches[0].RowId);
        Assert.Equal(2.8, run.Hours, 8);
    }

    [Fact]
    public void A_batch_that_exceeds_one_consumers_budget_can_still_make_another_the_best_choice()
    {
        // The same missing ore gets just 0.2 h to beat the direct row for
        // the first consumer, then 0.9 h for the second.
        var rates = new Rates(Row("direct", 1), Needs("slow", Product, "ore", 1.25), Needs("fast", Product, "ore"),
            Row("mine", 2, "ore", 2));
        var run = EventLoop.Run(Start, rates, Skill, Do(1, "direct", "slow", "fast"),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal(["mine", "fast"], run.Merged().Select(s => s.RowId));
        Assert.Equal(0.6, run.Hours, 8);
    }

    [Fact]
    public void The_last_tier_can_start_with_one_stocked_batch_then_switch_when_stock_runs_out()
    {
        var rates = new Rates([Needs("job", Product, "link1"), .. LinksToOre(), Row("slow", 0.5, "ore", 0.5),
            Needs("refine", "ore", "raw"), Row("mine", 10, "raw", 10)]);
        var stocked = Start with { Bank = Start.Bank.Add("raw", new Flow(1)) };
        var run = EventLoop.Run(stocked, rates, Skill, Do(2, "job"),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal("refine", run.Stretches[0].RowId);
        Assert.Equal(1, run.Stretches.Single(s => s.RowId == "slow").Actions);
        Assert.Equal(3.7, run.Hours, 8);
    }

    private sealed class LimitedKitchen(bool limitedFruit = false, double hpPerFight = 10, bool cache = true) : IWorldRates
    {
        public int TechniqueCap(string id) => 1;
        public string? SkillEntity(string key) => key switch { "cook" => key, "prayer" => "MelvorBase:Prayer", _ => Entity };
        public string? SupplyLevels(WorldSnapshot w) => cache ? "fixed" : null;
        public IReadOnlyList<PlanFood> Foods() => [new("pie", 10), new("fish", 10)];
        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) => id == "spice"
            ? [new("shop:spice", PlanRecipe.Shop, "Spice", new Dictionary<string, double> { [id] = 1 },
                new Dictionary<string, double>(), new Dictionary<string, double> { ["gp"] = 100 },
                true, null, null, new Dictionary<string, double>())] : [];
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == "cook"
            ? [
                Row("pie", 10, "pie", 10) with { Costs = limitedFruit
                    ? new Dictionary<string, double> { ["spice"] = 10, ["fruit"] = 10 }
                    : new Dictionary<string, double> { ["spice"] = 10 } },
                Row("fish", 5, "fish", 5),
            ]
            : [Row("fight", 1, Product, 1) with { Eats = new(hpPerFight, "pie", 10) }];
    }

    [Theory]
    [InlineData(235, 2)]
    [InlineData(50, 0)]
    [InlineData(700, 5)]
    public void A_limited_shop_budget_can_cover_part_of_the_food_before_switching(int gp, int pies)
    {
        var start = Start with { Currencies = WorldSnapshot.Empty<Flow>().Add("gp", new Flow(gp)) };
        var goal = new ProductGoal(Product, 5);
        WorldRun Run(bool cache) => EventLoop.Run(start, new LimitedKitchen(cache: cache), Skill, goal,
            new ProductionPolicy(product: goal), new LoopOptions { Suppliers = ["cook"], WholeActions = true });
        var run = Run(true);
        Assert.Equal(Run(false).End.Hash, run.End.Hash);
        Assert.True(run.Reached);
        Assert.Equal(5, run.End.Stock(Product));
        Assert.Equal(5 + pies / 10d + (5 - pies) / 5d, run.Hours, 8);
        Assert.Equal(gp - 100 * pies, run.End.Currencies["gp"].Value);
        Assert.Equal(pies, run.Events.Select(e => e.Event).OfType<Converted>().Sum(c => c.Uses));
        Assert.Equal(0, run.End.Stock("spice"), 8);
        Assert.Equal(0, run.End.Stock("pie"), 8);
        Assert.Equal(0, run.End.Stock("fish"), 8);
    }

    [Theory]
    [InlineData(2, 10, 2)]
    [InlineData(1, 20, 0)]
    public void The_kitchen_only_buys_ingredients_for_servings_that_can_fund_a_fight(int fruit, int hp, int pies)
    {
        var start = Start with
        {
            Bank = Start.Bank.Add("fruit", new Flow(fruit)),
            Currencies = WorldSnapshot.Empty<Flow>().Add("gp", new Flow(2000)),
        };
        var goal = new ProductGoal(Product, 5);
        var run = EventLoop.Run(start, new LimitedKitchen(limitedFruit: true, hpPerFight: hp), Skill, goal,
            new ProductionPolicy(product: goal), new LoopOptions { Suppliers = ["cook"], WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal(fruit - pies, run.End.Stock("fruit"), 8);
        Assert.Equal(2000 - 100 * pies, run.End.Currencies["gp"].Value);
        Assert.Equal(0, run.End.Stock("spice"), 8);
        Assert.Equal(5 * hp / 10 - pies, run.Stretches.Sum(s => s.Costs.GetValueOrDefault("fish")), 8);
    }

    [Theory]
    [InlineData(235, 2)]
    [InlineData(99, 0)]
    [InlineData(500, 5)]
    public void Pricing_food_for_combat_XP_respects_the_remaining_wallet(int gp, int pies)
    {
        const string prayer = "MelvorBase:Prayer";
        var start = Start with
        {
            Xp = Start.Xp.Add(prayer, Flow.Zero),
            Currencies = Start.Currencies.Add("gp", new Flow(gp)),
        };
        WorldRun Run(bool cache) => EventLoop.Run(start, new LimitedKitchen(cache: cache), "prayer",
            new WorldGoal.Xp(prayer, 5), new RunnablePolicy(), new LoopOptions { Suppliers = ["cook"] });
        var run = Run(true);
        var reference = Run(false);
        Assert.True(run.Reached);
        Assert.Equal(reference.End.Hash, run.End.Hash);
        Assert.Equal(reference.Merged().Select(s => (s.RowId, s.Hours)), run.Merged().Select(s => (s.RowId, s.Hours)));
        Assert.Equal(5, run.End.Xp[prayer].Value, 9);
        Assert.Equal(gp - 100 * pies, run.End.Currencies["gp"].Value);
        Assert.Equal(5 + pies / 10d + (5 - pies) / 5d, run.Hours, 8);
        Assert.Equal(pies, run.Events.Select(e => e.Event).OfType<Converted>().Sum(c => c.Uses));
    }

    private sealed class ItemRates(bool cached, string? choice) : IWorldRates
    {
        public string? SkillEntity(string key) => Entity;
        public int TechniqueCap(string id) => 1;
        public string? SupplyLevels(WorldSnapshot w) => cached ? "constant" : null;
        public IReadOnlyDictionary<string, string>? Sources { get; } = choice is null ? null :
            new Dictionary<string, string> { [Input] = choice };
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
        [
            Shafts, Row("Fast", 100, Input, 100),
            Row("Bird", 10) with { Gives = new Dictionary<string, double> { ["Feathers"] = 10, [Input] = 10 } },
            Arrows with { Costs = new Dictionary<string, double> { ["Feathers"] = 5, [Input] = 15 } },
        ];
        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot w) => itemId == Input
            ? [new PlanRecipe("shop:bundle", PlanRecipe.Shop, "Buy shafts", new Dictionary<string, double> { [Input] = 10 },
                new Dictionary<string, double>(), new Dictionary<string, double> { ["coins"] = 1 },
                true, null, null, new Dictionary<string, double>())] : [];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Source_choices_only_constrain_the_item_being_sourced_and_still_credit_incidental_items(bool cached)
    {
        var world = Start with
        {
            Bank = WorldSnapshot.Empty<Flow>(),
            Currencies = WorldSnapshot.Empty<Flow>().Add("coins", new Flow(2)),
        };
        WorldRun Run(string? choice) => EventLoop.Run(world, new ItemRates(cached, choice), Skill, Do(5, Product),
            new ProductionPolicy(), Options.Loop with { WholeActions = true });

        // Five birds pay for the feathers and also give five shafts. The
        // selected row only needs to make the other ten, even with a shop open.
        var slow = Run(WorldSources.Row(Skill, Input));
        Assert.True(slow.Reached);
        Assert.Equal(2.5, slow.Hours, 8);
        Assert.Equal(10, slow.Stretches.Where(s => s.RowId == Input).Sum(s => s.Actions), 8);
        Assert.Equal(5, slow.Stretches.Where(s => s.RowId == "Bird").Sum(s => s.Actions), 8);
        Assert.Equal(2, slow.End.Currencies["coins"].Value);
        Assert.Equal(0, slow.End.Stock(Input), 8);
        Assert.Equal(50, slow.End.Stock(Product), 8);
        Assert.Equal(1.6, Run(WorldSources.Row(Skill, "Fast")).Hours, 8);
        var buy = Run("shop:bundle");
        Assert.True(buy.Reached);
        Assert.Equal(1.5, buy.Hours, 8);
        Assert.Equal(1, buy.End.Currencies["coins"].Value);
        Assert.Equal(buy.Hours, Run(null).Hours);
        Assert.False(Run("shop:missing").Reached);
    }

    private sealed class ChestOrCraft : IWorldRates
    {
        public string? SkillEntity(string key) => Entity;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
        [
            Row("tips", 10, "tips", 10, xp: 0), Shafts,
            Arrows with { Costs = new Dictionary<string, double> { ["tips"] = 15, [Input] = 15 } },
        ];
        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) => id == Input
            ? [new("open:chest", PlanRecipe.Open, "Open chest", new Dictionary<string, double> { [Input] = 10 },
                new Dictionary<string, double> { ["chest"] = 1 }, new Dictionary<string, double>(),
                true, null, null, new Dictionary<string, double>())] : [];
    }

    [Theory]
    [InlineData(0, 30, 24)]
    [InlineData(1, 36, 20)]
    [InlineData(6, 66, 0)]
    public void A_chest_in_the_catalogue_only_replaces_supplier_xp_when_it_can_be_opened(int chests, int tips, int shafts)
    {
        var start = Start with { Bank = Start.Bank.Add("chest", new Flow(chests)) };
        var goal = new WorldGoal.Xp(Entity, 4.4) { RowIds = new HashSet<string> { Product }, FastestXp = true };
        var run = EventLoop.Run(start, new ChestOrCraft(), Skill, goal, new RunnablePolicy(), Options.Loop);
        Assert.True(run.Reached);
        Assert.Equal(4.4, run.End.Xp[Entity].Value, 8);
        Assert.Equal(tips, run.Stretches.Where(s => s.RowId == "tips").Sum(s => s.Actions), 8);
        Assert.Equal(shafts, run.Stretches.Where(s => s.RowId == Input).Sum(s => s.Actions), 8);
        Assert.Equal(0, run.End.Stock("tips"), 8);
        Assert.Equal(0, run.End.Stock(Input), 8);
    }
}
