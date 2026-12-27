// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>Totals for one saved source on the chosen path. Wait is only time no activity could cover.</summary>
public sealed record WorldPassiveDto(string Skill, int Batches, int Manual, double? FirstHours, double WaitHours,
    IReadOnlyList<PlanQuantityDto> Supplies, IReadOnlyList<PlanQuantityDto> Products, int? GoalNumber = null, bool ChosenPlots = false,
    double? TaskProgress = null, bool GrainMill = false, double? Xp = null, IReadOnlyList<PlanQuantityDto>? Toolbelt = null);

/// <summary>Actual XP awards covered by the forecast, including the funded part of a blocked route.</summary>
public sealed record WorldPassiveXpDto(double From, double To, double Target, int Level, double Hours, double? PetChance, bool Truncated);

internal sealed partial class WorldView
{
    private const int PassiveSteps = 120;

    private static WorldPassiveXpDto PassiveXp(WorldRun run, WorldProductionDto info)
    {
        string entity = info.Guild!.Skill.Id;
        double from = run.Start.Xp.GetValueOrDefault(entity).Value, to = run.End.Xp.GetValueOrDefault(entity).Value;
        var target = info.Pet is { } pet ? from + pet.AdditionalXp : ExperienceTable.XpForLevel((int)info.Target);
        double? chance = info.Pet is { } p ? -double.ExpM1(-Math.Max(0, to - from) / p.ScaleFactor) : null;
        return new(from, to, target, ExperienceTable.SkillLevel(to), run.Hours, chance,
            run.Stretches.Count + run.Events.Count(e => e.Supply?.Manual == true) > PassiveSteps);
    }

    private WorldPlanResultDto PassivePlan(SaveFile save, WorldSnapshot world, WorldPlanRates rates, WorldPlanRequestDto req,
        SkillTask task, PassiveTraining goal, CancellationToken cancel)
    {
        var opts = Options(rates, req, TimeSpan.FromSeconds(3));
        var supplies = SavedLanes(rates, req);
        opts = opts with { Loop = opts.Loop with { Passive = supplies } };
        var run = goal.Forecast(world, supplies, opts.Luck, cancel, opts.Loop.GuildProgress);
        var info = TaskInfo(task, opts.Luck);
        var xp = PassiveXp(run, info);
        var failure = run.Events.LastOrDefault()?.Event as Stuck;
        bool tracking = run.Reached && Follow(save, world, rates, new AnyUpgrades(), task.Info.Key, goal, null,
            new ProductionPolicy(), opts, [], cancel, production: info, initialRun: run);
        return NoTaskRun(world, task, run.Reached, failure?.Why ?? "") with
        {
            BaselineHours = null, BestHours = run.Reached ? run.Hours : null, Tracking = tracking,
            Production = info with { PassiveXp = xp },
            Next = xp.To > xp.From ? NextOf(run, task.Info.Key, production: goal) : null,
            Stretches = Stretches(run, task.Info.Key, PassiveSteps, goal), Ledger = Ledger(run),
            Passive = Passive(run, rates, training: true), Gold = rates.Gold(run),
            StockTargets = failure?.StockTargets is { } items ? planner.Quantities(items) : null,
        };
    }

    private WorldPlanResultDto RanchPlan(SaveFile save, WorldSnapshot world, WorldPlanRates rates, WorldPlanRequestDto req,
        SkillTask task, RanchGoal goal, CancellationToken cancel)
    {
        var opts = Options(rates, req, TimeSpan.FromSeconds(3));
        var herd = SavedLanes(rates, req);
        opts = opts with { Loop = opts.Loop with { Passive = herd } };
        var run = goal.Forecast(world, herd, cancel);
        if (!run.Reached)
        {
            var failure = run.Events.LastOrDefault()?.Event as Stuck;
            return NoTaskRun(world, task, false, failure?.Why ?? "Check the saved herd.") with
            {
                StockTargets = failure?.StockTargets is { } items ? planner.Quantities(items) : null,
            };
        }
        bool tracking = Follow(save, world, rates, new AnyUpgrades(), task.Info.Key, goal, null,
            new ProductionPolicy(), opts, [], cancel, production: TaskInfo(task), initialRun: run);
        return NoTaskRun(world, task, true, "") with
        {
            BaselineHours = null, BestHours = run.Hours, Tracking = tracking,
            Next = NextOf(run, task.Info.Key, production: goal), Stretches = Stretches(run, task.Info.Key, production: goal),
            Passive = Passive(run, rates, ranchTask: true), Gold = rates.Gold(run), Ledger = Ledger(run),
        };
    }

    // One summary per source. Thousands of automatic feed and production
    // events must not crowd the manual instructions out of the timeline.
    private IReadOnlyList<WorldPassiveDto>? Passive(WorldRun? run, WorldPlanRates rates, bool ranchTask = false, bool training = false)
    {
        var sources = rates.Sources;
        if (run is null || !ranchTask && !training && sources?.Values.Any(SavedSupplies.IsSource) != true) return null;
        // Plots and the mill run together. Attribute the wait to one source
        // even when the mill alone earns the remaining Farming XP.
        var farmWait = training && !run.Events.Any(e => e.Supply is not null && e.Event is not (MillTimerFired or PlotGrown))
            ? SavedSupplies.Mill : SavedSupplies.Plots;
        var reports = new List<WorldPassiveDto>();
        foreach (var group in run.Events.Where(e => e.Supply is not null).GroupBy(e => e.Event switch
        {
            LaneEvent { Lane: RanchLane.LaneId } => SavedSupplies.Pastures,
            MillTimerFired => SavedSupplies.Mill,
            _ => SavedSupplies.Plots,
        }))
        {
            bool Selected(string id) => training || (group.Key == SavedSupplies.Plots ? SavedSupplies.IsPlotSource(sources?.GetValueOrDefault(id))
                : group.Key == SavedSupplies.Pastures && ranchTask || sources?.GetValueOrDefault(id) == group.Key);
            var costs = new Dictionary<string, double>(StringComparer.Ordinal);
            var products = new Dictionary<string, double>(StringComparer.Ordinal);
            var tools = new Dictionary<string, double>(StringComparer.Ordinal);
            int batches = 0, manual = 0;
            double xp = 0;
            double? first = null, credit = null;
            foreach (var e in group)
            {
                var change = e.Supply!;
                xp += change.Xp;
                if (change.Toolbelt is { } spent)
                    foreach (var (id, count) in spent) tools[id] = tools.GetValueOrDefault(id) + count;
                if (change.TaskProgress is { } amount) credit = (credit ?? 0) + amount;
                if (change.Manual) manual++;
                if (group.Key == SavedSupplies.Mill || change.Gives.Keys.Any(Selected))
                {
                    batches++;
                    first ??= e.Hours;
                }
                foreach (var (id, count) in change.Gives) products[id] = products.GetValueOrDefault(id) + count;
                foreach (var (id, count) in change.Costs.Concat(change.Currencies)) costs[id] = costs.GetValueOrDefault(id) + count;
            }
            double waited = run.Stretches.Where(s => !s.Running && s.SupplyItem is { } id && (training
                ? group.Key == SavedSupplies.Pastures && id == Melvor.Calc.Ranching.Entity ||
                    id == Melvor.Calc.Farming.Entity && group.Key == farmWait
                : Selected(id)))
                .Sum(s => s.Hours);
            reports.Add(new(group.Key == SavedSupplies.Pastures ? "ranching" : "farming", batches, manual, first, waited,
                planner.Quantities(costs), planner.Quantities(products),
                ChosenPlots: group.Key == SavedSupplies.Plots && sources?.Values.Contains(SavedSupplies.ChosenPlots) == true,
                TaskProgress: credit, GrainMill: group.Key == SavedSupplies.Mill, Xp: training ? xp : null,
                Toolbelt: tools.Count > 0 ? planner.Quantities(tools) : null));
        }
        return reports.Count > 0 ? reports : null;
    }

    private WorldStretchDto ManualSupply(TimedEvent e)
    {
        var change = e.Supply!;
        return new(e.Hours, e.Hours, "manual", ((LaneEvent)e.Event).Lane, change.Label, 0, 0, 0, true,
            Production: new(1, change.TaskProgress > 0, planner.Quantities(change.Costs.Concat(change.Currencies)
                .ToDictionary(x => x.Key, x => x.Value)), planner.Quantities(change.Gives),
                TaskProgress: change.TaskProgress));
    }
}
