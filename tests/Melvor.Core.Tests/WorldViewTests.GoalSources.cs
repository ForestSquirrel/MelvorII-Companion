// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string DenseRow = "MelvorBase:DenseCoal";
    private static readonly string ViaCoal = WorldSources.Row("mining", Coal), ViaDense = WorldSources.Row("mining", DenseRow);

    [GameDataFact]
    public void Goal_sources_follow_the_correct_item_choice_and_return_to_the_default_on_each_save()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var defaults = Via(Coal, ViaCoal);
        var second = Via(Coal, ViaDense);
        var req = new WorldPlanRequestDto("sequence", Sources: defaults, Sequence:
        [
            Have(Coal, 50), Have(Coal, 60) with { Sources = second },
            Have(Coal, 70) with { Sources = Via(Coal, Planner.BuySource) },
            Have(Coal, 80), Have(Coal, 90) with { Sources = Via(Coal, "auto") },
        ]);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.Equal(ViaCoal, plan.Sources![Coal].Key);
        Assert.Equal([null, ViaDense, Planner.BuySource, null, "auto"], plan.Parts!.Select(p => p.Sources?[Coal].Key));
        Assert.Equal([Coal, DenseRow, Planner.BuySource, Coal, DenseRow], plan.Stretches.Select(t => t.RowId));
        // Four Dense Coal rocks yield twelve. The forecast spends the
        // extra two first. The handoff below observes just ten mined.
        var dense = plan.Stretches[1].Production!;
        Assert.Equal(4, dense.Actions);
        Assert.Equal(12, dense.Products.Single(p => p.Item.Id == Coal).Quantity, 8);
        Assert.Equal(8, Assert.Single(plan.Shopping!).Quantity);
        Assert.Equal(plan.Next!.What, saves.Seen(0, 1).Next);

        defaults.Clear();
        second[Coal] = Planner.BuySource;
        saves.Load(1, 94, 50, 1010, 40);
        var mine = saves.Seen(1, 2);
        Assert.Contains("Dense Coal", mine.Next);
        Assert.Equal(ViaDense, mine.Sequence!.SourceOverrides![Coal].Key);
        Assert.Null(mine.Shopping);
        saves.Load(2, 94, 60, 1020, 40);
        var buy = saves.Seen(2, 3);
        Assert.Equal(10, Assert.Single(buy.Shopping!).Quantity);
        Assert.Equal(Planner.BuySource, buy.Sequence!.SourceOverrides![Coal].Key);
        saves.Load(3, 94, 64, 1024, 40);
        Assert.Equal(6, Assert.Single(saves.Seen(3, 3).Shopping!).Quantity);
        saves.Load(4, 94, 70, 1030, 40);
        var regular = saves.Seen(4, 4);
        Assert.Null(regular.Shopping);
        Assert.Equal(plan.Next.What, regular.Next);
        Assert.Null(regular.Sequence!.SourceOverrides);
        saves.Load(5, 94, 80, 1040, 40);
        Assert.Contains("Dense Coal", saves.Seen(5, 5).Next);
        saves.Load(6, 94, 90, 1050, 40);
        var complete = saves.Seen(6, 5);
        Assert.Equal("complete", complete.Status);
        Assert.Null(complete.Sequence!.SourceOverrides);
    }

    [GameDataFact]
    public void Goal_sources_match_the_Planner_for_nested_ingredients_and_avoid_conflicting_shared_orders()
    {
        using var watch = SyntheticPlanner(out _, MiningSave(50));
        var (w, _) = Setup(out var planner, source: watch);
        var defaults = SteelSources();
        var req = new WorldPlanRequestDto("sequence", Sources: defaults, Sequence:
            [Work("smithing", Steel, 30) with { Sources = Via(Coal, ViaDense) }, Work("smithing", Steel, 50)]);
        var ctx = planner.Context(req.RateSettings(), fundFood: true);
        var old = new Planner(ctx.Rates, ctx.Xp, ctx.Bank, lists: ctx.Lists).Run(
        [
            new ActionGoal("one", "smithing", [Steel], 30) { Sources = new Dictionary<string, string>(defaults) { [Coal] = ViaDense } },
            new ActionGoal("two", "smithing", [Steel], 50) { Sources = defaults },
        ]);
        var plain = Wait(w, w.Start(req));
        Assert.True(plain.Reached && plain.Tracking, plain.OutOfReach);
        Assert.All(old.Steps, step => Assert.True(step.Reached));
        Assert.Equal(old.TotalHours, plain.BestHours!.Value, 8);
        Assert.Contains(plain.Stretches, t => t.GoalNumber == 1 && t.RowId == DenseRow);
        Assert.Contains(plain.Stretches, t => t.GoalNumber == 2 && t.RowId == Coal);
        Assert.Equal(2, plain.Stretches.Count(t => t.RowId == IronOre));

        var split = Wait(w, w.Start(req with { MergeShared = true }));
        Assert.False(split.Merge!.Applied);
        Assert.Contains("different sources", split.Merge.Reason);
        Assert.Equal(plain.BestHours, split.BestHours);
        Assert.Equal(plain.Stretches.Select(t => t.RowId), split.Stretches.Select(t => t.RowId));

        // A choice unrelated to the ingredients leaves the shared order intact.
        var shared = Wait(w, w.Start(req with { MergeShared = true, Sequence =
            [req.Sequence![0], req.Sequence[1] with { Sources = new Dictionary<string, string>
                { [Coal] = ViaDense, [ListBone] = Planner.BuySource } }] }));
        Assert.True(shared.Merge!.Applied, shared.Merge.Reason);
        var batch = Assert.Single(shared.Parts!, p => p.Production?.Item == Coal);
        Assert.Equal([1, 2], batch.SharedFor);
        Assert.Equal(ViaDense, batch.Sources![Coal].Key);
        Assert.Single(shared.Stretches, t => t.RowId == DenseRow);
        Assert.DoesNotContain(shared.Stretches, t => t.RowId == Coal);
    }

    [GameDataFact]
    public void Goal_sources_validate_even_late_overrides_before_they_can_replace_following()
    {
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out _, source: watch);
        var coal = Have(Coal, 10);
        var req = new WorldPlanRequestDto("sequence", Sequence: [coal], Sources: Via(ListHide, Planner.BuySource));
        Assert.True(Wait(w, w.Start(req)).Tracking);
        var previous = w.Track();
        foreach (var invalid in new[]
        {
            coal with { Sources = Via(Coal, "unknown") }, coal with { Sources = Via("missing", "auto") },
            coal with { Sources = Via(Coal, WorldSources.Row("mining", IronOre)) },
            Note("wait") with { Sources = Via(Coal, ViaCoal) },
            Have(Corn, 12) with { Sources = Via(Corn, SavedSupplies.ChosenPlots) },
            Have(Corn, 12) with { Farming = ChooseCorn([Allotment1]).Farming },
            FindHides(1), FindHides(2) with { Sources = Via(ListHide, Planner.BuySource) },
        })
            Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sequence = [coal, invalid] }));
        Assert.Equal(previous, w.Track());
    }

    [GameDataFact]
    public void Goal_sources_can_change_enemies_for_one_drop_and_override_a_noncombat_default()
    {
        const string golbin = "MelvorBase:Golbin";
        using var saves = new SequenceSaves();
        void Load(int hour, int bones) => saves.Load(hour, 94, 40, 1000, 40, combatStats:
            FormatTests.CombatStatistics(new Dictionary<string, double> { [ListBone] = bones },
                new Dictionary<string, IReadOnlyDictionary<string, double>>()));
        Load(1, 200);
        var w = saves.View;
        WorldSequenceGoalDto Find(string source) => new("drops", Item: ListBone, Quantity: 2, Sources: Via(ListBone, source));
        var plan = Wait(w, w.Start(new("sequence", Sources: Via(ListBone, Planner.BuySource), FreeInputs: true,
            Sequence: [Find(WorldSources.Enemy(ListCow)), Find(WorldSources.Enemy(golbin)), Find("auto")])));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.Equal(Planner.BuySource, plan.Sources![ListBone].Key);
        Assert.Equal("auto", plan.Parts![2].Sources![ListBone].Key);
        Assert.Equal(WorldSources.Enemy(ListCow), plan.Stretches.First(s => s.GoalNumber == 1).RowId);
        Assert.Equal(WorldSources.Enemy(golbin), plan.Stretches.First(s => s.GoalNumber == 2).RowId);
        Assert.Contains("Magic Cow", saves.Seen(0, 1).Next);
        Load(2, 203);
        var next = saves.Seen(1, 2);
        Assert.Contains("Golbin", next.Next);
        Assert.Equal(WorldSources.Enemy(golbin), next.Sequence!.SourceOverrides![ListBone].Key);
        Assert.Equal(0, next.DropsDone);
        Load(3, 205);
        Assert.Equal(0, saves.Seen(2, 3).DropsDone);
        Load(4, 207);
        Assert.Equal("complete", saves.Seen(3, 3).Status);
    }

    [GameDataFact]
    public void Goal_sources_apply_only_the_chosen_plots_and_allow_other_goal_defaults()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Grown, seeds: 3, extraPlots: true);
        var w = saves.View;
        var defaults = ChooseCorn([Allotment1]);
        var local = ChooseCorn([Allotment2], Fertiliser);
        var req = new WorldPlanRequestDto("sequence", Sources: defaults.Sources, Farming: defaults.Farming,
            Sequence: [Have(Corn, 11) with { Sources = local.Sources, Farming = local.Farming }, Have(Corn, 100) with { Sources = Via(Corn, Planner.BuySource) }]);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.Contains("Allotment 1", plan.Sources![Corn].Name);
        Assert.Equal("Farming · Allotment 2 · Fertiliser", plan.Parts![0].Sources![Corn].Name);
        Assert.Equal("Plant Corn on Allotment 2 with Fertiliser", plan.Next!.What);
        Assert.Equal(plan.Next.What, saves.Seen(0).Next);
        Assert.Equal(1, Assert.Single(plan.Passive!).GoalNumber);
        Assert.Null(plan.Parts[0].Shopping);
        Assert.Equal(Corn, Assert.Single(plan.Parts[1].Shopping!).Item.Id);
    }

    [GameDataFact]
    public void Goal_sources_recheck_a_locked_override_and_keep_the_choices_after_the_blocked_goal()
    {
        using var saves = new SequenceSaves(trails: 49);
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", Sources: Via(Coal, ViaCoal), Sequence:
        [
            Work("astrology", Deedree, 2),
            Have(Coal, 10, true) with { Sources = Via(Coal, ViaDense) },
            Have(Coal, 65) with { Sources = Via(Coal, Planner.BuySource) },
            Have(Coal, 70),
        ]);
        var plan = Wait(w, w.Start(req));
        Assert.False(plan.Reached);
        Assert.True(plan.Tracking);
        Assert.False(plan.Parts![1].Sources![Coal].Available);
        Assert.Equal(Planner.BuySource, plan.Parts[2].Sources![Coal].Key);
        Assert.Contains("earlier", plan.Parts[2].OutOfReach);
        saves.Load(1, 94, 40, 1000, 42, 49);
        Assert.Equal("waiting for source", saves.Seen(1, 2).Status);
        saves.Load(2, 94, 44, 1004, 42, 50);
        var open = saves.Seen(2, 2);
        Assert.Equal(4, open.Production!.Done);
        Assert.Contains("Dense Coal", open.Next);
        saves.Load(3, 94, 50, 1010, 42);
        Assert.Equal(15, Assert.Single(saves.Seen(3, 3).Shopping!).Quantity);
        saves.Load(4, 94, 65, 1025, 42);
        var regular = saves.Seen(4, 4);
        Assert.Null(regular.Shopping);
        Assert.Contains("Coal", regular.Next);
        Assert.DoesNotContain("Dense", regular.Next);
    }
}
