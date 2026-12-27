// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Index;

namespace Melvor.Core.Data;

/// <summary>
/// Where an action is found in the game, as breadcrumb paths:
/// "Combat › Green Mangroves › Mangrove Mantis", "Hunting › Bushlands › Wild Chicken",
/// "Shop › Slayer › Slayer General › Bone Ammo Supply". Enemies can live in several areas and
/// dungeons, so a source may have several paths.
/// </summary>
public sealed class Locations
{
    private readonly GameData _data;
    private readonly Skills _skills;
    /// <summary>Enemy id → combat areas and dungeons that contain it.</summary>
    private readonly Dictionary<string, List<GameObject>> _enemyAreas = new(StringComparer.Ordinal);

    // Fields that place an object inside a container, most specific last.
    private static readonly string[] ContainerFields = ["Location", "Category", "Subcategory"];

    public Locations(GameData data, ReverseIndex index, Skills skills)
    {
        _data = data;
        _skills = skills;
        foreach (var e in index.RawEdges)
        {
            bool area = e.SourceType == "CombatArea" && e.Path == "Enemies[]";
            bool dungeon = e.SourceType == "Dungeon" && e.Path == "Enemies[].Enemies[].Enemy";
            if (!area && !dungeon) continue;
            if (_data.Get(e.SourceType, e.SourceId) is not { } container) continue;
            if (!_enemyAreas.TryGetValue(e.TargetId, out var list)) _enemyAreas[e.TargetId] = list = [];
            if (!list.Contains(container)) list.Add(container);
        }
    }

    public IReadOnlyList<GameObject> AreasOf(string enemyId) =>
        _enemyAreas.TryGetValue(enemyId, out var l) ? l : [];

    /// <summary>
    /// Areas where killing the enemy rolls its own drops. Dungeons don't: Dungeon.EnemiesDropLoot is
    /// false in the game, and only the dungeon's Rewards are given on completion.
    /// </summary>
    public IReadOnlyList<GameObject> LootAreasOf(string enemyId) => AreasOf(enemyId).Where(a => a.Type != "Dungeon").ToList();

    /// <summary>Fought only inside dungeons, so its drop table never drops anything.</summary>
    public bool IsDungeonOnly(string enemyId) => AreasOf(enemyId) is { Count: > 0 } a && a.All(x => x.Type == "Dungeon");

    /// <summary>Why the game can't give items from this source, or null if it can.</summary>
    public string? UnavailableReason(string sourceType, string sourceId) =>
        _skills.IsUnregistered(sourceType, sourceId) ? "Not available in this game version: no skill registers this recipe"
        : _skills.IsUnsold(sourceType, sourceId) ? "Not sold in this game version: the shop doesn't list this purchase"
        : sourceType == "Enemy" && IsDungeonOnly(sourceId) ? "Only fought in dungeons, where enemies drop no loot (only the dungeon's completion reward)"
        : null;

    /// <summary>Breadcrumb paths for a source object (always at least one).</summary>
    public IReadOnlyList<IReadOnlyList<string>> PathsOf(string sourceType, string sourceId)
    {
        var source = _data.Get(sourceType, sourceId);
        string name = source?.DisplayName ?? Skills.Name(sourceId);
        string? group = _skills.GroupOf(sourceType, sourceId)?.Name;

        if (sourceType == "Enemy" && AreasOf(sourceId) is { Count: > 0 } areas)
        {
            // Prefer places where its loot actually drops.
            var loot = areas.Where(a => a.Type != "Dungeon").ToList();
            return (loot.Count > 0 ? loot : areas).Select(a => Prefix(group, a.DisplayName ?? Skills.Name(a.Id), name)).ToList();
        }
        if (sourceType == "ItemUpgrade")
        {
            string target = source is not null && source.Json.TryGetProperty("UpgradedItem", out var u) && u.GetString() is { } up
                ? _data.Get("Item", up)?.DisplayName ?? Skills.Name(up) : name;
            return [Prefix("Bank", $"Upgrade to {target}")]; // both happen in the bank in game
        }
        if (sourceType == "Item") return [Prefix("Bank", $"Open {name}")];

        var crumbs = new List<string>();
        if (source is not null) AddContainers(source.Json, crumbs, depth: 0);
        return [Prefix(group, [.. crumbs, name])];
    }

    /// <summary>Location / Category / Subcategory names, following a container's own Category upward.</summary>
    private void AddContainers(JsonElement obj, List<string> crumbs, int depth)
    {
        if (depth > 3) return;
        foreach (var field in ContainerFields)
        {
            if (!obj.TryGetProperty(field, out var v) || v.ValueKind != JsonValueKind.String || v.GetString() is not { } id) continue;
            var container = _data.ById(id).FirstOrDefault();
            if (container is null) continue;
            var parent = new List<string>();
            AddContainers(container.Json, parent, depth + 1);
            foreach (var p in parent) if (!crumbs.Contains(p)) crumbs.Add(p);
            string label = container.DisplayName ?? Skills.Name(id);
            if (!crumbs.Contains(label)) crumbs.Add(label);
        }
    }

    private static IReadOnlyList<string> Prefix(string? group, params string[] rest)
    {
        var list = new List<string>();
        if (group is not null) list.Add(group);
        // Avoid "Slayer › Slayer": skip a crumb equal to the previous one.
        foreach (var r in rest) if (list.Count == 0 || list[^1] != r) list.Add(r);
        return list;
    }
}
