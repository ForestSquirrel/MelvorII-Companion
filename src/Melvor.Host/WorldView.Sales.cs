// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record WorldSaleDto(long UnitGp, long Available, bool Locked);

internal sealed partial class WorldView
{
    // A player can sell several stacks in one bank visit. Allocate sales since this
    // list started to the earliest matching goal first, including across handoffs.
    private static Dictionary<int, double> SaleStarts(WorldSnapshot w, WorldSequenceGoalDto[] goals)
    {
        var starts = new Dictionary<int, double>();
        var next = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < goals.Length; i++)
        {
            if (goals[i] is not { Mode: "sell", Item: { } id, Quantity: { } count }) continue;
            starts[i] = next.GetValueOrDefault(id, BankSale.Sold(w, id));
            next[id] = starts[i] + count;
        }
        return starts;
    }

    private PlannedGoal SalePreview(WorldSnapshot w, WorldPlanRequestDto step, int done, CancellationToken cancel)
    {
        var item = lk.Ref("Item", step.Item!);
        int target = step.Quantity!.Value;
        int remaining = target - done;
        var sale = BankSale.Plan(lk.Data, w, item.Id, remaining, step.Keep?.GetValueOrDefault(item.Id) ?? 0, includesEquipped: true);
        var info = new WorldProductionDto(item.Name, target, done, false, Item: item.Id,
            Sale: new(sale.UnitGp, sale.Available, sale.Locked));
        string? blocked = remaining == 0 ? null
            : step.Blacklist?.Contains(item.Id) == true ? $"{item.Name} is excluded from this plan."
            : sale.Locked ? $"{item.Name} is locked in the bank. The game disables selling this stack."
            : sale.UnitGp <= 0 ? $"{item.Name} has no positive sale price in GP."
            : sale.Available < remaining ? $"Only {sale.Available:N0} × {item.Name} available to sell after equipment and reserves. Collect {remaining - sale.Available:N0} more before this sale."
            : sale.Gold?.Earned == 0 ? "There is no room in the wallet for this sale."
            : null;
        bool ready = blocked is null && remaining > 0;
        var bill = ready ? step.Prices!.Report(sale.Gold!.Value, cancel) : null;
        string action = ready ? $"Sell {remaining:N0} × {item.Name} for {bill!.Earned:N0} GP" : "";
        var next = ready ? new WorldNextDto("manual", action, 0,
            $"Use Sell in the bank at {sale.UnitGp:N0} GP each. Following checks the saved number sold.") : null;
        double? hours = blocked is null ? 0 : null;
        var result = new WorldPlanResultDto("sequence", "sell", item.Name, item.Icon, null, null, null, hours, hours,
            0, blocked is null, next, [],
            [], [], [], blocked, null, null, null, w.Time.ToString("o"), 0, 0, false, Production: info, Gold: bill);
        if (bill is not null)
        {
            var gp = planner.ItemRef(UnitCosts.Gold);
            result = result with
            {
                Stretches = [new(0, 0, "manual", item.Id, action, 0, 0, 0, true)
                {
                    Work = new(null, 0, null, null, null, null, [new(item, remaining)], [new(gp, bill.Earned)]),
                }],
                Ledger = new(0, [new(item, w.Stock(item.Id), -remaining, remaining, 0, 0),
                    new(gp, bill.Start, bill.Earned, 0, bill.Earned, 0)], [], []),
            };
        }
        return new(result, SaleEnd: ready ? sale.End : null);
    }

    private sealed class Selling(Guid character, DateTime start) : TrackedPlan(character, start);

    private Selling StartSale(SaveFile save, WorldSnapshot w, GoalList list, IReadOnlyDictionary<string, long>? reserve,
        int saves, CancellationToken cancel)
    {
        var tracking = new Selling(save.Header.Uuid, w.Time) { Reserve = reserve, List = list };
        tracking.Status = SaleStatus(list, w, saves, cancel);
        return tracking;
    }

    private WorldTrackDto SaleStatus(GoalList list, WorldSnapshot w, int saves, CancellationToken cancel = default)
    {
        var step = list.Request.Sequence![list.Index].Request(list.Request);
        int done = list.Sold(w, list.Index);
        bool complete = done >= step.Quantity;
        var r = SalePreview(w, step, done, cancel).Result;
        return new(true, "sell", r.SkillName, null, r.Next?.What,
            complete ? "complete" : r.Reached ? "ready to sell" : "waiting for sale",
            null, r.BestHours, null, saves == 0 ? null : w.Time.ToString("o"), [], false, false,
            r.OutOfReach, saves, list.Drift, driftLog)
        {
            ReservedBank = Reserved(w), Production = r.Production, Gold = r.Gold,
            Sequence = list.Progress(w, complete, r.Production),
            CurrentRoute = r.Ledger is { } ledger && (saves > 0 || list.Index > 0)
                ? new(() => new(ledger, r.Stretches, false, r.Next)) : null,
        };
    }
}
