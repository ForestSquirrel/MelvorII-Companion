// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Cooking, ported from CookingActionComponent / CookingActionStats (0.11.6). Interval =
/// floor(base × (1 + %) + flat). Success = clamp((69 + proficiency) / (69 + difficulty)), proficiency =
/// level + flat. Ingredients are kept with the preservation chance, or on a failed cook with the
/// preserve-on-fail chance. On success one product is drawn by cumulative chance (×2 doubling) and XP is
/// given.
/// </summary>
public static class Cooking
{
    public const string Entity = "MelvorBase:Cooking";
    private const string StatsType = "MelvorBase:CookingAction";

    public static IReadOnlyList<CraftResult> All(GameData data, Skills skills, ModifierSet mods, int level) =>
        ActionCtx.Recipes(data, skills, "CookingRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level)).OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();

    public static CraftResult Calculate(GameData data, GameObject recipe, ModifierSet mods, int level)
    {
        var j = recipe.Json;
        string? category = ActionCtx.Str(j, "Category");
        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Recipe", recipe.Id), ("Category", category));

        var flatI = a.Q("FlatInterval", "GlobalFlatActionInterval");
        var pctI = a.Q("PercentInterval", "GlobalPercentActionInterval");
        double baseI = ActionCtx.Num(j, "BaseInterval");
        double interval = Math.Floor(baseI * (1 + pctI.Total) + flatI.Total);
        a.Add("Interval", interval, $"floor({baseI} × (1 + percent) + flat)", ("FlatInterval", flatI), ("PercentInterval", pctI));

        var flatProf = a.Q("FlatProficiency");
        var flatDiff = a.Q("FlatDifficulty");
        double proficiency = Math.Max(0, level + flatProf.Total);
        double baseDiff = ActionCtx.Num(j, "Difficulty");
        double difficulty = Math.Max(baseDiff + flatDiff.Total, 0);
        double success = Math.Clamp((69 + proficiency) / (69 + difficulty), 0, 1);
        a.Add("Success chance", success, $"(69 + proficiency {proficiency}) / (69 + difficulty {difficulty}); proficiency = level {level} + flat",
            ("FlatProficiency", flatProf), ("FlatDifficulty", flatDiff));

        var pres = a.Q("PreservationChance");
        var presFail = a.Q("PreservationChanceOnFail");
        var doubling = a.Q("DoublingChance");
        var costPct = a.Q("PercentIngredientCost");
        double p = Math.Clamp(pres.Total, 0, 1), pf = Math.Clamp(presFail.Total, 0, 1), dbl = Math.Clamp(doubling.Total, 0, 1);
        double kept = p + (1 - p) * (1 - success) * pf;
        a.Add("Ingredients kept", kept, "preservation, or the preserve-on-fail chance after a failed cook",
            ("PreservationChance", pres), ("PreservationChanceOnFail", presFail), ("DoublingChance", doubling), ("PercentIngredientCost", costPct));

        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));
        double cooks = interval > 0 ? 3_600_000 / interval : 0;
        double successes = cooks * success;

        var products = new List<ItemRate>();
        if (j.TryGetProperty("Products", out var ps) && ps.ValueKind == JsonValueKind.Array)
        {
            // One draw: products in ascending chance, cumulative; the first whose running sum covers the roll.
            var list = ps.EnumerateArray().Select(x => (Item: x.GetProperty("Item").GetString()!, Chance: ActionCtx.Num(x, "Chance") is var c && c > 0 ? c : 1, Base: ActionCtx.Num(x, "Quantity")))
                .OrderBy(x => x.Chance).ToList();
            double covered = 0;
            foreach (var (item, chance, baseQ) in list)
            {
                double share = Math.Max(0, Math.Min(1, covered + chance) - covered);
                covered += chance;
                double flat = a.QWith("FlatProductQuantity", ("Item", item)).Total;
                double pct = a.QWith("PercentProductQuantity", ("Item", item)).Total;
                int q = (int)Math.Max(1, (baseQ + flat) * (1 + pct));
                products.Add(new ItemRate(item, successes * share * q * (1 + dbl), share, q, "per successful cook"));
            }
        }
        var ingredients = new List<IngredientRate>();
        if (j.TryGetProperty("Ingredients", out var ing) && ing.ValueKind == JsonValueKind.Object)
            foreach (var (key, type, field) in new[] { ("Items", "Item", "Item"), ("Currencies", "Currency", "Currency") })
                if (ing.TryGetProperty(key, out var lst) && lst.ValueKind == JsonValueKind.Array)
                    foreach (var it in lst.EnumerateArray())
                    {
                        int q = Math.Max(1, (int)(ActionCtx.Num(it, "Quantity") * (1 + costPct.Total)));
                        ingredients.Add(IngredientRate.ForCraft(it.GetProperty(field).GetString()!, type, q, kept, cooks));
                    }

        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new CraftResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon,
            category is null ? null : data.ById(category).FirstOrDefault()?.DisplayName, lvl, level >= lvl,
            interval, 1, 1, kept, dbl, xp, cooks, successes * xp, products, ingredients, a.Breakdown, SuccessChance: success);
    }
}
