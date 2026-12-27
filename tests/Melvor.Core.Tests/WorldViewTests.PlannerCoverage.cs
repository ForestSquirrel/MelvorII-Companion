// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Following_advances_through_all_seven_planner_goal_kinds_on_observed_progress()
    {
        const string climb = "MelvorBase:Climbing";
        double goalXp = MoreProgressReader.TechniqueXpFor(30);
        using var saves = new SequenceSaves();
        void Load(int hour, int mining, int studies, int coal, double xp, int cows = 13, int goblins = 2, double? attackXp = null)
        {
            var stats = FormatTests.CombatStatistics(new Dictionary<string, double>(),
                new Dictionary<string, IReadOnlyDictionary<string, double>>
                {
                    ["MelvorBase:CombatEnemyKilled"] = new Dictionary<string, double>
                        { [ListCow] = cows, [GroupGolbin] = goblins },
                });
            saves.Load(hour, mining, coal, 1000 + coal, studies, techniques: new Dictionary<string, double> { [climb] = xp },
                combatStats: stats, attackXp: attackXp);
        }

        Load(1, 39, 40, 40, 223207.75);
        var w = saves.View;
        var request = new WorldPlanRequestDto("sequence", FreeInputs: true, Loadout: new("none", "none", true),
            Sequence:
            [
                Level("mining", 40) with { Rows = [IronOre], FastestXp = true },
                Work("astrology", Deedree, 2),
                Have(Coal, 50) with { Sources = Via(Coal, WorldSources.Row("mining", Coal)) },
                new("technique", Technique: climb, TargetLevel: 30), Note("Check gear"),
                new("kills", Enemies: [GroupGolbin, ListCow], Count: 2), Level("attack", 96),
            ]);
        var plan = Wait(w, w.Start(request));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        var parts = plan.Parts!;
        Assert.Equal(7, parts.Count);
        Assert.All(parts, p => Assert.True(p.Reached, p.OutOfReach));
        Assert.Equal(parts.Sum(p => p.Hours!.Value), plan.BestHours!.Value, 8);
        Assert.Equal(parts.Sum(p => p.BaselineHours!.Value), plan.BaselineHours!.Value, 8);
        Assert.Equal(0, parts[4].Hours);
        Assert.All(new[] { 1, 2, 3, 4, 6, 7 }, i =>
        {
            Assert.True(parts[i - 1].Hours > 0);
            Assert.Contains(plan.Stretches, s => s.GoalNumber == i);
        });
        var start = saves.Seen(0, 1);
        Assert.True(start.LevelChoice!.FastestXp);
        Assert.Equal(7, start.Sequence!.Goals.Count);
        Assert.Equal(parts[0].Hours!.Value, start.PlanHours!.Value, 8);

        // A long gap cannot start relative counts early or complete an absolute target.
        Load(500, 39, 50, 45, goalXp - .25);
        Assert.Equal(0, saves.Seen(1, 1).Sequence!.Goals[1].Production!.Done);
        Load(501, 40, 55, 45, goalXp - .25);
        Assert.Equal(0, saves.Seen(2, 2).Production!.Done);
        Load(502, 40, 57, 48, goalXp - .25);
        Assert.Equal(48, saves.Seen(3, 3).Production!.Done);
        Load(503, 40, 57, 50, goalXp - .25);
        Assert.Equal(goalXp - .25, saves.Seen(4, 4).Production!.Done);
        Load(504, 40, 57, 50, goalXp);
        var note = saves.Seen(5, 5);
        Assert.Equal("Check gear", note.Next);

        // Each enemy's counter starts when the player checks off the note.
        Load(505, 40, 57, 50, goalXp, 20, 10);
        Assert.Equal(note.NoteId, saves.Seen(6, 5).NoteId);
        var fights = w.CompleteNote(note.NoteId!.Value);
        Assert.Equal(fights, saves.Seen(6, 6));
        Assert.Equal(new WorldCombatProgressDto("kills", 2, 0), fights.Combat);
        Load(506, 40, 57, 50, goalXp, 21, 10);
        Assert.Equal(1, saves.Seen(7, 6).KillsDone);
        Load(507, 40, 57, 50, goalXp, 21, 11);
        var training = saves.Seen(8, 7);
        Assert.Equal(2, training.Sequence!.Goals[5].Combat!.Done);
        Assert.Equal("attack", training.Skill);
        Assert.Equal(96, training.TargetLevel);
        Assert.True(training.PlanHours > 0);
        Assert.NotNull(training.CombatStep);
        Assert.Contains(plan.Stretches, s => s.GoalNumber == 7 && s.Fight is not null);

        // A long training plan can open with an upgrade. Close to the
        // target it should go straight to a fight, then stop at the level.
        double finish = ExperienceTable.XpForLevel(96);
        Load(508, 40, 57, 50, goalXp, 21, 11, finish - 10);
        var last = saves.Seen(9, 7);
        Assert.NotNull(last.CombatFight);
        Assert.True(last.PlanHours < training.PlanHours);
        Load(509, 40, 57, 50, goalXp, 21, 11, finish);
        Assert.Equal("complete", saves.Seen(10, 7).Status);
    }
}
