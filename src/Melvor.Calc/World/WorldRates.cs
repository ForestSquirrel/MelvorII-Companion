using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// The event loop's rate functions: a skill's activities (calculator rows) for the player a snapshot describes.
/// Rows depend on the snapshot only, so a changed snapshot (a level-up, an item) gives changed rates.
/// </summary>
public interface IWorldRates
{
    /// <summary>The skill entity of a calculator key, or null.</summary>
    string? SkillEntity(string skillKey);

    /// <summary>The skill's rows for the player in <paramref name="world"/>.</summary>
    IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey);

    /// <summary>An Agility technique's level cap (1 when unknown).</summary>
    int TechniqueCap(string techniqueId);

    /// <summary>The calculator key of a skill entity (for the unlocks of a level a lane's XP reached), or null.</summary>
    string? SkillKey(string entity) => null;
}

/// <summary>
/// <see cref="IWorldRates"/> over the planner's rates: rows for the snapshot's XP (and technique XP for Agility, as
/// the planner asks), with per-skill calculator options. What the equivalence gate runs both engines on.
/// </summary>
public sealed class PlanRatesWorld(IPlanRates rates, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? options = null,
    IEnumerable<string>? skillKeys = null) : IWorldRates
{
    private readonly Dictionary<string, string> _keyOf = (skillKeys ?? []).Select(k => (Key: k, Entity: rates.SkillEntity(k)))
        .Where(x => x.Entity is not null).GroupBy(x => x.Entity!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal);

    public string? SkillKey(string entity) => _keyOf.GetValueOrDefault(entity);

    public string? SkillEntity(string skillKey) => rates.SkillEntity(skillKey);

    public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
    {
        var xp = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (k, v) in world.Xp) xp[k] = v.Value;
        if (skillKey == "agility")
            foreach (var (k, v) in world.Techniques) xp[k] = v.Value;
        return rates.Rows(skillKey, xp, options?.GetValueOrDefault(skillKey));
    }

    public int TechniqueCap(string techniqueId) => rates.Technique(techniqueId)?.Cap ?? 1;
}
