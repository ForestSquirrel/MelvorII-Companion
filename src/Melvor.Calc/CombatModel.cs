using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Everything that goes into one combatant's stats. Component: "Player" or "Enemy" (the modifier
/// context Combat/Player or Combat/Enemy). Base stats are the summed CombatStat values of the gear
/// (or the enemy's own stats, plus a spell's stats for magic).
/// </summary>
public sealed record CombatantSetup(
    string Component, string StanceId, IReadOnlyDictionary<string, int> Levels, IReadOnlyDictionary<string, double> BaseStats,
    IReadOnlyDictionary<string, int> PowerRatings, IReadOnlyDictionary<string, int> ProtectionRatings,
    string ElementId, string DamageTypeId, int AreaDarkness, ModifierSet Mods);

/// <summary>One combatant's computed stats (CharacterStats), with a breakdown of what went into them.</summary>
public sealed record CombatantStats(
    CombatantSetup Setup, string StyleId, IReadOnlyDictionary<string, int> Levels, IReadOnlyDictionary<string, double> Stats,
    int AccuracyRating, IReadOnlyDictionary<string, int> EvasionRatings, int MaxHit, int MinHit, double AttackInterval,
    int MaxHitpoints, int MaxWard, int Armour, int BaseArmour, int BaseMaxWard, double Lifesteal, double CritChance, double CritMultiplier,
    int DarknessPenalty, double PercentDamageDealt, double PercentDamageTaken, double DamageNegationChance,
    IReadOnlyDictionary<string, int> Power, IReadOnlyDictionary<string, int> Protection, IReadOnlyList<StatBreakdown> Breakdown,
    int BaseMaxHitpoints = 0);

/// <summary>
/// The game's combat stat formulas (CharacterStats, TargetCharacterStats, CharacterComponent; 0.11.6).
/// Styles, stances, levels and stats are data: a style names its accuracy/evasion level mix, max hit
/// formula and armour/ward/lifesteal/interval stats; a stance names its accuracy and evasion stats.
/// </summary>
public static class CombatModel
{
    public const string CharacterStats = "MelvorBase:Character";
    /// <summary>Darkness past light at which accuracy is gone: −5 % per point, at most 20 points.</summary>
    public const int MaxDarkness = 20;
    public const string TargetStats = "MelvorBase:Target";

    private static string Ctx(string component) => ModifierSet.ComponentKey("MelvorBase:Combat", component);

    /// <summary>CharacterModifierContext: component, style, stance, plus level/stat/damage type/element.</summary>
    /// <remarks>Built once per combination and shared (read-only): the loadout search asks for the same few thousands of times.</remarks>
    private static HashSet<string> Context(string component, string style, string stance, string element,
        string? level = null, string? stat = null, string? damageType = null) =>
        ContextCache.GetOrAdd((component, style, stance, element, level, stat, damageType), static k =>
        {
            var c = new HashSet<string>(StringComparer.Ordinal) { Ctx(k.Component), $"CombatStyle={k.Style}", $"AttackStance={k.Stance}", $"Element={k.Element}" };
            if (k.Level is not null) c.Add($"CombatLevel={k.Level}");
            if (k.Stat is not null) c.Add($"CombatStat={k.Stat}");
            if (k.DamageType is not null) c.Add($"DamageType={k.DamageType}");
            return c;
        });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Component, string Style, string Stance, string Element,
        string? Level, string? Stat, string? DamageType), HashSet<string>> ContextCache = new();

    public static CombatantStats Compute(GameData data, CombatantSetup s)
    {
        var stance = data.Get("AttackStance", s.StanceId) ?? throw new ArgumentException($"Unknown stance {s.StanceId}");
        string style = ActionCtx.Str(stance.Json, "CombatStyle") ?? "MelvorBase:Melee";
        var styleObj = data.Get("CombatStyle", style)!;
        var mods = s.Mods;
        var breakdown = new List<StatBreakdown>();
        HashSet<string> Base(string? level = null, string? stat = null, string? dt = null) => Context(s.Component, style, s.StanceId, s.ElementId, level, stat, dt);
        ModifierTotal Q(string name, HashSet<string> ctx) => mods.Query(CharacterStats, name, ctx);

        // Levels: base + FlatCombatLevel.
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var lvl in data.OfType("CombatLevel"))
            levels[lvl.Id] = s.Levels.GetValueOrDefault(lvl.Id, 1) + (int)Q("FlatCombatLevel", Base(level: lvl.Id)).Total;

        // Combat stats: round((base + flat) × (1 + %)) unless a percent stat; ≥ 0 unless negatives allowed.
        var stats = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var cs in data.OfType("CombatStat"))
        {
            double b = s.BaseStats.GetValueOrDefault(cs.Id);
            var ctx = Base(stat: cs.Id);
            double v = (b + Q("FlatCombatStatValue", ctx).Total) * (1 + Q("PercentCombatStatValue", ctx).Total);
            if (!Flag(cs.Json, "IsPercent")) v = Math.Round(v);
            if (!Flag(cs.Json, "AllowNegative")) v = Math.Max(0, v);
            stats[cs.Id] = v;
        }
        double L(JsonElement ratios) => ratios.ValueKind == JsonValueKind.Array
            ? ratios.EnumerateArray().Sum(r => levels.GetValueOrDefault(ActionCtx.Str(r, "Level") ?? "") * ActionCtx.Num(r, "Ratio")) : 0;
        string StyleStat(string key) => ActionCtx.Str(styleObj.Json, key) ?? "";

        var all = Base();
        int darkness = (int)(s.AreaDarkness * (1 + Q("PercentDarkness", all).Total) + Q("FlatDarkness", all).Total - Q("FlatLight", all).Total);
        double darkFactor = 1 - 0.05 * Math.Clamp(darkness, 0, MaxDarkness);

        // Accuracy with this stance.
        double accLevel = L(styleObj.Json.TryGetProperty("AccuracyRatingLevels", out var al) ? al : default);
        string accStat = ActionCtx.Str(stance.Json, "AccuracyStat") ?? "";
        int baseAcc = (int)Math.Floor((accLevel + 9) * (stats.GetValueOrDefault(accStat) + 64));
        var pctAcc = Q("PercentAccuracyRating", all);
        int accuracy = Math.Max((int)(Math.Floor(baseAcc * (1 + pctAcc.Total)) * darkFactor), 1);
        breakdown.Add(new StatBreakdown("Accuracy rating", accuracy,
            $"⌊({accLevel:0.#} level + 9) × ({stats.GetValueOrDefault(accStat):0} {Short(data, accStat)} + 64)⌋ = {baseAcc}, × (1 + %){(darkness > 0 ? $", darkness −{5 * Math.Clamp(darkness, 0, MaxDarkness)} %" : "")}",
            [ModifierPart.From("PercentAccuracyRating", pctAcc)]));

        // Evasion against every attacker stance: that stance's evasion stat and its style's evasion levels.
        var evasion = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var st in data.OfType("AttackStance"))
        {
            var stStyle = data.Get("CombatStyle", ActionCtx.Str(st.Json, "CombatStyle") ?? "");
            double evLevel = L(stStyle is not null && stStyle.Json.TryGetProperty("EvasionLevels", out var el) ? el : default);
            string evStat = ActionCtx.Str(st.Json, "EvasionStat") ?? "";
            int baseEv = (int)Math.Floor((evLevel + 9) * (stats.GetValueOrDefault(evStat) + 64));
            var ectx = Context(s.Component, ActionCtx.Str(st.Json, "CombatStyle") ?? style, st.Id, s.ElementId);
            evasion[st.Id] = Math.Max((int)(Math.Floor(baseEv * (1 + Q("PercentEvasionRating", ectx).Total) + Q("FlatEvasionRating", ectx).Total) * darkFactor), 1);
        }

        // Max/min hit (style formula), interval, HP, ward, armour, lifesteal, crits.
        int baseMax = BaseMaxHit(styleObj, stats, levels);
        var flatMax = Q("FlatMaxHit", all); var pctMax = Q("PercentMaxHit", all); var tri = Q("MaxHitCombatTriangle", all);
        int maxHit = Math.Max((int)Math.Floor((baseMax * (1 + pctMax.Total) + flatMax.Total) * (1 + tri.Total)), 1);
        breakdown.Add(new StatBreakdown("Max hit", maxHit, $"⌊({baseMax} × (1 + %) + flat) × (1 + combat triangle)⌋",
            [ModifierPart.From("PercentMaxHit", pctMax), ModifierPart.From("FlatMaxHit", flatMax), ModifierPart.From("MaxHitCombatTriangle", tri)]));
        var flatMin = Q("FlatMinHit", all); var minOfMax = Q("MinHitBasedOnMaxHit", all);
        int minHit = Math.Clamp((int)Math.Floor(1 + flatMin.Total + maxHit * minOfMax.Total), 1, maxHit);
        breakdown.Add(new StatBreakdown("Min hit", minHit, "clamp(⌊1 + flat + max hit × %⌋, 1, max hit)",
            [ModifierPart.From("FlatMinHit", flatMin), ModifierPart.From("MinHitBasedOnMaxHit", minOfMax)]));
        int baseInterval = (int)stats.GetValueOrDefault(StyleStat("AttackIntervalStat"));
        var flatI = Q("FlatAttackInterval", all); var pctI = Q("PercentAttackInterval", all);
        double interval = Math.Max(Math.Floor(baseInterval * (1 + pctI.Total) + flatI.Total), 250);
        breakdown.Add(new StatBreakdown("Attack interval", interval, $"max(⌊{baseInterval} × (1 + %) + flat⌋, 250) ms",
            [ModifierPart.From("PercentAttackInterval", pctI), ModifierPart.From("FlatAttackInterval", flatI)]));
        string hpLevel = StyleStat("MaxHitpointsLevel");
        var flatHp = Q("FlatMaxHitpoints", all); var pctHp = Q("PercentMaxHitpoints", all);
        int maxHp = Math.Max((int)Math.Floor(levels.GetValueOrDefault(hpLevel, 10) * 10 * (1 + pctHp.Total) + flatHp.Total), 1);
        breakdown.Add(new StatBreakdown("Max hitpoints", maxHp, $"{levels.GetValueOrDefault(hpLevel, 10)} × 10 × (1 + %) + flat",
            [ModifierPart.From("PercentMaxHitpoints", pctHp), ModifierPart.From("FlatMaxHitpoints", flatHp)]));
        string wardStat = StyleStat("MaxWardStat"), armourStat = StyleStat("ArmourStat");
        int maxWard = (int)stats.GetValueOrDefault(wardStat), armour = Math.Max((int)stats.GetValueOrDefault(armourStat), 0);
        int baseArmour = Math.Max((int)s.BaseStats.GetValueOrDefault(armourStat), 0), baseWard = Math.Max((int)s.BaseStats.GetValueOrDefault(wardStat), 0);
        double lifesteal = Q("DisableLifesteal", all).Total > 0 ? 0 : stats.GetValueOrDefault(StyleStat("LifestealStat"));
        var critC = Q("FlatCriticalHitChance", all); var critM = Q("FlatCriticalHitMultiplier", all);
        double crit = Math.Clamp(critC.Total, 0, 1), critMult = Math.Max(1.5 + critM.Total, 1);
        breakdown.Add(new StatBreakdown("Critical hit", crit, $"{crit:P0} chance, × {critMult:0.##} damage",
            [ModifierPart.From("FlatCriticalHitChance", critC), ModifierPart.From("FlatCriticalHitMultiplier", critM)]));
        var dealt = Q("PercentDamageDealt", all); var taken = Q("PercentDamageTaken", all); var negation = Q("AttackDamageNegationChance", all);
        breakdown.Add(new StatBreakdown("Damage dealt / taken", dealt.Total, $"dealt {Pct(dealt.Total)}, taken {Pct(taken.Total)}, negate a hit {negation.Total:P0}",
            [ModifierPart.From("PercentDamageDealt", dealt), ModifierPart.From("PercentDamageTaken", taken), ModifierPart.From("AttackDamageNegationChance", negation)]));

        // Power / protection ratings per damage type: max(⌊(base + flat) × (1 + %)⌋, 1).
        var power = new Dictionary<string, int>(StringComparer.Ordinal);
        var protection = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var dt in data.OfType("DamageType"))
        {
            var dctx = Base(dt: dt.Id);
            power[dt.Id] = Math.Max((int)((s.PowerRatings.GetValueOrDefault(dt.Id) + Q("FlatPowerRating", dctx).Total) * (1 + Q("PercentPowerRating", dctx).Total)), 1);
            protection[dt.Id] = Math.Max((int)((s.ProtectionRatings.GetValueOrDefault(dt.Id) + Q("FlatProtectionRating", dctx).Total) * (1 + Q("PercentProtectionRating", dctx).Total)), 1);
        }

        return new CombatantStats(s, style, levels, stats, accuracy, evasion, maxHit, minHit, interval, maxHp, Math.Max(maxWard, 0), armour,
            baseArmour, baseWard, lifesteal, crit, critMult, darkness, dealt.Total, taken.Total, Math.Clamp(negation.Total, 0, 1), power, protection, breakdown,
            levels.GetValueOrDefault(hpLevel, 10) * 10);
    }

    private static string Pct(double v) => $"{(v >= 0 ? "+" : "")}{v * 100:0.#} %";
    private static bool Flag(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    private static string Short(GameData data, string stat) => data.Get("CombatStat", stat)?.DisplayName ?? stat;

    /// <summary>The style's MaxHitFormula: StrengthBonus (melee/ranged) or DamageBonus (magic).</summary>
    private static int BaseMaxHit(GameObject style, IReadOnlyDictionary<string, double> stats, IReadOnlyDictionary<string, int> levels)
    {
        if (!style.Json.TryGetProperty("MaxHitFormula", out var f)) return 1;
        var d = f.TryGetProperty("Data", out var dd) ? dd : default;
        double l = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Levels", out var ls)
            ? ls.EnumerateArray().Sum(r => levels.GetValueOrDefault(ActionCtx.Str(r, "Level") ?? "") * ActionCtx.Num(r, "Ratio")) : 0;
        switch (ActionCtx.Str(f, "Type"))
        {
            case "MelvorBase:StrengthBonus":
                double str = stats.GetValueOrDefault(ActionCtx.Str(d, "StrengthBonusStat") ?? "");
                return (int)Math.Floor(22 + l + (l + 17) * str / 64);
            case "MelvorBase:DamageBonus":
                double spell = stats.GetValueOrDefault(ActionCtx.Str(d, "MaxHitStat") ?? "");
                double bonus = stats.GetValueOrDefault(ActionCtx.Str(d, "DamageBonusStat") ?? "");
                return (int)Math.Floor(spell * (1 + bonus) * (1 + (l + 1) / 200));
            default:
                return 1;
        }
    }

    /// <summary>TargetCharacterStats context: the defender with the attacker's style, stance and element.</summary>
    private static HashSet<string> DefenderContext(CombatantStats attacker, CombatantStats defender) =>
        Context(defender.Setup.Component, attacker.StyleId, attacker.Setup.StanceId, attacker.Setup.ElementId);

    /// <summary>A ≥ E ? 1 − E/(2A) : A/(2E), + flat hit chance (attacker context), clamped.</summary>
    public static double HitChance(CombatantStats attacker, CombatantStats defender, ModifierSet mods)
    {
        int a = attacker.AccuracyRating, e = defender.EvasionRatings.GetValueOrDefault(attacker.Setup.StanceId, 1);
        double h = a >= e ? 1 - e / 2.0 / a : a / 2.0 / e;
        var actx = Context(attacker.Setup.Component, attacker.StyleId, attacker.Setup.StanceId, attacker.Setup.ElementId);
        return Math.Clamp(h + mods.Query(TargetStats, "FlatHitChance", actx).Total, 0, 1);
    }

    /// <summary>clamp(clamp((P/(power + P) + flat) × (1 + %), 0, 0.7) × (1 + triangle), 0, 1).</summary>
    public static double Resistance(CombatantStats attacker, CombatantStats defender, ModifierSet mods, string damageType)
    {
        var ctx = DefenderContext(attacker, defender);
        int p = attacker.Power.GetValueOrDefault(damageType, 1), d = defender.Protection.GetValueOrDefault(damageType, 1);
        double r = Math.Clamp(((double)d / (p + d) + mods.Query(TargetStats, "FlatResistance", ctx).Total)
            * (1 + mods.Query(TargetStats, "PercentResistance", ctx).Total), 0, 0.7);
        return Math.Clamp(r * (1 + mods.Query(TargetStats, "ResistanceCombatTriangle", ctx).Total), 0, 1);
    }

    /// <summary>TargetCharacterStats.PercentDamageTakenFrom (any damage from this attacker).</summary>
    public static double TakenFrom(CombatantStats attacker, CombatantStats defender, ModifierSet mods) =>
        mods.Query(TargetStats, "PercentDamageTakenFrom", DefenderContext(attacker, defender)).Total;

    /// <summary>TargetCharacterStats.PercentDamageTakenFromAttacks (attacks only, not effects).</summary>
    public static double TakenFromAttacks(CombatantStats attacker, CombatantStats defender, ModifierSet mods) =>
        mods.Query(TargetStats, "PercentDamageTakenFromAttacks", DefenderContext(attacker, defender)).Total;

    /// <summary>A Character stat of this combatant not kept in <see cref="CombatantStats"/> (reflect, double ward damage…).</summary>
    public static double Stat(CombatantStats c, ModifierSet mods, string name) =>
        mods.Query(CharacterStats, name, Context(c.Setup.Component, c.StyleId, c.Setup.StanceId, c.Setup.ElementId)).Total;

    /// <summary>A CombatEffectStats value for an effect on (or from) this combatant: AvoidanceChance, PercentDamageTaken, EffectLifesteal.</summary>
    public static double EffectStat(CombatantStats c, ModifierSet mods, string name, string effectId) =>
        mods.Query("MelvorBase:CombatEffect", name, new HashSet<string> { Ctx(c.Setup.Component), $"Effect={effectId}" }).Total;

    /// <summary>Damage multiplier before armour: (1 + dealt) × (1 + taken + taken-from + taken-from-attacks) × (1 − resistance).</summary>
    public static double DamageFactor(CombatantStats attacker, CombatantStats defender, ModifierSet mods, string damageType)
    {
        var ctx = DefenderContext(attacker, defender);
        double taken = defender.PercentDamageTaken + mods.Query(TargetStats, "PercentDamageTakenFrom", ctx).Total
            + mods.Query(TargetStats, "PercentDamageTakenFromAttacks", ctx).Total;
        return (1 + attacker.PercentDamageDealt) * (1 + taken) * (1 - Resistance(attacker, defender, mods, damageType));
    }

    /// <summary>The defender is immune to this attacker (ImmunityFrom).</summary>
    public static bool Immune(CombatantStats attacker, CombatantStats defender, ModifierSet mods) =>
        mods.Query(TargetStats, "ImmunityFrom", DefenderContext(attacker, defender)).Total > 0;

    /// <summary>
    /// Expected landed hits to kill (CombatEngine.PerformAttack / ModifyAttackDamage), in phases: the target's ward (each
    /// landed hit deals × (1 − ward/maxWard) and strips 1, from full: ≈ (W+1)/2 hits lost), then armour (subtracted until a
    /// hit's damage after armour reaches the armour, which breaks it for the rest of the target's life: a geometric wait
    /// at the per-hit chance), then the rest without armour. Hits roll uniformly in [min, max] with crits and negation (a
    /// negated hit counts as a landed hit dealing 0). No overkill term. <paramref name="meanOn"/>: mean damage per landed
    /// hit with armour on (as <see cref="HitDamage"/>). Ranks loadouts like the exact two-state DP over the target's HP
    /// (Spearman ≥ 0.997 over 10 reference fights), a few % low in absolute terms.
    /// </summary>
    public static double LandedHitsToKill(int min, int max, double critChance, double critMult, double negation, double factor,
        int armour, int maxWard, int hp, out double meanOn)
    {
        double on = 0, off = 0, breaks = 0;
        int n = Math.Max(1, max - min + 1);
        for (int x = min; x <= Math.Max(min, max); x++)
            foreach (var (roll, p) in new[] { (x, 1 - critChance), ((int)(x * critMult), critChance) })
            {
                if (p <= 0) continue;
                double w = p * (1 - negation) / n;
                int dOn = (int)Math.Max(roll * factor - armour, 1);
                on += w * dOn;
                off += w * (int)Math.Max(roll * factor, 1);
                if (armour > 0 && dOn >= armour) breaks += w;
            }
        meanOn = on;
        if (off <= 0 || hp <= 0) return hp <= 0 ? 0 : double.PositiveInfinity;
        double hits = 0, left = hp;
        // Ward: W landed hits from full ward down (armour stays on: hits under ward rarely reach it).
        for (int ward = Math.Max(0, maxWard); ward > 0 && left > 0; ward--)
        {
            double d = Math.Max(off * (1.0 - (double)ward / maxWard) - armour, 1);
            if (left <= d) { hits += left / d; left = 0; }
            else { left -= d; hits++; }
        }
        // Armour: until a hit breaks it (expected 1/chance hits, the last one dealing about the unarmoured damage).
        if (left > 0 && armour > 0)
        {
            double wait = breaks > 0 ? 1 / breaks : double.PositiveInfinity;
            double before = (wait - 1) * on;
            if (breaks <= 0 || before + off >= left) { hits += left / Math.Max(on, 1e-9); left = 0; }
            else { hits += wait; left -= before + off; }
        }
        if (left > 0) hits += left / off;
        return hits;
    }

    /// <summary>
    /// Damage dealt by one landed hit rolling uniformly in [min, max]: crits, negation, the damage factor and
    /// armour (max(1, ⌊x × factor − armour⌋)). Armour is subtracted until a hit ≥ armour breaks it; here
    /// it is either always on (unbroken) or off.
    /// </summary>
    public static (double Mean, IReadOnlyList<(int Damage, double P)> Distribution) HitDamage(int min, int max, double critChance, double critMult,
        double negation, double factor, int armour)
    {
        var dist = new Dictionary<int, double>();
        int n = Math.Max(1, max - min + 1);
        for (int x = min; x <= Math.Max(min, max); x++)
        {
            foreach (var (roll, p) in new[] { (x, 1 - critChance), ((int)(x * critMult), critChance) })
            {
                if (p <= 0) continue;
                int d = (int)Math.Max(roll * factor - armour, 1);
                dist[d] = dist.GetValueOrDefault(d) + p * (1 - negation) / n;
            }
        }
        double mean = dist.Sum(kv => kv.Key * kv.Value);
        return (mean, dist.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)).ToList());
    }
}
