// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Host;

/// <summary>
/// Structured item attributes for the Items tab's advanced search: slot, weapon type, toolbelt
/// skill, level requirements, combat effects, food healing and stat values. Read straight from the
/// item's capability JSON (no text rendering) and cached: they depend only on game data.
/// </summary>
internal sealed class ItemFacets(Lookups lk)
{
    /// <summary>Pseudo stat ids for the summed power/protection ratings (equipment has them beside its stats).</summary>
    public const string PowerRating = "PowerRating", ProtectionRating = "ProtectionRating";

    private readonly Dictionary<string, ItemFacetsDto?> _cache = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private Dictionary<string, List<NamedDto>>? _toolbeltSkills;
    private List<StatInfoDto>? _stats;

    private GameData Data => lk.Data;

    /// <summary>Facets of an item; null when it has nothing to filter on (no equipment/toolbelt/food).</summary>
    public ItemFacetsDto? Of(GameObject item)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(item.Id, out var cached)) return cached;
            var f = Build(item);
            _cache[item.Id] = f;
            return f;
        }
    }

    /// <summary>Every stat id that appears on equipment, with its name and category, for the stat picker.</summary>
    public IReadOnlyList<StatInfoDto> Stats()
    {
        lock (_lock)
        {
            if (_stats is not null) return _stats;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var i in Data.OfType("Item"))
                if (Cap(i, "MelvorBase:Equipment") is { } eq)
                    foreach (var (id, _) in StatValues(eq)) ids.Add(id);
            _stats = ids.Select(id => id switch
                {
                    PowerRating => new StatInfoDto(id, "Power rating", "Ratings"),
                    ProtectionRating => new StatInfoDto(id, "Protection rating", "Ratings"),
                    _ => Unit(new StatInfoDto(id, lk.NameOf("CombatStat", id), StatCategory(id))),
                })
                .OrderBy(s => s.Category, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
            return _stats;
        }
    }

    /// <summary>The stat's NumberFormat as a display unit: intervals are ms (shown in seconds), "P" formats are fractions.</summary>
    private StatInfoDto Unit(StatInfoDto s)
    {
        string fmt = Data.Get("CombatStat", s.Id) is { } st && Str(st.Json, "NumberFormat") is { } f ? f : "";
        if (fmt.Contains("intervaltime", StringComparison.Ordinal)) return s with { Scale = 0.001, Unit = "s" };
        if (fmt.Contains(":P", StringComparison.Ordinal)) return s with { Scale = 100, Unit = "%" };
        return s;
    }

    private string StatCategory(string id) =>
        Data.Get("CombatStat", id) is { } s && s.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? lk.NameOf(cat) : "Other";

    private ItemFacetsDto? Build(GameObject item)
    {
        var eq = Cap(item, "MelvorBase:Equipment");
        var tb = Cap(item, "MelvorBase:Toolbelt");
        var food = Cap(item, "MelvorBase:Food");
        var makes = Makes(item.Id);
        if (eq is null && tb is null && food is null && makes.Count == 0) return null;

        var requires = new List<LevelReqDto>();
        var modifiers = new Dictionary<string, ModifierFacetDto>(StringComparer.Ordinal);
        void Mods(JsonElement? bonuses)
        {
            if (bonuses is not { ValueKind: JsonValueKind.Object } b) return;
            foreach (var (key, global) in new[] { ("Global", true), ("Component", false) })
                if (Prop(b, key) is { ValueKind: JsonValueKind.Array } arr)
                    foreach (var m in arr.EnumerateArray())
                    {
                        string label = lk.Effects.ModifierLabel(m, global);
                        if (label.Length > 0) modifiers.TryAdd(label.ToLowerInvariant(), new ModifierFacetDto(label.ToLowerInvariant(), label));
                    }
        }
        var effects = new Dictionary<string, EffectFacetDto>(StringComparer.Ordinal);
        void Effect(string? id, bool applies)
        {
            if (id is null || lk.Effects.Ref(id) is not { } r) return;
            if (effects.TryGetValue(id, out var have) && (have.Applies || !applies)) return;
            effects[id] = new EffectFacetDto(id, r.Name, r.Icon, applies);
        }

        EquipFacetDto? equip = null;
        if (eq is { } e)
        {
            AddRequirements(e, requires);
            Bonuses(Prop(e, "Bonuses"), Effect);
            Mods(Prop(e, "Bonuses"));
            if (Prop(e, "Attacks") is { ValueKind: JsonValueKind.Array } attacks)
                foreach (var a in attacks.EnumerateArray())
                    if (Str(a, "Attack") is { } aid && Data.Get("Attack", aid) is { } attack)
                        foreach (var key in new[] { "PreHitEffects", "OnHitEffects" })
                            if (Prop(attack.Json, key) is { ValueKind: JsonValueKind.Array } hits)
                                foreach (var h in hits.EnumerateArray()) Effect(CombatEffectId(h), true);
            equip = Equip(item, e);
        }

        ToolbeltFacetDto? toolbelt = null;
        if (tb is { } t)
        {
            AddRequirements(t, requires);
            Bonuses(Prop(t, "Bonuses"), Effect);
            Mods(Prop(t, "Bonuses"));
            toolbelt = Toolbelt(t);
        }

        FoodFacetDto? foodFacet = null;
        if (food is { } f)
        {
            double heal = Num(f, "BaseHealing") ?? 0;
            string? bonusIn = null;
            bool hasBonus = false;
            if (Prop(f, "Bonuses") is { ValueKind: JsonValueKind.Object } b)
            {
                if (Prop(b, "Component") is { ValueKind: JsonValueKind.Object } c && Str(c, "Entity") is { } entity) bonusIn = Skills.Name(entity);
                if (Prop(b, "Modifiers") is { ValueKind: JsonValueKind.Object } m)
                {
                    hasBonus = HasAny(m);
                    Bonuses(m, Effect);
                    Mods(m);
                }
            }
            foodFacet = new FoodFacetDto(heal, hasBonus, hasBonus ? bonusIn : null);
        }

        // One requirement per skill (the highest), equipment and toolbelt combined.
        var reqs = requires.GroupBy(r => r.SkillId).Select(g => g.MaxBy(r => r.Level)!).ToList();
        return new ItemFacetsDto(equip, toolbelt, foodFacet, reqs, effects.Values.OrderBy(x => x.Name, StringComparer.Ordinal).ToList(),
            makes, modifiers.Values.OrderBy(x => x.Name, StringComparer.Ordinal).ToList());
    }

    private EquipFacetDto Equip(GameObject item, JsonElement eq)
    {
        string slot = Str(eq, "Type") ?? "";
        bool twoHanded = Prop(eq, "OccupiesSlots") is { ValueKind: JsonValueKind.Array } os && os.GetArrayLength() > 0;
        NamedDto? weaponType = null, damageType = null;
        var elements = new List<NamedDto>();
        if (Cap(item, "MelvorBase:Weapon") is { } w)
        {
            if (Str(w, "Type") is { } wt) weaponType = Named("WeaponType", wt);
            if (Str(w, "DamageType") is { } dt) damageType = Named("DamageType", dt);
            if (Prop(w, "Elements") is { ValueKind: JsonValueKind.Array } els)
                foreach (var el in els.EnumerateArray())
                    if (el.GetString() is { } eid) elements.Add(Named("Element", eid));
        }
        string? ammo = Str(eq, "AmmoType") is { } am ? lk.NameOf(am) : null;
        var stats = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, v) in StatValues(eq)) stats[id] = stats.GetValueOrDefault(id) + v;
        return new EquipFacetDto(Named("EquipmentType", slot), twoHanded, weaponType, damageType, elements, ammo, stats);
    }

    private ToolbeltFacetDto Toolbelt(JsonElement tb)
    {
        string fits = Str(tb, "FitsInSlot") ?? "";
        var type = Data.Get("ToolbeltSlotType", fits);
        NamedDto? category = type is not null && Str(type.Json, "Category") is { } cat ? Named("ToolbeltSlotCategory", cat) : null;
        return new ToolbeltFacetDto(Named("ToolbeltSlotType", fits), category, ToolbeltSkills().GetValueOrDefault(fits) ?? []);
    }

    /// <summary>Toolbelt slot type → the skills whose EntityConfig.ToolbeltSlots has a slot of that type.</summary>
    private Dictionary<string, List<NamedDto>> ToolbeltSkills()
    {
        if (_toolbeltSkills is not null) return _toolbeltSkills;
        var map = new Dictionary<string, List<NamedDto>>(StringComparer.Ordinal);
        foreach (var cfg in Data.OfType(GameData.EntityConfigType))
        {
            if (Prop(cfg.Json, "ToolbeltSlots") is not { ValueKind: JsonValueKind.Array } slots) continue;
            foreach (var s in slots.EnumerateArray())
            {
                if (Str(s, "Id") is not { } sid || Data.Get("ToolbeltSlot", sid) is not { } slot || Str(slot.Json, "FitsType") is not { } fits) continue;
                if (!map.TryGetValue(fits, out var list)) map[fits] = list = [];
                if (list.All(x => x.Id != cfg.Id)) list.Add(new NamedDto(cfg.Id, Skills.Name(cfg.Id), Skills.Icon(cfg.Id)));
            }
        }
        return _toolbeltSkills = map;
    }

    /// <summary>
    /// Skill levels to make the item: the level requirements of every recipe that produces it
    /// (crafting and gathering), lowest per skill, since any one recipe will do.
    /// </summary>
    private List<LevelReqDto> Makes(string itemId)
    {
        var best = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in lk.Index.SourcesOf(itemId))
        {
            if (e.Role != Melvor.Core.Index.EdgeRole.Produces || Data.Get(e.SourceType, e.SourceId) is not { } src) continue;
            foreach (var (skill, level) in Skills.LevelRequirements(src.Json))
                best[skill] = best.TryGetValue(skill, out var have) ? Math.Min(have, level) : level;
        }
        return best.Select(kv => new LevelReqDto(kv.Key, Skills.Name(kv.Key), kv.Value)).OrderBy(r => r.Skill, StringComparer.Ordinal).ToList();
    }

    private void AddRequirements(JsonElement cap, List<LevelReqDto> into)
    {
        foreach (var (skill, level) in Skills.LevelRequirements(cap))
            into.Add(new LevelReqDto(skill, Skills.Name(skill), level));
    }

    /// <summary>Effects in a bonuses block: combat effects are applied, Effect-context modifiers (avoidance…) only modify.</summary>
    private static void Bonuses(JsonElement? bonuses, Action<string?, bool> effect)
    {
        if (bonuses is not { ValueKind: JsonValueKind.Object } b) return;
        if (Prop(b, "Component") is { ValueKind: JsonValueKind.Array } comp)
            foreach (var m in comp.EnumerateArray())
                if (Prop(m, "LocalContext") is { ValueKind: JsonValueKind.Object } lc) effect(Str(lc, "Effect"), false);
        if (Prop(b, "CombatEffect") is { ValueKind: JsonValueKind.Array } ce)
            foreach (var e in ce.EnumerateArray()) effect(CombatEffectId(e), true);
    }

    private static bool HasAny(JsonElement bonuses) =>
        new[] { "Global", "Component", "CombatEffect" }.Any(k => Prop(bonuses, k) is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0);

    /// <summary>{Modifier:{Effect:{Data:{Effect}}}} for bonuses; attacks put {Effect} at the top level.</summary>
    private static string? CombatEffectId(JsonElement e)
    {
        var mod = Prop(e, "Modifier") is { ValueKind: JsonValueKind.Object } m ? m : e;
        return Prop(mod, "Effect") is { ValueKind: JsonValueKind.Object } ef && Prop(ef, "Data") is { ValueKind: JsonValueKind.Object } d
            ? Str(d, "Effect") : null;
    }

    /// <summary>Stat values of an equipment capability, plus summed power/protection ratings.</summary>
    private static IEnumerable<(string Id, double Value)> StatValues(JsonElement eq)
    {
        if (Prop(eq, "Stats") is not { ValueKind: JsonValueKind.Object } block) yield break;
        if (Prop(block, "Stats") is { ValueKind: JsonValueKind.Array } arr)
            foreach (var s in arr.EnumerateArray())
                if (Str(s, "Stat") is { } id && Num(s, "Value") is { } v) yield return (id, v);
        foreach (var (key, id) in new[] { ("PowerRatings", PowerRating), ("ProtectionRatings", ProtectionRating) })
            if (Prop(block, key) is { ValueKind: JsonValueKind.Array } ratings)
                foreach (var r in ratings.EnumerateArray())
                    if (Num(r, "Value") is { } v) yield return (id, v);
    }

    private NamedDto Named(string type, string id)
    {
        var o = Data.Get(type, id);
        return new NamedDto(id, o?.DisplayName ?? lk.NameOf(id), o?.Icon);
    }

    private static JsonElement? Cap(GameObject item, string name) =>
        Prop(item.Json, "Capabilities") is { ValueKind: JsonValueKind.Object } caps && Prop(caps, name) is { ValueKind: JsonValueKind.Object } c ? c : null;

    private static JsonElement? Prop(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? v : null;

    private static string? Str(JsonElement o, string name) => Prop(o, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static double? Num(JsonElement o, string name) => Prop(o, name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
}
