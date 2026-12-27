// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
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
        AddSetBonuses(data, set, worn, "Equipment set");
    }

    private sealed record SetTier(string Name, string[] Items, int Need, JsonElement Bonuses);
    private static readonly ConditionalWeakTable<GameData, List<SetTier>> s_sets = new();

    private static List<SetTier> SetTiers(GameData data)
    {
        var result = new List<SetTier>();
        foreach (var set in data.OfType("EquipmentSetBonus"))
        {
            if (!set.Json.TryGetProperty("Items", out var items) || !set.Json.TryGetProperty("Bonuses", out var tiers)) continue;
            string[] ids = [.. items.EnumerateArray().Select(i => i.GetString()).OfType<string>()];
            foreach (var tier in tiers.EnumerateArray())
                if (tier.TryGetProperty("ItemCount", out var ic) && tier.TryGetProperty("Modifiers", out var mods))
                    result.Add(new SetTier($"{set.DisplayName} ({ic.GetInt32()} pieces)", ids, ic.GetInt32(), mods));
        }
        return result;
    }

    // EquipmentComponent and each ToolbeltComponent count their own equipped items independently.
    private static void AddSetBonuses(GameData data, ModifierSet set, IReadOnlySet<string> equipped, string source)
    {
        if (equipped.Count == 0) return;
        foreach (var tier in s_sets.GetValue(data, SetTiers))
        {
            if (equipped.Count < tier.Need) continue;
            int count = 0;
            foreach (string id in tier.Items) if (equipped.Contains(id)) count++;
            if (count >= tier.Need) set.Add(new ModifierSource(source, tier.Name), tier.Bonuses);
        }
    }

    public static ModifierSet Build(GameData data, SaveFile? save,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? toolbeltOverride = null,
        IReadOnlyDictionary<string, string>? wornOverride = null)
    {
        if (save is null)
        {
            var empty = new ModifierSet();
            empty.NotYetRead.AddRange(Pending);
            return empty;
        }
        var state = new Melvor.Core.Progress.PlayerState(save, data);
        var worn = wornOverride is not null ? wornOverride.Values.ToHashSet()
            : save.ReadEquipment()?.Slots.Where(s => s.ItemId is not null && !s.IsOccupied).Select(s => s.ItemId!).ToHashSet() ?? [];
        var toolbelts = ApplyOverride(save.ReadToolbelts(), toolbeltOverride)
            .Select(kv => (kv.Key, (IReadOnlyList<string>)kv.Value.Values.Select(v => v.Item).ToList())).ToList();
        return Build(data, new ModifierInputs(save.ReadExperience(), worn, toolbelts, save.ReadShopPurchases(), save.ReadUnlockedPets(),
            save.ReadAstrology(), save.ReadActiveBonfire(), new Melvor.Core.Progress.MasteryGuild(data).Read(save, state), state));
    }

    /// <summary>
    /// The player's modifiers from inputs already read: the save's (<see cref="Build(GameData, SaveFile?, IReadOnlyDictionary{string, IReadOnlyDictionary{string, string?}}?, IReadOnlyDictionary{string, string}?)"/>)
    /// or a world snapshot's. Sources are added in the order the inputs list them.
    /// </summary>
    public static ModifierSet Build(GameData data, ModifierInputs inputs)
    {
        var set = new ModifierSet();
        set.NotYetRead.AddRange(Pending);
        var xp = inputs.Xp;
        set.LevelOf = skill => ExperienceTable.SkillLevel(xp.GetValueOrDefault(skill));

        // Equipment: each worn item's bonuses, and set bonuses whose item count is reached.
        AddEquipment(data, set, inputs.Worn);

        // Toolbelts (tools, potions, catalysts) in every skill.
        foreach (var (entity, items) in inputs.Toolbelts)
        {
            foreach (var itemId in items)
                if (data.Get("Item", itemId) is { } item && Capability(item, "MelvorBase:Toolbelt") is { } tb && tb.TryGetProperty("Bonuses", out var b))
                    set.Add(new ModifierSource($"{Skills.Name(entity)} toolbelt", item.DisplayName ?? itemId), b);
            AddSetBonuses(data, set, items.ToHashSet(StringComparer.Ordinal), $"{Skills.Name(entity)} toolbelt set");
        }

        int loadoutEffects = set.CombatEffects.Count;

        // Shop purchases: bonuses × quantity bought (ShopComponent.AddOrUpdateBonusesFromPurchase).
        foreach (var (purchaseId, quantity) in inputs.ShopPurchases)
            if (quantity > 0 && data.Get("ShopPurchase", purchaseId) is { } p
                && p.Json.TryGetProperty("Provides", out var prov) && prov.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                set.Add(new ModifierSource("Shop", quantity > 1 ? $"{p.DisplayName} ×{quantity}" : p.DisplayName ?? purchaseId), b, quantity);

        // Pets (PetsComponent: unlocked pets' bonuses).
        foreach (var petId in inputs.Pets)
            if (data.Get("Pet", petId) is { } pet && pet.Json.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                set.Add(new ModifierSource("Pet", pet.DisplayName ?? petId), b);

        // Astrology: unlocked minor + major nodes, and PerMinorNodeBonuses × minor nodes unlocked.
        foreach (var (constellationId, nodes) in inputs.Astrology)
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
        if (inputs.Bonfire is { } bonfireId && data.Get("FiremakingBonfire", bonfireId) is { } bonfire
            && bonfire.Json.TryGetProperty("Bonuses", out var bb))
        {
            set.Add(new ModifierSource("Bonfire", bonfire.DisplayName ?? bonfireId), bb);
            if (bb.TryGetProperty("Global", out var gl) && gl.EnumerateArray().Any(g => g.TryGetProperty("Value", out var v) && v.GetDouble() >= 1))
                set.Notes.Add($"The {bonfire.DisplayName} bonfire's data gives a global XP bonus of 100%+ (other bonfires give 1–5%); counted as the game data says.");
        }

        // Mastery Guild: bonuses of every rank reached (and thieving's requirement-gated bonuses). (lower bound when some tasks can't be checked).
        set.Guild = inputs.Guild;
        foreach (var standing in inputs.Guild)
        {
            if (standing.RankMin is null) continue;
            foreach (var bonus in GuildBonuses(data, standing.Skill, standing.RankMin))
                set.Add(bonus.Source, bonus.Bonuses);
            if (standing.RankMin != standing.RankMax)
                set.Notes.Add($"{Skills.Name(standing.Skill)} Mastery Guild: rank counted as {Name(data, standing.RankMin)}, could be up to {Name(data, standing.RankMax)} ({standing.TasksUnknown} tasks use conditions not read yet: {string.Join(", ", standing.UnknownConditions)})");
        }
        AddThieving(data, set, inputs.State);
        // Each combat trigger rolls in registration order. A candidate is equipped on top of
        // the character's bonuses. Reopening it in the simulator must give the same seeded run.
        set.RegisterLoadoutEffectsLast(loadoutEffects);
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

    // Plans can take hundreds of steps through the same Guild ranks. Cache the
    // matching definitions in package order. Level scaling and conditions are
    // still evaluated against the current character on every build.
    private sealed record GuildBonus(ModifierSource Source, JsonElement Bonuses);
    private static readonly ConditionalWeakTable<GameData, ConcurrentDictionary<(int Packages, string Skill, string Rank), GuildBonus[]>> s_guilds = new();

    private static GuildBonus[] GuildBonuses(GameData data, string skill, string rank) =>
        s_guilds.GetValue(data, static _ => new()).GetOrAdd((data.Namespaces.Count, skill, rank), static (key, game) =>
        {
            var reached = RanksUpTo(game, key.Skill, key.Rank);
            var result = new List<GuildBonus>();
            foreach (var bonus in game.OfType("MasteryGuildBonus"))
            {
                if (!bonus.Json.TryGetProperty("Requirements", out var reqs) || reqs.ValueKind != JsonValueKind.Array) continue;
                bool met = reqs.GetArrayLength() > 0 && reqs.EnumerateArray().All(r =>
                    r.TryGetProperty("Data", out var rd) && rd.TryGetProperty("Rank", out var rank) && rank.GetString() is { } id && reached.Contains(id));
                if (met && bonus.Json.TryGetProperty("Rewards", out var rw) && rw.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                    result.Add(new(new ModifierSource($"{Skills.Name(key.Skill)} Mastery Guild", RankName(game, bonus)), b));
            }
            return [.. result];
        }, data);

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

/// <summary>
/// What <see cref="PlayerModifiers.Build(GameData, ModifierInputs)"/> reads: skill XP, worn items (not the slots an
/// item spills into), each skill's toolbelt items, shop purchases, pets, astrology, the lit bonfire, Mastery Guild
/// standings, and the player (for requirement-gated Thieving bonuses).
/// </summary>
public sealed record ModifierInputs(
    IReadOnlyDictionary<string, double> Xp,
    IReadOnlySet<string> Worn,
    IReadOnlyList<(string Entity, IReadOnlyList<string> Items)> Toolbelts,
    IReadOnlyDictionary<string, int> ShopPurchases,
    IReadOnlySet<string> Pets,
    IReadOnlyDictionary<string, ConstellationNodes> Astrology,
    string? Bonfire,
    IReadOnlyList<Melvor.Core.Progress.GuildStanding> Guild,
    Melvor.Core.Progress.PlayerState State);
