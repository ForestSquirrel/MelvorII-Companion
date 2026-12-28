// SPDX-License-Identifier: MIT
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Guild_rank_goals_share_actions_and_carry_earned_points_into_later_goals()
    {
        const string rank = "MelvorBase:ApprenticeWoodcutter";
        using var watch = SyntheticPlanner(out _, ListSave(66));
        var (w, _) = Setup(out _, source: watch);
        var goal = new WorldSequenceGoalDto("guildrank", "woodcutting", RankId: rank);
        var plan = Wait(w, w.Start(new("sequence", Sequence: [goal, goal,
            goal with { RankId = "MelvorBase:JourneymanWoodcutter" }], QuickPlan: true)));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.DoesNotContain("MelvorBase:", plan.Next!.Until);
        var parts = plan.Parts!;
        var start = parts[0].Production!;
        Assert.Equal(6, start.Done);
        Assert.Equal(21, start.Target);
        Assert.Equal(0, parts[1].Hours);
        Assert.True(parts[2].Hours > 0);
        var rows = plan.Stretches.Where(s => s.GoalNumber == 1).ToList();
        Assert.Contains(rows, s => s.RankCredits?.Count > 1);
        Assert.Single(rows, s => s.RowId == "guild:" + rank);
        var earned = rows.SelectMany(s => s.RankCredits ?? []).Sum(t => t.Points);
        Assert.Equal(start.Done + earned, parts[2].Production!.Done);
        var tasks = plan.Stretches.SelectMany(s => s.RankCredits ?? []).Select(t => t.TaskId).ToList();
        Assert.Equal(tasks.Count, tasks.Distinct().Count());
        Assert.Equal(rank, w.Track().Production!.RankId);
        Assert.Throws<InvalidOperationException>(() => w.Start(new("sequence", Sequence: [goal with { Skill = "agility" }])));
        Assert.Equal(rank, w.Track().Production!.RankId);
    }

    [GameDataFact]
    public void Guild_rank_tracking_advances_from_saved_techniques_even_on_a_different_route()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        const string rank = "MelvorBase:ApprenticeRunner";
        var plan = Wait(w, w.Start(new("sequence", Sequence: [
            new("guildrank", "agility", RankId: rank), new("note", Text: "Check rewards")], QuickPlan: true)));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Contains(plan.Stretches, s => s.RankCredits?.Count > 0);
        Assert.Equal(rank, saves.Seen(0, 1).Production!.RankId);
        saves.Load(1, 94, 40, 1000, 40, techniques: new Dictionary<string, double> { ["MelvorBase:Climbing"] = MoreProgressReader.TechniqueXpFor(5) });
        var partial = saves.Seen(1, 1);
        Assert.Equal(plan.Parts![0].Production!.Done + 1, partial.Production!.Done);
        Assert.True(partial.PlanHours > 0);
        saves.Load(2, 94, 40, 1000, 40, techniques: new Dictionary<string, double>
        {
            ["MelvorBase:Climbing"] = 500000, ["MelvorBase:Balancing"] = 500000,
            ["MelvorBase:Jumping"] = 500000, ["MelvorBase:Evading"] = 500000,
        });
        var next = saves.Seen(2, 2);
        Assert.True(next.Sequence!.Goals[0].Production!.Done >= 14);
    }
}
