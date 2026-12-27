// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// A node costs an available point or the studies to earn it. The game spends no item for unlocking a
/// node. A major point is earned by taking minor nodes, never just by reaching their knowledge thresholds.
/// </summary>
public sealed class AstrologyUpgrades(GameData data, IReadOnlySet<string>? studyRows = null,
    Func<WorldSnapshot, string?>? fastestStudy = null) : IUpgradeSource
{
    private sealed record Node(GameObject Constellation, GameObject Item, bool Major, double[] Thresholds, int PerMajor)
    {
        public string Id => $"astrology:{Item.Id}";
    }

    private readonly Dictionary<string, List<Node>> _bySkill = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<string> _events = Astrology.GlobalEvents(data);

    public IEnumerable<string> Ids(WorldSnapshot world, string skillEntity) => Candidates(world, skillEntity).Select(n => n.Id);

    public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
    {
        var upgrades = new List<Upgrade>();
        foreach (var group in Candidates(world, skillEntity).GroupBy(n => n.Constellation.Id))
        {
            var con = group.First().Constellation;
            string name = con.DisplayName ?? con.Id;
            var saved = Saved(world, con.Id);
            var (study, training) = Study(world, con);
            foreach (var node in group)
            {
                double missing = node.Major ? 0 : Math.Max(0, node.Thresholds[saved.Minor.Count] - saved.Knowledge);
                if (missing > 0 && study is not { KnowledgePerStudy: > 0, StudiesPerHour: > 0, Unlocked: true }) continue;
                double count = missing > 0 ? Math.Ceiling(missing / study!.KnowledgePerStudy) : 0;
                string detail = count > 0 ? $" · study {name} {count:N0}×" : " · point available";
                if (training is { } prep && count > 0)
                    detail = $" · train Astrology to {study!.LevelRequired} at {prep.Row.Name}" + detail;
                double hours = count > 0 ? count / study!.StudiesPerHour + (training?.Hours ?? 0) : 0;
                upgrades.Add(new Upgrade(node.Id, $"{name} {node.Item.DisplayName ?? node.Item.Id} (Astrology){detail}", Upgrades.NoCost, Upgrades.NoCost)
                {
                    WorkHours = hours,
                    Apply = w =>
                    {
                        if (count > 0 && training is { } t) w = Credit(w, t.Row, t.Hours * t.Row.StudiesPerHour);
                        if (count > 0) w = Credit(w, study!, count);
                        var current = Saved(w, con.Id);
                        var taken = node.Major ? current with { Major = [.. current.Major, node.Item.Id] }
                            : current with { Minor = [.. current.Minor, node.Item.Id] };
                        return w with { Astrology = w.Astrology.SetItem(con.Id, taken) };
                    },
                });
            }
        }
        return upgrades;
    }

    private static ConstellationNodes Saved(WorldSnapshot w, string id) => w.Astrology.GetValueOrDefault(id) ?? new([], []);

    private static WorldSnapshot Credit(WorldSnapshot w, AstrologyResult r, double studies)
    {
        var current = Saved(w, r.ConstellationId);
        return w with
        {
            Xp = w.Xp.SetItem(Astrology.Entity, new Flow(w.Xp.GetValueOrDefault(Astrology.Entity).Value + studies * r.XpPerStudy)),
            Astrology = w.Astrology.SetItem(r.ConstellationId, current with { Knowledge = current.Knowledge + studies * r.KnowledgePerStudy }),
        };
    }

    internal static WorldSnapshot WithoutConsumables(GameData data, WorldSnapshot world)
    {
        if (world.Toolbelts.TryGetValue(Astrology.Entity, out var belt))
            foreach (var (slot, tool) in belt)
                if (data.Get("Item", tool.Item) is { } item && WorldSims.ToolbeltCap(item) is { } cap
                    && cap.TryGetProperty("ConsumesOn", out var c) && c.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    world = world.WithToolbelt(Astrology.Entity, new Dictionary<string, string?> { [slot] = null });
        return world;
    }

    // Study without spending a potion indefinitely. The best unlocked constellation pays for a missing Astrology level.
    private (AstrologyResult? Study, (AstrologyResult Row, double Hours)? Training) Study(WorldSnapshot world, GameObject con)
    {
        world = WithoutConsumables(data, world);
        var state = world.State(data);
        int level = state.Level(Astrology.Entity);
        var mods = world.Modifiers(data, state);
        int need = ActionCtx.LevelRequired(con, Astrology.Entity);
        (AstrologyResult Row, double Hours)? training = null;
        if (need > level)
        {
            var row = Astrology.All(data, mods, level, state).Where(r => r.Unlocked && r.XpPerStudy > 0 && r.StudiesPerHour > 0
                && (studyRows is null || studyRows.Contains(r.ConstellationId))
                && data.Get("AstrologyConstellation", r.ConstellationId) is { } c && MeetsSecondary(c, state))
                .MaxBy(r => r.XpPerHour);
            if (row is null) return (null, null);
            double missing = ExperienceTable.XpForLevel(need) - world.Xp.GetValueOrDefault(Astrology.Entity).Value;
            training = (row, Math.Ceiling(missing / row.XpPerStudy) / row.StudiesPerHour);
            level = need;
        }
        return (Astrology.Calculate(data, con, mods, level, state, _events), training);
    }

    private static bool MeetsSecondary(GameObject con, Core.Progress.PlayerState state) =>
        !con.Json.TryGetProperty("SecondaryRequirements", out var req) || state.AllMet(req) == true;

    private IEnumerable<Node> Candidates(WorldSnapshot w, string entity)
    {
        if (!_bySkill.TryGetValue(entity, out var list)) _bySkill[entity] = list = For(entity);
        if (list.Count == 0) yield break;
        var preferred = fastestStudy?.Invoke(w);
        var state = w.State(data);
        foreach (var node in list)
        {
            var saved = Saved(w, node.Constellation.Id);
            if (node.Major ? saved.Major.Contains(node.Item.Id) || saved.Major.Count >= saved.Minor.Count / node.PerMajor
                : saved.Minor.Contains(node.Item.Id) || saved.Minor.Count >= node.Thresholds.Length) continue;
            if (node.Item.Json.TryGetProperty("UnlockRequirements", out var r) && state.AllMet(r) != true) continue;
            // A point already earned is available even when studying this
            // constellation is outside the chosen training activities.
            if (!node.Major && saved.Knowledge < node.Thresholds[saved.Minor.Count] &&
                (studyRows is not null && !studyRows.Contains(node.Constellation.Id)
                    || fastestStudy is not null && node.Constellation.Id != preferred || !MeetsSecondary(node.Constellation, state))) continue;
            yield return node;
        }
    }

    private List<Node> For(string entity)
    {
        var list = new List<Node>();
        foreach (var con in data.OfType("AstrologyConstellation"))
        {
            if (!con.Json.TryGetProperty("MinorNodeUnlockKnowledge", out var th)) continue;
            var thresholds = th.EnumerateArray().Select(t => t.GetDouble()).ToArray();
            int per = Math.Max(1, (int)ActionCtx.Num(con.Json, "MinorNodesPerMajorNode"));
            foreach (bool major in new[] { false, true })
            {
                if (!con.Json.TryGetProperty(major ? "MajorNodes" : "MinorNodes", out var ids)) continue;
                foreach (var id in ids.EnumerateArray())
                    if (id.GetString() is { } key && data.Get("AstrologyNode", key) is { } node
                        && node.Json.TryGetProperty("Bonuses", out var b) && Upgrades.Affects(b, entity))
                        list.Add(new Node(con, node, major, thresholds, per));
            }
        }
        return list;
    }
}
