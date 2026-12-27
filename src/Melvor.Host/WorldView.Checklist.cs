// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

internal sealed partial class WorldView
{
    // A reminder has no simulated duration or effects. Only the player
    // knows when it is done, even if a later target is already reached.
    private static PlannedGoal NotePreview(WorldSnapshot world, string note) =>
        new(new WorldPlanResultDto("sequence", "note", "Checklist", null, null, null, null, 0, 0, 0, true,
            new("manual", note, 0, "Mark this line done in Following to continue."),
            [], [], [], [], null, null, null, null, world.Time.ToString("o"), 0, 0, false));

    private Paused StartNote(SaveFile save, WorldSnapshot w, GoalList list, IReadOnlyDictionary<string, long>? reserve, int saves) =>
        new(save.Header.Uuid, w.Time)
        {
            Reserve = reserve, List = list,
            Status = new(true, "note", "Checklist", null, list.Parts[list.Index].Note, "checklist", null, null, null,
                saves == 0 ? null : w.Time.ToString("o"), [], false, false, null, saves, list.Drift, driftLog)
            {
                NoteId = Guid.NewGuid(), ReservedBank = Reserved(w), Sequence = list.Progress(w, false, null),
            },
        };

    private static WorldTrackDto PausedStatus(Paused pause, WorldSnapshot w, int saves, bool complete)
    {
        var before = pause.Status;
        var item = pause.Pending is { } pending ? before.Production! with { Done = pending.Goal.Quantity } : null;
        return before with
        {
            Status = complete ? "complete" : before.Status, PlanHours = complete ? 0 : null,
            NoteId = complete ? null : before.NoteId, Next = complete ? null : before.Next,
            LastSave = saves == 0 ? null : w.Time.ToString("o"), Saves = saves,
            Replanned = false, Switched = false, Why = null, ReservedBank = Reserved(w),
            Production = item, Sequence = pause.List!.Progress(w, complete, item),
        };
    }

    /// <summary>Advance exactly the checklist line the player saw, using the latest save as the next goal's starting point.</summary>
    public WorldTrackDto CompleteNote(Guid id, CancellationToken cancel = default)
    {
        Paused line;
        SaveFile save;
        int saves;
        lock (_gate)
        {
            if (_tracked is not Paused { Advancing: false } current || current.Status.NoteId != id)
                throw new InvalidOperationException("This checklist line is no longer waiting. Check Following.");
            save = Current;
            if (save.Header.Uuid != current.Character)
                throw new InvalidOperationException("This checklist belongs to another character.");
            line = current;
            saves = line.Status.Saves + (save.Header.UtcTimestamp > line.Seen ? 1 : 0);
            line.Advancing = true;
        }

        // A combat search can span several saves. Let the watcher keep
        // working, and never replace a newer plan when the search returns.
        try
        {
            cancel.ThrowIfCancellationRequested();
            var world = Now(save, keep: line.Reserve);
            var next = NextGoal(line, save, world, saves, [], null, cancel) ?? new Paused(line.Character, world.Time)
            {
                Reserve = line.Reserve, List = line.List,
                Status = PausedStatus(line, world, saves, true),
            };
            if (!InstallTracking(next, save, cancel, line))
                throw new InvalidOperationException("Following changed while planning the next goal.");
            return next.Status;
        }
        finally
        {
            lock (_gate) line.Advancing = false;
        }
    }
}
