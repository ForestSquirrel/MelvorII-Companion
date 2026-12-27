// SPDX-License-Identifier: MIT
using System.Runtime.CompilerServices;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>The nine combat effect behaviours (Components.CombatEffects, 0.11.6).</summary>
public enum EffectKind { DamageOverTime, Stun, TurnCounting, Stacking, EndOfTurnDamage, EndOfTurnHealing, RandomMagnitude, AttackCharging, AttackCounting }

/// <summary>
/// A damage (or healing) formula (DamageFormula subclasses): NormalDamage rolls ⌊min × p⌋..⌊max × p⌋ of
/// the character's hit; MaxHit, MaxHitpoints, CurrentHitpoints and DamageDealt (the last attack's damage)
/// take ⌊value × p⌋; Fixed and FixedRange are flat. <see cref="OfOther"/>: computed from the defender
/// (attacks: "Defender") or the effect's target (effects: "Target") instead of the attacker/source.
/// </summary>
public sealed record DamageFormula(bool OfOther, string Type, double Percent, int Min, int Max)
{
    public static DamageFormula Parse(JsonElement d)
    {
        string who = ActionCtx.Str(d, "Character") ?? "";
        var f = d.TryGetProperty("Formula", out var ff) ? ff : d;
        var data = f.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        string type = (ActionCtx.Str(f, "Type") ?? "MelvorBase:NormalDamage").Replace("MelvorBase:", "");
        double pct = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("Percent", out var p) ? p.GetDouble() : 1;
        int min = data.ValueKind == JsonValueKind.Object ? (int)(ActionCtx.Num(data, "Minimum") + ActionCtx.Num(data, "Damage")) : 0;
        int max = data.ValueKind == JsonValueKind.Object ? (int)(ActionCtx.Num(data, "Maximum") + ActionCtx.Num(data, "Damage")) : 0;
        return new DamageFormula(who is "Defender" or "Target", type, pct, min, Math.Max(min, max));
    }

    /// <summary>Short text: "4 % of max hit", "20 % of damage dealt".</summary>
    public string Text => Type switch
    {
        "NormalDamage" => $"{Percent:0.##%} of a normal hit",
        "MaxHit" => $"{Percent:0.##%} of max hit",
        "MaxHitpoints" => $"{Percent:0.##%} of max HP",
        "CurrentHitpoints" => $"{Percent:0.##%} of current HP",
        "DamageDealt" => $"{Percent:0.##%} of the hit's damage",
        "Fixed" => $"{Min}",
        "FixedRange" => $"{Min}–{Max}",
        _ => Type,
    } + (OfOther ? " (of the target)" : "");
}

/// <summary>A combat effect's data (the typed effect collections: DamageOverTimeEffect, StunEffect, …).</summary>
public sealed class EffectDef
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Icon { get; init; }
    public bool IsPositive { get; init; }
    public EffectKind Kind { get; init; }
    public int ProcInterval { get; init; } = 1000;
    public int ProcCount { get; init; } = 1;
    public int MaxStacks { get; init; } = 1;
    public int DefaultStacksToAdd { get; init; } = 1;
    public int DefaultTurns { get; init; } = 1;
    public int DefaultMinStacks { get; init; } = 1;
    public int DefaultMaxStacks { get; init; } = 1;
    public int StacksRequired { get; init; } = 1;
    public int DefaultAttacks { get; init; } = 1;
    public bool ShouldInterruptTurn { get; init; }
    public bool RemoveOnMiss { get; init; }
    /// <summary>Damage per proc (DoT), per turn (end-of-turn damage) or healing per turn.</summary>
    public DamageFormula? Damage { get; init; }
    /// <summary>The modifier template (applies to the affected character; × stacks where stacking).</summary>
    public JsonElement? Modifiers { get; init; }
    public JsonElement? RemovalEffectJson { get; init; }
    public ConfiguredEffect? RemovalEffect { get; internal set; }
}

/// <summary>An effect with its configuration (ConfiguredCombatEffect: turns, stacks to add, attacks…).</summary>
public sealed record ConfiguredEffect(EffectDef Def, int? Turns, int? StacksToAdd, int? Attacks, int? MinStacks, int? MaxStacks)
{
    public int TurnsOrDefault => Turns ?? Def.DefaultTurns;
    public int StacksOrDefault => StacksToAdd ?? Def.DefaultStacksToAdd;
}

/// <summary>When a combat effect bonus fires (CombatEffectTrigger).</summary>
public enum TriggerKind { OnAttack, WhenAttacked, AtStartOfFight, OnDeath, FoodEaten, Unknown }

/// <summary>
/// A trigger with the AttackedTrigger / DefendedTrigger filters: hit or miss, and this being the first
/// attack / hit / miss of the attacker's turn (OnFirstHit, OnFirstAttackHit, WhenFirstHit…).
/// </summary>
public sealed record EffectTrigger(TriggerKind Kind, bool? WasHit, int? Attacks, int? Hits, int? Misses, bool? AutoEat, string Text)
{
    public bool Matches(bool hit, int attacks, int hits) =>
        (WasHit is null || WasHit == hit) && (Attacks is null || Attacks == attacks) && (Hits is null || Hits == hits)
        && (Misses is null || Misses == attacks - hits);

    public static EffectTrigger Parse(JsonElement t)
    {
        string type = (ActionCtx.Str(t, "Type") ?? "").Replace("MelvorBase:", "");
        var d = t.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        string sub = d.ValueKind == JsonValueKind.Object ? ActionCtx.Str(d, "Type") ?? "" : "";
        return type switch
        {
            "OnAttack" => sub switch
            {
                "OnFirstAttack" => new(TriggerKind.OnAttack, null, 1, null, null, null, "on the first attack of a turn"),
                "OnHit" => new(TriggerKind.OnAttack, true, null, null, null, null, "on hit"),
                "OnFirstHit" => new(TriggerKind.OnAttack, true, null, 1, null, null, "on the first hit of a turn"),
                "OnMiss" => new(TriggerKind.OnAttack, false, null, null, null, null, "on miss"),
                "OnFirstMiss" => new(TriggerKind.OnAttack, false, null, null, 1, null, "on the first miss of a turn"),
                "OnFirstAttackHit" => new(TriggerKind.OnAttack, true, 1, 1, null, null, "if a turn's first attack hits"),
                "OnFirstAttackMiss" => new(TriggerKind.OnAttack, false, 1, null, 1, null, "if a turn's first attack misses"),
                _ => new(TriggerKind.OnAttack, null, null, null, null, null, "on attack"),
            },
            "WhenAttacked" => sub switch
            {
                "WhenFirstAttacked" => new(TriggerKind.WhenAttacked, null, 1, null, null, null, "when first attacked in a turn"),
                "WhenHit" => new(TriggerKind.WhenAttacked, true, null, null, null, null, "when hit"),
                "WhenFirstHit" => new(TriggerKind.WhenAttacked, true, null, 1, null, null, "when first hit in a turn"),
                "WhenAttackEvaded" => new(TriggerKind.WhenAttacked, false, null, null, null, null, "when evading an attack"),
                "WhenFirstAttackEvaded" => new(TriggerKind.WhenAttacked, false, null, null, 1, null, "when first evading in a turn"),
                _ => new(TriggerKind.WhenAttacked, null, null, null, null, null, "when attacked"),
            },
            "AtStartOfFight" => new(TriggerKind.AtStartOfFight, null, null, null, null, null, "at the start of a fight"),
            "OnDeath" => new(TriggerKind.OnDeath, null, null, null, null, null, "on death"),
            "FoodEaten" => new(TriggerKind.FoodEaten, null, null, null, null,
                d.ValueKind == JsonValueKind.Object && d.TryGetProperty("IsAutoEat", out var ae) && ae.ValueKind is JsonValueKind.True or JsonValueKind.False ? ae.GetBoolean() : null,
                "on eating food"),
            _ => new(TriggerKind.Unknown, null, null, null, null, null, type),
        };
    }
}

/// <summary>One hit group of an attack: Count hits, each the sum of its damage formulas, Interval ms apart.</summary>
public sealed record AttackHitDef(int Count, IReadOnlyList<DamageFormula> Damage, int Interval);

/// <summary>An attack's pre-hit or on-hit effect (AttackEffectChance).</summary>
public sealed record AttackEffectDef(ConfiguredEffect Effect, double Chance, bool ToTarget);

/// <summary>An attack (Attack objects; the Normal attack is one hit of NormalDamage 100 %).</summary>
public sealed class AttackDef
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? DamageType { get; init; }
    public required IReadOnlyList<AttackHitDef> Hits { get; init; }
    public bool IsAvoidable { get; init; } = true;
    public required IReadOnlyList<AttackEffectDef> PreHit { get; init; }
    public required IReadOnlyList<AttackEffectDef> OnHit { get; init; }
    public int TotalHits => Hits.Sum(h => h.Count);
    public bool HasEffects => PreHit.Count > 0 || OnHit.Count > 0;
}

/// <summary>
/// A combat effect bonus table for one character (CombatEffectModifierTable): bonuses with the same
/// effect, trigger and target share it and their chances add up.
/// </summary>
public sealed record EffectApplier(string Key, bool OnPlayer, ConfiguredEffect Effect, EffectTrigger Trigger, bool ToTarget, double Chance,
    IReadOnlyList<ModifierSource> Sources);

/// <summary>Parsed combat effects and attacks of one game data set (cached per <see cref="GameData"/>).</summary>
public sealed class CombatDefs
{
    private static readonly ConditionalWeakTable<GameData, CombatDefs> Cache = new();
    public static CombatDefs Of(GameData data) => Cache.GetValue(data, d => new CombatDefs(d));

    private static readonly (string Configured, string DataType, EffectKind Kind)[] Types =
    [
        ("DamageOverTime", "DamageOverTimeEffect", EffectKind.DamageOverTime),
        ("Stun", "StunEffect", EffectKind.Stun),
        ("TurnCounting", "TurnCountingEffect", EffectKind.TurnCounting),
        ("Stacking", "StackingEffect", EffectKind.Stacking),
        ("EndOfTurnDamage", "EndOfTurnDamageEffect", EffectKind.EndOfTurnDamage),
        ("EndOfTurnHealing", "EndOfTurnHealingEffect", EffectKind.EndOfTurnHealing),
        ("RandomMagnitude", "RandomMagnitudeEffect", EffectKind.RandomMagnitude),
        ("AttackCharging", "AttackChargingEffect", EffectKind.AttackCharging),
        ("AttackCounting", "AttackCountingEffect", EffectKind.AttackCounting),
    ];

    private readonly GameData _data;
    private readonly Dictionary<string, EffectDef> _effects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AttackDef?> _attacks = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    private CombatDefs(GameData data)
    {
        _data = data;
        foreach (var (_, type, kind) in Types)
            foreach (var o in data.OfType(type))
            {
                var j = o.Json;
                int I(string k, int dflt) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : dflt;
                bool B(string k) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
                JsonElement? damage = j.TryGetProperty("DamagePerProc", out var dp) ? dp : j.TryGetProperty("DamagePerTurn", out var dt) ? dt
                    : j.TryGetProperty("HealingPerTurn", out var hp) ? hp : null;
                _effects[o.Id] = new EffectDef
                {
                    Id = o.Id, Name = o.DisplayName ?? o.Id, Icon = o.Icon, IsPositive = B("IsPositive"), Kind = kind,
                    ProcInterval = I("ProcInterval", 1000), ProcCount = I("ProcCount", 1), MaxStacks = I("MaxStacks", 1),
                    DefaultStacksToAdd = I("DefaultStacksToAdd", 1), DefaultTurns = I("DefaultTurns", 1),
                    DefaultMinStacks = I("DefaultMinStacks", 1), DefaultMaxStacks = I("DefaultMaxStacks", 1),
                    StacksRequired = I("StacksRequired", 1), DefaultAttacks = I("DefaultAttacks", 1),
                    ShouldInterruptTurn = B("ShouldInterruptTurn"), RemoveOnMiss = B("RemoveOnMiss"),
                    Damage = damage is { } dj && dj.ValueKind == JsonValueKind.Object ? DamageFormula.Parse(dj) : null,
                    Modifiers = j.TryGetProperty("Modifiers", out var m) && m.ValueKind == JsonValueKind.Array && m.GetArrayLength() > 0 ? m : null,
                    RemovalEffectJson = j.TryGetProperty("RemovalEffect", out var re) && re.ValueKind == JsonValueKind.Object ? re : null,
                };
            }
        foreach (var e in _effects.Values)
            if (e.RemovalEffectJson is { } r) e.RemovalEffect = Configured(r);
    }

    public EffectDef? Effect(string id) => _effects.GetValueOrDefault(id);

    /// <summary>A ConfiguredCombatEffect { Type, Data { Effect, Configuration } }.</summary>
    public ConfiguredEffect? Configured(JsonElement j)
    {
        if (j.ValueKind != JsonValueKind.Object) return null;
        var d = j.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        if (d.ValueKind != JsonValueKind.Object || ActionCtx.Str(d, "Effect") is not { } id || Effect(id) is not { } def) return null;
        var c = d.TryGetProperty("Configuration", out var cc) && cc.ValueKind == JsonValueKind.Object ? cc : default;
        int? N(string k) => c.ValueKind == JsonValueKind.Object && c.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
        return new ConfiguredEffect(def, N("Turns"), N("StacksToAdd"), N("Attacks"), N("MinStacks"), N("MaxStacks"));
    }

    public AttackDef? Attack(string id)
    {
        lock (_lock)
        {
            if (_attacks.TryGetValue(id, out var a)) return a;
            a = _data.Get("Attack", id) is { } o ? ParseAttack(o) : null;
            _attacks[id] = a;
            return a;
        }
    }

    private AttackDef ParseAttack(GameObject o)
    {
        var j = o.Json;
        var hits = new List<AttackHitDef>();
        if (j.TryGetProperty("Hits", out var hs) && hs.ValueKind == JsonValueKind.Array)
            foreach (var h in hs.EnumerateArray())
                hits.Add(new AttackHitDef(Math.Max(1, (int)ActionCtx.Num(h, "Count")),
                    h.TryGetProperty("Damage", out var ds) && ds.ValueKind == JsonValueKind.Array ? ds.EnumerateArray().Select(DamageFormula.Parse).ToList() : [],
                    Math.Max((int)ActionCtx.Num(h, "Interval"), 17)));
        if (hits.Count == 0) hits.Add(new AttackHitDef(1, [new DamageFormula(false, "NormalDamage", 1, 0, 0)], 17));
        List<AttackEffectDef> Effects(string key) => j.TryGetProperty(key, out var es) && es.ValueKind == JsonValueKind.Array
            ? es.EnumerateArray().Select(e => (C: e.TryGetProperty("Effect", out var ef) ? Configured(ef) : null, E: e))
                .Where(x => x.C is not null)
                .Select(x => new AttackEffectDef(x.C!, ActionCtx.Num(x.E, "Chance"), ActionCtx.Str(x.E, "AppliesTo") != "Self")).ToList()
            : [];
        return new AttackDef
        {
            Id = o.Id, Name = o.DisplayName ?? o.Id, DamageType = ActionCtx.Str(j, "DamageType"), Hits = hits,
            IsAvoidable = !(j.TryGetProperty("IsAvoidable", out var ia) && ia.ValueKind == JsonValueKind.False),
            PreHit = Effects("PreHitEffects"), OnHit = Effects("OnHitEffects"),
        };
    }

    /// <summary>
    /// The combat effect bonus tables of the player and the enemy from a fight's modifiers (entries for
    /// "Combat/Player" or "Combat/Enemy"; conditional ones are left out and listed in <paramref name="skipped"/>).
    /// </summary>
    public IReadOnlyList<EffectApplier> Appliers(ModifierSet mods, List<string>? skipped = null)
    {
        var tables = new Dictionary<string, (bool OnPlayer, ConfiguredEffect Effect, EffectTrigger Trigger, bool ToTarget, double Chance, List<ModifierSource> Sources)>(StringComparer.Ordinal);
        string player = ModifierSet.ComponentKey(CombatFight.Entity, "Player"), enemy = ModifierSet.ComponentKey(CombatFight.Entity, "Enemy");
        foreach (var e in mods.CombatEffects)
        {
            if (e.Character != player && e.Character != enemy) continue;
            var m = e.Modifier;
            var eff = m.TryGetProperty("Effect", out var ej) ? Configured(ej) : null;
            if (eff is null) continue;
            if (e.Unevaluated is not null) { skipped?.Add($"{e.Source.Name}: {eff.Def.Name} ({e.Unevaluated})"); continue; }
            var trig = m.TryGetProperty("Trigger", out var tj) ? EffectTrigger.Parse(tj) : new EffectTrigger(TriggerKind.Unknown, null, null, null, null, null, "?");
            if (tables.TryGetValue(e.Key, out var t))
            {
                t.Sources.Add(e.Source);
                tables[e.Key] = t with { Chance = t.Chance + e.Chance };
            }
            else tables[e.Key] = (e.Character == player, eff, trig, ActionCtx.Str(m, "AppliesTo") != "Self", e.Chance, [e.Source]);
        }
        return tables.Select(kv => new EffectApplier(kv.Key, kv.Value.OnPlayer, kv.Value.Effect, kv.Value.Trigger, kv.Value.ToTarget, kv.Value.Chance, kv.Value.Sources)).ToList();
    }

    /// <summary>"Bleed: 20 % of the hit's damage every 1 s, 10 times"-style summary of an effect.</summary>
    public static string Describe(ConfiguredEffect c)
    {
        var d = c.Def;
        string Turns(int n) => n == 1 ? "1 turn" : $"{n} turns";
        string mods = d.Modifiers is { } m ? ModifierSummary(m) : "";
        string body = d.Kind switch
        {
            EffectKind.DamageOverTime => $"{d.Damage?.Text} every {d.ProcInterval / 1000.0:0.##} s, {d.ProcCount}×"
                + (d.MaxStacks > 1 ? $", stacks to {d.MaxStacks}" : ""),
            EffectKind.Stun => $"skips {Turns(c.TurnsOrDefault)}",
            EffectKind.TurnCounting => $"for {Turns(c.TurnsOrDefault)}",
            EffectKind.Stacking => $"+{c.StacksOrDefault} stack (max {d.MaxStacks}) until the fight ends",
            EffectKind.EndOfTurnDamage => $"{d.Damage?.Text} damage at the end of every turn",
            EffectKind.EndOfTurnHealing => $"heals {d.Damage?.Text} at the end of every turn",
            EffectKind.RandomMagnitude => $"{c.MinStacks ?? d.DefaultMinStacks}–{c.MaxStacks ?? d.DefaultMaxStacks} stacks for {Turns(c.TurnsOrDefault)}",
            EffectKind.AttackCharging => $"after {d.StacksRequired} charges, for the next attack",
            EffectKind.AttackCounting => $"for the next {c.Attacks ?? d.DefaultAttacks} attack(s) against it",
            _ => "",
        };
        return $"{d.Name} ({body}{(mods.Length > 0 ? "; " + mods : "")})";
    }

    private static string ModifierSummary(JsonElement mods) => string.Join(", ", mods.EnumerateArray().Select(m =>
    {
        string name = m.TryGetProperty("Stat", out var s) ? ActionCtx.Str(s, "Name") ?? "?" : "?";
        double v = ActionCtx.Num(m, "Value");
        bool pct = name.StartsWith("Percent") || name.EndsWith("Chance") || name is "MinHitBasedOnMaxHit" or "EffectLifesteal" or "PercentAttackReflect";
        string label = System.Text.RegularExpressions.Regex.Replace(name.Replace("Percent", "").Replace("Flat", ""), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
        if (m.TryGetProperty("LocalContext", out var lc) && lc.ValueKind == JsonValueKind.Object && ActionCtx.Str(lc, "CombatStat") is { } cs)
            label = cs.Replace("MelvorBase:", "").ToLowerInvariant();
        return $"{(v >= 0 ? "+" : "")}{(pct ? $"{v * 100:0.#} %" : $"{v:0.##}")} {label}";
    }));
}
