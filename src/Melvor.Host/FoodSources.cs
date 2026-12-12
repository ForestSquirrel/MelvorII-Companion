using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Host;

/// <summary>
/// Where the Food tab gets each item of a food's chain. The player's list (Food → Sources, kept by the UI) is seeded from
/// the default config <c>Defaults/food-sources.json</c> and reset to it. An item not on the list takes its fastest way
/// (<see cref="ItemView.UnitWays"/>).
/// </summary>
internal static class FoodSources
{
    /// <summary>No source: the item takes its fastest way (in the default config: takes an item off a wildcard).</summary>
    public const string Fastest = "fastest";

    private static readonly HashSet<string> SkilllessGroups = new(StringComparer.Ordinal) { "Shop", "Openables", "Upgrades", "Quests" };

    private static readonly Lazy<IReadOnlyList<(string Item, string Source)>> Config = new(() => Parse(ReadConfig()));

    private static string ReadConfig()
    {
        using var stream = typeof(FoodSources).Assembly.GetManifestResourceStream("Melvor.Host.food-sources.json")
            ?? throw new InvalidOperationException("Embedded food-sources.json is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The config's entries in file order; keys starting with "_" are comments.</summary>
    internal static IReadOnlyList<(string Item, string Source)> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.EnumerateObject()
            .Where(p => !p.Name.StartsWith('_') && p.Value.ValueKind == JsonValueKind.String)
            .Select(p => (p.Name, p.Value.GetString()!)).ToList();
    }

    /// <summary>
    /// A source as <see cref="ItemView.UnitWays"/> takes it: a skill name ("Cooking") or id, a place ("Shop" →
    /// group:Shop), a way key, "free", or several joined by "&gt;".
    /// </summary>
    public static string Qualify(string source) =>
        string.Join(ItemView.SourceOr, source.Split('>', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(QualifyOne));

    private static string QualifyOne(string source) =>
        source is ItemView.FreeSource or Fastest || source.StartsWith("way:", StringComparison.Ordinal) || source.StartsWith("group:", StringComparison.Ordinal) ? source
        : SkilllessGroups.Contains(source) ? "group:" + source
        : GameData.Qualify("MelvorBase", source);

    /// <summary>The default list: the embedded config expanded to the game's items (qualified ids, no "fastest").</summary>
    public static Dictionary<string, string> Defaults(GameData data) => Expand(data, Config.Value);

    /// <summary>
    /// Expands config entries to items: a key ending in "*" covers every item whose id starts with it; an exact item
    /// always wins over a wildcard. "fastest" leaves the item off.
    /// </summary>
    internal static Dictionary<string, string> Expand(GameData data, IEnumerable<(string Item, string Source)> entries)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = entries.Select(e => (Key: GameData.Qualify("MelvorBase", e.Item), e.Source)).ToList();
        foreach (var (key, source) in list.Where(e => e.Key.EndsWith('*')))
            foreach (var item in data.OfType("Item").Where(i => i.Id.StartsWith(key[..^1], StringComparison.Ordinal)))
                Set(item.Id, source);
        foreach (var (key, source) in list.Where(e => !e.Key.EndsWith('*') && data.Get("Item", e.Key) is not null))
            Set(key, source);
        return map;

        void Set(string id, string source)
        {
            if (string.IsNullOrWhiteSpace(source) || source.Trim() == Fastest) map.Remove(id);
            else map[id] = Qualify(source);
        }
    }

    /// <summary>
    /// The list a request works with: the player's own when given (exact items only, sources qualified, "fastest" left
    /// off), else the default list.
    /// </summary>
    public static Dictionary<string, string> Resolve(GameData data, IReadOnlyDictionary<string, string>? list)
    {
        if (list is null) return Defaults(data);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (item, source) in list)
            if (!string.IsNullOrWhiteSpace(item) && !item.EndsWith('*') && !string.IsNullOrWhiteSpace(source) && source != Fastest)
                map[GameData.Qualify("MelvorBase", item)] = Qualify(source);
        return map;
    }
}
