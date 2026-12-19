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
    public string Skill => Farming.Entity;

    public FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost)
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
