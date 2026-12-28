// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record WorldRecapDto(string At, double OfflineHours, WorldLedgerDto Changes);

internal sealed partial class WorldView
{
    // Use real, unrestricted saves. A change to a reserve or a goal must never look like loot.
    private WorldRecapDto? SaveRecap(WorldSnapshot? before, WorldSnapshot after)
    {
        if (before is null) return null;
        double hours = (after.Time - before.Time).TotalHours;
        double offline = SaveClock.Spent(before, after).Values.Sum(t => t.Offline);
        if (hours < 5d / 60 && offline <= 0) return null;
        var changes = Ledger(new WorldRun(before, after, [], [], true, hours));
        if (offline <= 0 && changes.Materials.Count + changes.Skills.Count + changes.Techniques.Count == 0) return null;
        return new(after.Time.ToString("o"), offline, changes);
    }

    // A separate job slot without a watcher cannot install a tracker or process saves.
    // The second search reuses the first read even if a newer save arrives in between.
    private readonly WorldView? source;
    private SaveFile? previewSave;

    internal WorldView(WorldView source)
    {
        this.source = source;
        Diagnostics = source.Diagnostics;
        lk = source.lk;
        calc = source.calc;
        planner = source.planner;
        tasks = source.tasks;
        skillTasks = source.skillTasks;
    }

    internal JobStatusDto<WorldPlanResultDto> StartPreview(WorldPlanRequestDto request, string? baseline = null)
    {
        lock (_gate)
        {
            var current = source?.Current ?? throw new InvalidOperationException("Use the preview planner.");
            if (baseline is not null && (previewSave?.Header.Uuid != current.Header.Uuid ||
                Status(baseline) is not { Finished: true, Result: not null }))
                throw new InvalidOperationException("The comparison expired. Compare again from your current save.");
            var save = baseline is null ? current : previewSave!;
            var job = Start(request, save);
            previewSave = save;
            return job;
        }
    }
}
