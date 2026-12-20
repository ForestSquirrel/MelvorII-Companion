using System.Text.Json;
using Melvor.Host;
using Xunit;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>The "Next steps" engine API (EVENT_WORLD_MODEL Phase 8) on the live save.</summary>
public class WorldViewTests(ITestOutputHelper output)
{
    private static (WorldView View, SaveWatcher Watch) Setup(string? driftLog = null)
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        var view = new ItemView(lk, watch);
        var enemies = new EnemyView(lk, view);
        var calc = new CalcView(lk, watch);
        view.Calc = calc;
        var combat = new CombatView(lk, enemies, watch);
        var sim = new SimView(lk, watch, combat, enemies) { Calc = calc };
        var planner = new PlannerView(lk, watch, calc, view, sim, new MasteryView(lk, watch, enemies), combat);
        return (new WorldView(lk, watch, calc, planner, driftLog), watch);
    }

    private static WorldPlanResultDto Wait(WorldView w, JobStatusDto<WorldPlanResultDto> s)
    {
        var end = DateTime.UtcNow.AddMinutes(2);
        while (!s.Finished && DateTime.UtcNow < end)
        {
            Thread.Sleep(100);
            s = w.Status(s.JobId)!;
        }
        Assert.True(s.Finished, "job did not finish in 2 min");
        Assert.Null(s.Error);
        return s.Result!;
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    [SaveFact]
    public void Goal_plan_answers_next_why_alternatives_and_confidence_and_starts_tracking()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        int level = Melvor.Core.Saves.ExperienceTable.LevelFromXp(new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Live!.Xp["MelvorBase:Thieving"].Value,
            Melvor.Calc.Planning.Planner.LevelCap);
        var r = Wait(w, w.Start(new WorldPlanRequestDto("goal", "thieving", Math.Min(level + 3, 120), Luck: "Cautious")));
        output.WriteLine(JsonSerializer.Serialize(r with { Stretches = r.Stretches.Take(4).ToList() }, Json));
        Assert.True(r.Reached, r.OutOfReach);
        Assert.NotNull(r.Next);
        Assert.True(r.BestHours <= r.BaselineHours + 1e-9);
        Assert.NotEmpty(r.BestWays);
        Assert.NotNull(r.Confidence);
        Assert.True(r.Confidence!.AtLuckHours >= r.Confidence.MedianHours - 1e-9);
        Assert.True(r.Tracking);
        var t = w.Track();
        Assert.True(t.Tracking);
        Assert.Equal(r.Next!.What, t.Next);
        w.StopTracking();
        Assert.False(w.Track().Tracking);
    }

    [SaveFact]
    public void Advance_plan_ranks_skills_on_reference_goals()
    {
        var (w, watch) = Setup();
        using var _ = watch;
        var goals = w.Goals();
        Assert.NotEmpty(goals);
        var r = Wait(w, w.Start(new WorldPlanRequestDto("advance", Hours: 3)));
        output.WriteLine($"{r.ReferenceGoals!.Count} goals, best {r.SkillName}: saves {r.BestHours:F2} h, next {r.Next?.What}; {r.SearchMs / 1000:F1} s");
        foreach (var s in r.Skills!) output.WriteLine($"  {s.SkillName,-14} {s.SavedHours,6:F2} h  next {s.Next}");
        Assert.NotNull(r.Skill);
        Assert.Equal(r.Skills![0].Skill, r.Skill);
        // The chosen skill's plan is the one followed.
        Assert.True(r.Tracking);
        Assert.Equal(r.Skill, w.Track().Skill);
        // Edited goals: only Woodcutting, 3 levels up.
        var wc = goals.First(g => g.Skill == "woodcutting");
        var only = Wait(w, w.Start(new WorldPlanRequestDto("advance", Hours: 3, Goals: [new WorldRefGoalDto("woodcutting", Math.Floor(wc.Level) - 4)])));
        Assert.Single(only.ReferenceGoals!);
        Assert.Equal("woodcutting", only.Skill);
    }
}
