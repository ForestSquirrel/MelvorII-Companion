// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record ThievingResult(
    string RecipeId, string Name, string? Icon, string? Location, string RecipeType, int LevelRequired, bool Unlocked,
    double IntervalMs, double SuccessChance, double Stealth, double Perception, int Stages, double SuccessesPerCompletion,
    double StunIntervalMs, double XpPerCompletion, double AttemptsPerHour, double CompletionsPerHour, double XpPerHour,
    double CurrencyPerHour, string? CurrencyId, double DamagePerHour,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<StatBreakdown> Breakdown, ThievingStats? Stats = null);

/// <summary>Per-attempt stats of one thieving action (for the simulator).</summary>
public sealed record ThievingStats(
    double IntervalMs, double SuccessChance, double StunMs, double StunAvoid, double DamageAvoid, int Damage,
    int Stages, double SkipStage, double XpPerCompletion, double CommonChance, double RareChance, double CurrencyChance,
    string? CurrencyId, long CurrencyMin, long CurrencyMax, double Fortune, double Doubling,
    double SameAreaChance = 0, IReadOnlyList<SameAreaTarget>? SameArea = null);

/// <summary>Another NPC in the same location that a same-area pickpocket rolls (its own success and loot stats).</summary>
public sealed record SameAreaTarget(GameObject Recipe, ThievingStats Stats);

/// <summary>
/// Thieving, ported from ThievingActionComponent / ThievingActionStats (0.11.6). Each attempt takes
/// Interval and succeeds with min(1, (100 + stealth) / (100 + perception)). A failure deals damage and,
/// unless avoided, stuns: the next wait is the stun interval with no action. A success rolls currency,
/// common and rare loot (quantity × (1 + fortune/100), floored, doubling ×2) and advances one stage (two
/// on a skip). Past the last stage: completion loot and XP.
/// Same-area pickpocketing: after a success, SameAreaPickpocketChance (Ko major node 2: +10 % for NPCs) makes
/// every other unlocked recipe of the same type in the location roll its own success; each success gives
/// that recipe's currency/common/rare loot with its own stats. No stages, XP, damage or stun for those rolls.
/// </summary>
public static class Thieving
{
    public const string Entity = "MelvorBase:Thieving";
    private const string StatsType = "MelvorBase:ThievingAction";
    private const double BaseStunInterval = 2000; // ThievingActionComponent.BaseStunInterval

    /// <param name="otherRequirements">Requirements other than the level for a same-area target (e.g. read from the save); null: none.</param>
    /// <param name="targets">Only calculate these primary targets. Same-area rolls still consider every eligible neighbour.</param>
    public static IReadOnlyList<ThievingResult> All(GameData data, Skills skills, ModifierSet mods, int level,
        Func<GameObject, bool>? otherRequirements = null, IReadOnlySet<string>? targets = null)
    {
        // Several NPCs can pickpocket the same neighbour. Its own roll ignores
        // same-area loot and depends only on this table's level and modifiers.
        var neighbours = new Dictionary<string, ThievingResult>(StringComparer.Ordinal);
        ThievingResult Direct(GameObject target) => neighbours.TryGetValue(target.Id, out var cached) ? cached
            : neighbours[target.Id] = Calculate(data, target, mods, level, sameArea: false);
        return ActionCtx.Recipes(data, skills, "ThievingRecipe", Entity)
            .Where(r => targets is null || targets.Contains(r.Id))
            .Select(r => CalculateCore(data, r, mods, level, otherRequirements, Direct)).OrderBy(r => r.LevelRequired).ToList();
    }

    /// <summary>The other recipes a same-area pickpocket at <paramref name="recipe"/> rolls: same location and type, unlocked at this level.</summary>
    public static IEnumerable<GameObject> SameAreaRecipes(GameData data, GameObject recipe, int level, Func<GameObject, bool>? otherRequirements = null)
    {
        string? category = ActionCtx.Str(recipe.Json, "Category"), type = ActionCtx.Str(recipe.Json, "RecipeType");
        if (category is null || type is null) return [];
        return data.OfType("ThievingRecipe").Where(o => o.Id != recipe.Id
            && ActionCtx.Str(o.Json, "Category") == category && ActionCtx.Str(o.Json, "RecipeType") == type
            && level >= ActionCtx.LevelRequired(o, Entity) && (otherRequirements?.Invoke(o) ?? true));
    }

    public static ThievingResult Calculate(GameData data, GameObject recipe, ModifierSet mods, int level,
        Func<GameObject, bool>? otherRequirements = null, bool sameArea = true) =>
        CalculateCore(data, recipe, mods, level, otherRequirements,
            sameArea ? target => Calculate(data, target, mods, level, sameArea: false) : null);

    private static ThievingResult CalculateCore(GameData data, GameObject recipe, ModifierSet mods, int level,
        Func<GameObject, bool>? otherRequirements, Func<GameObject, ThievingResult>? direct)
    {
        var j = recipe.Json;
        string? category = ActionCtx.Str(j, "Category");
        string type = ActionCtx.Str(j, "RecipeType") ?? "";
        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Recipe", recipe.Id), ("RecipeType", type), ("Category", category));

        var flatI = a.Q("FlatInterval", "GlobalFlatActionInterval");
        var pctI = a.Q("PercentInterval", "GlobalPercentActionInterval");
        double baseI = ActionCtx.Num(j, "BaseInterval");
        double interval = Math.Floor((baseI + flatI.Total) * (1 + pctI.Total));
        a.Add("Interval", interval, $"floor(({baseI} + flat) × (1 + percent))", ("FlatInterval", flatI), ("PercentInterval", pctI));

        var flatSt = a.Q("FlatStealth");
        var pctSt = a.Q("PercentStealth");
        double stealth = Math.Max(Math.Floor((level + flatSt.Total) * (1 + pctSt.Total)), 0);
        var flatPe = a.Q("FlatPerception");
        var pctPe = a.Q("PercentPerception");
        double basePe = ActionCtx.Num(j, "Perception");
        double perception = Math.Max(Math.Floor((basePe + flatPe.Total) * (1 + pctPe.Total)), 0);
        double success = Math.Min(1, (100 + stealth) / (100 + perception));
        a.Add("Stealth", stealth, $"floor(({level} level + flat) × (1 + percent))", ("FlatStealth", flatSt), ("PercentStealth", pctSt));
        a.Add("Perception", perception, $"floor(({basePe} + flat) × (1 + percent))", ("FlatPerception", flatPe), ("PercentPerception", pctPe));
        a.Add("Success chance", success, "min(1, (100 + stealth) / (100 + perception))");

        var flatStages = a.Q("FlatStages");
        int stages = Math.Max(1, (int)ActionCtx.Num(j, "Stages") + (int)flatStages.Total);
        var skip = a.Q("SkipStageChance");
        double perCompletion = SuccessesToComplete(stages, Math.Clamp(skip.Total, 0, 1));
        a.Add("Successes per completion", perCompletion, $"{stages} stages; a skip advances two", ("FlatStages", flatStages), ("SkipStageChance", skip));

        var flatStun = a.Q("FlatStunInterval");
        var pctStun = a.Q("PercentStunInterval");
        var stunAvoid = a.Q("StunAvoidanceChance");
        double stun = Math.Floor((BaseStunInterval + flatStun.Total) * (1 + pctStun.Total));
        double stunChance = (1 - success) * (1 - Math.Clamp(stunAvoid.Total, 0, 1));
        a.Add("Stun", stun, $"floor(({BaseStunInterval} + flat) × (1 + percent)), after a failed attempt unless avoided",
            ("FlatStunInterval", flatStun), ("PercentStunInterval", pctStun), ("StunAvoidanceChance", stunAvoid));

        double timePerAttempt = interval + stunChance * stun;
        double attempts = timePerAttempt > 0 ? 3_600_000 / timePerAttempt : 0;
        double successes = attempts * success;
        double completions = successes / perCompletion;

        var doubling = a.Q("DoublingChance");
        double dbl = Math.Clamp(doubling.Total, 0, 1);
        var fortuneFlat = a.Q("FlatFortune");
        var fortuneUnder = a.Q("FlatFortuneUnderSuccess");
        double fortune = fortuneFlat.Total + (success < 1 ? fortuneUnder.Total : 0);
        a.Add("Fortune", fortune, "item quantity × (1 + fortune / 100), floored; the 'under 100% success' part only counts below 100%",
            ("FlatFortune", fortuneFlat), ("FlatFortuneUnderSuccess", fortuneUnder), ("DoublingChance", doubling));

        var commonP = a.Q("PercentCommonLootChance");
        var rareP = a.Q("PercentRareLootChance");
        var currP = a.Q("PercentCurrencyLootChance");
        double common = Math.Clamp(ActionCtx.Num(j, "BaseCommonLootChance") * (1 + commonP.Total), 0, 1);
        double rare = Math.Clamp(ActionCtx.Num(j, "BaseRareLootChance") * (1 + rareP.Total), 0, 1);
        double curr = Math.Clamp(ActionCtx.Num(j, "BaseCurrencyLootChance") * (1 + currP.Total), 0, 1);
        a.Add("Loot chances", common, $"common {common:P2}, rare {rare:P3}, currency {curr:P1} per success",
            ("PercentCommonLootChance", commonP), ("PercentRareLootChance", rareP), ("PercentCurrencyLootChance", currP));

        var items = new Dictionary<string, (double PerHour, double Chance, int Qty, string When)>(StringComparer.Ordinal);
        void Table(string key, double rollsPerHour, double chancePerRoll, string when)
        {
            if (!j.TryGetProperty(key, out var table) || table.ValueKind != JsonValueKind.Array) return;
            double total = table.EnumerateArray().Sum(t => ActionCtx.Num(t, "Weight"));
            if (total <= 0) return;
            foreach (var t in table.EnumerateArray())
            {
                string item = t.GetProperty("Item").GetString()!;
                double share = ActionCtx.Num(t, "Weight") / total;
                double qty = AverageFortuneQuantity((int)ActionCtx.Num(t, "MinQuantity"), (int)ActionCtx.Num(t, "MaxQuantity"), fortune) * (1 + dbl);
                double add = rollsPerHour * chancePerRoll * share * qty;
                var prev = items.GetValueOrDefault(item);
                items[item] = (prev.PerHour + add, chancePerRoll * share, (int)ActionCtx.Num(t, "MaxQuantity"), when);
            }
        }
        Table("CommonDropTable", successes, common, "common");
        Table("RareDropTable", successes, rare, "rare");
        Table("CompletionDropTable", completions, 1, "on completion");

        // Currency: uniform in floor((min + flat) × (1 + %)) .. floor((max + flat) × (1 + %)).
        string? currency = null;
        double currencyPerHour = 0;
        double curLo = 0, curHi = 0;
        if (j.TryGetProperty("CurrencyReward", out var cr) && cr.ValueKind == JsonValueKind.Object)
        {
            currency = ActionCtx.Str(cr, "Currency");
            var flatC = a.Q("FlatCurrencyReward");
            var pctC = a.Q("PercentCurrencyReward");
            double lo = Math.Max(0, Math.Floor((ActionCtx.Num(cr, "MinQuantity") + flatC.Total) * (1 + pctC.Total)));
            double hi = Math.Max(0, Math.Floor((ActionCtx.Num(cr, "MaxQuantity") + flatC.Total) * (1 + pctC.Total)));
            currencyPerHour = successes * curr * (lo + hi) / 2;
            (curLo, curHi) = (lo, hi);
            a.Add("Currency per success", curr * (lo + hi) / 2, $"{curr:P1} × average of {lo}–{hi}", ("FlatCurrencyReward", flatC), ("PercentCurrencyReward", pctC));
        }

        // Same-area pickpocketing: per success, the chance × each other target's success × its loot per success.
        var sameQ = a.Q("SameAreaPickpocketChance");
        double sameChance = Math.Clamp(sameQ.Total, 0, 1);
        var targets = new List<SameAreaTarget>();
        var sameItems = new Dictionary<string, (double PerHour, int Qty)>(StringComparer.Ordinal);
        if (direct is not null && sameChance > 0)
        {
            foreach (var o in SameAreaRecipes(data, recipe, level, otherRequirements))
            {
                var or = direct(o);
                targets.Add(new SameAreaTarget(o, or.Stats!));
                double oSuccesses = or.AttemptsPerHour * or.SuccessChance;
                if (oSuccesses <= 0) continue;
                double rolls = successes * sameChance * or.SuccessChance; // target successes per hour
                foreach (var it in or.Items.Where(i => i.When is "common" or "rare"))
                {
                    var prev = sameItems.GetValueOrDefault(it.ItemId);
                    sameItems[it.ItemId] = (prev.PerHour + rolls * it.PerHour / oSuccesses, Math.Max(prev.Qty, it.Quantity));
                }
                if (or.CurrencyId is not null && or.CurrencyId == currency) currencyPerHour += rolls * or.CurrencyPerHour / oSuccesses;
            }
            a.Add("Same-area pickpocket", sameChance,
                targets.Count == 0 ? "no other unlocked NPC here" :
                $"after a success, each other NPC here rolls its own success: {string.Join(", ", targets.Select(t => $"{t.Recipe.DisplayName ?? t.Recipe.Id} {t.Stats.SuccessChance:P0}"))}",
                ("SameAreaPickpocketChance", sameQ));
        }

        // Damage: uniform 1..Damage on a failed attempt, unless avoided.
        var dmgAvoid = a.Q("DamageAvoidanceChance");
        double damage = ActionCtx.Num(j, "Damage");
        double damagePerHour = attempts * (1 - success) * (1 - Math.Clamp(dmgAvoid.Total, 0, 1)) * (1 + damage) / 2;

        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));
        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new ThievingResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon,
            category is null ? null : data.Get("ThievingLocation", category)?.DisplayName,
            data.Get("ThievingRecipeType", type)?.DisplayName ?? Skills.Name(type), lvl, level >= lvl,
            interval, success, stealth, perception, stages, perCompletion, stun, xp, attempts, completions, completions * xp,
            currencyPerHour, currency, damagePerHour,
            [.. items.Select(kv => new ItemRate(kv.Key, kv.Value.PerHour, kv.Value.Chance, kv.Value.Qty, kv.Value.When)),
                .. sameItems.Select(kv => new ItemRate(kv.Key, kv.Value.PerHour, 0, kv.Value.Qty, "same area"))],
            a.Breakdown,
            new ThievingStats(interval, success, stun, Math.Clamp(stunAvoid.Total, 0, 1), Math.Clamp(dmgAvoid.Total, 0, 1), (int)damage,
                stages, Math.Clamp(skip.Total, 0, 1), xp, common, rare, curr, currency, (long)curLo, (long)curHi, fortune, dbl,
                sameChance, targets));
    }

    /// <summary>Expected successes to pass <paramref name="stages"/> stages when a skip advances two.</summary>
    public static double SuccessesToComplete(int stages, double skip)
    {
        var e = new double[stages + 2];
        for (int r = 1; r <= stages; r++)
            e[r] = 1 + (1 - skip) * e[r - 1] + skip * (r >= 2 ? e[r - 2] : 0);
        return e[stages];
    }

    internal static int FortuneQuantity(int quantity, double fortune) => (int)Math.Floor(quantity * (1 + fortune / 100));

    /// <summary>Average of floor(q × (1 + fortune/100)) for q uniform in [min, max].</summary>
    public static double AverageFortuneQuantity(int min, int max, double fortune)
    {
        if (max < min) max = min;
        double sum = 0;
        for (int q = min; q <= max; q++) sum += FortuneQuantity(q, fortune);
        return sum / (max - min + 1);
    }
}
