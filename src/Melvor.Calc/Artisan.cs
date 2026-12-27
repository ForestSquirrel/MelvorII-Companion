// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record IngredientRate(string Id, string Type, double PerAction, double PerHour)
{
    /// <summary>Quantity the game checks before rolling to preserve a recipe.</summary>
    public int Required { get; init; }

    // The full bill must still be in hand when beginning the last action.
    internal static double PayableActions(double stock, double spend, double required)
    {
        double first = Math.Max(required, spend);
        if (stock + 1e-9 < first) return 0;
        return spend > 0 ? 1 + Math.Floor((stock + 1e-9 - first) / spend) : double.PositiveInfinity;
    }

    /// <summary>Expected time covered by the bank, including the recipe's initial inventory check.</summary>
    public double HoursCoveredBy(double stock)
    {
        if (Required > 0 && stock + 1e-9 < Required) return 0;
        if (!(PerHour > 0)) return double.PositiveInfinity;
        return Required > 0 && PerAction > 0
            ? PayableActions(stock, PerAction, Required) * PerAction / PerHour
            : stock / PerHour;
    }

    internal static IngredientRate ForCraft(string id, string type, int quantity, double preserve, double actions)
    {
        double average = quantity * (1 - preserve);
        return new(id, type, average, average * actions) { Required = quantity };
    }
}

public sealed record CraftResult(
    string RecipeId, string Name, string? Icon, string? Category, int LevelRequired, bool Unlocked,
    double IntervalMs, int Steps, double IntervalsPerCraft, double PreservationChance, double DoublingChance,
    double XpPerCraft, double CraftsPerHour, double XpPerHour,
    IReadOnlyList<ItemRate> Products, IReadOnlyList<IngredientRate> Ingredients, IReadOnlyList<StatBreakdown> Breakdown,
    string? CurrencyId = null, double CurrencyPerHour = 0, double SuccessChance = 1, double RewardModeChance = 0);

/// <summary>
/// Artisan skills (Smithing, Crafting, Fletching, Runecrafting, Beastcrafting), ported from
/// ArtisanActionComponent / ArtisanActionStats (0.11.6). A recipe has Steps; each interval deals one
/// step (two on a skip while more than one remains). When done: ingredients are spent unless preserved,
/// every product whose chance roll passes is given (×2 doubling), and XP. Interval =
/// floor(base × (1 + %) + flat). Alternative reward modes (<see cref="ArtisanRewardMode"/>: Sacrificial Anvil,
/// Astral Offerings) are modelled when one is passed in.
/// </summary>
public static class Artisan
{
    public static readonly string[] Entities =
        ["MelvorBase:Smithing", "MelvorBase:Crafting", "MelvorBase:Fletching", "MelvorBase:Runecrafting", "MelvorBase:Beastcrafting"];

    private const string StatsType = "MelvorBase:ArtisanAction";

    public static IReadOnlyList<CraftResult> All(GameData data, Skills skills, ModifierSet mods, string entity, int level, ArtisanRewardMode? mode = null) =>
        ActionCtx.Recipes(data, skills, "ArtisanRecipe", entity)
            .Select(r => Calculate(data, r, mods, entity, level, mode)).OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();

    public static CraftResult Calculate(GameData data, GameObject recipe, ModifierSet mods, string entity, int level, ArtisanRewardMode? mode = null)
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
        int lvl = ActionCtx.LevelRequired(recipe, entity);
        int baseSteps = (int)Math.Max(1, ActionCtx.Num(j, "Steps")); // reward modes use ArtisanRecipe.Steps, not FlatSteps
        double modeChance = 0;

        var products = new List<ItemRate>();
        var productQuantities = new List<(string Item, int Quantity, double Chance)>();
        if (j.TryGetProperty("Products", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray())
            {
                string item = p.GetProperty("Item").GetString()!;
                double flat = a.QWith("FlatProductQuantity", ("Item", item)).Total;
                double pct = a.QWith("PercentProductQuantity", ("Item", item)).Total;
                int q = Math.Max(1, (int)((ActionCtx.Num(p, "Quantity") + flat) * (1 + pct)));
                double chance = p.TryGetProperty("Chance", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : 1;
                productQuantities.Add((item, q, chance));
                products.Add(new ItemRate(item, crafts * chance * q * (1 + dbl), chance, q, "per craft"));
            }
        string? currencyId = null;
        double currencyPerHour = 0;
        if (mode is SacrificialAnvil anvil && anvil.Allows(category))
        {
            modeChance = 1;
            // The products are sold on the spot instead of banked; XP and sale value get the anvil's bonuses.
            var (xpFactor, saleFactor) = (anvil!.ExpectedXpFactor, anvil.ExpectedSaleFactor);
            xp *= xpFactor;
            a.Add("Sacrificial Anvil XP", xpFactor,
                $"first roll: {anvil.XpChance:P3} for ×{anvil.XpMultiplier} XP → expected ×{xpFactor:0.#####}");
            double gpPerCraft = 0;
            foreach (var (item, q, chance) in productQuantities)
            {
                if (SellsFor(data, item) is not { } sale) continue;
                if (currencyId is not null && currencyId != sale.Currency) continue; // one currency per row; every smithing product sells for GP
                currencyId = sale.Currency;
                gpPerCraft += chance * ((1 - dbl) * anvil.ExpectedSale(q, sale.Quantity) + dbl * anvil.ExpectedSale(2 * q, sale.Quantity));
            }
            currencyPerHour = gpPerCraft * crafts;
            a.Add("Sacrificial Anvil sale value", gpPerCraft,
                $"products sold (×{anvil.SaleMultiplier} value on a {anvil.SaleChance:P3} first roll, truncated), per craft");
            products = anvil.CollectableRates(crafts, baseSteps).ToList();
            a.Add("Sacrificial Anvil collectables", baseSteps * anvil.CollectableChance,
                $"one roll per base step ({baseSteps}) at {anvil.CollectableChance:P3} each, per craft");
        }
        else if (mode is AstralOfferings offer && offer.Allows(category))
        {
            // ShouldProvideRewards rolls 1 − 0.99^Steps per craft: on a pass the products are destroyed for the
            // level-band gift (XP as normal); otherwise the craft gives its normal products.
            modeChance = AstralOfferings.OfferChance(baseSteps);
            double c = modeChance;
            products = products.Select(x => x with { PerHour = x.PerHour * (1 - c) }).ToList();
            foreach (var (item, qty) in offer.RewardsFor(lvl))
                products.Add(new ItemRate(item, crafts * c * qty, c, qty, "per craft"));
            a.Add($"{offer.Name} chance", c, $"1 − 0.99^{baseSteps} base steps: products offered for a gift (recipe level {lvl})");
        }
        var ingredients = new List<IngredientRate>();
        if (j.TryGetProperty("Ingredients", out var ing) && ing.ValueKind == JsonValueKind.Object)
        {
            foreach (var (key, type, idField) in new[] { ("Items", "Item", "Item"), ("Currencies", "Currency", "Currency") })
            {
                if (!ing.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array) continue;
                foreach (var it in list.EnumerateArray())
                {
                    int q = Math.Max(1, (int)(ActionCtx.Num(it, "Quantity") * (1 + costPct.Total)));
                    ingredients.Add(IngredientRate.ForCraft(it.GetProperty(idField).GetString()!, type, q, preserve, crafts));
                }
            }
        }

        return new CraftResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon,
            category is null ? null : data.ById(category).FirstOrDefault()?.DisplayName, lvl, level >= lvl,
            interval, steps, intervals, preserve, dbl, xp, crafts, crafts * xp, products, ingredients, a.Breakdown,
            currencyId, currencyPerHour, RewardModeChance: modeChance);
    }

    private static (string Currency, long Quantity)? SellsFor(GameData data, string itemId) =>
        data.Get("Item", itemId) is { } it && it.Json.TryGetProperty("SellsFor", out var p) && p.ValueKind == JsonValueKind.Object
        && p.TryGetProperty("Currency", out var c) && c.GetString() is { } cur
            ? (cur, p.TryGetProperty("Quantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetInt64() : 0)
            : null;

    /// <summary>Expected intervals to finish <paramref name="steps"/> steps when a skip deals two (only while more than one remains).</summary>
    public static double StepsDp(int steps, double skip)
    {
        var e = new double[steps + 1];
        if (steps >= 1) e[1] = 1;
        for (int h = 2; h <= steps; h++) e[h] = 1 + (1 - skip) * e[h - 1] + skip * e[h - 2];
        return e[steps];
    }
}

/// <summary>
/// An artisan skill's alternative reward mode (AlternativeRewardMode, from EntityConfig.RewardModes): a toggle
/// on the recipe that replaces the craft's rewards. Only recipes of AllowedCategories (null = all) use it.
/// </summary>
public abstract record ArtisanRewardMode(string Id, string Name, IReadOnlySet<string>? AllowedCategories, JsonElement UnlockRequirements)
{
    /// <summary>The game-data object type ("SacrificialAnvilRewardMode", …).</summary>
    public abstract string Type { get; }

    public bool Allows(string? category) => AllowedCategories is null || (category is not null && AllowedCategories.Contains(category));

    /// <summary>The skill's reward mode (first of EntityConfig.RewardModes that we model), or null when it has none.</summary>
    public static ArtisanRewardMode? For(GameData data, string entity)
    {
        if (data.Get(GameData.EntityConfigType, entity) is not { } cfg
            || !cfg.Json.TryGetProperty("RewardModes", out var modes) || modes.ValueKind != JsonValueKind.Array) return null;
        foreach (var m in modes.EnumerateArray())
        {
            if (ActionCtx.Str(m, "Id") is not { } id) continue;
            if (data.Get(SacrificialAnvil.TypeName, id) is { } anvil) return SacrificialAnvil.From(anvil);
            if (data.Get(AstralOfferings.TypeName, id) is { } offer) return AstralOfferings.From(offer);
        }
        return null;
    }

    protected static HashSet<string>? Categories(JsonElement j) =>
        j.TryGetProperty("AllowedCategories", out var ac) && ac.ValueKind == JsonValueKind.Array
            ? ac.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : null;

    protected static JsonElement Unlock(JsonElement j) => j.TryGetProperty("UnlockRequirements", out var u) ? u : default;
}

/// <summary>
/// Astral Offerings (AstralOfferingsRewardMode, 0.11.6). ShouldProvideRewards passes with 1 − 0.99^Steps (base
/// ArtisanRecipe.Steps); then the products are not given, and instead every reward whose [MinLevel, MaxLevel]
/// holds the recipe's level requirement in this skill is added, plus the normal XP. Otherwise the craft is normal.
/// </summary>
public sealed record AstralOfferings(
    string Id, string Name, IReadOnlyList<(string Item, int Quantity, int MinLevel, int MaxLevel)> Rewards,
    IReadOnlySet<string>? AllowedCategories, JsonElement UnlockRequirements)
    : ArtisanRewardMode(Id, Name, AllowedCategories, UnlockRequirements)
{
    public const string TypeName = "AstralOfferingsRewardMode";
    public override string Type => TypeName;

    public static double OfferChance(int baseSteps) => 1 - Math.Pow(0.99, baseSteps);

    public IEnumerable<(string Item, int Quantity)> RewardsFor(int level) =>
        Rewards.Where(r => level >= r.MinLevel && level <= r.MaxLevel).Select(r => (r.Item, r.Quantity));

    public static AstralOfferings From(GameObject o)
    {
        var j = o.Json;
        var rewards = new List<(string, int, int, int)>();
        if (j.TryGetProperty("Rewards", out var rs) && rs.ValueKind == JsonValueKind.Array)
            foreach (var r in rs.EnumerateArray())
                if (ActionCtx.Str(r, "Item") is { } item)
                    rewards.Add((item, (int)ActionCtx.Num(r, "Quantity"), (int)ActionCtx.Num(r, "MinLevel"), (int)ActionCtx.Num(r, "MaxLevel")));
        return new AstralOfferings(o.Id, o.DisplayName ?? o.Id, rewards, Categories(j), Unlock(j));
    }
}

/// <summary>
/// The Sacrificial Anvil reward mode (SacrificialAnvilRewardMode.ProvideRewards, 0.11.6). On a successful
/// craft the products are not banked: for each of the recipe's <i>base</i> Steps (ArtisanRecipe.Steps, not
/// the FlatSteps-modified count) one weighted roll is made: bonus XP / bonus sale value / a collectable.
/// Only the first roll (i == 0) can set the XP or sale multiplier; a collectable is given on every roll.
/// Every product whose chance passes is then sold: (long)(qty (×2 doubling) × SellsFor × saleMultiplier),
/// and the craft's XP is multiplied by the XP multiplier. Ingredients and preservation are unchanged.
/// </summary>
public sealed record SacrificialAnvil(
    string Id, string Name, int XpWeight, double XpMultiplier, int SaleWeight, double SaleMultiplier, int CollectableWeight,
    IReadOnlyList<(string Item, int Min, int Max, int Weight)> Collectables, IReadOnlySet<string>? AllowedCategories,
    JsonElement UnlockRequirements)
    : ArtisanRewardMode(Id, Name, AllowedCategories, UnlockRequirements)
{
    public const string TypeName = "SacrificialAnvilRewardMode";
    public override string Type => TypeName;

    private int TotalWeight => XpWeight + SaleWeight + CollectableWeight;
    public double XpChance => TotalWeight > 0 ? (double)XpWeight / TotalWeight : 0;
    public double SaleChance => TotalWeight > 0 ? (double)SaleWeight / TotalWeight : 0;
    public double CollectableChance => TotalWeight > 0 ? (double)CollectableWeight / TotalWeight : 0;

    public double ExpectedXpFactor => 1 + XpChance * (XpMultiplier - 1);
    public double ExpectedSaleFactor => 1 + SaleChance * (SaleMultiplier - 1);

    /// <summary>Expected currency for <paramref name="quantity"/> items sold, with the game's truncation to long.</summary>
    public double ExpectedSale(int quantity, long sellsFor) =>
        (1 - SaleChance) * (long)((double)(quantity * sellsFor) * 1.0)
        + SaleChance * (long)((double)(quantity * sellsFor) * SaleMultiplier);

    /// <summary>
    /// Collectables for <paramref name="craftsPerHour"/> crafts of <paramref name="baseSteps"/> reward rolls each.
    /// Chance = expected collectables of that item per craft (rolls × collectable chance × weight share × average
    /// quantity), so 1 / Chance is "one in N crafts"; Share = the item's weight share of the table.
    /// </summary>
    public IEnumerable<ItemRate> CollectableRates(double craftsPerHour, int baseSteps)
    {
        int total = Collectables.Sum(c => c.Weight);
        if (total <= 0) yield break;
        foreach (var (item, min, max, weight) in Collectables)
        {
            double share = (double)weight / total;
            double perCraft = baseSteps * CollectableChance * share * (min + max) / 2.0;
            yield return new ItemRate(item, craftsPerHour * perCraft, perCraft, max, "per craft", $"{Name} collectable", share);
        }
    }

    public static SacrificialAnvil From(GameObject o)
    {
        var j = o.Json;
        var collectables = new List<(string, int, int, int)>();
        if (j.TryGetProperty("Collectables", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var c in cs.EnumerateArray())
                if (ActionCtx.Str(c, "Item") is { } item)
                    collectables.Add((item, (int)ActionCtx.Num(c, "MinQuantity"), (int)ActionCtx.Num(c, "MaxQuantity"), (int)ActionCtx.Num(c, "Weight")));
        return new SacrificialAnvil(o.Id, o.DisplayName ?? o.Id,
            (int)ActionCtx.Num(j, "BonusXpWeight"), ActionCtx.Num(j, "BonusXpMultiplier"),
            (int)ActionCtx.Num(j, "BonusSaleValueWeight"), ActionCtx.Num(j, "BonusSaleValueMultiplier"),
            (int)ActionCtx.Num(j, "CollectableWeight"), collectables, Categories(j), Unlock(j));
    }
}
