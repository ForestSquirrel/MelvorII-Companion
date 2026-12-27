// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record MiningResult(
    string RecipeId, string Name, string? Icon, int LevelRequired, bool Unlocked,
    double IntervalMs, double BreakChance, int MaxHits, double HitsPerRock, double OrePerRock, double ShatterChance,
    double XpPerRock, double RocksPerHour, double OrePerHour, double XpPerHour, string ProductId,
    IReadOnlyList<ItemRate> Extras, IReadOnlyList<StatBreakdown> Breakdown);

/// <summary>
/// Mining, ported from MiningActionComponent / MiningActionStats (0.11.6). Each hit takes Interval.
/// Prospecting: with the rock-break chance c a hit breaks the rock early; otherwise progress grows by c
/// and the rock breaks when it reaches 1 (from the minimum prospecting value). A break gives the ore
/// (+1 on the additional-quantity roll, ×2 doubling, ×3 on a shatter which also doubles XP), XP and,
/// with a bar chance, the ore's bar. Every hit rolls on-hit items, stone and essence.
/// </summary>
public static class Mining
{
    public const string Entity = "MelvorBase:Mining";
    private const string StatsType = "MelvorBase:MiningAction";
    private const double BreakThreshold = 0.9999; // MiningActionComponent

    public static IReadOnlyList<MiningResult> All(GameData data, Skills skills, ModifierSet mods, int level) =>
        ActionCtx.Recipes(data, skills, "MiningRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level)).OrderBy(r => r.LevelRequired).ToList();

    public static MiningResult Calculate(GameData data, GameObject recipe, ModifierSet mods, int level)
    {
        var j = recipe.Json;
        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Recipe", recipe.Id), ("Category", ActionCtx.Str(j, "Category")));

        var flatI = a.Q("FlatInterval", "GlobalFlatActionInterval");
        var pctI = a.Q("PercentInterval", "GlobalPercentActionInterval");
        double baseI = ActionCtx.Num(j, "BaseInterval");
        double interval = Math.Floor((baseI + flatI.Total) * (1 + pctI.Total));
        a.Add("Interval", interval, $"floor(({baseI} + flat) × (1 + percent))", ("FlatInterval", flatI), ("PercentInterval", pctI));

        var incBreak = a.Q("PercentIncreaseRockBreakChance");
        var minProspect = a.Q("FlatMinimumProspecting");
        double baseC = ActionCtx.Num(j, "BaseProductChance");
        double c = Math.Clamp(baseC * (1 + incBreak.Total), 0, 1);
        double m = minProspect.Total;
        int maxHits = MaxHits(c, m);
        double hits = c <= 0 ? double.PositiveInfinity : c >= 1 ? 1 : (1 - Math.Pow(1 - c, maxHits)) / c;
        a.Add("Hits per rock", hits, $"break chance {baseC} × (1 + %) = {c:0.####} per hit; progress +{c:0.####} per hit from {m}, so at most {maxHits} hits",
            ("PercentIncreaseRockBreakChance", incBreak), ("FlatMinimumProspecting", minProspect));

        var flatQty = a.Q("FlatProductQuantity");
        var addQty = a.Q("AdditionalProductQuantityChance");
        var doubling = a.Q("DoublingChance");
        var shatter = a.Q("ShatterChance");
        double dbl = Math.Clamp(doubling.Total, 0, 1);
        double sh = Math.Clamp(shatter.Total, 0, 1);
        var product = j.GetProperty("Product");
        double baseQty = ActionCtx.Num(product, "Quantity");
        double ore = (baseQty + (int)flatQty.Total + Math.Clamp(addQty.Total, 0, 1)) * (1 + dbl) * (1 + 2 * sh);
        a.Add("Ore per rock", ore, $"({baseQty} + flat + additional chance) × (1 + doubling) × (1 + 2 × shatter)",
            ("FlatProductQuantity", flatQty), ("AdditionalProductQuantityChance", addQty), ("DoublingChance", doubling), ("ShatterChance", shatter));

        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience")) * (1 + sh); // shatter: XP × 2
        double hitsPerHour = interval > 0 ? 3_600_000 / interval : 0;
        double rocks = double.IsInfinity(hits) ? 0 : hitsPerHour / hits;

        var extras = new List<ItemRate>();
        if (j.TryGetProperty("RandomProductsPerHit", out var rp) && rp.ValueKind == JsonValueKind.Array)
            foreach (var p in rp.EnumerateArray())
            {
                string item = p.GetProperty("Item").GetString()!;
                double flat = a.QWith("FlatOnHitItemChance", ("Item", item)).Total;
                double pct = a.QWith("PercentOnHitItemChance", ("Item", item)).Total;
                double ch = Math.Clamp((ActionCtx.Num(p, "Chance") + flat) * (1 + pct), 0, 1);
                extras.Add(new ItemRate(item, hitsPerHour * ch * ActionCtx.Num(p, "Quantity") * (1 + dbl), ch, (int)ActionCtx.Num(p, "Quantity"), "per hit"));
            }
        void PerHitList(string configKey, string stat)
        {
            double ch = Math.Clamp(a.Q(stat).Total, 0, 1);
            if (ch <= 0 || data.Get(GameData.EntityConfigType, Entity) is not { } cfg || !cfg.Json.TryGetProperty(configKey, out var list)) return;
            foreach (var e in list.EnumerateArray())
                if (ActionCtx.Str(e, "Id") is { } item) extras.Add(new ItemRate(item, hitsPerHour * ch * (1 + dbl), ch, 1, "per hit"));
        }
        PerHitList("StoneItems", "StoneItemChance");
        PerHitList("EssenceItems", "EssenceItemChance");
        if (ActionCtx.Str(j, "BarItem") is { } bar)
        {
            double barChance = Math.Clamp(a.Q("BarItemChance").Total, 0, 1);
            if (barChance > 0) extras.Add(new ItemRate(bar, rocks * barChance * (1 + dbl), barChance, 1, "per rock"));
        }

        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new MiningResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon, lvl, level >= lvl,
            interval, c, maxHits, hits, ore, sh, xp, rocks, rocks * ore, rocks * xp, product.GetProperty("Item").GetString()!,
            extras, a.Breakdown);
    }

    /// <summary>Hits until progress (from <paramref name="start"/>, +c per hit) reaches the threshold.</summary>
    public static int MaxHits(double c, double start)
    {
        if (c <= 0) return int.MaxValue;
        double progress = start;
        int n = 0;
        while (n < 100_000)
        {
            n++;
            progress += c;
            if (progress >= BreakThreshold) return n;
        }
        return n;
    }
}
