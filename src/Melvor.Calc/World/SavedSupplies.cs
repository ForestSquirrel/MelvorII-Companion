// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A real change to the supply bank. An automated change needs no click.</summary>
public sealed record SupplyChange(string Label, bool Manual, IReadOnlyDictionary<string, double> Gives,
    IReadOnlyDictionary<string, double> Costs, IReadOnlyDictionary<string, double> Currencies, double? TaskProgress = null)
{
    public double Xp { get; init; }
    public IReadOnlyDictionary<string, double>? Toolbelt { get; init; }
}

/// <summary>
/// A per-item choice of plots, the running Grain Mill or the saved herd. The existing
/// lanes own every timer, harvest, replant, animal and payment. Each run
/// can wait for a particular input and let other work cover the wait.
/// </summary>
public sealed partial class SavedSupplies(IReadOnlyDictionary<string, string> sources, IFarmRates farm, IRanchRates ranch,
    PlanLists lists, Func<string, string> itemName, Func<string, string> plotName,
    IReadOnlyDictionary<string, PlotChoice>? choices = null)
{
    public const string Plots = "farm:saved", ChosenPlots = "farm:choose", Pastures = "ranch:saved", Mill = "mill:saved";
    public static bool IsPlotSource(string? key) => key is Plots or ChosenPlots;
    public static bool IsSource(string? key) => IsPlotSource(key) || key is Pastures or Mill;
    public bool Supplies(string item) => IsSource(sources.GetValueOrDefault(item)) && !lists.Banned.Contains(item);
    /// <summary>Acquire missing planting materials through the ordinary supply search.</summary>
    public bool GatherPlanting { get; init; }
    internal bool Grows(string item) => IsPlotSource(sources.GetValueOrDefault(item)) && !lists.Banned.Contains(item);
    internal bool HasPlots { get; } = sources.Values.Any(IsPlotSource);
    private readonly bool _hasSavedPlots = sources.Values.Contains(Plots);
    private readonly bool _hasPastures = sources.Values.Contains(Pastures);
    private readonly bool _hasMill = sources.Values.Contains(Mill);
    private readonly RanchLane _herd = new(ranch);
    private readonly GrainMillLane _mill = new(farm);

    internal SavedSupplies HerdForRun() => new(sources, farm.ForTraining(), ranch.ForHerdForecast(), lists, itemName, plotName)
        { RepairPastures = RepairPastures };
    internal PlanLists Lists => lists;

    internal string? ReplacementProblem(WorldSnapshot world, AnimalDied death)
    {
        if (!world.Pastures[death.Land].AutoBuy.Contains(death.Animal))
            return "Enable Auto Buy for replacements.";
        var w = Funded(world);
        if (ranch.Animal(w, death.Land, death.Animal, null) is not { } price) return null;
        var missing = new List<string>();
        foreach (var (id, cost) in price.PriceCurrencies)
        {
            double balance = w.Currencies.GetValueOrDefault(id).Value;
            if (balance < cost) missing.Add($"{cost:N0} {(id == UnitCosts.Gold ? "GP" : itemName(id))} ({balance:N0} left)");
        }
        foreach (var (id, cost) in price.PriceItems)
            if (w.Stock(id) < cost) missing.Add($"{cost:N0} × {itemName(id)} ({(lists.Banned.Contains(id) ? "excluded" : $"{w.Stock(id):N0} left")})");
        return missing.Count == 0 ? null : $"Auto Buy ran short. One replacement needs {string.Join(", ", missing)}.";
    }

    internal (double At, LaneEvent Event)? NextRanch(LaneView view)
    {
        var next = _herd.Next(view with { World = Funded(view.World) });
        return next is { } herd && _mill.Next(view) is { } mill && mill.At <= herd.At ? mill : next;
    }

    internal LaneOutcome FireRanch(LaneEvent e, LaneView view, out SupplyChange? change) =>
        Fire(e is MillTimerFired ? _mill : _herd, e, view, out change, training: true);

    internal bool Pettable(WorldSnapshot w, string land, RanchingAnimalSave a) =>
        ranch.Animal(w, land, a.Animal, a.Variant)?.RequiresPets == true;

    internal sealed record Order(string Item, double Missing, string? HarvestRecipe = null);
    internal string WaitFor(string item) => IsPlotSource(sources[item])
        ? $"Wait for {itemName(item)} to grow" : sources[item] == Mill
        ? $"Wait for {itemName(item)} from the Grain Mill" : $"Wait for {itemName(item)} from the pastures";

    public static string Shortfall(string? source, string name) => source == ChosenPlots
        ? $"The chosen plots cannot supply enough {name}. Check the current crop, Farming level, seeds and requested compost."
        : source == Plots
        ? $"The saved plots cannot supply enough {name}. Check the current crop, seeds and available planting materials."
        : source == Mill
        ? $"The Grain Mill cannot supply enough {name}. Load its storage and start the matching recipe."
        : $"The saved pastures cannot supply enough {name}. Check the animals, feed and enclosure maintenance.";

    public string Shortfall(string item, WorldSnapshot? world = null, bool explainPlanting = false)
    {
        if (sources[item] == Mill && world?.GrainMill is { Recipe: { } recipe } mill &&
            farm.Mill(world, recipe) is { } batch && batch.Product == item)
        {
            var missing = batch.Costs.Where(kv => mill.Storage.GetValueOrDefault(kv.Key) < kv.Value)
                .Select(kv => $"{kv.Value - mill.Storage.GetValueOrDefault(kv.Key)} × {itemName(kv.Key)}").ToList();
            if (missing.Count > 0) return $"For another batch of {itemName(item)}, deposit {string.Join(", ", missing)} in the Grain Mill and restart it.";
        }
        if (world is not null && RepairShortfall(world, world, item) is { } repairs) return repairs.Why;
        if (world is not null && sources[item] == Pastures && PastureProblem(world, item) is { } problem)
            return $"The saved pastures cannot supply enough {itemName(item)}. {problem}";
        if (world is not null && (GatherPlanting || explainPlanting) && Grows(item) && PlantingMaterials(world, item, 1) is { } order)
        {
            var missing = order.Required.Where(kv => world.Stock(kv.Key) + 1e-9 < kv.Value || lists.Banned.Contains(kv.Key))
                .Select(kv => lists.Banned.Contains(kv.Key) ? $"{itemName(kv.Key)} (excluded)" :
                    $"{Math.Ceiling(kv.Value - world.Stock(kv.Key) - 1e-9):0} × {itemName(kv.Key)}");
            string hint = GatherPlanting || order.Blocked ? "Check the sources and protected stock."
                : "Turn on Gather missing planting supplies to plan how to get them.";
            return $"To plant {itemName(item)} on {plotName(order.Id)}, get {string.Join(", ", missing)}. {hint}";
        }
        return Shortfall(sources[item], itemName(item));
    }

    // Diagnose the end of the run. Other animals may have consumed the
    // same feed, and an enclosure can wear out after several good ticks.
    private string? PastureProblem(WorldSnapshot world, string item)
    {
        var w = Funded(world);
        bool producer = false, repair = false;
        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, land) in w.Pastures)
        {
            if (land.Enclosure is null) continue;
            foreach (var a in land.Animals)
            {
                if (Producer(w, id, a, item) is not { } r) continue;
                producer = true;
                repair |= land.Maintenance <= 0 || a.Safety <= 0;
                foreach (var (food, cost) in r.Eats)
                    if (cost > w.Stock(food) + 1e-9)
                        missing.Add(itemName(food) + (lists.Banned.Contains(food) ? " (excluded)" : ""));
            }
        }
        if (!producer) return "No animal that produces it remains in an active pasture.";
        var issues = new List<string>();
        if (missing.Count > 0) issues.Add($"Insufficient feed ({string.Join(", ", missing)}). Check the bank and reserves.");
        if (repair) issues.Add("Repair the worn enclosure to restore production.");
        return issues.Count == 0 ? null : string.Join(" ", issues);
    }

    internal IReadOnlyList<ILane> Lanes(WorldSnapshot start)
    {
        var lanes = new List<ILane>();
        if (HasPlots)
            foreach (var (id, p) in start.Plots)
                if (p.State != FarmingPlotSave.Locked && (choices?.ContainsKey(id) == true ||
                    _hasSavedPlots && (p.Recipe is not null || p.Selected is not null)))
                    lanes.Add(Lane(id));
        if (_hasPastures) lanes.Add(_herd);
        if ((_hasMill || _hasPastures) && start.GrainMill?.Due is not null) lanes.Add(_mill);
        return lanes;
    }

    private FarmLane Lane(string id) => new(id, farm) { SavedActions = true, Choice = choices?.GetValueOrDefault(id) };

    private FarmCycle? Crop(WorldSnapshot w, FarmingPlotSave p, string? target = null)
    {
        var choice = choices?.GetValueOrDefault(p.Plot);
        // Avoid calculating every other crop on each sampled seed drop.
        if (choice is null ? !_hasSavedPlots : target is not null && choice.Item != target) return null;
        if (p.State == FarmingPlotSave.Locked || choice?.Accepts(p) == false) return null;
        bool empty = p.State == FarmingPlotSave.Empty;
        if (choice is not null && empty) p = choice.ForPlanting(p);
        var id = empty ? p.Selected : p.Recipe;
        if (id is null || farm.Cycle(w, p.Plot, id, p.Compost ?? (empty ? p.SelectedCompost : null))
            is not { IsFlower: false, Product: { } item } cycle) return null;
        bool matches = choice is null ? sources.GetValueOrDefault(item) == Plots : choice.Item == item;
        return matches && Grows(item) ? cycle : null;
    }

    // The full transaction must be affordable when the lane runs. The
    // batch and duration are estimates for ranking a blocked supplier.
    internal sealed record Provision(string Id, string Label, IReadOnlyDictionary<string, double> Required,
        double Batch, double Hours, bool Blocked = false, bool Future = false);

    // Order one payment at a time. A harvest, side drop or preserved
    // input can change what is needed next. The lane spends the items.
    internal Provision? Materials(WorldSnapshot world, string item, double need, string? harvestRecipe = null)
    {
        if (need <= 1e-9 || lists.Banned.Contains(item)) return null;
        if (sources.GetValueOrDefault(item) == Pastures)
            return GatherUpkeep ? PastureSupplies(world, item, need) : null;
        return GatherPlanting && Grows(item) ? PlantingMaterials(world, item, need, harvestRecipe) : null;
    }

    // A disabled supply order still has a useful seed bill to show.
    private Provision? PlantingMaterials(WorldSnapshot world, string item, double need, string? harvestRecipe = null)
    {
        Provision? order = null;
        var funded = Funded(world);
        foreach (var p in world.Plots.Values)
        {
            if (Crop(world, p, item) is not { } c || c.Product != item) continue;
            if (harvestRecipe is not null && c.Recipe != harvestRecipe) continue;
            bool future = p.State != FarmingPlotSave.Empty;
            var choice = choices?.GetValueOrDefault(p.Plot);
            if (future)
            {
                // Include all regrowth from the current seed before ordering
                // a replacement. A saved plot might switch crops next time.
                int more = p.State switch
                {
                    FarmingPlotSave.Growing => c.Regrows,
                    FarmingPlotSave.Regrowing => p.RegrowsLeft - 1,
                    _ => p.RegrowsLeft,
                };
                need -= harvestRecipe is not null ? 1 + Math.Max(0, more)
                    : ExpectedHarvest(p, c) + Math.Max(0, more) * c.ProductPerHarvest * (1 + c.Doubling);
                if (need <= 1e-9) return null;
                if (p.State == FarmingPlotSave.Grown || choice is null && p.Selected != c.Recipe) continue;
            }
            if (ExperienceTable.SkillLevel(world.Xp.GetValueOrDefault(farm.Skill).Value) < c.LevelRequired) continue;
            // An affordable plot gets planted first. The saved compost
            // selection is optional. Only a named order requires a new one.
            if (!future && Lane(p.Plot).Next(new(funded, 0, world.Time, true)) is not null) return null;
            string? compost = choice?.Compost is null or PlotChoice.None ? null : choice.Compost;
            string? paid = future ? null : p.Compost;
            if (farm.Cycle(world, p.Plot, c.Recipe, paid ?? compost) is not { } cycle) continue;
            var costs = new Dictionary<string, double>(cycle.Required, StringComparer.Ordinal);
            if (paid is not null) costs.Remove(paid);
            foreach (var id in lists.Free) costs.Remove(id);
            // Outside items arrive instantly when needed. A side drop
            // during the current crop may yet reduce the shopping list.
            if (future)
                foreach (var id in cycle.Required.Keys)
                    if (sources.GetValueOrDefault(id) == Planner.BuySource) costs.Remove(id);
            if (costs.All(kv => funded.Stock(kv.Key) + 1e-9 >= kv.Value)) continue;
            bool blocked = costs.Keys.Any(lists.Banned.Contains);
            if (order is null || (blocked, future, costs.Count).CompareTo((order.Blocked, order.Future, order.Required.Count)) < 0)
                order = new(p.Plot, cycle.Recipe, costs, cycle.ProductPerHarvest * (1 + cycle.Doubling),
                    cycle.GrowHours, blocked, future);
        }
        return order;
    }

    private static double ExpectedHarvest(FarmingPlotSave p, FarmCycle c) =>
        (p.State == FarmingPlotSave.Grown ? p.ProductQuantity : c.ProductPerHarvest) * (1 + c.Doubling);

    // Only a ranking estimate. The actual run waits for the events, so
    // the first batch can arrive earlier or later than a long-run mean.
    internal double? UnitHours(WorldSnapshot w, string item, double quantity)
    {
        double need = quantity > 0 ? quantity : 1;
        if (sources[item] == Mill)
        {
            if (w.GrainMill?.Due is not { } due || _mill.Available(w) is not { } recipe || recipe.Product != item) return null;
            double wait = Math.Max(0, (due - w.Time).TotalHours) + (Math.Ceiling(need / recipe.Quantity) - 1) * recipe.IntervalTicks / 216000.0;
            return Math.Max(1e-9, wait / need);
        }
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
            if (Crop(w, p, item) is not { } c || c.Product != item) continue;
            bool empty = p.State == FarmingPlotSave.Empty;
            if (empty && Lane(p.Plot).Next(new(Funded(w), 0, w.Time, true)) is null) continue;
            double wait = empty ? c.GrowHours : p.State == FarmingPlotSave.Grown ? 0
                : p.Due is { } due ? Math.Max(0, (due - w.Time).TotalHours) : double.PositiveInfinity;
            if (!double.IsFinite(wait)) continue;
            double made = ExpectedHarvest(p, c);
            if (made <= 0) continue;
            first = Math.Min(first, wait);
            batch += made;
            perHour += made / Math.Max(1e-9, c.GrowHours);
        }
        return batch == 0 ? null : Math.Max(1e-9, (first + Math.Max(0, need - batch) / perHour) / need);
    }

    private RanchAnimal? Producer(WorldSnapshot w, string id, RanchingAnimalSave a, string item)
    {
        var adult = a.GrowsAt is not null ? RanchLane.AdultMix : a.Variant;
        var rate = ranch.Animal(w, id, a.Animal, adult);
        return rate?.Phases.Any(p => p.Tick.Products.GetValueOrDefault(item) > 0) == true ? rate : null;
    }

    // A child can become productive. A hungry animal can be fed at the
    // next food tick. Repairs need stock and a separate player action.
    private bool CanRecover(WorldSnapshot w, string item)
    {
        foreach (var (id, land) in w.Pastures)
        {
            if (land.Enclosure is null) continue;
            bool repair = Quote(land) is { } order && RanchLane.CanPay(Funded(w), order.Items, order.Currencies);
            if (land.Maintenance <= 0 && !repair) continue;
            foreach (var a in land.Animals)
            {
                if (Producer(w, id, a, item) is not { } r) continue;
                if (repair && a.Hunger > 0 || a.GrowsAt is not null || a.Hunger < 1 && r.FoodKeep < 1 && w.RanchClock?.Food is not null &&
                    r.Eats.All(e => !lists.Banned.Contains(e.Key) && (w.Stock(e.Key) >= e.Value || lists.Free.Contains(e.Key) ||
                        _mill.Available(w)?.Product == e.Key))) return true;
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
        var repair = source == Pastures ? NextRepair(view, waiting) : null;
        if (!busy && repair is null && source is Pastures or Mill && UnitHours(view.World, waiting!, order!.Missing) is null) return null;
        (double At, LaneEvent Event)? best = null;
        bool advancing = busy || source is Pastures or Mill;
        void Consider((double At, LaneEvent Event)? candidate, bool needed = true)
        {
            if (candidate is not { } next) return;
            advancing |= needed;
            if (best is null || next.At < best.Value.At ||
                next.At == best.Value.At && WorldEvent.Compare(next.Event, best.Value.Event) < 0) best = next;
        }
        var paid = view with { World = Funded(view.World) };
        // A running supplier can overlap the growth of a second
        // ingredient. Only plant the amount existing plots won't cover.
        Dictionary<string, double>? growing = null;
        Dictionary<string, LaneEvent>? prepare = null;
        foreach (var lane in lanes)
        {
            if (lane is not FarmLane plot) continue;
            var p = view.World.Plots[lane.Id];
            if (Crop(view.World, p) is not { Product: { } item } c) continue;
            if (lane.Next(paid) is not { } next) continue;
            bool wanted = item == waiting;
            if (wanted && order?.HarvestRecipe is { } recipe && c.Recipe != recipe) continue;
            bool preparing = crops?.ContainsKey(item) == true;
            if (view.Online && (wanted || preparing) && plot.Choice is { } choice &&
                choice.BeforeHarvest(p, c, itemName, plotName(p.Plot), paid.World.Stock) is { } setup)
            {
                return (view.Hours, setup);
            }
            if ((wanted || preparing) && p.State != FarmingPlotSave.Empty)
            {
                growing ??= [];
                growing[item] = growing.GetValueOrDefault(item) +
                    (wanted && order?.HarvestRecipe is not null ? 1 : ExpectedHarvest(p, c));
            }
            switch (next.Event)
            {
                case PlotPlanted { Auto: false }:
                    if (wanted || preparing) (prepare ??= []).TryAdd(item, next.Event);
                    continue;
                case PlotHarvested { Auto: false } when !wanted:
                    // Harvest early only if a further cycle is needed.
                    if (preparing) (prepare ??= []).TryAdd(item, next.Event);
                    continue;
            }
            // While another crop grows, all selected plots still reach their
            // timers and run paid automation. Don't hand-harvest them early.
            Consider(next, wanted || preparing);
        }
        if (prepare is not null)
            foreach (var (item, action) in prepare)
            {
                double need = item == waiting ? order!.Missing : crops![item] - view.World.Stock(item);
                if ((growing?.GetValueOrDefault(item) ?? 0) + 1e-9 < need) Consider((view.Hours, action));
            }
        // Neither another plot nor a pasture can keep a blocked order alive.
        if (!advancing) return null;
        if (_hasMill || _hasPastures) Consider(_mill.Next(view));
        if (_hasPastures) Consider(_herd.Next(paid));
        if (repair is not null) Consider((view.Hours, repair));
        return best;
    }

    // On a transition the game tries harvest, or compost then planting.
    // Complete that chain before checking the goal or allowing another
    // choice. Loading an already-grown or empty plot never retriggers it.
    private LaneEvent? AfterChange(FarmLane plot, LaneEvent e, LaneView view, bool training)
    {
        // Fire already applied the item lists to this snapshot.
        var p = view.World.Plots[plot.Id];
        if (training)
        {
            if (p.State == FarmingPlotSave.Empty && TrainingCrop(view.World, p) is null) return null;
        }
        else if (Crop(view.World, p) is null || p.State == FarmingPlotSave.Empty && plot.Choice is { } choice && p.Selected != choice.Recipe)
            return null;
        return plot.AfterChange(view, e is PlotComposted);
    }

    internal LaneOutcome Fire(ILane lane, LaneEvent e, LaneView view, out SupplyChange? change, bool training = false)
    {
        if (lane is GrainMillLane mill)
        {
            // Lists alter what the plan may spend from the bank. They
            // cannot add ingredients to an already loaded mill.
            var result = mill.Complete(view, out var batch);
            change = batch is null ? null : new("Grain Mill", false,
                new Dictionary<string, double> { [batch.Product] = batch.Quantity },
                batch.Costs.ToDictionary(c => c.Key, c => (double)c.Value), new Dictionary<string, double>()) { Xp = batch.Xp };
            return result;
        }
        var w = view.World;
        var funded = Funded(w);
        var paidView = view with { World = funded, ReportCosts = true };
        var outcome = lane is FarmLane plot
            ? plot.Fire(e, paidView, current => AfterChange(plot, e, current, training))
            : lane.Fire(e, paidView);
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
        // Finish the game's tick before spending products or declaring
        // success. Feed and upkeep can be due on the same tick.
        if (!training && lane is RanchLane herd && herd.Next(view with { World = Funded(next) }) is { } due && due.At <= view.Hours + 1e-12)
            outcome = outcome with { Automatic = due.Event };
        if (e is not (PlotPlanted or PlotConfigured or PlotComposted or PlotGrown or PlotHarvested or RanchProduced or RanchFed or RanchTreats or AnimalDied or AnimalsPetted or HerdPurchase or EnclosureRepair)) return outcome;
        string skill = lane is FarmLane ? farm.Skill : ranch.Skill;
        var tools = PassiveTools.Spent(w, next, skill);
        if (e is PlotGrown && tools is null) return outcome;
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
            PlotConfigured setup => setup.Label,
            PlotGrown => "Crop growth",
            PlotPlanted p => $"Plant {choices?.GetValueOrDefault(p.Plot)?.CropName ?? itemName(farm.Cycle(next, p.Plot, p.Recipe, p.Compost)?.Product ?? p.Recipe)} on {plotName(p.Plot)}" +
                (p.AddCompost ? $" with {itemName(p.Compost!)}" : ""),
            PlotComposted { Applied: false } c => $"Auto Compost on {plotName(c.Plot)} ran out of {itemName(c.Compost)}",
            PlotComposted c => $"Apply {itemName(c.Compost)} on {plotName(c.Plot)}",
            PlotHarvested { Item: { } id } h => $"Harvest {itemName(id)} on {plotName(h.Plot)}",
            RanchProduced p when gives.Count > 0 || p.Xp > 0 => "Pasture production",
            RanchFed when costs.Count > 0 || tools is not null => "Animal feed",
            AnimalsPetted pets when !ReferenceEquals(w.Pastures, next.Pastures) =>
                pets.Count == 1 ? "Pet one animal asking for attention" : $"Pet {pets.Count} animals asking for attention",
            RanchTreats when costs.Count > 0 => "Animal treats",
            AnimalDied { Rebought: true } => "Replace animal",
            HerdPurchase order when !ReferenceEquals(outcome.World.Pastures, w.Pastures) => order.Label,
            EnclosureRepair repair when !ReferenceEquals(outcome.World.Pastures, w.Pastures) => repair.Label,
            _ => null,
        };
        if (label is not null)
        {
            change = new(label, e is AnimalsPetted or PlotConfigured or PlotPlanted { Auto: false } or PlotHarvested { Auto: false } or HerdPurchase or EnclosureRepair,
                gives, costs, currencies, e is HerdPurchase { Animal: not null } ? 1 : null)
                { Xp = next.Xp.GetValueOrDefault(skill).Value - w.Xp.GetValueOrDefault(skill).Value, Toolbelt = tools };
        }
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
