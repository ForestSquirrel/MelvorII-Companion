using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;

namespace Melvor.Host;

/// <summary>Shapes Core data + save state into the item API models.</summary>
internal sealed class ItemView(Lookups lk, SaveWatcher? save)
{
    private const string ItemType = "Item";
    private GameData Data => lk.Data;
    private ReverseIndex Index => lk.Index;
    private Skills Skills => lk.Skills;

    public ObjectRefDto Ref(string type, string id) => lk.Ref(type, id);

    /// <summary>
    /// Edge source objects. Upgrades have no name of their own in the data: they show as
    /// "Upgrade to …" with the upgraded item's icon.
    /// </summary>
    public ObjectRefDto SourceRef(string sourceType, string sourceId)
    {
        var r = Ref(sourceType, sourceId);
        if (sourceType == "ItemUpgrade" && Data.Get("ItemUpgrade", sourceId) is { } up
            && up.Json.TryGetProperty("UpgradedItem", out var u) && u.GetString() is { } upgraded)
        {
            var item = Ref(ItemType, upgraded);
            r = r with { Name = $"Upgrade to {item.Name}", Icon = item.Icon };
        }
        return r;
    }

    /// <summary>What one action of the source consumes; opening an item consumes the item itself.</summary>
    private IReadOnlyList<InputDto>? Inputs(IndexEdge e)
    {
        var list = Index.InputsOf(e.SourceType, e.SourceId)
            .Where(i => i.TargetType is ItemType or "Currency")
            .Select(i => new InputDto(Ref(i.TargetType!, i.TargetId), i.Quantity ?? i.MinQuantity, CostName(i.Cost)))
            .ToList();
        if (e.SourceType == ItemType && e.Path.Contains("Openable", StringComparison.Ordinal))
            list.Insert(0, new InputDto(Ref(ItemType, e.SourceId), 1, CostName(CostKind.PerAction)));
        return list.Count == 0 ? null : list;
    }

    private string? Unavailable(IndexEdge e) => lk.Locations.UnavailableReason(e.SourceType, e.SourceId);

    /// <summary>Ctrl+click target for items; enemies/areas are opened by their own type in the UI.</summary>
    private string? Jump(IndexEdge e) => e.SourceType switch
    {
        ItemType => e.SourceId,
        "Enemy" or "Dungeon" or "CombatArea" => null,
        _ => Index.MainOutputOf(e.SourceType, e.SourceId),
    };

    private Dictionary<string, List<string>>? _sourceGroups;

    /// <summary>
    /// Item → acquisition groups (skill / Combat / Bank / Shop / Quests), from available sources only,
    /// ordered like the tree ranks ways (crafted first, then rewards, then drops).
    /// </summary>
    private IReadOnlyList<string> SourceGroups(string itemId)
    {
        _sourceGroups ??= Data.OfType(ItemType).ToDictionary(i => i.Id, i => Index.SourcesOf(i.Id)
            .Where(e => lk.Locations.UnavailableReason(e.SourceType, e.SourceId) is null)
            .OrderBy(e => e.Role)
            .Select(e => Skills.GroupOf(e.SourceType, e.SourceId)?.Name)
            .OfType<string>().Distinct().ToList());
        return _sourceGroups.TryGetValue(itemId, out var g) ? g : [];
    }

    private long? Owned(string id) => save?.Current is null ? null : save.Bank.GetValueOrDefault(id);

    private bool? Found(string id) => save?.Current is null ? null : save.Found.Contains(id);

    public ObjectRefDto? GroupRef(string sourceType, string sourceId) =>
        Skills.GroupOf(sourceType, sourceId) is { } g ? new ObjectRefDto(g.Id, "Skill", g.Name, g.Icon) : null;

    public string? Requirement(string sourceType, string sourceId) =>
        Data.Get(sourceType, sourceId) is { } src ? Skills.DescribeRequirements(src) : null;

    private static List<string> Tags(GameObject item)
    {
        var list = new List<string>();
        if (item.Json.TryGetProperty("BankTags", out var tags) && tags.ValueKind == JsonValueKind.Array)
            foreach (var t in tags.EnumerateArray())
                if (t.TryGetProperty("BankTag", out var tag) && tag.GetString() is { } s && !list.Contains(Skills.Name(s)))
                    list.Add(Skills.Name(s));
        return list;
    }

    private static string Category(GameObject item) => Tags(item).FirstOrDefault() ?? "Other";

    /// <summary>Acquisition groups with item counts and icons, for the filter chips.</summary>
    public IReadOnlyList<TagDto> AllTags()
    {
        var icons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in Index.Edges.Where(e => e.TargetType == ItemType && e.Role.IsSource()))
            if (Skills.GroupOf(e.SourceType, e.SourceId) is { } g) icons.TryAdd(g.Name, g.Icon);
        return Data.OfType(ItemType).SelectMany(i => SourceGroups(i.Id)).GroupBy(t => t)
            .Select(g => new TagDto(g.Key, g.Key, icons.GetValueOrDefault(g.Key, $"Assets/Icons/{g.Key}.png"), g.Count()))
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    private PriceDto? SellsFor(GameObject item)
    {
        if (!item.Json.TryGetProperty("SellsFor", out var p) || p.ValueKind != JsonValueKind.Object) return null;
        if (!p.TryGetProperty("Currency", out var c) || c.GetString() is not { } cur) return null;
        double amount = p.TryGetProperty("Quantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetDouble() : 0;
        return new PriceDto(Ref("Currency", cur), amount);
    }

    public static string CostName(CostKind c) => c switch
    {
        CostKind.OneTime => "oneTime",
        CostKind.Upkeep => "upkeep",
        CostKind.Automation => "automation",
        _ => "perAction",
    };

    public ItemSummaryDto Summary(GameObject i) =>
        new(i.Id, ItemType, i.DisplayName ?? Skills.Name(i.Id), i.Icon, Category(i), SellsFor(i), Owned(i.Id), Found(i.Id), Tags(i), SourceGroups(i.Id));

    public IReadOnlyList<ItemSummaryDto> Items() => Data.OfType(ItemType).Select(Summary).ToList();

    public ItemDetailDto? Detail(string id)
    {
        var i = Data.Get(ItemType, id);
        if (i is null) return null;
        string? desc = i.Json.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        var target = Ref(ItemType, id);
        IndexEdgeDto Dto(IndexEdge e) => new(e.Role.ToString().ToLowerInvariant(), SourceRef(e.SourceType, e.SourceId), target,
            GroupRef(e.SourceType, e.SourceId),
            e.Quantity ?? e.MinQuantity,
            e.Quantity is null && e.MaxQuantity is { } max && max != e.MinQuantity ? max : null,
            e.Chance, Requirement(e.SourceType, e.SourceId), e.Role.IsSource() ? Inputs(e) : null, Unavailable(e),
            lk.LocationsOf(e.SourceType, e.SourceId), Jump(e));
        var s = Summary(i);
        return new ItemDetailDto(id, ItemType, s.Name, s.Icon, s.Category, s.SellsFor, s.Owned, s.Found, Lookups.PlainText(desc),
            Index.SourcesOf(id).Select(Dto).OrderBy(x => x.Unavailable is not null).ToList(),
            Index.UsesOf(id).Select(Dto).ToList(),
            Index.CycleGroupOf(id),
            Equipment(i),
            Contents(id));
    }

    /// <summary>
    /// What opening the item gives. ItemOpeningComponent: per opening, one roll on the weighted
    /// DropTable plus every AlwaysDrops entry (the index's chance is weight ÷ total).
    /// </summary>
    private IReadOnlyList<DropDto>? Contents(string id)
    {
        var list = Index.Outgoing(id)
            .Where(e => e.SourceType == ItemType && e.Role.IsSource() && e.Path.Contains("Openable", StringComparison.Ordinal))
            .Select(e => new DropDto(Ref(e.TargetType!, e.TargetId), e.Quantity ?? e.MinQuantity, e.Quantity is null ? e.MaxQuantity : null,
                e.Chance, e.Path.Contains("AlwaysDrops", StringComparison.Ordinal)))
            .OrderByDescending(d => d.Fixed).ThenByDescending(d => d.Chance ?? 1).ToList();
        return list.Count == 0 ? null : list;
    }

    /// <summary>Equipment capability: slot, requirement to equip, stats, effects, special attacks.</summary>
    public EquipmentDto? Equipment(GameObject item)
    {
        if (!item.Json.TryGetProperty("Capabilities", out var caps) || !caps.TryGetProperty("MelvorBase:Equipment", out var eq))
            return null;
        string slot = eq.TryGetProperty("Type", out var t) && t.GetString() is { } st ? st : "";
        var occupies = eq.TryGetProperty("OccupiesSlots", out var os) && os.ValueKind == JsonValueKind.Array
            ? os.EnumerateArray().Select(x => x.GetString()!).Where(x => x is not null).ToList() : [];
        var stats = eq.TryGetProperty("Stats", out var sb) ? lk.Stats(sb) : [];
        var effects = eq.TryGetProperty("Bonuses", out var b) ? lk.Lines(b) : [];
        var attacks = eq.TryGetProperty("Attacks", out var at) && at.ValueKind == JsonValueKind.Array
            ? at.EnumerateArray().Select(a => Attack(a)).Where(a => a is not null).Select(a => a!).ToList() : [];
        string? ammo = eq.TryGetProperty("AmmoType", out var am) && am.GetString() is { } ammoId ? lk.NameOf(ammoId) : null;
        // Requirements to equip live on the capability itself.
        var reqHolder = new GameObject(item.Id, "EquipmentCapability", eq);
        return new EquipmentDto(slot, slot.Length > 0 ? lk.NameOf("EquipmentType", slot) : "", occupies.Select(o => lk.NameOf("EquipmentSlot", o)).ToList(),
            Skills.DescribeRequirements(reqHolder), stats, effects, attacks, ammo);
    }

    /// <summary>{ "Attack": id, "Chance": p } → name, chance, hits and on-hit effects.</summary>
    public AttackDto? Attack(JsonElement entry)
    {
        if (!entry.TryGetProperty("Attack", out var idEl) || idEl.GetString() is not { } id) return null;
        double? chance = entry.TryGetProperty("Chance", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null;
        var attack = Data.Get("Attack", id);
        var lines = new List<EffectLineDto>();
        if (attack is not null)
        {
            if (attack.Json.TryGetProperty("Hits", out var hits) && hits.ValueKind == JsonValueKind.Array)
                foreach (var h in hits.EnumerateArray())
                {
                    int count = h.TryGetProperty("Count", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 1;
                    double pct = h.TryGetProperty("Damage", out var dmg) && dmg.ValueKind == JsonValueKind.Array && dmg.GetArrayLength() > 0
                        && dmg[0].TryGetProperty("Formula", out var f) && f.TryGetProperty("Data", out var fd)
                        && fd.TryGetProperty("Percent", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 1;
                    lines.Add(new($"{count} hit{(count == 1 ? "" : "s")} × {pct * 100:0.##}% damage", []));
                }
            foreach (var key in new[] { "PreHitEffects", "OnHitEffects" })
                if (attack.Json.TryGetProperty(key, out var effs) && effs.ValueKind == JsonValueKind.Array)
                    foreach (var e in effs.EnumerateArray())
                    {
                        var l = Lookups.Line(lk.Effects.CombatEffectLine(e));
                        lines.Add(l with { Text = (key == "PreHitEffects" ? "Before hitting: " : "On hit: ") + l.Text });
                    }
        }
        return new AttackDto(id, attack?.DisplayName ?? Skills.Name(id), chance, lines);
    }

    /// <summary>Acquisition tree for an item, using the synced bank unless <paramref name="useBank"/> is false.</summary>
    public TreeNodeDto? Tree(string id, double quantity, int alternatives, int depth, bool useBank, bool quests, bool automation, bool group)
    {
        if (Data.Get(ItemType, id) is null) return null;
        var root = AcquisitionTree.Build(Index, id, quantity, new TreeOptions
        {
            MaxAlternatives = Math.Clamp(alternatives, 1, 12),
            MaxDepth = Math.Clamp(depth, 1, 12),
            // Bank shown on every node; the tree always asks for the full amount (no pruning).
            Owned = save?.Current is not null ? save.Bank : null,
            PruneOwned = false,
            IsUnavailable = (t, sid) => lk.Locations.UnavailableReason(t, sid) is not null,
            IncludeQuests = quests,
            IncludeAutomation = automation,
            GroupOf = group ? (t, sid) => Skills.GroupOf(t, sid)?.Id : null,
        });
        return ToDto(root, id);
    }

    private TreeNodeDto ToDto(TreeNode n, string parentItem)
    {
        string childParent = n.Kind == TreeNodeKind.Item ? n.Id : parentItem;
        var children = n.Children.Count == 0 ? null : n.Children.Select(c => ToDto(c, childParent)).ToList();
        IReadOnlyList<string>? Loc(TreeNode a) => a.Via is { } v ? lk.LocationsOf(v.SourceType, v.SourceId).FirstOrDefault() : null;
        return n.Kind switch
        {
            TreeNodeKind.Item => new("item", n.Key, Ref(n.Type, n.Id), n.Quantity, n.Owned, n.Satisfied ? true : null,
                n.Cost == CostKind.PerAction ? null : CostName(n.Cost), null, null, null, null, null, null, null, children, null, null),
            TreeNodeKind.Action or TreeNodeKind.Group => new(n.Kind == TreeNodeKind.Group ? "group" : "action", n.Key,
                SourceRef(n.Via!.SourceType, n.Via.SourceId), null, null, null, null,
                GroupRef(n.Via.SourceType, n.Via.SourceId), Requirement(n.Via.SourceType, n.Via.SourceId),
                n.Times, n.Approximate ? true : null, n.Once ? true : null,
                n.Kind == TreeNodeKind.Group ? n.Hidden : null, null, children, Loc(n), parentItem),
            TreeNodeKind.Cycle => new("cycle", n.Key, Ref(n.Type, n.Id), n.Quantity, n.Owned, n.Satisfied ? true : null, null, null, null, null, null, null, null, null, null, null, null),
            TreeNodeKind.SeeAbove => new("seeAbove", n.Key, Ref(n.Type, n.Id), n.Quantity, n.Owned, n.Satisfied ? true : null, null, null, null, null, null, null, null, null, null, null, null),
            _ => new("more", n.Key, null, null, null, null, null, null, null, null, null, null, n.Hidden, n.Reason, null, null, parentItem),
        };
    }
}
