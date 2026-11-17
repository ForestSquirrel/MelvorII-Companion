using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;

namespace Melvor.Host;

/// <summary>Enemies: levels, stats, attacks, passives, drops with odds, and where they are.</summary>
internal sealed class EnemyView(Lookups lk, ItemView items)
{
    private const string EnemyType = "Enemy";

    private static Dictionary<string, int> Levels(GameObject enemy)
    {
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        if (enemy.Json.TryGetProperty("Levels", out var l) && l.ValueKind == JsonValueKind.Array)
            foreach (var e in l.EnumerateArray())
                if (e.TryGetProperty("Key", out var k) && k.GetString() is { } key && e.TryGetProperty("Value", out var v) && v.ValueKind == JsonValueKind.Number)
                    levels[key] = v.GetInt32();
        return levels;
    }

    private IEnumerable<string> StanceIds(GameObject enemy) =>
        enemy.Json.TryGetProperty("Stances", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Select(x => x.TryGetProperty("Stance", out var st) ? st.GetString() : null).OfType<string>()
            : [];

    /// <summary>Game formula (Enemy.CombatLevel): best over its styles of floor(Σ level × CombatLevelRatios).</summary>
    public int CombatLevel(GameObject enemy)
    {
        var levels = Levels(enemy);
        int best = 1;
        foreach (var styleId in StyleIds(enemy))
        {
            if (lk.Data.Get("CombatStyle", styleId) is not { } style || !style.Json.TryGetProperty("CombatLevelRatios", out var ratios)) continue;
            double sum = 0;
            foreach (var r in ratios.EnumerateArray())
                sum += levels.GetValueOrDefault(r.GetProperty("Level").GetString()!, 1) * r.GetProperty("Ratio").GetDouble();
            best = Math.Max(best, (int)Math.Floor(sum));
        }
        return best;
    }

    private IEnumerable<string> StyleIds(GameObject enemy) => StanceIds(enemy)
        .Select(s => lk.Data.Get("AttackStance", s) is { } st && st.Json.TryGetProperty("CombatStyle", out var cs) ? cs.GetString() : null)
        .OfType<string>().Distinct();

    private List<string> Styles(GameObject enemy) => StanceIds(enemy).Select(s => lk.NameOf("AttackStance", s)).Distinct().ToList();

    private IReadOnlyList<string> AreaNames(string id) => lk.Locations.AreasOf(id).Select(a => a.DisplayName ?? Skills.Name(a.Id)).ToList();

    private IEnumerable<IndexEdge> Drops(string id) =>
        lk.Index.Outgoing(id).Where(e => e.SourceType == EnemyType && e.Role.IsSource() && e.TargetType is "Item" or "Currency");

    private AreaEnemyDto Brief(string id) => lk.Data.Get(EnemyType, id) is { } e
        ? new AreaEnemyDto(id, e.DisplayName ?? Skills.Name(id), e.Icon, CombatLevel(e), Levels(e).GetValueOrDefault("MelvorBase:Hitpoints", 1))
        : new AreaEnemyDto(id, Skills.Name(id), null, 0, 0);

    /// <summary>Combat areas and dungeons in data order, with requirements, area effects, enemies, waves and rewards.</summary>
    public IReadOnlyList<AreaDto> Areas() => lk.Data.OfType("CombatArea").Concat(lk.Data.OfType("Dungeon")).Select(a =>
    {
        var j = a.Json;
        bool dungeon = a.Type == "Dungeon";
        string category = j.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? lk.NameOf("CombatAreaCategory", cat) : "Other";
        string? difficulty = j.TryGetProperty("Difficulty", out var d) && d.GetString() is { } dif ? lk.NameOf("CombatAreaDifficulty", dif) : null;
        var effects = j.TryGetProperty("Effect", out var ef) && ef.ValueKind == JsonValueKind.Object && ef.TryGetProperty("Modifiers", out var mods)
            ? lk.Lines(mods, sayWho: true) : [];
        var passives = j.TryGetProperty("Passives", out var ps) && ps.ValueKind == JsonValueKind.Array
            ? ps.EnumerateArray().Select(p => p.GetString()).OfType<string>()
                .SelectMany(pid => lk.Data.Get("CombatPassive", pid) is { } p && p.Json.TryGetProperty("Modifiers", out var pm) ? lk.Lines(pm, sayWho: true) : [])
            : [];
        List<WaveDto>? waves = null;
        List<AreaEnemyDto> enemies;
        if (dungeon)
        {
            waves = [];
            if (j.TryGetProperty("Enemies", out var ws) && ws.ValueKind == JsonValueKind.Array)
            {
                var list = ws.EnumerateArray().ToList();
                for (int i = 0; i < list.Count; i++)
                {
                    var w = list[i];
                    int count = w.TryGetProperty("Count", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 1;
                    var we = w.TryGetProperty("Enemies", out var arr) && arr.ValueKind == JsonValueKind.Array
                        ? arr.EnumerateArray().Select(x => new WaveEnemyDto(Brief(x.GetProperty("Enemy").GetString()!),
                            x.TryGetProperty("Weight", out var wt) && wt.ValueKind == JsonValueKind.Number ? wt.GetDouble() : 1)).ToList()
                        : [];
                    waves.Add(new WaveDto(count, we, Boss: i == list.Count - 1));
                }
            }
            enemies = waves.SelectMany(w => w.Enemies.Select(e => e.Enemy)).DistinctBy(e => e.Id).ToList();
        }
        else
        {
            enemies = j.TryGetProperty("Enemies", out var es) && es.ValueKind == JsonValueKind.Array
                ? es.EnumerateArray().Select(x => x.GetString()).OfType<string>().Select(Brief).ToList() : [];
        }
        List<DropDto>? rewards = dungeon
            ? lk.Index.Outgoing(a.Id).Where(e => e.SourceType == "Dungeon" && e.Role.IsSource() && e.TargetType is "Item" or "Currency")
                .Select(e => new DropDto(lk.Ref(e.TargetType!, e.TargetId), e.Quantity ?? e.MinQuantity, e.Quantity is null ? e.MaxQuantity : null,
                    e.Chance, e.Path.Contains("Fixed", StringComparison.Ordinal)))
                .ToList()
            : null;
        return new AreaDto(a.Id, dungeon ? "dungeon" : "area", a.DisplayName ?? Skills.Name(a.Id), category, difficulty,
            lk.Skills.DescribeRequirements(a), [.. effects, .. passives], enemies, waves, rewards);
    }).ToList();

    public IReadOnlyList<EnemySummaryDto> List() => lk.Data.OfType(EnemyType).Select(e =>
    {
        var levels = Levels(e);
        return new EnemySummaryDto(e.Id, e.DisplayName ?? Skills.Name(e.Id), e.Icon, levels.GetValueOrDefault("MelvorBase:Hitpoints", 1),
            CombatLevel(e), AreaNames(e.Id), Styles(e), Drops(e.Id).Count());
    }).ToList();

    public EnemyDetailDto? Detail(string id)
    {
        if (lk.Data.Get(EnemyType, id) is not { } e) return null;
        var j = e.Json;
        var levels = Levels(e).Select(kv => new LevelDto(Skills.Name(kv.Key), kv.Value)).ToList();
        var stats = j.TryGetProperty("Stats", out var sb) ? lk.Stats(sb) : [];
        string? Name(string prop) => j.TryGetProperty(prop, out var v) && v.GetString() is { } s ? lk.NameOf(prop, s) : null;
        var attacks = j.TryGetProperty("Attacks", out var at) && at.ValueKind == JsonValueKind.Array
            ? at.EnumerateArray().Select(items.Attack).OfType<AttackDto>().ToList() : [];
        var passives = j.TryGetProperty("Passives", out var ps) && ps.ValueKind == JsonValueKind.Array
            ? ps.EnumerateArray().Select(p => p.GetString()).OfType<string>().Select(pid =>
            {
                var p = lk.Data.Get("CombatPassive", pid);
                var lines = p is not null && p.Json.TryGetProperty("Modifiers", out var m) ? lk.Lines(m) : [];
                return new PassiveDto(p?.DisplayName ?? Skills.Name(pid), lines);
            }).ToList() : [];
        var drops = Drops(id)
            .Select(d => new DropDto(lk.Ref(d.TargetType!, d.TargetId), d.Quantity ?? d.MinQuantity, d.Quantity is null ? d.MaxQuantity : null,
                d.Chance, d.Path.Contains("Fixed", StringComparison.Ordinal)))
            .OrderByDescending(d => d.Fixed).ThenByDescending(d => d.Chance ?? 1).ToList();
        return new EnemyDetailDto(id, e.DisplayName ?? Skills.Name(id), e.Icon, CombatLevel(e), levels, stats,
            Name("DamageType"), Name("Element"), Styles(e), attacks, passives, drops,
            lk.LocationsOf(EnemyType, id), lk.Skills.DescribeRequirements(e),
            lk.Locations.IsDungeonOnly(id) ? "Only fought in dungeons: enemies there drop no loot, the dungeon gives its reward on completion." : null,
            lk.Locations.AreasOf(id).Where(a => a.Type == "Dungeon").Select(a => a.DisplayName ?? Skills.Name(a.Id)).ToList());
    }
}
