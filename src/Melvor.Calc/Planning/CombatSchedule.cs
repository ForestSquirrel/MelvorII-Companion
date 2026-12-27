// SPDX-License-Identifier: MIT
namespace Melvor.Calc.Planning;

/// <summary>One specific final wave. Each limit applies to the boss's own spawn-to-death ticks.</summary>
public sealed record DungeonTarget(string Id, string Boss, int? TimeMs)
{
    public double? Chance { get; init; }
    public double Rate(DungeonRates? rates) => rates?.Id == Id ? rates.PerHour(Boss, TimeMs) : 0;

    // All timed tasks require one qualifying kill. Independent attempts
    // multiply the probability of missing, even across a gear switch.
    // Whole actions round the finish up to the next complete dungeon run.
    internal double ProgressRate(DungeonRates? rates)
    {
        double wins = Rate(rates);
        if (wins <= 0 || rates is null || TimeMs is null || Chance is not (> 0 and < 1)) return wins;
        double runs = rates.PerHour(Boss);
        double p = (double)rates.Count(Boss, TimeMs) / rates.Count(Boss);
        return p >= Chance.Value ? runs : runs * (double.LogP1(-p) / double.LogP1(-Chance.Value));
    }
}

/// <summary>
/// A combat target as a counter with a predicate: <see cref="Need"/> of <see cref="Measure"/> ("kills", "damage", "hits",
/// "evades", "prayerPoints") on any of <see cref="Enemies"/>, only with <see cref="Style"/> / <see cref="Stance"/> / hits of at least
/// <see cref="MinHit"/> when set.
/// </summary>
public sealed record CombatTarget(string GoalId, double Need, string Measure, IReadOnlySet<string> Enemies, string? Style, string? Stance,
    int? MinHit = null)
{
    public bool RequiresSlayer { get; init; }
    public int MinPrayerCost { get; init; }
    public DungeonTarget? Dungeon { get; init; }
}

/// <summary>
/// A fight configuration: an enemy fought with a style, stance and loadout, and its rates per hour for every measure.
/// <see cref="Style"/> and <see cref="Stance"/> describe the loadout or the known constraints on it.
/// <see cref="HitsPerHour"/> counts hits of ≥ <see cref="MinHit"/>. Other thresholds require measured damage events.
/// <see cref="Factor"/> (0–1] scales the rates when choosing (time to make the fight's supplies), not the block's hours.
/// </summary>
public sealed record CombatConfig(string Key, string EnemyId, string? Style, string? Stance, int? MinHit, double KillsPerHour, double DamagePerHour,
    double HitsPerHour, double EvadesPerHour, double Factor = 1)
{
    public CombatHitRates? HitRates { get; init; }
    public DungeonRates? Dungeon { get; init; }
    public GuildFightRates Guild { get; init; }
    public bool OnSlayerTask { get; init; }
    public PrayerUsage Prayer { get; init; }
}

/// <summary>Hours of one configuration and what it advances per goal id (in each goal's measure).</summary>
public sealed record CombatBlock(CombatConfig Config, double Hours, IReadOnlyDictionary<string, double> Advances);

/// <summary>Blocks in the order they run, and the targets no configuration can advance.</summary>
public sealed record CombatPlan(IReadOnlyList<CombatBlock> Blocks, IReadOnlyList<string> Unreachable);

/// <summary>
/// Concurrent combat targets: choose configurations and hours so every counter reaches its need in the least total time
/// (a covering LP: minimise Σ t_c with Σ rate[c][g]·t_c ≥ need[g]). Solved greedily: repeatedly take the configuration
/// that advances the most of the targets' remaining share per hour (each target's rate ÷ its need), run it until one
/// of the targets it advances completes, and repeat.
/// </summary>
public static class CombatSchedule
{
    public static bool Admits(CombatConfig c, CombatTarget t) =>
        t.Enemies.Contains(c.EnemyId)
        && t.Dungeon?.Id == c.Dungeon?.Id && (t.Dungeon is null || t.Dungeon.Boss == c.EnemyId)
        && (!t.RequiresSlayer || c.OnSlayerTask)
        && c.Prayer.BaseCost >= t.MinPrayerCost
        && (t.Style is null || t.Style == c.Style)
        && (t.Stance is null || t.Stance == c.Stance)
        && (t.MinHit is null || t.MinHit == c.MinHit || c.HitRates is not null);

    /// <summary>The target's measure per hour in this configuration (0 when it doesn't count there).</summary>
    public static double Rate(CombatConfig c, CombatTarget t) => !Admits(c, t) ? 0 : t.Measure switch
    {
        "kills" when t.Dungeon is { } d => d.ProgressRate(c.Dungeon),
        "damage" => c.DamagePerHour,
        "hits" when t.MinHit is { } min && min != c.MinHit => c.HitRates!.AtLeast(min),
        "hits" => c.HitsPerHour,
        "evades" => c.EvadesPerHour,
        "prayerPoints" => c.Prayer.CreditPerHour,
        "kills" or "slayerCoins" or "slayerXp" => c.KillsPerHour,
        _ => c.Guild.Rate(t.Measure),
    };

    /// <summary>
    /// The greedy step, shared by <see cref="Solve"/> and the world model's combat run: among <paramref name="configs"/>,
    /// the one advancing the most of the unfinished targets' share per hour (each target's rate ÷ its need, × the
    /// configuration's <see cref="CombatConfig.Factor"/>), and the hours until the first target it advances is done
    /// (from <paramref name="left"/>, goal id → measure still needed). Null when none advances an unfinished target.
    /// </summary>
    public static (CombatConfig Config, double Hours)? Pick(IReadOnlyList<CombatTarget> targets, IReadOnlyDictionary<string, double> left,
        IReadOnlyList<CombatConfig> configs)
    {
        CombatConfig? best = null;
        double bestScore = 0;
        foreach (var c in configs)
        {
            double score = 0;
            foreach (var t in targets)
                if (left[t.GoalId] > 1e-9 && Rate(c, t) is var r and > 0) score += r / t.Need;
            score *= c.Factor;
            if (score > bestScore + 1e-12) (best, bestScore) = (c, score);
        }
        if (best is null) return null;
        double run = double.PositiveInfinity;
        foreach (var t in targets)
            if (left[t.GoalId] > 1e-9 && Rate(best, t) is var r and > 0) run = Math.Min(run, left[t.GoalId] / r);
        return double.IsFinite(run) ? (best, run) : null;
    }

    /// <summary>The targets no configuration advances (they can't be reached).</summary>
    public static List<string> Unreachable(IReadOnlyList<CombatTarget> targets, IReadOnlyList<CombatConfig> configs) =>
        targets.Where(t => t.Need > 0 && !configs.Any(c => Rate(c, t) > 0)).Select(t => t.GoalId).ToList();

    public static CombatPlan Solve(IReadOnlyList<CombatTarget> targets, IReadOnlyList<CombatConfig> configs)
    {
        var left = targets.ToDictionary(t => t.GoalId, t => Math.Max(0, t.Need), StringComparer.Ordinal);
        var unreachable = Unreachable(targets, configs);
        foreach (var id in unreachable) left[id] = 0;
        var hours = new Dictionary<string, double>(StringComparer.Ordinal);
        var advances = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        var order = new List<CombatConfig>();
        for (int round = 0; round < 4 * targets.Count + 8; round++)
        {
            if (Pick(targets, left, configs) is not var (best, run)) break;
            if (!hours.ContainsKey(best.Key))
            {
                order.Add(best);
                advances[best.Key] = new Dictionary<string, double>(StringComparer.Ordinal);
            }
            hours[best.Key] = hours.GetValueOrDefault(best.Key) + run;
            foreach (var t in targets)
            {
                if (left[t.GoalId] <= 1e-9 || Rate(best, t) is not (var r and > 0)) continue;
                double done = Math.Min(left[t.GoalId], r * run);
                left[t.GoalId] -= done;
                advances[best.Key][t.GoalId] = advances[best.Key].GetValueOrDefault(t.GoalId) + done;
            }
        }
        return new CombatPlan(order.Select(c => new CombatBlock(c, hours[c.Key], advances[c.Key])).ToList(), unreachable);
    }
}
