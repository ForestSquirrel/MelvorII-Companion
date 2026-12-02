using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Core.Modifiers;

/// <summary>
/// Builds the player's ModifierSet from the save. Read so far: worn equipment (+ set bonuses),
/// every skill's toolbelt, shop purchases (× quantity bought). The other game sources are named in
/// <see cref="ModifierSet.NotYetRead"/> so calculators can show what isn't counted.
/// </summary>
public static class PlayerModifiers
{
    /// <summary>Modifier sources read from the save.</summary>
    public static readonly string[] Read =
        ["Equipment (+ sets)", "Toolbelts", "Shop", "Mastery Guild", "Pets", "Astrology", "Bonfire"];

    /// <summary>
    /// Modifier sources in the game (ModifierSystem callers) not read from the save yet that can reach
    /// any skill. Skill-local state (agility obstacles/techniques, fishing bait, hunting, ranching,
    /// farming plots, thieving locations) only affects its own skill and is listed by that skill's
    /// calculator; prayers, combat areas/passives, food and spells are combat-only (Phase 3).
    /// Auroras (rare timed bonus events) are out of scope for the calculators by design: Live &amp; Stats only
    /// displays them (FINDINGS.md §13), and the skill simulators roll them as a what-if.
    /// </summary>
    public static readonly string[] Pending = [];

    /// <param name="toolbeltOverride">
    /// Per skill entity, toolbelt slots to replace (slot id → item id, or null for an empty slot), e.g. a
    /// simulator loadout. Other slots and skills keep the save's items.
    /// </param>
    /// <param name="wornOverride">Worn equipment (slot → item) to use instead of the save's (a combat loadout).</param>
    /// <summary>Each worn item's bonuses, and set bonuses whose item count is reached.</summary>
    public static void AddEquipment(GameData data, ModifierSet set, IReadOnlySet<string> worn)
    {
        foreach (var id in worn)
            if (data.Get("Item", id) is { } item && Capability(item, "MelvorBase:Equipment") is { } eq && eq.TryGetProperty("Bonuses", out var b))
                set.Add(new ModifierSource("Equipment", item.DisplayName ?? id), b);
        foreach (var setBonus in data.OfType("EquipmentSetBonus"))
        {
            if (!setBonus.Json.TryGetProperty("Items", out var items) || !setBonus.Json.TryGetProperty("Bonuses", out var tiers)) continue;
            int count = items.EnumerateArray().Count(i => i.GetString() is { } s && worn.Contains(s));
            foreach (var tier in tiers.EnumerateArray())
                if (tier.TryGetProperty("ItemCount", out var ic) && count >= ic.GetInt32() && tier.TryGetProperty("Modifiers", out var mods))
                    set.Add(new ModifierSource("Equipment set", $"{setBonus.DisplayName} ({ic.GetInt32()} pieces)"), mods);
        }
    }

    public static ModifierSet Build(GameData data, SaveFile? save,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? toolbeltOverride = null,
        IReadOnlyDictionary<string, string>? wornOverride = null)
    {
        var set = new ModifierSet();
        set.NotYetRead.AddRange(Pending);
        if (save is null) return set;
        var xp = save.ReadExperience();
        set.LevelOf = skill => ExperienceTable.LevelFromXp(xp.GetValueOrDefault(skill));

        // Equipment: each worn item's bonuses, and set bonuses whose item count is reached.
        var worn = wornOverride is not null ? wornOverride.Values.ToHashSet()
            : save.ReadEquipment()?.Slots.Where(s => s.ItemId is not null && !s.IsOccupied).Select(s => s.ItemId!).ToHashSet() ?? [];
        AddEquipment(data, set, worn);

        // Toolbelts (tools, potions, catalysts) in every skill.
        foreach (var (entity, slots) in ApplyOverride(save.ReadToolbelts(), toolbeltOverride))
            foreach (var (_, (itemId, _)) in slots)
                if (data.Get("Item", itemId) is { } item && Capability(item, "MelvorBase:Toolbelt") is { } tb && tb.TryGetProperty("Bonuses", out var b))
                    set.Add(new ModifierSource($"{Skills.Name(entity)} toolbelt", item.DisplayName ?? itemId), b);

        // Shop purchases: bonuses × quantity bought (ShopComponent.AddOrUpdateBonusesFromPurchase).
        foreach (var (purchaseId, quantity) in save.ReadShopPurchases())
            if (quantity > 0 && data.Get("ShopPurchase", purchaseId) is { } p
                && p.Json.TryGetProperty("Provides", out var prov) && prov.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                set.Add(new ModifierSource("Shop", quantity > 1 ? $"{p.DisplayName} ×{quantity}" : p.DisplayName ?? purchaseId), b, quantity);

        // Pets (PetsComponent: unlocked pets' bonuses).
        var pets = save.ReadUnlockedPets();
        foreach (var petId in pets)
            if (data.Get("Pet", petId) is { } pet && pet.Json.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                set.Add(new ModifierSource("Pet", pet.DisplayName ?? petId), b);

        // Astrology: unlocked minor + major nodes, and PerMinorNodeBonuses × minor nodes unlocked.
        var astrology = save.ReadAstrology();
        foreach (var (constellationId, nodes) in astrology)
        {
            var constellation = data.Get("AstrologyConstellation", constellationId);
            string cname = constellation?.DisplayName ?? Skills.Name(constellationId);
            foreach (var nodeId in nodes.Minor.Concat(nodes.Major))
                if (data.Get("AstrologyNode", nodeId) is { } node && node.Json.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                    set.Add(new ModifierSource("Astrology", $"{cname}: {node.DisplayName ?? Skills.Name(nodeId)}"), b);
            if (nodes.Minor.Count > 0 && constellation is not null
                && constellation.Json.TryGetProperty("PerMinorNodeBonuses", out var per) && per.ValueKind == JsonValueKind.Object)
                set.Add(new ModifierSource("Astrology", $"{cname}: {nodes.Minor.Count} nodes"), per, nodes.Minor.Count);
        }

        // Firemaking bonfire while it burns.
        if (save.ReadActiveBonfire() is { } bonfireId && data.Get("FiremakingBonfire", bonfireId) is { } bonfire
            && bonfire.Json.TryGetProperty("Bonuses", out var bb))
        {
            set.Add(new ModifierSource("Bonfire", bonfire.DisplayName ?? bonfireId), bb);
            if (bb.TryGetProperty("Global", out var gl) && gl.EnumerateArray().Any(g => g.TryGetProperty("Value", out var v) && v.GetDouble() >= 1))
                set.Notes.Add($"The {bonfire.DisplayName} bonfire's data gives a global XP bonus of 100%+ (other bonfires give 1–5%); counted as the game data says.");
        }

        // Mastery Guild: bonuses of every rank reached (and thieving's requirement-gated bonuses). (lower bound when some tasks can't be checked).
        var state = new Melvor.Core.Progress.PlayerState(save, data);
        var guild = new Melvor.Core.Progress.MasteryGuild(data).Read(save, state);
        set.Guild = guild;
        foreach (var standing in guild)
        {
            if (standing.RankMin is null) continue;
            var reached = RanksUpTo(data, standing.Skill, standing.RankMin);
            foreach (var bonus in data.OfType("MasteryGuildBonus"))
            {
                if (!bonus.Json.TryGetProperty("Requirements", out var reqs) || reqs.ValueKind != JsonValueKind.Array) continue;
                bool met = reqs.GetArrayLength() > 0 && reqs.EnumerateArray().All(r =>
                    r.TryGetProperty("Data", out var rd) && rd.TryGetProperty("Rank", out var rank) && rank.GetString() is { } id && reached.Contains(id));
                if (met && bonus.Json.TryGetProperty("Rewards", out var rw) && rw.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                    set.Add(new ModifierSource($"{Skills.Name(standing.Skill)} Mastery Guild", RankName(data, bonus)), b);
            }
            if (standing.RankMin != standing.RankMax)
                set.Notes.Add($"{Skills.Name(standing.Skill)} Mastery Guild: rank counted as {Name(data, standing.RankMin)}, could be up to {Name(data, standing.RankMax)} ({standing.TasksUnknown} tasks use conditions not read yet: {string.Join(", ", standing.UnknownConditions)})");
        }
        AddThieving(data, set, state);
        return set;
    }

    /// <summary>
    /// Thieving: each location's distractions (when their requirements are met) and each recipe's heist
    /// bonuses (same), as templates filled with the location / recipe (ActiveThievingLocation/Recipe).
    /// </summary>
    private static void AddThieving(GameData data, ModifierSet set, Melvor.Core.Progress.PlayerState state)
    {
        foreach (var location in data.OfType("ThievingLocation"))
        {
            if (!location.Json.TryGetProperty("AvailableDistractions", out var ds) || ds.ValueKind != JsonValueKind.Array) continue;
            foreach (var did in ds.EnumerateArray().Select(x => x.GetString()).OfType<string>())
            {
                if (data.Get("ThievingDistraction", did) is not { } dist || !dist.Json.TryGetProperty("Bonuses", out var b)) continue;
                var met = dist.Json.TryGetProperty("Requirements", out var r) ? state.AllMet(r) : true;
                if (met == true)
                    set.Add(new ModifierSource("Distraction", $"{location.DisplayName}: {dist.DisplayName}"), b, 1,
                        new Dictionary<string, string> { ["Category"] = location.Id });
                else if (met is null)
                    set.Notes.Add($"Thieving distraction {dist.DisplayName} ({location.DisplayName}): requirement can't be checked yet, not counted");
            }
        }
        foreach (var recipe in data.OfType("ThievingRecipe"))
        {
            if (!recipe.Json.TryGetProperty("HeistBonuses", out var hs) || hs.ValueKind != JsonValueKind.Array) continue;
            foreach (var hid in hs.EnumerateArray().Select(x => x.GetString()).OfType<string>())
            {
                if (data.Get("ThievingHeistBonus", hid) is not { } heist || !heist.Json.TryGetProperty("Bonuses", out var b)) continue;
                var met = heist.Json.TryGetProperty("Requirements", out var r) ? state.AllMet(r) : true;
                if (met == true)
                    set.Add(new ModifierSource("Heist bonus", heist.DisplayName ?? hid), b, 1,
                        new Dictionary<string, string> { ["Recipe"] = recipe.Id });
                else if (met is null)
                    set.Notes.Add($"Heist bonus {heist.DisplayName}: requirement can't be checked yet, not counted");
            }
        }
    }

    /// <summary>The save's toolbelts with <paramref name="over"/> applied (null item = empty slot).</summary>
    public static Dictionary<string, Dictionary<string, (string Item, int Quantity)>> ApplyOverride(
        Dictionary<string, Dictionary<string, (string Item, int Quantity)>> toolbelts,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? over)
    {
        if (over is null) return toolbelts;
        foreach (var (entity, slots) in over)
        {
            if (!toolbelts.TryGetValue(entity, out var current)) toolbelts[entity] = current = new(StringComparer.Ordinal);
            foreach (var (slot, item) in slots)
                if (item is null) current.Remove(slot);
                else current[slot] = (item, current.TryGetValue(slot, out var had) && had.Item == item ? had.Quantity : 1);
        }
        return toolbelts;
    }

    private static string Name(GameData data, string? id) => id is null ? "?" : data.Get("MasteryGuildRank", id)?.DisplayName ?? Skills.Name(id);

    private static string RankName(GameData data, GameObject bonus) =>
        bonus.Json.TryGetProperty("Requirements", out var r) && r.GetArrayLength() > 0 && r[0].TryGetProperty("Data", out var d)
        && d.TryGetProperty("Rank", out var rank) && rank.GetString() is { } id ? Name(data, id) : bonus.DisplayName ?? bonus.Id;

    /// <summary>The skill's ranks in order up to and including <paramref name="rank"/>.</summary>
    private static HashSet<string> RanksUpTo(GameData data, string skill, string rank)
    {
        var ordered = data.Get(GameData.EntityConfigType, skill) is { } e && e.Json.TryGetProperty("MasteryGuildRanks", out var ranks)
            ? ranks.EnumerateArray().Select(x => x.TryGetProperty("Id", out var id) ? id.GetString() : x.GetString()).OfType<string>()
                .Select(id => data.Get("MasteryGuildRank", id)).OfType<GameObject>()
                .OrderBy(r => r.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0).Select(r => r.Id).ToList()
            : [];
        int at = ordered.IndexOf(rank);
        return at < 0 ? [] : ordered.Take(at + 1).ToHashSet(StringComparer.Ordinal);
    }

    private static JsonElement? Capability(GameObject item, string name) =>
        item.Json.TryGetProperty("Capabilities", out var caps) && caps.TryGetProperty(name, out var c) ? c : null;
}
