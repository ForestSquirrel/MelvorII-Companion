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

    /// <summary>Edge source objects: prefer the exact type, fall back to any object with that id.</summary>
    private ObjectRefDto SourceRef(IndexEdge e) => Ref(e.SourceType, e.SourceId);

    private static string ShortId(string id) => id[(id.IndexOf(':') + 1)..];

    private long? Owned(string id) => save?.Current is null ? null : save.Bank.GetValueOrDefault(id);

    private bool? Found(string id) => save?.Current is null ? null : save.Found.Contains(id);

    private ObjectRefDto? SkillRef(IndexEdge e) =>
        _skills.SkillOf(e.SourceType, e.SourceId) is { } s ? new ObjectRefDto(s, "Skill", Skills.Name(s), Skills.Icon(s)) : null;

    private string? Requirement(IndexEdge e) =>
        data.Get(e.SourceType, e.SourceId) is { } src ? Skills.DescribeRequirements(src) : null;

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
            e.Chance, Requirement(e));
        return new ItemDetailDto(id, ItemType, i.DisplayName ?? ShortId(id), i.Icon, Category(i), SellsFor(i),
            Owned(id), Found(id), desc,
            index.SourcesOf(id).Select(Dto).ToList(),
            index.UsesOf(id).Select(Dto).ToList(),
            index.CycleGroupOf(id));
    }
}
