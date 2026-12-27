// SPDX-License-Identifier: MIT
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private static WorldSequenceGoalDto Note(string? text) => new("note", Text: text);

    [GameDataFact]
    public void Comparing_two_routes_keeps_the_same_starting_save_and_the_live_checklist()
    {
        using var saves = new SequenceSaves();
        var live = saves.View;
        var req = new WorldPlanRequestDto("sequence", Sequence: [Note("Switch tools"), Have(Coal, 50)]);
        var plan = Wait(live, live.Start(req));
        var first = saves.Seen(0, 1);
        var preview = new WorldView(live);
        var job = preview.StartPreview(req);
        var baseline = Wait(preview, job);
        Assert.False(baseline.Tracking);
        Assert.Null(baseline.TrackingId);
        saves.Load(1, 95, 55, 1015, 40);
        var updated = saves.Seen(1, 1);
        Assert.Equal(plan.TrackingId, updated.TrackingId);
        Assert.Equal(first.NoteId, updated.NoteId);
        Assert.Equal(1, updated.Recap!.Changes.Hours);
        Assert.Contains(updated.Recap.Changes.Materials, x => x.Item.Id == Coal && x.Change == 15);
        Assert.Contains(updated.Recap.Changes.Skills, x => x.FromLevel == 94 && x.ToLevel == 95);
        var alternative = Wait(preview, preview.StartPreview(req with { FreeInputs = true }, job.JobId));
        Assert.False(alternative.Tracking);
        Assert.Equal(baseline.SnapshotTime, alternative.SnapshotTime);
        Assert.Throws<InvalidOperationException>(() => preview.StartPreview(req, job.JobId));
        Assert.Equal(updated, live.Track());
        Assert.False(preview.Track().Tracking);
    }

    [GameDataFact]
    public void Checklist_lines_are_untimed_and_each_click_can_advance_only_its_own_line()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        const string text = "Equip <the axe> & check the toolbelt";
        var line = Note($"  {text}  ");
        var req = new WorldPlanRequestDto("sequence", Sequence: [line, line]);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking);
        Assert.Equal(0, plan.BestHours);
        Assert.Equal(0, plan.BaselineHours);
        Assert.Empty(plan.Stretches);
        Assert.Equal("manual", plan.Next!.Kind);
        Assert.Equal(text, plan.Next.What);
        Assert.All(plan.Parts!, p =>
        {
            Assert.Equal(text, p.Note);
            Assert.Equal(0, p.Hours);
            Assert.Null(p.Production);
        });
        var first = saves.Seen(0, 1);
        Assert.Equal("checklist", first.Status);
        Assert.Null(first.PlanHours);
        Assert.Equal(text, first.Next);
        var id = first.NoteId!.Value;
        Assert.Throws<InvalidOperationException>(() => w.CompleteNote(Guid.NewGuid()));
        Assert.Throws<OperationCanceledException>(() => w.CompleteNote(id, new CancellationToken(true)));
        Assert.Equal(first, w.Track());
        var second = w.CompleteNote(id);
        Assert.Equal(second, saves.Seen(0, 2));
        Assert.NotEqual(id, second.NoteId!.Value);
        Assert.Equal(text, second.Next);
        Assert.Throws<InvalidOperationException>(() => w.CompleteNote(id));
        Assert.Equal(second, w.Track());
        var done = w.CompleteNote(second.NoteId.Value);
        Assert.Equal("complete", done.Status);
        Assert.Null(done.NoteId);
        Assert.Null(done.Next);
        Assert.Equal(0, done.Saves);
        Assert.Equal(0, done.PlanHours);
        Assert.Throws<InvalidOperationException>(() => w.CompleteNote(second.NoteId.Value));
        Assert.True(Wait(w, w.Start(req with { Sequence = [line] })).Tracking);
        var rerun = saves.Seen(0, 1);
        Assert.NotEqual(id, rerun.NoteId);
        Assert.Throws<InvalidOperationException>(() => w.CompleteNote(id));
        w.StopTracking();
        Assert.Throws<InvalidOperationException>(() => w.CompleteNote(rerun.NoteId!.Value));
        Assert.False(w.Track().Tracking);
    }

    [GameDataFact]
    public void Checklist_handoffs_use_the_latest_save_and_start_later_counts_only_on_confirmation()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var request = new WorldPlanRequestDto("sequence", Keep: new Dictionary<string, long> { [Coal] = 10 },
            Sequence: [Work("astrology", Deedree, 2), Note("Switch tools"), Have(Coal, 50),
                Work("astrology", Deedree, 3), Note("Check gear"), Level("mining", 95)]);
        var plan = Wait(w, w.Start(request));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(plan.Parts!.Sum(p => p.Hours!.Value), plan.BestHours!.Value, 8);
        Assert.Equal(0, plan.Parts![1].Hours);
        Assert.Equal(plan.Parts[2].StartHours, plan.Parts[1].StartHours);
        Assert.DoesNotContain(plan.Stretches, s => s.GoalNumber is 2 or 5);
        Assert.Null(w.Track().NoteId);
        saves.Load(1, 94, 40, 1000, 42);
        var paused = saves.Seen(1, 2);
        Assert.Equal("Switch tools", paused.Next);
        Assert.Equal(10, paused.ReservedBank![Coal]);
        Assert.Null(paused.Production);
        saves.Load(500, 96, 100, 1060, 300);
        var later = saves.Seen(2, 2);
        Assert.Equal(paused.NoteId, later.NoteId);
        Assert.Equal(96, later.Sequence!.Goals[5].Level);
        Assert.Equal(0, later.Sequence.Goals[3].Production!.Done);
        Assert.Equal("Check gear", later.Sequence.Goals[4].Note);
        var follow = w.CompleteNote(later.NoteId!.Value);
        Assert.Equal(follow, saves.Seen(2, 4));
        Assert.Null(follow.NoteId);
        Assert.Equal(0, follow.Production!.Done);
        Assert.Equal(10, follow.ReservedBank![Coal]);
        saves.Load(501, 96, 110, 1070, 302);
        Assert.Equal(2, saves.Seen(3, 4).Production!.Done);
        saves.Load(502, 96, 120, 1080, 303);
        var final = saves.Seen(4, 5);
        Assert.Throws<InvalidOperationException>(() => w.CompleteNote(paused.NoteId!.Value));
        Assert.Equal("complete", w.CompleteNote(final.NoteId!.Value).Status);
        Assert.Equal(96, saves.Seen(4, 6).Sequence!.Goals[5].Level);
    }

    [GameDataFact]
    public void Checklist_lines_can_surround_a_locked_source_and_do_not_spend_earlier_new_finds()
    {
        using var saves = new SequenceSaves(trails: 49);
        var w = saves.View;
        var plan = Wait(w, w.Start(new("sequence", FreeInputs: true, Sequence:
            [Note("Check trail"), Have(Coal, 10, true), Note("Set Coal aside")],
            Sources: Via(Coal, "row:mining/MelvorBase:DenseCoal"))));
        Assert.False(plan.Reached);
        Assert.True(plan.Tracking);
        Assert.Equal("Set Coal aside", plan.Parts![2].Note);
        Assert.Contains("earlier", plan.Parts[2].OutOfReach);
        saves.Load(1, 94, 50, 1010, 42, 49);
        var blocked = w.CompleteNote(saves.Seen(1, 1).NoteId!.Value);
        Assert.Equal("waiting for source", blocked.Status);
        Assert.Null(blocked.NoteId);
        Assert.Equal(0, blocked.Production!.Done);
        saves.Load(2, 94, 52, 1012, 43, 49);
        Assert.Equal(2, saves.Seen(2, 2).Production!.Done);
        saves.Load(3, 94, 60, 1020, 43, 49);
        var ready = saves.Seen(3, 3);
        Assert.Equal("Set Coal aside", ready.Next);
        Assert.Equal("complete", w.CompleteNote(ready.NoteId!.Value).Status);
    }

    [GameDataFact]
    public void Invalid_checklist_requests_and_stale_confirmations_preserve_the_active_plan()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", Sequence: [Note("Test")]);
        Assert.True(Wait(w, w.Start(req)).Tracking);
        var first = w.Track();
        foreach (var invalid in new[] { Note(null), Note(" "), Note("Not a level") with { Skill = "mining" },
            Note("No item") with { Item = Coal }, Note("No bank") with { FromScratch = true },
            Have(Coal, 5) with { Text = "Other" }, Level("mining", 95) with { Text = "Also" } })
            Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sequence = [Note("Good"), invalid] }));
        Assert.Equal(first, w.Track());
        var item = Wait(w, w.Start(req with { Sequence = [Have(Coal, 10, true)] }));
        Assert.True(item.Tracking);
        var before = w.Track();
        Assert.Throws<InvalidOperationException>(() => w.CompleteNote(first.NoteId!.Value));
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void Shared_supplies_stop_at_the_first_checklist_line()
    {
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out _, source: watch);
        var first = Work("smithing", Steel, 3);
        var second = Work("smithing", Steel, 5);
        var line = Note("Check the bars");
        var req = new WorldPlanRequestDto("sequence", MergeShared: true, Sequence: [first, line, second], Sources: SteelSources());
        var split = Wait(w, w.Start(req));
        Assert.True(split.Reached && split.Tracking);
        Assert.False(split.Merge!.Applied);
        Assert.Contains("checklist", split.Merge.Reason);
        Assert.Equal(3, split.Parts!.Count);
        var sameSide = Wait(w, w.Start(req with { Sequence = [first, second, line, first] }));
        Assert.True(sameSide.Merge!.Applied, sameSide.Merge.Reason);
        var grouped = sameSide.Parts!.Where(p => p.SharedFor is not null).ToList();
        Assert.Equal(2, grouped.Count);
        Assert.All(grouped, p => Assert.Equal([1, 2], p.SharedFor));
        Assert.Equal("Check the bars", sameSide.Parts![4].Note);
        Assert.Equal("Check the bars", w.Track().Sequence!.Goals[4].Note);
    }
}
