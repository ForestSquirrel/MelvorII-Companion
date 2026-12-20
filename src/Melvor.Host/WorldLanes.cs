using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.World;

namespace Melvor.Host;

/// <summary>
/// The farming rate function over the calculators: a recipe's cycle on a plot for the player in a snapshot (modifiers,
/// flowers the snapshot grows, the plot's watering, the compost given), plus the recipe's automation costs (wine) and
/// whether its automation requirements (Farmhand purchases) are met.
/// </summary>
internal sealed class WorldFarmRates(Lookups lk, CalcView calc) : IFarmRates
{
    // A cycle reads the player's modifiers and the plots (flowers' bonuses, watering): cached by those, so the other
    // lanes' events and the active action reuse it.
    private static readonly WorldInput[] Inputs = [.. DeclaredInputs.Player, WorldInput.Plots];
    private readonly RateCache<FarmCycle?> _cycles = new();

    public string Skill => Farming.Entity;

    public FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost) =>
        _cycles.GetOrAdd(world, $"farm:{plot}:{recipe}:{compost}", Inputs, () => Compute(world, plot, recipe, compost));

    private FarmCycle? Compute(WorldSnapshot world, string plot, string recipe, string? compost)
    {
        bool water = world.Plots.TryGetValue(plot, out var p) && p.Watered;
        if (calc.FarmRecipe(world, recipe, compost, water) is not var (r, state) || lk.Data.Get("FarmingRecipe", recipe) is not { } obj) return null;
        var j = obj.Json;
        var wine = new Dictionary<string, double>(StringComparer.Ordinal);
        if (j.TryGetProperty("AutomationCosts", out var ac) && ac.ValueKind == JsonValueKind.Object && ac.TryGetProperty("Items", out var items))
            foreach (var it in items.EnumerateArray())
                if (ActionCtx.Str(it, "Item") is { } id) wine[id] = wine.GetValueOrDefault(id) + ActionCtx.Num(it, "Quantity");
        bool automatable = !j.TryGetProperty("AutomationRequirements", out var req) || req.ValueKind != JsonValueKind.Array
            || state?.AllMet(req) == true;
        return new FarmCycle(recipe, r.LevelRequired, r.GrowHours, r.RegrowHours, r.Regrows, r.GrownHours, r.ProductItem, (int)r.ProductPerHarvest,
            r.DoublingChance, r.XpPerHarvest, r.PerPlanting, wine, automatable, r.IsFlower);
    }
}

/// <summary>
/// The Ranching rate function over the Ranching calculator, with the player's modifiers in the snapshot. Enclosure
/// upgrades' own modifiers are not applied (the calculator does not either).
/// </summary>
internal sealed class WorldRanchRates(Lookups lk, CalcView calc) : IRanchRates
{
    // An animal's values read only the player's modifiers: cached by those inputs, so the lane's own changes (bank,
    // XP within a level, pastures, the clock) reuse them.
    private readonly RateCache<RanchAnimal?> _animals = new();
    private readonly RateCache<(double FoodHours, double MaintenanceHours, double Skip)> _clock = new();

    public string Skill => Ranching.Entity;

    public RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant) =>
        _animals.GetOrAdd(world, $"ranch:{animal}:{variant}", DeclaredInputs.Player, () =>
            lk.Data.Get("RanchingAnimal", animal) is { } obj ? Ranching.LaneAnimal(lk.Data, obj, calc.Modifiers(world), variant) : null);

    private (double FoodHours, double MaintenanceHours, double Skip) Clock(WorldSnapshot world) =>
        _clock.GetOrAdd(world, "ranch:clock", DeclaredInputs.Player, () => Ranching.Clock(calc.Modifiers(world)));

    public double FoodHours(WorldSnapshot world) => Clock(world).FoodHours;

    public double MaintenanceHours(WorldSnapshot world) => Clock(world).MaintenanceHours;

    public double MaintenanceSkip(WorldSnapshot world, string land) => Clock(world).Skip;
}
