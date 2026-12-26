using Melvor.Calc.World;

namespace Melvor.Host;

/// <summary>Totals for one saved source on the chosen path. Wait is only time no activity could cover.</summary>
public sealed record WorldPassiveDto(string Skill, int Batches, int Manual, double? FirstHours, double WaitHours,
    IReadOnlyList<PlanQuantityDto> Supplies, IReadOnlyList<PlanQuantityDto> Products, int? GoalNumber = null);

internal sealed partial class WorldView
{
    // One summary per skill. Thousands of automatic feed and production
    // events must not crowd the manual instructions out of the timeline.
    private IReadOnlyList<WorldPassiveDto>? Passive(WorldRun? run, WorldPlanRates rates)
    {
        if (run is null || rates.Sources is not { } sources || !sources.Values.Any(SavedSupplies.IsSource)) return null;
        var reports = new List<WorldPassiveDto>();
        foreach (var group in run.Events.Where(e => e.Supply is not null).GroupBy(e =>
            e.Event is LaneEvent { Lane: RanchLane.LaneId } ? SavedSupplies.Pastures : SavedSupplies.Plots))
        {
            var costs = new Dictionary<string, double>(StringComparer.Ordinal);
            var products = new Dictionary<string, double>(StringComparer.Ordinal);
            int batches = 0, manual = 0;
            double? first = null;
            foreach (var e in group)
            {
                var change = e.Supply!;
                if (change.Manual) manual++;
                if (change.Gives.Keys.Any(item => sources.GetValueOrDefault(item) == group.Key))
                {
                    batches++;
                    first ??= e.Hours;
                }
                foreach (var (id, count) in change.Gives) products[id] = products.GetValueOrDefault(id) + count;
                foreach (var (id, count) in change.Costs.Concat(change.Currencies)) costs[id] = costs.GetValueOrDefault(id) + count;
            }
            double waited = run.Stretches.Where(s => !s.Running && s.SupplyItem is { } id && sources.GetValueOrDefault(id) == group.Key)
                .Sum(s => s.Hours);
            reports.Add(new(group.Key == SavedSupplies.Plots ? "farming" : "ranching", batches, manual, first, waited,
                planner.Quantities(costs), planner.Quantities(products)));
        }
        return reports.Count > 0 ? reports : null;
    }

    private WorldStretchDto ManualSupply(TimedEvent e)
    {
        var change = e.Supply!;
        return new(e.Hours, e.Hours, "manual", ((LaneEvent)e.Event).Lane, change.Label, 0, 0, 0, true,
            Production: new(1, false, planner.Quantities(change.Costs), planner.Quantities(change.Gives)));
    }
}
