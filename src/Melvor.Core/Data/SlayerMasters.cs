// SPDX-License-Identifier: MIT
using System.Text.Json;

namespace Melvor.Core.Data;

/// <summary>
/// A Slayer master (Objects.SlayerMaster): the areas whose enemies it assigns as tasks (ActiveSlayerMaster picks one
/// uniformly among them, blocked ones aside), the Slayer level it needs, and its base task length.
/// </summary>
public sealed record SlayerMaster(string Id, string Name, string? Icon, IReadOnlyList<string> Areas, int RequiredSlayerLevel,
    int BaseTaskLength, JsonElement UnlockRequirements);

public sealed class SlayerMasters
{
    private const string SlayerSkill = "MelvorBase:Slayer";
    private readonly Dictionary<string, List<SlayerMaster>> _byEnemy = new(StringComparer.Ordinal);

    public IReadOnlyList<SlayerMaster> All { get; }

    public SlayerMasters(GameData data)
    {
        var all = new List<SlayerMaster>();
        foreach (var m in data.OfType("SlayerMaster"))
        {
            var areas = m.Json.TryGetProperty("Areas", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList() : [];
            var req = m.Json.TryGetProperty("UnlockRequirements", out var r) ? r : default;
            var master = new SlayerMaster(m.Id, m.DisplayName ?? m.Id, m.Icon, areas, SlayerLevel(req),
                m.Json.TryGetProperty("BaseTaskLength", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt32() : 0, req);
            all.Add(master);
            foreach (var areaId in areas)
                if (data.Get("CombatArea", areaId) is { } area && area.Json.TryGetProperty("Enemies", out var es) && es.ValueKind == JsonValueKind.Array)
                    foreach (var e in es.EnumerateArray())
                        if (e.GetString() is { } eid)
                        {
                            if (!_byEnemy.TryGetValue(eid, out var l)) _byEnemy[eid] = l = [];
                            if (!l.Contains(master)) l.Add(master);
                        }
        }
        All = all;
    }

    /// <summary>The masters that can give this enemy as a task (in data order, lowest level first).</summary>
    public IReadOnlyList<SlayerMaster> MastersFor(string enemyId) => _byEnemy.TryGetValue(enemyId, out var l) ? l : [];

    /// <summary>The Slayer level in the master's unlock requirements (0 when it has none).</summary>
    private static int SlayerLevel(JsonElement req)
    {
        int level = 0;
        if (req.ValueKind != JsonValueKind.Array) return 0;
        foreach (var r in req.EnumerateArray())
            if (r.TryGetProperty("Data", out var d) && d.TryGetProperty("Component", out var c)
                && c.TryGetProperty("Entity", out var en) && en.GetString() == SlayerSkill
                && d.TryGetProperty("Level", out var lv) && lv.ValueKind == JsonValueKind.Number)
                level = Math.Max(level, lv.GetInt32());
        return level;
    }
}
