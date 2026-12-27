// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;

namespace Melvor.Host;

/// <summary>
/// The Live &amp; Stats "Astrology Nodes" panel: every constellation's minor and major nodes with their
/// effects, which are taken, the free node points, unlock requirements, and the time to the next point.
/// </summary>
internal sealed class AstrologyView(Lookups lk)
{
    public CalcView? Calc { get; set; }

    public IReadOnlyList<AstroConstellationDto> List()
    {
        if (Calc is null) return [];
        var (constellations, _) = Calc.AstrologyNodes();
        return constellations.Select(Dto).ToList();
    }

    private AstroConstellationDto Dto(ConstellationNodeStatus c)
    {
        var r = c.Constellation;
        return new AstroConstellationDto(r.ConstellationId, r.Name, r.Icon, r.LevelRequired, r.Unlocked,
            r.Knowledge, r.KnowledgePerHour, r.KnowledgeToNextNode, r.Unlocked ? r.HoursToNextNode : null,
            c.MinorTaken, c.MinorTotal, c.MajorTaken, c.MajorTotal, c.MinorPoints, c.MajorPoints,
            c.Ready, c.Blocked, c.Nodes.Select(Node).ToList(),
            c.Upcoming.Select(u => new AstroPointEtaDto(u.Point, u.Start, u.Knowledge, u.Remaining, u.Hours, u.MajorPoint)).ToList());
    }

    private AstroNodeDto Node(AstrologyNodeStatus n) =>
        new(n.Id, n.Name, n.Kind, n.Group, n.Taken, n.RequirementsMet,
            n.Requirements.Select(Requirement).ToList(),
            n.Bonuses.ValueKind == JsonValueKind.Object ? lk.Lines(n.Bonuses) : [],
            Lookups.PlainText(n.Description), n.HoursToPoint, n.MinorNodesNeeded);

    private AstroRequirementDto Requirement(NodeRequirement q)
    {
        string tag = q.Raw.TryGetProperty("Type", out var t) ? t.GetString() ?? "" : "";
        var d = q.Raw.TryGetProperty("Data", out var dd) ? dd : default;
        bool or = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("IsOr", out var o) && o.ValueKind == JsonValueKind.True;
        return new AstroRequirementDto(lk.Skills.DescribeRequirement(tag, d), q.Met, q.Current, q.Target, or);
    }
}
