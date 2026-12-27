// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Passive rate sources for save checks only. The plan itself still has its own lane policy.</summary>
public sealed record SaveLanes(IFarmRates? Farming, IRanchRates? Ranching)
{
    internal LaneCheck Begin(WorldSnapshot from, WorldSnapshot to) => new(this, from, to);

    /// <summary>Check an interval without a known active action (idle, or more than one activity).</summary>
    public LaneCheck Check(WorldSnapshot from, WorldSnapshot to, double share = 0.02, double cap = OfflineCap.BaseHours)
    {
        var replay = Begin(from, to);
        replay.Finish(null, share, cap);
        return replay;
    }
}

/// <summary>
/// One interval's plots and pastures. They share the active action's inventory and clocks. Production
/// counters, where available, tell us how much actually came from a lane, even if it was spent or sold.
/// </summary>
public sealed class LaneCheck
{
    private readonly SaveLanes _rates;
    private readonly WorldSnapshot _from, _to;
    private readonly List<ILane> _lanes = [];
    private readonly List<FlowCheck> _flows = [];
    private readonly Dictionary<string, double> _farm = new(StringComparer.Ordinal), _ranch = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _active = new(StringComparer.Ordinal), _tolerance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _activeCurrencies = new(StringComparer.Ordinal);
    private readonly List<PlotHarvested> _harvests = [];
    private readonly List<RanchProduced> _ticks = [];

    internal IReadOnlyList<ILane> Lanes => _lanes;
    public IReadOnlyList<FlowCheck> Flows => _flows;

    internal LaneCheck(SaveLanes rates, WorldSnapshot from, WorldSnapshot to)
    {
        _rates = rates;
        _from = from;
        _to = to;
        if (rates.Farming is { } farm)
        {
            foreach (var (id, p) in from.Plots)
            {
                // In the game automation fires on a state change. It doesn't retry every empty
                // plot with a selection or collect a crop that was already waiting in the save.
                if (p.State is FarmingPlotSave.Growing or FarmingPlotSave.Regrowing or FarmingPlotSave.ProvidingBonus)
                    _lanes.Add(new ObservedLane(new FarmLane(id, farm) { SavedActions = true }, _farm, this));
            }
            if (from.GrainMill?.Due is not null)
                _lanes.Add(new ObservedLane(new GrainMillLane(farm), _farm, this));
        }
        if (rates.Ranching is { } ranch && from.RanchClock is not null && from.Pastures.Values.Any(p => p.Animals.Count > 0))
            _lanes.Add(new ObservedLane(new RanchLane(ranch), _ranch, this));
    }

    // Only automatic work can be predicted. The player being online never guarantees a manual harvest.
    private sealed class ObservedLane(ILane lane, Dictionary<string, double> balance, LaneCheck check) : ILane
    {
        public string Id => lane.Id;
        public (double At, LaneEvent Event)? Next(LaneView view) => lane.Next(view with { Online = false });
        public WorldSnapshot Delay(WorldSnapshot world, TimeSpan by) => lane.Delay(world, by);
        public LaneOutcome Fire(LaneEvent e, LaneView view)
        {
            var outcome = lane.Fire(e, view with { Online = false });
            if (e is PlotHarvested h) check._harvests.Add(h);
            if (e is RanchProduced p) check._ticks.Add(p);
            if (view.World.Currencies != outcome.World.Currencies && check._inAction)
                foreach (var (id, value) in outcome.World.Currencies)
                    check._activeCurrencies[id] = check._activeCurrencies.GetValueOrDefault(id) + value.Value - view.World.Currencies.GetValueOrDefault(id).Value;
            if (view.World.Bank != outcome.World.Bank)
                foreach (var (id, item) in outcome.World.Bank)
                {
                    double change = item.Value - view.World.Bank.GetValueOrDefault(id).Value;
                    if (change != 0) balance[id] = balance.GetValueOrDefault(id) + change;
                }
            return outcome;
        }
    }

    /// <summary>The passive share of a bank change, including observed manual work.</summary>
    public double Bank(string item)
    {
        double farm = _farm.GetValueOrDefault(item);
        if (_rates.Farming is { } crops)
        {
            var gained = Delta(crops.Skill + "ItemGained", item);
            var spent = Delta(crops.Skill + "ItemSpent", item);
            if (gained.HasValue || spent.HasValue) farm = (gained ?? Math.Max(0, farm)) - (spent ?? Math.Max(0, -farm));
        }
        double ranch = _ranch.GetValueOrDefault(item);
        if (_rates.Ranching is { } stock && Delta(stock.Skill + "ItemGained", item) is { } got)
            ranch += got - _ticks.Sum(t => t.Items.GetValueOrDefault(item));
        return farm + ranch;
    }

    // The part already in the active replay must not be added a second time.
    internal double Correction(string item) => Bank(item) - _active.GetValueOrDefault(item);
    internal double CurrencyCorrection(string id)
    {
        double automation = _rates.Farming is { } f ? Delta(f.Skill + "CurrencySpentAutomating", id) ?? 0 : 0;
        double? purchases = _rates.Ranching is { } r ? Delta(r.Skill + "CurrencySpentOnAnimals", id) : null;
        return -automation - (purchases is { } paid ? paid + _activeCurrencies.GetValueOrDefault(id) : 0);
    }
    public double Tolerance(string item) => _tolerance.GetValueOrDefault(item);

    private double? Delta(string stat, string key)
    {
        string id = stat + WorldSnapshot.StatisticKeySeparator + key;
        return _to.Statistics.TryGetValue(id, out var end) ? Math.Max(0, end - _from.Statistics.GetValueOrDefault(id)) : null;
    }

    private sealed class Idle : IWorldRates, IActivityPolicy
    {
        public string SkillEntity(string key) => key;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => [];
        public int TechniqueCap(string id) => 1;
        public PlanRow? Choose(Choice c) => null;
    }

    private bool _inAction = true;

    internal void Finish(WorldRun? action, double share, double cap)
    {
        _inAction = false;
        foreach (var (id, q) in _farm.Concat(_ranch)) _active[id] = _active.GetValueOrDefault(id) + q;
        var end = action?.End ?? _from;
        // Passive clocks continue through idle time. Follow the active stretch by its remainder,
        // without granting the player extra actions or crediting time beyond the offline cap.
        double elapsed = (_to.Time - _from.Time).TotalHours;
        double online = SaveClock.Spent(_from, _to).Values.Sum(t => t.Online);
        double tail = Math.Min(elapsed, online + cap) - (action?.Hours ?? 0);
        if (tail > 1e-9 && _lanes.Count > 0)
        {
            var idle = new Idle();
            EventLoop.Run(end, idle, "idle", new WorldGoal.Actions(1), idle, new LoopOptions { Lanes = _lanes, HorizonHours = tail });
        }
        if (_rates.Farming is { } farm) CheckPlots(farm, share);
        if (_rates.Ranching is { } ranch) CheckAnimals(ranch, share);
    }

    private void CheckPlots(IFarmRates farm, double share)
    {
        foreach (var group in _from.Plots.Values.Where(p => p.Recipe is not null).GroupBy(p => p.Recipe!))
        {
            var plots = group.ToList();
            double automatic = _harvests.Count(h => h.Recipe == group.Key);
            double? count = Delta(farm.Skill + "RecipeHarvested", group.Key);
            if (automatic == 0 && count is not > 0 && plots.All(x => x.State != FarmingPlotSave.Grown && !(x.Due <= _to.Time))) continue;
            bool changed = plots.Any(p => !_to.Plots.TryGetValue(p.Plot, out var end) || end.Recipe is not null && end.Recipe != p.Recipe
                || end.AutoHarvest != p.AutoHarvest || end.AutoPlant != p.AutoPlant);
            bool manual = plots.Any(p => !p.AutoHarvest);
            if (!changed && !manual && count is { } harvested && (automatic > 0 || harvested > 0))
                _flows.Add(new FlowCheck("harvest", group.Key, 0, automatic, harvested, Math.Max(plots.Count, automatic * share)));

            // A ready crop may sit there for hours. Where the save counts harvests, compare yield
            // per actual harvest. Otherwise allow one batch per plot that could have been collected.
            var p = plots[0];
            if (farm.Cycle(_from, p.Plot, group.Key, p.Compost) is not { Product: { } item } cycle) continue;
            double size = p.ProductQuantity > 0 ? p.ProductQuantity : cycle.ProductPerHarvest;
            double unit = size * (cycle.Doubling > 0 ? 2 : 1);
            if (Delta(farm.Skill + "ItemGained", item) is not { } gain)
            {
                int ready = plots.Count(x => x.State == FarmingPlotSave.Grown || x.Due <= _to.Time);
                if (ready > 0 && (manual || changed || automatic == 0))
                    _tolerance[item] = _tolerance.GetValueOrDefault(item) + ready * unit;
            }
            else if (!changed && count is > 0 && plots.All(x => x.Compost == p.Compost && x.Watered == p.Watered))
            {
                double production = count.Value * size * (1 + cycle.Doubling);
                double noise = 3 * size * Math.Sqrt(count.Value * cycle.Doubling * (1 - cycle.Doubling));
                _flows.Add(new FlowCheck("crop", item, 0, production, gain, Math.Max(unit, Math.Max(production * share, noise))));
            }
        }
    }

    private void CheckAnimals(IRanchRates ranch, double share)
    {
        if (_from.RanchClock is null || _to.RanchClock is null) return;
        if (_ticks.Count == 0) return;
        // A purchase, cure or change of variant has no timestamp. Exclude only the products
        // of affected pastures and the combined XP. Check the unaffected herds as usual.
        var uncertain = new HashSet<string>(StringComparer.Ordinal);
        bool changed = false;
        foreach (var id in _from.Pastures.Keys.Union(_to.Pastures.Keys, StringComparer.Ordinal))
        {
            var before = _from.Pastures.GetValueOrDefault(id);
            var after = _to.Pastures.GetValueOrDefault(id);
            if (before is not null && after is not null && after.Enclosure == before.Enclosure && before.Animals.Count == after.Animals.Count
                && after.Animals.Zip(before.Animals).All(a => a.First.Animal == a.Second.Animal && a.First.Sick == a.Second.Sick
                    && a.First.Variant == a.Second.Variant)) continue;
            changed = true;
            foreach (var animal in (before?.Animals ?? []).Concat(after?.Animals ?? []))
                if (ranch.Animal(_from, id, animal.Animal, animal.Variant) is { } r)
                    foreach (var phase in r.Phases) uncertain.UnionWith(phase.Tick.Products.Keys);
        }
        if (!changed)
        {
            double xp = _ticks.Sum(t => t.Xp);
            double initial = _from.Xp.GetValueOrDefault(ranch.Skill).Value;
            double gained = _to.Xp.GetValueOrDefault(ranch.Skill).Value - initial;
            _flows.Add(new FlowCheck("xp", ranch.Skill, initial, xp, gained, Math.Max(xp * share, _ticks.Max(t => t.Xp))));
        }
        foreach (string item in _ticks.SelectMany(t => t.Items.Keys).Distinct(StringComparer.Ordinal))
        {
            if (uncertain.Contains(item)) continue;
            double total = _ticks.Sum(t => t.Items.GetValueOrDefault(item));
            double batch = _ticks.Max(t => t.Items.GetValueOrDefault(item));
            double tolerance = Math.Max(Math.Max(batch, share * total), 3 * Math.Sqrt(total));
            if (Delta(ranch.Skill + "ItemGained", item) is { } observed)
                _flows.Add(new FlowCheck("ranch", item, 0, total, observed, tolerance));
            else _tolerance[item] = Math.Max(_tolerance.GetValueOrDefault(item), tolerance);
        }
    }
}
