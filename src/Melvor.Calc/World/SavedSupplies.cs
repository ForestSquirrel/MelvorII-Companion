using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A real change to the supply bank. An automated change needs no click.</summary>
public sealed record SupplyChange(string Label, bool Manual, IReadOnlyDictionary<string, double> Gives,
    IReadOnlyDictionary<string, double> Costs, IReadOnlyDictionary<string, double> Currencies);

/// <summary>
/// A per-item choice of the saved plots or the saved herd. The existing
/// lanes own every timer, harvest, replant, animal and payment. Each run
/// can wait for a particular input and let other work cover the wait.
/// </summary>
public sealed class SavedSupplies(IReadOnlyDictionary<string, string> sources, IFarmRates farm, IRanchRates ranch,
    PlanLists lists, Func<string, string> itemName, Func<string, string> plotName)
{
    public const string Plots = "farm:saved", Pastures = "ranch:saved";
    public static bool IsSource(string? key) => key is Plots or Pastures;
    public bool Supplies(string item) => IsSource(sources.GetValueOrDefault(item)) && !lists.Banned.Contains(item);
    internal bool Grows(string item) => sources.GetValueOrDefault(item) == Plots && !lists.Banned.Contains(item);
    internal bool HasPlots { get; } = sources.Values.Contains(Plots);
    private readonly bool _hasPastures = sources.Values.Contains(Pastures);
    private readonly RanchLane _herd = new(ranch);

    internal sealed record Order(string Item, double Missing);
    internal string WaitFor(string item) => sources[item] == Plots
        ? $"Wait for {itemName(item)} to grow" : $"Wait for {itemName(item)} from the pastures";

    public static string Shortfall(string? source, string name) => source == Plots
        ? $"The saved plots cannot supply enough {name}. Check the current crop, seeds and available planting materials."
        : $"The saved pastures cannot supply enough {name}. Check the animals, feed and enclosure maintenance.";

    internal string Shortfall(string item) => Shortfall(sources[item], itemName(item));

    internal IReadOnlyList<ILane> Lanes(WorldSnapshot start)
    {
        var lanes = new List<ILane>();
        if (HasPlots)
            foreach (var (id, p) in start.Plots)
                if (p.State != FarmingPlotSave.Locked && (p.Recipe is not null || p.Selected is not null))
                    lanes.Add(new FarmLane(id, farm) { SavedActions = true });
        if (_hasPastures) lanes.Add(_herd);
        return lanes;
    }

    private FarmCycle? Crop(WorldSnapshot w, FarmingPlotSave p)
    {
        bool empty = p.State == FarmingPlotSave.Empty;
        var id = empty ? p.Selected : p.Recipe;
        return id is null || p.State == FarmingPlotSave.Locked ? null
            : farm.Cycle(w, p.Plot, id, p.Compost ?? (empty ? p.SelectedCompost : null));
    }

    // Only a ranking estimate. The actual run waits for the events, so
    // the first batch can arrive earlier or later than a long-run mean.
    internal double? UnitHours(WorldSnapshot w, string item, double quantity)
    {
        double need = quantity > 0 ? quantity : 1;
        if (sources[item] == Pastures)
        {
            if (w.RanchClock?.Product is not { } at) return null;
            double count = _herd.Produce(w).Items.GetValueOrDefault(item);
            if (count < 1)
            {
                if (!CanRecover(w, item)) return null;
                count = 1;
            }
            return Math.Max(1e-9, (Math.Max(0, (at - w.Time).TotalHours) + Math.Ceiling(need / count) - 1) / need);
        }
        double first = double.PositiveInfinity, perHour = 0, batch = 0;
        foreach (var p in w.Plots.Values)
        {
            if (Crop(w, p) is not { IsFlower: false } c || c.Product != item) continue;
            bool empty = p.State == FarmingPlotSave.Empty;
            if (empty && new FarmLane(p.Plot, farm) { SavedActions = true }.Next(new(Funded(w), 0, w.Time, true)) is null) continue;
            double wait = empty ? c.GrowHours : p.State == FarmingPlotSave.Grown ? 0
                : p.Due is { } due ? Math.Max(0, (due - w.Time).TotalHours) : double.PositiveInfinity;
            if (!double.IsFinite(wait)) continue;
            double made = (p.State == FarmingPlotSave.Grown ? p.ProductQuantity : c.ProductPerHarvest) * (1 + c.Doubling);
            if (made <= 0) continue;
            first = Math.Min(first, wait);
            batch += made;
            perHour += made / Math.Max(1e-9, c.GrowHours);
        }
        return batch == 0 ? null : Math.Max(1e-9, (first + Math.Max(0, need - batch) / perHour) / need);
    }

    // A child can become productive. A hungry animal can be fed at the
    // next food tick. Maintenance never improves without an intervention.
    private bool CanRecover(WorldSnapshot w, string item)
    {
        foreach (var (id, land) in w.Pastures)
        {
            if (land.Enclosure is null || land.Maintenance <= 0) continue;
            foreach (var a in land.Animals)
            {
                var adult = a.GrowsAt is not null ? RanchLane.AdultMix : a.Variant;
                if (ranch.Animal(w, id, a.Animal, adult) is not { } r ||
                    !r.Phases.Any(p => p.Tick.Products.GetValueOrDefault(item) > 0)) continue;
                if (a.GrowsAt is not null || a.Hunger < 1 && r.FoodKeep < 1 && w.RanchClock?.Food is not null &&
                    r.Eats.All(e => !lists.Banned.Contains(e.Key) && (w.Stock(e.Key) >= e.Value || lists.Free.Contains(e.Key)))) return true;
            }
        }
        return false;
    }

    // Select just one event. Two plots can be ready at exactly the same
    // time but only one can spend the last seed or finish the order.
    internal (double At, LaneEvent Event)? Next(IReadOnlyList<ILane> lanes, LaneView view, Order? order,
        IReadOnlyDictionary<string, double>? crops, bool busy)
    {
        if (order is null && !busy) return null;
        string? waiting = order?.Item;
        string? source = waiting is null ? null : sources[waiting];
        if (!busy && source == Pastures && UnitHours(view.World, waiting!, order!.Missing) is null) return null;
        (double At, LaneEvent Event)? best = null;
        void Consider((double At, LaneEvent Event)? candidate)
        {
            if (candidate is not { } next) return;
            if (best is null || next.At < best.Value.At ||
                next.At == best.Value.At && WorldEvent.Compare(next.Event, best.Value.Event) < 0) best = next;
        }
        var paid = view with { World = Funded(view.World) };
        // A running supplier can overlap the growth of a second
        // ingredient. Only plant the amount existing plots won't cover.
        Dictionary<string, double>? growing = null;
        Dictionary<string, LaneEvent>? plant = null;
        foreach (var lane in lanes)
        {
            if (lane is not FarmLane) continue;
            var p = view.World.Plots[lane.Id];
            if (Crop(view.World, p) is not { IsFlower: false, Product: { } item } c || !Grows(item)) continue;
            if (lane.Next(paid) is not { } next) continue;
            bool wanted = item == waiting;
            bool preparing = crops?.ContainsKey(item) == true;
            if ((wanted || preparing) && p.State != FarmingPlotSave.Empty)
            {
                growing ??= [];
                double quantity = p.State == FarmingPlotSave.Grown ? p.ProductQuantity : c.ProductPerHarvest;
                growing[item] = growing.GetValueOrDefault(item) + quantity * (1 + c.Doubling);
            }
            switch (next.Event)
            {
                case PlotPlanted { Auto: false }:
                    if (wanted || preparing) (plant ??= []).TryAdd(item, next.Event);
                    continue;
                case PlotHarvested { Auto: false } when !wanted:
                    continue;
            }
            if (wanted || preparing || busy || source == Pastures) Consider(next);
        }
        if (plant is not null)
            foreach (var (item, action) in plant)
            {
                double need = item == waiting ? order!.Missing : crops![item] - view.World.Stock(item);
                if ((growing?.GetValueOrDefault(item) ?? 0) + 1e-9 < need) Consider((view.Hours, action));
            }
        // An unrelated pasture must never keep an impossible plot order
        // alive. Timed pasture output still accrues while the crop grows.
        if (_hasPastures && (busy || source == Pastures || best is not null))
            Consider(_herd.Next(paid));
        return best;
    }

    // On a transition the game tries harvest, or compost then planting.
    // Complete that chain before checking the goal or allowing another
    // choice. Loading an already-grown or empty plot never retriggers it.
    internal LaneEvent? AfterChange(ILane lane, LaneEvent e, LaneView view)
    {
        if (lane is not FarmLane plot || e is not (PlotGrown or PlotHarvested { Emptied: true } or PlotComposted)) return null;
        if (Crop(view.World, view.World.Plots[plot.Id]) is not { IsFlower: false, Product: { } item } || !Grows(item)) return null;
        return plot.AfterChange(view with { World = Funded(view.World) });
    }

    internal LaneOutcome Fire(ILane lane, LaneEvent e, LaneView view, out SupplyChange? change)
    {
        var w = view.World;
        var funded = Funded(w);
        var outcome = lane.Fire(e, view with { World = funded, ReportCosts = true });
        var next = outcome.World;
        change = null;
        if (!ReferenceEquals(funded, w))
        {
            // Exclusions and free inputs affect payments only. Never
            // turn an artificial balance into credit toward a stock goal.
            var bank = next.Bank;
            foreach (string id in lists.Free.Concat(lists.Banned))
            {
                double gained = Math.Max(0, next.Stock(id) - funded.Stock(id));
                bank = w.Bank.TryGetValue(id, out var old) || gained > 0
                    ? bank.SetItem(id, old with { Value = old.Value + gained }) : bank.Remove(id);
            }
            next = next with { Bank = bank };
            outcome = outcome with { World = next };
        }
        if (e is not (PlotPlanted or PlotComposted or PlotHarvested or RanchProduced or RanchFed or RanchTreats or AnimalDied)) return outcome;
        Dictionary<string, double> gives = [], costs = [], currencies = [];
        if (e is PlotHarvested { Item: { } product, Quantity: > 0 } picked) gives[product] = picked.Quantity;
        if (e is RanchProduced tick)
            foreach (var (item, quantity) in tick.Items)
                if (quantity > 0) gives[item] = quantity;
        if (outcome.Costs is { } paid)
            foreach (var (item, quantity) in paid)
                if (quantity > 0 && !lists.Free.Contains(item)) costs[item] = quantity;
        if (w.Currencies != next.Currencies)
            foreach (var (id, flow) in w.Currencies)
                if (flow.Value > next.Currencies.GetValueOrDefault(id).Value)
                    currencies[id] = flow.Value - next.Currencies.GetValueOrDefault(id).Value;
        string? label = e switch
        {
            PlotPlanted p => $"Plant {itemName(Crop(next, next.Plots[p.Plot])!.Product!)} on {plotName(p.Plot)}" +
                (p.AddCompost ? $" with {itemName(p.Compost!)}" : ""),
            PlotComposted c => $"Apply {itemName(c.Compost)} on {plotName(c.Plot)}",
            PlotHarvested { Item: { } id } h => $"Harvest {itemName(id)} on {plotName(h.Plot)}",
            RanchProduced when gives.Count > 0 => "Pasture production",
            RanchFed when costs.Count > 0 => "Animal feed",
            RanchTreats when costs.Count > 0 => "Animal treats",
            AnimalDied { Rebought: true } => "Replace animal",
            _ => null,
        };
        if (label is not null)
            change = new(label, e is PlotPlanted { Auto: false } or PlotHarvested { Auto: false }, gives, costs, currencies);
        return outcome;
    }

    private WorldSnapshot Funded(WorldSnapshot w)
    {
        if (lists.Banned.Count == 0 && lists.Free.Count == 0) return w;
        var bank = w.Bank.RemoveRange(lists.Banned);
        foreach (var id in lists.Free) bank = bank.SetItem(id, new Flow(int.MaxValue));
        return w with { Bank = bank };
    }
}
