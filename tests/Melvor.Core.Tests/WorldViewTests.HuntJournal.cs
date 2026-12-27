// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Hunt_journal_changes_only_the_affected_animal_and_invalidates_shared_supply_rates()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99, new() { [BasicSnare] = 100 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]))
            { Hunting = new Dictionary<string, string> { ["compareTraps"] = "on" } };
        WorldSnapshot Set(double xp, bool discovered = true) => world with
        {
            Journal = world.Journal.SetItem(WildChicken, new(discovered, new Flow(xp, 300))),
        };
        var first = Set(0);
        var nearly = Set(MoreProgressReader.JournalXpFor(2) - 0.001);
        var later = Set(MoreProgressReader.JournalXpFor(20));
        var entries = rates.Rows(first, "hunting");
        // A fresh table returns trap tiers in order across all animals.
        // A journal refresh must preserve that order, including ties.
        var options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["hunting"] = rates.Hunting! };
        var fresh = new PlanRatesWorld(planner.RatesFor(first, new PlanRequestDto([])), options);
        Assert.Equal(fresh.Rows(first, "hunting").Select(r => (r.RowId, r.Variant, r.Hunt)),
            entries.Select(r => (r.RowId, r.Variant, r.Hunt)));
        Assert.Same(entries, rates.Rows(nearly, "hunting"));
        Assert.Equal(rates.SupplyKey(first), rates.SupplyKey(nearly));
        Assert.NotEqual(rates.SupplyKey(first), rates.SupplyKey(later));
        Assert.Same(rates.Rows(first, "mining"), rates.Rows(later, "mining"));
        var changed = rates.Rows(later, "hunting");
        Assert.Equal(entries.Count, changed.Count);
        foreach (var (before, after) in entries.Zip(changed))
        {
            Assert.Equal((before.RowId, before.Variant, before.Hunt), (after.RowId, after.Variant, after.Hunt));
            if (before.RowId == WildChicken) Assert.True(after.XpPerHour > before.XpPerHour);
            else Assert.Same(before, after);
        }
        var unknown = rates.Rows(Set(0, false), "hunting").First(r => r.RowId == WildChicken);
        Assert.True(unknown.JournalXpPerCatch < entries.First(r => r.RowId == WildChicken).JournalXpPerCatch);
        Assert.Same(entries, rates.Rows(first, "hunting"));
        Assert.Same(rates.Rows(Set(MoreProgressReader.JournalXpFor(25)), "hunting"), rates.Rows(Set(10000000), "hunting"));
    }

    [GameDataFact]
    public void Hunt_journal_resumes_from_partial_progress_and_keeps_counting_xp_past_the_cap()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99, new() { [BasicSnare] = 100 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]));
        const int cap = MoreProgressReader.JournalLevelCap;
        double start = MoreProgressReader.JournalXpFor(cap) - 0.1;
        var initial = world with { Journal = world.Journal.SetItem(WildChicken, new(true, new Flow(start))) };
        WorldRun Run(WorldSnapshot w, int count) => EventLoop.Run(w, rates, "hunting",
            new WorldGoal.Actions(count) { RowIds = new HashSet<string> { WildChicken } },
            new ProductionPolicy(), new LoopOptions { WholeActions = true });
        var before = rates.Rows(initial, "hunting").Single(r => r.RowId == WildChicken);
        var once = Run(initial, 1);
        var after = rates.Rows(once.End, "hunting").Single(r => r.RowId == WildChicken);
        Assert.True(after.XpPerHour > before.XpPerHour);
        var rest = Run(once.End, 4);
        var whole = Run(initial, 5);
        Assert.True(once.Reached && rest.Reached && whole.Reached);
        Assert.Equal(new JournalLevelUp(WildChicken, cap), Assert.Single(whole.Events.Select(e => e.Event).OfType<JournalLevelUp>()));
        Assert.DoesNotContain(rest.Events, e => e.Event is JournalLevelUp);
        Assert.Equal(once.Hours + rest.Hours, whole.Hours, 9);
        Assert.Equal(1 / before.ActionsPerHour + 4 / after.ActionsPerHour, whole.Hours, 9);
        Assert.Equal(start + before.JournalXpPerCatch + 4 * after.JournalXpPerCatch, whole.End.Journal[WildChicken].Xp.Value, 8);
        Assert.Equal(rest.End.Journal[WildChicken].Xp.Value, whole.End.Journal[WildChicken].Xp.Value, 8);
        Assert.Equal(rest.End.Stock(BasicSnare), whole.End.Stock(BasicSnare), 8);
        Assert.Equal(start, initial.Journal[WildChicken].Xp.Value);
    }

    [GameDataFact]
    public void Hunt_journal_whole_catches_match_the_calculator_after_each_catch_including_traps_and_bait()
    {
        using var watch = SyntheticPlanner(out var planner, ListSave(99, new() { [BasicSnare] = 500, [SeedBait] = 500 }));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]))
            { Hunting = new Dictionary<string, string> { [SnareChoice] = BasicSnare, ["bait"] = "on" } };
        var want = new WorldGoal.Actions(100) { RowIds = new HashSet<string> { WildChicken } };
        var row = Assert.Single(want.Rows(rates, world, "hunting"));
        var quote = HuntingBatch.Price(rates, world, row, want.Count, r => r.ActionsPerHour)!;
        var run = EventLoop.Run(world, rates, "hunting", want, new ProductionPolicy(), new LoopOptions { WholeActions = true });
        Assert.True(run.Reached);
        var data = TestEnv.Data;
        var animal = data.Get("HuntingAnimal", WildChicken)!;
        var state = world.State(data);
        var mods = world.Modifiers(data, state);
        var setup = new HuntingSetup(new Dictionary<string, string> { [SnareChoice[5..]] = BasicSnare }, false, true);
        double journal = 0, skill = 0, hours = 0, traps = 0, bait = 0;
        var levels = new List<int>();
        for (int i = 0; i < want.Count; i++)
        {
            var entry = new Dictionary<string, (bool, double)> { [WildChicken] = (true, journal) };
            var one = Hunting.Calculate(data, animal, mods, 99, state, entry, null, setup);
            hours += 1 / one.CatchesPerHour;
            skill += one.XpPerCatch;
            journal += one.JournalXpPerCatch;
            int after = MoreProgressReader.JournalLevel(journal);
            if (after > one.JournalLevel) levels.Add(after);
            traps += one.Costs.Single(c => c.Id == BasicSnare).PerHour / one.CatchesPerHour;
            bait += one.Costs.Single(c => c.Id == SeedBait).PerHour / one.CatchesPerHour;
        }
        Assert.NotEmpty(levels);
        Assert.Equal(levels, run.Events.Select(e => e.Event).OfType<JournalLevelUp>().Select(e => e.Level));
        Assert.Equal(hours, run.Hours, 8);
        Assert.Equal(hours, quote.Hours, 8);
        Assert.Equal(skill, run.End.Xp[Hunting.Entity].Value - world.Xp[Hunting.Entity].Value, 6);
        Assert.Equal(journal, run.End.Journal[WildChicken].Xp.Value, 8);
        Assert.Equal(500 - traps, run.End.Stock(BasicSnare), 8);
        Assert.Equal(500 - bait, run.End.Stock(SeedBait), 8);
        Assert.Equal(traps, quote.Need(BasicSnare), 8);
        Assert.Equal(bait, quote.Need(SeedBait), 8);
        Assert.Equal(want.Count, Assert.Single(run.Merged()).Actions);
        Assert.True(run.Hours < want.Count / row.ActionsPerHour);
    }

    [GameDataFact]
    public void Hunt_journal_bonuses_speed_up_hunts_for_a_cooking_order_without_switching_at_every_level()
    {
        const string dragon = "MelvorBase:DragonruneSnare", raw = "MelvorBase:RawChicken", chicken = "MelvorBase:Chicken";
        using var watch = SyntheticPlanner(out _, ListSave(99, new()
        {
            [BasicSnare] = 1000, ["MelvorBase:Stick"] = 1000,
            ["MelvorBase:FortifiedString"] = 1000, ["MelvorBase:DragonruneBar"] = 1000,
        }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "cooking", Rows: [chicken], Count: 500,
            Sources: new Dictionary<string, string> { [raw] = "row:hunting/" + WildChicken },
            Hunting: new Dictionary<string, string> { ["compareTraps"] = "on" });
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(new[] { dragon, WildChicken, chicken }, result.Stretches.Select(s => s.RowId));
        var traps = result.Stretches[0].Production!;
        var hunt = result.Stretches[1].Production!;
        var cook = result.Stretches[2].Production!;
        Assert.Equal(500, cook.Actions);
        Assert.Equal(Math.Ceiling(Assert.Single(hunt.Supplies, s => s.Item.Id == dragon).Quantity), traps.Actions);
        double made = Assert.Single(hunt.Products, s => s.Item.Id == raw).Quantity;
        double used = Assert.Single(cook.Supplies, s => s.Item.Id == raw).Quantity;
        var data = TestEnv.Data;
        var world = new CalcView(new Lookups(data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var state = world.State(data);
        var mods = world.Modifiers(data, state);
        var setup = new HuntingSetup(new Dictionary<string, string> { [SnareChoice[5..]] = dragon }, false, false);
        var journal = new Dictionary<string, (bool, double)>();
        double total = 0, xp = 0, last = 0;
        for (int i = 0; i < hunt.Actions; i++)
        {
            journal[WildChicken] = (true, xp);
            var one = Hunting.Calculate(data, data.Get("HuntingAnimal", WildChicken)!, mods, 99, state, journal, null, setup);
            xp += one.JournalXpPerCatch;
            last = one.Items.Single(x => x.ItemId == raw).PerHour / one.CatchesPerHour;
            total += last;
        }
        Assert.Equal(total, made, 8);
        Assert.True(total >= used && total - last < used);
    }
}
