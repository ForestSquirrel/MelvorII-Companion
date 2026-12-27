// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Calc;

public sealed record EventRate(string Id, string Name, string Kind, double Chance, double PerHour);

public sealed record AstrologyResult(
    string ConstellationId, string Name, string? Icon, int LevelRequired, string? Requirement, bool Unlocked,
    double IntervalMs, double KnowledgePerStudy, double XpPerStudy, double StudiesPerHour, double XpPerHour, double KnowledgePerHour,
    double Knowledge, int MinorNodesUnlocked, int MinorNodesAvailable, double? KnowledgeToNextNode, double? HoursToNextNode,
    int MajorNodesUnlocked, int MajorNodesAvailable, double? KnowledgeToNextMajorNode, double? HoursToNextMajorNode,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<EventRate> Events, IReadOnlyList<StatBreakdown> Breakdown, AstrologyStats? Stats = null);

/// <summary>A top-level event rolled every study: its modified chance and whether its requirements are met (null: unknown, e.g. a quest step).</summary>
public sealed record StudyEvent(string Id, double Chance, bool? RequirementsMet);

/// <summary>Per-study stats of one constellation (for the simulator).</summary>
public sealed record AstrologyStats(double IntervalMs, double Knowledge, double Xp, double ItemDoubling, IReadOnlyList<StudyEvent> Events);

/// <summary>
/// Astrology, ported from AstrologyActionComponent / AstrologyActionStats (0.11.6). Each study takes
/// Interval and gives knowledge (base + flat) × (1 + %), XP, and rolls every event (the global ones and
/// the constellation's) with chance × (1 + %) + flat. Item events give base + uniform(0, level ×
/// scaling) items. Knowledge unlocks minor nodes at the constellation's thresholds; those nodes raise
/// knowledge, so the rate grows as you study (shown for the current state).
/// </summary>
public static class Astrology
{
    public const string Entity = "MelvorBase:Astrology";
    private const string StatsType = "MelvorBase:AstrologyAction";

    /// <summary>Events every constellation rolls (EntityConfig GlobalEvents).</summary>
    public static IReadOnlyList<string> GlobalEvents(GameData data) =>
        data.Get(GameData.EntityConfigType, Entity) is { } cfg && cfg.Json.TryGetProperty("GlobalEvents", out var ge)
            ? ge.EnumerateArray().Select(x => ActionCtx.Str(x, "Id")).OfType<string>().ToList() : [];

    internal static IEnumerable<string> EventIds(GameObject star, IReadOnlyList<string> global) =>
        global.Concat(star.Json.TryGetProperty("Events", out var events)
            ? events.EnumerateArray().Select(e => e.GetString()).OfType<string>() : []);

    private static GameObject? EventOf(GameData data, string id) =>
        data.Get("AstrologyItemEvent", id) ?? data.Get("AstrologyTableEvent", id) ??
        data.Get("AstrologyObservationEvent", id) ?? data.Get("AstrologyBonusesEvent", id);

    // Only the top-level event rolls its chance. A table selects exactly one
    // entry. An ineligible entry still has weight and wastes that roll.
    internal static IEnumerable<(GameObject Event, double Share)> Outcomes(GameData data, string id, PlayerState? state, int depth = 0)
    {
        if (depth > 8 || EventOf(data, id) is not { } entry ||
            state is not null && entry.Json.TryGetProperty("Requirements", out var req) && state.AllMet(req) != true)
            yield break;
        if (entry.Type != "AstrologyTableEvent")
        {
            yield return (entry, 1);
            yield break;
        }
        if (!entry.Json.TryGetProperty("Events", out var values)) yield break;
        double total = values.EnumerateArray().Sum(v => ActionCtx.Num(v, "Weight"));
        if (!(total > 0)) yield break;
        foreach (var child in values.EnumerateArray())
            if (ActionCtx.Str(child, "Event") is { } key && ActionCtx.Num(child, "Weight") is var weight and > 0)
                foreach (var (leaf, share) in Outcomes(data, key, state, depth + 1))
                    yield return (leaf, share * weight / total);
    }

    /// <summary>Observed events per study. Item quantity and doubling never multiply event credit.</summary>
    public static IEnumerable<(GameObject Event, double Chance)> Observations(GameData data, AstrologyResult row, PlayerState? state)
    {
        foreach (var e in row.Stats!.Events)
            if (e.RequirementsMet == true && e.Chance > 0)
                foreach (var (leaf, share) in Outcomes(data, e.Id, state))
                    yield return (leaf, e.Chance * share);
    }

    public static IReadOnlyList<AstrologyResult> All(GameData data, ModifierSet mods, int level, PlayerState? state, bool wholeTicks = false)
    {
        var global = GlobalEvents(data);
        return data.OfType("AstrologyConstellation").Select(c => Calculate(data, c, mods, level, state, global, wholeTicks))
            .OrderBy(r => r.LevelRequired).ToList();
    }

    public static AstrologyResult Calculate(GameData data, GameObject con, ModifierSet mods, int level, PlayerState? state,
        IReadOnlyList<string> globalEvents, bool wholeTicks = false)
    {
        var j = con.Json;
        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Constellation", con.Id));

        var flatI = a.Q("FlatInterval", "GlobalFlatActionInterval");
        var pctI = a.Q("PercentInterval", "GlobalPercentActionInterval");
        double baseI = ActionCtx.Num(j, "BaseInterval");
        double interval = Math.Floor((baseI + flatI.Total) * (1 + pctI.Total));
        a.Add("Interval", interval, $"floor(({baseI} + flat) × (1 + percent))", ("FlatInterval", flatI), ("PercentInterval", pctI));

        var flatK = a.Q("FlatKnowledge");
        var pctK = a.Q("PercentKnowledge");
        double baseK = ActionCtx.Num(j, "BaseKnowledge");
        double knowledge = Math.Max((baseK + flatK.Total) * (1 + pctK.Total), 0);
        a.Add("Knowledge per study", knowledge, $"({baseK} + flat) × (1 + percent)", ("FlatKnowledge", flatK), ("PercentKnowledge", pctK));

        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));
        // The calculator shows the stat in ms. A forecast of whole studies uses
        // the timer that actually fires, rounded once for every study.
        double studies = interval <= 0 ? 0 : wholeTicks
            ? 3600 * SkillSim.TicksPerSecond / SkillSim.Ticks(interval) : 3_600_000 / interval;
        double dbl = Math.Clamp(a.Q("ItemDoublingChance").Total, 0, 1);

        var items = new List<ItemRate>();
        var events = new List<EventRate>();
        var simEvents = new List<StudyEvent>();
        foreach (var id in EventIds(con, globalEvents))
        {
            var e = EventOf(data, id);
            if (e is null) continue;
            bool? eventMet = state is null || !e.Json.TryGetProperty("Requirements", out var req) ? true : state.AllMet(req);
            var ectx = new HashSet<string>(a.Context) { $"Event={id}" };
            double pct = mods.Query(StatsType, "PercentEventChance", ectx).Total;
            double flat = mods.Query(StatsType, "FlatEventChance", ectx).Total;
            double chance = Math.Clamp(ActionCtx.Num(e.Json, "Chance") * (1 + pct) + flat, 0, 1);
            simEvents.Add(new StudyEvent(id, chance, eventMet));
            if (e.Type == "AstrologyObservationEvent" || eventMet == false) continue; // observations give nothing
            events.Add(new EventRate(id, e.DisplayName ?? id, Skills.Name(e.Type.Replace("Astrology", "").Replace("Event", "")), chance, studies * chance));
            if (e.Type == "AstrologyItemEvent" && ActionCtx.Str(e.Json, "Item") is { } item)
            {
                double qty = ActionCtx.Num(e.Json, "BaseQuantity") + level * ActionCtx.Num(e.Json, "LevelScalingQuantity") / 2;
                items.Add(new ItemRate(item, studies * chance * qty * (1 + dbl), chance, (int)qty, $"event: {e.DisplayName}"));
            }
        }

        // Progress to the next minor node, from the save's knowledge.
        var thresholds = j.TryGetProperty("MinorNodeUnlockKnowledge", out var th) ? th.EnumerateArray().Select(x => x.GetDouble()).ToList() : [];
        var saved = state?.Astrology.GetValueOrDefault(con.Id);
        double have = saved?.Knowledge ?? 0;
        int available = thresholds.Count(t => have >= t);
        double? toNext = available < thresholds.Count ? thresholds[available] - have : null;
        double? hours = toNext is { } n && knowledge > 0 && studies > 0 ? n / (knowledge * studies) : null;

        // Major nodes unlock every MinorNodesPerMajorNode minor nodes (4 minor → 1 major). The save's
        // Major list is authoritative; the next one needs the minor threshold at that boundary.
        int minorPerMajor = Math.Max(1, (int)ActionCtx.Num(j, "MinorNodesPerMajorNode"));
        int majorTotal = j.TryGetProperty("MajorNodes", out var majors) ? majors.GetArrayLength() : 0;
        int majorUnlocked = saved?.Major.Count ?? 0;
        double? toNextMajor = null, hoursMajor = null;
        if (majorUnlocked < majorTotal)
        {
            int minorIndex = (majorUnlocked + 1) * minorPerMajor - 1; // 0-based minor node that grants the next major
            if (minorIndex < thresholds.Count)
            {
                toNextMajor = Math.Max(0, thresholds[minorIndex] - have);
                hoursMajor = toNextMajor > 0 && knowledge > 0 && studies > 0 ? toNextMajor / (knowledge * studies) : null;
            }
        }

        int lvl = ActionCtx.LevelRequired(con, Entity);
        bool? met = state is null ? null : state.AllMet(j.TryGetProperty("SecondaryRequirements", out var sr) ? sr : default);
        string? requirement = j.TryGetProperty("SecondaryRequirements", out var sr2) && sr2.ValueKind == JsonValueKind.Array && sr2.GetArrayLength() > 0
            ? string.Join(", ", sr2.EnumerateArray().Select(r => r.TryGetProperty("Data", out var d) && d.TryGetProperty("Component", out var c)
                ? $"{Skills.Name(ActionCtx.Str(c, "Entity") ?? "")} {ActionCtx.Num(d, "Level")}" : "")) : null;
        return new AstrologyResult(con.Id, con.DisplayName ?? con.Id, con.Icon, lvl, requirement, level >= lvl && met != false,
            interval, knowledge, xp, studies, studies * xp, studies * knowledge, have, saved?.Minor.Count ?? 0, available, toNext, hours,
            majorUnlocked, majorTotal, toNextMajor, hoursMajor,
            items, events, a.Breakdown, new AstrologyStats(interval, knowledge, xp, dbl, simEvents));
    }
}
