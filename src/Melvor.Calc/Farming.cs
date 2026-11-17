using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record FarmingResult(
    string RecipeId, string Name, string? Icon, string? Category, int LevelRequired, bool Unlocked,
    double HoursPerCycle, int Harvests, double ProductPerHarvest, double Adjustment, double DoublingChance,
    double XpPerHarvest, double XpPerHourPerPlot, double ProductPerHourPerPlot, int PlotsInCategory,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<IngredientRate> Costs, IReadOnlyList<StatBreakdown> Breakdown);

/// <summary>
/// Farming, ported from FarmingActionStats / ActiveFarmingPlot (0.11.6), per plot. One planting grows
/// for Interval, then regrows Regrows times (RegrowInterval each); every harvest gives the product
/// (× 2 on doubling) and XP. Product = max(1, floor((base + flat) × (1 + %) × adjustment)), adjustment =
/// 1 − (max(0, pest − pest protection) + max(0, disease − disease protection)) / 100. Compost and
/// watering are options: they add the item's / category's templates for the plot. Seeds are spent per
/// planting unless preserved. Not modelled: automation (wine) costs, flower bonuses, the grain mill.
/// </summary>
public static class Farming
{
    public const string Entity = "MelvorBase:Farming";
    private const string StatsType = "MelvorBase:FarmingAction";

    public static IEnumerable<GameObject> Composts(GameData data) =>
        data.OfType("Item").Where(i => i.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Compost", out _));

    public static IReadOnlyList<FarmingResult> All(GameData data, Skills skills, ModifierSet mods, int level, string? compost, bool water) =>
        ActionCtx.Recipes(data, skills, "FarmingRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level, compost, water)).OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();

    public static FarmingResult Calculate(GameData data, GameObject recipe, ModifierSet baseMods, int level, string? compost, bool water)
    {
        var j = recipe.Json;
        string? category = ActionCtx.Str(j, "Category");
        var cat = category is null ? null : data.Get("FarmingCategory", category);
        var plots = data.OfType("FarmingPlot").Where(p => ActionCtx.Str(p.Json, "Category") == category).ToList();
        string plot = plots.FirstOrDefault()?.Id ?? "Plot";
        bool Flag(string k) => cat is not null && cat.Json.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

        var mods = baseMods;
        var placeholders = new Dictionary<string, string> { ["Plot"] = plot };
        if ((compost is not null && Flag("CanCompost")) || (water && Flag("CanWater")))
        {
            mods = new ModifierSet();
            mods.AddEntries(baseMods);
            if (compost is not null && Flag("CanCompost") && data.Get("Item", compost) is { } ci
                && ci.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Compost").TryGetProperty("CompostModifierTemplate", out var ct))
                mods.Add(new ModifierSource("Compost", ci.DisplayName ?? ci.Id), ct, 1, placeholders);
            if (water && Flag("CanWater") && cat!.Json.TryGetProperty("WateringModifierTemplate", out var wt) && wt.ValueKind == JsonValueKind.Array)
                mods.Add(new ModifierSource("Watering", cat.DisplayName ?? cat.Id), wt, 1, placeholders);
        }
        var a = new ActionCtx(mods, Entity, StatsType, "Passive", ("Recipe", recipe.Id), ("Plot", plot), ("Category", category));

        var flatI = a.Q("FlatInterval");
        var pctI = a.Q("PercentInterval");
        double grow = Math.Floor((ActionCtx.Num(j, "BaseInterval") + flatI.Total) * (1 + pctI.Total));
        double regrowI = Math.Floor((ActionCtx.Num(j, "RegrowInterval") + flatI.Total) * (1 + pctI.Total));
        var regrowsQ = a.Q("FlatRegrows");
        int regrows = (int)Math.Max(0, ActionCtx.Num(j, "Regrows") + regrowsQ.Total);
        double grown = ActionCtx.Num(j, "GrownInterval");
        double cycleMs = grow + regrows * regrowI + grown * (1 + regrows);
        a.Add("Cycle", cycleMs / 3_600_000, $"grow {grow / 3_600_000:0.##} h + {regrows} regrows × {regrowI / 3_600_000:0.##} h" + (grown > 0 ? $" + grown {grown / 3_600_000:0.##} h" : ""),
            ("FlatInterval", flatI), ("PercentInterval", pctI), ("FlatRegrows", regrowsQ));

        double Adj(string k) => ActionCtx.Num(j, k) + (cat is null ? 0 : ActionCtx.Num(cat.Json, k));
        double disease = Flag("AttractsDisease") ? Adj("DiseaseValueAdjuster") : 0;
        double pest = Flag("AttractsPests") ? Adj("PestValueAdjuster") : 0;
        var dProt = a.Q("FlatDiseaseProtection");
        var pProt = a.Q("FlatPestProtection");
        double adjustment = 1 - (Math.Max(0, pest - pProt.Total) + Math.Max(0, disease - dProt.Total)) / 100;
        var flatQ = a.Q("FlatProductQuantity");
        var pctQ = a.Q("PercentProductQuantity");
        var doubling = a.Q("DoublingChance");
        double dbl = Math.Clamp(doubling.Total, 0, 1);
        double product = 0;
        string? productItem = null;
        if (j.TryGetProperty("Product", out var pr) && pr.ValueKind == JsonValueKind.Object)
        {
            productItem = ActionCtx.Str(pr, "Item");
            product = Math.Max(1, (int)((ActionCtx.Num(pr, "Quantity") + flatQ.Total) * (1 + pctQ.Total) * adjustment));
        }
        a.Add("Product per harvest", product, $"floor((base + flat) × (1 + %) × {adjustment:0.##}); pests {pest} vs {pProt.Total}, disease {disease} vs {dProt.Total}; doubling {dbl:P0}",
            ("FlatProductQuantity", flatQ), ("PercentProductQuantity", pctQ), ("FlatPestProtection", pProt), ("FlatDiseaseProtection", dProt), ("DoublingChance", doubling));
        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));

        int harvests = 1 + regrows;
        double cyclesPerHour = cycleMs > 0 ? 3_600_000 / cycleMs : 0;
        double perHour = cyclesPerHour * harvests * product * (1 + dbl);
        var items = productItem is null ? new List<ItemRate>() : [new ItemRate(productItem, perHour, 1, (int)product, "per harvest")];

        var pres = a.Q("PreservationChance");
        var costPct = a.Q("PercentIngredientCost");
        var compostKeep = a.Q("CompostPreservationChance");
        double keep = Math.Clamp(pres.Total, 0, 1);
        a.Add("Seeds / compost kept", keep, $"seeds kept {keep:P0} per planting; compost kept {Math.Clamp(compostKeep.Total, 0, 1):P0}",
            ("PreservationChance", pres), ("PercentIngredientCost", costPct), ("CompostPreservationChance", compostKeep));
        var costs = new List<IngredientRate>();
        if (j.TryGetProperty("Ingredients", out var ing) && ing.TryGetProperty("Items", out var its))
            foreach (var it in its.EnumerateArray())
            {
                double q = Math.Max(1, (int)(ActionCtx.Num(it, "Quantity") * (1 + costPct.Total))) * (1 - keep);
                costs.Add(new IngredientRate(it.GetProperty("Item").GetString()!, "Item", q, q * cyclesPerHour));
            }
        if (compost is not null && Flag("CanCompost"))
        {
            double q = 1 - Math.Clamp(compostKeep.Total, 0, 1);
            costs.Add(new IngredientRate(compost, "Item", q, q * cyclesPerHour));
        }

        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new FarmingResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon, cat?.DisplayName, lvl, level >= lvl,
            cycleMs / 3_600_000, harvests, product, adjustment, dbl, xp, cyclesPerHour * harvests * xp, perHour, plots.Count, items, costs, a.Breakdown);
    }
}
