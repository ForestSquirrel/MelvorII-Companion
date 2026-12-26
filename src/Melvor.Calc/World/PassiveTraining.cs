using System.Collections.Immutable;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Budget whole XP awards from the saved plots, mill or herd. Only the save can confirm an unlock.</summary>
public sealed record PassiveTraining : WorldGoal
{
    public PassiveTraining(GuildWork task) => Work = task;
    public string Entity => Work!.Pet?.Entity ?? Work.Subject!;
    public double Target(WorldSnapshot w, LuckLevel luck) => Work!.Pet is not null
        ? Work.PetTarget(w, luck) : ExperienceTable.XpForLevel((int)Work.Max);

    public WorldRun Forecast(WorldSnapshot start, SavedSupplies supplies, LuckLevel luck, CancellationToken cancel = default)
    {
        bool ranching = Work!.Key == "ranching";
        double goal = Target(start, luck);
        var w = start;
        supplies = ranching ? supplies.HerdForRun() : supplies.FarmForRun();
        var plots = ranching ? [] : supplies.TrainingPlots(w);
        var events = new List<TimedEvent>();
        var spans = new List<WorldStretch>();
        double t = 0, last = 0;
        var empty = ImmutableDictionary<string, double>.Empty;
        string? shortage = null;
        LaneView Now() => new(w, t, start.Time, true);
        bool Earned() => w.Xp.GetValueOrDefault(Entity).Value >= goal;
        void Wait()
        {
            if (t <= last) return;
            var label = ranching ? "Wait for Ranching XP" : "Wait for Farming XP";
            spans.Add(new WorldStretch(Work.Key, null, label, null, last, t, 0, 0, 0, 0, empty, empty, true)
                { SupplyItem = Entity });
            last = t;
        }
        WorldRun Stop(Stuck? failure = null)
        {
            Wait();
            events.Add(new(t, (WorldEvent?)failure ?? new GoalReached(Name), ImmutableHashSet<WorldInput>.Empty));
            return new(start, w with { Time = Now().TimeAt(t) }, spans, events, failure is null, t);
        }
        void Apply(LaneEvent e, LaneOutcome result, SupplyChange? change)
        {
            if (change?.Manual == true) Wait();
            w = result.World;
            events.Add(new(t, e, result.Touched) { Supply = change });
        }

        // A pet can take many years of game time. Limit the work even
        // with free inputs and a setup that earns little or no XP.
        const int limit = 100_000;
        (double At, LaneEvent Event)? due = null;
        while (!Earned())
        {
            cancel.ThrowIfCancellationRequested();
            if (events.Count >= limit) return Stop(new Stuck("The forecast reached its event limit. Check again after the next few harvests or animal purchases."));
            if (Now().TimeAt(t).Year >= 9998) return Stop(new Stuck(Stuck.DateLimit));
            if (!ranching)
            {
                if (supplies.NextFarm(plots, Now()) is not { } next)
                    return Stop(supplies.FarmRestock(start, w, plots));
                t = next.At;
                var lane = next.Lane;
                LaneEvent? e = next.Event;
                // A harvest can pay the last XP while also triggering
                // Auto Compost and Auto Plant at this very instant.
                do
                {
                    var result = supplies.Fire(lane, e, Now(), out var change);
                    if (ReferenceEquals(w, result.World)) return Stop(new Stuck("Check the saved crop and planting costs."));
                    Apply(e, result, change);
                    e = lane is FarmLane plot && e is PlotGrown or PlotHarvested { Emptied: true } or PlotComposted
                        ? supplies.AutoFarm(plot, Now(), e is PlotComposted) : null;
                }
                while (e is not null);
                continue;
            }

            // First petting pays 10 raw XP. Later requests affect
            // satisfaction and future hourly XP, without another award.
            int ready = supplies.Requests(w);
            if (ready > 0)
            {
                var pets = new AnimalsPetted(ready);
                var result = supplies.FireRanch(pets, Now(), out _);
                double xp = result.World.Xp.GetValueOrDefault(Entity).Value - w.Xp.GetValueOrDefault(Entity).Value;
                string label = ready == 1 ? "Pet one animal asking for attention" : $"Pet {ready} animals asking for attention";
                Apply(pets, result, new SupplyChange(label, true, empty, empty, empty) { Xp = xp });
                if (Earned()) break;
            }
            if (supplies.NextRepair(Now()) is { } repair)
            {
                var repaired = supplies.FireRanch(repair, Now(), out var receipt);
                if (receipt is null) return Stop(new Stuck("Check the current enclosure and repair costs."));
                Apply(repair, repaired, receipt);
                due = null;
                continue;
            }
            if (w.RanchClock?.Product is null && !supplies.HasUpcomingRanchXp(w))
                return Stop(new Stuck(shortage ?? "Start the production timer in an occupied pasture."));
            if (ready > 0 || due is null) due = supplies.NextRanch(Now());
            if (due is null) return Stop(new Stuck(shortage ?? "Keep animals in an active pasture with a running production timer."));
            t = due.Value.At;
            do
            {
                var e = due.Value.Event;
                if (e is AnimalDied { Rebought: false } death) shortage ??= supplies.ReplacementProblem(w, death);
                var result = supplies.FireRanch(e, Now(), out var change);
                Apply(e, result, change);
                due = supplies.NextRanch(Now());
            }
            while (due is { } same && same.At <= t + 1e-12 && events.Count < limit);
        }
        return Stop();
    }
}

public sealed partial class SavedSupplies
{
    internal SavedSupplies FarmForRun() => new(sources, farm.ForTraining(), ranch, lists, itemName, plotName);

    internal int Requests(WorldSnapshot w)
    {
        int count = 0;
        foreach (var (id, l) in w.Pastures)
            if (l.Purchased && l.Enclosure is not null)
                foreach (var a in l.Animals)
                    if (a.WantsPets && Pettable(w, id, a)) count++;
        return count;
    }

    // A feed or maintenance timer can keep ticking indefinitely with
    // production paused. Only new animals and a first pet can still earn XP.
    internal bool HasUpcomingRanchXp(WorldSnapshot w) =>
        w.Pastures.Any(kv => kv.Value.Purchased && kv.Value.Enclosure is not null &&
            kv.Value.Animals.Any(a => a.DiesAt is not null && kv.Value.AutoBuy.Contains(a.Animal) ||
                a.PetCount == 0 && a.WantsPetsAt is not null && Pettable(w, kv.Key, a)));

    internal FarmLane[] TrainingPlots(WorldSnapshot w) =>
        [.. w.Plots.Values.Where(p => p.State != FarmingPlotSave.Locked && (p.Recipe is not null || p.Selected is not null))
            .Select(p => Lane(p.Plot))];

    // Follow the saved selection on empty plots. Leave existing flowers
    // in place for their bonuses, without planting flowers for zero XP.
    private FarmCycle? TrainingCrop(WorldSnapshot w, FarmingPlotSave p)
    {
        if (p.State != FarmingPlotSave.Empty || p.Selected is not { } id ||
            farm.Cycle(w, p.Plot, id, p.Compost) is not { XpPerHarvest: > 0, Product: { } product } crop ||
            crop.LevelRequired > ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(farm.Skill).Value) ||
            lists.Banned.Contains(product)) return null;
        return crop;
    }

    internal (double At, ILane Lane, LaneEvent Event)? NextFarm(FarmLane[] lanes, LaneView view)
    {
        var paid = view with { World = Funded(view.World) };
        (double At, ILane Lane, LaneEvent Event)? first = _mill.Next(view) is { } batch ? (batch.At, _mill, batch.Event) : null;
        foreach (var lane in lanes)
        {
            var p = view.World.Plots[lane.Id];
            if (p.State == FarmingPlotSave.Empty && TrainingCrop(paid.World, p) is null) continue;
            if (p.Due is { } at && first is { } candidate && view.HoursAt(at) > candidate.At) continue;
            if (lane.Next(paid) is not { } next) continue;
            if (next.Event is PlotHarvested { Auto: false, Item: { } item } && lists.Banned.Contains(item)) continue;
            if (first is null || next.At < first.Value.At ||
                next.At == first.Value.At && WorldEvent.Compare(next.Event, first.Value.Event) < 0)
                first = (next.At, lane, next.Event);
        }
        return first;
    }

    internal LaneEvent? AutoFarm(FarmLane plot, LaneView view, bool composted)
    {
        var paid = view with { World = Funded(view.World) };
        var p = paid.World.Plots[plot.Id];
        if (p.State == FarmingPlotSave.Empty && TrainingCrop(paid.World, p) is null) return null;
        return plot.AfterChange(paid, composted);
    }

    internal Stuck FarmRestock(WorldSnapshot start, WorldSnapshot w, FarmLane[] plots)
    {
        var paid = Funded(w);
        foreach (var lane in plots.OrderByDescending(l =>
            TrainingCrop(paid, paid.Plots[l.Id]) is { } c ? c.XpPerHarvest * (1 + c.Regrows) /
                Math.Max(1e-9, c.GrowHours + c.Regrows * c.RegrowHours) : 0))
        {
            var p = paid.Plots[lane.Id];
            if (TrainingCrop(paid, p) is not { } crop) continue;
            var targets = new Dictionary<string, double>();
            var names = new List<string>();
            foreach (var (item, quantity) in crop.Required)
            {
                if (item == p.Compost || lists.Banned.Contains(item)) continue;
                double gap = Math.Ceiling(quantity - paid.Stock(item) - 1e-9);
                if (gap <= 0) continue;
                names.Add($"{gap:N0} × {itemName(item)}");
                targets[item] = start.OwnedStock(item) + gap;
            }
            if (targets.Count > 0 && !crop.Required.Keys.Any(lists.Banned.Contains))
                return new Stuck($"Get {string.Join(", ", names)} for one more planting on {plotName(lane.Id)}.")
                    { StockTargets = targets };
        }
        return new Stuck("Select a crop with available seeds on an unlocked plot, or load and start the Grain Mill.");
    }
}
