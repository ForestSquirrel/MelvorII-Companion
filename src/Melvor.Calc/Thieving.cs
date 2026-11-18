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
    string? CurrencyId, long CurrencyMin, long CurrencyMax, double Fortune, double Doubling);

/// <summary>
/// Thieving, ported from ThievingActionComponent / ThievingActionStats (0.11.6). Each attempt takes
/// Interval and succeeds with min(1, (100 + stealth) / (100 + perception)). A failure deals damage and,
/// unless avoided, stuns: the next wait is the stun interval with no action. A success rolls currency,
/// common and rare loot (quantity × (1 + fortune/100), floored, doubling ×2) and advances one stage (two
/// on a skip). Past the last stage: completion loot and XP. Not modelled: same-area pickpocketing.
/// </summary>
public static class Thieving
{
    public const string Entity = "MelvorBase:Thieving";
    private const string StatsType = "MelvorBase:ThievingAction";
    private const double BaseStunInterval = 2000; // ThievingActionComponent.BaseStunInterval

    public static IReadOnlyList<ThievingResult> All(GameData data, Skills skills, ModifierSet mods, int level) =>
        ActionCtx.Recipes(data, skills, "ThievingRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level)).OrderBy(r => r.LevelRequired).ToList();

    public static ThievingResult Calculate(GameData data, GameObject recipe, ModifierSet mods, int level)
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
            items.Select(kv => new ItemRate(kv.Key, kv.Value.PerHour, kv.Value.Chance, kv.Value.Qty, kv.Value.When)).ToList(),
            a.Breakdown,
            new ThievingStats(interval, success, stun, Math.Clamp(stunAvoid.Total, 0, 1), Math.Clamp(dmgAvoid.Total, 0, 1), (int)damage,
                stages, Math.Clamp(skip.Total, 0, 1), xp, common, rare, curr, currency, (long)curLo, (long)curHi, fortune, dbl));
    }

    /// <summary>Expected successes to pass <paramref name="stages"/> stages when a skip advances two.</summary>
    public static double SuccessesToComplete(int stages, double skip)
    {
        var e = new double[stages + 2];
        for (int r = 1; r <= stages; r++)
            e[r] = 1 + (1 - skip) * e[r - 1] + skip * (r >= 2 ? e[r - 2] : 0);
        return e[stages];
    }

    /// <summary>Average of floor(q × (1 + fortune/100)) for q uniform in [min, max].</summary>
    public static double AverageFortuneQuantity(int min, int max, double fortune)
    {
        if (max < min) max = min;
        double sum = 0;
        for (int q = min; q <= max; q++) sum += Math.Floor(q * (1 + fortune / 100));
        return sum / (max - min + 1);
    }
}
