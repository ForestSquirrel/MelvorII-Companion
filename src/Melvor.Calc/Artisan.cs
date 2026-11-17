using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record IngredientRate(string Id, string Type, double PerAction, double PerHour);

public sealed record CraftResult(
    string RecipeId, string Name, string? Icon, string? Category, int LevelRequired, bool Unlocked,
    double IntervalMs, int Steps, double IntervalsPerCraft, double PreservationChance, double DoublingChance,
    double XpPerCraft, double CraftsPerHour, double XpPerHour,
    IReadOnlyList<ItemRate> Products, IReadOnlyList<IngredientRate> Ingredients, IReadOnlyList<StatBreakdown> Breakdown,
    string? CurrencyId = null, double CurrencyPerHour = 0, double SuccessChance = 1);

/// <summary>
/// Artisan skills (Smithing, Crafting, Fletching, Runecrafting, Beastcrafting), ported from
/// ArtisanActionComponent / ArtisanActionStats (0.11.6). A recipe has Steps; each interval deals one
/// step (two on a skip while more than one remains). When done: ingredients are spent unless preserved,
/// every product whose chance roll passes is given (×2 doubling), and XP. Interval =
/// floor(base × (1 + %) + flat). Not modelled: alternative reward modes (Astral Offerings, Sacrificial Anvil).
/// </summary>
public static class Artisan
{
    public static readonly string[] Entities =
        ["MelvorBase:Smithing", "MelvorBase:Crafting", "MelvorBase:Fletching", "MelvorBase:Runecrafting", "MelvorBase:Beastcrafting"];

    private const string StatsType = "MelvorBase:ArtisanAction";

    public static IReadOnlyList<CraftResult> All(GameData data, Skills skills, ModifierSet mods, string entity, int level) =>
        ActionCtx.Recipes(data, skills, "ArtisanRecipe", entity)
            .Select(r => Calculate(data, r, mods, entity, level)).OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();

    public static CraftResult Calculate(GameData data, GameObject recipe, ModifierSet mods, string entity, int level)
    {
        var j = recipe.Json;
        string? category = ActionCtx.Str(j, "Category");
        var a = new ActionCtx(mods, entity, StatsType, "Action",
            ("Recipe", recipe.Id), ("Category", category), ("Subcategory", ActionCtx.Str(j, "Subcategory")));

        var flatI = a.Q("FlatInterval", "GlobalFlatActionInterval");
        var pctI = a.Q("PercentInterval", "GlobalPercentActionInterval");
        double baseI = ActionCtx.Num(j, "BaseInterval");
        double interval = Math.Floor(baseI * (1 + pctI.Total) + flatI.Total);
        a.Add("Interval", interval, $"floor({baseI} × (1 + percent) + flat)", ("FlatInterval", flatI), ("PercentInterval", pctI));

        var flatSteps = a.Q("FlatSteps");
        var skip = a.Q("SkipStepChance");
        int steps = (int)Math.Max(1, ActionCtx.Num(j, "Steps") + flatSteps.Total);
        double intervals = StepsDp(steps, Math.Clamp(skip.Total, 0, 1));
        a.Add("Intervals per craft", intervals, $"{steps} steps; a skip deals two while more than one remains",
            ("FlatSteps", flatSteps), ("SkipStepChance", skip));

        var pres = a.Q("PreservationChance");
        var doubling = a.Q("DoublingChance");
        var costPct = a.Q("PercentIngredientCost");
        double preserve = Math.Clamp(pres.Total, 0, 1);
        double dbl = Math.Clamp(doubling.Total, 0, 1);
        a.Add("Preservation / doubling", preserve, $"ingredients kept {preserve:P0} of crafts; products doubled {dbl:P0}",
            ("PreservationChance", pres), ("DoublingChance", doubling), ("PercentIngredientCost", costPct));

        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));
        double crafts = interval > 0 ? 3_600_000 / (interval * intervals) : 0;

        var products = new List<ItemRate>();
        if (j.TryGetProperty("Products", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray())
            {
                string item = p.GetProperty("Item").GetString()!;
                double flat = a.QWith("FlatProductQuantity", ("Item", item)).Total;
                double pct = a.QWith("PercentProductQuantity", ("Item", item)).Total;
                int q = Math.Max(1, (int)((ActionCtx.Num(p, "Quantity") + flat) * (1 + pct)));
                double chance = p.TryGetProperty("Chance", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : 1;
                products.Add(new ItemRate(item, crafts * chance * q * (1 + dbl), chance, q, "per craft"));
            }
        var ingredients = new List<IngredientRate>();
        if (j.TryGetProperty("Ingredients", out var ing) && ing.ValueKind == JsonValueKind.Object)
        {
            foreach (var (key, type, idField) in new[] { ("Items", "Item", "Item"), ("Currencies", "Currency", "Currency") })
            {
                if (!ing.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array) continue;
                foreach (var it in list.EnumerateArray())
                {
                    double q = Math.Max(1, (int)(ActionCtx.Num(it, "Quantity") * (1 + costPct.Total)));
                    double perCraft = q * (1 - preserve);
                    ingredients.Add(new IngredientRate(it.GetProperty(idField).GetString()!, type, perCraft, perCraft * crafts));
                }
            }
        }

        int lvl = ActionCtx.LevelRequired(recipe, entity);
        return new CraftResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon,
            category is null ? null : data.ById(category).FirstOrDefault()?.DisplayName, lvl, level >= lvl,
            interval, steps, intervals, preserve, dbl, xp, crafts, crafts * xp, products, ingredients, a.Breakdown);
    }

    /// <summary>Expected intervals to finish <paramref name="steps"/> steps when a skip deals two (only while more than one remains).</summary>
    public static double StepsDp(int steps, double skip)
    {
        var e = new double[steps + 1];
        if (steps >= 1) e[1] = 1;
        for (int h = 2; h <= steps; h++) e[h] = 1 + (1 - skip) * e[h - 1] + skip * e[h - 2];
        return e[steps];
    }
}
