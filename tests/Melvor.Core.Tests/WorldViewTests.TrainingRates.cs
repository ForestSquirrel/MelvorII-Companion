using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Fastest_xp_uses_the_selected_activities_and_includes_required_smithing()
    {
        const string sword = "MelvorBase:SteelSword";
        using var watch = SyntheticPlanner(out _, ListSave(50, new() { [Steel] = 10000 }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("goal", "smithing", 51, Rows: [Steel, sword], FastestXp: true);
        var bank = Wait(w, w.Start(req));
        Assert.True(bank.Reached && bank.Tracking, bank.OutOfReach);
        Assert.True(bank.LevelChoice!.FastestXp);
        Assert.Equal(2, bank.LevelChoice.Rows.Count);
        Assert.Equal(sword, Assert.Single(bank.BestWays).Id);
        Assert.DoesNotContain(bank.Stretches, t => t.RowId == Steel);
        var scratch = Wait(w, w.Start(req with { FromScratch = true }));
        Assert.True(scratch.Reached && scratch.Tracking, scratch.OutOfReach);
        Assert.True(scratch.BestHours > bank.BestHours);
        Assert.True(scratch.LevelChoice!.FromScratch && scratch.LevelChoice.FastestXp);
        Assert.Equal(scratch.LevelChoice, w.Track().LevelChoice);
        Assert.Equal(scratch.BestHours!.Value, w.Track().PlanHours!.Value, 7);
        Assert.Contains(scratch.Stretches, s => s.RowId == Steel && s.Production is { Main: false });
        Assert.Contains(scratch.Stretches, s => s.RowId == sword && s.Production is { Main: true });
        double xp = scratch.Stretches.Where(s => s.RowId is Steel or sword).Sum(s => (s.To - s.From) * s.XpPerHour);
        Assert.Equal(ExperienceTable.XpForLevel(51) - ExperienceTable.XpForLevel(50), xp, 6);
        var free = Wait(w, w.Start(req with { FromScratch = true, FreeInputs = true }));
        Assert.True(free.Reached && free.Tracking, free.OutOfReach);
        Assert.Equal(bank.BestHours, free.BestHours);
        Assert.DoesNotContain(free.Stretches, s => s.RowId == Steel);
    }

    [GameDataFact]
    public void Fastest_xp_survives_list_handoffs_and_actual_level_changes()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var list = Wait(w, w.Start(new("sequence", Sequence:
            [Work("astrology", Deedree, 2), Level("mining", 96) with { FastestXp = true }, Level("smithing", 81)])));
        Assert.True(list.Reached && list.Tracking, list.OutOfReach);
        Assert.True(list.Parts![1].LevelChoice!.FastestXp);
        Assert.Empty(list.Parts[1].LevelChoice!.Rows);
        Assert.Null(list.Parts![2].LevelChoice);
        var start = saves.Seen(0, 1);
        Assert.Null(start.LevelChoice);
        Assert.True(start.Sequence!.Goals[1].LevelChoice!.FastestXp);
        saves.Load(1, 94, 40, 1000, 42);
        var mining = saves.Seen(1, 2);
        Assert.True(mining.LevelChoice!.FastestXp);
        Assert.Equal(list.Parts[1].Hours!.Value, mining.PlanHours!.Value, 7);
        saves.Load(500, 95, 55, 1015, 42);
        var closer = saves.Seen(2, 2);
        Assert.True(closer.Replanned);
        Assert.True(closer.LevelChoice!.FastestXp);
        Assert.True(closer.PlanHours < mining.PlanHours);
        saves.Load(501, 97, 40, 1015, 42);
        Assert.Null(saves.Seen(3, 3).LevelChoice);
        var legacy = Wait(w, w.Start(new("goal", "mining", 98, FastestXp: true, Then: [new("smithing", 81)])));
        Assert.True(legacy.Tracking);
        Assert.True(legacy.Parts![0].LevelChoice!.FastestXp);
        Assert.True(w.Track().LevelList!.Goals[0].LevelChoice!.FastestXp);
        Assert.Null(w.Track().LevelList!.Goals[1].LevelChoice);
    }

    [GameDataFact]
    public void Fastest_xp_rejects_non_level_or_combat_goals_and_preserves_a_running_tracker()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("goal", "mining", 95);
        var first = Wait(w, w.Start(req));
        Assert.True(first.Reached && first.Tracking, first.OutOfReach);
        var before = w.Track();
        Assert.Null(before.LevelChoice);
        foreach (var invalid in new[]
        {
            req with { FastestXp = true, Skill = "attack" },
            new WorldPlanRequestDto("item", Item: Coal, Quantity: 10, FastestXp: true),
            new("sequence", Sequence: [Have(Coal, 10), Work("mining", Coal, 2) with { FastestXp = true }]),
            new("sequence", Sequence: [Have(Coal, 10), Level("magic", 97) with { FastestXp = true }]),
        })
            Assert.Throws<InvalidOperationException>(() => w.Start(invalid));
        var blocked = Wait(w, w.Start(new("sequence", Sequence:
            [Have(Coal, 500), Level("mining", 95) with { FastestXp = true }], Blacklist: [Coal])));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.True(blocked.Parts![1].LevelChoice!.FastestXp);
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void Fastest_xp_explains_a_missing_drop_without_changing_the_activity_or_tracker()
    {
        using var watch = SyntheticPlanner(out _, ListSave(86));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("goal", "cooking", 87, FastestXp: true, Rows: ["MelvorBase:PumpkinPie"]);
        var free = Wait(w, w.Start(req with { FreeInputs = true }));
        Assert.True(free.Reached && free.Tracking, free.OutOfReach);
        var before = w.Track();
        var blocked = Wait(w, w.Start(req));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Contains("Pumpkin Pie", blocked.OutOfReach);
        Assert.Contains("Fight for supplies", blocked.OutOfReach);
        Assert.True(blocked.LevelChoice!.FastestXp);
        Assert.Equal(before, w.Track());
    }
}
