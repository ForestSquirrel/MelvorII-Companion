// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Outside_sources_use_the_Planner_shortfall_and_unit_price_and_leave_the_goal_pending()
    {
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [Coal] = 4 }, locked: new HashSet<string> { Coal }));
        var (w, _) = Setup(out var planner, source: watch);
        var outside = Assert.Single(w.ItemSources(Coal), s => s.Key == Planner.BuySource);
        Assert.True(outside.Available);
        Assert.Equal("outside", outside.Kind);
        var req = new WorldPlanRequestDto("item", Item: Coal, Quantity: 13, ProtectLocked: true,
            Sources: Via(Coal, Planner.BuySource));
        var ctx = planner.Context(req.RateSettings(), fundFood: true);
        var old = new Planner(ctx.Rates, ctx.Xp, ctx.Bank, lists: ctx.Lists)
            .Run([new ItemGoal("coal", Coal, 13, true) { Sources = req.Sources }]);
        var oldLine = Assert.Single(old.Shopping);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(old.TotalHours, plan.BestHours);
        Assert.Equal(0, plan.BestHours);
        Assert.Equal(4, plan.ReservedBank![Coal]);
        var line = Assert.Single(plan.Shopping!);
        Assert.Equal(Coal, line.Item.Id);
        Assert.Equal(9, line.Quantity);
        Assert.Equal(oldLine.Quantity, line.Quantity);
        Assert.True(line.UnitHours > 0);
        Assert.Equal(oldLine.UnitHours, line.UnitHours);
        Assert.Equal(9 * line.UnitHours, line.Hours);
        var step = Assert.Single(plan.Stretches);
        Assert.Equal(Planner.BuySource, step.RowId);
        Assert.Equal(9, Assert.Single(step.Production!.Products).Quantity);
        Assert.Equal("get", plan.Next!.Kind);
        Assert.Contains("Coal", plan.Next.What);
        Assert.Contains("outside", plan.Next.What);
        var tracked = w.Track();
        Assert.Equal(plan.Next.What, tracked.Next);
        Assert.Equal(line, Assert.Single(tracked.Shopping!));
        Assert.Equal(4, tracked.Production!.Done);
        Assert.NotEqual("complete", tracked.Status);
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Mode = "drops" }));
        Assert.Equal(tracked, w.Track());
        var met = Wait(w, w.Start(req with { Quantity = 4 }));
        Assert.True(met.Reached);
        Assert.False(met.Tracking);
        Assert.Null(met.Shopping);
        Assert.Equal(tracked, w.Track());
    }

    [GameDataFact]
    public void Outside_sources_spend_bank_copies_once_and_keep_reserves_and_item_lists()
    {
        using var watch = SyntheticPlanner(out _, ListSave(50, new() { [Coal] = 9, [IronOre] = 7 }));
        var (w, _) = Setup(out var planner, source: watch);
        var sources = Via(Coal, Planner.BuySource);
        sources.Add(IronOre, Planner.BuySource);
        var req = new WorldPlanRequestDto("actions", "smithing", Count: 15, Rows: [Steel], Sources: sources);
        var ctx = planner.Context(req.RateSettings(), fundFood: true);
        var old = new Planner(ctx.Rates, ctx.Xp, ctx.Bank, lists: ctx.Lists)
            .Run([new ActionGoal("steel", "smithing", [Steel], 15) { Sources = sources }]);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.Equal(old.TotalHours, plan.BestHours!.Value, 8);
        var lines = plan.Shopping!.ToDictionary(l => l.Item.Id);
        Assert.Equal(2, lines.Count);
        Assert.Equal(6, lines[Coal].Quantity);
        Assert.Equal(8, lines[IronOre].Quantity);
        foreach (var before in old.Shopping)
        {
            Assert.Equal(Math.Ceiling(before.Quantity - 1e-9), lines[before.ItemId].Quantity);
            Assert.Equal(before.UnitHours, lines[before.ItemId].UnitHours);
        }
        Assert.Equal(plan.Shopping, w.Track().Shopping);
        Assert.All(plan.Stretches, s => Assert.True(s.RowId is Steel or Planner.BuySource));
        var reserved = Wait(w, w.Start(req with { Keep = new Dictionary<string, long> { [Coal] = 3 } }));
        Assert.Equal(9, reserved.Shopping!.Single(l => l.Item.Id == Coal).Quantity);
        var free = Wait(w, w.Start(req with { Whitelist = [Coal] }));
        Assert.Equal(IronOre, Assert.Single(free.Shopping!).Item.Id);
        var all = Wait(w, w.Start(req with { FreeInputs = true }));
        Assert.True(all.Reached);
        Assert.Null(all.Shopping);
        var banned = Wait(w, w.Start(req with { Blacklist = [Coal] }));
        Assert.False(banned.Reached || banned.Tracking);
        Assert.Null(banned.Shopping);
        var automatic = Wait(w, w.Start(req with { Sources = null }));
        Assert.True(automatic.Reached && automatic.BestHours > plan.BestHours);
        Assert.Null(automatic.Shopping);
        var rates = new WorldPlanRates(planner, req.RateSettings()) { Sources = sources };
        var world = WorldSnapshot.FromSave(watch.Current!, TestEnv.Data);
        Assert.Equal(Planner.BuySource, Assert.Single(rates.SelectedRecipes(Coal, world)).Key);
        Assert.DoesNotContain(rates.SavedRates.SelectedRecipes(Coal, world), r => r.Key == Planner.BuySource);
        Assert.DoesNotContain(rates.ForObservation("MelvorBase:Smithing").SelectedRecipes(Coal, world), r => r.Key == Planner.BuySource);
    }

    [GameDataFact]
    public void Outside_sources_recount_only_the_active_shortfall_on_each_save()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", Sequence:
            [Have(Coal, 50), Have(Coal, 50), Have(Coal, 3, true), Work("astrology", Deedree, 2)],
            Sources: Via(Coal, Planner.BuySource));
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        var parts = result.Parts!;
        Assert.Equal(10, Assert.Single(parts[0].Shopping!).Quantity);
        Assert.Null(parts[1].Shopping);
        Assert.Equal(3, Assert.Single(parts[2].Shopping!).Quantity);
        var all = Assert.Single(result.Shopping!);
        Assert.Equal(13, all.Quantity);
        Assert.Equal(all.UnitHours * 13, all.Hours);
        Assert.Equal(10, Assert.Single(saves.Seen(0, 1).Shopping!).Quantity);
        saves.Load(1, 94, 46, 1006, 40);
        var first = saves.Seen(1, 1);
        Assert.Equal(46, first.Production!.Done);
        Assert.Equal(4, Assert.Single(first.Shopping!).Quantity);
        saves.Load(2, 94, 51, 1011, 40);
        var fresh = saves.Seen(2, 3);
        Assert.Equal(0, fresh.Production!.Done);
        Assert.Equal(3, Assert.Single(fresh.Shopping!).Quantity);
        saves.Load(3, 94, 48, 1013, 40);
        var spent = saves.Seen(3, 3);
        Assert.Equal(2, spent.Production!.Done);
        Assert.Equal(1, Assert.Single(spent.Shopping!).Quantity);
        saves.Load(4, 94, 48, 1014, 40);
        var action = saves.Seen(4, 4);
        Assert.Null(action.Shopping);
        Assert.Equal("astrology", action.Skill);
        saves.Load(5, 94, 48, 1014, 42);
        Assert.Equal("complete", saves.Seen(5, 4).Status);
    }

    [GameDataFact]
    public void Outside_sources_supply_nested_ingredients_without_charging_the_final_recipe_twice()
    {
        const string key = "MelvorBase:BankChestKey", a = key + "HalfA", b = key + "HalfB";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [a] = 1 }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("item", Item: key, Quantity: 2, Sources: new Dictionary<string, string>
        {
            [key] = "upgrade:" + key, [a] = Planner.BuySource, [b] = Planner.BuySource,
        });
        var r = Wait(w, w.Start(req));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal(0, r.BestHours);
        var need = r.Shopping!.ToDictionary(l => l.Item.Id, l => l.Quantity);
        Assert.Equal(2, need.Count);
        Assert.Equal(1, need[a]);
        Assert.Equal(2, need[b]);
        Assert.Equal(3, r.Stretches.Count);
        Assert.All(r.Stretches.Take(2), s =>
        {
            Assert.Equal(need[s.Outside!.Item.Id], s.Outside.Quantity);
            Assert.Equal(0, s.To);
        });
        var assemble = r.Stretches[^1];
        Assert.Null(assemble.Outside);
        Assert.Equal("upgrade:" + key, assemble.RowId);
        Assert.Equal(2, Assert.Single(assemble.Production!.Products).Quantity);
        Assert.Equal(r.Next!.What, w.Track().Next);
        var free = Wait(w, w.Start(req with { FreeInputs = true }));
        Assert.True(free.Reached);
        Assert.Null(free.Shopping);
        Assert.Equal(assemble.RowId, Assert.Single(free.Stretches).RowId);
    }

    [GameDataFact]
    public void Outside_sources_follow_actual_ingredients_for_a_work_order_without_crediting_actions()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", Sequence: [Work("smithing", Steel, 10), Have(Steel, 10)],
            Keep: new Dictionary<string, long> { [Coal] = 40 }, Sources: Via(Coal, Planner.BuySource));
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(10, Assert.Single(saves.Seen(0, 1).Shopping!).Quantity);
        saves.Load(1, 94, 43, 1003, 40);
        var partial = saves.Seen(1, 1);
        Assert.Equal(7, Assert.Single(partial.Shopping!).Quantity);
        Assert.Equal(0, partial.Production!.Done);
        Assert.Equal(40, partial.ReservedBank![Coal]);
        saves.Load(2, 94, 50, 1010, 40);
        var stocked = saves.Seen(2, 1);
        Assert.Null(stocked.Shopping);
        Assert.Equal(0, stocked.Production!.Done);
        Assert.Contains("Steel Bar", stocked.Next);
        saves.Load(3, 94, 44, 1010, 40);
        var spent = saves.Seen(3, 1);
        Assert.Equal(6, Assert.Single(spent.Shopping!).Quantity);
        Assert.Equal(0, spent.Production!.Done);
    }
}
