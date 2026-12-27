// SPDX-License-Identifier: MIT
using System.Text;
using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Core.Index;

/// <summary>
/// A reference found in the data: <see cref="SourceId"/> (of <see cref="SourceType"/>) mentions
/// <see cref="TargetId"/> at <see cref="Path"/>. Numbers next to the reference (Quantity, Chance, …)
/// are copied in. <see cref="WeightTotal"/> is the sum of Weight over the array the reference sits in.
/// </summary>
public sealed record RawEdge(
    string SourceType,
    string SourceId,
    string Path,
    string TargetId,
    IReadOnlyList<string> TargetTypes,
    double? Quantity,
    double? MinQuantity,
    double? MaxQuantity,
    double? Chance,
    double? Weight,
    double? WeightTotal,
    double? TableChance)
{
    /// <summary>Pattern key used by the role table: "SourceType|Path".</summary>
    public string Pattern => $"{SourceType}|{Path}";
}

/// <summary>Where a polymorphic type tag (e.g. "MelvorBase:Level") was found.</summary>
public sealed record TypeTagUse(string SourceType, string Path, string Tag);

/// <summary>
/// Layer 1 of the reverse index: walks every object generically and records every string that is
/// the id of another object. No per-type code. Paths collapse array indexes to "[]" and annotate
/// polymorphic blocks with their tag: <c>Requirements[]&lt;Level&gt;.Data.Component.Entity</c>.
/// </summary>
public static class EdgeDiscovery
{
    private static readonly string[] TagProperties = ["Type"];

    public static (List<RawEdge> Edges, List<TypeTagUse> Tags) Discover(GameData data)
    {
        var edges = new List<RawEdge>(70_000);
        var tags = new List<TypeTagUse>();
        foreach (var obj in data.AllObjects)
        {
            var w = new Walker(data, obj, edges, tags);
            w.Walk(obj.Json, new StringBuilder(), parent: default, weightTotal: null, tableChance: null, isRoot: true);
        }
        return (edges, tags);
    }

    private static bool LooksLikeId(string s)
    {
        int colon = s.IndexOf(':');
        if (colon <= 0 || colon == s.Length - 1 || s.IndexOf(':', colon + 1) >= 0) return false;
        foreach (char c in s)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == ':')) return false;
        return true;
    }

    private sealed class Walker(GameData data, GameObject obj, List<RawEdge> edges, List<TypeTagUse> tags)
    {
        public void Walk(JsonElement el, StringBuilder path, JsonElement parent, double? weightTotal, double? tableChance, bool isRoot = false)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    int baseLen = path.Length;
                    string? tag = TagOf(el);
                    if (tag is not null)
                    {
                        path.Append('<').Append(ShortTag(tag)).Append('>');
                        tags.Add(new TypeTagUse(obj.Type, path.ToString(), tag));
                    }
                    int afterTag = path.Length;
                    foreach (var p in el.EnumerateObject())
                    {
                        if (isRoot && p.Name == "Id") continue; // the object's own id
                        if (tag is not null && TagProperties.Contains(p.Name)) continue;
                        path.Length = afterTag;
                        if (path.Length > 0) path.Append('.');
                        // Keys can themselves be ids (e.g. "Capabilities": {"MelvorBase:Equipment": …}).
                        path.Append(p.Name);
                        if (LooksLikeId(p.Name) && data.IsObjectId(p.Name))
                            AddEdge(path.ToString(), p.Name, el, null, null);
                        // An array's owner may carry the chance for the whole table
                        // (Enemy.Drops.ItemTables[] = { Chance, Table[] }).
                        // Scalars and nested objects inherit the chance of the table entry they sit in.
                        double? chance = p.Value.ValueKind == JsonValueKind.Array ? Num(el, "Chance") : tableChance;
                        Walk(p.Value, path, el, weightTotal, chance);
                    }
                    path.Length = baseLen;
                    break;
                }
                case JsonValueKind.Array:
                {
                    int baseLen = path.Length;
                    path.Append("[]");
                    double? total = SumWeights(el);
                    foreach (var item in el.EnumerateArray())
                    {
                        path.Length = baseLen + 2;
                        Walk(item, path, el, total, total is null ? null : tableChance);
                    }
                    path.Length = baseLen;
                    break;
                }
                case JsonValueKind.String:
                {
                    string s = el.GetString()!;
                    if (LooksLikeId(s) && data.IsObjectId(s))
                        AddEdge(path.ToString(), s, parent, weightTotal, tableChance);
                    break;
                }
            }
        }

        private void AddEdge(string path, string target, JsonElement parent, double? weightTotal, double? tableChance)
        {
            if (target == obj.Id && path.Length == 0) return;
            var types = data.ById(target).Select(o => o.Type).ToList();
            bool hasParent = parent.ValueKind == JsonValueKind.Object;
            edges.Add(new RawEdge(obj.Type, obj.Id, path, target, types,
                // ItemUpgrade keeps its output amount next to UpgradedItem as QuantityPerUpgrade.
                hasParent ? Num(parent, "Quantity") ?? Num(parent, "QuantityPerUpgrade") : null,
                hasParent ? Num(parent, "MinQuantity") : null,
                hasParent ? Num(parent, "MaxQuantity") : null,
                hasParent ? Num(parent, "Chance") : null,
                hasParent ? Num(parent, "Weight") : null,
                weightTotal,
                tableChance));
        }

        private string? TagOf(JsonElement el)
        {
            foreach (var key in TagProperties)
                if (el.TryGetProperty(key, out var t) && t.ValueKind == JsonValueKind.String
                    && t.GetString() is { } s && LooksLikeId(s) && !data.IsObjectId(s))
                    return s;
            return null;
        }

        private static string ShortTag(string tag) => tag[(tag.IndexOf(':') + 1)..];

        private static double? Num(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        private static double? SumWeights(JsonElement array)
        {
            double sum = 0;
            bool any = false;
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("Weight", out var w) && w.ValueKind == JsonValueKind.Number)
                {
                    sum += w.GetDouble();
                    any = true;
                }
            }
            return any ? sum : null;
        }
    }
}
