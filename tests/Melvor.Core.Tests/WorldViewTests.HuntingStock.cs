// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Hunting_stock_checks_bait_and_traps_together_after_reserving_whole_units()
    {
        const string dragon = "MelvorBase:DragonruneSnare";
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [dragon] = 113, [SeedBait] = 176 }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "hunting", Rows: [WildChicken], Count: 100,
            Keep: new Dictionary<string, long> { [dragon] = 10, [SeedBait] = 5 },
            Hunting: new Dictionary<string, string> { [SnareChoice] = dragon, ["bait"] = "on" });
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        var step = Assert.Single(result.Stretches);
        var stock = step.HuntingStock!;
        Assert.Equal(0.84, stock.Chance);
        Assert.Equal(0.778156, stock.Covered, 6);
        Assert.True(stock.Prepared >= stock.Chance);
        Assert.Equal(100, stock.Catches);
        Assert.Equal(103, Assert.Single(stock.Items, i => i.Item.Id == dragon).Available);
        Assert.Equal(171, Assert.Single(stock.Items, i => i.Item.Id == SeedBait).Available);
        Assert.Equal(2, stock.Targets.Count);
        foreach (var item in stock.Items)
        {
            Assert.Equal(item.ExpectedUse, Assert.Single(step.Production!.Supplies, x => x.Item.Id == item.Item.Id).Quantity);
            Assert.Equal(item.Ready + req.Keep![item.Item.Id], Assert.Single(stock.Targets, x => x.Item.Id == item.Item.Id).Quantity);
        }
        var following = w.Track().HuntingStock!;
        Assert.Equal(stock.Covered, following.Covered);
        Assert.Equal(stock.Items, following.Items);
        var safe = Wait(w, w.Start(req with { Luck = "VerySafe" }));
        var more = Assert.Single(safe.Stretches).HuntingStock!;
        Assert.True(more.Prepared >= 0.95);
        Assert.Equal(0.95, w.Track().HuntingStock!.Chance);
        Assert.Equal(result.BestHours, safe.BestHours);
        var free = Wait(w, w.Start(req with { FreeInputs = true }));
        Assert.Null(Assert.Single(free.Stretches).HuntingStock);
        Assert.Null(w.Track().HuntingStock);
    }

    [GameDataFact]
    public void Hunting_stock_uses_the_planned_refill_and_prepares_the_full_item_goal_even_after_a_new_save() =>
        CheckHuntRestock(prepare: false);

    [GameDataFact]
    public void Hunting_orders_follow_partial_shopping_and_keep_the_original_locked_stock() =>
        CheckHuntRestock(prepare: true);

    private static void CheckHuntRestock(bool prepare)
    {
        const string dragon = "MelvorBase:DragonruneSnare";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int available)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            File.WriteAllBytes(path, ListSave(99, new() { [dragon] = 100 + available },
                new HashSet<string> { dragon }, character, time));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 0);
            var (w, _) = Setup(out _, source: watch);
            var setup = new Dictionary<string, string> { [SnareChoice] = dragon };
            if (prepare) setup["stockForLuck"] = "on";
            var req = new WorldPlanRequestDto("actions", "hunting", Rows: [WildChicken], Count: 100,
                ProtectLocked: true, Hunting: setup,
                Sources: new Dictionary<string, string> { [dragon] = Planner.BuySource });
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
            var forecast = Assert.Single(plan.Stretches, s => s.RowId == WildChicken).HuntingStock!;
            int ordered = prepare ? 103 : 95;
            Assert.Equal(ordered, Assert.Single(plan.Shopping!).Quantity);
            Assert.Equal(ordered, Assert.Single(forecast.Items).Available);
            Assert.Equal(103, Assert.Single(forecast.Items).Ready);
            if (prepare) Assert.Empty(forecast.Targets);
            else Assert.Equal(203, Assert.Single(forecast.Targets).Quantity);
            Assert.Null(w.Track().HuntingStock);
            WorldTrackDto After(int minute, int available)
            {
                Load(minute, available);
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == minute, TimeSpan.FromSeconds(15)));
                var live = w.Track();
                Assert.Equal(100, live.ReservedBank![dragon]);
                Assert.Equal(0, live.Production!.Done);
                return live;
            }
            var partial = After(1, 95);
            if (prepare)
            {
                Assert.Equal(8, Assert.Single(partial.Shopping!).Quantity);
                Assert.Contains("Dragonrune Snare", partial.Next);
                Assert.Null(partial.HuntingStock);
            }
            else
            {
                Assert.Contains("Wild Chicken", partial.Next);
                var stocked = Assert.IsType<WorldHuntingStockDto>(partial.HuntingStock);
                Assert.Equal(forecast.Covered, stocked.Covered);
                Assert.Equal(203, Assert.Single(stocked.Targets).Quantity);
            }
            var full = After(2, 103);
            Assert.Contains("Wild Chicken", full.Next);
            Assert.Null(full.Shopping);
            var enough = Assert.IsType<WorldHuntingStockDto>(full.HuntingStock);
            Assert.Equal(forecast.Prepared, enough.Covered);
            Assert.Empty(enough.Targets);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Hunting_stock_in_a_list_uses_each_methods_opening_bank_and_skips_free_inputs()
    {
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [BasicSnare] = 500, [SeedBait] = 500 }));
        var (w, _) = Setup(out _, source: watch);
        var hunt = Work("hunting", WildChicken, 10);
        var req = new WorldPlanRequestDto("sequence", Luck: "Cautious", Sequence:
        [
            hunt with { Hunting = new Dictionary<string, string> { ["trapless"] = "on", ["bait"] = "on" } },
            hunt with { Hunting = new Dictionary<string, string> { [SnareChoice] = BasicSnare, ["bait"] = "on" } },
        ]);
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        var first = Assert.Single(result.Stretches, s => s.GoalNumber == 1).HuntingStock!;
        var second = Assert.Single(result.Stretches, s => s.GoalNumber == 2).HuntingStock!;
        var bait = Assert.Single(first.Items);
        Assert.Equal(0.9, first.Chance);
        Assert.Equal(0.9, second.Chance);
        Assert.Equal(SeedBait, bait.Item.Id);
        Assert.Equal(500, bait.Available);
        Assert.Equal(Math.Floor(500 - bait.ExpectedUse), Assert.Single(second.Items, i => i.Item.Id == SeedBait).Available);
        Assert.Equal(500, Assert.Single(second.Items, i => i.Item.Id == BasicSnare).Available);
        var free = Wait(w, w.Start(req with { Whitelist = [SeedBait] }));
        Assert.Null(Assert.Single(free.Stretches, s => s.GoalNumber == 1).HuntingStock);
        Assert.Equal(BasicSnare, Assert.Single(Assert.Single(free.Stretches, s => s.GoalNumber == 2).HuntingStock!.Items).Item.Id);
    }
}
