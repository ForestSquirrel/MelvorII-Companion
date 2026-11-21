using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// An item gained per hour. Pool: the name of a weighted roll this item is one outcome of (e.g. the
/// Sacrificial Anvil's collectables); Share: this item's share of that pool's outcomes.
/// </summary>
public sealed record ItemRate(string ItemId, double PerHour, double Chance, int Quantity, string When, string? Pool = null, double Share = 0);

public sealed record WoodcuttingResult(
    string RecipeId, string Name, string? Icon, int LevelRequired, bool Unlocked,
    double IntervalMs, int MaxHealth, double HitsPerCut, int ProductQuantity, double DoublingChance,
    double XpPerCut, double CutsPerHour, double LogsPerHour, double XpPerHour,
    string ProductId, IReadOnlyList<ItemRate> ExtraItems, IReadOnlyList<StatBreakdown> Breakdown);

/// <summary>
/// Woodcutting rates, ported from WoodcuttingActionComponent / WoodcuttingActionStats (0.11.6):
/// each hit takes Interval ms and deals damage to the tree; when its health hits 0 the tree is cut
/// (product × doubling, XP, on-cut items); on-hit items roll every hit. Not modelled yet:
/// overgrowth effects.
/// </summary>
public static class Woodcutting
{
    public const string Entity = "MelvorBase:Woodcutting";
    private const string StatsType = "MelvorBase:WoodcuttingAction";
    private const int BaseWeakSpotDamage = 3;        // WoodcuttingActionComponent.BaseWeakSpotDamage
    private const double WeakSpotMaxHealthShare = 0.1; // MaxHitpointsWeakSpotDamage

    public static IReadOnlyList<WoodcuttingResult> All(GameData data, Skills skills, ModifierSet mods, int level) =>
        data.OfType("WoodcuttingRecipe")
            .Where(r => skills.SkillOf("WoodcuttingRecipe", r.Id) == Entity)
            .Select(r => Calculate(r, mods, level))
            .OrderBy(r => r.LevelRequired).ToList();

    public static WoodcuttingResult Calculate(GameObject recipe, ModifierSet mods, int level)
    {
        var j = recipe.Json;
        string category = j.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? cat : "";
        var context = new HashSet<string>(StringComparer.Ordinal)
        {
            ModifierSet.ComponentKey(Entity, "Action"), $"Recipe={recipe.Id}", $"Category={category}",
        };
        ModifierTotal Q(string stat, params string[] globals) => mods.Query(StatsType, stat, context, globals);

        var flatInterval = Q("FlatInterval", "GlobalFlatActionInterval");
        var pctInterval = Q("PercentInterval", "GlobalPercentActionInterval");
        var flatHealth = Q("FlatMaxHealth");
        var pctHealth = Q("PercentMaxHealth");
        var flatQty = Q("FlatProductQuantity");
        var doubling = Q("DoublingChance");
        var doubleDamage = Q("DoubleDamageChance");
        var instant = Q("InstantCutChance");
        var weakSpot = Q("WeakSpotChance");

        double baseInterval = Num(j, "BaseInterval");
        double interval = Math.Floor((baseInterval + flatInterval.Total) * (1 + pctInterval.Total));
        int baseHealth = (int)Num(j, "BaseMaxHealth");
        int maxHealth = Math.Max(1, (int)Math.Ceiling((baseHealth + flatHealth.Total) * (1 + pctHealth.Total)));
        var product = j.GetProperty("Product");
        int baseQty = product.TryGetProperty("Quantity", out var pq) ? pq.GetInt32() : 1;
        int qty = baseQty + (int)flatQty.Total;
        double dbl = Math.Clamp(doubling.Total, 0, 1);

        // XP: ExperienceStats.XpToAdd = (base + flat) × (1 + percent), from this recipe's context.
        var xpContext = new HashSet<string>(StringComparer.Ordinal) { ModifierSet.ComponentKey(Entity, "Experience") };
        var flatXp = mods.Query("MelvorBase:Experience", "FlatXPGained", xpContext, context, "GlobalFlatXpGained");
        var pctXp = mods.Query("MelvorBase:Experience", "PercentXPGained", xpContext, context, "GlobalPercentXpGained");
        double baseXp = Num(j, "BaseExperience");
        double xp = (baseXp + flatXp.Total) * (1 + pctXp.Total);

        double hits = ExpectedHits(maxHealth, Math.Clamp(instant.Total, 0, 1), Math.Clamp(weakSpot.Total, 0, 1), Math.Clamp(doubleDamage.Total, 0, 1));
        double cutsPerHour = interval > 0 ? 3_600_000 / (interval * hits) : 0;
        double hitsPerHour = cutsPerHour * hits;

        var extras = new List<ItemRate>();
        foreach (var (key, when, perHour) in new[] { ("RandomProductsPerHit", "per hit", hitsPerHour), ("RandomProductsPerCut", "per cut", cutsPerHour) })
        {
            if (!j.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            string kind = when == "per hit" ? "OnHit" : "OnCut";
            foreach (var p in arr.EnumerateArray())
            {
                string item = p.GetProperty("Item").GetString()!;
                var itemContext = new HashSet<string>(context) { $"Item={item}" };
                double flat = mods.Query(StatsType, $"Flat{kind}ItemChance", itemContext).Total;
                double pct = mods.Query(StatsType, $"Percent{kind}ItemChance", itemContext).Total;
                int addQty = (int)mods.Query(StatsType, $"Flat{kind}ItemQuantity", itemContext).Total;
                double chance = Math.Clamp((Num(p, "Chance") + flat) * (1 + pct), 0, 1);
                int q = (int)Num(p, "Quantity") + addQty;
                extras.Add(new ItemRate(item, perHour * chance * q * (1 + dbl), chance, q, when));
            }
        }

        int levelRequired = (int)Num(j, "Level");
        var breakdown = new List<StatBreakdown>
        {
            new("Interval", interval, $"floor(({baseInterval} + flat) × (1 + percent))",
                [ModifierPart.From("FlatInterval", flatInterval), ModifierPart.From("PercentInterval", pctInterval)]),
            new("Tree health", maxHealth, $"ceil(({baseHealth} + flat) × (1 + percent))",
                [ModifierPart.From("FlatMaxHealth", flatHealth), ModifierPart.From("PercentMaxHealth", pctHealth)]),
            new("Hits per tree", hits, "expected over the tree's health (instant cut, weak spot, double damage)",
                [ModifierPart.From("InstantCutChance", instant), ModifierPart.From("WeakSpotChance", weakSpot), ModifierPart.From("DoubleDamageChance", doubleDamage)]),
            new("Logs per tree", qty * (1 + dbl), $"({baseQty} + flat) × (1 + doubling chance)",
                [ModifierPart.From("FlatProductQuantity", flatQty), ModifierPart.From("DoublingChance", doubling)]),
            new("XP per tree", xp, $"({baseXp} + flat) × (1 + percent)",
                [ModifierPart.From("FlatXPGained", flatXp), ModifierPart.From("PercentXPGained", pctXp)]),
        };

        return new WoodcuttingResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon, levelRequired, level >= levelRequired,
            interval, maxHealth, hits, qty, dbl, xp, cutsPerHour, cutsPerHour * qty * (1 + dbl), cutsPerHour * xp,
            product.GetProperty("Item").GetString()!, extras, breakdown);
    }

    /// <summary>
    /// Expected hits to cut a tree with <paramref name="health"/> HP. Per hit (while HP &gt; 1):
    /// instant cut with p=instant; otherwise damage 1 (or 3 + 10% max HP on a weak spot), doubled on
    /// double damage. At 1 HP a hit always deals 1. Exact, by dynamic programming over remaining HP.
    /// </summary>
    public static double ExpectedHits(int health, double instant, double weakSpot, double doubleDamage)
    {
        if (health <= 0) return 0;
        int weak = BaseWeakSpotDamage + (int)(WeakSpotMaxHealthShare * health);
        var outcomes = new (int Damage, double P)[]
        {
            (1, (1 - weakSpot) * (1 - doubleDamage)),
            (2, (1 - weakSpot) * doubleDamage),
            (weak, weakSpot * (1 - doubleDamage)),
            (weak * 2, weakSpot * doubleDamage),
        };
        var e = new double[health + 1];
        e[0] = 0;
        e[1] = 1;
        for (int h = 2; h <= health; h++)
        {
            double rest = 0;
            foreach (var (dmg, p) in outcomes) rest += p * e[Math.Max(0, h - dmg)];
            e[h] = 1 + (1 - instant) * rest;
        }
        return e[health];
    }

    private static double Num(JsonElement o, string k) =>
        o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
