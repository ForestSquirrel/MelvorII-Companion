// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record WorldSlayerDrawDto(ObjectRefDto Enemy, double Chance, bool Locked);

public sealed record WorldAssignmentDto(ObjectRefDto Master, ObjectRefDto? Enemy, int Progress, int Length, bool Extended,
    bool AutoSlayer, bool Locked, int Completed, IReadOnlyList<ObjectRefDto> Shared, IReadOnlyList<ObjectRefDto> Blocked,
    IReadOnlyList<WorldSlayerDrawDto> Draws);

public sealed record WorldAssignmentsDto(int Level, double Coins, IReadOnlyList<WorldAssignmentDto> Assignments);

/// <summary>Actual saved state. Target is the total completed at this master, wallet amount, Slayer level or additional XP for a pet.</summary>
public sealed record WorldSlayerStatusDto(WorldAssignmentDto Assignment, int Level, double Coins, string Measure, double Target);

public sealed record WorldSlayerCreditDto(ObjectRefDto Master, double Progress);
public sealed record WorldSlayerGainDto(int PaidKills, double Coins, IReadOnlyList<WorldSlayerCreditDto> Credits);
public sealed record WorldSlayerRiskDto(string Enemy, double DeathsPerHour, WorldDeathPenaltyDto? DeathPenalty);

/// <summary>Future costs and rewards belong to the single example whose stretches are shown.</summary>
public sealed record WorldSlayerPlanDto(WorldSlayerStatusDto Status, int Samples, double? ReachedChance, double? MedianHours,
    double ExampleHours, double CoinsGained, double XpGained, double Kills, IReadOnlyList<PlanQuantityDto> Supplies,
    int? MinLength, int? MaxLength, bool? AutoSelected, double? FirstDrawHours, bool MoreSteps, WorldSlayerRiskDto? Risk);

internal sealed partial class WorldView
{
    private static int SlayerLevel(WorldSnapshot w) => ExperienceTable.LevelFromXp(SlayerGoal.Experience(w), Planner.LevelCap);

    private ObjectRefDto MasterRef(string master) => lk.Ref("SlayerMaster", master) with { Icon = lk.Data.Get("SlayerMaster", master)?.Icon };

    private WorldAssignmentDto Assignment(WorldSnapshot w, string master, SlayerPool? pool)
    {
        var t = w.SlayerTasks.GetValueOrDefault(master);
        var shared = t?.EnemyId is { } id
            ? w.SlayerTasks.Values.Where(o => o.MasterId != master && o.EnemyId == id && o.Progress < o.Length)
                .Select(o => MasterRef(o.MasterId)).ToList() : [];
        var entries = pool?.Entries ?? [];
        // Several entries can draw the same enemy. Selection uses the master's first area for it.
        var draws = entries.GroupBy(e => e.Enemy, StringComparer.Ordinal).Select(g =>
            new WorldSlayerDrawDto(EnemyRef(g.Key), (double)g.Count() / entries.Count, g.First().Locked)).ToList();
        return new WorldAssignmentDto(MasterRef(master), t?.EnemyId is { } enemy ? EnemyRef(enemy) : null,
            t?.Progress ?? 0, t?.Length ?? 0, t?.Extended ?? false, t?.AutoSlayer ?? false, pool?.First(t?.EnemyId)?.Locked == true,
            (int)w.Statistics.GetValueOrDefault(SlayerGoal.CompletedKey(master)), shared, (t?.BlockedEnemies ?? []).Select(EnemyRef).ToList(), draws);
    }

    public WorldAssignmentsDto SlayerAssignments()
    {
        var w = Now();
        var pools = SimView.AssignmentPools(lk.Data, w);
        return new WorldAssignmentsDto(SlayerLevel(w), SlayerGoal.Balance(w),
            pools.Values.Where(p => w.SlayerTasks.GetValueOrDefault(p.Master) is { EnemyId: not null } t && t.Progress < t.Length)
                .Select(p => Assignment(w, p.Master, p)).ToList());
    }

    private WorldSlayerStatusDto SlayerStatus(WorldSnapshot w, SlayerGoal goal, int? level, IReadOnlyDictionary<string, SlayerPool> pools) =>
        new(Assignment(w, goal.Master, pools.GetValueOrDefault(goal.Master)), SlayerLevel(w), SlayerGoal.Balance(w),
            goal.Work?.Pet is null ? goal.Measure.ToString().ToLowerInvariant() : "xp",
            goal.Work?.Pet is null ? level ?? goal.Target : Math.Max(0, goal.Target - SlayerGoal.Experience(w)));

    private static string SlayerName(WorldSlayerStatusDto s) => s.Assignment.Master.Name + " · " + (s.Measure switch
    {
        "level" => $"Slayer level {s.Target:N0}",
        "coins" => $"{s.Target:N0} Slayer coins",
        "xp" => $"{s.Target:N0} more Slayer XP",
        _ => $"{s.Target:N0} total assignments",
    });

    private WorldSlayerGainDto SlayerGain(SlayerGain gain) => new(gain.PaidKills, gain.Coins,
        gain.Progress.Select(kv => new WorldSlayerCreditDto(MasterRef(kv.Key), kv.Value)).ToList());

    private JobStatusDto<WorldPlanResultDto> StartSlayer(SaveFile save, WorldSnapshot w, WorldPlanRequestDto req,
        IReadOnlyDictionary<string, WorldItemSourceDto>? selected, Action<JobStatusDto<WorldPlanResultDto>, string?>? observe, SkillTask? task = null)
    {
        var loadout = SearchLoadout(req, task?.Info);
        var pools = SimView.AssignmentPools(lk.Data, w);
        if (task is not null)
        {
            // A completed-task statistic fixes the master. For a level or pet goal
            // use the player's choice, defaulting to the nearest open draw.
            string? chosen = task.Info.Master?.Id ?? req.MasterId ?? pools.Values
                .Where(p => w.SlayerTasks.GetValueOrDefault(p.Master) is { EnemyId: not null } a && a.Progress < a.Length &&
                    p.First(a.EnemyId)?.Locked != true)
                .MinBy(p => w.SlayerTasks[p.Master].Length - w.SlayerTasks[p.Master].Progress)?.Master;
            req = req with { TaskId = null, MasterId = chosen, TargetLevel = task.Work?.Measure == GuildMeasure.Level ? (int)task.Info.Max : null };
        }
        if (req.MasterId is not { } master || !pools.TryGetValue(master, out var pool)
            || w.SlayerTasks.GetValueOrDefault(master) is not { EnemyId: not null } t || t.Progress >= t.Length)
        {
            if (task is null) throw new InvalidOperationException("Choose a master with an active Slayer assignment.");
            string why = task.Info.Master is { } fixedMaster ? $"Get an assignment from {fixedMaster.Name} first."
                : "Choose a Slayer master with an active assignment.";
            return _job.Start(new JobStatusDto<WorldPlanResultDto>("", "starting", 0, 1, 0, 0, false, null, null), (_, _, _) =>
                new("", "done", 1, 1, 1, 0, true, null, NoTaskRun(w, task, false, why) with { ReservedBank = Reserved(w), Sources = selected }), observe: observe).Status();
        }
        if (req.Skill is not null || req.TaskId is not null || req.SecondTaskId is not null || req.SecondFight is not null ||
            req.Enemy is not null || req.Kills is not null || req.MinHit is not null || req.Style is not null || req.Stance is not null ||
            req.Item is not null || req.Quantity is not null || req.Then is { Count: > 0 })
            throw new InvalidOperationException("A Slayer plan follows the chosen master’s assignments. Other targets and combat restrictions cannot be combined with it.");
        var goal = task is not null ? (SlayerGoal)task.Goal(w, master, LuckOf(req.Luck)) : req.Measure switch
        {
            "tasks" or null when req.TargetLevel is null && (req.Count is null or > 0) =>
                new SlayerGoal(master, SlayerMeasure.Tasks, w.Statistics.GetValueOrDefault(SlayerGoal.CompletedKey(master)) + (req.Count ?? 1)),
            "coins" when req.TargetLevel is null && req.Count is > 0 => new SlayerGoal(master, SlayerMeasure.Coins, req.Count.Value),
            "level" when req.Count is null && req.TargetLevel is >= 1 and <= Planner.LevelCap =>
                new SlayerGoal(master, SlayerMeasure.Level, ExperienceTable.XpForLevel(req.TargetLevel.Value)),
            _ => throw new InvalidOperationException($"Choose a positive assignment count or coin balance, or a Slayer level from 1 to {Planner.LevelCap}."),
        };
        var job = _job.Start(new JobStatusDto<WorldPlanResultDto>("", "starting", 0, 1, 0, 0, false, null, null), (_, cancel, report) =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var rates = new WorldPlanRates(planner, req.RateSettings() with { Loadout = loadout }, combatResupply: !req.FreeInputs)
            {
                Sources = req.Sources, Prices = req.Prices,
            };
            rates.Training.Cancellation = cancel;
            var options = Options(rates, req, TimeSpan.FromSeconds(4));
            // The highest pet preset can take more than 20,000 assignments before any supply breaks.
            options = options with { Loop = options.Loop with
            {
                Slayer = new SlayerDraws(pools), CombatSuppliers = false,
                MaxEvents = goal.Work?.Pet is null ? options.Loop.MaxEvents : 60_000,
            } };
            var forecast = SlayerForecast.Solve(w, rates, goal, options, (phase, done, total) =>
                report(new("", phase, done, total, 0, 0, false, null, null)), cancel);
            var run = forecast.Example;
            var status = SlayerStatus(w, goal, req.TargetLevel, pools);
            var draw = run.Events.FirstOrDefault(e => e.Event is SlayerCompleted c && c.Master == master);
            var completed = draw?.Event as SlayerCompleted;
            (int Min, int Max)? lengths = completed?.Next is null ? null : pool.Lengths(completed.DrawLevel, completed.LengthModifier);
            var fights = run.Stretches.Where(s => s.Skill == goal.Key && s.EnemyId is not null).ToList();
            var supplies = fights.SelectMany(s => s.Costs).GroupBy(p => p.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Sum(p => p.Value), StringComparer.Ordinal);
            // A level target can mean thousands of speculative draws. Keep the saved answer small
            // while counting all fights in its costs, time and safety warning.
            const int preview = 32;
            var steps = Stretches(run, goal.Key, preview + 1);
            var risk = fights.Where(s => s.DeathsPerHour > 0).MaxBy(s => s.DeathsPerHour) is { } worst
                ? new WorldSlayerRiskDto(worst.Name!, worst.DeathsPerHour, DeathPenalty(worst.DeathPenalty)) : null;
            var plan = new WorldSlayerPlanDto(status, forecast.Incomplete ? 0 : forecast.Times.Count, forecast.Incomplete ? null : forecast.ReachedChance,
                double.IsFinite(forecast.HoursAt(0.5)) ? forecast.HoursAt(0.5) : null, run.Hours, fights.Sum(s => s.Slayer?.Coins ?? 0),
                fights.Sum(s => s.Slayer?.Xp ?? 0), fights.Sum(s => s.Actions), planner.Quantities(supplies), lengths?.Min, lengths?.Max,
                completed?.Next is null ? null : completed.AutoSelected, draw?.Hours, steps.Count > preview, risk);
            string? why = forecast.Reached ? null
                : forecast.Incomplete && goal.Work?.Pet is not null
                    ? "The forecast reached its event limit before earning the XP. Try another master or a lower pet chance."
                : forecast.Incomplete ? "The forecast reached its event limit. Choose a smaller target for a time estimate."
                : status.Assignment.Locked ? "The current assignment is locked."
                : forecast.Times.Count > 1 ? $"Only {forecast.ReachedChance:P1} of sampled plans finish with these supplies and accessible enemies. The requested chance is {forecast.Luck.Quantile():P0}."
                : completed is not null && pool.Entries.Count == 0 ? "This master has no available enemies to draw next."
                : "No usable fight or supply route was found for this assignment.";
            cancel.ThrowIfCancellationRequested();
            var info = task is null ? null : TaskInfo(task, options.Luck, loadout);
            bool StartTracking() => forecast.Reached && !goal.Met(w) && Follow(save, w, rates, new AnyUpgrades(), goal.Key, goal, req.TargetLevel,
                new RunnablePolicy(options.Loop.IsFree), options, [], cancel, forecast: forecast, production: info);
            var result = new WorldPlanResultDto(task is null ? "slayer" : "skilltask", goal.Key,
                task?.Info.Skill.Name ?? SlayerName(status), status.Assignment.Master.Icon, status.Level,
                req.TargetLevel, null, null, forecast.Reached ? forecast.Hours : null, 0, forecast.Reached,
                NextOf(run, goal.Key, pet: task?.Info.Pet?.Name), [.. steps.Take(preview)], [], [], [], why, null, null, null,
                w.Time.ToString("o"), clock.Elapsed.TotalMilliseconds, plan.Samples, false, Slayer: plan, Production: info,
                ReservedBank: Reserved(w), Sources: selected, Shopping: forecast.Incomplete ? null : Shopping(run, rates),
                Passive: forecast.Incomplete ? null : Passive(run, rates), Gold: forecast.Incomplete ? null : rates.Gold(run))
                { Ledger = forecast.Incomplete ? null : Ledger(run) };
            return new JobStatusDto<WorldPlanResultDto>("", "done", 1, 1, 1, 0, true, null,
                Identify(CheckRoute(result, w, options.Luck, cancel, StartTracking), cancel) with { SearchMs = clock.Elapsed.TotalMilliseconds });
        }, observe: observe);
        return job.Status();
    }
}
