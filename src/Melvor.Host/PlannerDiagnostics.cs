// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Melvor.Host;

internal sealed class PlannerDiagnostics(string appVersion, string gameVersion)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly Lock _gate = new();
    private readonly List<Run> _recent = [];

    internal Run Begin(SaveFile save, WorldPlanRequestDto request, bool preview)
    {
        var run = new Run(save, request, preview);
        lock (_gate)
        {
            _recent.Insert(0, run);
            if (_recent.Count > 3) _recent.RemoveAt(3);
        }
        return run;
    }

    private Run[] Recent(SaveFile? current)
    {
        lock (_gate) return _recent.Where(r => r.Save.Header.Uuid == current?.Header.Uuid).ToArray();
    }

    internal sealed record Timing(DateTime StartedUtc, bool Preview, string State, double ElapsedMs,
        Dictionary<string, double> PhaseMs, long ManagedBytesBefore, long ManagedBytesNow, int? Rollouts);

    internal sealed class Run(SaveFile save, WorldPlanRequestDto request, bool preview)
    {
        internal readonly SaveFile Save = save;
        internal readonly WorldPlanRequestDto Request = request;
        internal readonly string Id = Guid.NewGuid().ToString("N");
        private readonly Lock _gate = new();
        private readonly DateTime _started = DateTime.UtcNow;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly long _memory = GC.GetTotalMemory(false);
        private readonly Dictionary<string, double> _durations = [];
        private long? _endMemory;
        private string _phase = "preparing";
        private double _last;
        private WorldPlanResultDto? _result;
        private string? _error;

        internal void Fail(string error) => Observe(null, error);

        internal void Observe(JobStatusDto<WorldPlanResultDto>? status, string? error)
        {
            lock (_gate)
            {
                if (error is null && status is { Finished: false } && status.Phase == _phase) return;
                if (error is not null || status?.Finished == true)
                {
                    _clock.Stop();
                    _endMemory = GC.GetTotalMemory(false);
                    _error = error;
                    _result = status?.Result;
                }
                double elapsed = _clock.Elapsed.TotalMilliseconds;
                _durations[_phase] = _durations.GetValueOrDefault(_phase) + elapsed - _last;
                _last = elapsed;
                _phase = status?.Phase ?? "failed";
            }
        }

        internal (Timing Timing, WorldPlanResultDto? Result, string? Error) Snapshot()
        {
            lock (_gate)
            {
                double elapsed = _clock.Elapsed.TotalMilliseconds;
                var phases = new Dictionary<string, double>(_durations);
                if (_clock.IsRunning) phases[_phase] = phases.GetValueOrDefault(_phase) + elapsed - _last;
                string state = _clock.IsRunning ? "running" : _error switch { null => "completed", "Cancelled." => "cancelled", _ => "failed" };
                return (new(_started, preview, state, elapsed, phases, _memory, _endMemory ?? GC.GetTotalMemory(false),
                    _result?.Rollouts), _result, _error);
            }
        }
    }

    internal DiagnosticRunListDto Runs(SaveFile? current) => new(current is not null, Recent(current).Select(run =>
    {
        var t = run.Snapshot().Timing;
        var req = run.Request;
        string subject = req.Sequence is { Count: > 0 } goals
            ? $"{goals.Count} goal{(goals.Count == 1 ? "" : "s")}"
            : req.Skill ?? req.TaskId ?? req.Item ?? req.Enemy ?? req.Mode;
        return new DiagnosticRunDto(run.Id, subject, t.StartedUtc, t.Preview, t.State, t.ElapsedMs);
    }).ToArray());

    internal DiagnosticReviewDto Capture(SaveFile? current, DiagnosticReviewRequest request)
    {
        var run = request.RunId is null ? null : Recent(current).FirstOrDefault(r => r.Id == request.RunId)
            ?? throw new InvalidOperationException("This calculation expired. Reopen diagnostics to choose another.");
        var save = run?.Save ?? current;
        var snapshot = run?.Snapshot();
        var files = new Dictionary<string, string>();
        var report = $"Companion {appVersion} · Game {gameVersion}";
        if (snapshot is { } s)
            report += $"\nPlanner {(s.Timing.Preview ? "preview" : "calculation")} {s.Timing.State} after {s.Timing.ElapsedMs:F0} ms";
        files["report.md"] = report + "\n\nSteps to reproduce\n\nExpected result\n\nActual result\n";
        files["environment.json"] = JsonSerializer.Serialize(new
        {
            appVersion, gameVersion, os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(), runtime = RuntimeInformation.FrameworkDescription,
            logicalProcessors = Environment.ProcessorCount, availableMemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes
        }, Json);
        if (snapshot is { } data)
        {
            files["performance.json"] = JsonSerializer.Serialize(data.Timing, Json);
            files["request.json"] = JsonSerializer.Serialize(run!.Request, Json);
            if (data.Result is { } result)
                files["result.json"] = JsonSerializer.Serialize(result with { TrackingId = null }, Json);
            if (data.Error is { } error)
                files["errors.log"] = error.Contains('/') || error.Contains('\\')
                    ? "The error message was omitted because it may contain a file path." : error;
        }
        if (!request.IncludeSave) return new(files, null, null);
        if (save is null || save.CompressedSnapshot().IsEmpty)
            throw new InvalidOperationException("No save is available. Uncheck the save to continue.");
        files["save.bin"] = Convert.ToBase64String(save.CompressedSnapshot().Span);
        var decoded = JsonSerializer.Serialize(new
        {
            save.Version, save.Header,
            skills = save.ReadExperience().ToDictionary(p => p.Key, p => new { xp = p.Value, level = ExperienceTable.SkillLevel(p.Value) }),
            equipment = save.ReadEquipment(), bank = save.ReadBank(), shop = save.ReadShopPurchases(),
            mastery = MasteryGuild.ReadAllTasks(save)
        }, Json);
        return new(files, decoded, JsonSerializer.Serialize(save.Entities, Json));
    }

    internal void Map(RouteGroupBuilder api, SaveWatcher? watcher, Func<string, string?, string?>? pickFolder)
    {
        var group = api.MapGroup("/diagnostics");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var req = http.Request;
            if (req.Host.Host is not ("127.0.0.1" or "localhost") || req.Headers["X-Companion-Review"] != "1" ||
                (req.Headers.Origin.Count > 0 && req.Headers.Origin != $"http://{req.Host}"))
                return Results.StatusCode(403);
            try { return await next(context); }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or JsonException)
            {
                return Results.BadRequest(new { error = "Could not read or write this report. Check your selection and destination." });
            }
        });
        group.MapPost("/runs", () => Results.Ok(Runs(watcher?.Current)));
        group.MapPost("/review", (DiagnosticReviewRequest request) => Results.Ok(Capture(watcher?.Current, request)));
        group.MapPost("/export", (DiagnosticExportRequest request) =>
        {
            if (request.Files is null || request.Files.Values.Any(v => v is null)) return Results.BadRequest();
            var files = request.Files.ToDictionary(p => p.Key, p => p.Key == "save.bin"
                ? Convert.FromBase64String(p.Value) : Encoding.UTF8.GetBytes(p.Value));
            using var recipient = DiagnosticArchive.Recipient();
            var zip = DiagnosticArchive.Seal(files, recipient);
            string name = $"melvor-report-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip";
            if (pickFolder is null) return Results.File(zip, "application/zip", name);
            var folder = pickFolder("diagnostics", null);
            if (folder is null) return Results.NoContent();
            var path = Path.Combine(folder, name);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            output.Write(zip);
            return Results.Ok(new DiagnosticExportDto(path));
        });
    }
}
