// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string WildChicken = "MelvorBase:WildChicken", SnareChoice = "trap:MelvorBase:Snare",
        BasicSnare = "MelvorBase:BasicSnare", BetterSnare = "MelvorBase:ReinforcedSnare", SeedBait = "MelvorBase:SeedBait";

    [GameDataFact]
    public void Hunting_options_use_each_animals_real_setup_in_the_rates_and_simulator()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        // Keep the journal bonuses constant in the tick run.
        world = world with { Journal = world.Journal.SetItem(WildChicken, new(true, new Flow(MoreProgressReader.JournalXpFor(25)))) };
        const int seed = 63, hours = 300;
        var odds = new SimOdds(TestEnv.Data, hours, runs: 1, seed: seed);
        PlanRow? first = null;
        foreach (bool trapless in new[] { false, true })
        {
            var options = new Dictionary<string, string> { [SnareChoice] = BetterSnare, ["bait"] = "on" };
            if (trapless) options["trapless"] = "on";
            var rates = new WorldPlanRates(planner, new PlanRequestDto([])) { Hunting = options };
            var actual = rates.Rows(world, "hunting");
            var baseline = planner.RatesFor(world, new PlanRequestDto([]), fundFood: true)
                .Rows("hunting", world.Xp.ToDictionary(k => k.Key, k => k.Value.Value), options);
            Assert.Equal(baseline.Count, actual.Count);
            foreach (var (before, after) in baseline.Zip(actual))
            {
                Assert.Equal(before.RowId, after.RowId);
                Assert.Equal(before.XpPerHour, after.XpPerHour);
                Assert.Equal(before.ActionsPerHour, after.ActionsPerHour);
                Assert.Equal(before.Costs, after.Costs);
                Assert.Equal(before.Gives, after.Gives);
                Assert.Equal(after.Hunt!.Bait, after.Guild!.Bait);
            }

            var row = Assert.Single(actual, r => r.RowId == WildChicken);
            Assert.Equal(trapless, row.Hunt!.Trapless);
            Assert.Equal(trapless ? null : BetterSnare, row.Hunt.Trap);
            Assert.Equal(SeedBait, row.Hunt.Bait);
            Assert.Equal(!trapless, row.Costs.ContainsKey(BetterSnare));
            Assert.True(row.Costs[SeedBait] >= row.ActionsPerHour);
            var expected = WorldSims.Build(TestEnv.Data, world, "hunting",
                new SimLoadout(WildChicken, Trap: BetterSnare, Trapless: trapless, Bait: true, Unlimited: true),
                new SimStop(StopKind.Hours, hours), seed)!;
            Assert.Equal(row.XpPerHour, expected.ExpectedXp);
            var run = expected.Sim.Run();
            Assert.InRange(run.Counters["Catches"] / run.Hours / row.ActionsPerHour, 0.97, 1.03);
            foreach (var (id, cost) in row.Costs)
                Assert.InRange(run.Spent[id] / run.Hours / cost, 0.96, 1.04);

            // Two setups can have matching totals. The odds cache must also
            // distinguish which trap, bait and trapless choice was simulated.
            first ??= row;
            var input = row with { XpPerHour = first.XpPerHour, ActionsPerHour = first.ActionsPerHour };
            var measured = odds.Odds(world, "hunting", input);
            Assert.Same(measured, odds.Odds(world, "hunting", input));
            // Ordinary products arrive in stacks without firing a rare event.
            const string raw = "MelvorBase:RawChicken";
            Assert.DoesNotContain(raw, run.Occurrences);
            Assert.Equal(run.Gained[raw] / run.Counters["Catches"], measured.MeanQuantity[raw], 8);
            Assert.Contains("MelvorBase:SmallSurveyFindings", measured.MeanQuantity);
            foreach (var (id, n) in run.Occurrences.Where(p => p.Value > 0 && run.Gained.ContainsKey(p.Key)))
                Assert.Equal(run.Gained[id] / n, measured.MeanQuantity[id], 8);
        }
        Assert.Equal(2, odds.Measured);
        odds.Odds(world with { Journal = world.Journal.Remove(WildChicken) }, "hunting", first!);
        Assert.Equal(3, odds.Measured);
    }

    [GameDataFact]
    public void Hunting_choices_do_not_override_the_observed_trap_or_survive_loss_of_the_last_bait_in_replay()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99, new() { [BasicSnare] = 50, [BetterSnare] = 50, [SeedBait] = 4 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var plan = new WorldPlanRates(planner, new PlanRequestDto([]))
            { Hunting = new Dictionary<string, string> { ["trapless"] = "on", ["bait"] = "on" } };
        PlanRow Chicken(IWorldRates rates, WorldSnapshot w) => rates.Rows(w, "hunting").Single(r => r.RowId == WildChicken);
        Assert.True(Chicken(plan, world).Hunt!.Trapless);
        Assert.Equal(BetterSnare, Chicken(plan.SavedRates, world).Hunt!.Trap);
        Assert.Null(Chicken(plan.SavedRates, world).Hunt!.Bait);

        var save = SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticHunt(true, false, true, true)));
        var hunt = Assert.IsType<HuntingActivity>(Observation.Of(save, world, plan, ["hunting"]).Hunt);
        var observed = plan.ForObservation(Hunting.Entity, hunt);
        var row = Chicken(observed, world);
        Assert.Equal(BasicSnare, row.Hunt!.Trap);
        Assert.Equal(SeedBait, row.Hunt.Bait);
        var to = world with { Time = world.Time.AddHours(8 / row.Costs[SeedBait]) };
        var check = ProgressCheck.Of(world, to, plan, "hunting", WildChicken, null, hunt: hunt)!;
        Assert.Empty(check.Stops);
        Assert.Equal(4, check.Run.Stretches.Sum(s => s.Costs.GetValueOrDefault(SeedBait)), 7);
        Assert.Contains(BasicSnare, check.Run.Stretches[^1].Costs);
        Assert.DoesNotContain(SeedBait, check.Run.Stretches[^1].Costs);
        Assert.True(Chicken(plan, to).Hunt!.Trapless);
    }

    [GameDataFact]
    public void Each_goal_keeps_its_Hunting_setup_when_following_a_list()
    {
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [BasicSnare] = 100, [SeedBait] = 100 }));
        var (w, _) = Setup(out _, source: watch);
        var selected = new Dictionary<string, string> { ["trapless"] = "on", ["bait"] = "on" };
        var activity = Work("hunting", WildChicken, 12);
        var job = w.Start(new("sequence", Sequence:
        [
            Note("First hunt"),
            activity with { Hunting = selected },
            activity with { Hunting = new Dictionary<string, string> { [SnareChoice] = BasicSnare } },
        ]));
        selected.Clear();
        var result = Wait(w, job);
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        var one = Assert.Single(result.Stretches, s => s.GoalNumber == 2 && s.RowId == WildChicken);
        var two = Assert.Single(result.Stretches, s => s.GoalNumber == 3 && s.RowId == WildChicken);
        Assert.Contains("Trapless · Seed Bait", one.Name);
        Assert.Contains("Basic Snare", two.Name);
        Assert.Equal(SeedBait, Assert.Single(one.Production!.Supplies).Item.Id);
        Assert.Equal(BasicSnare, Assert.Single(two.Production!.Supplies).Item.Id);
        Assert.Equal(12, one.Production.Actions);
        Assert.Equal(12, two.Production.Actions);
        var report = w.CompleteNote(w.Track().NoteId!.Value);
        Assert.Equal(2, report.Sequence!.Position);
        Assert.Contains("Trapless · Seed Bait", report.Next);
    }

    [GameDataFact]
    public void Invalid_Hunting_choices_do_not_replace_the_plan_being_followed()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var job = Wait(w, w.Start(new("sequence", Sequence: [Note("Keep this plan")])));
        Assert.True(job.Tracking);
        var before = w.Track();
        foreach (var (key, value) in new[] { (SnareChoice, SeedBait), ("trap:bad", BetterSnare), ("trapless", "off"), ("compareTraps", "off"), ("stockForLuck", "off"), ("unknown", "on") })
        {
            var bad = new Dictionary<string, string> { [key] = value };
            Assert.Throws<InvalidOperationException>(() => w.Start(new("goal", "hunting", 99, Hunting: bad)));
            Assert.Throws<InvalidOperationException>(() => w.Start(new("sequence", Sequence: [Level("hunting", 99) with { Hunting = bad }])));
        }
        var good = new Dictionary<string, string> { [SnareChoice] = BetterSnare };
        Assert.Throws<InvalidOperationException>(() => w.Start(new("sequence", Sequence: [Note("No hunting") with { Hunting = good }])));
        Assert.Throws<InvalidOperationException>(() => w.Start(new("sequence", Sequence: [Level("hunting", 99)], Hunting: good)));
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void Hunting_as_a_supply_can_be_shared_only_when_the_orders_agree()
    {
        const string raw = "MelvorBase:RawChicken";
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [BasicSnare] = 100, [SeedBait] = 100 }));
        var (w, _) = Setup(out _, source: watch);
        var bait = new Dictionary<string, string> { ["trapless"] = "on", ["bait"] = "on" };
        var snare = new Dictionary<string, string> { [SnareChoice] = BasicSnare };
        var cook = Work("cooking", "MelvorBase:Chicken", 50);
        WorldPlanResultDto Run(Dictionary<string, string> other) => Wait(w, w.Start(new("sequence",
            Sequence: [cook with { Hunting = bait }, cook with { Hunting = other }], MergeShared: true,
            Sources: new Dictionary<string, string> { [raw] = "row:hunting/" + WildChicken })));

        var split = Run(snare);
        Assert.True(split.Reached, split.OutOfReach);
        Assert.False(split.Merge!.Applied);
        Assert.Contains("different Hunting setups", split.Merge.Reason);
        Assert.Contains(split.Stretches, s => s.GoalNumber == 1 && s.RowId == WildChicken && s.Name!.Contains("Trapless · Seed Bait"));
        Assert.Contains(split.Stretches, s => s.GoalNumber == 2 && s.RowId == WildChicken && s.Name!.Contains("Basic Snare"));
        var together = Run(new() { ["bait"] = "on", ["trapless"] = "on" });
        Assert.True(together.Reached, together.OutOfReach);
        Assert.True(together.Merge!.Applied, together.Merge.Reason);
        Assert.Equal(new[] { 1, 2 }, Assert.Single(together.Parts!, p => p.Production?.Item == raw).SharedFor);
        var hunt = Assert.Single(together.Stretches, s => s.RowId == WildChicken);
        Assert.Contains("Trapless · Seed Bait", hunt.Name);
        Assert.Equal(SeedBait, Assert.Single(hunt.Production!.Supplies).Item.Id);
    }

    [GameDataFact]
    public void Protected_traps_require_a_source_and_the_default_tracks_the_best_usable_one()
    {
        const string dragon = "MelvorBase:DragonruneSnare";
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [BasicSnare] = 100, [dragon] = 100 },
            new HashSet<string> { dragon }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "hunting", Rows: [WildChicken], Count: 12, ProtectLocked: true,
            Hunting: new Dictionary<string, string> { [SnareChoice] = dragon });
        var normal = Wait(w, w.Start(req with { Hunting = null }));
        Assert.True(normal.Reached, normal.OutOfReach);
        Assert.Equal(BasicSnare, Assert.Single(Assert.Single(normal.Stretches, s => s.RowId == WildChicken).Production!.Supplies).Item.Id);
        var missing = Wait(w, w.Start(req));
        Assert.False(missing.Reached);
        Assert.Contains("Dragonrune Snare", missing.OutOfReach);
        var outside = Wait(w, w.Start(req with { Sources = new Dictionary<string, string> { [dragon] = Planner.BuySource } }));
        Assert.True(outside.Reached, outside.OutOfReach);
        var need = Assert.Single(outside.Shopping!);
        Assert.Equal(dragon, need.Item.Id);
        var cost = Assert.Single(Assert.Single(outside.Stretches, s => s.RowId == WildChicken).Production!.Supplies);
        Assert.Equal(Math.Ceiling(cost.Quantity), need.Quantity);
        var spend = Wait(w, w.Start(req with { ProtectLocked = false }));
        Assert.True(spend.Reached, spend.OutOfReach);
        Assert.Empty(spend.Shopping ?? []);
        Assert.Equal(dragon, Assert.Single(Assert.Single(spend.Stretches, s => s.RowId == WildChicken).Production!.Supplies).Item.Id);
    }

    [GameDataFact]
    public void Following_updates_automatic_Hunting_traps_on_a_new_save_even_without_level_or_gear_changes()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99, new() { [BasicSnare] = 50 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var withBetter = world with { Bank = world.Bank.Add(BetterSnare, new Flow(12)) };
        foreach (var choice in new Dictionary<string, string>?[] { null, new() { ["bait"] = "on" }, new() { [SnareChoice] = BasicSnare } })
        {
            var rates = new WorldPlanRates(planner, new PlanRequestDto([])) { Hunting = choice };
            PlanRow On(WorldSnapshot w)
            {
                rates.OnSave(w);
                return rates.Rows(w, "hunting").Single(r => r.RowId == WildChicken);
            }
            var first = On(world);
            Assert.Equal(BasicSnare, first.Hunt!.Trap);
            Assert.Same(first, On(world with { Bank = world.Bank.SetItem(BasicSnare, new Flow(2)) }));
            Assert.Equal(choice?.ContainsKey(SnareChoice) == true ? BasicSnare : BetterSnare, On(withBetter).Hunt!.Trap);
            Assert.Equal(BasicSnare, On(world).Hunt!.Trap);
        }
    }

    [GameDataFact]
    public void Hunting_without_consumables_simulates_the_same_toolbelt_as_the_chosen_row()
    {
        const string slot = "MelvorBase:HuntingPotion", potion = "MelvorBase:SuperHuntingPotionP2A", raw = "MelvorBase:RawChicken";
        using var watch = SyntheticPlanner(out var planner, ListSave(99));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var equipped = world.WithToolbelt(Hunting.Entity, new Dictionary<string, string?> { [slot] = potion });
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]))
            { Hunting = new Dictionary<string, string> { [SnareChoice] = BasicSnare, ["bait"] = "on" } };
        var rows = rates.Rows(equipped, "hunting").Where(r => r.RowId == WildChicken).ToList();
        var with = Assert.Single(rows, r => r.Variant is null);
        var bare = Assert.Single(rows, r => r.Variant == PlanRow.NoPotion);
        Assert.Contains(potion, with.Costs);
        Assert.DoesNotContain(potion, bare.Costs);
        var odds = new SimOdds(TestEnv.Data, hours: 30, runs: 1, seed: 33);
        double boosted = odds.Odds(equipped, "hunting", with).Quantity(raw);
        double unboosted = odds.Odds(equipped, "hunting", bare).Quantity(raw);
        Assert.True(boosted > unboosted);
        var empty = Assert.Single(rates.Rows(world, "hunting"), r => r.RowId == WildChicken);
        Assert.Equal(odds.Odds(world, "hunting", empty).Quantity(raw), unboosted, 9);
    }

    [GameDataFact]
    public void Trapless_Hunting_falls_back_to_the_selected_trap_until_both_requirements_are_met()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]))
            { Hunting = new Dictionary<string, string> { ["trapless"] = "on", [SnareChoice] = BetterSnare } };
        HuntingMethod Choice(int hunting, int strength)
        {
            var xp = world.Xp.SetItem(Hunting.Entity, new Flow(ExperienceTable.XpForLevel(hunting)))
                .SetItem("MelvorBase:Strength", new Flow(ExperienceTable.XpForLevel(strength)));
            return Assert.Single(rates.Rows(world with { Xp = xp }, "hunting"), r => r.RowId == WildChicken).Hunt!;
        }
        Assert.Equal(BetterSnare, Choice(39, 30).Trap);
        Assert.Equal(BetterSnare, Choice(40, 29).Trap);
        Assert.True(Choice(40, 30).Trapless);
    }

    [GameDataFact]
    public void Automatic_traps_follow_projected_stock_in_both_orders_without_a_new_save()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99, new() { [BasicSnare] = 50 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        WorldSnapshot Traps(double number) => world with { Bank = world.Bank.SetItem(BetterSnare, new Flow(number)) };
        foreach (bool emptyFirst in new[] { true, false })
        {
            var rates = new WorldPlanRates(planner, new PlanRequestDto([]));
            var empty = Traps(0.99);
            var held = Traps(1);
            // Another skill can be the first to populate the shared context.
            rates.Rows(emptyFirst ? empty : held, "mining");
            PlanRow On(WorldSnapshot w) => rates.Rows(w, "hunting").Single(r => r.RowId == WildChicken);
            var first = On(emptyFirst ? empty : held);
            var second = On(emptyFirst ? held : empty);
            Assert.Equal(emptyFirst ? BasicSnare : BetterSnare, first.Hunt!.Trap);
            Assert.Equal(emptyFirst ? BetterSnare : BasicSnare, second.Hunt!.Trap);
            Assert.Same(first, On(emptyFirst ? Traps(0) : Traps(500)));
            Assert.NotEqual(rates.SupplyKey(empty), rates.SupplyKey(held));
            Assert.Equal(rates.SupplyKey(held), rates.SupplyKey(Traps(3)));
            var locked = held.ReserveStock(false, new Dictionary<string, long> { [BetterSnare] = 1 });
            Assert.Equal(BasicSnare, On(locked).Hunt!.Trap);
            var choice = new WorldPlanRates(planner, new PlanRequestDto([]))
            {
                Hunting = new Dictionary<string, string> { [SnareChoice] = BasicSnare },
            };
            Assert.Equal(BasicSnare, choice.Rows(held, "hunting").Single(r => r.RowId == WildChicken).Hunt!.Trap);
            Assert.Same(choice.Rows(empty, "hunting"), choice.Rows(held, "hunting"));
        }
    }

    [GameDataFact]
    public void Comparing_Hunting_traps_prices_each_family_once_and_leaves_observed_hunts_alone()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99, new() { [BasicSnare] = 50 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var selected = new Dictionary<string, string> { ["compareTraps"] = "on", ["bait"] = "on" };
        var compare = new WorldPlanRates(planner, new PlanRequestDto([])) { Hunting = selected };
        var rows = compare.Rows(world, "hunting");
        Assert.Same(rows, compare.Rows(world with { Bank = world.Bank.Add(BetterSnare, new Flow(20)) }, "hunting"));
        Assert.Equal(rows.Count, rows.DistinctBy(r => (r.RowId, r.Variant)).Count());
        var chickens = rows.Where(r => r.RowId == WildChicken).ToList();
        var snares = Hunting.TrapsOfType(TestEnv.Data, SnareChoice[5..]);
        Assert.Equal(snares.Select(t => t.Id), chickens.Select(r => r.Hunt!.Trap));
        foreach (var row in chickens)
        {
            string trap = row.Hunt!.Trap!;
            Assert.Equal(SeedBait, row.Hunt.Bait);
            Assert.Equal(SeedBait, row.Guild!.Bait);
            Assert.True(row.InputBill(trap, 1 / row.ActionsPerHour) >= 1);
            var fixedTrap = new WorldPlanRates(planner, new PlanRequestDto([]))
                { Hunting = new Dictionary<string, string> { [SnareChoice] = trap, ["bait"] = "on" } };
            var expected = Assert.Single(fixedTrap.Rows(world, "hunting"), r => r.RowId == WildChicken);
            Assert.Equal(expected.XpPerHour, row.XpPerHour);
            Assert.Equal(expected.ActionsPerHour, row.ActionsPerHour);
            Assert.Equal(expected.Costs, row.Costs);
            Assert.Equal(expected.Gives, row.Gives);
        }
        PlanRow Chicken(string key, string value)
        {
            var rates = new WorldPlanRates(planner, new PlanRequestDto([]))
                { Hunting = new Dictionary<string, string>(selected) { [key] = value } };
            return Assert.Single(rates.Rows(world, "hunting"), r => r.RowId == WildChicken);
        }
        Assert.Equal(BetterSnare, Chicken(SnareChoice, BetterSnare).Hunt!.Trap);
        Assert.True(Chicken("trapless", "on").Hunt!.Trapless);
        var save = SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticHunt(true, false, false, true)));
        var hunt = Assert.IsType<HuntingActivity>(Observation.Of(save, world, compare, ["hunting"]).Hunt);
        var observed = compare.ForObservation(Hunting.Entity, hunt);
        var actual = Assert.Single(observed.Rows(world, "hunting"), r => r.RowId == WildChicken);
        Assert.Equal(BasicSnare, actual.Hunt!.Trap);
        Assert.Null(actual.Hunt.Bait);
    }

    [GameDataFact]
    public void Comparing_Hunting_traps_respects_reserves_source_choices_and_exclusions()
    {
        const string dragon = "MelvorBase:DragonruneSnare";
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [BasicSnare] = 100, [dragon] = 100 },
            new HashSet<string> { dragon }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "hunting", Rows: [WildChicken], Count: 12, ProtectLocked: true,
            Hunting: new Dictionary<string, string> { ["compareTraps"] = "on" });
        WorldPlanResultDto Run(WorldPlanRequestDto request, string trap)
        {
            var result = Wait(w, w.Start(request));
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            var hunt = Assert.Single(result.Stretches, s => s.RowId == WildChicken);
            Assert.Equal(12, hunt.Production!.Actions);
            Assert.Equal(trap, Assert.Single(hunt.Production.Supplies).Item.Id);
            if (result.Shopping is { Count: > 0 })
                Assert.Contains(Assert.Single(result.Shopping).Item.Name, w.Track().Next);
            else Assert.Contains(hunt.Name!, w.Track().Next);
            return result;
        }
        var keep = Run(req, BasicSnare);
        Assert.Empty(keep.Shopping ?? []);
        var use = Run(req with { ProtectLocked = false }, dragon);
        Assert.True(use.BestHours < keep.BestHours);
        var buy = Run(req with { Sources = new Dictionary<string, string> { [dragon] = Planner.BuySource } }, dragon);
        Assert.Equal(use.BestHours, buy.BestHours);
        Assert.Equal(dragon, Assert.Single(buy.Shopping!).Item.Id);
        Assert.Equal(keep.BestHours, Run(req with { ProtectLocked = false, Blacklist = [dragon] }, BasicSnare).BestHours);
    }

    [GameDataFact]
    public void Comparing_Hunting_traps_keeps_a_ready_snare_for_one_catch_and_crafts_for_a_longer_order()
    {
        const string dragon = "MelvorBase:DragonruneSnare";
        using var watch = SyntheticPlanner(out _, ListSave(99, new()
        {
            [BasicSnare] = 1000, ["MelvorBase:Stick"] = 1000,
            ["MelvorBase:FortifiedString"] = 1000, ["MelvorBase:DragonruneBar"] = 1000,
        }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "hunting", Rows: [WildChicken], Count: 100,
            Hunting: new Dictionary<string, string> { ["compareTraps"] = "on" });
        var shortRun = Wait(w, w.Start(req with { Count = 1 }));
        Assert.Contains("Basic Snare", Assert.Single(shortRun.Stretches).Name);
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(2, result.Stretches.Count);
        var craft = result.Stretches[0];
        var hunt = result.Stretches[1];
        Assert.Equal(dragon, craft.RowId);
        Assert.Equal(WildChicken, hunt.RowId);
        Assert.Contains("Dragonrune Snare", w.Track().Next);
        var need = Assert.Single(hunt.Production!.Supplies);
        Assert.Equal(dragon, need.Item.Id);
        Assert.Equal(Math.Ceiling(need.Quantity), craft.Production!.Actions);
        Assert.Equal(2 * craft.Production.Actions, Assert.Single(craft.Production.Supplies, s => s.Item.Id == "MelvorBase:Stick").Quantity);
        var basic = Wait(w, w.Start(req with { Hunting = null }));
        var fixedTrap = Wait(w, w.Start(req with { Hunting = new Dictionary<string, string> { [SnareChoice] = dragon } }));
        Assert.Equal(fixedTrap.BestHours, result.BestHours);
        Assert.True(result.BestHours < basic.BestHours);
    }

    [GameDataFact]
    public void Following_reprices_trap_alternatives_as_unreserved_stock_changes()
    {
        const string dragon = "MelvorBase:DragonruneSnare";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int available)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            File.WriteAllBytes(path, ListSave(99, new() { [BasicSnare] = 100, [dragon] = 100 + available },
                new HashSet<string> { dragon }, character, time));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 0);
            var (w, _) = Setup(out _, source: watch);
            var selected = new Dictionary<string, string> { ["compareTraps"] = "on" };
            var job = w.Start(new("actions", "hunting", Rows: [WildChicken], Count: 12, Hunting: selected, ProtectLocked: true));
            selected.Clear();
            var plan = Wait(w, job);
            Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
            Assert.Contains("Basic Snare", w.Track().Next);
            WorldTrackDto After(int minute, int available)
            {
                Load(minute, available);
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == minute, TimeSpan.FromSeconds(15)));
                var track = w.Track();
                Assert.Equal(100, track.ReservedBank![dragon]);
                return track;
            }
            var stocked = After(1, 25);
            Assert.Contains("Dragonrune Snare", stocked.Next);
            Assert.True(stocked.PlanHours < plan.BestHours);
            var used = After(2, 0);
            Assert.Contains("Basic Snare", used.Next);
            Assert.Equal(plan.BestHours, used.PlanHours);
        }
        finally { File.Delete(path); }
    }
}
