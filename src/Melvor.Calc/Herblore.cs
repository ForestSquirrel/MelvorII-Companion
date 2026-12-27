// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Herblore, ported from HerbloreActionComponent / HerbloreActionStats (0.11.6). A brew cycle is
/// preparing → heating → stirring → 10 bottlings (ActiveHerbloreRecipe.MaxBottledCount); each stage
/// interval = floor(base × (1 + %) + flat). Every bottling spends the ingredients (unless preserved),
/// draws one product by cumulative chance (×2 doubling) and gives XP.
/// </summary>
public static class Herblore
{
    public const string Entity = "MelvorBase:Herblore";
    private const string StatsType = "MelvorBase:HerbloreAction";
    private const int BottlesPerBrew = 10;

    public static IReadOnlyList<CraftResult> All(GameData data, Skills skills, ModifierSet mods, int level) =>
        ActionCtx.Recipes(data, skills, "HerbloreRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level)).OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();

    public static CraftResult Calculate(GameData data, GameObject recipe, ModifierSet mods, int level)
    {
        var j = recipe.Json;
        string? category = ActionCtx.Str(j, "Category");
        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Recipe", recipe.Id), ("Category", category));

        double cycle = 0;
        foreach (var stage in new[] { "Preparing", "Heating", "Stirring", "Bottling" })
        {
            var flat = a.Q($"Flat{stage}Interval");
            var pct = a.Q($"Percent{stage}Interval");
            double b = ActionCtx.Num(j, $"Base{stage}Interval");
            double v = Math.Floor(b * (1 + pct.Total) + flat.Total);
            int times = stage == "Bottling" ? BottlesPerBrew : 1;
            cycle += v * times;
            a.Add($"{stage} interval", v, $"floor({b} × (1 + percent) + flat){(times > 1 ? $", × {times} bottles" : "")}",
                ($"Flat{stage}Interval", flat), ($"Percent{stage}Interval", pct));
        }

        var pres = a.Q("PreservationChance");
        var doubling = a.Q("DoublingChance");
        var costPct = a.Q("PercentIngredientCost");
        double preserve = Math.Clamp(pres.Total, 0, 1), dbl = Math.Clamp(doubling.Total, 0, 1);
        a.Add("Preservation / doubling", preserve, $"ingredients kept {preserve:P0} of bottles; potions doubled {dbl:P0}",
            ("PreservationChance", pres), ("DoublingChance", doubling), ("PercentIngredientCost", costPct));
        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));

        double bottles = cycle > 0 ? 3_600_000 / cycle * BottlesPerBrew : 0;
        var products = new List<ItemRate>();
        if (j.TryGetProperty("Products", out var ps) && ps.ValueKind == JsonValueKind.Array)
        {
            var list = ps.EnumerateArray().Select(x => (Item: x.GetProperty("Item").GetString()!,
                Chance: x.TryGetProperty("Chance", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : 1,
                Base: ActionCtx.Num(x, "Quantity"))).OrderBy(x => x.Chance).ToList();
            double covered = 0;
            foreach (var (item, chance, baseQ) in list)
            {
                double share = Math.Max(0, Math.Min(1, covered + chance) - covered);
                covered += chance;
                double flat = a.QWith("FlatProductQuantity", ("Item", item)).Total;
                double pct = a.QWith("PercentProductQuantity", ("Item", item)).Total;
                int q = (int)Math.Max(1, (baseQ + flat) * (1 + pct));
                products.Add(new ItemRate(item, bottles * share * q * (1 + dbl), share, q, "per bottle"));
            }
        }
        var ingredients = new List<IngredientRate>();
        if (j.TryGetProperty("Ingredients", out var ing) && ing.TryGetProperty("Items", out var items))
            foreach (var it in items.EnumerateArray())
            {
                int q = Math.Max(1, (int)(ActionCtx.Num(it, "Quantity") * (1 + costPct.Total)));
                ingredients.Add(IngredientRate.ForCraft(it.GetProperty("Item").GetString()!, "Item", q, preserve, bottles));
            }

        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new CraftResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon,
            category is null ? null : data.ById(category).FirstOrDefault()?.DisplayName, lvl, level >= lvl,
            cycle / BottlesPerBrew, BottlesPerBrew, 1, preserve, dbl, xp, bottles, bottles * xp, products, ingredients, a.Breakdown);
    }
}
