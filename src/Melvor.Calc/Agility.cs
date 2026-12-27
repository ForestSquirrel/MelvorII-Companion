// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record AgilityObstacleResult(string Id, string Name, string? Technique, int TechniqueLevel, double Difficulty,
    double SuccessChance, double IntervalMs, double Damage, bool Shortcut = false);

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
/// One course path = obstacles in order. Obstacle success: shortcut → 1 (and no time), trap → clamp(0.8 + flat, 0, 0.95),
/// no technique → 0.6, otherwise 0.95^(d/2) with d = max(0, difficulty − technique level + 1). A success may
/// skip the next obstacle; a fail damages (unless avoided) and restarts the path (paying the entry cost
/// again) unless "repeat failed obstacle" rolls. When the technique level ≥ difficulty its DifficultyMet
/// bonuses apply to that obstacle. Expected time per completed run is solved exactly as a Markov chain.
/// Obstacle reward (Agility Marks): rolled at completion from one random obstacle's own stats (so its
/// DifficultyMet technique bonuses, e.g. Jumping's +1 quantity, count), collected next run when that
/// obstacle is passed, skipped or short-cut; see <see cref="RewardCollectChance"/>.
/// Technique XP (<see cref="TechniqueXp"/>): on each completed run of a course with GivesTechniqueXP, every
/// technique used by one of the path's obstacles gains raw max(1, BaseTechniqueExperience × (primary ? 1 : 0.25)).
/// </summary>
public static class Agility
{
    public const string Entity = "MelvorBase:Agility";
    private const string StatsType = "MelvorBase:Agility";

    // ActiveAgilityObstacle.UpdateTechniqueDifficultyModifiers checks every technique, including
    // those that don't train on this path. Preserve the game's registration and summation order.
    private static ModifierSet DifficultyBonuses(GameData data, ModifierSet mods, IReadOnlyDictionary<string, double> xp, double difficulty)
    {
        var result = mods;
        foreach (var other in data.OfType("AgilityTechnique"))
        {
            int cap = (int)Math.Max(1, ActionCtx.Num(other.Json, "LevelCap"));
            int level = Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(xp.GetValueOrDefault(GameData.Qualify("MelvorBase", other.Id)), cap);
            if (level < difficulty || !other.Json.TryGetProperty("DifficultyMetBonuses", out var dm) || dm.ValueKind != JsonValueKind.Array) continue;
            if (ReferenceEquals(result, mods)) { result = new ModifierSet(); result.AddEntries(mods); }
            result.Add(new ModifierSource("Technique", $"{other.DisplayName} {level} ≥ difficulty {difficulty:0}"), dm);
        }
        return result;
    }

    public static IReadOnlyList<AgilityResult> All(GameData data, Skills skills, ModifierSet mods, int level,
        IReadOnlyDictionary<string, double> techniqueXp, IReadOnlySet<(string Path, string Obstacle)>? shortcuts = null)
    {
        var bonuses = new Dictionary<double, ModifierSet>();
        return data.OfType("AgilityCourse")
            .SelectMany(c => (c.Json.TryGetProperty("Paths", out var ps) && ps.ValueKind == JsonValueKind.Array ? ps.EnumerateArray() : default)
                .Select(p => p.GetString()).OfType<string>().Select(pid => data.Get("AgilityCoursePath", pid)).OfType<GameObject>()
                .Select(p => Calculate(data, c, p, mods, level, techniqueXp, shortcuts, bonuses)))
            .OrderBy(r => r.LevelRequired).ThenBy(r => r.Name).ToList();
    }

    public static AgilityResult Calculate(GameData data, GameObject course, GameObject path, ModifierSet mods, int level,
        IReadOnlyDictionary<string, double> techniqueXp, IReadOnlySet<(string Path, string Obstacle)>? shortcuts = null) =>
        Calculate(data, course, path, mods, level, techniqueXp, shortcuts, []);

    private static AgilityResult Calculate(GameData data, GameObject course, GameObject path, ModifierSet mods, int level,
        IReadOnlyDictionary<string, double> techniqueXp, IReadOnlySet<(string Path, string Obstacle)>? shortcuts,
        Dictionary<double, ModifierSet> bonuses)
    {
        string? location = ActionCtx.Str(course.Json, "Location");
        var pa = new ActionCtx(mods, Entity, StatsType, "Action", ("Course", course.Id), ("Location", location), ("Path", path.Id));

        // Obstacle reward table of the path (AgilityActionStats.BaseObstacleRewards), resolved per obstacle below.
        var baseRewards = path.Json.TryGetProperty("RandomObstacleProducts", out var rp) && rp.ValueKind == JsonValueKind.Array
            ? rp.EnumerateArray().Select(x => (Item: x.GetProperty("Item").GetString()!, Chance: ActionCtx.Num(x, "Chance"), Qty: ActionCtx.Num(x, "Quantity"))).ToList()
            : [];
        var obstacles = new List<(GameObject O, double P, double T, double Skip, double Repeat, double DamageExp, double Keep,
            (string Item, double Chance, int Qty)? Reward, AgilityObstacleResult R)>();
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
            double difficulty = Math.Max(0, ActionCtx.Num(j, "Difficulty") + mods.QueryTotal(StatsType, "FlatObstacleDifficulty", baseCtx.Context));
            // All paths here share the same gear and technique levels. Only difficulty determines which
            // bonus entries to add. The obstacle's own context still filters every query on those entries.
            if (!bonuses.TryGetValue(difficulty, out var omods))
                bonuses[difficulty] = omods = DifficultyBonuses(data, mods, techniqueXp, difficulty);
            double Stat(string name, string? global = null) => omods.QueryTotal(StatsType, name, baseCtx.Context, null, global);
            bool trap = j.TryGetProperty("IsTrap", out var it) && it.ValueKind == JsonValueKind.True;
            // A shortcut completes the obstacle on arrival: certain success, no interval (StartNextObstacle, GetTotalInterval).
            bool shortcut = shortcuts?.Contains((path.Id, o.Id)) == true;
            double p = shortcut ? 1 : trap ? Math.Clamp(0.8 + Stat("FlatTrapSuccessChance"), 0, 0.95)
                : technique is null ? 0.6
                : Math.Max(0, difficulty - tl + 1) is var d && d > 0 ? Math.Clamp(Math.Pow(0.95, d / 2), 0, 1) : 1;
            double t = shortcut ? 0 : Math.Floor((ActionCtx.Num(j, "BaseInterval") + Stat("FlatInterval", "GlobalFlatActionInterval"))
                * (1 + Stat("PercentInterval", "GlobalPercentActionInterval")));
            double dmg = Math.Max(1, Math.Floor(ActionCtx.Num(j, "Damage") * (1 + Stat("PercentDamageTaken"))));
            double avoid = Math.Clamp(Stat("AvoidDamageChance"), 0, 1);
            // DamagePlayer rolls uniformly from 1 through GetDamage. The
            // maximum belongs in the risk check, the mean in the food rate.
            obstacles.Add((o, p, t, Math.Clamp(Stat("SkipObstacleChance"), 0, 1), Math.Clamp(Stat("RepeatFailedObstacleChance"), 0, 1),
                (1 + dmg) / 2 * (1 - avoid), Stat("KeepObstacleRewardOnFail"), ObstacleReward(omods, baseCtx.Context, baseRewards),
                new AgilityObstacleResult(o.Id, o.DisplayName ?? o.Id, tech?.DisplayName, tl, difficulty, p, t, dmg, shortcut)));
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
        if (cj.TryGetProperty("TimedCompletionRewards", out var tr) && tr.ValueKind == JsonValueKind.Array && n > 0)
        {
            // GrantTimedCompletionRewards: the run's time is counted from the last (re)start of the path; tiers are
            // tried fastest first and only the first one the time beats rolls its chance (a miss gives nothing).
            var tiers = tr.EnumerateArray().OrderBy(x => ActionCtx.Num(x, "TimeInMS")).ToList();
            var dist = RunTimeDistribution(obstacles.Select(o => (o.P, o.Skip, o.Repeat, Ticks(o.T))).ToList());
            var share = new double[tiers.Count];
            foreach (var (ticks, prob) in dist)
            {
                double ms = ticks * TickMs;
                int k = tiers.FindIndex(x => !(ms > ActionCtx.Num(x, "TimeInMS")));
                if (k >= 0) share[k] += prob;
            }
            var parts = new List<string>();
            for (int k = 0; k < tiers.Count; k++)
            {
                double limit = ActionCtx.Num(tiers[k], "TimeInMS") / 1000;
                parts.Add($"under {limit:0.#}s: {share[k]:P1} of runs × {ActionCtx.Num(tiers[k], "Chance"):P1}");
                if (share[k] <= 0 || !tiers[k].TryGetProperty("Items", out var ti) || ti.ValueKind != JsonValueKind.Array) continue;
                foreach (var x in ti.EnumerateArray())
                {
                    double ch = share[k] * ActionCtx.Num(tiers[k], "Chance");
                    items.Add(new ItemRate(x.GetProperty("Item").GetString()!, runs * ch * ActionCtx.Num(x, "Quantity"), ch,
                        (int)ActionCtx.Num(x, "Quantity"), $"run under {limit:0.#}s ({share[k]:P0} of runs)"));
                }
            }
            double expectedTicks = dist.Sum(kv => kv.Key * kv.Value);
            pa.Add("Timed rewards", expectedTicks * TickMs, "completing run's time since the last restart (fails before it restart the clock; "
                + "repeats add time; skips and shortcuts take none); only the fastest tier it beats rolls: " + string.Join("; ", parts));
        }
        // Obstacle reward (ActiveAgilityCoursePath.RollNewObstacleReward / CollectCurrentObstacleReward): each
        // completion picks a uniformly random obstacle and rolls that obstacle's ObstacleRewards; the reward is
        // collected during the next run when that obstacle is completed (passed, skipped or short-cut), doubled
        // on the path's DoublingChance, and lost on a fail before it unless the failing obstacle keeps it.
        var collect = new double[n];
        if (n > 0)
        {
            var keep = obstacles.Select(o => o.Keep > 0).ToList();
            var byItem = new Dictionary<string, (double PerRun, double Chance, int MinQ, int MaxQ)>(StringComparer.Ordinal);
            for (int j = 0; j < n; j++)
            {
                collect[j] = RewardCollectChance(chain, keep, j);
                if (obstacles[j].Reward is not { } rw) continue;
                double ch = rw.Chance * collect[j] / n;
                var cur = byItem.TryGetValue(rw.Item, out var c0) ? c0 : (PerRun: 0.0, Chance: 0.0, MinQ: int.MaxValue, MaxQ: 0);
                byItem[rw.Item] = (cur.PerRun + ch * rw.Qty * (1 + dbl), cur.Chance + ch, Math.Min(cur.MinQ, rw.Qty), Math.Max(cur.MaxQ, rw.Qty));
            }
            foreach (var (item, v) in byItem)
            {
                items.Add(new ItemRate(item, runs * v.PerRun, v.Chance, v.MaxQ,
                    v.MinQ == v.MaxQ ? "obstacle reward" : $"obstacle reward ({v.MinQ}–{v.MaxQ} by obstacle)"));
                pa.Add($"Obstacle reward: {data.Get("Item", item)?.DisplayName ?? item}", v.PerRun,
                    $"per run: Σ over {n} obstacles of 1/{n} × chance × collected × quantity × (1 + doubling {dbl:P0})");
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

        for (int i = 0; i < n; i++)
        {
            var o = obstacles[i];
            string reward = o.Reward is { } rw ? $", reward {rw.Qty}× at {rw.Chance:P1}, collected {collect[i]:P1}" : "";
            pa.Add($"Obstacle: {o.R.Name}", o.P, o.R.Shortcut ? $"shortcut: always passes, no time{reward}"
                : $"{(o.R.Technique is null ? "no technique" : $"{o.R.Technique} {o.R.TechniqueLevel} vs difficulty {o.R.Difficulty}")}, {o.T} ms, damage {o.R.Damage}{reward}");
        }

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
    /// One obstacle's resolved reward (AgilityActionStats.GetObstacleRewards, queried in the obstacle's own
    /// context): chance clamp((base + flat) × (1 + increased), 0, 1), quantity max(1, (int)((base + flat) × (1 + percent))).
    /// RollNewObstacleReward walks the rewards by ascending chance without a break, so any hit (total chance)
    /// ends on the last, highest-chance entry.
    /// </summary>
    private static (string Item, double Chance, int Qty)? ObstacleReward(ModifierSet mods, IReadOnlySet<string> context,
        IReadOnlyList<(string Item, double Chance, double Qty)> baseRewards)
    {
        if (baseRewards.Count == 0) return null;
        double flatC = mods.QueryTotal(StatsType, "FlatObstacleRewardChance", context);
        double incC = mods.QueryTotal(StatsType, "IncreasedObstacleRewardChance", context);
        double flatQ = mods.QueryTotal(StatsType, "FlatObstacleRewardQuantity", context);
        double pctQ = mods.QueryTotal(StatsType, "PercentObstacleRewardQuantity", context);
        var list = baseRewards.Select(x => (x.Item, Chance: Math.Clamp((x.Chance + flatC) * (1 + incC), 0, 1),
            Qty: Math.Max(1, (int)((x.Qty + flatQ) * (1 + pctQ))))).OrderBy(x => x.Chance).ToList();
        var last = list[^1];
        return (last.Item, Math.Min(1, list.Sum(x => x.Chance)), last.Qty);
    }

    /// <summary>
    /// Chance that a reward pending on obstacle <paramref name="target"/> is collected during the next run.
    /// From obstacle i: success (P) collects at the target, else moves on, where the next obstacle may be
    /// skipped (a skipped target is collected too); a fail loses the reward unless that obstacle keeps it
    /// (<paramref name="keep"/>), and then repeats (Repeat) or restarts from 0.
    /// V_i = P·next_i + (1−P)·keep_i·(r·V_i + (1−r)·V_0), solved backwards as V_i = A_i + B_i·V_0.
    /// </summary>
    public static double RewardCollectChance(IReadOnlyList<(double P, double Skip, double Repeat)> obstacles, IReadOnlyList<bool> keep, int target)
    {
        var A = new double[target + 2];
        var B = new double[target + 2];
        for (int i = target; i >= 0; i--)
        {
            var (p, _, r) = obstacles[i];
            double nA = 1, nB = 0;
            if (i < target)
            {
                double s = obstacles[i + 1].Skip;
                double sA = i + 1 == target ? 1 : A[i + 2], sB = i + 1 == target ? 0 : B[i + 2];
                nA = s * sA + (1 - s) * A[i + 1];
                nB = s * sB + (1 - s) * B[i + 1];
            }
            double k = keep[i] ? 1 : 0;
            double denom = 1 - (1 - p) * k * r;
            if (denom <= 1e-12) return 0;
            A[i] = p * nA / denom;
            B[i] = (p * nB + (1 - p) * k * (1 - r)) / denom;
        }
        return B[0] >= 1 - 1e-12 ? 0 : Math.Clamp(A[0] / (1 - B[0]), 0, 1);
    }

    private const double TickMs = 1000.0 / 60;
    private static long Ticks(double ms) => ms <= 0 ? 0 : Math.Max(1, (long)Math.Round(ms / TickMs, MidpointRounding.ToEven));

    /// <summary>
    /// Distribution of the completing run's time in ticks (ActiveAgilityCoursePath.CurrentTick, reset by every
    /// restart): the path attempt that completes passes each obstacle after k tries (k − 1 failed tries that
    /// rolled "repeat"), each try taking that obstacle's interval; a skipped obstacle (rolled on arrival after a
    /// non-skipped completion) and a shortcut (interval 0) add nothing. Normalised over completing attempts.
    /// </summary>
    public static Dictionary<long, double> RunTimeDistribution(IReadOnlyList<(double P, double Skip, double Repeat, long Ticks)> obstacles)
    {
        int n = obstacles.Count;
        var done = new Dictionary<long, double>();
        if (n == 0) return done;
        var at = new Dictionary<long, double>[n];
        for (int i = 0; i < n; i++) at[i] = [];
        at[0][0] = 1;
        static void Add(Dictionary<long, double> d, long t, double p) => d[t] = d.GetValueOrDefault(t) + p;
        for (int i = 0; i < n; i++)
        {
            var (p, _, r, ticks) = obstacles[i];
            if (p <= 0) continue;
            // Tries until a success without a restart: P(k) = ((1 − p)·r)^(k−1)·p.
            var tries = new List<(long Extra, double P)>();
            double q = (1 - p) * r, pk = p;
            for (int k = 1; k <= 1000 && pk > 1e-15; k++, pk *= q) tries.Add((k * ticks, pk));
            foreach (var (t, mass) in at[i])
                foreach (var (extra, pt) in tries)
                {
                    long t2 = t + extra;
                    double m = mass * pt;
                    if (i == n - 1) { Add(done, t2, m); continue; }
                    double skip = obstacles[i + 1].Skip;
                    if (skip > 0)
                    {
                        if (i + 1 == n - 1) Add(done, t2, m * skip);
                        else Add(at[i + 2], t2, m * skip);
                    }
                    Add(at[i + 1], t2, m * (1 - skip));
                }
        }
        double total = done.Values.Sum();
        if (total <= 0) return [];
        return done.ToDictionary(kv => kv.Key, kv => kv.Value / total);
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
