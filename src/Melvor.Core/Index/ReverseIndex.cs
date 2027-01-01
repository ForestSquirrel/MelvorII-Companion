// SPDX-License-Identifier: MIT
using Melvor.Core.Data;

namespace Melvor.Core.Index;

public enum EdgeRole
{
    /// <summary>Pattern not in <see cref="RoleTable"/> yet. Tests fail if any of these point at an Item.</summary>
    Unclassified,
    /// <summary>Source action makes the target (recipe product).</summary>
    Produces,
    /// <summary>Source gives the target with a chance (enemy/chest/thieving/drop table).</summary>
    Drops,
    /// <summary>Source gives the target as a fixed reward (quest, task, purchase grant).</summary>
    Rewards,
    /// <summary>Source action uses up the target (recipe ingredient, shop cost).</summary>
    Consumes,
    /// <summary>Source needs the target present but doesn't consume it (tool, equipped, unlock).</summary>
    Requires,
    /// <summary>Known, deliberately ignored link (display/category/back-reference).</summary>
    Reference,
}

public static class EdgeRoles
{
    /// <summary>Roles where the target is obtained: shows under "how to get it".</summary>
    public static bool IsSource(this EdgeRole r) => r is EdgeRole.Produces or EdgeRole.Drops or EdgeRole.Rewards;

    /// <summary>Roles where the target is spent or needed: shows under "used in".</summary>
    public static bool IsUse(this EdgeRole r) => r is EdgeRole.Consumes or EdgeRole.Requires;
}

/// <summary>A classified edge. <see cref="Chance"/> is in [0,1]; weights are converted when the array has a total.</summary>
public sealed record IndexEdge(
    EdgeRole Role,
    string SourceType,
    string SourceId,
    string TargetId,
    /// <summary>From the role table; null when unclassified (then see RawEdge.TargetTypes).</summary>
    string? TargetType,
    /// <summary>For consumed inputs: per action, one-time or upkeep.</summary>
    CostKind Cost,
    string Path,
    double? Quantity,
    double? MinQuantity,
    double? MaxQuantity,
    double? Chance)
{
    public override string ToString()
    {
        string q = Quantity is { } x ? $" x{x}" : MinQuantity is { } a ? $" x{a}-{MaxQuantity}" : "";
        string c = Chance is { } p ? $" @{p:P2}" : "";
        return $"{Role,-9} {SourceType}:{SourceId} -> {TargetId}{q}{c}   [{Path}]";
    }
}

/// <summary>
/// Reverse index over all game data (PLAN.md "Core: reverse index"). Built from
/// <see cref="EdgeDiscovery"/> (generic) + <see cref="RoleTable"/> (explicit semantics).
/// Flat maps only: no recursion while building. Production cycles are precomputed with Tarjan's
/// algorithm so tree expansion can mark them instead of recursing forever.
/// </summary>
public sealed class ReverseIndex
{
    public IReadOnlyList<IndexEdge> Edges { get; }
    public IReadOnlyList<RawEdge> RawEdges { get; }
    public IReadOnlyList<TypeTagUse> TypeTags { get; }
    /// <summary>Strongly connected components (size &gt; 1, or self-loops) of the item production graph.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Cycles { get; }

    private readonly Dictionary<string, List<IndexEdge>> _incoming;
    private readonly Dictionary<string, List<IndexEdge>> _outgoing;
    private readonly Dictionary<string, int> _cycleGroup;
    private readonly HashSet<string> _itemIds;
    private readonly List<IReadOnlyList<string>> _rawTargetTypes;

    private ReverseIndex(List<IndexEdge> edges, List<RawEdge> raw, List<TypeTagUse> tags, HashSet<string> itemIds)
    {
        Edges = edges;
        RawEdges = raw;
        TypeTags = tags;
        _itemIds = itemIds;
        _incoming = edges.GroupBy(e => e.TargetId).ToDictionary(g => g.Key, g => g.ToList());
        _rawTargetTypes = raw.Select(r => r.TargetTypes).ToList();
        _outgoing = edges.GroupBy(e => e.SourceId).ToDictionary(g => g.Key, g => g.ToList());
        (Cycles, _cycleGroup) = FindProductionCycles(edges, itemIds);
    }

    public static ReverseIndex Build(GameData data, RoleTable? roles = null)
    {
        var (raw, tags) = EdgeDiscovery.Discover(data);
        return FromDiscovery(data, raw, tags, roles);
    }

    /// <summary>Reuse the raw reference walk while applying the current classification rules.</summary>
    public static ReverseIndex FromDiscovery(GameData data, List<RawEdge> raw, List<TypeTagUse> tags, RoleTable? roles = null)
    {
        roles ??= RoleTable.Default;
        var itemIds = data.OfType("Item").Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        var edges = new List<IndexEdge>(raw.Count);
        foreach (var r in raw)
        {
            double? chance = r.Chance;
            if (r.Weight is { } w && r.WeightTotal is { } t && t > 0)
                chance = (r.TableChance ?? 1) * (w / t);
            var entry = roles.Lookup(r.Pattern);
            edges.Add(new IndexEdge(entry?.Role ?? EdgeRole.Unclassified, r.SourceType, r.SourceId, r.TargetId,
                entry?.TargetType, entry?.Cost ?? CostKind.PerAction, r.Path, r.Quantity, r.MinQuantity, r.MaxQuantity, chance));
        }
        return new ReverseIndex(edges, raw, tags, itemIds);
    }

    public IReadOnlyList<IndexEdge> Incoming(string id) => _incoming.TryGetValue(id, out var l) ? l : [];
    public IReadOnlyList<IndexEdge> Outgoing(string id) => _outgoing.TryGetValue(id, out var l) ? l : [];

    /// <summary>"How do I get it": edges that obtain <paramref name="itemId"/>.</summary>
    public IEnumerable<IndexEdge> SourcesOf(string itemId) => Incoming(itemId).Where(e => e.TargetType == "Item" && e.Role.IsSource());

    /// <summary>"Used in": edges that consume or need <paramref name="itemId"/>.</summary>
    public IEnumerable<IndexEdge> UsesOf(string itemId) => Incoming(itemId).Where(e => e.TargetType == "Item" && e.Role.IsUse());

    /// <summary>
    /// What one action consumes (items and currencies). Ids repeat across types, so the source
    /// type is part of the key.
    /// </summary>
    public IEnumerable<IndexEdge> InputsOf(string sourceType, string sourceId) =>
        Outgoing(sourceId).Where(e => e.SourceType == sourceType && e.Role == EdgeRole.Consumes);

    /// <summary>The item an action mainly yields (first produced/rewarded/dropped item), for "jump to".</summary>
    public string? MainOutputOf(string sourceType, string sourceId) =>
        Outgoing(sourceId).Where(e => e.SourceType == sourceType && e.TargetType == "Item" && e.Role.IsSource())
            .OrderBy(e => e.Role).Select(e => e.TargetId).FirstOrDefault();

    public int? CycleGroupOf(string itemId) => _cycleGroup.TryGetValue(itemId, out var g) ? g : null;

    /// <summary>Distinct unclassified patterns whose target can be an object of <paramref name="targetType"/>.</summary>
    public IReadOnlyList<string> UnclassifiedPatterns(string targetType) => Edges
        .Where((e, i) => e.Role == EdgeRole.Unclassified && _rawTargetTypes[i].Contains(targetType))
        .Select(e => $"{e.SourceType}|{e.Path}")
        .Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>Types whose patterns must all be classified (tests enforce it).</summary>
    public static readonly string[] IndexedTypes = ["Item", "Currency"];

    public IReadOnlyList<string> UnclassifiedItemPatterns() => UnclassifiedPatterns("Item");

    /// <summary>
    /// Item graph: for each source object, every item it consumes points to every item it produces/
    /// drops/rewards. SCCs of that graph are production cycles.
    /// </summary>
    private static (List<IReadOnlyList<string>>, Dictionary<string, int>) FindProductionCycles(
        List<IndexEdge> edges, HashSet<string> itemIds)
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var g in edges.Where(e => e.TargetType == "Item").GroupBy(e => (e.SourceType, e.SourceId)))
        {
            var inputs = g.Where(e => e.Role == EdgeRole.Consumes && e.Cost == CostKind.PerAction).Select(e => e.TargetId).Distinct().ToList();
            var outputs = g.Where(e => e.Role.IsSource()).Select(e => e.TargetId).Distinct().ToList();
            foreach (var i in inputs)
            {
                if (!graph.TryGetValue(i, out var set)) graph[i] = set = new(StringComparer.Ordinal);
                set.UnionWith(outputs);
            }
        }
        var sccs = Tarjan(graph);
        var cycles = sccs.Where(c => c.Count > 1 || (graph.TryGetValue(c[0], out var s) && s.Contains(c[0])))
            .Select(c => (IReadOnlyList<string>)c.Order(StringComparer.Ordinal).ToList())
            .OrderByDescending(c => c.Count).ThenBy(c => c[0], StringComparer.Ordinal).ToList();
        var group = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < cycles.Count; i++)
            foreach (var id in cycles[i]) group[id] = i;
        return (cycles, group);
    }

    /// <summary>Iterative Tarjan SCC (no recursion, safe for deep graphs).</summary>
    internal static List<List<string>> Tarjan(IReadOnlyDictionary<string, HashSet<string>> graph)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var result = new List<List<string>>();
        int next = 0;
        IEnumerable<string> Succ(string v) => graph.TryGetValue(v, out var s) ? s : [];

        foreach (var root in graph.Keys)
        {
            if (index.ContainsKey(root)) continue;
            var work = new Stack<(string V, IEnumerator<string> It)>();
            index[root] = low[root] = next++;
            stack.Push(root); onStack.Add(root);
            work.Push((root, Succ(root).GetEnumerator()));
            while (work.Count > 0)
            {
                var (v, it) = work.Peek();
                if (it.MoveNext())
                {
                    var w = it.Current;
                    if (!index.ContainsKey(w))
                    {
                        index[w] = low[w] = next++;
                        stack.Push(w); onStack.Add(w);
                        work.Push((w, Succ(w).GetEnumerator()));
                    }
                    else if (onStack.Contains(w))
                        low[v] = Math.Min(low[v], index[w]);
                    continue;
                }
                work.Pop();
                if (work.Count > 0)
                {
                    var parent = work.Peek().V;
                    low[parent] = Math.Min(low[parent], low[v]);
                }
                if (low[v] == index[v])
                {
                    var comp = new List<string>();
                    string x;
                    do { x = stack.Pop(); onStack.Remove(x); comp.Add(x); } while (x != v);
                    result.Add(comp);
                }
            }
        }
        return result;
    }
}
