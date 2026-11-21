using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record AgilityObstacleResult(string Id, string Name, string? Technique, int TechniqueLevel, double Difficulty,
    double SuccessChance, double IntervalMs, double Damage);

/// <summary>Technique XP from completing a path: per completed run (raw, no modifiers) and per hour, with progress to the next level.</summary>
public sealed record TechniqueXpRate(string TechniqueId, bool Primary, double XpPerRun, double XpPerHour,
    int Level, int LevelCap, double Xp, double? XpToNextLevel, double? HoursToNextLevel);

public sealed record AgilityResult(
    string CourseId, string PathId, string Name, string? Icon, string? Location, int LevelRequired, bool Unlocked,
    double SecondsPerRun, double CleanRunChance, double FailsPerRun, double DamagePerHour,
    double RunsPerHour, double XpPerRun, double XpPerHour, IReadOnlyList<AgilityObstacleResult> Obstacles,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<IngredientRate> Costs, IReadOnlyList<StatBreakdown> Breakdown,
    IReadOnlyList<TechniqueXpRate> Techniques);

/// <summary>
/// Agility, ported from AgilityActionComponent / ActiveAgilityCoursePath / ActiveAgilityObstacle (0.11.6).
/// One course path = obstacles in order. Obstacle success: shortcut → 1, trap → clamp(0.8 + flat, 0, 0.95),
/// no technique → 0.6, otherwise 0.95^(d/2) with d = max(0, difficulty − technique level + 1). A success may
/// skip the next obstacle; a fail damages (unless avoided) and restarts the path (paying the entry cost
/// again) unless "repeat failed obstacle" rolls. When the technique level ≥ difficulty its DifficultyMet
/// bonuses apply to that obstacle. Expected time per completed run is solved exactly as a Markov chain.
/// Technique XP (<see cref="TechniqueXp"/>): on each completed run of a course with GivesTechniqueXP, every
/// technique used by one of the path's obstacles gains raw max(1, BaseTechniqueExperience × (primary ? 1 : 0.25)).
/// </summary>
public static class Agility
{
    public const string Entity = "MelvorBase:Agility";
    private const string StatsType = "MelvorBase:Agility";

    public static IReadOnlyList<AgilityResult> All(GameData data, Skills skills, ModifierSet mods, int level,
        IReadOnlyDictionary<string, double> techniqueXp) =>
        data.OfType("AgilityCourse")
            .SelectMany(c => (c.Json.TryGetProperty("Paths", out var ps) && ps.ValueKind == JsonValueKind.Array ? ps.EnumerateArray() : default)
                .Select(p => p.GetString()).OfType<string>().Select(pid => data.Get("AgilityCoursePath", pid)).OfType<GameObject>()
                .Select(p => Calculate(data, c, p, mods, level, techniqueXp)))
            .OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();

    public static AgilityResult Calculate(GameData data, GameObject course, GameObject path, ModifierSet mods, int level,
        IReadOnlyDictionary<string, double> techniqueXp)
    {
        string? location = ActionCtx.Str(course.Json, "Location");
        var pa = new ActionCtx(mods, Entity, StatsType, "Action", ("Course", course.Id), ("Location", location), ("Path", path.Id));

        var obstacles = new List<(GameObject O, double P, double T, double Skip, double Repeat, double DamageExp, double Keep, AgilityObstacleResult R)>();
        foreach (var oid in path.Json.TryGetProperty("Obstacles", out var os) ? os.EnumerateArray().Select(x => x.GetString()) : [])
        {
            if (oid is null || data.Get("AgilityObstacle", oid) is not { } o) continue;
            var j = o.Json;
            string? technique = ActionCtx.Str(j, "Technique");
            var tech = technique is null ? null : data.Get("AgilityTechnique", technique);
            int cap = tech is null ? 1 : (int)Math.Max(1, ActionCtx.Num(tech.Json, "LevelCap"));
            int tl = technique is null ? 0 : Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(techniqueXp.GetValueOrDefault(technique), cap);

            // Difficulty first (it decides whether the technique's bonuses apply to this obstacle).
            var baseCtx = new ActionCtx(mods, Entity, StatsType, "Action", ("Course", course.Id), ("Location", location), ("Path", path.Id),
                ("Obstacle", o.Id), ("Technique", technique));
            double difficulty = Math.Max(0, ActionCtx.Num(j, "Difficulty") + baseCtx.Q("FlatObstacleDifficulty").Total);
            // Every technique whose level reaches this obstacle's difficulty adds its DifficultyMetBonuses
            // here (ActiveAgilityObstacle.UpdateTechniqueDifficultyModifiers), not only the obstacle's own technique.
            var omods = mods;
            foreach (var other in data.OfType("AgilityTechnique"))
            {
                int cap2 = (int)Math.Max(1, ActionCtx.Num(other.Json, "LevelCap"));
                int lvl2 = Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(techniqueXp.GetValueOrDefault(other.Id.Contains(':') ? other.Id : "MelvorBase:" + other.Id), cap2);
                if (lvl2 < difficulty || !other.Json.TryGetProperty("DifficultyMetBonuses", out var dm) || dm.ValueKind != JsonValueKind.Array) continue;
                if (ReferenceEquals(omods, mods)) { omods = new ModifierSet(); omods.AddEntries(mods); }
                omods.Add(new ModifierSource("Technique", $"{other.DisplayName} {lvl2} ≥ difficulty {difficulty:0}"), dm);
            }
            var a = new ActionCtx(omods, Entity, StatsType, "Action", ("Course", course.Id), ("Location", location), ("Path", path.Id),
                ("Obstacle", o.Id), ("Technique", technique));
            bool trap = j.TryGetProperty("IsTrap", out var it) && it.ValueKind == JsonValueKind.True;
            double p = trap ? Math.Clamp(0.8 + a.Q("FlatTrapSuccessChance").Total, 0, 0.95)
                : technique is null ? 0.6
                : Math.Max(0, difficulty - tl + 1) is var d && d > 0 ? Math.Clamp(Math.Pow(0.95, d / 2), 0, 1) : 1;
            double t = Math.Floor((ActionCtx.Num(j, "BaseInterval") + a.Q("FlatInterval", "GlobalFlatActionInterval").Total)
                * (1 + a.Q("PercentInterval", "GlobalPercentActionInterval").Total));
            double dmg = ActionCtx.Num(j, "Damage") <= 0 ? 0 : Math.Max(1, Math.Floor(ActionCtx.Num(j, "Damage") * (1 + a.Q("PercentDamageTaken").Total)));
            double avoid = Math.Clamp(a.Q("AvoidDamageChance").Total, 0, 1);
            obstacles.Add((o, p, t, Math.Clamp(a.Q("SkipObstacleChance").Total, 0, 1), Math.Clamp(a.Q("RepeatFailedObstacleChance").Total, 0, 1),
                dmg * (1 - avoid), a.Q("KeepObstacleRewardOnFail").Total,
                new AgilityObstacleResult(o.Id, o.DisplayName ?? o.Id, tech?.DisplayName, tl, difficulty, p, t, dmg)));
        }

        int n = obstacles.Count;
        var chain = obstacles.Select(o => (o.P, o.Skip, o.Repeat)).ToList();
        double Solve(Func<int, double> cost, double restartCost = 0) => ExpectedPerRun(chain, cost, restartCost);
        double runMs = Solve(i => obstacles[i].T);
        double fails = Solve(i => 1 - obstacles[i].P);
        double restarts = Solve(_ => 0, 1);
        double damage = Solve(i => (1 - obstacles[i].P) * obstacles[i].DamageExp);
        double clean = obstacles.Aggregate(1.0, (acc, o) => acc * o.P);
        double runs = double.IsFinite(runMs) && runMs > 0 ? 3_600_000 / runMs : 0;
        pa.Add("Run time", runMs, $"{n} obstacles; expected with fails/restarts (clean run {clean:P1}, {fails:0.##} fails per run)");
        pa.Add("Restarts per run", restarts, "each restart pays the entry cost again");

        var doubling = pa.Q("DoublingChance");
        var pctReward = pa.Q("PercentRewardQuantity");
        var entryKeep = pa.Q("EntryCostPreservationChance");
        double dbl = Math.Clamp(doubling.Total, 0, 1);
        pa.Add("Rewards", dbl, $"obstacle rewards doubled {dbl:P0}; completion rewards × (1 + percent)",
            ("DoublingChance", doubling), ("PercentRewardQuantity", pctReward), ("EntryCostPreservationChance", entryKeep));
        double xp = pa.Xp(ActionCtx.Num(path.Json, "BaseExperience"));

        var items = new List<ItemRate>();
        var cj = course.Json;
        if (cj.TryGetProperty("CompletionRewards", out var cr) && cr.ValueKind == JsonValueKind.Object && cr.TryGetProperty("Items", out var cri))
            foreach (var x in cri.EnumerateArray())
            {
                int q = Math.Max(1, (int)(ActionCtx.Num(x, "Quantity") * (1 + pctReward.Total)));
                items.Add(new ItemRate(x.GetProperty("Item").GetString()!, runs * q, 1, q, "per run"));
            }
        if (cj.TryGetProperty("TimedCompletionRewards", out var tr) && tr.ValueKind == JsonValueKind.Array)
        {
            // Only the fastest tier the run beats rolls; uses the clean-run time.
            double cleanMs = obstacles.Sum(o => o.T);
            var tier = tr.EnumerateArray().OrderBy(x => ActionCtx.Num(x, "TimeInMS")).FirstOrDefault(x => cleanMs <= ActionCtx.Num(x, "TimeInMS"));
            if (tier.ValueKind == JsonValueKind.Object)
                foreach (var x in tier.GetProperty("Items").EnumerateArray())
                {
                    double ch = ActionCtx.Num(tier, "Chance") * clean;
                    items.Add(new ItemRate(x.GetProperty("Item").GetString()!, runs * ch * ActionCtx.Num(x, "Quantity"), ch,
                        (int)ActionCtx.Num(x, "Quantity"), $"run under {ActionCtx.Num(tier, "TimeInMS") / 1000:0.#}s"));
                }
        }
        // Obstacle reward: rolled at completion on a random obstacle, collected next run when that obstacle is passed;
        // a fail on the way loses it (unless kept on fail). Skips are ignored here.
        if (n > 0 && path.Json.TryGetProperty("RandomObstacleProducts", out var rp) && rp.ValueKind == JsonValueKind.Array)
        {
            double reach = 0, prefix = 1;
            for (int i = 0; i < n; i++)
            {
                prefix *= obstacles[i].Keep > 0 ? 1 : obstacles[i].P;
                reach += prefix / n;
            }
            var flatQ = pa.Q("FlatObstacleRewardQuantity");
            var pctQ = pa.Q("PercentObstacleRewardQuantity");
            var flatC = pa.Q("FlatObstacleRewardChance");
            var incC = pa.Q("IncreasedObstacleRewardChance");
            // RollNewObstacleReward walks the rewards by ascending chance without a break, so any hit
            // (total chance) ends on the last, highest-chance entry.
            var list = rp.EnumerateArray().Select(x => (Item: x.GetProperty("Item").GetString()!,
                Chance: Math.Clamp((ActionCtx.Num(x, "Chance") + flatC.Total) * (1 + incC.Total), 0, 1),
                Qty: Math.Max(1, (int)((ActionCtx.Num(x, "Quantity") + flatQ.Total) * (1 + pctQ.Total))))).OrderBy(x => x.Chance).ToList();
            if (list.Count > 0)
            {
                double ch = Math.Min(1, list.Sum(x => x.Chance));
                var last = list[^1];
                items.Add(new ItemRate(last.Item, runs * ch * reach * last.Qty * (1 + dbl), ch * reach, last.Qty, "obstacle reward"));
            }
        }

        var costs = new List<IngredientRate>();
        if (cj.TryGetProperty("EntryCost", out var ec) && ec.ValueKind == JsonValueKind.Object && ec.TryGetProperty("Items", out var eci))
        {
            double per = (1 + restarts) * (1 - Math.Clamp(entryKeep.Total, 0, 1));
            foreach (var x in eci.EnumerateArray())
            {
                double q = ActionCtx.Num(x, "Quantity") * per;
                costs.Add(new IngredientRate(x.GetProperty("Item").GetString()!, "Item", q, q * runs));
            }
        }

        foreach (var o in obstacles)
            pa.Add($"Obstacle: {o.R.Name}", o.P, $"{(o.R.Technique is null ? "no technique" : $"{o.R.Technique} {o.R.TechniqueLevel} vs difficulty {o.R.Difficulty}")}, {o.T} ms, damage {o.R.Damage}");

        var techniques = TechniqueXp(data, course, path, runs, techniqueXp);
        foreach (var t in techniques)
            pa.Add($"Technique XP: {data.Get("AgilityTechnique", t.TechniqueId)?.DisplayName ?? t.TechniqueId}", t.XpPerHour,
                $"{t.XpPerRun:0.##} per run ({(t.Primary ? "primary technique" : "secondary: × 0.25")}) × {runs:0.#} runs / h; level {t.Level}/{t.LevelCap}");

        int lvl = ActionCtx.LevelRequired(course, Entity);
        string name = $"{course.DisplayName ?? course.Id} · {path.DisplayName ?? path.Id}";
        return new AgilityResult(course.Id, path.Id, name, course.Icon,
            location is null ? null : data.Get("AgilityLocation", location)?.DisplayName, lvl, level >= lvl,
            runMs / 1000, clean, fails, damage * runs, runs, xp, runs * xp, obstacles.Select(o => o.R).ToList(), items, costs, pa.Breakdown, techniques);
    }

    /// <summary>
    /// ActiveAgilityCoursePath.GetTechniqueExperience (0.11.6): nothing unless the course GivesTechniqueXP. The
    /// primary technique is the most common Technique among the path's obstacles (a group of technique-less
    /// obstacles counts too, so it can be none; ties go to the first one in path order). Every technique of an
    /// obstacle on the path gains max(1, BaseTechniqueExperience × (primary ? 1 : 0.25)) raw XP per completed run.
    /// XP keeps accruing past the LevelCap, but the level stops there.
    /// </summary>
    public static IReadOnlyList<TechniqueXpRate> TechniqueXp(GameData data, GameObject course, GameObject path, double runsPerHour,
        IReadOnlyDictionary<string, double> techniqueXp)
    {
        if (!(course.Json.TryGetProperty("GivesTechniqueXP", out var g) && g.ValueKind == JsonValueKind.True)) return [];
        var used = (path.Json.TryGetProperty("Obstacles", out var os) && os.ValueKind == JsonValueKind.Array ? os.EnumerateArray() : default)
            .Select(x => x.GetString()).OfType<string>().Select(id => data.Get("AgilityObstacle", id)).OfType<GameObject>()
            .Select(o => ActionCtx.Str(o.Json, "Technique")).ToList();
        string? primary = used.GroupBy(t => t ?? "").OrderByDescending(gr => gr.Count()).FirstOrDefault()?.Key;
        double baseXp = ActionCtx.Num(path.Json, "BaseTechniqueExperience");
        var result = new List<TechniqueXpRate>();
        foreach (var tech in data.OfType("AgilityTechnique"))
        {
            string id = used.FirstOrDefault(t => t is not null && data.Get("AgilityTechnique", t) == tech) ?? "";
            if (id.Length == 0) continue;
            bool isPrimary = id == primary;
            double perRun = Math.Max(1, baseXp * (isPrimary ? 1 : 0.25));
            int cap = (int)Math.Max(1, ActionCtx.Num(tech.Json, "LevelCap"));
            double xp = techniqueXp.GetValueOrDefault(id);
            int level = Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(xp, cap);
            double? toNext = level >= cap ? null : Math.Max(0, Melvor.Core.Saves.MoreProgressReader.TechniqueXpFor(level + 1) - xp);
            double perHour = perRun * runsPerHour;
            result.Add(new TechniqueXpRate(id, isPrimary, perRun, perHour, level, cap, xp, toNext,
                toNext is { } n && perHour > 0 ? n / perHour : null));
        }
        return result.OrderByDescending(t => t.Primary).ThenByDescending(t => t.XpPerHour).ToList();
    }

    /// <summary>
    /// Expected total of a per-attempt cost until the path completes. Obstacle i succeeds with P; a success
    /// may skip the next obstacle (its Skip chance); a fail repeats the obstacle (Repeat) or restarts from 0,
    /// adding <paramref name="restartCost"/>. E_i = c_i + p·next_i + (1−p)(r·E_i + (1−r)·(k + E_0)), solved
    /// backwards as E_i = A_i + B_i·E_0.
    /// </summary>
    public static double ExpectedPerRun(IReadOnlyList<(double P, double Skip, double Repeat)> obstacles, Func<int, double> cost, double restartCost = 0)
    {
        int n = obstacles.Count;
        if (n == 0) return 0;
        var A = new double[n + 2];
        var B = new double[n + 2];
        for (int i = n - 1; i >= 0; i--)
        {
            var (p, _, r) = obstacles[i];
            double nA = 0, nB = 0;
            if (i < n - 1)
            {
                double s = obstacles[i + 1].Skip;
                double sA = i + 1 == n - 1 ? 0 : A[i + 2], sB = i + 1 == n - 1 ? 0 : B[i + 2];
                nA = s * sA + (1 - s) * A[i + 1];
                nB = s * sB + (1 - s) * B[i + 1];
            }
            double denom = 1 - (1 - p) * r;
            A[i] = (cost(i) + p * nA + (1 - p) * (1 - r) * restartCost) / denom;
            B[i] = (p * nB + (1 - p) * (1 - r)) / denom;
        }
        return B[0] >= 1 - 1e-12 ? double.PositiveInfinity : A[0] / (1 - B[0]);
    }
}
