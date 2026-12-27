// SPDX-License-Identifier: MIT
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

    // These synthetic saves start at the exact level boundary. Include XP
    // earned by suppliers and earlier goals, then require exactly the first
    // completed craft that reaches the target.
    private static void CheckSmithingLevel(IEnumerable<WorldStretchDto> steps)
    {
        var crafts = steps.ToList();
        Assert.All(crafts, step =>
        {
            double count = step.Production!.Actions;
            Assert.True(count >= 1);
            Assert.Equal(Math.Round(count), count, 8);
        });
        double Earned(WorldStretchDto s) => (s.To - s.From) * s.XpPerHour;
        double gap = ExperienceTable.XpForLevel(51) - ExperienceTable.XpForLevel(50);
        double previous = crafts.SkipLast(1).Sum(Earned);
        var last = crafts[^1];
        double perCraft = Earned(last) / last.Production!.Actions;
        double expected = Math.Ceiling((gap - previous) / perCraft - 1e-9);
        Assert.Equal(expected, last.Production.Actions, 8);
        Assert.Equal(previous + expected * perCraft, crafts.Sum(Earned), 6);
    }

    private static void CheckSteelSwords(IReadOnlyList<WorldStretchDto> steps)
    {
        const string sword = "MelvorBase:SteelSword";
        var crafts = steps.Where(s => s.RowId is Steel or sword).ToList();
        CheckSmithingLevel(crafts);
        // 7 XP per bar, 35 per sword. Iridan adds 2% to each.
        double bonus = steps.Any(s => s.Name?.Contains("Iridan B1", StringComparison.Ordinal) == true) ? 1.02 : 1;
        double count = Math.Ceiling((ExperienceTable.XpForLevel(51) - ExperienceTable.XpForLevel(50)) / (49 * bonus));
        Assert.Equal(count * 2, crafts.Where(s => s.RowId == Steel).Sum(s => s.Production!.Actions), 8);
        Assert.Equal(count, crafts.Where(s => s.RowId == sword).Sum(s => s.Production!.Actions), 8);
        Assert.Equal(count * 49 * bonus, crafts.Sum(s => (s.To - s.From) * s.XpPerHour), 6);
    }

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
        // Smelting ingredients is a supply step, but it earns Smithing XP too.
        var calc = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch);
        var smithing = calc.Table("smithing", new Dictionary<string, string?>())!.Rows.Select(row => row.Id).ToHashSet();
        var last = r.Stretches.Where(s => s.GoalNumber == 8 && s.RowId is { } id && smithing.Contains(id)).ToArray();
        Assert.All(training, s => Assert.Contains(s, last));
        Assert.Contains(last, s => s.Production is { Main: false } && s.XpPerHour > 0);
        CheckSmithingLevel(last.Prepend(smelt));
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
            Level("attack", 80) with { FromScratch = true }, Level("mining", 80) with { Rows = [] },
            Level("attack", 80) with { Rows = [Coal] }, Level("mining", 80) with { Rows = [" "] }, null!, new(null!),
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
        var invalidTraining = w.Start(req with
        {
            Sequence = [first, Have(Coal, 5, true), Level("mining", 80) with { Rows = [Coal, Steel] }], Blacklist = [Coal],
        });
        Assert.True(SpinWait.SpinUntil(() => w.Status(invalidTraining.JobId)!.Finished, TimeSpan.FromSeconds(20)));
        Assert.Contains("missing", w.Status(invalidTraining.JobId)!.Error);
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
        public CalcView Calc => new(new Lookups(TestEnv.Data, TestEnv.Index), _watch);

        public SequenceSaves(int trails = 50)
        {
            _watch = new SaveWatcher(() => _path);
            Load(0, 94, 40, 1000, 40, trails);
            (View, _) = Setup(out _, source: _watch);
        }

        public void Load(int hour, int mining, int coal, int found, int studies, int trails = 50, int steel = 0,
            IReadOnlyDictionary<string, double>? techniques = null, byte[]? combatStats = null, double? attackXp = null, bool onCaveTrail = false)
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
                {
                    if (onCaveTrail)
                    {
                        using var active = new MemoryStream();
                        using var path = new BinaryWriter(active);
                        path.Write(true); path.Write(false);
                        path.Write(true); path.Write("MelvorBase:DenseCaveTrail");
                        path.Write(true); path.Write("MelvorBase:DenseCaveTrailAdvancedPath");
                        parts["Action"] = active.ToArray();
                    }
                    parts["Statistics"] = FormatTests.KeyedStatistics("MelvorBase:AgilityCourseCompleted",
                        new Dictionary<string, double> { ["MelvorBase:DenseCaveTrail"] = trails });
                }
                if (skill == "Agility" && techniques is not null)
                {
                    using var bytes = new MemoryStream();
                    using var writer = new BinaryWriter(bytes);
                    writer.Write(techniques.Count);
                    foreach (var (id, xp) in techniques)
                    {
                        writer.Write(id);
                        writer.Write(sizeof(double));
                        writer.Write(xp);
                    }
                    parts["Techniques"] = bytes.ToArray();
                }
                entities["MelvorBase:" + skill] = parts;
            }
            if (combatStats is not null)
            {
                entities["MelvorBase:Combat"] = new Dictionary<string, byte[]> { ["Statistics"] = combatStats };
                foreach (var (key, skill) in WorldCombat.Skills)
                {
                    double xp = key == "attack" && attackXp is { } current ? current : ExperienceTable.XpForLevel(95);
                    entities[skill] = new Dictionary<string, byte[]> { ["Experience"] = BitConverter.GetBytes(xp) };
                }
            }
            var bank = new Dictionary<string, int> { [Coal] = coal, [IronOre] = 40 };
            if (steel > 0) bank[Steel] = steel;
            var discoveries = new Dictionary<string, double> { [Coal] = found };
            if (onCaveTrail) discoveries["MelvorBase:MapToDenseCave"] = 1;
            File.WriteAllBytes(_path, FormatTests.SyntheticSave(version: 34, character: _id, timestamp: time,
                bankItems: bank, components: entities,
                found: discoveries, activeSkill: onCaveTrail ? "Agility" : "Mining", activeAction: onCaveTrail ? "Dense Cave Trail" : "Stone",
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
        var start = Assert.Single(plan.StartingLevels!);
        Assert.Equal(("mining", 94), (start.Key, start.Value));
        Assert.True(plan.Parts[^1].FromLevel >= 95);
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
    public void Catching_ingredients_can_earn_a_Fishing_rank_for_the_following_goal()
    {
        const string pools = "MelvorBase:ShallowPools", raw = "MelvorBase:RawShrimp";
        var xp = new Dictionary<string, (string, byte[])>
        {
            ["MelvorBase:Fishing"] = ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(92) - 1)),
            ["MelvorBase:Cooking"] = ("Experience", BitConverter.GetBytes(0d)),
        };
        using var watch = SyntheticPlanner(out _, FormatTests.SyntheticSave(version: 34, extra: xp));
        var (w, _) = Setup(out _, source: watch);
        var plan = Wait(w, w.Start(new("sequence", Sequence:
            [Work("cooking", "MelvorBase:Shrimp", 2), Work("fishing", pools, 1)],
            Sources: Via(raw, WorldSources.Row("fishing", pools)))));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        var fishing = plan.Stretches.Where(s => s.RowId == pools).ToArray();
        var first = fishing[0];
        Assert.Equal(1, first.GoalNumber);
        Assert.False(first.Production!.Main);
        Assert.Equal(1, first.Production.Actions);
        var earned = Assert.Single(plan.Stretches, s => s.RowId == "guild:MelvorBase:ApprenticeAngler");
        Assert.Equal(1, earned.GoalNumber);
        Assert.Equal(first.To, earned.From, 9);
        // Apprentice Angler grants +10% XP, including later supply runs.
        var last = fishing[^1];
        Assert.Equal(2, last.GoalNumber);
        Assert.True(last.Production!.Main);
        Assert.All(fishing.Skip(1), s => Assert.Equal(first.XpPerHour * 1.1, s.XpPerHour, 7));
    }

    [GameDataFact]
    public void The_fiftieth_trail_in_an_earlier_goal_opens_Dense_Coal_for_later_goals()
    {
        const string trail = "MelvorBase:DenseCaveTrail/MelvorBase:DenseCaveTrailAdvancedPath";
        const string dense = "MelvorBase:DenseCoal";
        using var saves = new SequenceSaves();
        saves.Load(1, 94, 40, 1000, 40, trails: 49, onCaveTrail: true);
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", FreeInputs: true, Sequence:
            [Work("agility", trail, 1), Have(Coal, 10, true)], Sources: Via(Coal, "row:mining/" + dense));
        var route = Wait(w, w.Start(req));
        Assert.True(route.Parts![0].Reached, route.Parts[0].OutOfReach);
        Assert.True(route.Tracking && route.Reached, route.OutOfReach);
        Assert.Equal(1, Assert.Single(route.Stretches, s => s.RowId == trail).Production!.Actions);
        Assert.Contains(route.Stretches, s => s.GoalNumber == 2 && s.RowId == dense);
        Assert.Equal(1, saves.Seen(0, 1).Production!.Target);
        saves.Load(2, 94, 40, 1000, 40, trails: 50, onCaveTrail: true);
        Assert.Contains("Dense Coal", saves.Seen(1, 2).Next);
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

    [GameDataFact]
    public void A_technique_goal_uses_saved_fractional_xp_and_rejects_invalid_targets_before_replacing_a_plan()
    {
        const string climb = "MelvorBase:Climbing";
        const double xp = 223207.75;
        using var saves = new SequenceSaves();
        saves.Load(1, 94, 40, 1000, 40, techniques: new Dictionary<string, double> { [climb] = xp });
        var w = saves.View;
        var request = new WorldPlanRequestDto("technique", Technique: climb, TargetLevel: 30, FromScratch: true);
        var result = Wait(w, w.Start(request));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal("technique", result.Mode);
        Assert.Equal("agility", result.Skill);
        var goal = result.Production!;
        Assert.True(goal.FromScratch);
        Assert.Equal(xp, goal.Done);
        Assert.Equal(252356, goal.Target);
        Assert.Equal(new WorldTechniqueDto(climb, 29, 30, 40), goal.Technique);
        Assert.Equal(goal, w.Track().Production);
        Assert.Equal(result.BestHours!.Value, w.Track().PlanHours!.Value, 7);
        var runs = result.Stretches.Where(s => s.Production?.Main == true).ToArray();
        Assert.NotEmpty(runs);
        double total = xp;
        foreach (var run in runs)
        {
            var step = run.Production!;
            Assert.Equal(Math.Round(step.Actions), step.Actions, 7);
            Assert.Null(step.TaskProgress);
            total += Assert.Single(step.TechniqueCredit!, c => c.Item.Id == climb).Quantity;
        }
        Assert.True(total >= goal.Target);
        var last = runs[^1].Production!;
        Assert.True(total - last.TechniqueCredit!.Single(c => c.Item.Id == climb).Quantity / last.Actions < goal.Target);
        var before = w.Track();
        foreach (var invalid in new[] { request with { Technique = null }, request with { Technique = "missing" },
            request with { TargetLevel = 0 }, request with { TargetLevel = 41 }, request with { TargetLevel = null },
            request with { Skill = "mining" }, request with { Count = 2 }, request with { Mode = "goal" },
            request with { Then = [new("mining", 95)] } })
            Assert.Throws<InvalidOperationException>(() => w.Start(invalid));
        foreach (var invalid in new WorldSequenceGoalDto[] { new("technique", Technique: climb, TargetLevel: 41),
            new("technique", "mining", 20, Technique: climb), new("technique", TargetLevel: 5), Level("mining", 95) with { Technique = climb } })
            Assert.Throws<InvalidOperationException>(() => w.Start(new("sequence", Sequence: [Have(Coal, 10), invalid])));
        var done = Wait(w, w.Start(request with { TargetLevel = 29 }));
        Assert.True(done.Reached);
        Assert.False(done.Tracking);
        Assert.Equal(0, done.BestHours);
        Assert.Empty(done.Stretches);
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void A_technique_in_a_list_uses_other_courses_in_preview_and_actual_xp_at_each_handoff()
    {
        const string climb = "MelvorBase:Climbing", rappel = "MelvorBase:Rappelling";
        double climbing = MoreProgressReader.TechniqueXpFor(30), rappelling = MoreProgressReader.TechniqueXpFor(32);
        using var saves = new SequenceSaves();
        var w = saves.View;
        void Observe(int hour, double c, double r, int mining = 94) =>
            saves.Load(hour, mining, 40, 1000, 40, techniques: new Dictionary<string, double> { [climb] = c, [rappel] = r });
        Observe(1, 223207.75, rappelling - 1);
        var first = new WorldSequenceGoalDto("technique", Technique: climb, TargetLevel: 30);
        var second = new WorldSequenceGoalDto("technique", Technique: rappel, TargetLevel: 32, FromScratch: true);
        var plan = Wait(w, w.Start(new("sequence", FreeInputs: true, Sequence: [first, second, Level("mining", 95)])));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        double earned = plan.Stretches.Where(s => s.GoalNumber == 1)
            .Sum(s => s.Production?.TechniqueCredit?.SingleOrDefault(c => c.Item.Id == rappel)?.Quantity ?? 0);
        Assert.True(earned > 1);
        Assert.Equal(0, plan.Parts![1].Hours);
        Assert.Equal(rappelling - 1 + earned, plan.Parts[1].Production!.Done, 7);
        Assert.Equal(rappelling - 1, saves.Seen(0, 1).Sequence!.Goals[1].Production!.Done);

        // A different path left a fraction to go. Use that save even past the predicted finish.
        Observe(300, climbing - .25, rappelling - 1);
        var partial = saves.Seen(1, 1);
        Assert.Equal(climbing - .25, partial.Production!.Done);
        Assert.Equal(29, partial.Production.Technique!.Level);
        Observe(301, climbing, rappelling - 1);
        var next = saves.Seen(2, 2);
        Assert.Equal(rappel, next.Production!.Technique!.Id);
        Assert.Equal(rappelling - 1, next.Production.Done);
        Assert.True(next.PlanHours > 0);
        Observe(302, climbing, rappelling, 95);
        Assert.Equal("complete", saves.Seen(3, 3).Status);

        // Already met technique levels leave a completed tracker intact.
        var existing = Wait(w, w.Start(new("sequence", Sequence: [first, second])));
        Assert.False(existing.Tracking);
        Assert.True(existing.Reached);
        Assert.Equal(0, existing.BestHours);
    }

    [GameDataFact]
    public void Mixed_lists_skip_techniques_earned_early_even_with_starting_stock_set_aside()
    {
        const string id = "MelvorBase:Jumping";
        using var saves = new SequenceSaves();
        var w = saves.View;
        var jump = new WorldSequenceGoalDto("technique", Technique: id, TargetLevel: 20, FromScratch: true);
        var result = Wait(w, w.Start(new("sequence", Sequence: [Level("mining", 95), jump, Work("smithing", Steel, 2)])));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.True(result.Parts![1].Hours > 0);
        Assert.Equal("mining", saves.Seen(0, 1).Skill);
        double xp = MoreProgressReader.TechniqueXpFor(21) + .75;
        saves.Load(20, 95, 40, 1000, 40, techniques: new Dictionary<string, double> { [id] = xp });
        var next = saves.Seen(1, 3);
        Assert.Equal("smithing", next.Skill);
        Assert.Equal(0, next.Production!.Done);
        var skipped = next.Sequence!.Goals[1].Production!;
        Assert.Equal(xp, skipped.Done);
        Assert.Equal(21, skipped.Technique!.Level);
    }

    [GameDataFact]
    public void Chosen_level_activities_restrict_training_and_upgrades_even_with_free_inputs()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        string[] ids = [Coal, Coal];
        var req = new WorldPlanRequestDto("goal", "mining", 95, FreeInputs: true, Rows: ids);
        var job = w.Start(req);
        ids[0] = IronOre;
        var r = Wait(w, job);
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal("Coal", Assert.Single(r.LevelChoice!.Rows).Value);
        Assert.False(r.LevelChoice.FromScratch);
        Assert.Equal(Coal, Assert.Single(r.BestWays).Id);
        // A rank can split an uninterrupted Coal choice into two rates.
        // Include all Mining suppliers in the restriction and the XP total.
        var mining = MiningRuns(saves.Calc, r.Stretches);
        Assert.Equal([Coal], mining.Select(s => s.RowId).Distinct());
        Assert.Equal(ExperienceTable.XpForLevel(95) - ExperienceTable.XpForLevel(94),
            mining.Sum(s => (s.To - s.From) * s.XpPerHour), 5);
        Assert.Equal(r.BestHours!.Value, w.Track().PlanHours!.Value, 8);
        var before = w.Track();
        Assert.Equal(r.LevelChoice, before.LevelChoice);
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Rows = [] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Skill = "attack", Rows = [Coal] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Skill = "attack", FromScratch = true, Rows = null }));
        var none = Wait(w, w.Start(req with { Rows = [Coal], Blacklist = [Coal] }));
        Assert.False(none.Reached || none.Tracking);
        Assert.Contains("excluded", none.OutOfReach);
        var locked = Wait(w, w.Start(req with { Skill = "woodcutting", TargetLevel = 9, Rows = ["MelvorBase:YewTree"] }));
        Assert.False(locked.Reached || locked.Tracking);
        Assert.NotEmpty(locked.OutOfReach!);
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void A_chosen_recipe_can_earn_level_xp_making_inputs_and_release_starting_stock_for_the_next_goal()
    {
        const string sword = "MelvorBase:SteelSword";
        using var watch = SyntheticPlanner(out _, ListSave(50, new() { [Steel] = 10000 }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("goal", "smithing", 51, Rows: [sword]);
        var bank = Wait(w, w.Start(req));
        Assert.True(bank.Reached && bank.Tracking, bank.OutOfReach);
        Assert.DoesNotContain(bank.Stretches, s => s.RowId == Steel);
        var scratch = Wait(w, w.Start(req with { FromScratch = true }));
        Assert.True(scratch.Reached && scratch.Tracking, scratch.OutOfReach);
        Assert.True(scratch.LevelChoice!.FromScratch);
        Assert.True(w.Track().LevelChoice!.FromScratch);
        Assert.Equal("Steel Sword", scratch.LevelChoice.Rows[sword]);
        Assert.True(scratch.BestHours > bank.BestHours);
        Assert.Contains(scratch.Stretches, s => s.RowId == Steel && s.Production is { Main: false });
        Assert.Contains(scratch.Stretches, s => s.RowId == sword && s.Production is { Main: true });
        Assert.All(scratch.Stretches.Where(s => s.Production?.Main == true), s => Assert.Equal(sword, s.RowId));
        CheckSteelSwords(scratch.Stretches);
        var list = Wait(w, w.Start(new("sequence", Sequence:
            [Level("smithing", 51) with { Rows = [sword], FromScratch = true }, Have(Steel, 10000)])));
        Assert.True(list.Reached && list.Tracking, list.OutOfReach);
        Assert.True(list.Parts![0].LevelChoice!.FromScratch);
        Assert.Equal(scratch.BestHours!.Value, list.Parts[0].Hours!.Value, 8);
        Assert.Equal(0, list.Parts[1].Hours);
        Assert.Equal(10000, list.Parts[1].Production!.Done, 6);
    }

    [GameDataFact]
    public void Level_choices_survive_list_handoffs_and_actual_xp_replans()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        string[] ids = [Coal];
        var list = Wait(w, w.Start(new("sequence", Sequence:
            [Work("astrology", Deedree, 2), Level("mining", 96) with { Rows = ids, FromScratch = true }, Have(Coal, 30)])));
        Assert.True(list.Reached && list.Tracking, list.OutOfReach);
        var start = saves.Seen(0, 1);
        Assert.Null(start.LevelChoice);
        Assert.Equal("Coal", start.Sequence!.Goals[1].LevelChoice!.Rows[Coal]);
        ids[0] = "unknown";
        saves.Load(1, 94, 40, 1000, 42);
        var training = saves.Seen(1, 2);
        Assert.True(training.LevelChoice!.FromScratch);
        Assert.Equal("Coal", training.LevelChoice.Rows[Coal]);
        // A pickaxe purchase can come before the first mining action.
        Assert.Equal(list.Parts![1].Hours!.Value, training.PlanHours!.Value, 8);
        Assert.Equal([Coal], MiningRuns(saves.Calc, list.Stretches.Where(s => s.GoalNumber == 2)).Select(s => s.RowId).Distinct());
        saves.Load(500, 95, 55, 1015, 42);
        var closer = saves.Seen(2, 2);
        Assert.True(closer.PlanHours < training.PlanHours);
        Assert.Equal("Coal", closer.LevelChoice!.Rows[Coal]);
        Assert.True(closer.Replanned);
        Assert.Equal(95, closer.Sequence!.Goals[1].Level);
        Assert.NotEmpty(closer.Next!);
        saves.Load(501, 97, 40, 1015, 42);
        Assert.Equal("complete", saves.Seen(3, 3).Status);
        var legacy = Wait(w, w.Start(new("goal", "mining", 98, Rows: [Coal], FromScratch: true, Then: [new("smithing", 81)])));
        Assert.True(legacy.Tracking);
        Assert.True(legacy.Parts![0].LevelChoice!.FromScratch);
        Assert.Equal("Coal", w.Track().LevelList!.Goals[0].LevelChoice!.Rows[Coal]);
        Assert.Null(w.Track().LevelList!.Goals[1].LevelChoice);
    }

    [GameDataFact]
    public void A_list_measures_the_full_level_gain_from_its_own_save_across_virtual_levels()
    {
        using var saves = new SequenceSaves();
        var view = saves.View;
        // Two short targets in the same skill still span six levels.
        var request = new WorldPlanRequestDto("goal", "mining", 97, FreeInputs: true,
            Then: [new("mining", 100)]);
        var plan = Wait(view, view.Start(request));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(94, plan.StartingLevels!["mining"]);
        Assert.Equal([94, 97], plan.Parts!.Select(p => p.FromLevel));
        Assert.Equal([97, 100], plan.Parts!.Select(p => p.TargetLevel));

        saves.Load(1, 95, 40, 1000, 40);
        var rerun = Wait(view, view.Start(request));
        Assert.True(rerun.Reached && rerun.Tracking, rerun.OutOfReach);
        Assert.Equal(95, rerun.StartingLevels!["mining"]);
        Assert.Equal(94, plan.StartingLevels["mining"]);
        var note = Wait(view, view.Start(new("sequence", Sequence: [Note("Check food")])));
        Assert.Null(note.StartingLevels);
    }
}
