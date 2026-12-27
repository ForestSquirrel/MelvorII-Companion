// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Melvor.Core.Data;

/// <summary>A combat effect mentioned in a line (Bleed, Stun…), with what it does.</summary>
public sealed record EffectRef(string Id, string Name, string? Icon, string Description, bool Positive);

/// <summary>A readable line plus the effects it names (the UI puts an icon + hover on each).</summary>
public sealed record EffectLine(string Text, IReadOnlyList<EffectRef> Refs)
{
    public override string ToString() => Text;
}

/// <summary>
/// Turns modifier/bonus blocks into readable lines, using the game's own description templates
/// (package GlobalModifierDescriptions / ComponentModifierDescriptions, SmartFormat-style) for stat
/// modifiers and fixed phrasing for combat effects ("On hit: 5% chance to inflict Bleed").
/// </summary>
public sealed partial class EffectText
{
    private readonly GameData _data;
    private readonly Dictionary<string, string> _global = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _component = new(StringComparer.Ordinal);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public EffectText(GameData data, IEnumerable<JsonElement> packageRoots)
    {
        _data = data;
        foreach (var root in packageRoots)
        {
            if (root.TryGetProperty("GlobalModifierDescriptions", out var g))
                foreach (var d in g.EnumerateArray())
                    if (d.TryGetProperty("StatGroup", out var sg) && d.TryGetProperty("TemplateString", out var t))
                        _global[sg.GetString()!] = t.GetString()!;
            if (root.TryGetProperty("ComponentModifierDescriptions", out var c))
                foreach (var d in c.EnumerateArray())
                {
                    var key = d.GetProperty("Key");
                    var stat = key.GetProperty("Stat");
                    var combo = key.TryGetProperty("LocalContextObjectCombination", out var cc) && cc.ValueKind == JsonValueKind.Array
                        ? cc.EnumerateArray().Select(x => x.GetString()!) : [];
                    _component[ComponentKey(stat.GetProperty("StatsType").GetString()!, stat.GetProperty("Name").GetString()!, combo)]
                        = d.GetProperty("TemplateString").GetString()!;
                }
        }
    }

    private static string ComponentKey(string statsType, string name, IEnumerable<string> contextFields) =>
        $"{statsType}|{name}|{string.Join(",", contextFields.Order(StringComparer.Ordinal))}";

    /// <summary>
    /// Lines for a bonuses block { Global[], Component[], CombatEffect[] }. <paramref name="sayWho"/>
    /// prefixes combat effects with who they affect ("You:" / "Enemies:"), for area effects.
    /// </summary>
    public IReadOnlyList<EffectLine> Bonuses(JsonElement bonuses, bool sayWho = false)
    {
        var lines = new List<EffectLine>();
        if (bonuses.ValueKind != JsonValueKind.Object) return lines;
        if (bonuses.TryGetProperty("Global", out var g) && g.ValueKind == JsonValueKind.Array)
            lines.AddRange(g.EnumerateArray().Select(m => new EffectLine(GlobalModifier(m), [])));
        if (bonuses.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Array)
            lines.AddRange(c.EnumerateArray().Select(m => new EffectLine(ComponentModifier(m), RefsOfModifier(m))));
        if (bonuses.TryGetProperty("CombatEffect", out var ce) && ce.ValueKind == JsonValueKind.Array)
            lines.AddRange(ce.EnumerateArray().Select(e =>
            {
                var line = CombatEffectLine(e);
                string? who = sayWho && e.TryGetProperty("Character", out var ch) && ch.ValueKind == JsonValueKind.Object
                    && ch.TryGetProperty("Component", out var comp) ? comp.GetString() : null;
                return who switch
                {
                    "Player" => line with { Text = "You: " + line.Text },
                    "Enemy" => line with { Text = "Enemies: " + line.Text },
                    _ => line,
                };
            }));
        return lines;
    }

    public string GlobalModifier(JsonElement m)
    {
        string group = m.GetProperty("StatGroup").GetString()!;
        double value = Num(m, "Value") ?? 0;
        return _global.TryGetValue(group, out var t) ? Render(t, value, m) : $"{Skills.Humanize(group)}: {value.ToString("0.##", Inv)}";
    }

    public string ComponentModifier(JsonElement m)
    {
        var stat = m.GetProperty("Stat");
        string statsType = stat.GetProperty("StatsType").GetString()!, name = stat.GetProperty("Name").GetString()!;
        var fields = m.TryGetProperty("LocalContext", out var lc) && lc.ValueKind == JsonValueKind.Object
            ? lc.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Name).ToList() : [];
        double value = Num(m, "Value") ?? 0;
        if (_component.TryGetValue(ComponentKey(statsType, name, fields), out var t))
            return Render(t, value, m);
        // Fallback: no template for this exact context combination.
        string where = fields.Contains("Component") ? " (" + ContextName(lc, "Component") + ")" : "";
        return $"{Skills.Humanize(name)}{where}: {(value > 0 ? "+" : "")}{value.ToString("0.##", Inv)}";
    }

    /// <summary>
    /// What a modifier changes, without its value, from the same template as its line: "Turn interval",
    /// "Enemy respawn interval", "Woodcutting interval". Flat and percent forms of a stat share a label.
    /// </summary>
    public string ModifierLabel(JsonElement m, bool global)
    {
        string? template = null;
        string fallback;
        if (global)
        {
            string group = m.TryGetProperty("StatGroup", out var sg) && sg.GetString() is { } g ? g : "?";
            _global.TryGetValue(group, out template);
            fallback = Skills.Humanize(group);
        }
        else
        {
            var stat = m.GetProperty("Stat");
            string statsType = stat.GetProperty("StatsType").GetString()!, name = stat.GetProperty("Name").GetString()!;
            var fields = m.TryGetProperty("LocalContext", out var lc) && lc.ValueKind == JsonValueKind.Object
                ? lc.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Name).ToList() : [];
            _component.TryGetValue(ComponentKey(statsType, name, fields), out template);
            fallback = Skills.Humanize(Regex.Replace(name, "^(Flat|Percent)", ""));
            if (fields.Contains("Component")) fallback = ContextName(lc, "Component") + " " + fallback;
        }
        if (template is null) return Tidy(fallback);
        string noValue = Placeholder().Replace(template, x => x.Groups[1].Value is "Value" or "0" ? "" : x.Value);
        return Tidy(Render(noValue, 0, m));
    }

    /// <summary>Collapse spaces, drop leading signs/symbols left by a removed value, capitalize.</summary>
    private static string Tidy(string s)
    {
        s = Regex.Replace(s, @"\[/?[a-zA-Z]+(=[^\]]*)?\]", ""); // BBCode ([b]Starfall[/b])
        s = Regex.Replace(s, @"\s+", " ").Trim();
        s = Regex.Replace(s, @"^[\s+\-−×%.,:]+", "");
        if (s.Count(c => c == '"') % 2 == 1) s = s.Replace("\"", ""); // the value ate an opening quote
        return Capitalize(s);
    }

    /// <summary>A modifier with an Effect context ("+100% Burn avoidance") references that effect.</summary>
    private IReadOnlyList<EffectRef> RefsOfModifier(JsonElement m) =>
        m.TryGetProperty("LocalContext", out var lc) && lc.ValueKind == JsonValueKind.Object
        && lc.TryGetProperty("Effect", out var ef) && ef.GetString() is { } id && Ref(id) is { } r ? [r] : [];

    /// <summary>Combat effect line with its effect reference.</summary>
    public EffectLine CombatEffectLine(JsonElement e)
    {
        var mod = e.TryGetProperty("Modifier", out var m) ? m : e;
        var refs = new List<EffectRef>();
        if (mod.TryGetProperty("Effect", out var ef) && ef.ValueKind == JsonValueKind.Object
            && ef.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object
            && d.TryGetProperty("Effect", out var id) && id.GetString() is { } effectId && Ref(effectId) is { } r)
            refs.Add(r);
        return new EffectLine(CombatEffect(e), refs);
    }

    /// <summary>"On hit: 5% chance to inflict Bleed on the target".</summary>
    public string CombatEffect(JsonElement e)
    {
        var mod = e.TryGetProperty("Modifier", out var m) ? m : e; // attacks use {Effect, Chance, AppliesTo} directly
        string effect = EffectName(mod.TryGetProperty("Effect", out var ef) ? ef : default);
        string trigger = mod.TryGetProperty("Trigger", out var tr) && tr.ValueKind == JsonValueKind.Object ? TriggerText(tr) : "";
        double chance = Num(e, "Chance") ?? 1;
        string appliesTo = mod.TryGetProperty("AppliesTo", out var at) && at.ValueKind == JsonValueKind.String ? at.GetString()! : "Target";
        string verb = appliesTo == "Self" ? $"gain {effect}" : $"inflict {effect} on the target";
        string text = chance >= 1 ? Capitalize(verb) : $"{(chance * 100).ToString("0.##", Inv)}% chance to {verb}";
        return trigger.Length > 0 ? $"{trigger}: {text}" : text;
    }

    private string EffectName(JsonElement effect)
    {
        if (effect.ValueKind != JsonValueKind.Object) return "an effect";
        string kind = effect.TryGetProperty("Type", out var t) ? Skills.Name(t.GetString() ?? "") : "";
        if (effect.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object
            && d.TryGetProperty("Effect", out var id) && id.GetString() is { } effectId)
            return NameOf(effectId);
        return Skills.Humanize(kind);
    }

    private string TriggerText(JsonElement trigger)
    {
        string type = Skills.Name(trigger.GetProperty("Type").GetString() ?? "");
        string? sub = trigger.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object
            && d.TryGetProperty("Type", out var s) ? s.GetString() : null;
        return (type, sub) switch
        {
            ("OnAttack", "OnHit") => "On hit",
            ("OnAttack", "OnFirstHit") => "On first hit",
            ("OnAttack", "OnFirstAttackHit") => "On the first hit of an attack",
            ("OnAttack", "OnFirstAttack") => "On first attack",
            ("OnAttack", _) => "On attack",
            ("WhenAttacked", "WhenHit") => "When hit",
            ("WhenAttacked", "WhenFirstHit") => "When first hit",
            ("WhenAttacked", _) => "When attacked",
            ("AtStartOfFight", _) => "At the start of a fight",
            ("ChancePerExperience", _) => $"Per {ContextName(d, "Component")} XP gained",
            _ => Skills.Humanize(type),
        };
    }

    /// <summary>How a trigger fires ("Per Woodcutting XP gained"), for pets and other chance triggers.</summary>
    public string TriggerDescription(JsonElement trigger) => TriggerText(trigger);

    // ---------- SmartFormat-style templates ----------

    [GeneratedRegex(@"\{([^{}:]+)(?::([^{}]*))?\}")]
    private static partial Regex Placeholder();

    /// <summary>
    /// Renders the subset of SmartFormat the game's templates use: numeric formats
    /// ("+0.##%;-#.##%"), cond:&lt;0?A|&gt;=0?B, intervaltime:, numbertime(ms):auto,
    /// and object paths like LocalContext.Recipe.DisplayName.
    /// </summary>
    public string Render(string template, double value, JsonElement modifier) => Placeholder().Replace(template, m =>
    {
        string path = m.Groups[1].Value;
        string? format = m.Groups[2].Success ? m.Groups[2].Value : null;
        if (path is "Value" or "0")
        {
            if (format is null) return value.ToString("0.##", Inv);
            if (format.StartsWith("cond:", StringComparison.Ordinal)) return Cond(format["cond:".Length..], value);
            if (format.StartsWith("intervaltime", StringComparison.Ordinal) || format.StartsWith("numbertime", StringComparison.Ordinal))
                return Seconds(value);
            if (format.StartsWith("combatStatModifier", StringComparison.Ordinal)) return value.ToString("+0.##;-0.##", Inv);
            try { return value.ToString(format, Inv); }
            catch (FormatException) { return value.ToString("0.##", Inv); }
        }
        // LocalContext.Recipe.DisplayName, FromContext.Component.Entity.DisplayName, …
        var parts = path.Split('.');
        if (parts.Length >= 2 && modifier.TryGetProperty(parts[0], out var ctx) && ctx.ValueKind == JsonValueKind.Object)
            return ContextName(ctx, parts[1]);
        return path;
    });

    /// <summary>"&lt;0?|&gt;=0?+" → first matching branch; a branch without a condition is the default.</summary>
    private static string Cond(string spec, double v)
    {
        foreach (var branch in spec.Split('|'))
        {
            int q = branch.IndexOf('?');
            if (q < 0) return branch;
            var cm = Regex.Match(branch[..q], @"^(<=|>=|<|>|==|=)(-?[\d.]+)$");
            if (!cm.Success) continue;
            double n = double.Parse(cm.Groups[2].Value, Inv);
            bool ok = cm.Groups[1].Value switch
            {
                "<" => v < n, "<=" => v <= n, ">" => v > n, ">=" => v >= n, _ => v == n,
            };
            if (ok) return branch[(q + 1)..];
        }
        return "";
    }

    private static string Seconds(double ms) => (ms / 1000).ToString("0.##", Inv) + "s";

    /// <summary>Display name of the object a context field points at (Component → its entity/skill).</summary>
    private string ContextName(JsonElement ctx, string field)
    {
        if (ctx.ValueKind != JsonValueKind.Object || !ctx.TryGetProperty(field, out var v)) return field;
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("Entity", out var ent) && ent.GetString() is { } entity)
            return Skills.Name(entity);
        // The field names the object type ("DamageType", "Element", "Item"…); ids repeat across types.
        return v.ValueKind == JsonValueKind.String && v.GetString() is { } id ? _data.Get(field, id)?.DisplayName ?? NameOf(id) : field;
    }

    private string NameOf(string id) =>
        _data.ById(id).Select(o => o.DisplayName).FirstOrDefault(n => n is not null) ?? Skills.Humanize(id);

    private static double? Num(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // ---------- What an effect does ----------

    private static readonly string[] EffectTypes =
    [
        "BleedEffect", "DamageOverTimeEffect", "StunEffect", "TurnCountingEffect", "StackingEffect",
        "EndOfTurnHealingEffect", "EndOfTurnDamageEffect", "RandomMagnitudeEffect", "AttackChargingEffect",
        "AttackCountingEffect",
    ];

    private readonly Dictionary<string, EffectRef?> _refs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _describing = new(StringComparer.Ordinal);

    /// <summary>Effect id → name, icon and a description generated from its data; null if not an effect.</summary>
    public EffectRef? Ref(string effectId)
    {
        if (_refs.TryGetValue(effectId, out var cached)) return cached;
        var effect = EffectTypes.Select(t => _data.Get(t, effectId)).FirstOrDefault(o => o is not null);
        if (effect is null)
        {
            _refs[effectId] = null;
            return null;
        }
        if (!_describing.Add(effectId)) return null; // an effect whose modifiers mention itself
        try
        {
            bool positive = effect.Json.TryGetProperty("IsPositive", out var p) && p.ValueKind == JsonValueKind.True;
            var r = new EffectRef(effectId, effect.DisplayName ?? Skills.Name(effectId), effect.Icon, Describe(effect), positive);
            _refs[effectId] = r;
            return r;
        }
        finally
        {
            _describing.Remove(effectId);
        }
    }

    private string Describe(GameObject effect)
    {
        var j = effect.Json;
        var parts = new List<string>();
        double? N(string k) => Num(j, k);
        string S(double ms) => (ms / 1000).ToString("0.##", Inv) + "s";
        string Pct(double v) => (v * 100).ToString("0.##", Inv) + "%";

        switch (effect.Type)
        {
            case "BleedEffect":
                parts.Add($"Deals {Pct(N("PercentDamageDealtPerProc") ?? 0)} of the triggering hit's damage every {S(N("ProcInterval") ?? 0)}, {N("ProcCount"):0} times");
                break;
            case "DamageOverTimeEffect":
                parts.Add($"Deals {Formula(j, "DamagePerProc")} every {S(N("ProcInterval") ?? 0)}, {N("ProcCount"):0} times");
                break;
            case "EndOfTurnDamageEffect":
                parts.Add($"Deals {Formula(j, "DamagePerTurn")} at the end of each turn");
                break;
            case "EndOfTurnHealingEffect":
                parts.Add($"Heals {Formula(j, "HealingPerTurn")} at the end of each turn");
                break;
            case "StunEffect":
                double t = N("DefaultTurns") ?? 1;
                parts.Add($"Can't act for {t:0} turn{(t == 1 ? "" : "s")}");
                break;
        }
        // Stat changes while active (stacking effects: per stack).
        if (j.TryGetProperty("Modifiers", out var mods) && mods.ValueKind == JsonValueKind.Array)
        {
            string per = effect.Type is "StackingEffect" or "RandomMagnitudeEffect" ? " per stack" : "";
            foreach (var m in mods.EnumerateArray()) parts.Add(ComponentModifier(m) + per);
        }
        if (N("DefaultTurns") is { } turns && effect.Type != "StunEffect") parts.Add($"Lasts {turns:0} turn{(turns == 1 ? "" : "s")}");
        if (N("DefaultAttacks") is { } attacks) parts.Add($"Lasts {attacks:0} attack{(attacks == 1 ? "" : "s")}");
        if (N("DefaultMinStacks") is { } lo && N("DefaultMaxStacks") is { } hi) parts.Add($"{lo:0}–{hi:0} stacks");
        else if (N("MaxStacks") is { } max && max > 1) parts.Add($"Stacks up to {max:0}");
        if (j.TryGetProperty("RemovalEffect", out var rem) && rem.ValueKind == JsonValueKind.Object
            && rem.TryGetProperty("Data", out var rd) && rd.ValueKind == JsonValueKind.Object
            && rd.TryGetProperty("Effect", out var re) && re.GetString() is { } next)
            parts.Add($"When it ends: {NameOf(next)}");
        if (parts.Count == 0) parts.Add(Skills.Humanize(effect.Type.Replace("Effect", "")));
        return string.Join(". ", parts.Select(Capitalize)) + ".";
    }

    /// <summary>{ "Character": "Source", "Formula": { "Type": "MelvorBase:MaxHit", "Data": { "Percent": 0.04 } } } → "4% of the source's max hit".</summary>
    private static string Formula(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var f) || f.ValueKind != JsonValueKind.Object) return "damage";
        string who = f.TryGetProperty("Character", out var c) && c.GetString() is { } ch ? (ch == "Source" ? "the source's" : "the target's") : "";
        if (!f.TryGetProperty("Formula", out var form) || form.ValueKind != JsonValueKind.Object) return "damage";
        string what = Skills.Humanize(form.TryGetProperty("Type", out var t) ? t.GetString() : "value").ToLowerInvariant();
        double? pct = form.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object ? Num(d, "Percent") : null;
        if (d.ValueKind == JsonValueKind.Object && (Num(d, "Damage") ?? Num(d, "Value")) is { } flat) return $"{flat.ToString("0.##", Inv)} damage";
        return (pct is { } p ? $"{(p * 100).ToString("0.##", Inv)}% of {who} {what}" : $"{who} {what}").Replace("  ", " ").Trim();
    }
}
