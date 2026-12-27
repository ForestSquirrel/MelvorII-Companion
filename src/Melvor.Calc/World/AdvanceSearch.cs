// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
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
public sealed record ReferenceGoal(string SkillKey, string Entity, double Xp)
{
    /// <summary>Value combat XP at the opening fight's rate throughout the comparison. Zero means no eligible fight.</summary>
    public double? CombatXpPerHour { get; init; }
}

/// <summary>
/// Advance mode (EVENT_WORLD_MODEL §4.8): with no goal, what to do for the next <c>H</c> hours — the plan whose end state
/// saves the most hours on a fixed set of reference goals. Use cached skilling rates at each leaf. Combat XP gets a
/// fixed price from the start, even if a fight exhausts the last assignment. No leaf needs a combat search.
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
            double now = EffectiveLevel.Of(xp, ExperienceTable.SkillCap);
            if (now >= ExperienceTable.SkillCap) continue;
            list.Add(new ReferenceGoal(key, e, EffectiveLevel.Xp(now + step, ExperienceTable.SkillCap)));
        }
        return list;
    }

    // Older lists can include several levels for one skill. Count that XP once.
    private static IEnumerable<ReferenceGoal> Highest(IReadOnlyList<ReferenceGoal> goals) =>
        goals.GroupBy(g => g.SkillKey, StringComparer.Ordinal).Select(group => group.MaxBy(g => g.Xp)!);

    private static ReferenceGoal AtStart(WorldSnapshot start, IWorldRates rates, ReferenceGoal goal)
    {
        if (!WorldCombat.IsTraining(goal.SkillKey)) return goal;
        double rate = start.Xp.GetValueOrDefault(goal.Entity).Value >= goal.Xp
            ? 0 : Planner.PickFastest(rates.Rows(start, goal.SkillKey))?.XpPerHour ?? 0;
        return goal with { CombatXpPerHour = double.IsFinite(rate) && rate > 0 ? rate : 0 };
    }

    /// <summary>Hours to the reference at its comparison rate, infinite when nothing gives XP.</summary>
    public static double Estimate(WorldSnapshot world, IWorldRates rates, ReferenceGoal g)
    {
        double xp = world.Xp.TryGetValue(g.Entity, out var f) ? f.Value : 0;
        if (xp >= g.Xp) return 0;
        double rate = g.CombatXpPerHour ?? Planner.PickFastest(rates.Rows(world, g.SkillKey))?.XpPerHour ?? 0;
        return rate > 0 ? (g.Xp - xp) / rate : double.PositiveInfinity;
    }

    /// <summary>XP credited to a combat reference. Extra XP above the target has no value here.</summary>
    public static double CreditedXp(WorldSnapshot from, WorldSnapshot to, ReferenceGoal goal) =>
        Math.Max(0, Math.Min(to.Xp.GetValueOrDefault(goal.Entity).Value, goal.Xp) - from.Xp.GetValueOrDefault(goal.Entity).Value);

    /// <summary>One skill's contribution to a window result. Unavailable goals cannot earn credit.</summary>
    public static double SavedOn(WorldSnapshot from, WorldSnapshot to, IWorldRates rates, ReferenceGoal g)
    {
        if (g.CombatXpPerHour is null) g = AtStart(from, rates, g);
        return Contribution(from, to, rates, g, Estimate(from, rates, g));
    }

    private static double Contribution(WorldSnapshot from, WorldSnapshot to, IWorldRates rates, ReferenceGoal g, double opening)
    {
        if (!double.IsFinite(opening)) return 0;
        if (g.CombatXpPerHour is { } rate) return rate > 0 ? CreditedXp(from, to, g) / rate : 0;
        double b = Estimate(to, rates, g);
        return double.IsFinite(b) ? opening - b : 0;
    }

    /// <summary>Sum the hours saved on the fixed set of references returned by the solve.</summary>
    public static double Saved(WorldSnapshot from, WorldSnapshot to, IWorldRates rates, IReadOnlyList<ReferenceGoal> goals)
    {
        double saved = 0;
        foreach (var g in Highest(goals)) saved += SavedOn(from, to, rates, g);
        return saved;
    }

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
        var keys = skillKeys.Distinct(StringComparer.Ordinal).ToList();
        var o = options ?? new SearchOptions();
        o = o with { Loop = o.Loop with { HorizonHours = hours, FitSuppliesToHorizon = true } };
        // Every candidate starts at the same save. Price that side of the comparison once.
        var opening = new List<(ReferenceGoal Goal, double Hours)>();
        foreach (var reference in Highest(goals ?? Goals(start, rates, keys)))
        {
            o.Fork.Cancellation.ThrowIfCancellationRequested();
            var g = AtStart(start, rates, reference);
            opening.Add((g, Estimate(start, rates, g)));
        }
        goals = [.. opening.Select(o => o.Goal)];
        double Score(WorldRun run)
        {
            double saved = 0;
            foreach (var (goal, value) in opening) saved += Contribution(start, run.End, rates, goal, value);
            return -saved;
        }
        var plans = new List<SkillPlan>();
        foreach (var key in keys)
        {
            o.Fork.Cancellation.ThrowIfCancellationRequested();
            if (rates.SkillEntity(key) is not { } e) continue;
            double target = ExperienceTable.XpForLevel(Planner.LevelCap);
            if (WorldCombat.IsTraining(key))
            {
                // A requested fight can train several skills. Stop at its own goal or the
                // window, whichever happens first. Following uses this same XP target.
                if (goals.FirstOrDefault(g => g.SkillKey == key) is not { CombatXpPerHour: > 0 } reference) continue;
                target = reference.Xp;
            }
            else if (Planner.PickFastest(rates.Rows(start, key)) is null) continue;
            var goal = new WorldGoal.Xp(e, target);
            var r = HorizonSearch.Search(start, rates, upgrades, key, goal, policy, o, Score, lucky: false);
            plans.Add(new SkillPlan(key, r, -r.BaselineScore, -r.BestScore));
        }
        return new Result(plans.OrderByDescending(p => p.Saved).FirstOrDefault(), plans, goals);
    }
}
