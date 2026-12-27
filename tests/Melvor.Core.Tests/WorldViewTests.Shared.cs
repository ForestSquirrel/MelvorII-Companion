// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private static Dictionary<string, string> SteelSources() => new()
    {
        [Coal] = WorldSources.Row("mining", Coal),
        [IronOre] = WorldSources.Row("mining", IronOre),
        [Steel] = WorldSources.Row("smithing", Steel),
    };

    [GameDataFact]
    public void Shared_supplies_make_one_order_for_each_ingredient_and_match_the_Planner()
    {
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out var planner, source: watch);
        var req = new WorldPlanRequestDto("sequence", Sequence:
            [Work("smithing", Steel, 3), Work("smithing", Steel, 5)], Sources: SteelSources());
        var ctx = planner.Context(req.RateSettings(), fundFood: true);
        PlanGoal[] goals =
        [
            new ActionGoal("one", "smithing", [Steel], 3) { Sources = req.Sources },
            new ActionGoal("two", "smithing", [Steel], 5) { Sources = req.Sources },
        ];
        PlanResult Legacy(PlanGoal[] order) => new Planner(ctx.Rates, ctx.Xp, ctx.Bank, lists: ctx.Lists).Run(order);
        var old = Legacy(goals);
        var first = PlanMerge.SharedFirst(goals, old, id => id, ctx.Bank);
        var combined = Legacy([.. first, .. goals]);
        Assert.Equal(2, first.Count);
        var plain = Wait(w, w.Start(req));
        Assert.Null(plain.Merge);
        Assert.Equal(old.TotalHours, plain.BestHours!.Value, 8);
        var plan = Wait(w, w.Start(req with { MergeShared = true }));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.True(plan.Merge!.Applied, plan.Merge.Reason);
        Assert.Equal(plain.BestHours.Value, plan.Merge.OriginalHours!.Value, 8);
        Assert.Equal(plan.BestHours, plan.Merge.GroupedHours);
        Assert.Equal(combined.TotalHours, plan.BestHours!.Value, 8);
        Assert.Equal(4, plan.Parts!.Count);
        Assert.Equal(4, plan.Stretches.Count);
        Assert.Equal(6, plain.Stretches.Count);
        Assert.Equal(plan.BestHours.Value, plan.Parts.Sum(p => p.Hours!.Value), 8);
        foreach (var ingredient in new[] { Coal, IronOre })
        {
            var p = Assert.Single(plan.Parts, p => p.Production?.Item == ingredient);
            Assert.Equal(new[] { 1, 2 }, p.SharedFor);
            Assert.Equal(8, p.Production!.Target);
            Assert.Equal(8, Assert.Single(plan.Stretches, s => s.RowId == ingredient).Production!.Actions);
        }
        Assert.Equal(new[] { Steel, Steel }, plan.Stretches.Skip(2).Select(s => s.RowId));
        Assert.Equal(new[] { 1, 2, 3, 4 }, plan.Stretches.Select(s => s.GoalNumber!.Value));
        var track = w.Track();
        Assert.Equal(1, track.Sequence!.Position);
        Assert.Equal(plan.Parts[0].Hours, track.PlanHours);
        Assert.Equal(plan.Parts[0].Production, track.Production);
        Assert.Equal(new[] { 1, 2 }, track.Sequence.Goals[0].SharedFor);
        Assert.Null(track.Sequence.Goals[2].SharedFor);
        Assert.Equal(plan.Next!.What, track.Next);
        Assert.DoesNotContain("NaN", JsonSerializer.Serialize(plan, JsonSerializerOptions.Web));
    }

    [GameDataFact]
    public void Shared_supplies_respect_explicit_targets_from_scratch_and_outside_sources()
    {
        using var watch = SyntheticPlanner(out _, ListSave(50, new() { [IronOre] = 50 }));
        var (w, _) = Setup(out _, source: watch);
        var first = Work("smithing", Steel, 3);
        var second = Work("smithing", Steel, 5);
        var req = new WorldPlanRequestDto("sequence", MergeShared: true, Sequence: [first, second], Sources: SteelSources());
        var outside = SteelSources();
        outside[Coal] = Planner.BuySource;
        foreach (var unchanged in new[]
        {
            req with { Sequence = [first, second with { FromScratch = true }] },
            req with { Sequence = [first, second, Have(Coal, 10)] },
            req with { Sources = outside },
            req with { FreeInputs = true },
            req with { Whitelist = [Coal] },
        })
        {
            var result = Wait(w, w.Start(unchanged));
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            Assert.False(result.Merge!.Applied);
            Assert.Null(result.Merge.GroupedHours);
            Assert.NotEmpty(result.Merge.Reason!);
            Assert.Equal(unchanged.Sequence!.Count, result.Parts!.Count);
            Assert.Equal(result.Parts[0].Hours, w.Track().PlanHours);
            Assert.All(result.Parts, p => Assert.Null(p.SharedFor));
        }
        var previous = w.Track();
        var blocked = Wait(w, w.Start(req with { Blacklist = [Coal] }));
        Assert.False(blocked.Reached || blocked.Tracking || blocked.Merge!.Applied);
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sequence = [first] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(new("item", Item: Coal, Quantity: 5, MergeShared: true)));
        Assert.Equal(previous, w.Track());
    }

    [GameDataFact]
    public void Shared_supplies_follow_the_reserved_bank_then_start_the_original_counter()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", Sequence:
            [Work("smithing", Steel, 3), Work("smithing", Steel, 4)], MergeShared: true,
            Keep: new Dictionary<string, long> { [Coal] = 40 }, Sources: SteelSources());
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Merge!.Applied, plan.Merge.Reason);
        var order = plan.Parts![0];
        Assert.Equal(Coal, order.Production!.Item);
        Assert.Equal(47, order.Production.Target);
        Assert.Equal(40, order.Production.Done);
        Assert.Equal(40, saves.Seen(0, 1).ReservedBank![Coal]);
        saves.Load(1, 94, 44, 1004, 40);
        var partial = saves.Seen(1, 1);
        Assert.Equal(44, partial.Production!.Done);
        Assert.True(partial.PlanHours > 0 && partial.PlanHours < order.Hours);
        saves.Load(2, 94, 47, 1007, 40);
        var work = saves.Seen(2, 2);
        Assert.Equal(40, work.ReservedBank![Coal]);
        Assert.Equal(0, work.Production!.Done);
        Assert.Equal(3, work.Production.Target);
        Assert.Equal(47, work.Sequence!.Goals[0].Production!.Done);
        Assert.Equal("smithing", work.Skill);
        Assert.Contains("goal 1 of 2", work.Why);
        Assert.Contains("Steel Bar", work.Next);
        Assert.Equal(plan.Parts[1].Hours!.Value, work.PlanHours!.Value, 8);
    }

    [GameDataFact]
    public void Shared_supplies_can_be_spent_before_the_next_save_without_requiring_them_again()
    {
        foreach (int bars in new[] { 3, 7 })
        {
            using var saves = new SequenceSaves();
            var w = saves.View;
            var plan = Wait(w, w.Start(new("sequence", Sequence: [Have(Steel, 3), Have(Steel, 7)], MergeShared: true,
                Keep: new Dictionary<string, long> { [Coal] = 40 }, Sources: SteelSources())));
            Assert.True(plan.Merge!.Applied, plan.Merge.Reason);
            Assert.Equal(3, plan.Parts!.Count);
            Assert.Equal(47, saves.Seen(0, 1).Production!.Target);
            saves.Load(1, 94, 40, 1007, 40, steel: bars);
            var status = saves.Seen(1, 3);
            if (bars == 3)
            {
                Assert.Contains("goal 2 of 2", status.Why);
                Assert.Equal(3, status.Production!.Done);
                Assert.Equal(7, status.Production.Target);
                Assert.Contains("Coal", status.Next);
                Assert.True(status.PlanHours > 0 && status.PlanHours < plan.BestHours);
                saves.Load(2, 94, 40, 1011, 40, steel: 7);
                status = saves.Seen(2, 3);
            }
            Assert.Equal("complete", status.Status);
            Assert.Equal(0, status.PlanHours);
            Assert.Equal("done", status.Next);
            Assert.Null(status.Shopping);
            Assert.Equal(40, status.ReservedBank![Coal]);
            var skipped = Assert.Single(status.Sequence!.Goals, g => g.Skipped);
            Assert.Equal(Coal, skipped.Production!.Item);
            Assert.Equal(40, skipped.Production.Done);
            Assert.Equal(47, skipped.Production.Target);
            Assert.All(status.Sequence.Goals.Skip(1), g => Assert.Equal(g.Production!.Target, g.Production.Done));
        }
    }

    [GameDataFact]
    public void Shared_supplies_make_the_ores_before_the_bars_for_different_products()
    {
        const string dagger = "MelvorBase:SteelDagger", sword = "MelvorBase:SteelSword";
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out _, source: watch);
        var sources = SteelSources();
        sources[sword] = WorldSources.Row("smithing", sword);
        var req = new WorldPlanRequestDto("sequence", Sequence:
            [Work("smithing", dagger, 3), Have(sword, 5)], Sources: sources);
        var original = Wait(w, w.Start(req));
        var grouped = Wait(w, w.Start(req with { MergeShared = true }));
        Assert.True(grouped.Reached && grouped.Tracking, grouped.OutOfReach);
        Assert.True(grouped.Merge!.Applied, grouped.Merge.Reason);
        Assert.Equal(original.BestHours!.Value, grouped.BestHours!.Value, 8);
        var shared = grouped.Parts!.Where(p => p.SharedFor is not null).ToList();
        Assert.Equal(3, shared.Count);
        Assert.Equal(Steel, shared[^1].Production!.Item);
        Assert.Equal(new[] { Coal, IronOre }, shared.Take(2).Select(p => p.Production!.Item).Order());
        Assert.All(shared, p =>
        {
            Assert.Equal(13, p.Production!.Target);
            Assert.Equal(new[] { 1, 2 }, p.SharedFor);
        });
        Assert.Equal(5, grouped.Stretches.Count);
        Assert.Equal(new[] { Steel, dagger, sword }, grouped.Stretches.Skip(2).Select(s => s.RowId));
        Assert.Equal(grouped.Parts![0].Hours, w.Track().PlanHours);
    }

    [GameDataFact]
    public void Shared_supplies_can_group_only_ore_if_a_new_anvil_would_spend_the_bars()
    {
        const string ore = "MelvorBase:CopperOre", bar = "MelvorBase:CopperBar";
        const string dagger = "MelvorBase:CopperDagger", sword = "MelvorBase:CopperSword";
        var save = FormatTests.SyntheticSave(version: 34,
            wallet: new Dictionary<string, long> { ["MelvorBase:GoldPieces"] = 2000 },
            extra: new[] { "MelvorBase:Mining", "MelvorBase:Smithing" }.ToDictionary(k => k,
                _ => ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(50)))));
        using var watch = SyntheticPlanner(out _, save);
        var (w, _) = Setup(out _, source: watch);
        var goals = new[] { Work("smithing", dagger, 24), Work("smithing", sword, 16) };
        var req = new WorldPlanRequestDto("sequence", Sequence: goals, Sources: new Dictionary<string, string>
        {
            [ore] = WorldSources.Row("mining", ore),
            [bar] = WorldSources.Row("smithing", bar),
        });
        var plain = Wait(w, w.Start(req));
        var both = Wait(w, w.Start(req with { Sequence = [Have(ore, 56), Have(bar, 56), .. goals] }));
        Assert.True(both.Reached && plain.Reached);
        Assert.Contains(both.Stretches, s => s.Name == "buy Copper Anvil");
        Assert.True(both.BestHours > plain.BestHours);
        var grouped = Wait(w, w.Start(req with { MergeShared = true }));
        Assert.True(grouped.Merge!.Applied, grouped.Merge.Reason);
        Assert.Equal(plain.BestHours!.Value, grouped.BestHours!.Value, 8);
        Assert.Equal(ore, Assert.Single(grouped.Parts!, p => p.SharedFor is not null).Production!.Item);
        Assert.DoesNotContain(grouped.Stretches, s => s.Name == "buy Copper Anvil");
        Assert.Equal(grouped.Parts![0].Hours, w.Track().PlanHours);
    }
}
