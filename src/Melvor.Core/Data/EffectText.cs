using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Melvor.Core.Data;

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

    /// <summary>Lines for a bonuses block { Global[], Component[], CombatEffect[] }.</summary>
    public IReadOnlyList<string> Bonuses(JsonElement bonuses)
    {
        var lines = new List<string>();
        if (bonuses.ValueKind != JsonValueKind.Object) return lines;
        if (bonuses.TryGetProperty("Global", out var g) && g.ValueKind == JsonValueKind.Array)
            lines.AddRange(g.EnumerateArray().Select(GlobalModifier));
        if (bonuses.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Array)
            lines.AddRange(c.EnumerateArray().Select(ComponentModifier));
        if (bonuses.TryGetProperty("CombatEffect", out var ce) && ce.ValueKind == JsonValueKind.Array)
            lines.AddRange(ce.EnumerateArray().Select(CombatEffect));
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

    /// <summary>"On hit: 5% chance to inflict Bleed on the enemy".</summary>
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
        return v.ValueKind == JsonValueKind.String && v.GetString() is { } id ? NameOf(id) : field;
    }

    private string NameOf(string id) =>
        _data.ById(id).Select(o => o.DisplayName).FirstOrDefault(n => n is not null) ?? Skills.Humanize(id);

    private static double? Num(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
