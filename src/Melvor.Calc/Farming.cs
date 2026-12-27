// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record FarmingResult(
    string RecipeId, string Name, string? Icon, string? Category, int LevelRequired, bool Unlocked,
    double HoursPerCycle, int Harvests, double ProductPerHarvest, double Adjustment, double DoublingChance,
    double XpPerHarvest, double XpPerHourPerPlot, double ProductPerHourPerPlot, int PlotsInCategory,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<IngredientRate> Costs, IReadOnlyList<StatBreakdown> Breakdown)
{
    /// <summary>One planting's timers, in hours: growing, each regrow, and (flowers) giving the bonus once grown.</summary>
    public double GrowHours { get; init; }
    public double RegrowHours { get; init; }
    public int Regrows { get; init; }
    public double GrownHours { get; init; }
    /// <summary>The harvested item (null: a flower).</summary>
    public string? ProductItem { get; init; }
    /// <summary>Items one planting spends (seeds after preservation, and the compost when composted), expected.</summary>
    public IReadOnlyDictionary<string, double> PerPlanting { get; init; } = new Dictionary<string, double>();
    // Plant validates the full transaction before rolling preservation.
    internal IReadOnlyDictionary<string, double> Required { get; init; } = new Dictionary<string, double>();
    internal IReadOnlyDictionary<string, double> AutomationCost { get; init; } = new Dictionary<string, double>();
    internal bool CanWater { get; init; }
    public bool IsFlower { get; init; }
}

/// <summary>One Grain Mill cycle. Only ingredients in mill storage can pay for a batch.</summary>
public sealed record GrainBatch(string Product, int Quantity, double Xp, int IntervalTicks, IReadOnlyDictionary<string, int> Costs)
{
    public long Batches(IReadOnlyDictionary<string, long> storage) =>
        Costs.Count == 0 ? 0 : Costs.Min(c => storage.GetValueOrDefault(c.Key) / c.Value);
}

/// <summary>
/// Farming, ported from FarmingActionStats / ActiveFarmingPlot (0.11.6), per plot. One planting grows
/// for Interval, then regrows Regrows times (RegrowInterval each); every harvest gives the product
/// (× 2 on doubling) and XP. Product = max(1, floor((base + flat) × (1 + %) × adjustment)), adjustment =
/// 1 − (max(0, pest − pest protection) + max(0, disease − disease protection)) / 100. Compost and
/// watering are options: they add the item's / category's templates for the plot. Seeds are spent per
/// planting unless preserved. Flowers (recipes with BonusesWhenGrown) are never harvested: they grow for
/// Interval giving their bonuses × PercentBonusesWhileGrowing (only if &gt; 0), then give them in full for
/// GrownInterval and empty the plot; no product, no XP. Active flowers (<see cref="FlowerBonus"/>) add their
/// bonuses to every farming row.
/// </summary>
/// <summary>A flower plot's bonuses at <paramref name="Multiplier"/> (1 while providing, the growing % while growing).</summary>
public sealed record FlowerBonus(GameObject Recipe, double Multiplier, string Label);

public static class Farming
{
    public const string Entity = "MelvorBase:Farming";
    private const string StatsType = "MelvorBase:FarmingAction";

    public static IEnumerable<GameObject> Composts(GameData data) =>
        data.OfType("Item").Where(i => i.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Compost", out _));

    public static bool IsFlower(GameObject recipe) =>
        recipe.Json.TryGetProperty("BonusesWhenGrown", out var b) && b.ValueKind == JsonValueKind.Object;

    public static IEnumerable<GameObject> Flowers(GameData data) => data.OfType("FarmingRecipe").Where(IsFlower);

    /// <summary>PercentBonusesWhileGrowing for a flower (its share of the bonuses while it grows; 0 without nodes).</summary>
    public static double GrowingMultiplier(GameData data, GameObject recipe, ModifierSet mods)
    {
        string? category = ActionCtx.Str(recipe.Json, "Category");
        string? plot = data.OfType("FarmingPlot").FirstOrDefault(p => ActionCtx.Str(p.Json, "Category") == category)?.Id;
        return new ActionCtx(mods, Entity, StatsType, "Passive", ("Recipe", recipe.Id), ("Plot", plot), ("Category", category))
            .Q("PercentBonusesWhileGrowing").Total;
    }

    /// <summary>Flower bonuses from the save's plots: providing → full, growing → × PercentBonusesWhileGrowing when &gt; 0.</summary>
    public static IReadOnlyList<FlowerBonus> FlowersFromSave(GameData data, IEnumerable<Melvor.Core.Saves.FarmingPlotSave> plots, ModifierSet mods)
    {
        var list = new List<FlowerBonus>();
        foreach (var p in plots)
        {
            if (p.Recipe is null || data.Get("FarmingRecipe", p.Recipe) is not { } r || !IsFlower(r)) continue;
            string name = r.DisplayName ?? r.Id;
            string plotName = data.Get("FarmingPlot", p.Plot)?.DisplayName ?? p.Plot;
            double hours = p.TicksLeft / 60.0 / 3600;
            if (p.State == Melvor.Core.Saves.FarmingPlotSave.ProvidingBonus)
                list.Add(new FlowerBonus(r, 1, $"{name} ({plotName}, {hours:0.#} h left)"));
            else if (p.State == Melvor.Core.Saves.FarmingPlotSave.Growing && GrowingMultiplier(data, r, mods) is var g && g > 0)
                list.Add(new FlowerBonus(r, g, $"{name} growing ({plotName}, × {g:P0}, {hours:0.#} h to full)"));
        }
        return list;
    }

    public static IReadOnlyList<FarmingResult> All(GameData data, Skills skills, ModifierSet mods, int level, string? compost, bool water,
        IReadOnlyList<FlowerBonus>? flowers = null)
    {
        if (flowers is { Count: > 0 })
        {
            var with = new ModifierSet();
            with.AddEntries(mods);
            foreach (var f in flowers)
                with.Add(new ModifierSource("Flower", f.Label), f.Recipe.Json.GetProperty("BonusesWhenGrown"), f.Multiplier);
            mods = with;
        }
        return ActionCtx.Recipes(data, skills, "FarmingRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level, compost, water)).OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();
    }

    // GrainMillStats and FarmingGrainMillComponent.GrainTimerFiredHandler.
    // The timer pays the full item transaction, with no preservation or doubling rolls.
    public static GrainBatch Mill(GameObject recipe, ModifierSet mods)
    {
        var a = new ActionCtx(mods, Entity, "MelvorBase:GrainMill", "GrainMill", ("Recipe", recipe.Id));
        var j = recipe.Json;
        var product = j.GetProperty("Product");
        int quantity = Math.Max(1, (int)((ActionCtx.Num(product, "Quantity") + a.Q("FlatProductQuantity").Total) *
            (1 + a.Q("PercentProductQuantity").Total)));
        double ms = Math.Floor((300_000 + a.Q("FlatInterval").Total) * (1 + a.Q("PercentInterval").Total));
        int ticks = Math.Max(1, (int)Math.Round(ms / (1000.0 / 60)));
        double price = 1 + a.Q("PercentIngredientCost").Total;
        var costs = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var ingredient in j.GetProperty("Ingredients").GetProperty("Items").EnumerateArray())
        {
            string item = ingredient.GetProperty("Item").GetString()!;
            costs[item] = costs.GetValueOrDefault(item) + Math.Max(1, (int)(ActionCtx.Num(ingredient, "Quantity") * price));
        }
        return new(product.GetProperty("Item").GetString()!, quantity, a.Xp(ActionCtx.Num(j, "BaseExperience")), ticks, costs);
    }

    public static FarmingResult Calculate(GameData data, GameObject recipe, ModifierSet baseMods, int level, string? compost, bool water)
    {
        if (IsFlower(recipe)) return Flower(data, recipe, baseMods, level);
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
        var required = new Dictionary<string, double>(StringComparer.Ordinal);
        if (j.TryGetProperty("Ingredients", out var ing) && ing.TryGetProperty("Items", out var its))
            foreach (var it in its.EnumerateArray())
            {
                string item = it.GetProperty("Item").GetString()!;
                int count = Math.Max(1, (int)(ActionCtx.Num(it, "Quantity") * (1 + costPct.Total)));
                required[item] = required.GetValueOrDefault(item) + count;
                double q = count * (1 - keep);
                costs.Add(new IngredientRate(item, "Item", q, q * cyclesPerHour));
            }
        if (compost is not null && Flag("CanCompost"))
        {
            required[compost] = required.GetValueOrDefault(compost) + 1;
            double q = 1 - Math.Clamp(compostKeep.Total, 0, 1);
            costs.Add(new IngredientRate(compost, "Item", q, q * cyclesPerHour));
        }

        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new FarmingResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon, cat?.DisplayName, lvl, level >= lvl,
            cycleMs / 3_600_000, harvests, product, adjustment, dbl, xp, cyclesPerHour * harvests * xp, perHour, plots.Count, items, costs, a.Breakdown)
        {
            GrowHours = grow / 3_600_000, RegrowHours = regrowI / 3_600_000, Regrows = regrows, GrownHours = grown / 3_600_000, ProductItem = productItem,
            PerPlanting = costs.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.Sum(c => c.PerAction), StringComparer.Ordinal),
            Required = required, AutomationCost = Automation(j, a), CanWater = Flag("CanWater"),
        };
    }

    // FarmingActionStats.GetItemCost applies flat then percent and rounds
    // automation up. Planting ingredients use a different rounding rule.
    private static IReadOnlyDictionary<string, double> Automation(JsonElement recipe, ActionCtx a)
    {
        var wine = new Dictionary<string, double>(StringComparer.Ordinal);
        if (recipe.TryGetProperty("AutomationCosts", out var costs) && costs.ValueKind == JsonValueKind.Object
            && costs.TryGetProperty("Items", out var items))
        {
            double flat = a.Q("FlatAutomationCost").Total, pct = a.Q("PercentAutomationCost").Total;
            foreach (var it in items.EnumerateArray())
                if (ActionCtx.Str(it, "Item") is { } id)
                    wine[id] = wine.GetValueOrDefault(id) + Math.Max(0, Math.Ceiling((ActionCtx.Num(it, "Quantity") + flat) * (1 + pct)));
        }
        return wine;
    }

    /// <summary>A flower row: no harvest (no product, no XP); cycle = grow + grown, bonus uptime over a replanting cycle.</summary>
    private static FarmingResult Flower(GameData data, GameObject recipe, ModifierSet mods, int level)
    {
        var j = recipe.Json;
        string? category = ActionCtx.Str(j, "Category");
        var cat = category is null ? null : data.Get("FarmingCategory", category);
        var plots = data.OfType("FarmingPlot").Where(p => ActionCtx.Str(p.Json, "Category") == category).ToList();
        var a = new ActionCtx(mods, Entity, StatsType, "Passive", ("Recipe", recipe.Id), ("Plot", plots.FirstOrDefault()?.Id), ("Category", category));
        var flatI = a.Q("FlatInterval");
        var pctI = a.Q("PercentInterval");
        double grow = Math.Floor((ActionCtx.Num(j, "BaseInterval") + flatI.Total) * (1 + pctI.Total));
        double grown = ActionCtx.Num(j, "GrownInterval");
        var growingQ = a.Q("PercentBonusesWhileGrowing");
        double g = Math.Max(0, growingQ.Total);
        double cycle = grow + grown;
        a.Add("Cycle", cycle / 3_600_000, $"grow {grow / 3_600_000:0.##} h, then gives its bonus for {grown / 3_600_000:0.##} h and the plot empties; never harvested (no product, no XP)",
            ("FlatInterval", flatI), ("PercentInterval", pctI));
        double uptime = cycle > 0 ? (grown + grow * g) / cycle : 0;
        a.Add("Bonus uptime", uptime, $"averaged over a replanting cycle: (grown + grow × {g:P0} while growing) / cycle; applies to all of Farming",
            ("PercentBonusesWhileGrowing", growingQ));
        var pres = a.Q("PreservationChance");
        double keep = Math.Clamp(pres.Total, 0, 1);
        var costs = new List<IngredientRate>();
        double cyclesPerHour = cycle > 0 ? 3_600_000 / cycle : 0;
        if (j.TryGetProperty("Ingredients", out var ing) && ing.TryGetProperty("Items", out var its))
            foreach (var it in its.EnumerateArray())
            {
                double q = Math.Max(1, (int)ActionCtx.Num(it, "Quantity")) * (1 - keep);
                costs.Add(new IngredientRate(it.GetProperty("Item").GetString()!, "Item", q, q * cyclesPerHour));
            }
        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new FarmingResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon, cat?.DisplayName, lvl, level >= lvl,
            cycle / 3_600_000, 0, 0, 1, 0, 0, 0, 0, plots.Count, [], costs, a.Breakdown)
        {
            GrowHours = grow / 3_600_000, GrownHours = grown / 3_600_000, IsFlower = true,
            PerPlanting = costs.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.Sum(c => c.PerAction), StringComparer.Ordinal),
            AutomationCost = Automation(j, a),
        };
    }
}
