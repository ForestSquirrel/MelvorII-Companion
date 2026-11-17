using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;

namespace Melvor.Host;

/// <summary>Shapes Core data + save state into the API models.</summary>
internal sealed class ItemView(GameData data, ReverseIndex index, SaveWatcher? save)
{
    private readonly Skills _skills = new(data, index);

    private const string ItemType = "Item";

    public ObjectRefDto Ref(string type, string id)
    {
        var o = data.Get(type, id);
        return new ObjectRefDto(id, type, o?.DisplayName ?? ShortId(id), o?.Icon);
    }

    /// <summary>
    /// Edge source objects. Upgrades have no name of their own in the data: they show as
    /// "Upgrade to …" with the upgraded item's icon.
    /// </summary>
    private ObjectRefDto SourceRef(IndexEdge e)
    {
        var r = Ref(e.SourceType, e.SourceId);
        if (e.SourceType == "ItemUpgrade" && data.Get("ItemUpgrade", e.SourceId) is { } up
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
        var list = index.InputsOf(e.SourceType, e.SourceId)
            .Where(i => i.TargetType is ItemType or "Currency")
            .Select(i => new InputDto(Ref(i.TargetType!, i.TargetId), i.Quantity ?? i.MinQuantity, CostName(i.Cost)))
            .ToList();
        if (e.SourceType == ItemType && e.Path.Contains("Openable", StringComparison.Ordinal))
            list.Insert(0, new InputDto(Ref(ItemType, e.SourceId), 1, CostName(CostKind.PerAction)));
        return list.Count == 0 ? null : list;
    }

    private string? Unavailable(IndexEdge e) => _skills.IsUnregistered(e.SourceType, e.SourceId)
        ? "Not available in this game version: no skill registers this recipe"
        : null;

    private static string ShortId(string id) => id[(id.IndexOf(':') + 1)..];

    private long? Owned(string id) => save?.Current is null ? null : save.Bank.GetValueOrDefault(id);

    private bool? Found(string id) => save?.Current is null ? null : save.Found.Contains(id);

    private ObjectRefDto? SkillRef(IndexEdge e) =>
        _skills.GroupOf(e.SourceType, e.SourceId) is { } g ? new ObjectRefDto(g.Id, "Skill", g.Name, g.Icon) : null;

    private string? Requirement(IndexEdge e) =>
        data.Get(e.SourceType, e.SourceId) is { } src ? _skills.DescribeRequirements(src) : null;

    private static string Category(GameObject item)
    {
        if (item.Json.TryGetProperty("BankTags", out var tags) && tags.ValueKind == JsonValueKind.Array)
            foreach (var t in tags.EnumerateArray())
                if (t.TryGetProperty("BankTag", out var tag) && tag.GetString() is { } s)
                    return ShortId(s);
        return "Other";
    }

    private PriceDto? SellsFor(GameObject item)
    {
        if (!item.Json.TryGetProperty("SellsFor", out var p) || p.ValueKind != JsonValueKind.Object) return null;
        if (!p.TryGetProperty("Currency", out var c) || c.GetString() is not { } cur) return null;
        double amount = p.TryGetProperty("Quantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetDouble()
            : p.TryGetProperty("Amount", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetDouble() : 0;
        return new PriceDto(Ref("Currency", cur), amount);
    }

    private static string CostName(CostKind c) => c switch
    {
        CostKind.OneTime => "oneTime",
        CostKind.Upkeep => "upkeep",
        _ => "perAction",
    };

    /// <summary>Acquisition tree for an item, using the synced bank unless <paramref name="useBank"/> is false.</summary>
    public TreeNodeDto? Tree(string id, double quantity, int alternatives, int depth, bool useBank)
    {
        if (data.Get(ItemType, id) is null) return null;
        var root = AcquisitionTree.Build(index, id, quantity, new TreeOptions
        {
            MaxAlternatives = Math.Clamp(alternatives, 1, 12),
            MaxDepth = Math.Clamp(depth, 1, 12),
            Owned = useBank && save?.Current is not null ? save.Bank : null,
            IsUnavailable = _skills.IsUnregistered,
        });
        return ToDto(root);
    }

    private TreeNodeDto ToDto(TreeNode n)
    {
        var children = n.Children.Count == 0 ? null : n.Children.Select(ToDto).ToList();
        return n.Kind switch
        {
            TreeNodeKind.Item => new("item", n.Key, Ref(n.Type, n.Id), n.Quantity, n.Owned, n.Satisfied ? true : null,
                n.Cost == CostKind.PerAction ? null : CostName(n.Cost), null, null, null, null, null, null, null, children),
            TreeNodeKind.Action => new("action", n.Key, SourceRef(n.Via!), null, null, null, null,
                SkillRef(n.Via!), Requirement(n.Via!), n.Times, n.Approximate ? true : null, n.Once ? true : null, null, null, children),
            TreeNodeKind.Cycle => new("cycle", n.Key, Ref(n.Type, n.Id), n.Quantity, null, null, null, null, null, null, null, null, null, null, null),
            TreeNodeKind.SeeAbove => new("seeAbove", n.Key, Ref(n.Type, n.Id), n.Quantity, null, null, null, null, null, null, null, null, null, null, null),
            _ => new("more", n.Key, null, null, null, null, null, null, null, null, null, null, n.Hidden, n.Reason, null),
        };
    }

    public IReadOnlyList<ItemSummaryDto> Items() => data.OfType(ItemType)
        .Select(i => new ItemSummaryDto(i.Id, ItemType, i.DisplayName ?? ShortId(i.Id), i.Icon, Category(i),
            SellsFor(i), Owned(i.Id), Found(i.Id)))
        .ToList();

    public ItemDetailDto? Detail(string id)
    {
        var i = data.Get(ItemType, id);
        if (i is null) return null;
        string? desc = i.Json.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        var target = Ref(ItemType, id);
        IndexEdgeDto Dto(IndexEdge e) => new(e.Role.ToString().ToLowerInvariant(), SourceRef(e), target, SkillRef(e),
            e.Quantity ?? e.MinQuantity,
            e.Quantity is null && e.MaxQuantity is { } max && max != e.MinQuantity ? max : null,
            e.Chance, Requirement(e), e.Role.IsSource() ? Inputs(e) : null, Unavailable(e));
        return new ItemDetailDto(id, ItemType, i.DisplayName ?? ShortId(id), i.Icon, Category(i), SellsFor(i),
            Owned(id), Found(id), desc,
            index.SourcesOf(id).Select(Dto).OrderBy(d => d.Unavailable is not null).ToList(),
            index.UsesOf(id).Select(Dto).ToList(),
            index.CycleGroupOf(id));
    }
}
