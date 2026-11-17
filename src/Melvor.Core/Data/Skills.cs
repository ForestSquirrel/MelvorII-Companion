using System.Text.Json;
using Melvor.Core.Index;

namespace Melvor.Core.Data;

/// <summary>
/// Which skill an action/source object belongs to, plus readable requirements.
/// Most skills list their recipes in EntityConfig ("Recipes": [{ "Id": … }]); the rest are known by
/// source type. Skill pages have no display name or icon in the data: names come from the id,
/// icons from Assets/Icons/&lt;Skill&gt;.png.
/// </summary>
public sealed class Skills
{
    private static readonly Dictionary<string, string> TypeDefaults = new(StringComparer.Ordinal)
    {
        ["Enemy"] = "MelvorBase:Combat",
        ["Dungeon"] = "MelvorBase:Combat",
        ["CombatArea"] = "MelvorBase:Combat",
        ["MagicSpell"] = "MelvorBase:Magic",
        ["HuntingAnimal"] = "MelvorBase:Hunting",
        ["HuntingAnimalSpecies"] = "MelvorBase:Hunting",
        ["RanchingAnimal"] = "MelvorBase:Ranching",
        ["RanchingEnclosure"] = "MelvorBase:Ranching",
        ["RanchingEnclosureUpgrade"] = "MelvorBase:Ranching",
        ["AgilityCourse"] = "MelvorBase:Agility",
        ["AgilityCoursePath"] = "MelvorBase:Agility",
        ["AstrologyItemEvent"] = "MelvorBase:Astrology",
        ["AstralOfferingsRewardMode"] = "MelvorBase:Astrology",
        ["FiremakingEvent"] = "MelvorBase:Firemaking",
        ["GrainMillRecipe"] = "MelvorBase:Farming",
        ["ThievingRecipe"] = "MelvorBase:Thieving",
    };

    private readonly Dictionary<(string Type, string Id), string> _bySource = [];

    public Skills(GameData data, ReverseIndex index)
    {
        // EntityConfig|Recipes[].Id: the id alone is ambiguous across types, so take the recipe type
        // that all of a skill's listed ids share (e.g. Smithing → ArtisanRecipe).
        foreach (var g in index.RawEdges
                     .Where(e => e.SourceType == GameData.EntityConfigType && e.Path == "Recipes[].Id")
                     .GroupBy(e => e.SourceId))
        {
            var shared = g.Select(e => e.TargetTypes.Where(t => t.EndsWith("Recipe", StringComparison.Ordinal)).ToHashSet())
                .Aggregate((a, b) => { a.IntersectWith(b); return a; });
            if (shared.Count != 1) continue;
            string type = shared.Single();
            foreach (var e in g) _bySource.TryAdd((type, e.TargetId), g.Key);
        }
    }

    public string? SkillOf(string sourceType, string sourceId) =>
        _bySource.TryGetValue((sourceType, sourceId), out var s) ? s : TypeDefaults.GetValueOrDefault(sourceType);

    public static string Name(string skillId) => skillId[(skillId.IndexOf(':') + 1)..];

    public static string Icon(string skillId) => $"Assets/Icons/{Name(skillId)}.png";

    /// <summary>
    /// "Smithing 15" style text for level requirements in Requirements / UnlockRequirements /
    /// AccessRequirements (Type MelvorBase:Level). Other requirement kinds are not described yet.
    /// </summary>
    public static string? DescribeRequirements(GameObject source)
    {
        var parts = new List<string>();
        foreach (var key in RequirementKeys)
        {
            if (!source.Json.TryGetProperty(key, out var reqs) || reqs.ValueKind != JsonValueKind.Array) continue;
            foreach (var req in reqs.EnumerateArray())
            {
                if (req.ValueKind != JsonValueKind.Object
                    || !req.TryGetProperty("Type", out var t) || t.GetString() != "MelvorBase:Level"
                    || !req.TryGetProperty("Data", out var d)
                    || !d.TryGetProperty("Level", out var lvl) || lvl.ValueKind != JsonValueKind.Number)
                    continue;
                string skill = d.TryGetProperty("Component", out var c) && c.TryGetProperty("Entity", out var en)
                    && en.GetString() is { } s ? Name(s) : "Level";
                parts.Add($"{skill} {lvl.GetInt32()}");
            }
        }
        return parts.Count == 0 ? null : string.Join(", ", parts.Distinct());
    }

    private static readonly string[] RequirementKeys = ["Requirements", "UnlockRequirements", "AccessRequirements"];
}
