// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// A named Guild condition on one constellation or all of them. Only unlocked nodes count.
/// A route names one eligible node as an example. Each new save supplies the real choices.
/// </summary>
public sealed record NodeGoal : StudyGoal
{
    private readonly GameData _data;
    private readonly bool _major;

    public NodeGoal(GameData data, GuildWork task)
    {
        if (task.Key != Skill || task.Measure is not (GuildMeasure.MajorNodes or GuildMeasure.MinorNodes))
            throw new ArgumentException("Expected an Astrology node task.", nameof(task));
        Work = task;
        _data = data;
        _major = task.Measure == GuildMeasure.MajorNodes;
    }

    private sealed record Path(GameObject Star, int Level, int PerMajor, double[] Thresholds,
        List<GameObject> Minor, List<GameObject> Major, int Limit, IReadOnlyList<string> Requirements)
    {
        public string Name => Star.DisplayName ?? Star.Id;
        public ConstellationNodes Saved(WorldSnapshot w) => w.Astrology.GetValueOrDefault(Star.Id) ?? new([], []);
    }

    // The pinned data gates individual nodes only on the two non-Astrology skills.
    // These levels stay fixed throughout a sequence of studies.
    private IEnumerable<Path> Paths(WorldSnapshot w)
    {
        var state = w.State(_data);
        foreach (var star in _data.OfType("AstrologyConstellation"))
        {
            if (Work!.Subject is { } id && id != star.Id) continue;
            var saved = w.Astrology.GetValueOrDefault(star.Id) ?? new([], []);
            var requirements = new HashSet<string>(StringComparer.Ordinal);
            List<GameObject> Eligible(string field, IReadOnlyList<string> taken)
            {
                var result = new List<GameObject>();
                foreach (var child in star.Json.GetProperty(field).EnumerateArray())
                {
                    if (child.GetString() is not { } key || taken.Contains(key) || _data.Get("AstrologyNode", key) is not { } node) continue;
                    if (!node.Json.TryGetProperty("UnlockRequirements", out var req) || state.AllMet(req) == true)
                        result.Add(node);
                    else
                        foreach (var (skill, level) in Skills.LevelRequirements(node.Json))
                            if (state.Level(skill) < level) requirements.Add($"{Skills.Name(skill)} {level}");
                }
                return result;
            }

            var minor = Eligible("MinorNodes", saved.Minor);
            var major = Eligible("MajorNodes", saved.Major);
            var thresholds = star.Json.GetProperty("MinorNodeUnlockKnowledge").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            int per = (int)ActionCtx.Num(star.Json, "MinorNodesPerMajorNode");
            if (per <= 0) continue;
            int maxMinor = Math.Min(thresholds.Length, saved.Minor.Count + minor.Count);
            // Study access and spending an existing point have different checks.
            if (star.Json.TryGetProperty("SecondaryRequirements", out var other) && state.AllMet(other) != true
                || star.Json.TryGetProperty("DisplayRequirements", out var display) && state.AllMet(display) != true)
            {
                maxMinor = Math.Min(maxMinor, thresholds.Count(t => t <= saved.Knowledge));
                requirements.Clear();
                if (other.ValueKind == JsonValueKind.Array)
                {
                    var levels = other.EnumerateArray().Select(r => r.GetProperty("Data")).Select(d =>
                        $"{Skills.Name(ActionCtx.Str(d.GetProperty("Component"), "Entity")!)} {ActionCtx.Num(d, "Level")}");
                    requirements.Add(string.Join(" or ", levels));
                }
            }
            int limit = _major ? Math.Min(saved.Major.Count + major.Count, maxMinor / per) : maxMinor;
            yield return new Path(star, ActionCtx.LevelRequired(star, Entity), per, thresholds, minor, major, limit, [.. requirements]);
        }
    }

    /// <summary>Check the player's other skills without running the study forecast for every picker entry.</summary>
    public override string? Blocked(WorldSnapshot w) => Blocked([.. Paths(w)]);

    private string? Blocked(List<Path> paths)
    {
        int possible = paths.Sum(p => p.Limit);
        if (possible >= Work!.Max) return null;
        string where = paths.Count == 1 ? $" in {paths[0].Name}" : " across all constellations";
        string text = $"With your other skills you can unlock at most {possible} of {Work.Max:N0} {(_major ? "major" : "minor")} nodes{where}.";
        var missing = paths.Where(p => p.Requirements.Count > 0).Select(p =>
            (paths.Count == 1 ? "" : p.Name + " · ") + string.Join(", ", p.Requirements)).ToList();
        return missing.Count == 0 ? text : text + " Check " + string.Join(". ", missing) + ".";
    }

    private sealed record Choice(Path Path, AstrologyResult? Row, double Required, bool SpendMajor, double Hours);

    // Prioritize an available point. For totals, compare the cost to the next
    // counted unlock, including the intervening minors for a major point.
    private Choice? Choose(WorldSnapshot w, List<Path> paths)
    {
        var state = w.State(_data);
        int level = state.Level(Entity);
        var open = new List<(Path Path, double Next, double Counted)>();
        foreach (var p in paths)
        {
            var n = p.Saved(w);
            if ((_major ? n.Major.Count : n.Minor.Count) >= p.Limit) continue;
            if (_major && n.Major.Count < n.Minor.Count / p.PerMajor) return new(p, null, 0, true, 0);
            double next = p.Thresholds[n.Minor.Count];
            int need = _major ? (n.Major.Count + 1) * p.PerMajor : n.Minor.Count + 1;
            double remaining = p.Thresholds[need - 1] - n.Knowledge;
            if (next <= n.Knowledge && (remaining <= 0 || paths.Count == 1)) return new(p, null, 0, false, 0);
            open.Add((p, next, remaining));
        }

        // Price an uninterrupted route without assuming an unlimited supply
        // of Super Astrology Potion P2-B for its interval reduction.
        var study = AstrologyUpgrades.WithoutConsumables(_data, w);
        var rows = Astrology.All(_data, study.Modifiers(_data), level, study.State(_data), wholeTicks: true)
            .Where(r => r.StudiesPerHour > 0).ToList();
        var train = rows.Where(r => r.Unlocked && r.XpPerHour > 0).MaxBy(r => r.XpPerHour);
        Choice? best = null;
        foreach (var (p, threshold, remaining) in open)
        {
            double next = threshold;
            var row = rows.FirstOrDefault(r => r.ConstellationId == p.Star.Id);
            if (row is not { KnowledgePerHour: > 0 }) continue;
            double hours = Math.Max(0, remaining) / row.KnowledgePerHour;
            if (p.Saved(w).Knowledge >= next)
                row = null;
            else if (!row.Unlocked)
            {
                if (p.Level <= level || train is null) continue;
                hours += (ExperienceTable.XpForLevel(p.Level) - w.Xp.GetValueOrDefault(Entity).Value) / train.XpPerHour;
                row = train;
                next = double.PositiveInfinity;
            }
            if (best is null || hours < best.Hours) best = new Choice(p, row, next, false, hours);
        }
        return best;
    }

    public override StudyForecast Forecast(WorldSnapshot start, LuckLevel luck, CancellationToken cancel = default) =>
        new(Plan(start, cancel));

    public WorldRun Plan(WorldSnapshot start, CancellationToken cancel = default)
    {
        var route = new StudyRoute(_data, start, this, cancel);
        var paths = Paths(start).ToList();
        if (Blocked(paths) is { } why) return route.Finish(why);
        while (Work!.Left(route.World) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var step = Choose(route.World, paths);
            if (step is null) return route.Finish("No available constellation can earn the required knowledge or Astrology XP.");
            if (step.Row is { } row)
            {
                if (route.Study(row, step.Required) == 0) return route.Finish($"Unable to make progress studying {row.Name}.");
            }
            else Unlock(step.Path, step.SpendMajor);
            route.RefreshGuild();
        }
        return route.Finish();

        void Unlock(Path path, bool major)
        {
            var n = path.Saved(route.World);
            var node = major ? path.Major.First(g => !n.Major.Contains(g.Id)) : path.Minor.First(g => !n.Minor.Contains(g.Id));
            var changed = major ? n with { Major = [.. n.Major, node.Id] } : n with { Minor = [.. n.Minor, node.Id] };
            string label = $"a {(major ? "major" : "minor")} node in {path.Name} (e.g. {node.DisplayName ?? node.Id})";
            route.Unlock(path.Star.Id, changed, node.Id, label);
        }
    }
}
