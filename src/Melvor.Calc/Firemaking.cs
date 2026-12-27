// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Calc;

/// <summary>
/// Firemaking, ported from FiremakingActionComponent / FiremakingActionStats (0.11.6). Each burn takes
/// Interval = floor((base + flat) × (1 + %)); the log is spent unless preserved; every by-product rolls
/// its own chance (base + flat + base × increased), ×2 doubling; currency reward (×2 doubling); XP;
/// then each firemaking event rolls its chance and gives reward × burn seconds (min 1) when its
/// requirements are met. Not modelled: lighting bonfires.
/// </summary>
public static class Firemaking
{
    public const string Entity = "MelvorBase:Firemaking";
    private const string StatsType = "MelvorBase:FiremakingAction";

    public static IReadOnlyList<CraftResult> All(GameData data, Skills skills, ModifierSet mods, int level, PlayerState? state) =>
        ActionCtx.Recipes(data, skills, "FiremakingRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level, state)).OrderBy(r => r.LevelRequired).ToList();

    public static CraftResult Calculate(GameData data, GameObject recipe, ModifierSet mods, int level, PlayerState? state)
    {
        var j = recipe.Json;
        string? category = ActionCtx.Str(j, "Category");
        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Recipe", recipe.Id));

        var flatI = a.Q("FlatInterval", "GlobalFlatActionInterval");
        var pctI = a.Q("PercentInterval", "GlobalPercentActionInterval");
        double baseI = ActionCtx.Num(j, "BaseInterval");
        double interval = Math.Floor((baseI + flatI.Total) * (1 + pctI.Total));
        a.Add("Interval", interval, $"floor(({baseI} + flat) × (1 + percent))", ("FlatInterval", flatI), ("PercentInterval", pctI));

        var pres = a.Q("PreservationChance");
        var doubling = a.Q("DoublingChance");
        var costPct = a.Q("PercentIngredientCost");
        double preserve = Math.Clamp(pres.Total, 0, 1), dbl = Math.Clamp(doubling.Total, 0, 1);
        a.Add("Preservation / doubling", preserve, $"log kept {preserve:P0}; by-products and currency doubled {dbl:P0}",
            ("PreservationChance", pres), ("DoublingChance", doubling), ("PercentIngredientCost", costPct));
        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));
        double burns = interval > 0 ? 3_600_000 / interval : 0;

        var products = new List<ItemRate>();
        if (j.TryGetProperty("Products", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray())
            {
                string item = p.GetProperty("Item").GetString()!;
                double flatC = a.QWith("FlatProductChance", ("Item", item)).Total;
                double incC = a.QWith("IncreasedProductChance", ("Item", item)).Total;
                int q = (int)ActionCtx.Num(p, "Quantity") + (int)a.QWith("FlatProductQuantity", ("Item", item)).Total;
                double baseC = ActionCtx.Num(p, "Chance");
                double chance = Math.Clamp(baseC + flatC + baseC * incC, 0, 1);
                products.Add(new ItemRate(item, burns * chance * q * (1 + dbl), chance, q, "per burn"));
            }
        // Events: chance per burn; reward × burn seconds (at least 1), if requirements are met.
        foreach (var ev in data.OfType("FiremakingEvent"))
        {
            var e = ev.Json;
            string? evCat = ActionCtx.Str(e, "Category");
            if (evCat is not null && evCat != category) continue;
            bool? met = state is null ? null : e.TryGetProperty("Requirements", out var r) ? state.AllMet(r) : true;
            if (met != true) continue;
            if (!e.TryGetProperty("Reward", out var reward)) continue;
            int qty = Math.Max((int)(ActionCtx.Num(reward, "Quantity") * interval / 1000), 1);
            double chance = ActionCtx.Num(e, "Chance");
            products.Add(new ItemRate(reward.GetProperty("Item").GetString()!, burns * chance * qty, chance, qty, $"event: {ev.DisplayName}"));
        }
        string? currency = null;
        double currencyPerHour = 0;
        if (j.TryGetProperty("CurrencyReward", out var cr) && cr.ValueKind == JsonValueKind.Object)
        {
            currency = ActionCtx.Str(cr, "Currency");
            var ctxC = new HashSet<string>(a.Context) { $"Currency={currency}" };
            double flat = mods.Query(StatsType, "FlatCurrencyReward", ctxC).Total;
            double pct = mods.Query(StatsType, "PercentCurrencyReward", ctxC).Total;
            double q = Math.Max((long)(ActionCtx.Num(cr, "Quantity") * (1 + pct) + flat), 1);
            currencyPerHour = burns * q * (1 + dbl);
        }
        var ingredients = new List<IngredientRate>();
        if (j.TryGetProperty("Ingredients", out var ing) && ing.TryGetProperty("Items", out var items))
            foreach (var it in items.EnumerateArray())
            {
                int q = Math.Max(1, (int)(ActionCtx.Num(it, "Quantity") * (1 + costPct.Total)));
                ingredients.Add(IngredientRate.ForCraft(it.GetProperty("Item").GetString()!, "Item", q, preserve, burns));
            }

        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new CraftResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon,
            category is null ? null : data.ById(category).FirstOrDefault()?.DisplayName, lvl, level >= lvl,
            interval, 1, 1, preserve, dbl, xp, burns, burns * xp, products, ingredients, a.Breakdown, currency, currencyPerHour);
    }
}
