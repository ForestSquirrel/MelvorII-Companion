// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>Shared helpers: action contexts, modifier queries and XP, like each *ActionStats class does.</summary>
public sealed class ActionCtx
{
    public string Entity { get; }
    public string StatsType { get; }
    public HashSet<string> Context { get; }
    private readonly ModifierSet _mods;
    public List<StatBreakdown> Breakdown { get; } = [];

    /// <param name="fields">Context objects besides the component: ("Recipe", id), ("Category", id)…</param>
    public ActionCtx(ModifierSet mods, string entity, string statsType, string component = "Action", params (string Field, string? Id)[] fields)
    {
        _mods = mods;
        Entity = entity;
        StatsType = statsType;
        Context = new HashSet<string>(StringComparer.Ordinal) { ModifierSet.ComponentKey(entity, component) };
        foreach (var (f, id) in fields) if (!string.IsNullOrEmpty(id)) Context.Add($"{f}={id}");
    }

    public ModifierTotal Q(string stat, params string[] globals) => _mods.Query(StatsType, stat, Context, globals);

    public ModifierTotal QWith(string stat, (string Field, string Id) extra, params string[] globals) =>
        _mods.Query(StatsType, stat, new HashSet<string>(Context) { $"{extra.Field}={extra.Id}" }, globals);

    /// <summary>ExperienceStats.XpToAdd = (base + flat) × (1 + percent), FromContext = this action.</summary>
    public double Xp(double baseXp)
    {
        var ctx = new HashSet<string>(StringComparer.Ordinal) { ModifierSet.ComponentKey(Entity, "Experience") };
        var flat = _mods.Query("MelvorBase:Experience", "FlatXPGained", ctx, Context, "GlobalFlatXpGained");
        var pct = _mods.Query("MelvorBase:Experience", "PercentXPGained", ctx, Context, "GlobalPercentXpGained");
        double xp = (baseXp + flat.Total) * (1 + pct.Total);
        Add("XP per action", xp, $"({baseXp} + flat) × (1 + percent)", ("FlatXPGained", flat), ("PercentXPGained", pct));
        return xp;
    }

    public void Add(string name, double value, string formula, params (string Stat, ModifierTotal Total)[] parts) =>
        Breakdown.Add(new StatBreakdown(name, value, formula, parts.Select(p => ModifierPart.From(p.Stat, p.Total)).ToList()));

    public static double Num(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    public static string? Str(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Level from the Requirements list (Type MelvorBase:Level for this skill), else the "Level" field.</summary>
    public static int LevelRequired(GameObject recipe, string entity)
    {
        if (recipe.Json.TryGetProperty("Requirements", out var reqs) && reqs.ValueKind == JsonValueKind.Array)
            foreach (var r in reqs.EnumerateArray())
                if (Str(r, "Type") == "MelvorBase:Level" && r.TryGetProperty("Data", out var d)
                    && d.TryGetProperty("Component", out var c) && Str(c, "Entity") == entity)
                    return (int)Num(d, "Level");
        return (int)Num(recipe.Json, "Level");
    }

    /// <summary>The skill's registered recipes of a type (EntityConfig Recipes), in data order.</summary>
    public static IEnumerable<GameObject> Recipes(GameData data, Skills skills, string type, string entity) =>
        data.OfType(type).Where(r => skills.SkillOf(type, r.Id) == entity);
}
