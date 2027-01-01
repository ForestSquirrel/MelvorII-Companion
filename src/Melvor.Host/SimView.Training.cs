// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Core.Data;

namespace Melvor.Host;

/// <summary>
/// "Where do I train these skills fastest": every enemy you can fight (with Slayer among the skills, only the ones a
/// master you unlocked can give as a task, fought as that task), each with its best loadout for the summed XP per
/// hour of <see cref="Skills"/>. Item scope, prayers, imbuement, toolbelt and pins as in <see cref="OptimizeRequest"/>.
/// <see cref="Simulate"/>: how many of the best screened enemies get the full simulated search.
/// </summary>
public sealed record TrainRequest(
    IReadOnlyList<string> Skills, CombatRequest? Combat, string Scope, bool IncludeRare, Dictionary<string, string?>? Pinned,
    Dictionary<string, string?>? Toolbelt, string Prayers = "search", string Imbuement = "search", bool NonConsumableToolbelt = false,
    int Simulate = 12);

/// <summary>A place to train: XpBySkill per hour (every skill the fight gives XP to, Prayer included), Masters (Slayer) that give the task.</summary>
public sealed record TrainSpotDto(ObjectRefDto Enemy, string? Area, int CombatLevel, IReadOnlyList<ObjectRefDto> Masters,
    double XpPerHour, double ScreenXpPerHour, IReadOnlyDictionary<string, double> XpBySkill, OptimizeCandidateDto Best, OptimizeCandidateDto? Alternative)
{
    /// <summary>The best loadout's simulated run (the planner's supplies and drops); not sent to the UI.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Melvor.Calc.RunSummary? Run { get; init; }

    /// <summary>The enemy (area, masters) the spot trains on, for a search again on it; not sent to the UI.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TrainingTarget? Target { get; init; }
}

/// <summary>Phase: "starting", "screening", "simulating", "done"; Done/Total within the phase.</summary>
public sealed record TrainStatusDto(string JobId, string Phase, int Done, int Total, double ElapsedMs, IReadOnlyList<TrainSpotDto> Spots,
    IReadOnlyList<string> Notes, bool Finished, string? Error, int Considered = 0, int Skipped = 0, int Screened = 0, int Simulated = 0,
    IReadOnlyList<string>? Skills = null);

/// <summary>
/// A background job's status (Best loadout, combat simulation): Phase ("starting", "screening", "simulating", "done"),
/// Done of Total within the phase, Fraction of the whole job (0–1), Hours simulated (combat simulation), Result once finished.
/// </summary>
public sealed record JobStatusDto<T>(string JobId, string Phase, int Done, int Total, double Fraction, double ElapsedMs,
    bool Finished, string? Error, T? Result, double Hours = 0, string? TrainingSkill = null) where T : class;

/// <summary>
/// One background job at a time (a new one cancels the running one): its latest status, polled by the UI.
/// </summary>
internal sealed class JobSlot<T> where T : class
{
    internal sealed class Job(string id, string? key = null)
    {
        public string Id { get; } = id;
        /// <summary>What the job computes (null: no key, never shared): a start with the same key joins it.</summary>
        public string? Key { get; } = key;
        public CancellationTokenSource Cancel { get; } = new();
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public Task? Task { get; set; }
        private T? _latest;
        public T? Latest { get => Volatile.Read(ref _latest); set => Volatile.Write(ref _latest, value); }
        public volatile bool Finished;
        public volatile string? Error;
    }

    private readonly Lock _gate = new();
    private Job? _current;

    /// <summary>
    /// Starts <paramref name="work"/> (given the token and a status reporter; it returns the final status). With a
    /// <paramref name="key"/>, a job still running for the same key is returned instead: a repeated start (the UI
    /// asks again on every save re-read) must not cancel and restart a run that never gets to finish.
    /// </summary>
    public Job Start(T initial, Func<Job, CancellationToken, Action<T>, T> work, string? key = null, Action<T, string?>? observe = null)
    {
        var job = new Job(Guid.NewGuid().ToString("N"), key) { Latest = initial };
        lock (_gate)
        {
            if (key is not null && _current is { Finished: false } running && running.Key == key && !running.Cancel.IsCancellationRequested)
                return running;
            _current?.Cancel.Cancel();
            _current = job;
        }
        // These synchronous searches can occupy the worker pool with parallel simulations.
        // Run their coordinator independently so a replaced job can observe cancellation
        // even while the next search has every pool worker busy.
        job.Task = Task.Factory.StartNew(() =>
        {
            try
            {
                var token = job.Cancel.Token;
                token.ThrowIfCancellationRequested();
                var result = work(job, token, s =>
                {
                    job.Latest = s;
                    observe?.Invoke(s, null);
                });
                // A wait can return normally when completion and cancellation race.
                // Keep the last progress report if the job was cancelled during work.
                token.ThrowIfCancellationRequested();
                job.Latest = result;
            }
            catch (OperationCanceledException) { job.Error = "Cancelled."; }
            catch (Exception e) { job.Error = e.Message; }
            finally
            {
                observe?.Invoke(job.Latest!, job.Error);
                job.Finished = true;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        return job;
    }

    public Job? Get(string id)
    {
        lock (_gate) return _current?.Id == id ? _current : null;
    }

    public bool Cancel(string id)
    {
        var job = Get(id);
        if (job is null) return false;
        job.Cancel.Cancel();
        return true;
    }
}

internal static class JobStatusExtensions
{
    /// <summary>The job's latest status with its id, the time so far and how it ended.</summary>
    public static JobStatusDto<T> Status<T>(this JobSlot<JobStatusDto<T>>.Job job) where T : class
    {
        bool finished = job.Finished;
        return job.Latest! with { JobId = job.Id, ElapsedMs = job.Clock.Elapsed.TotalMilliseconds, Finished = finished, Error = job.Error };
    }
}

internal sealed partial class SimView
{
    private readonly JobSlot<TrainStatusDto> _training = new();
    private SlayerMasters? _masters;
    private SlayerMasters Masters => _masters ??= new SlayerMasters(Data);

    /// <summary>The skills you can train in combat, for the target picker.</summary>
    internal static readonly string[] TrainableSkills =
    [
        "MelvorBase:Attack", "MelvorBase:Strength", "MelvorBase:Defence", "MelvorBase:Hitpoints",
        "MelvorBase:Ranged", "MelvorBase:Magic", TrainingObjective.Prayer, TrainingObjective.Slayer,
    ];

    /// <summary>
    /// The enemies to consider: not dungeon-only, fought in an area you unlocked (and the enemy's own requirements met);
    /// with Slayer, only ones a master you unlocked can give as a task (those masters listed, lowest level first).
    /// </summary>
    internal List<TrainingTarget> TrainingTargets(bool slayer, PlayerState? projected = null)
    {
        var state = projected ?? State;
        var list = new List<TrainingTarget>();
        foreach (var e in Data.OfType("Enemy"))
        {
            var area = FightArea(state, e.Id);
            if (area is null || !Unlocked(state, area)) continue;
            if (state is not null && e.Json.TryGetProperty("Requirements", out var rq) && rq.ValueKind == JsonValueKind.Array && state.AllMet(rq) == false) continue;
            var masters = Masters.MastersFor(e.Id)
                .Where(m => state is null || m.UnlockRequirements.ValueKind != JsonValueKind.Array || state.AllMet(m.UnlockRequirements) != false)
                .Select(m => m.Id).ToList();
            if (slayer && masters.Count == 0) continue;
            list.Add(new TrainingTarget(e, area, masters));
        }
        return list;
    }

    /// <summary>The training search's input for a request (throws InvalidOperationException on a bad skill pick).</summary>
    private (TrainingInput Input, OptimizerContext Ctx, List<TrainingTarget> Targets) PrepareTraining(TrainRequest req,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? tasks = null, WorldSnapshot? world = null)
    {
        var skills = req.Skills.Select(s => GameData.Qualify("MelvorBase", s)).Distinct().ToList();
        if (skills.Count == 0) throw new InvalidOperationException("Pick at least one skill to train.");
        if (skills.FirstOrDefault(s => !TrainableSkills.Contains(s)) is { } bad) throw new InvalidOperationException($"{Skills.Name(bad)} isn't trained in combat.");
        var objective = new TrainingObjective(skills);
        if (!Data.OfType("AttackStance").Any(st => objective.Allows(Data, st.Id)))
            throw new InvalidOperationException($"No attack style trains {string.Join(" and ", objective.StanceSkills.Select(Skills.Name))} together.");
        var targets = TrainingTargets(skills.Contains(TrainingObjective.Slayer), world?.State(Data));
        if (tasks is not null && skills.Contains(TrainingObjective.Slayer))
            targets = targets.Where(t => tasks.ContainsKey(t.Enemy.Id)).Select(t => t with { Masters = tasks[t.Enemy.Id] }).ToList();

        var opt = new OptimizeRequest("", req.Combat, req.Scope, req.IncludeRare, req.Pinned, null, null, req.Toolbelt,
            req.Prayers, req.Imbuement, req.NonConsumableToolbelt);
        var first = targets.FirstOrDefault();
        var ctx = PrepareOptimizer(opt, first?.Enemy ?? Data.OfType("Enemy").First(), first?.Area, world);
        if (tasks is not null) ctx = ctx with { Input = ctx.Input with { SlayerTask = false, SlayerTargets = tasks } };
        return (new TrainingInput(ctx.Input, objective, targets, Math.Clamp(req.Simulate, 1, 40)) { UseAssignments = tasks is not null }, ctx, targets);
    }

    /// <summary>
    /// The planner's combat spot: the best training spot for these skills (items you have, the save's gear as the
    /// base), with its enemy, loadout and XP per hour per skill (Prayer included); null when there is no spot.
    /// </summary>
    internal TrainSpotDto? TrainingSpot(IReadOnlyList<string> skills, Action<string, int, int>? progress, CancellationToken cancel,
        PlanLoadoutDto? settings = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? tasks = null)
    {
        var (input, ctx, _) = PrepareTraining(PlanTrainRequest(skills, settings), tasks);
        var best = MultiLoadouts.Train(input, ctx.Player, Catalog, cancel,
            progress is null ? null : p => progress(p.Phase, p.Done, p.Total)).Spots.FirstOrDefault();
        return best is null ? null : SpotDto(best, ctx);
    }

    /// <summary>
    /// The planner's training spot searched again on the same enemy without some items (consumables the bank is short of);
    /// null when nothing fights it then.
    /// </summary>
    internal TrainSpotDto? TrainingSpotWithout(IReadOnlyList<string> skills, TrainingTarget target, IReadOnlySet<string> exclude, CancellationToken cancel,
        PlanLoadoutDto? settings = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? tasks = null)
    {
        var (input, ctx, _) = PrepareTraining(PlanTrainRequest(skills, settings), tasks);
        var retry = input with { Targets = [target], Top = 1 };
        var best = MultiLoadouts.Train(retry, ctx.Player, Catalog, cancel, null, exclude).Spots.FirstOrDefault();
        return best is null ? null : SpotDto(best, ctx);
    }

    /// <summary>Owned candidates, open fights and modifiers at a projected combat training decision.</summary>
    internal TrainingInput TrainingAt(WorldSnapshot world, string entity, PlanLoadoutDto? settings = null) =>
        TrainingAt(world, [entity], settings);

    internal TrainingInput TrainingAt(WorldSnapshot world, IReadOnlyList<string> skills, PlanLoadoutDto? settings)
    {
        var tasks = world.SlayerTasks.Values.Where(t => t.Progress < t.Length).SlayerTaskEnemies()
            .ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value.Select(t => t.MasterId).ToArray(), StringComparer.Ordinal);
        return PrepareTraining(PlanTrainRequest(skills, settings, world.State(Data)), tasks, world).Input;
    }

    /// <summary>The planner's training search: items you own, locked slots pinned empty, the plan's loadout settings.</summary>
    private TrainRequest PlanTrainRequest(IReadOnlyList<string> skills, PlanLoadoutDto? settings, PlayerState? projected = null)
    {
        var s = (settings ?? PlanLoadoutDto.Default).Normalized();
        return new TrainRequest(skills, null, "owned", false, LockedSlotPins(projected), null, s.Prayers, s.Imbuement, s.NonConsumableToolbelt, Simulate: 6);
    }

    /// <summary>
    /// Pins (empty) for every equipment and combat toolbelt slot the save hasn't unlocked yet (Ring Slot 2, utility
    /// slots…), as the Combat sim pins them by default, so a search never fills a slot you can't use.
    /// </summary>
    internal Dictionary<string, string?> LockedSlotPins(PlayerState? projected = null)
    {
        var state = projected ?? State;
        var pins = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (state is null) return pins;
        foreach (var slot in Data.OfType("EquipmentSlot"))
            if (lk.SlotLocked(slot, state) is not null) pins[slot.Id] = null;
        foreach (var (slotId, slot) in ToolbeltSlots(CombatFight.Entity))
            if (lk.SlotLocked(slot, state) is not null) pins[CombatOptimizer.ToolbeltPrefix + slotId] = null;
        return pins;
    }

    public TrainStatusDto StartTraining(TrainRequest req)
    {
        var (input, ctx, targets) = PrepareTraining(req);
        var baseNotes = ctx.Notes.ToList();

        TrainStatusDto Status(string id, JobSlot<TrainStatusDto>.Job job, string phase, int done, int total, IReadOnlyList<TrainingSpot> spots,
            IReadOnlyList<string> notes, bool finished, TrainingResult? r = null) =>
            new(id, phase, done, total, job.Clock.Elapsed.TotalMilliseconds, spots.Select(s => SpotDto(s, ctx)).ToList(), notes, finished, null,
                targets.Count, r?.Skipped ?? 0, r?.Screened ?? 0, r?.Simulated ?? 0, input.Objective.Skills);

        var job = _training.Start(new TrainStatusDto("", "starting", 0, targets.Count, 0, [], baseNotes, false, null, targets.Count, Skills: input.Objective.Skills), (job, cancel, report) =>
        {
            void Progress(TrainingProgress p) => report(Status(job.Id, job, p.Phase, p.Done, p.Total, p.Spots, baseNotes, false));
            var r = MultiLoadouts.Train(input, ctx.Player, Catalog, cancel, Progress);
            return Status(job.Id, job, "done", r.Spots.Count, r.Spots.Count, r.Spots, [.. baseNotes, .. r.Notes], true, r);
        });
        return TrainingStatus(job.Id)!;
    }

    public TrainStatusDto? TrainingStatus(string id)
    {
        if (_training.Get(id) is not { } job) return null;
        var s = job.Latest!;
        return s with { JobId = job.Id, ElapsedMs = job.Clock.Elapsed.TotalMilliseconds, Finished = job.Finished, Error = job.Error };
    }

    public bool CancelTraining(string id) => _training.Cancel(id);

    private TrainSpotDto SpotDto(TrainingSpot s, OptimizerContext ctx)
    {
        var xp = s.Best.Run.XpBySkill.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (s.Best.Run.PrayerXpPerHour > 0) xp[TrainingObjective.Prayer] = s.Best.Run.PrayerXpPerHour;
        var e = s.Target.Enemy;
        return new TrainSpotDto(lk.Ref("Enemy", e.Id) with { Icon = e.Icon }, s.Target.Area?.DisplayName ?? s.Target.Area?.Id, enemies.CombatLevel(e),
            s.Target.Masters.Select(m => lk.Ref("SlayerMaster", m)).ToList(), s.XpPerHour, s.ScreenXpPerHour, xp,
            CandidateDto(s.Best, ctx), s.Alternative is null ? null : CandidateDto(s.Alternative, ctx)) { Run = s.Best.Run, Target = s.Target };
    }
}
