// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string DragonSnare = "MelvorBase:DragonruneSnare";

    [GameDataFact]
    public void Hunting_orders_charge_for_extra_snares_once_and_leave_the_expected_surplus_in_the_bank()
    {
        using var watch = SyntheticPlanner(out _, ListSave(99, new()
        {
            [BasicSnare] = 1000, ["MelvorBase:Stick"] = 1000,
            ["MelvorBase:FortifiedString"] = 1000, ["MelvorBase:DragonruneBar"] = 1000,
        }));
        var (w, _) = Setup(out _, source: watch);
        var hunt = Work("hunting", WildChicken, 100) with
        {
            Hunting = new Dictionary<string, string> { ["compareTraps"] = "on", ["stockForLuck"] = "on" },
        };
        var standard = Wait(w, w.Start(new("actions", "hunting", Rows: [WildChicken], Count: 100,
            Hunting: new Dictionary<string, string> { ["compareTraps"] = "on" })));
        Assert.True(standard.Reached, standard.OutOfReach);
        var ordinaryCraft = standard.Stretches[0].Production!;
        var ordinary = standard.Stretches[1].HuntingStock!;
        Assert.Equal(95, ordinaryCraft.Actions);
        Assert.True(ordinary.Covered < ordinary.Chance);

        var request = new WorldPlanRequestDto("sequence", Sequence: [hunt, hunt with { Count = 5 }]);
        var plan = Wait(w, w.Start(request));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        var craft = Assert.Single(plan.Stretches, r => r.RowId == DragonSnare);
        Assert.Equal(103, craft.Production!.Actions);
        Assert.Equal(206, Assert.Single(craft.Production.Supplies, s => s.Item.Id == "MelvorBase:Stick").Quantity);
        var first = Assert.Single(plan.Stretches, r => r.GoalNumber == 1 && r.RowId == WildChicken).HuntingStock!;
        Assert.Equal(100, first.Catches);
        Assert.True(first.Covered >= first.Chance);
        Assert.Empty(first.Targets);
        var before = Assert.Single(first.Items);
        Assert.Equal(103, before.Available);
        Assert.Equal(Assert.Single(ordinary.Items).ExpectedUse, before.ExpectedUse, 8);
        var next = Assert.Single(plan.Stretches, r => r.GoalNumber == 2).HuntingStock!;
        Assert.Equal(Math.Floor(before.Available - before.ExpectedUse), Assert.Single(next.Items).Available);
        Assert.True(next.Covered >= next.Chance);
        Assert.Contains("Dragonrune Snare", w.Track().Next);

        var safe = Wait(w, w.Start(new("actions", "hunting", Rows: [WildChicken], Count: 100, Luck: "VerySafe", Hunting: hunt.Hunting)));
        Assert.True(safe.Reached, safe.OutOfReach);
        Assert.Equal(108, Assert.Single(safe.Stretches, r => r.RowId == DragonSnare).Production!.Actions);
        Assert.True(Assert.Single(safe.Stretches, r => r.RowId == WildChicken).HuntingStock!.Covered >= 0.95);
        Assert.Equal(standard.BestHours!.Value + (108 - 95) * standard.Stretches[0].To / 95, safe.BestHours!.Value, 8);
    }

    [GameDataFact]
    public void Hunting_orders_buy_only_usable_shortfalls_and_skip_free_or_trapless_inputs()
    {
        using var watch = SyntheticPlanner(out _, ListSave(99, new() { [DragonSnare] = 200, [SeedBait] = 62 },
            new HashSet<string> { DragonSnare }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "hunting", Rows: [WildChicken], Count: 100,
            ProtectLocked: true, Keep: new Dictionary<string, long> { [SeedBait] = 5 },
            Hunting: new Dictionary<string, string> { [SnareChoice] = DragonSnare, ["bait"] = "on", ["stockForLuck"] = "on" },
            Sources: new Dictionary<string, string> { [DragonSnare] = Planner.BuySource, [SeedBait] = Planner.BuySource });
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(200, result.ReservedBank![DragonSnare]);
        // With neither supply in surplus, enumerating attempts and
        // preservation gives 84.1035% at (104,174). Dropping either
        // one falls below 84%. Only 57 bait are usable at departure.
        Assert.Equal(104, Assert.Single(result.Shopping!, x => x.Item.Id == DragonSnare).Quantity);
        Assert.Equal(117, Assert.Single(result.Shopping!, x => x.Item.Id == SeedBait).Quantity);
        var hunt = Assert.Single(result.Stretches, r => r.RowId == WildChicken).HuntingStock!;
        Assert.Equal(0.841035, hunt.Covered, 6);
        Assert.Empty(hunt.Targets);
        Assert.Equal(174, Assert.Single(hunt.Items, x => x.Item.Id == SeedBait).Available);
        var free = Wait(w, w.Start(req with { Whitelist = [SeedBait] }));
        Assert.Equal(DragonSnare, Assert.Single(free.Shopping!).Item.Id);
        Assert.Equal(DragonSnare, Assert.Single(Assert.Single(free.Stretches, s => s.RowId == WildChicken).HuntingStock!.Items).Item.Id);
        var bare = Wait(w, w.Start(req with { Hunting = new Dictionary<string, string>
            { ["trapless"] = "on", ["stockForLuck"] = "on", ["bait"] = "on" } }));
        Assert.Equal(SeedBait, Assert.Single(bare.Shopping!).Item.Id);
        var bait = Assert.Single(Assert.Single(bare.Stretches, r => r.RowId == WildChicken).HuntingStock!.Items);
        Assert.Equal(180, bait.Available);
        Assert.Equal(bait.Ready, bait.Available);
    }
}
