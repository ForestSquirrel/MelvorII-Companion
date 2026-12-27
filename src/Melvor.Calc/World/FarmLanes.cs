// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// One planting of a recipe on a plot, for the player in a snapshot: the timers (hours), the product a harvest gives
/// (fixed when the crop is grown, doubled at the harvest at <see cref="Doubling"/>), XP per harvest, what a planting
/// spends (seeds after preservation, the compost when composted; expected), the level it needs, and automation: the
/// items each automatic harvest, plant or compost spends (wine) and whether the requirements (Farmhand) are met.
/// </summary>
public sealed record FarmCycle(string Recipe, int LevelRequired, double GrowHours, double RegrowHours, int Regrows, double GrownHours,
    string? Product, int ProductPerHarvest, double Doubling, double XpPerHarvest, IReadOnlyDictionary<string, double> PerPlanting,
    IReadOnlyDictionary<string, double> AutomationCost, bool Automatable, bool IsFlower)
{
    public IReadOnlyDictionary<string, double> Required { get; init; } = PerPlanting;
    public bool CanWater { get; init; }
    public bool FreeWatering { get; init; }

    public static FarmCycle From(FarmingResult r, bool automatable, bool freeWatering) =>
        new(r.RecipeId, r.LevelRequired, r.GrowHours, r.RegrowHours, r.Regrows, r.GrownHours, r.ProductItem,
            (int)r.ProductPerHarvest, r.DoublingChance, r.XpPerHarvest, r.PerPlanting, r.AutomationCost, automatable, r.IsFlower)
        {
            Required = r.IsFlower ? r.PerPlanting : r.Required, CanWater = r.CanWater, FreeWatering = freeWatering,
        };
}

/// <summary>The farming rate function: a recipe's cycle on a plot, with or without compost, for the player in a snapshot.</summary>
public interface IFarmRates
{
    /// <summary>The Farming skill entity (harvest XP goes to it).</summary>
    string Skill { get; }

    FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost);
    /// <summary>Per-trigger rates. Always read remaining charges from the current snapshot.</summary>
    IReadOnlyList<ToolUse> Tools(WorldSnapshot world, string recipe) => [];
    GrainBatch? Mill(WorldSnapshot world, string recipe) => null;
    IFarmRates ForTraining() => this;
}

/// <summary>A crop finished growing (or regrowing): it waits for a harvest, by hand or by automation.</summary>
public sealed record PlotGrown(string Plot, string Recipe) : LaneEvent(Plot)
{
    public override EventKind Kind => EventKind.Decision;
    protected override int Step => 0;
}

/// <summary>
/// A plot was harvested (<see cref="Auto"/>: by automation, paying its cost): the product went to the bank and XP to
/// Farming. <see cref="Emptied"/>: no regrows left, so the plot is free (a decision: what to plant).
/// </summary>
public sealed record PlotHarvested(string Plot, string Recipe, string? Item, double Quantity, bool Auto, bool Emptied) : LaneEvent(Plot)
{
    public override EventKind Kind => Emptied ? EventKind.Decision : EventKind.RateChange;
    protected override int Step => 1;
}

/// <summary>A plot was planted (<see cref="Auto"/>: by auto-plant), with <see cref="Compost"/> if any.</summary>
public sealed record PlotPlanted(string Plot, string Recipe, string? Compost, bool Auto) : LaneEvent(Plot)
{
    internal bool AddCompost { get; init; }
    internal string? AfterHarvest { get; init; }
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 2;
}

/// <summary>Auto Compost runs on becoming empty, even if Auto Plant is off or out of seeds.</summary>
internal sealed record PlotComposted(string Plot, string Recipe, string Compost, bool Applied) : LaneEvent(Plot)
{
    internal string? AfterHarvest { get; init; }
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 2;
}

/// <summary>A flower is grown: it gives its full bonus (a rate change for every Farming row) until it is done.</summary>
public sealed record FlowerBlooms(string Plot, string Recipe) : LaneEvent(Plot)
{
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 0;
}

/// <summary>A flower's bonus ended and the plot emptied (a decision: what to plant).</summary>
public sealed record FlowerDone(string Plot, string Recipe) : LaneEvent(Plot)
{
    public override EventKind Kind => EventKind.Decision;
    protected override int Step => 1;
}

/// <summary>
/// A farming plot as a lane, harvest by harvest as the game runs it (FINDINGS §21, ActiveFarmingPlot):
/// <list type="bullet">
/// <item>growing → grown at its timer; the product is fixed then;</item>
/// <item>a grown crop waits for a harvest: automatic when auto-harvest is on and its automation is met and paid,
/// else by hand while the player is online (offline it waits for the return);</item>
/// <item>a harvest with regrows left starts the regrow timer (an orchard regrows only after each harvest), else the
/// plot empties;</item>
/// <item>an empty plot is planted with its selected recipe the same way (auto-plant, else by hand online), if the
/// level is there and the bank has the seeds; the selected compost goes on first when there is some (auto-compost
/// pays its own automation cost);</item>
/// <item>flowers grow, give their bonus while grown, then empty.</item>
/// </list>
/// Each automatic harvest, plant or compost spends the recipe's automation cost (wine) from the bank; when the bank
/// lacks it, that step waits for the player like a manual one.
/// </summary>
public sealed class FarmLane(string plot, IFarmRates rates) : ILane
{
    public string Id => plot;
    // A saved order starts after any automation triggered by the last
    // state change. A continuous-rate run can start at the change itself.
    internal bool SavedActions { get; init; }
    internal PlotChoice? Choice { get; init; }

    public (double At, LaneEvent Event)? Next(LaneView view) => Next(view, !SavedActions);

    // ActiveFarmingPlot.HandleStateChange runs automation synchronously.
    // No manual work can intervene, even with the player online.
    internal LaneEvent? AfterChange(LaneView view, bool compostAttempted) =>
        Next(view with { Online = false }, true, compostAttempted)?.Event;

    private (double At, LaneEvent Event)? Next(LaneView view, bool automate, bool compostAttempted = false)
    {
        var w = view.World;
        if (!w.Plots.TryGetValue(plot, out var p) || p.Recipe is null && p.State != FarmingPlotSave.Empty) return null;
        if (Choice is not null && p.State == FarmingPlotSave.Empty && !automate) p = Choice.ForPlanting(p);
        switch (p.State)
        {
            case FarmingPlotSave.Growing or FarmingPlotSave.Regrowing when p.Due is { } due && p.Recipe is { } r:
            {
                var c = rates.Cycle(w, plot, r, p.Compost);
                return (Math.Max(view.Hours, view.HoursAt(due)), c is { IsFlower: true } ? new FlowerBlooms(plot, r) : new PlotGrown(plot, r));
            }
            case FarmingPlotSave.ProvidingBonus when p.Due is { } due && p.Recipe is { } r:
                return (Math.Max(view.Hours, view.HoursAt(due)), new FlowerDone(plot, r));
            case FarmingPlotSave.Grown when p.Recipe is { } r:
            {
                var c = rates.Cycle(w, plot, r, p.Compost);
                bool auto = automate && p.AutoHarvest && c is not null && Pays(c, w.Bank);
                if (!auto && !view.Online) return null;
                bool emptied = p.RegrowsLeft <= 0;
                double qty = p.ProductQuantity * (1 + (c?.Doubling ?? 0));
                return (view.Hours, new PlotHarvested(plot, r, p.Product, qty, auto, emptied));
            }
            case FarmingPlotSave.Empty when p.Selected is { } sel:
                // PerformAutoCompost pays for the attempt before Compost
                // tries to take the item. Auto Plant gets one turn next.
                if (automate && SavedActions && !compostAttempted && p.AutoCompost && p.Compost is null &&
                    p.SelectedCompost is { } compost && rates.Cycle(w, plot, sel, compost) is { } composted &&
                    composted.Required.ContainsKey(compost) && Pays(composted, w.Bank))
                    return (view.Hours, new PlotComposted(plot, sel, compost, Value(w.Bank, compost) >= 1));
                return Planting(view, p, sel, automate) is { } plant ? (view.Hours, plant.Event) : null;
            default:
                return null;
        }
    }

    public LaneOutcome Fire(LaneEvent e, LaneView view) =>
        Fire(e, view, current => AfterChange(current, e is PlotComposted));

    // State changes in ActiveFarmingPlot are synchronous. The game freezes
    // quantity before RecipeGrown, then runs Auto Harvest. RecipeHarvested
    // fires only after an immediate compost and replant have returned.
    internal LaneOutcome Fire(LaneEvent e, LaneView view, Func<LaneView, LaneEvent?> follow)
    {
        var result = Apply(e, view);
        if (ReferenceEquals(result.World, view.World)) return result;
        if (e is PlotGrown grown) result = Charge(result, grown.Recipe, "FarmingRecipeGrown");
        if (e is PlotPlanted planted) result = Charge(result, planted.Recipe, "FarmingRecipePlanted");

        var automatic = e is PlotGrown or PlotHarvested { Emptied: true } or PlotComposted or FlowerDone
            ? follow(view with { World = result.World }) : null;

        string? harvested = e switch
        {
            PlotHarvested h => h.Recipe,
            PlotComposted c => c.AfterHarvest,
            PlotPlanted p => p.AfterHarvest,
            _ => null,
        };
        if (harvested is not null)
        {
            if (automatic is PlotComposted c) automatic = c with { AfterHarvest = harvested };
            else if (automatic is PlotPlanted p) automatic = p with { AfterHarvest = harvested };
            else
            {
                result = Charge(result, harvested, "FarmingRecipeHarvested");
                if (view.GuildProgress is { } guild)
                    result = result with { World = guild.Harvest(result.World, rates.Skill, harvested) };
            }
        }
        result = result.WithProgressSince(view.World);
        return automatic is null ? result : result with { Automatic = automatic };
    }

    private LaneOutcome Charge(LaneOutcome outcome, string recipe, string trigger)
    {
        var w = outcome.World;
        if (w.Toolbelts.GetValueOrDefault(rates.Skill) is not { Count: > 0 } ||
            rates.Tools(w, recipe) is not { Count: > 0 } uses) return outcome;
        var tools = new PassiveTools(w, rates.Skill, uses);
        tools.Spend(trigger);
        return PassiveTools.Apply(outcome, rates.Skill, tools.Changed);
    }

    private LaneOutcome Apply(LaneEvent e, LaneView view)
    {
        var w = view.World;
        var p = w.Plots[plot];
        var plots = ImmutableHashSet.Create(WorldInput.Plots);
        switch (e)
        {
            case PlotConfigured setup:
                return new LaneOutcome(w with { Plots = w.Plots.SetItem(plot, setup.Settings) }, plots);
            case PlotGrown g:
            {
                var c = rates.Cycle(w, plot, g.Recipe, p.Compost);
                // GrowingState → GrownState(product, regrows); RegrowingState(n) → GrownState(product, n − 1).
                int regrows = p.State == FarmingPlotSave.Regrowing ? p.RegrowsLeft - 1 : c?.Regrows ?? 0;
                var grown = p with { State = FarmingPlotSave.Grown, Due = null, RegrowsLeft = regrows, Product = c?.Product, ProductQuantity = c?.ProductPerHarvest ?? 0 };
                return new LaneOutcome(w with { Plots = w.Plots.SetItem(plot, grown) }, plots);
            }
            case PlotHarvested h:
            {
                if (view.GuildProgress is { } guild)
                    w = guild.FarmProduct(w, rates.Skill, h.Item, h.Quantity);
                var c = rates.Cycle(w, plot, h.Recipe, p.Compost);
                var bank = w.Bank;
                if (h.Auto && c is not null) bank = Spend(bank, c.AutomationCost);
                if (h.Item is { } item && h.Quantity > 0) bank = Add(bank, item, h.Quantity);
                var xp = w.Xp;
                if (c is { XpPerHarvest: > 0 }) xp = xp.SetItem(rates.Skill, new Flow(Value(xp, rates.Skill) + c.XpPerHarvest));
                var next = p.RegrowsLeft > 0 && c is not null
                    ? p with { State = FarmingPlotSave.Regrowing, Due = view.TimeAt(view.Hours + c.RegrowHours), Product = null, ProductQuantity = 0 }
                    : p with { State = FarmingPlotSave.Empty, Recipe = null, Due = null, RegrowsLeft = -1, Product = null, ProductQuantity = 0, Compost = null,
                        Watered = !SavedActions && p.Watered };
                var paid = w with { Bank = bank, Xp = xp, Plots = w.Plots.SetItem(plot, next) };
                if (view.GuildProgress is { } progress) paid = progress.FarmLevel(w, paid, rates.Skill);
                return new LaneOutcome(paid, ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Xp, WorldInput.Plots))
                    { Costs = h.Auto ? c?.AutomationCost : null };
            }
            case PlotComposted compost:
            {
                var c = rates.Cycle(w, plot, compost.Recipe, compost.Compost)!;
                var costs = new Dictionary<string, double>(c.AutomationCost, StringComparer.Ordinal);
                if (compost.Applied) costs[compost.Compost] = c.PerPlanting.GetValueOrDefault(compost.Compost);
                var next = w with { Bank = Spend(w.Bank, costs) };
                if (compost.Applied) next = next with { Plots = w.Plots.SetItem(plot, p with { Compost = compost.Compost }) };
                return new LaneOutcome(next, ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Plots)) { Costs = costs };
            }
            case PlotPlanted pl:
            {
                if (!pl.Auto && Choice is not null) p = Choice.ForPlanting(p);
                if (Planting(view, p, pl.Recipe, !SavedActions || pl.Auto) is not { } plan) return LaneOutcome.Same(w);
                var costs = new Dictionary<string, double>(plan.Cycle.PerPlanting, StringComparer.Ordinal);
                if (p.Compost is { } paid) costs.Remove(paid);
                if (plan.Event.Auto) Plus(costs, plan.Cycle.AutomationCost);
                if (plan.AutoCompost) Plus(costs, plan.Cycle.AutomationCost);
                bool watered = p.Watered;
                if (SavedActions && plan.Cycle.CanWater && !watered)
                {
                    if (plan.Cycle.FreeWatering) watered = true;
                    else if (p.AutoWater && Pays(plan.Cycle, Spend(w.Bank, costs)))
                    {
                        Plus(costs, plan.Cycle.AutomationCost);
                        watered = true;
                    }
                }
                var planted = p with
                {
                    State = FarmingPlotSave.Growing, Recipe = pl.Recipe, Due = view.TimeAt(view.Hours + plan.Cycle.GrowHours), RegrowsLeft = -1,
                    Product = null, ProductQuantity = 0, Compost = plan.Event.Compost, Watered = watered,
                };
                return new LaneOutcome(w with { Bank = Spend(w.Bank, costs), Plots = w.Plots.SetItem(plot, planted) },
                    ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Plots)) { Costs = costs };
            }
            case FlowerBlooms fb:
            {
                var c = rates.Cycle(w, plot, fb.Recipe, p.Compost);
                var giving = p with { State = FarmingPlotSave.ProvidingBonus, Due = view.TimeAt(view.Hours + (c?.GrownHours ?? 0)) };
                return new LaneOutcome(w with { Plots = w.Plots.SetItem(plot, giving) }, plots);
            }
            case FlowerDone:
            {
                var empty = p with { State = FarmingPlotSave.Empty, Recipe = null, Due = null, RegrowsLeft = -1, Compost = null };
                return new LaneOutcome(w with { Plots = w.Plots.SetItem(plot, empty) }, plots);
            }
            default:
                return LaneOutcome.Same(w);
        }
    }

    public WorldSnapshot Delay(WorldSnapshot world, TimeSpan by) =>
        world.Plots.TryGetValue(plot, out var p) && p.Due is { } due ? world with { Plots = world.Plots.SetItem(plot, p with { Due = due + by }) } : world;

    private sealed record Plan(PlotPlanted Event, FarmCycle Cycle, bool AutoCompost);

    /// <summary>
    /// How the plot gets planted with <paramref name="recipe"/> now, or null when it can't be: the level, the seeds (and
    /// the compost, when it goes on), and automation or the player's presence.
    /// </summary>
    private Plan? Planting(LaneView view, FarmingPlotSave p, string recipe, bool automate)
    {
        var w = view.World;
        var current = rates.Cycle(w, plot, recipe, p.Compost);
        if (current is null || Level(w, rates.Skill) < current.LevelRequired) return null;
        bool auto = automate && p.AutoPlant && Pays(current, w.Bank);
        if (!auto && !view.Online) return null;
        // Compost (only when the bank has it): auto-compost when it is on and its own automation cost is paid (online or
        // not, as the game runs it on the state change), else by hand while online.
        if (p.Compost is null && p.SelectedCompost is { } compost && rates.Cycle(w, plot, recipe, compost) is { } with
            && with.Required.ContainsKey(compost) && Value(w.Bank, compost) >= 1)
        {
            var cost = new Dictionary<string, double>(with.Required, StringComparer.Ordinal);
            if (auto) Plus(cost, with.AutomationCost);
            var autoCost = new Dictionary<string, double>(cost, StringComparer.Ordinal);
            Plus(autoCost, with.AutomationCost);
            if (!SavedActions && p.AutoCompost && with.Automatable && Affords(w.Bank, autoCost))
                return new Plan(new PlotPlanted(plot, recipe, compost, auto), with, true);
            if (!auto && view.Online && Affords(w.Bank, cost))
                return new Plan(new PlotPlanted(plot, recipe, compost, false) { AddCompost = true }, with, false);
        }
        if (p.Compost is null && Choice?.Compost is not (null or PlotChoice.None)) return null;
        var need = new Dictionary<string, double>(current.Required, StringComparer.Ordinal);
        if (p.Compost is { } paid) need.Remove(paid);
        if (auto) Plus(need, current.AutomationCost);
        return Affords(w.Bank, need) ? new Plan(new PlotPlanted(plot, recipe, p.Compost, auto), current, false) : null;
    }

    private static bool Pays(FarmCycle c, ImmutableSortedDictionary<string, Flow> bank) => c.Automatable && Affords(bank, c.AutomationCost);

    private static bool Affords(ImmutableSortedDictionary<string, Flow> bank, IReadOnlyDictionary<string, double> cost) =>
        cost.All(kv => kv.Value <= 0 || Value(bank, kv.Key) + 1e-9 >= kv.Value);

    private static void Plus(Dictionary<string, double> into, IReadOnlyDictionary<string, double> add)
    {
        foreach (var (k, v) in add) into[k] = into.GetValueOrDefault(k) + v;
    }

    private static ImmutableSortedDictionary<string, Flow> Spend(ImmutableSortedDictionary<string, Flow> bank, IReadOnlyDictionary<string, double> cost)
    {
        foreach (var (k, v) in cost)
            if (v > 0) bank = bank.SetItem(k, new Flow(Math.Max(0, Value(bank, k) - v)));
        return bank;
    }

    private static ImmutableSortedDictionary<string, Flow> Add(ImmutableSortedDictionary<string, Flow> bank, string item, double q) =>
        bank.SetItem(item, new Flow(Value(bank, item) + q));

    private static int Level(WorldSnapshot w, string skill) => ExperienceTable.SkillLevel(Value(w.Xp, skill));

    private static double Value(ImmutableSortedDictionary<string, Flow> map, string key) => map.TryGetValue(key, out var f) ? f.Value : 0;
}
