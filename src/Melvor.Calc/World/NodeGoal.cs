using System.Collections.Immutable;
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Knowledge is cumulative. Unlocking a node spends a point, never this balance.</summary>
public sealed record StudyKnowledge(double From, double To);

/// <summary>
/// A named Guild condition on one constellation or all of them. Only unlocked nodes count.
/// A route names one eligible node as an example. Each new save supplies the real choices.
/// </summary>
public sealed record NodeGoal : WorldGoal
{
    private readonly GameData _data;
    private readonly bool _major;
    private const string Skill = "astrology";
    private const string Entity = Astrology.Entity;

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
    public string? Blocked(WorldSnapshot w) => Blocked([.. Paths(w)]);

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

    public WorldRun Plan(WorldSnapshot start, CancellationToken cancel = default)
    {
        var world = start;
        var stretches = new List<WorldStretch>();
        var events = new List<TimedEvent>();
        var guild = new MasteryGuild(_data);
        double at = 0;
        WorldRun Stop(string why)
        {
            events.Add(new(at, new Stuck(why), ImmutableHashSet<WorldInput>.Empty));
            return new(start, world, stretches, events, false, at);
        }

        var paths = Paths(world).ToList();
        if (Blocked(paths) is { } why) return Stop(why);
        while (Work!.Left(world) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var step = Choose(world, paths);
            if (step is null) return Stop("No available constellation can earn the required knowledge or Astrology XP.");
            if (step.Row is { } row)
            {
                if (!Study(row, step.Required)) return Stop($"Unable to make progress studying {row.Name}.");
            }
            else Unlock(step.Path, step.SpendMajor);

            // A level or an unlock may finish another Guild task and change the next study's rates.
            if (guild.AnalyzeSkill(Entity, world.GuildTasks, world.State(_data)) is { } earned)
                world = world with { Guild = world.Guild.SetItem(Entity, GuildRank.From(MasteryGuild.Standing(earned))) };
        }
        events.Add(new(at, new GoalReached(Name), ImmutableHashSet<WorldInput>.Empty));
        return new(start, world, stretches, events, true, at);

        void Unlock(Path path, bool major)
        {
            var n = path.Saved(world);
            var node = major ? path.Major.First(g => !n.Major.Contains(g.Id)) : path.Minor.First(g => !n.Minor.Contains(g.Id));
            var changed = major ? n with { Major = [.. n.Major, node.Id] } : n with { Minor = [.. n.Minor, node.Id] };
            world = world with { Astrology = world.Astrology.SetItem(path.Star.Id, changed) };
            string label = $"a {(major ? "major" : "minor")} node in {path.Name} (e.g. {node.DisplayName ?? node.Id})";
            events.Add(new(at, new ActionTaken($"astrology:{node.Id}", label, 0), ImmutableHashSet.Create(WorldInput.Astrology, WorldInput.Guild)));
        }

        bool Study(AstrologyResult r, double target)
        {
            var saved = world.Astrology.GetValueOrDefault(r.ConstellationId) ?? new([], []);
            double xp = world.Xp.GetValueOrDefault(Entity).Value;
            int level = ExperienceTable.LevelFromXp(xp, Planner.LevelCap);
            double levelXp = level < Planner.LevelCap ? ExperienceTable.XpForLevel(level + 1) : double.PositiveInfinity;
            double gain = r.KnowledgePerStudy, per = r.XpPerStudy;
            double knowledge = saved.Knowledge;
            if (!(target > knowledge) || !(gain > 0) || !double.IsFinite(target) && (!(per > 0) || !double.IsFinite(levelXp))) return false;

            // Both increments are added as doubles in the game. Multiplying
            // by the study count can cross an integer one study too early.
            int actions = 0;
            while (knowledge < target && xp < levelXp)
            {
                if ((actions & 4095) == 0) cancel.ThrowIfCancellationRequested();
                if (knowledge + gain <= knowledge || !double.IsFinite(target) && xp + per <= xp) return false;
                xp += per;
                knowledge += gain;
                actions++;
            }
            double duration = actions / r.StudiesPerHour;
            if (actions == 0 || !double.IsFinite(duration) || duration >= (DateTime.MaxValue - world.Time).TotalHours) return false;
            var gives = r.Items.Where(i => i.PerHour > 0).GroupBy(i => i.ItemId)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            var row = new PlanRow(r.ConstellationId, $"Study {r.Name}", true, r.LevelRequired, r.XpPerHour, r.StudiesPerHour, gives, Upgrades.NoCost);
            (world, _) = EventLoop.Advance(world, start, at + duration, row, duration, actions, this, 0,
                Entity, static _ => false, stretches, Skill, true, at);
            at += duration;
            world = world with
            {
                Xp = world.Xp.SetItem(Entity, new Flow(xp, row.XpPerHour)),
                Astrology = world.Astrology.SetItem(row.RowId, saved with { Knowledge = knowledge }),
            };
            int after = ExperienceTable.LevelFromXp(xp, Planner.LevelCap);
            stretches[^1] = stretches[^1] with { Knowledge = new(saved.Knowledge, knowledge), ToLevel = after };
            if (after > level)
                events.Add(new(at, new LevelUp(Entity, after, []), ImmutableHashSet.Create(WorldInput.Levels, WorldInput.Xp)));
            return true;
        }
    }
}
