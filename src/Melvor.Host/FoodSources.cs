using Melvor.Core.Data;

namespace Melvor.Host;

/// <summary>
/// Where the Food tab gets each item of a food's chain: the built-in preset, with the user's own choices
/// (Food → Sources) on top. An item with no source takes its fastest way (<see cref="ItemView.UnitWays"/>).
/// </summary>
internal static class FoodSources
{
    /// <summary>A user choice that drops the preset's source for an item: take its fastest way.</summary>
    public const string Fastest = "fastest";

    /// <summary>
    /// The built-in preset: item → source. Item: its id, "MelvorBase:" may be left out. Source, one of:
    /// <list type="bullet">
    /// <item>a skill's name or id: "Cooking", "MelvorBase:Fishing" (its fastest way in that skill);</item>
    /// <item>a place without a skill: "Shop", "Openables", "Upgrades" (or "group:Shop"…);</item>
    /// <item>one action or recipe: "way:&lt;SourceType&gt;|&lt;SourceId&gt;", e.g. "way:CookingRecipe|MelvorBase:Bread".</item>
    /// </list>
    /// When none of the source's ways is available (locked, too low a level) the item takes its fastest way.
    /// </summary>
    private static readonly (string Item, string Source)[] Preset =
    [
        ("Bread", "Cooking"),
    ];

    private static readonly HashSet<string> SkilllessGroups = new(StringComparer.Ordinal) { "Shop", "Openables", "Upgrades", "Quests" };

    /// <summary>A source as <see cref="ItemView.UnitWays"/> takes it: a group id or a way key.</summary>
    public static string Qualify(string source) =>
        source.StartsWith("way:", StringComparison.Ordinal) || source.StartsWith("group:", StringComparison.Ordinal) ? source
        : SkilllessGroups.Contains(source) ? "group:" + source
        : GameData.Qualify("MelvorBase", source);

    /// <summary>The preset, items in the game data only (qualified ids).</summary>
    public static Dictionary<string, string> Defaults(GameData data)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (item, source) in Preset)
        {
            string id = GameData.Qualify("MelvorBase", item);
            if (data.Get("Item", id) is not null) map[id] = Qualify(source);
        }
        return map;
    }

    /// <summary>The preset with the user's choices on top (<see cref="Fastest"/> takes an item off).</summary>
    public static Dictionary<string, string> Resolve(GameData data, IReadOnlyDictionary<string, string>? choices)
    {
        var map = Defaults(data);
        foreach (var (item, source) in choices ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(item) || string.IsNullOrWhiteSpace(source)) continue;
            if (source == Fastest) map.Remove(item);
            else map[item] = Qualify(source);
        }
        return map;
    }
}
