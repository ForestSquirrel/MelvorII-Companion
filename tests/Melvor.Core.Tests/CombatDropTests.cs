// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

/// <summary>Combat loot as a goal and as an ingredient in another skill's plan.</summary>
public partial class CombatDropTests
{
    private const string Hp = "MelvorBase:Hitpoints", Magic = "MelvorBase:Magic", Craft = "T:Crafting";
    private const string Key = WorldCombat.DropPrefix + "hide";

    private static Dictionary<string, double> D(params (string Id, double Value)[] pairs) =>
        pairs.ToDictionary(x => x.Id, x => x.Value, StringComparer.Ordinal);

    private static readonly PlanCombatSource Cow = new("cow", "Cow", 10, D((Hp, 300), (Magic, 900)),
        D(("hide", 20), ("bones", 10)), D(("rune", 30), ("potion", 1)), FoodHp: new PlanFoodNeed(100, "pie", 20));
    private static readonly PlanCombatSource Bare = Cow with { Costs = D(), FoodHp = null };

    private sealed class Rates(params PlanCombatSource[] fights) : IPlanRates
    {
        public List<string> Asked { get; } = [];
        public List<PlanRecipe> Conversions { get; } = [];
        public IReadOnlyList<PlanRecipe> Recipes(string id, IReadOnlyDictionary<string, double> xp) =>
            Conversions.Where(r => r.Gives.ContainsKey(id)).ToList();
        public string ItemName(string itemId) => itemId;
        public string SkillName(string skill) => skill;
        public string? SkillEntity(string key) => key switch
        {
            "craft" => Craft, "cook" => "T:Cooking", "runecraft" => "T:Runecrafting", "hunt" => "T:Hunting", _ => null,
        };
        public IReadOnlyList<PlanRow> Rows(string key, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null) =>
            key switch
            {
                "craft" => [new("gloves", "Gloves", true, 1, 100, 10, D(("gloves", 10)), D(("hide", 20)))],
                "cook" => [new("pie", "Pie", true, 1, 50, 20, D(("pie", 20)), D())],
                "runecraft" => [new("rune", "Rune", true, 1, 50, 30, D(("rune", 30), ("hide", 1)), D())],
                "hunt" => [new("hunt", "Hunt", true, 1, 50, 12, D(("hide", 12)), D())],
                _ => [],
            };

        public IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel)
        {
            Asked.Add(itemId);
            return fights.Where(f => f.Gives.ContainsKey(itemId)).ToList();
        }

        public IReadOnlyList<PlanProducer> Producers(string itemId) => [];
        public double? UnitHours(string itemId) => null;
        public IReadOnlyList<PlanFood> Foods() => [new("pie", 20), new("fish", 10)];
        public PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
            Action<string, int, int>? progress, CancellationToken cancel) => throw new InvalidOperationException("Loot does not require a training spot");
    }

    private static WorldSnapshot Start(params (string Id, double Value)[] bank) => new()
    {
        Time = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc),
        Bank = D(bank).ToImmutableSortedDictionary(p => p.Key, p => new Flow(p.Value), StringComparer.Ordinal),
    };

    private static WorldRun Drops(Rates rates, WorldSnapshot w, double quantity, LoopOptions? options = null) =>
        EventLoop.Run(w, new PlanRatesWorld(rates), Key, new WorldGoal.Made("hide", quantity), new RunnablePolicy(options?.IsFree), options);

    [Fact]
    public void The_same_fight_matches_the_planner_for_kills_loot_food_consumables_and_all_xp()
    {
        var rates = new Rates(Cow);
        var w = Start(("hide", 60), ("rune", 75), ("potion", 4), ("pie", 12), ("fish", 10));
        var run = Drops(rates, w, 40);
        Assert.True(run.Reached);
        Assert.Equal(["hide"], rates.Asked);
        // Same initial supplies and 40 *new* hides. The Planner's item goal counts the 60 we own.
        var bank = w.Bank.ToDictionary(p => p.Key, p => p.Value.Value);
        var step = Assert.Single(new Planner(rates, D(), bank).Run([new ItemGoal("g", "hide", 100, true)]).Steps);
        Assert.True(step.Reached);
        var s = Assert.Single(run.Merged());
        Assert.Equal(2, run.Hours, 6);
        Assert.Equal(step.Hours, run.Hours, 6);
        Assert.Equal(step.Enemy, s.EnemyId);
        Assert.Equal(step.Kills, s.Actions, 6);
        Assert.Equal(100, run.End.Bank["hide"].Value, 6);
        Assert.Equal(20, run.End.Bank["bones"].Value, 6);
        Assert.Equal(10, s.Costs["pie"], 6);
        Assert.Equal(step.Consumed.Count, s.Costs.Count);
        Assert.Equal(step.Produced.Count, s.Gives.Count);
        foreach (var (id, q) in step.Consumed)
        {
            Assert.Equal(q, s.Costs[id], 6);
            Assert.Equal(bank[id] - q, run.End.Bank[id].Value, 6);
        }
        foreach (var (id, q) in step.Produced) Assert.Equal(q, s.Gives[id], 6);
        Assert.Equal(2, step.Skills.Count);
        foreach (var skill in step.Skills)
        {
            Assert.Equal(skill.XpGained, run.End.Xp[skill.Skill].Value, 6);
            Assert.Equal(skill.XpGained, s.FightXp![skill.Skill], 6);
        }
    }

    [Fact]
    public void Only_killable_enemies_with_positive_yield_qualify_including_the_stocked_variant()
    {
        var rates = new Rates(Cow with { KillsPerHour = 0, Stocked = Bare }, Bare with { Gives = D(("hide", 0)) },
            Bare with { Gives = D(("hide", double.PositiveInfinity)) }, Bare with { KillsPerHour = double.NaN });
        var rows = new PlanRatesWorld(rates);
        Assert.Equal(Hp, rows.SkillEntity(Key));
        var only = Assert.Single(rows.Rows(Start(), Key));
        Assert.Equal(WorldCombat.Stocked, only.Variant);
        Assert.Equal("enemy:cow", only.RowId);
        Assert.Empty(rows.Rows(Start(), WorldCombat.DropPrefix + "unknown"));
        Assert.False(Drops(new Rates(), Start(("hide", 1000)), 1).Reached);
    }

    [Fact]
    public void A_drop_goal_uses_item_rate_instead_of_hitpoints_xp_or_kill_rate()
    {
        var low = Bare with { EnemyId = "wolf", Name = "Wolf", KillsPerHour = 300, Gives = D(("hide", 2)), XpPerHour = D((Hp, 9999)) };
        var high = Bare with { XpPerHour = D() };
        var rates = new Rates(low, high);
        var run = Drops(rates, Start(), 40);
        Assert.True(run.Reached);
        Assert.Equal("cow", Assert.Single(run.Merged()).EnemyId);
        Assert.Equal(2, run.Hours, 6);
        var alts = HorizonSearch.Alternatives(Start(), new PlanRatesWorld(rates), new AnyUpgrades(), Key,
            new WorldGoal.Made("hide", 40), new RunnablePolicy(), topRows: 1);
        Assert.Equal("Cow", Assert.Single(alts).Name);
    }

    [Fact]
    public void Supplies_can_change_which_fight_is_fastest()
    {
        var rates = new Rates(Bare with { Costs = D(("rune", 30)), Stocked = Bare with { Gives = D(("hide", 15)) } });
        var run = Drops(rates, Start(), 30, new LoopOptions { Suppliers = ["runecraft"] });
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 6);
        Assert.Equal(WorldCombat.Stocked, Assert.Single(run.Merged()).Variant);
        var free = Drops(rates, Start(), 30, new LoopOptions { IsFree = _ => true });
        Assert.Equal(1.5, free.Hours, 6);
        Assert.Equal(45, Assert.Single(free.Merged()).Costs["rune"], 6);
        Assert.False(free.End.Bank.ContainsKey("rune"));
    }

    [Fact]
    public void Skilling_byproducts_and_initial_ownership_do_not_count_toward_combat_loot()
    {
        var rates = new Rates(Bare with { Costs = D(("rune", 30)) });
        var run = Drops(rates, Start(("hide", 50)), 20, new LoopOptions { Suppliers = ["runecraft"] });
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 6);
        Assert.Equal(71, run.End.Bank["hide"].Value, 6);
        Assert.Equal(["rune", "enemy:cow"], run.Merged().Select(s => s.RowId));
    }

    [Fact]
    public void A_fight_that_consumes_its_drop_counts_gross_loot()
    {
        var rates = new Rates(Bare with { Costs = D(("hide", 25)) });
        var run = Drops(rates, Start(("hide", 100)), 40);
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 6);
        Assert.Equal(90, run.End.Bank["hide"].Value, 6);
    }

    [Fact]
    public void A_drop_plan_does_not_count_a_source_that_cannot_pay_for_the_first_fight()
    {
        var noSeed = Bare with { Costs = D(("hide", 1)) };
        var other = Bare with { EnemyId = "wolf", Gives = D(("hide", 10)) };
        var run = MakeGloves(new Rates(noSeed, other), Start(), new LoopOptions { CombatSuppliers = true });
        Assert.True(run.Reached);
        Assert.Equal("wolf", run.Stretches.First().EnemyId);
        Assert.Equal(3, run.Hours, 6);
    }

    [Fact]
    public void A_skilling_watch_does_not_split_or_remove_a_combat_suppliers_loot()
    {
        var tree = ForkLoop.Run(Start(), new PlanRatesWorld(new Rates(Bare)), NoOdds.Instance, "craft",
            new WorldGoal.Xp(Craft, 100), new RunnablePolicy(), new LoopOptions { CombatSuppliers = true },
            new ForkOptions { Watch = ImmutableHashSet.Create("hide") });
        Assert.Equal(0, tree.Forks);
        Assert.Equal(1, tree.ReachedChance, 6);
        Assert.Equal(2, tree.HoursAt(0.5), 6);
    }

    private static WorldRun MakeGloves(Rates rates, WorldSnapshot w, LoopOptions options) =>
        EventLoop.Run(w, new PlanRatesWorld(rates), "craft", new WorldGoal.Xp(Craft, 100), new RunnablePolicy(), options);

    [Fact]
    public void Skilling_fights_for_missing_hides_and_keeps_all_the_fights_side_effects()
    {
        var rates = new Rates(Cow with { GoldPerHour = 245 });
        var w = Start(("rune", 100), ("pie", 10), ("potion", 5));
        var opts = new LoopOptions { Suppliers = ["craft"] };
        Assert.False(MakeGloves(rates, w, opts).Reached);
        Assert.Empty(rates.Asked);
        var run = MakeGloves(rates, w, opts with { CombatSuppliers = true });
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 6);
        Assert.Equal(10, run.End.Bank["gloves"].Value, 6);
        Assert.Equal(245, run.End.Currencies[UnitCosts.Gold].Value, 7);
        Assert.DoesNotContain(UnitCosts.Gold, run.End.Bank.Keys);
        Assert.Equal(0, run.End.Bank["hide"].Value, 6);
        Assert.Equal(10, run.End.Bank["bones"].Value, 6);
        Assert.Equal(70, run.End.Bank["rune"].Value, 6);
        Assert.Equal(5, run.End.Bank["pie"].Value, 6);
        Assert.Equal(4, run.End.Bank["potion"].Value, 6);
        Assert.Equal(900, run.End.Xp[Magic].Value, 6);
        Assert.Equal(300, run.End.Xp[Hp].Value, 6);
        Assert.Equal(100, run.End.Xp[Craft].Value, 6);
        Assert.Equal([Key, "craft"], run.Merged().Select(s => s.Skill));
        Assert.Contains(run.Events, e => e.Event is StockReached { Item: "hide" });
    }

    [Fact]
    public void Cooking_can_supply_a_fight_which_in_turn_supplies_crafting()
    {
        var run = MakeGloves(new Rates(Cow), Start(("rune", 100), ("potion", 5)),
            new LoopOptions { Suppliers = ["cook"], CombatSuppliers = true });
        Assert.True(run.Reached);
        Assert.Equal(2.25, run.Hours, 6);
        Assert.Equal(["pie", "enemy:cow", "gloves"], run.Merged().Select(s => s.RowId));
        Assert.Equal(0, run.End.Bank["pie"].Value, 6);
    }

    [Fact]
    public void Fights_supply_the_missing_part_of_a_whole_recipe_even_with_a_fraction_in_the_bank()
    {
        var rates = new Rates(Bare with { Gives = D(("bones", 20)) });
        rates.Conversions.Add(new PlanRecipe("trade", PlanRecipe.Shop, "Trade bones", D(("hide", 1)),
            D(("bones", 2)), D(), true, null, null, D()));
        var run = MakeGloves(rates, Start(("bones", 1.5)), new LoopOptions { CombatSuppliers = true });
        Assert.True(run.Reached);
        Assert.Equal(1 + 38.5 / 20, run.Hours, 6);
        Assert.Equal(40, run.Stretches.First().StockTarget);
        Assert.Equal(0, run.End.Bank["bones"].Value, 6);
        Assert.Contains(run.Events, e => e.Event is Converted { Id: "trade", Uses: 20 });
    }

    [Fact]
    public void A_nested_conversion_supplies_the_parent_recipe_before_the_consumer_runs()
    {
        var rates = new Rates();
        rates.Conversions.Add(new PlanRecipe("trade", PlanRecipe.Shop, "Trade bones", D(("hide", 1)),
            D(("bones", 2)), D(), true, null, null, D()));
        rates.Conversions.Add(new PlanRecipe("open", PlanRecipe.Open, "Open crate", D(("bones", 40)),
            D(("crate", 1)), D(), true, null, null, D()));
        var run = MakeGloves(rates, Start(("crate", 1)), new LoopOptions { Suppliers = ["craft"] });
        Assert.True(run.Reached);
        Assert.Equal(1, run.Hours, 6);
        Assert.Equal(["open", "trade"], run.Events.Select(e => e.Event).OfType<Converted>().Select(c => c.Id));
    }

    [Fact]
    public void When_away_a_supply_fight_keeps_eating_across_hitpoints_levels_until_the_return()
    {
        var run = MakeGloves(new Rates(Cow), Start(("rune", 120), ("pie", 20), ("potion", 4)),
            new LoopOptions { CombatSuppliers = true, Away = [new AwayPeriod(0, 2)] });
        Assert.True(run.Reached);
        Assert.Equal(3, run.Hours, 6);
        Assert.Equal(20, run.End.Bank["hide"].Value, 6);
        Assert.Equal(10, run.End.Bank["pie"].Value, 6);
        Assert.Equal(60, run.End.Bank["rune"].Value, 6);
        Assert.Equal(600, run.End.Xp[Hp].Value, 6);
        Assert.Equal(1800, run.End.Xp[Magic].Value, 6);
        Assert.Contains(run.Events, e => e.Deferred && e.Event is StockReached { Item: "hide" });
    }

    [Fact]
    public void A_supply_fight_cannot_source_its_own_food_or_runes_from_more_fights()
    {
        var food = Bare with { EnemyId = "fish", Gives = D(("pie", 200), ("rune", 1000)) };
        var rates = new Rates(Cow, food);
        var opts = new LoopOptions { Suppliers = ["craft"], CombatSuppliers = true };
        Assert.False(MakeGloves(rates, Start(("potion", 1), ("rune", 100)), opts).Reached);
        Assert.False(MakeGloves(rates, Start(("potion", 1), ("pie", 100)), opts).Reached);
        Assert.DoesNotContain("rune", rates.Asked);
        Assert.DoesNotContain("pie", rates.Asked);
    }

    [Fact]
    public void A_slower_skill_can_beat_combat_after_missing_supplies_are_priced()
    {
        var rates = new Rates(Bare with { Costs = D(("rune", 30)) });
        var opts = new LoopOptions { Suppliers = ["hunt", "runecraft"], CombatSuppliers = true };
        var empty = MakeGloves(rates, Start(), opts);
        Assert.True(empty.Reached);
        Assert.Equal("hunt", empty.Stretches.First().RowId);
        var ready = MakeGloves(rates, Start(("rune", 100)), opts);
        Assert.True(ready.Reached);
        Assert.Equal("enemy:cow", ready.Stretches.First().RowId);
    }

    private static Observation Gathering(double hours, int hides, bool crafting = false, double offline = 0)
    {
        const string combat = "MelvorBase:Combat";
        var w = Start(("hide", hides)) with
        {
            Time = Start().Time.AddHours(hours),
            Statistics = WorldSnapshot.Empty<double>().Add(combat + "ItemGained|hide", hides)
                .Add(combat + "OfflineTimeSpent", offline * 3.6e6),
        };
        return crafting ? new Observation(w, Craft, "gloves") : new Observation(w, combat, "enemy:cow")
            { Combat = new CombatActivity("T:Field", "cow", null, false) };
    }

    private static PlanTracker FollowCrafting(double away = 0)
    {
        var rates = new PlanRatesWorld(new Rates(Bare));
        var fight = Assert.Single(rates.Rows(Start(), Key));
        var t = new PlanTracker(rates, new AnyUpgrades(), "craft", new WorldGoal.Xp(Craft, 100), new RunnablePolicy(),
            new TrackerOptions
            {
                Fight = (_, _) => new ObservedFight(fight, null, 0, 0),
                Search = new SearchOptions { Loop = new LoopOptions { CombatSuppliers = true, Away = away > 0 ? [new AwayPeriod(0, away)] : [] } },
            });
        Assert.Equal("Cow (Combat)", t.Adopt(Gathering(0, 0), []).Next);
        return t;
    }

    [Fact]
    public void The_supply_fight_follows_actual_stock_even_if_drops_lag_the_estimate()
    {
        var t = FollowCrafting();
        var first = t.Observe(Gathering(0.5, 6));
        Assert.Equal("Cow (Combat)", first.Next);
        Assert.Equal(1.7, first.PlanHours, 6);
        Assert.False(first.Has(InterruptKind.Deviation), string.Join(", ", first.Interrupts));
        var late = t.Observe(Gathering(1.4, 18));
        Assert.Equal("Cow (Combat)", late.Next);
        Assert.Equal(1.1, late.PlanHours, 6);
        Assert.False(late.Has(InterruptKind.Deviation), string.Join(", ", late.Interrupts));
        var enough = t.Observe(Gathering(1.5, 21));
        Assert.Equal("Gloves", enough.Next);
        Assert.Equal(1, enough.PlanHours, 6);
        Assert.Equal(0, t.Searches);
    }

    [Fact]
    public void Switching_from_the_fight_to_crafting_early_is_allowed_if_the_drops_arrived()
    {
        var t = FollowCrafting();
        var early = t.Observe(Gathering(0.5, 20, crafting: true));
        Assert.False(early.Has(InterruptKind.Deviation), string.Join(", ", early.Interrupts));
        Assert.True(early.Has(InterruptKind.Milestone));
        Assert.Equal("Gloves", early.Next);
        Assert.Equal(0, t.Searches);
    }

    [Fact]
    public void A_partial_offline_save_holds_the_supplier_even_after_the_stock_arrives()
    {
        var t = FollowCrafting(2);
        var away = t.Observe(Gathering(1.5, 30));
        Assert.Equal("Cow (Combat)", away.Next);
        Assert.Equal(1.5, away.PlanHours, 6);
        var back = t.Observe(Gathering(1.7, 34, offline: 0.2));
        Assert.Equal("Gloves", back.Next);
        Assert.Equal(1, back.PlanHours, 6);
    }

    [Theory]
    [InlineData(2.25, 2, 200, 3, 0.25)]
    [InlineData(7.8, 8, 800, 2, 3.8)]
    public void Switch_food_when_the_last_stack_cannot_pay_for_one_more_whole_kill(
        double pies, int fish, int hpPerHour, int kills, double left)
    {
        var fight = Bare with { FoodHp = new PlanFoodNeed(hpPerHour, "pie", 20) };
        var run = Drops(new Rates(fight), Start(("pie", pies), ("fish", fish)), 2 * kills,
            new LoopOptions { WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal(kills, run.Stretches.Sum(s => s.Actions), 8);
        Assert.Equal(kills / 10d, run.Hours, 8);
        Assert.Equal(left, run.End.Stock("pie"), 8);
        Assert.Equal(0, run.End.Stock("fish"), 8);
    }

    [Fact]
    public void Cook_a_different_food_when_no_bank_stack_lasts_a_whole_kill()
    {
        // The largest stack holds 70 HP. A kill needs 80 HP. Only pies can be made.
        var fight = Bare with { FoodHp = new PlanFoodNeed(800, "fish", 10) };
        var run = Drops(new Rates(fight), Start(("fish", 7), ("pie", 1)), 4,
            new LoopOptions { Suppliers = ["cook"], WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal(["pie", "enemy:cow"], run.Merged().Select(s => s.RowId));
        Assert.Equal(7, run.Stretches.First().Actions, 8);
        Assert.Equal(0, run.End.Stock("pie"), 8);
        Assert.Equal(7, run.End.Stock("fish"), 8);
    }

    [Fact]
    public void Loot_rows_keep_the_same_enemy_separate_by_setup_when_the_bank_changes()
    {
        var current = Bare with { KillsPerHour = 5, Gives = D(("hide", 10)) };
        var geared = Bare with
        {
            Loadout = "wand", Costs = D(("rune", 30)),
            Stocked = Bare with { Loadout = "bow", KillsPerHour = 8, Gives = D(("hide", 16)), Costs = D(("arrow", 8)) },
        };
        var rates = new Rates(current, geared);
        var rows = new PlanRatesWorld(rates).Rows(Start(), Key);
        Assert.Equal([null, "wand", "bow"], rows.Select(x => x.Variant));
        Assert.All(rows, x => Assert.Equal(x.Variant, x.FightLoadout));
        Assert.Single(rows.Select(r => r.RowId).Distinct());

        void Check(WorldSnapshot w, string? gear, double hours, string? used = null, double quantity = 0)
        {
            var run = Drops(rates, w, 20);
            Assert.True(run.Reached);
            var step = Assert.Single(run.Merged());
            Assert.Equal(gear, step.Variant);
            Assert.Equal(gear, step.FightLoadout);
            Assert.Equal(hours, run.Hours, 8);
            Assert.Equal(20, step.Gives["hide"], 8);
            if (used is null) Assert.Empty(step.Costs);
            else Assert.Equal(quantity, step.Costs[used], 8);
        }
        Check(Start(), null, 2);
        Check(Start(("arrow", 30)), "bow", 1.25, "arrow", 10);
        Check(Start(("arrow", 30), ("rune", 90)), "wand", 1, "rune", 30);
    }
}
