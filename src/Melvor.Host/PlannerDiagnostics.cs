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

    private static string Goals(int count) => $"{count} goal{(count == 1 ? "" : "s")}";

    internal Run<WorldPlanResultDto> Begin(SaveFile save, WorldPlanRequestDto request, bool preview) =>
        Remember(new Run<WorldPlanResultDto>(save, request, preview, "beta",
            request.Sequence is { Count: > 0 } goals ? Goals(goals.Count)
                : request.Skill ?? request.TaskId ?? request.Item ?? request.Enemy ?? request.Mode));

    internal Run<PlanResultDto> Begin(SaveFile save, PlanRequestDto request) =>
        Remember(new Run<PlanResultDto>(save, request, false, "stable", Goals(request.Goals.Count)));

    private Run<T> Remember<T>(Run<T> run) where T : class
    {
        lock (_gate)
        {
            _recent.Insert(0, run);
            // Automatic recalculations in one planner must not evict the other planner's reports.
            var expired = _recent.Where(r => r.Planner == run.Planner).Skip(3).FirstOrDefault();
            if (expired is not null) _recent.Remove(expired);
        }
        return run;
    }

    private Run[] Recent(SaveFile? current)
    {
        lock (_gate) return _recent.Where(r => r.Save.Header.Uuid == current?.Header.Uuid).ToArray();
    }

    internal sealed record Timing(string Planner, DateTime StartedUtc, bool Preview, string State, double ElapsedMs,
        Dictionary<string, double> PhaseMs, long ManagedBytesBefore, long ManagedBytesNow, int? Rollouts);

    internal sealed class Run<T>(SaveFile save, object request, bool preview, string planner, string subject)
        : Run(save, request, preview, planner, subject) where T : class
    {
        internal void Observe(JobStatusDto<T> status, string? error) =>
            Record(status.Phase, status.Finished, status.Result, error);
    }

    internal abstract class Run(SaveFile save, object request, bool preview, string planner, string subject)
    {
        internal readonly SaveFile Save = save;
        internal readonly object Request = request;
        internal readonly string Planner = planner;
        internal readonly string Subject = subject;
        internal readonly string Id = Guid.NewGuid().ToString("N");
        private readonly Lock _gate = new();
        private readonly DateTime _started = DateTime.UtcNow;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly long _memory = GC.GetTotalMemory(false);
        private readonly Dictionary<string, double> _durations = [];
        private long? _endMemory;
        private string _phase = "preparing";
        private double _last;
        private object? _result;
        private string? _error;

        internal void Fail(string error) => Record("failed", true, null, error);

        protected void Record(string phase, bool finished, object? result, string? error)
        {
            lock (_gate)
            {
                if (error is null && !finished && phase == _phase) return;
                if (error is not null || finished)
                {
                    _clock.Stop();
                    _endMemory = GC.GetTotalMemory(false);
                    _error = error;
                    _result = result;
                }
                double elapsed = _clock.Elapsed.TotalMilliseconds;
                _durations[_phase] = _durations.GetValueOrDefault(_phase) + elapsed - _last;
                _last = elapsed;
                _phase = phase;
            }
        }

        internal (Timing Timing, object? Result, string? Error) Snapshot()
        {
            lock (_gate)
            {
                double elapsed = _clock.Elapsed.TotalMilliseconds;
                var phases = new Dictionary<string, double>(_durations);
                if (_clock.IsRunning) phases[_phase] = phases.GetValueOrDefault(_phase) + elapsed - _last;
                string state = _clock.IsRunning ? "running" : _error switch { null => "completed", "Cancelled." => "cancelled", _ => "failed" };
                return (new(Planner, _started, preview, state, elapsed, phases, _memory, _endMemory ?? GC.GetTotalMemory(false),
                    (_result as WorldPlanResultDto)?.Rollouts), _result, _error);
            }
        }
    }

    internal DiagnosticRunListDto Runs(SaveFile? current) => new(current is not null, Recent(current).Select(run =>
    {
        var t = run.Snapshot().Timing;
        return new DiagnosticRunDto(run.Id, run.Planner, run.Subject, t.StartedUtc, t.Preview, t.State, t.ElapsedMs);
    }).ToArray());

    internal DiagnosticReviewDto Capture(SaveFile? current, DiagnosticReviewRequest request)
    {
        var run = request.RunId is null ? null : Recent(current).FirstOrDefault(r => r.Id == request.RunId)
            ?? throw new InvalidOperationException("This calculation expired. Reopen diagnostics to choose another.");
        var planner = run?.Planner ?? (request.Planner == "stable" ? "stable" : "beta");
        var label = planner == "stable" ? "Planner (Stable)" : "Planner v2 (Beta)";
        var save = run?.Save ?? current;
        var snapshot = run?.Snapshot();
        var files = new Dictionary<string, string>();
        var report = $"Companion {appVersion} · Game {gameVersion} · {label}";
        if (snapshot is { } s)
            report += $"\n{(s.Timing.Preview ? "Preview" : "Calculation")} {s.Timing.State} after {s.Timing.ElapsedMs:F0} ms";
        files["report.md"] = report + "\n\nSteps to reproduce\n\nExpected result\n\nActual result\n";
        files["environment.json"] = JsonSerializer.Serialize(new
        {
            appVersion, gameVersion, planner, os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(), runtime = RuntimeInformation.FrameworkDescription,
            logicalProcessors = Environment.ProcessorCount, availableMemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes
        }, Json);
        if (snapshot is { } data)
        {
            files["performance.json"] = JsonSerializer.Serialize(data.Timing, Json);
            // Keep the request self-describing even if the user excludes environment.json.
            var input = JsonSerializer.SerializeToNode(run!.Request, Json)!;
            input["planner"] = planner;
            files["request.json"] = input.ToJsonString(Json);
            if (data.Result is { } result)
                files["result.json"] = JsonSerializer.Serialize(
                    result is WorldPlanResultDto world ? world with { TrackingId = null } : result, Json);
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
            var planner = request.Planner == "stable" ? "stable" : "v2-beta";
            string name = $"melvor-report-{planner}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip";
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
