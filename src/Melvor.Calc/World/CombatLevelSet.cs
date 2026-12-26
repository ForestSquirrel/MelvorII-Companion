using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// One XP threshold for several combat skills. The first skill identifies the plan
/// throughout. The first unfinished skill drives the next equipment search, even
/// when it earns all its XP as a secondary skill on the current fight.
/// </summary>
public sealed record CombatLevelSet(IReadOnlyList<string> Skills, double Total) : WorldGoal
{
    internal double Left(WorldSnapshot w, string skill) => Math.Max(0, Total - w.Xp.GetValueOrDefault(skill).Value);

    public IReadOnlyList<string> Pending(WorldSnapshot w) => [.. Skills.Where(s => Left(w, s) > 0)];

    internal double RemainingXp(WorldSnapshot w) => Skills.Sum(s => Left(w, s));

    internal double Rate(PlanRow row, string skill) =>
        skill == Skills[0] ? row.XpPerHour : row.XpTo?.GetValueOrDefault(skill) ?? 0;

    // The policy prices inputs up to the next level. Keep those decision rates
    // separate from the actual XP by skill, including XP above the target.
    internal IReadOnlyList<PlanRow> Fights(IWorldRates rates, WorldSnapshot w, string? enemy = null, OptimizerCandidate? current = null)
    {
        var pending = Pending(w);
        if (pending.Count == 0) return [];
        return [.. rates.SharedTraining(w, Skills[0], pending, enemy, current)
            .Select(r => r with { TrainingRate = Rate(r, pending[0]) })];
    }

    internal double ToNextLevel(WorldSnapshot w)
    {
        var skill = Skills.FirstOrDefault(s => Left(w, s) > 0);
        if (skill is null) return 0;
        double xp = w.Xp.GetValueOrDefault(skill).Value;
        int next = ExperienceTable.SkillLevel(xp) + 1;
        return next > ExperienceTable.SkillCap ? Total - xp : Math.Min(Total, ExperienceTable.XpForLevel(next)) - xp;
    }

    // Ordinary levels already trigger a review. A virtual target can fall
    // between decisions. Slayer's discrete XP is handled at the paying kill.
    internal IEnumerable<(string Skill, double Hours)> Thresholds(WorldSnapshot w, PlanRow row)
    {
        foreach (var skill in Skills)
            if ((skill != TrainingObjective.Slayer || row.Slayer.Count == 0) &&
                Left(w, skill) is var left and > 0 && Rate(row, skill) is var rate and > 0)
                yield return (skill, left / rate);
    }
}

/// <summary>One combat XP target has been met. Other skills may still need training.</summary>
public sealed record TrainingTargetReached(string Skill) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 0;
    public override string Key => Skill;
}
