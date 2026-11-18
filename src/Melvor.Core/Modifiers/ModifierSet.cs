using System.Text.Json;

namespace Melvor.Core.Modifiers;

/// <summary>Where a modifier came from, for breakdowns ("Equipment: Adamant Axe", "Shop: Iron Axe ×1").</summary>
public sealed record ModifierSource(string Kind, string Name);

/// <summary>
/// One modifier value. Component modifiers have a stat (StatsType + Name) and a context: the set of
/// objects it is limited to ("Component=MelvorBase:Woodcutting/Action", "Recipe=MelvorBase:Oak").
/// Global modifiers have a StatGroup and apply to every stat that lists that group.
/// </summary>
public sealed record ModifierEntry(
    ModifierSource Source,
    string? StatsType,
    string Name,
    IReadOnlySet<string> Context,
    double Value,
    bool IsGlobal,
    /// <summary>FromContext: the modifier only counts when the stat is computed from this context (e.g. XP from a recipe).</summary>
    IReadOnlySet<string>? FromContext,
    /// <summary>Has a Condition (e.g. "while on a slayer task") or Scaling we don't evaluate: never counted.</summary>
    string? Unevaluated);

/// <summary>
/// A combat effect bonus (Bonuses.CombatEffect[]): when <see cref="Character"/>'s trigger fires, roll
/// <see cref="Chance"/> and apply the effect to itself or its target. <see cref="Modifier"/> is the raw
/// { Effect, Trigger, AppliesTo } (CombatEffectModifier); entries with the same one share a table
/// whose chances add up (CombatEffectModifierTable).
/// </summary>
public sealed record CombatEffectEntry(ModifierSource Source, string? Character, JsonElement Modifier, double Chance, string? Unevaluated)
{
    /// <summary>Structural identity: character + effect + trigger + target.</summary>
    public string Key => $"{Character}|{Modifier.GetRawText()}";
}

/// <summary>A stat's total plus the entries that made it (counted and skipped).</summary>
public sealed record ModifierTotal(double Total, IReadOnlyList<ModifierEntry> Counted, IReadOnlyList<ModifierEntry> Skipped);

/// <summary>
/// The player's active modifiers, as the game's ModifierSystem would hold them. Matching follows
/// ModifierQuery.Matches: an entry applies when its context objects are a subset of the query's.
/// </summary>
public sealed class ModifierSet
{
    private readonly List<ModifierEntry> _entries = [];
    public IReadOnlyList<ModifierEntry> Entries => _entries;

    private readonly List<CombatEffectEntry> _combatEffects = [];
    /// <summary>Combat effect bonuses (applied by triggers in combat), from every source added.</summary>
    public IReadOnlyList<CombatEffectEntry> CombatEffects => _combatEffects;

    /// <summary>Sources the calculator knows about but doesn't read from the save yet.</summary>
    public List<string> NotYetRead { get; } = [];

    /// <summary>Caveats about sources that were read (e.g. a guild rank that may be higher).</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Mastery Guild standings the guild bonuses were taken from.</summary>
    public IReadOnlyList<Melvor.Core.Progress.GuildStanding> Guild { get; set; } = [];

    /// <summary>Copies another set's entries and notes (to add calculator options on top).</summary>
    public void AddEntries(ModifierSet other)
    {
        _entries.AddRange(other._entries);
        _combatEffects.AddRange(other._combatEffects);
        NotYetRead.AddRange(other.NotYetRead);
        Notes.AddRange(other.Notes);
        Guild = other.Guild;
        LevelOf ??= other.LevelOf;
    }

    /// <summary>Adds a bonuses block { Global[], Component[] } (or a bare component modifier list) × multiplier.</summary>
    public void Add(ModifierSource source, JsonElement bonuses, double multiplier = 1) => Add(source, bonuses, multiplier, null);

    /// <summary>
    /// Same, for modifier templates: context fields set to "Placeholder:Placeholder" are filled from
    /// <paramref name="placeholders"/> (e.g. Category → the thieving location), as CreateModifiers does.
    /// </summary>
    public void Add(ModifierSource source, JsonElement bonuses, double multiplier, IReadOnlyDictionary<string, string>? placeholders)
    {
        _placeholders = placeholders;
        try { AddInner(source, bonuses, multiplier); }
        finally { _placeholders = null; }
    }

    private IReadOnlyDictionary<string, string>? _placeholders;

    /// <summary>
    /// Skill level lookup for modifiers that scale with a level (Scaling { Type: Level, Data.Experience.Entity }):
    /// value × level, as LevelModifierScaling does. Without it such modifiers are listed, not counted.
    /// </summary>
    public Func<string, int>? LevelOf { get; set; }

    private (double Value, string? Unevaluated) Evaluate(JsonElement m, double multiplier)
    {
        double v = Num(m, "Value") * multiplier;
        if (LevelOf is not null && m.TryGetProperty("Scaling", out var s) && s.ValueKind == JsonValueKind.Object
            && s.TryGetProperty("Type", out var t) && t.GetString() == "MelvorBase:Level"
            && s.TryGetProperty("Data", out var d) && d.TryGetProperty("Experience", out var ex) && ex.TryGetProperty("Entity", out var en)
            && en.GetString() is { } entity
            && !(m.TryGetProperty("Condition", out var c) && c.ValueKind == JsonValueKind.Object))
            return (v * LevelOf(entity), null);
        return (v, Unevaluated(m));
    }

    private void AddInner(ModifierSource source, JsonElement bonuses, double multiplier)
    {
        if (bonuses.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in bonuses.EnumerateArray()) AddComponent(source, m, multiplier);
            return;
        }
        if (bonuses.ValueKind != JsonValueKind.Object) return;
        if (bonuses.TryGetProperty("Global", out var g) && g.ValueKind == JsonValueKind.Array)
            foreach (var m in g.EnumerateArray())
            {
                if (!m.TryGetProperty("StatGroup", out var sg) || sg.GetString() is not { } group) continue;
                var (gv, gu) = Evaluate(m, multiplier);
                _entries.Add(new ModifierEntry(source, null, group, EmptySet, gv, IsGlobal: true, null, gu));
            }
        if (bonuses.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Array)
            foreach (var m in c.EnumerateArray()) AddComponent(source, m, multiplier);
        if (bonuses.TryGetProperty("CombatEffect", out var ce) && ce.ValueKind == JsonValueKind.Array)
            foreach (var e in ce.EnumerateArray())
            {
                if (!e.TryGetProperty("Modifier", out var mod) || mod.ValueKind != JsonValueKind.Object) continue;
                string? who = e.TryGetProperty("Character", out var ch) && ch.ValueKind == JsonValueKind.Object
                    && ch.TryGetProperty("Entity", out var en) && ch.TryGetProperty("Component", out var co)
                    ? ComponentKey(en.GetString()!, co.GetString()!) : null;
                _combatEffects.Add(new CombatEffectEntry(source, who, mod, Num(e, "Chance") * multiplier, Unevaluated(e)));
            }
    }

    /// <summary>A copy with only the entries <paramref name="keep"/> accepts (combat effects and notes are kept).</summary>
    public ModifierSet Filter(Func<ModifierEntry, bool> keep)
    {
        var m = new ModifierSet { Guild = Guild, LevelOf = LevelOf };
        m._entries.AddRange(_entries.Where(keep));
        m._combatEffects.AddRange(_combatEffects);
        m.NotYetRead.AddRange(NotYetRead);
        m.Notes.AddRange(Notes);
        return m;
    }

    /// <summary>Adds entries (e.g. an active combat effect's modifiers) from another set.</summary>
    public void AddRange(IEnumerable<ModifierEntry> entries) => _entries.AddRange(entries);

    private void AddComponent(ModifierSource source, JsonElement m, double multiplier)
    {
        if (!m.TryGetProperty("Stat", out var stat) || stat.ValueKind != JsonValueKind.Object) return;
        string statsType = stat.GetProperty("StatsType").GetString()!;
        string name = stat.GetProperty("Name").GetString()!;
        var (v, u) = Evaluate(m, multiplier);
        _entries.Add(new ModifierEntry(source, statsType, name, ContextOf(m, "LocalContext", _placeholders), v, IsGlobal: false,
            m.TryGetProperty("FromContext", out var fc) && fc.ValueKind == JsonValueKind.Object ? ContextOf(m, "FromContext", _placeholders) : null,
            u));
    }

    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>();

    /// <summary>LocalContext → context object keys; null fields are "any".</summary>
    public static IReadOnlySet<string> ContextOf(JsonElement modifier, string field = "LocalContext",
        IReadOnlyDictionary<string, string>? placeholders = null)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!modifier.TryGetProperty(field, out var lc) || lc.ValueKind != JsonValueKind.Object) return set;
        foreach (var p in lc.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("Entity", out var e) && p.Value.TryGetProperty("Component", out var comp))
            {
                // Effect templates leave the component as a placeholder, filled with the affected character.
                if (e.GetString() == "Placeholder:Placeholder" && placeholders is not null && placeholders.TryGetValue(p.Name, out var who)) set.Add(who);
                else set.Add(ComponentKey(e.GetString()!, comp.GetString()!));
            }
            else if (p.Value.ValueKind == JsonValueKind.String)
            {
                string id = p.Value.GetString()!;
                if (id == "Placeholder:Placeholder" && placeholders is not null && placeholders.TryGetValue(p.Name, out var filled)) id = filled;
                set.Add($"{p.Name}={id}");
            }
        }
        return set;
    }

    public static string ComponentKey(string entity, string component) => $"Component={entity}/{component}";

    private static string? Unevaluated(JsonElement m)
    {
        if (m.TryGetProperty("Condition", out var c) && c.ValueKind == JsonValueKind.Object)
            return "condition: " + (c.TryGetProperty("Type", out var t) ? t.GetString() : "?");
        if (m.TryGetProperty("Scaling", out var s) && s.ValueKind == JsonValueKind.Object)
            return "scales with: " + (s.TryGetProperty("Type", out var t) ? t.GetString() : "?");
        return null;
    }

    private static double Num(JsonElement o, string k) =>
        o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    /// <summary>
    /// Total of a stat for an action context (ModifiableStat: its own component modifiers plus the
    /// global stat groups it lists, e.g. PercentInterval ← GlobalPercentActionInterval).
    /// </summary>
    public ModifierTotal Query(string statsType, string name, IReadOnlySet<string> context, params string[] globalGroups) =>
        Query(statsType, name, context, fromContext: null, globalGroups);

    /// <summary>Same, for stats that allow FromContext modifiers (XP: the action the XP comes from).</summary>
    public ModifierTotal Query(string statsType, string name, IReadOnlySet<string> context, IReadOnlySet<string>? fromContext, params string[] globalGroups)
    {
        var counted = new List<ModifierEntry>();
        var skipped = new List<ModifierEntry>();
        foreach (var e in _entries)
        {
            bool applies = e.IsGlobal
                ? globalGroups.Contains(e.Name)
                : e.StatsType == statsType && e.Name == name && e.Context.IsSubsetOf(context)
                  && (e.FromContext is null || (fromContext is not null && e.FromContext.IsSubsetOf(fromContext)));
            if (!applies) continue;
            (e.Unevaluated is null ? counted : skipped).Add(e);
        }
        return new ModifierTotal(counted.Sum(e => e.Value), counted, skipped);
    }
}
