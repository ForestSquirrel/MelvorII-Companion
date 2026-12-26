using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private static WorldSequenceGoalDto Have(string id, int quantity, bool gain = false) =>
        new("item", Item: id, Quantity: quantity, FromScratch: gain);

    private static WorldSequenceGoalDto Work(string skill, string id, int count, bool scratch = false) =>
        new("actions", skill, Rows: [id], Count: count, FromScratch: scratch);

    private static WorldSequenceGoalDto Level(string skill, int level) => new("goal", skill, level);

    [GameDataFact]
    public void Mixed_lists_use_earlier_outputs_once_and_release_stock_between_goals()
    {
        using var watch = SyntheticPlanner(out _, ListSave(50, new() { [IronOre] = 50, [Coal] = 50 }));
        var (w, _) = Setup(out _, source: watch);
        var request = new WorldPlanRequestDto("sequence", Sequence:
        [
            Have(Coal, 50), Level("mining", 50), Work("mining", Coal, 5, scratch: true),
            Have(Coal, 55), Work("smithing", Steel, 3), Have(Steel, 3), Have(Coal, 60), Level("smithing", 51),
        ], Sources: Via(Coal, WorldSources.Row("mining", Coal)));
        var r = Wait(w, w.Start(request));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal("sequence", r.Mode);
        var parts = r.Parts!;
        Assert.Equal(8, parts.Count);
        foreach (int i in new[] { 0, 1, 3, 5 }) Assert.Equal(0, parts[i].Hours);
        foreach (int i in new[] { 2, 4, 6, 7 }) Assert.True(parts[i].Hours > 0);
        Assert.Equal(parts.Sum(p => p.Hours!.Value), r.BestHours!.Value, 8);
        for (int i = 1; i < parts.Count; i++)
            Assert.Equal(parts[i - 1].StartHours + parts[i - 1].Hours!.Value, parts[i].StartHours, 8);
        Assert.Equal(5, Assert.Single(r.Stretches, s => s.GoalNumber == 3).Production!.Actions);
        var smelt = Assert.Single(r.Stretches, s => s.GoalNumber == 5);
        Assert.Equal(Steel, smelt.RowId);
        Assert.Equal(3, smelt.Production!.Actions);
        Assert.True(parts[3].Production!.Done > parts[6].Production!.Done);
        Assert.All(r.Stretches.Where(s => s.GoalNumber == 7), s => Assert.Equal(Coal, s.RowId));
        var training = r.Stretches.Where(s => s.GoalNumber == 8 && s.Production?.Main == true).ToArray();
        Assert.Contains(training, s => s.Production!.Supplies.Count > 0);
        Assert.Contains(training, s => s.Production!.Products.Count > 0);
        double gained = training.Append(smelt).Sum(s => (s.To - s.From) * s.XpPerHour);
        Assert.Equal(ExperienceTable.XpForLevel(51) - ExperienceTable.XpForLevel(50), gained, 6);
        Assert.True(r.Stretches.Zip(r.Stretches.Skip(1)).All(p => p.First.To <= p.Second.From + 1e-8));
        Assert.Equal(3, w.Track().Sequence!.Position);
        Assert.Equal(parts[2].Hours, w.Track().PlanHours);
        Assert.Equal(parts[2].Production, w.Track().Production);
        Assert.NotEqual("done", r.Next!.Kind);
        var original = w.Track();
        var done = Wait(w, w.Start(request with { Sequence = [Have(Coal, 50), Level("mining", 50)] }));
        Assert.True(done.Reached);
        Assert.False(done.Tracking);
        Assert.Equal(0, done.BestHours);
        Assert.Equal(original, w.Track());
        Assert.DoesNotContain("Infinity", JsonSerializer.Serialize(r, JsonSerializerOptions.Web));
    }

    [GameDataFact]
    public void Mixed_lists_charge_every_relative_goal_and_apply_reserves_and_sources_to_each_step()
    {
        using var watch = SyntheticPlanner(out _, MiningSave(50, coal: 80));
        var (w, _) = Setup(out _, source: watch);
        string dense = "row:mining/MelvorBase:DenseCoal";
        var req = new WorldPlanRequestDto("sequence", Keep: new Dictionary<string, long> { [Coal] = 80 },
            Sources: Via(Coal, dense), Sequence:
            [Have(Coal, 80), Work("smithing", Steel, 3), Have(Coal, 7, true), Have(Coal, 7, true), Work("mining", Coal, 3)]);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.Equal(80, plan.ReservedBank![Coal]);
        Assert.Equal(80, w.Track().ReservedBank![Coal]);
        Assert.Equal(2, w.Track().Sequence!.Position);
        Assert.Equal(dense, plan.Sources![Coal].Key);
        Assert.Equal(0, plan.Parts![0].Hours);
        Assert.Contains(plan.Stretches, t => t.GoalNumber == 2 && t.RowId == "MelvorBase:DenseCoal");
        foreach (int n in new[] { 3, 4 })
        {
            Assert.Equal("MelvorBase:DenseCoal", Assert.Single(plan.Stretches, t => t.GoalNumber == n).RowId);
            Assert.Equal(0, plan.Parts[n - 1].Production!.Done);
            Assert.True(plan.Parts[n - 1].Hours > 0);
        }
        // A selected action is an explicit objective, even when the supply choice differs.
        Assert.Equal(Coal, Assert.Single(plan.Stretches, t => t.GoalNumber == 5).RowId);
    }

    [GameDataFact]
    public void Mixed_lists_validate_all_goals_before_changing_following()
    {
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out _, source: watch);
        var first = Work("mining", Coal, 5);
        var req = new WorldPlanRequestDto("sequence", FreeInputs: true, Sequence: [first, Have(Coal, 5)]);
        Assert.True(Wait(w, w.Start(req)).Tracking);
        var before = w.Track();
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sequence = [] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Then = [new("mining", 80)] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Mode = null! }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Mode = "actions" }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Skill = "mining" }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Item = Coal, Quantity = 10 }));
        Assert.Throws<InvalidOperationException>(() => w.Start(new("goal", "mining", 80, Then: [null!])));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with
        {
            Sequence = [first, Level("prayer", 80)], Loadout = new("none", "none", true),
        }));
        foreach (var invalid in new WorldSequenceGoalDto[] { Level("mining", 121), Level("unknown", 10), Have(Coal, 0),
            first with { Quantity = 1 }, Have(Coal, 5) with { Rows = [Coal] }, Level("mining", 80) with { Count = 5 },
            Level("mining", 80) with { FromScratch = true }, null!, new(null!),
            Have("unknown", 5), Work("mining", "", 4), Work("attack", Coal, 1), new("kills"), new("task"), new("sequence") })
            Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sequence = [first, invalid] }));
        // A locked earlier source cannot mask an invalid activity. Even
        // the labels for skipped goals are checked before adopting a plan.
        var bad = w.Start(req with
        {
            Sequence = [first, Have(Coal, 5, true), Work("mining", "missing", 2)], Blacklist = [Coal],
        });
        Assert.True(SpinWait.SpinUntil(() => w.Status(bad.JobId)!.Finished, TimeSpan.FromSeconds(20)));
        Assert.Contains("missing", w.Status(bad.JobId)!.Error);
        Assert.Equal(before, w.Track());
    }

    private const string Deedree = "MelvorBase:Deedree";

    // Feed the watcher explicit snapshots. The save records constellation
    // studies per row, bank finds over the character's lifetime and courses
    // per course ID. Each is independent of the current bank contents.
    private sealed class SequenceSaves : IDisposable
    {
        private readonly Guid _id = Guid.NewGuid();
        private readonly string _path = Path.GetTempFileName();
        private readonly SaveWatcher _watch;
        public WorldView View { get; }

        public SequenceSaves(int trails = 50)
        {
            _watch = new SaveWatcher(() => _path);
            Load(0, 94, 40, 1000, 40, trails);
            (View, _) = Setup(out _, source: _watch);
        }

        public void Load(int hour, int mining, int coal, int found, int studies, int trails = 50, int steel = 0)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddHours(hour);
            var entities = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>();
            foreach (var (skill, level) in new[] { ("Mining", mining), ("Smithing", 80), ("Astrology", 80), ("Agility", 80),
                ("Woodcutting", 8), ("Farming", 6) })
            {
                var parts = new Dictionary<string, byte[]> { ["Experience"] = BitConverter.GetBytes(ExperienceTable.XpForLevel(level)) };
                if (skill == "Astrology")
                    parts["Statistics"] = FormatTests.KeyedStatistics("MelvorBase:AstrologyTimesConstellationStudied",
                        new Dictionary<string, double> { [Deedree] = studies }, constellation: true);
                if (skill == "Agility")
                    parts["Statistics"] = FormatTests.KeyedStatistics("MelvorBase:AgilityCourseCompleted",
                        new Dictionary<string, double> { ["MelvorBase:DenseCaveTrail"] = trails });
                entities["MelvorBase:" + skill] = parts;
            }
            var bank = new Dictionary<string, int> { [Coal] = coal, [IronOre] = 40 };
            if (steel > 0) bank[Steel] = steel;
            File.WriteAllBytes(_path, FormatTests.SyntheticSave(version: 34, character: _id, timestamp: time,
                bankItems: bank, components: entities,
                found: new Dictionary<string, double> { [Coal] = found },
                opened: new Dictionary<string, double> { ["MelvorBase:BirdNest"] = 10 + hour }));
            File.SetLastWriteTimeUtc(_path, time);
            _watch.Poll();
            Assert.Null(_watch.Error);
        }

        public WorldTrackDto Seen(int saves, int position)
        {
            Assert.True(SpinWait.SpinUntil(() => View.Track().Saves == saves, TimeSpan.FromSeconds(20)),
                $"Expected save {saves}. Last report was {View.Track().Status} after {View.Track().Saves} saves.");
            var t = View.Track();
            Assert.True(t.Tracking);
            Assert.Null(t.LevelList);
            Assert.Equal(position, t.Sequence!.Position);
            return t;
        }

        public void Dispose()
        {
            _watch.Dispose();
            File.Delete(_path);
        }
    }

    [GameDataFact]
    public void Mixed_lists_use_actual_progress_at_handoff_and_count_what_was_spent()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        string[] rows = [Deedree];
        WorldSequenceGoalDto[] goals =
        [
            Have(Coal, 30), Level("mining", 95), Have(Coal, 60), new("actions", "astrology", Rows: rows, Count: 3),
            Have(Coal, 5, true), Work("smithing", Steel, 2), Level("mining", 96),
        ];
        var req = new WorldPlanRequestDto("sequence", Sequence: goals, Sources: Via(Coal, WorldSources.Row("mining", Coal)),
            Keep: new Dictionary<string, long> { [Coal] = 10 });
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(0, plan.Parts![0].Hours);
        Assert.Equal("mining", saves.Seen(0, 2).Skill);
        // Caller changes cannot modify the plan that is being followed.
        rows[0] = "unknown";
        goals[4] = Have(Coal, 100000);
        saves.Load(500, 95, 70, 1040, 75);
        var studies = saves.Seen(1, 4);
        Assert.Equal(0, studies.Production!.Done);
        Assert.Equal(3, studies.Production.Target);
        Assert.True(studies.Replanned && studies.Switched);
        Assert.Equal(0, studies.AheadHours);
        Assert.Equal(10, studies.ReservedBank![Coal]);
        saves.Load(501, 95, 70, 1040, 77);
        Assert.Equal(2, saves.Seen(2, 4).Production!.Done);
        saves.Load(502, 95, 70, 1045, 78);
        var gain = saves.Seen(3, 5);
        Assert.True(gain.Production!.FromScratch);
        Assert.Equal(0, gain.Production.Done);
        Assert.Equal(5, gain.Production.Target);
        // Spend the new Coal. The lifetime counter still advances.
        saves.Load(503, 95, 69, 1048, 78);
        Assert.Equal(3, saves.Seen(4, 5).Production!.Done);
        saves.Load(504, 95, 68, 1050, 78);
        var smith = saves.Seen(5, 6);
        Assert.Equal("smithing", smith.Skill);
        Assert.Equal(2, smith.Production!.Target);
        Assert.Equal(5, smith.Sequence!.Goals[4].Production!.Done);
        // The from-scratch restriction no longer hides the existing ingredients.
        var alone = Wait(w, w.Start(new("actions", "smithing", Rows: [Steel], Count: 2, Keep: req.Keep)));
        Assert.Equal(alone.BestHours, smith.PlanHours);
    }

    [GameDataFact]
    public void Mixed_lists_wait_for_a_source_after_a_reachable_goal_and_resume_from_the_unlock()
    {
        using var saves = new SequenceSaves(trails: 49);
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", FreeInputs: true, Sequence:
            [Work("astrology", Deedree, 2), Have(Coal, 10, true), Level("mining", 95)],
            Sources: Via(Coal, "row:mining/MelvorBase:DenseCoal"));
        var route = Wait(w, w.Start(req));
        Assert.False(route.Reached);
        Assert.True(route.Tracking);
        Assert.Null(route.BestHours);
        Assert.Null(route.Parts![1].Hours);
        Assert.Contains("earlier", route.Parts[2].OutOfReach);
        Assert.Equal(0, saves.Seen(0, 1).Production!.Done);
        saves.Load(1, 94, 40, 1000, 42, 49);
        var blocked = saves.Seen(1, 2);
        Assert.Equal("waiting for source", blocked.Status);
        Assert.Null(blocked.PlanHours);
        Assert.NotEmpty(blocked.Why!);
        saves.Load(2, 94, 40, 1003, 42, 49);
        Assert.Equal(3, saves.Seen(2, 2).Production!.Done);
        saves.Load(3, 94, 41, 1004, 42, 50);
        var enabled = saves.Seen(3, 2);
        Assert.Contains("Dense Coal", enabled.Next);
        Assert.Equal(4, enabled.Production!.Done);
        Assert.Equal(10, enabled.Production.Target);
        Assert.True(enabled.PlanHours > 0);
        saves.Load(4, 94, 45, 1009, 42, 50);
        Assert.Equal(9, saves.Seen(4, 2).Production!.Done);
        saves.Load(5, 96, 45, 1010, 42, 50);
        var final = saves.Seen(5, 3);
        Assert.Equal("complete", final.Status);
        Assert.Equal(0, final.PlanHours);
        Assert.Equal(10, final.Sequence!.Goals[1].Production!.Done);
        Assert.Equal(96, final.Sequence.Goals[2].Level);
    }

    [GameDataFact]
    public void Mixed_lists_finish_from_saved_items_even_when_the_selected_source_stays_locked()
    {
        foreach (bool gain in new[] { false, true })
        {
            using var saves = new SequenceSaves(trails: 49);
            var w = saves.View;
            int target = gain ? 10 : 50;
            var req = new WorldPlanRequestDto("sequence", FreeInputs: true, Sequence:
                [Work("astrology", Deedree, 2), Have(Coal, target, gain), Level("mining", 95)],
                Sources: Via(Coal, "row:mining/MelvorBase:DenseCoal"));
            var route = Wait(w, w.Start(req));
            Assert.False(route.Reached);
            Assert.True(route.Tracking);
            saves.Load(1, 94, 40, 1000, 42, 49);
            var waiting = saves.Seen(1, 2);
            Assert.Equal("waiting for source", waiting.Status);
            Assert.Equal(gain ? 0 : 40, waiting.Production!.Done);
            saves.Load(2, 95, gain ? 40 : 50, 1010, 42, 49);
            var final = saves.Seen(2, 3);
            Assert.Equal("complete", final.Status);
            Assert.Equal(0, final.PlanHours);
            Assert.Null(final.Next);
            Assert.Null(final.Why);
            Assert.Equal(target, final.Production!.Done);
            Assert.Equal(target, final.Sequence!.Goals[1].Production!.Done);
            Assert.Equal(95, final.Sequence.Goals[2].Level);
        }
    }
}
