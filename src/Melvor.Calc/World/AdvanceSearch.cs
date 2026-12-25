using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// Effective level (EVENT_WORLD_MODEL §4.8): a continuous level from XP, exact at whole levels — the whole level from the
/// game's table plus the fraction of the way to the next in XP. A step of 7 is about one XP doubling past the low levels.
/// </summary>
public static class EffectiveLevel
{
    public static double Of(double xp, int cap = Planner.LevelCap)
    {
        int l = ExperienceTable.LevelFromXp(xp, cap);
        if (l >= cap) return cap;
        double lo = ExperienceTable.XpForLevel(l), hi = ExperienceTable.XpForLevel(l + 1);
        return l + Math.Clamp((xp - lo) / (hi - lo), 0, 1);
    }

    public static double Xp(double level, int cap = Planner.LevelCap)
    {
        level = Math.Clamp(level, 1, cap);
        int l = (int)Math.Floor(level);
        if (l >= cap) return ExperienceTable.XpForLevel(cap);
        double lo = ExperienceTable.XpForLevel(l), hi = ExperienceTable.XpForLevel(l + 1);
        return lo + (level - l) * (hi - lo);
    }
}

/// <summary>A reference goal: a skill's XP to reach (one effective-level step from now, by default).</summary>
public sealed record ReferenceGoal(string SkillKey, string Entity, double Xp);

/// <summary>
/// Advance mode (EVENT_WORLD_MODEL §4.8): with no goal, what to do for the next <c>H</c> hours — the plan whose end state
/// saves the most hours on a fixed set of reference goals. A goal's leaf estimate is its XP left over the best XP per hour
/// at the state (cached rows, no new combat search); hours saved are the estimates at the start less those at the end,
/// summed. The set is finite and fixed for a solve (no "until the cap" inflation).
/// </summary>
public static class AdvanceSearch
{
    public const double DefaultStep = 7;

    /// <summary>The generated reference goals: each skill's effective level plus <paramref name="step"/>, capped; skills at the cap have none.</summary>
    public static IReadOnlyList<ReferenceGoal> Goals(WorldSnapshot world, IWorldRates rates, IEnumerable<string> skillKeys, double step = DefaultStep)
    {
        var list = new List<ReferenceGoal>();
        foreach (var key in skillKeys)
        {
            if (rates.SkillEntity(key) is not { } e) continue;
            double xp = world.Xp.TryGetValue(e, out var f) ? f.Value : 0;
            double now = EffectiveLevel.Of(xp);
            if (now >= Planner.LevelCap) continue;
            list.Add(new ReferenceGoal(key, e, EffectiveLevel.Xp(Math.Min(now + step, Planner.LevelCap))));
        }
        return list;
    }

    /// <summary>Hours a goal still needs at the state's best XP per hour (infinite when nothing gives XP).</summary>
    public static double Estimate(WorldSnapshot world, IWorldRates rates, ReferenceGoal g)
    {
        double xp = world.Xp.TryGetValue(g.Entity, out var f) ? f.Value : 0;
        if (xp >= g.Xp) return 0;
        double rate = Planner.PickFastest(rates.Rows(world, g.SkillKey))?.XpPerHour ?? 0;
        return rate > 0 ? (g.Xp - xp) / rate : double.PositiveInfinity;
    }

    /// <summary>Hours saved on the goals from <paramref name="from"/> to <paramref name="to"/> (goals with no rate at the start are left out).</summary>
    public static double Saved(WorldSnapshot from, WorldSnapshot to, IWorldRates rates, IReadOnlyList<ReferenceGoal> goals)
    {
        double saved = 0;
        foreach (var g in goals)
        {
            double a = Estimate(from, rates, g);
            if (!double.IsFinite(a)) continue;
            double b = Estimate(to, rates, g);
            saved += double.IsFinite(b) ? a - b : 0;
        }
        return saved;
    }

    /// <summary>One skill's best plan for the horizon and the hours it saves on the reference goals.</summary>
    public sealed record SkillPlan(string SkillKey, SearchResult Search, double BaselineSaved, double Saved);

    /// <summary>The skill to train for the horizon, with every skill's plan, and the reference goals measured.</summary>
    public sealed record Result(SkillPlan? Best, IReadOnlyList<SkillPlan> Skills, IReadOnlyList<ReferenceGoal> Goals);

    /// <summary>
    /// For each skill, the searched plan of <paramref name="hours"/> on it (upgrades and activities as in goal mode, scored by
    /// hours saved); the skill whose plan saves the most wins. Options' horizon is set to <paramref name="hours"/>.
    /// </summary>
    public static Result Solve(WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades, IEnumerable<string> skillKeys, double hours,
        IActivityPolicy policy, SearchOptions? options = null, IReadOnlyList<ReferenceGoal>? goals = null)
    {
        var keys = skillKeys.ToList();
        var o = options ?? new SearchOptions();
        o = o with { Loop = o.Loop with { HorizonHours = hours, FitSuppliesToHorizon = true } };
        goals ??= Goals(start, rates, keys);
        var plans = new List<SkillPlan>();
        foreach (var key in keys)
        {
            o.Fork.Cancellation.ThrowIfCancellationRequested();
            if (rates.SkillEntity(key) is not { } e || Planner.PickFastest(rates.Rows(start, key)) is null) continue;
            var goal = new WorldGoal.Xp(e, ExperienceTable.XpForLevel(Planner.LevelCap));
            var r = HorizonSearch.Search(start, rates, upgrades, key, goal, policy, o, run => -Saved(start, run.End, rates, goals), lucky: false);
            plans.Add(new SkillPlan(key, r, -r.BaselineScore, -r.BestScore));
        }
        return new Result(plans.OrderByDescending(p => p.Saved).FirstOrDefault(), plans, goals);
    }
}
