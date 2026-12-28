// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Text.Json;
using Melvor.Core.Cache;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>Developer-only reader. No HTTP endpoints, live folders, polling, settings or drift log.</summary>
public static class DiagnosticReplay
{
    public static IReadOnlyDictionary<string, byte[]> Read(Stream input, RSA privateKey) =>
        DiagnosticArchive.Open(input, privateKey);

    public static WorldPlanResultDto Replay(IReadOnlyDictionary<string, byte[]> files, GameCache cache)
    {
        if (!files.TryGetValue("save.bin", out var raw) || !files.TryGetValue("request.json", out var json))
            throw new InvalidDataException("Replay requires both save.bin and request.json.");
        if (files.TryGetValue("environment.json", out var environment))
        {
            using var doc = JsonDocument.Parse(environment);
            if (doc.RootElement.GetProperty("gameVersion").GetString() != cache.ReadLock()?.GameVersion)
                throw new InvalidDataException("Replay requires a cache from the reported game version.");
        }
        var request = JsonSerializer.Deserialize<WorldPlanRequestDto>(json, PlannerDiagnostics.Json)
            ?? throw new InvalidDataException("Missing request.");
        var save = SaveFile.Parse(SaveFile.Decompress(raw, 64 * 1024 * 1024));
        using var data = GameData.LoadDirectory(cache.DataDir);
        using var watcher = new SaveWatcher(save);
        var lookups = new Lookups(data, ReverseIndex.Build(data));
        var (_, _, calc, _, _, _, mastery, planner) = ToolHost.CreatePlanner(lookups, watcher);
        var preview = new WorldView(new WorldView(lookups, watcher, calc, planner, mastery, null));
        var job = preview.StartPreview(request);
        while (!job.Finished)
        {
            Thread.Sleep(50);
            job = preview.Status(job.JobId)!;
        }
        return job.Result ?? throw new InvalidOperationException(job.Error);
    }
}
