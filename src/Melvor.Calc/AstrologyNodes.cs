// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Calc;

/// <summary>One requirement of a node, checked against the save. Current/Target for countable ones (levels).</summary>
public sealed record NodeRequirement(JsonElement Raw, bool? Met, double? Current, double? Target);

/// <summary>
/// One astrology node of a constellation. Group: the minor path letter ("A".."D") or "Major".
/// HoursToPoint: 0 when a free node point of this kind exists now, else hours of studying (at the
/// current knowledge rate) until the next one; null when no more points can come (all reached) or
/// the rate is unknown (constellation not studied/locked). MinorNodesNeeded (major nodes only):
/// minor nodes still to take before the next major point.
/// </summary>
public sealed record AstrologyNodeStatus(
    string Id, string Name, string Kind, string Group, bool Taken, bool? RequirementsMet,
    IReadOnlyList<NodeRequirement> Requirements, JsonElement Bonuses, string? Description,
    double? HoursToPoint, int MinorNodesNeeded);

/// <summary>
/// A minor node point not received yet: the Point-th threshold (1-based) at Knowledge (the previous
/// threshold, where its stretch starts, at Start), the knowledge
/// still to gain, and hours of studying from now at the current rate (null: locked / no rate).
/// MajorPoint: the major point (1-based) this threshold makes possible (every MinorNodesPerMajorNode
/// thresholds, once those minor nodes are taken), else null.
/// </summary>
public sealed record NodePointEta(int Point, double Start, double Knowledge, double Remaining, double? Hours, int? MajorPoint);

/// <summary>
/// A constellation's nodes with the free node points. Ready: a point is free and a node it can buy
/// has its requirements met. Blocked: a point is free but every node it could buy is still locked
/// behind requirements.
/// </summary>
public sealed record ConstellationNodeStatus(
    AstrologyResult Constellation, int MinorTaken, int MinorTotal, int MajorTaken, int MajorTotal,
    int MinorPoints, int MajorPoints, bool Ready, bool Blocked, IReadOnlyList<AstrologyNodeStatus> Nodes,
    IReadOnlyList<NodePointEta> Upcoming);

/// <summary>
/// Node points, ported from ActiveAstrologyConstellation (0.11.6): AvailableMinorNodeCount =
/// ComputeAvailableMinorNodeCount(knowledge) (thresholds reached), AvailableMajorNodeCount = minor
/// nodes taken / MinorNodesPerMajorNode. UnlockMinorNode/UnlockMajorNode need a free point
/// (taken &lt; available) and the node's UnlockRequirements met.
/// </summary>
public static class AstrologyNodes
{
    public static IReadOnlyList<ConstellationNodeStatus> All(GameData data, IReadOnlyList<AstrologyResult> results, PlayerState? state) =>
        results.Select(r => data.Get("AstrologyConstellation", r.ConstellationId) is { } con ? For(data, con, r, state) : null)
            .OfType<ConstellationNodeStatus>().ToList();

    public static ConstellationNodeStatus For(GameData data, GameObject con, AstrologyResult r, PlayerState? state)
    {
        var j = con.Json;
        var saved = state?.Astrology.GetValueOrDefault(con.Id);
        var minorTaken = new HashSet<string>(saved?.Minor ?? [], StringComparer.Ordinal);
        var majorTaken = new HashSet<string>(saved?.Major ?? [], StringComparer.Ordinal);
        var minorIds = Ids(j, "MinorNodes");
        var majorIds = Ids(j, "MajorNodes");
        int perMajor = Math.Max(1, (int)ActionCtx.Num(j, "MinorNodesPerMajorNode"));

        int minorPoints = Math.Max(0, r.MinorNodesAvailable - minorTaken.Count);
        int majorPoints = Math.Max(0, minorTaken.Count / perMajor - majorTaken.Count);
        var knowledgeAt = j.TryGetProperty("MinorNodeUnlockKnowledge", out var th) && th.ValueKind == JsonValueKind.Array
            ? th.EnumerateArray().Select(x => x.GetDouble()).ToList() : [];
        int thresholds = knowledgeAt.Count;

        // Every threshold not reached yet, with the time to it at the current knowledge rate.
        double have = r.Knowledge;
        bool rate = r.Unlocked && r.KnowledgePerHour > 0;
        var upcoming = knowledgeAt.Select((k, i) => (k, i)).Where(t => t.k > have)
            .Select(t => new NodePointEta(t.i + 1, t.i > 0 ? knowledgeAt[t.i - 1] : 0, t.k, t.k - have, rate ? (t.k - have) / r.KnowledgePerHour : null,
                (t.i + 1) % perMajor == 0 && (t.i + 1) / perMajor <= majorIds.Count ? (t.i + 1) / perMajor : null))
            .ToList();

        // Next minor point: knowledge for the next threshold (the calculator's "next node").
        // A locked constellation can't be studied, so no point is coming from it yet.
        double? minorHours = minorPoints > 0 ? 0 : r.Unlocked && r.MinorNodesAvailable < thresholds ? r.HoursToNextNode : null;
        // Next major point: (majorTaken + 1) × perMajor minor nodes taken, i.e. that many thresholds reached.
        int minorNeeded = majorPoints > 0 || majorTaken.Count >= majorIds.Count ? 0 : Math.Max(0, (majorTaken.Count + 1) * perMajor - minorTaken.Count);
        double? majorHours = majorPoints > 0 ? 0
            : !r.Unlocked || majorTaken.Count >= majorIds.Count || (majorTaken.Count + 1) * perMajor > thresholds ? null
            : r.KnowledgeToNextMajorNode is 0 ? 0 : r.HoursToNextMajorNode;

        var nodes = new List<AstrologyNodeStatus>();
        foreach (var id in minorIds) if (Node(data, id, minorTaken.Contains(id), state, minorHours, 0) is { } n) nodes.Add(n);
        foreach (var id in majorIds) if (Node(data, id, majorTaken.Contains(id), state, majorHours, minorNeeded) is { } n) nodes.Add(n);

        bool CanBuy(string kind) => nodes.Any(n => n.Kind == kind && !n.Taken && n.RequirementsMet == true);
        bool ready = (minorPoints > 0 && CanBuy("Minor")) || (majorPoints > 0 && CanBuy("Major"));
        bool blocked = !ready && (minorPoints > 0 && nodes.Any(n => n.Kind == "Minor" && !n.Taken)
            || majorPoints > 0 && nodes.Any(n => n.Kind == "Major" && !n.Taken));
        return new ConstellationNodeStatus(r, minorTaken.Count, minorIds.Count, majorTaken.Count, majorIds.Count,
            minorPoints, majorPoints, ready, blocked, nodes, upcoming);
    }

    private static AstrologyNodeStatus? Node(GameData data, string id, bool taken, PlayerState? state, double? hours, int minorNeeded)
    {
        if (data.Get("AstrologyNode", id) is not { } node) return null;
        var j = node.Json;
        string kind = ActionCtx.Str(j, "NodeType") ?? "Minor";
        string name = node.DisplayName ?? node.Id;
        string group = kind == "Major" ? "Major" : new string(name.TakeWhile(char.IsLetter).ToArray()) is { Length: > 0 } g ? g : "Minor";
        var reqs = new List<NodeRequirement>();
        JsonElement reqArray = j.TryGetProperty("UnlockRequirements", out var ur) && ur.ValueKind == JsonValueKind.Array ? ur : default;
        if (reqArray.ValueKind == JsonValueKind.Array)
            foreach (var req in reqArray.EnumerateArray())
            {
                var p = state?.Progress(req);
                reqs.Add(new NodeRequirement(req.Clone(), state?.Check(req), p?.Current, p?.Target));
            }
        bool? met = state is null ? null : state.AllMet(reqArray);
        string? description = ActionCtx.Str(j, "Description");
        var bonuses = j.TryGetProperty("Bonuses", out var b) ? b.Clone() : default;
        return new AstrologyNodeStatus(node.Id, name, kind, group, taken, met, reqs, bonuses,
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            taken ? null : hours, taken ? 0 : minorNeeded);
    }

    private static List<string> Ids(JsonElement j, string key) =>
        j.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList()
            : [];
}
