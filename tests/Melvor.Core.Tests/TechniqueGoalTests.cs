// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class TechniqueGoalTests
{
    private const string Key = "agility";
    private static readonly WorldSnapshot Start = new() { Time = DateTime.UnixEpoch };
    private static readonly LoopOptions Loop = new() { WholeActions = true, Suppliers = ["cooking"] };

    private static PlanRow Row(string id, double actions) =>
        new(id, id, true, 1, 0, actions, new Dictionary<string, double>(), new Dictionary<string, double>());

    private sealed class Courses(Func<WorldSnapshot, IReadOnlyList<PlanRow>> paths) : IWorldRates
    {
        public string? SkillEntity(string key) => key == Key ? "MelvorBase:Agility" : "MelvorBase:Cooking";
        public int TechniqueCap(string id) => 40;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == Key ? paths(w)
            : [Row("meal", 20) with { Gives = new Dictionary<string, double> { ["food"] = 20 } }];
    }

    [Fact]
    public void A_technique_goal_ranks_by_its_own_xp_and_keeps_all_the_xp_from_the_last_run()
    {
        const string main = "climb", other = "jump";
        var rates = new Courses(_ => [Row("unrelated", 100), Row("quick", 40) with
        {
            Progress = new Dictionary<string, double> { [main] = 40, [other] = 400 },
        }, Row("useful", 10) with
        {
            Progress = new Dictionary<string, double> { [main] = 120, [other] = 30 },
        }]);
        double target = MoreProgressReader.TechniqueXpFor(2);
        var goal = new WorldGoal.Technique(main, target);
        var world = Start with { Techniques = Start.Techniques.Add(main, new Flow(target - 24.25)) };
        var policy = new ProductionPolicy(technique: goal);
        Assert.Equal(["quick", "useful"], goal.Rows(rates, world, Key).Select(r => r.RowId));
        var run = EventLoop.Run(world, rates, Key, goal, policy, Loop);
        Assert.True(run.Reached);
        var step = Assert.Single(run.Merged());
        Assert.Equal("useful", step.RowId);
        Assert.Equal(3, step.Actions, 8);
        Assert.Null(step.TaskProgress);
        Assert.Equal(36, step.TechniqueCredit![main], 8);
        Assert.Equal(9, step.TechniqueCredit[other], 8);
        Assert.Equal(target + 11.75, run.End.Techniques[main].Value, 8);
        Assert.Equal(9, run.End.Techniques[other].Value, 8);
    }

    [Fact]
    public void A_technique_goal_only_orders_food_until_the_next_level_can_remove_the_cost()
    {
        const string id = "climb";
        double safe = MoreProgressReader.TechniqueXpFor(2);
        var rates = new Courses(w => [Row("path", 10) with
        {
            Progress = new Dictionary<string, double> { [id] = 100 },
            Costs = w.Techniques[id].Value < safe ? new Dictionary<string, double> { ["food"] = 10 }
                : new Dictionary<string, double>(),
        }]);
        var goal = new WorldGoal.Technique(id, MoreProgressReader.TechniqueXpFor(3));
        var world = Start with { Techniques = Start.Techniques.Add(id, new Flow(safe - 20)) };
        var run = EventLoop.Run(world, rates, Key, goal, new ProductionPolicy(technique: goal), Loop);
        Assert.True(run.Reached);
        Assert.Equal(2, run.Stretches.Where(s => s.Skill == "cooking").Sum(s => s.Actions), 8);
        Assert.Equal(2, run.Stretches.Sum(s => s.Costs.GetValueOrDefault("food")), 8);
        Assert.Equal(0, run.End.Stock("food"), 8);
        Assert.True(run.End.Techniques[id].Value >= goal.Total);
    }
}
