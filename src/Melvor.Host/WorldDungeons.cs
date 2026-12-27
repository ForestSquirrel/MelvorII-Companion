// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Host;

/// <summary>One guaranteed boss in the final wave. Earlier enemies can be shared with ordinary areas.</summary>
internal static class WorldDungeons
{
    // At least one setup met the boss deadline, but the planner could not
    // fund even the first clear. Describe the starting deficit for one setup.
    internal static string? Shortfall(WorldSnapshot world, IReadOnlyList<PlanRow> rows,
        Func<string, bool>? free, Func<string, string> name)
    {
        foreach (var row in rows)
        {
            if (row.FightConfig?.Dungeon is null || row.ActionsPerHour <= 0) continue;
            var missing = new List<string>();
            foreach (var (id, cost) in row.Costs.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (free?.Invoke(id) == true) continue;
                double needed = cost / row.ActionsPerHour;
                if (id == PrayerRules.Points) needed = Math.Max(needed, row.PrayerActivation);
                double stock = world.Stock(id);
                if (stock + 1e-9 < needed)
                    missing.Add($"{name(id)} ({Math.Ceiling(needed - 1e-9):N0} needed, {Math.Floor(stock):N0} available)");
            }
            if (missing.Count > 0)
                return $"The planner could not supply a full dungeon run. One qualifying setup is short of {string.Join(", ", missing)}. Check item sources and reserves.";
        }
        return null;
    }

    internal static GameObject? ForBoss(Lookups lk, string enemy)
    {
        if (lk.Locations.AreasOf(enemy) is not [{ Type: "Dungeon" } dungeon] ||
            !dungeon.Json.TryGetProperty("Enemies", out var waves) || waves.ValueKind != JsonValueKind.Array ||
            waves.GetArrayLength() == 0) return null;
        var last = waves[waves.GetArrayLength() - 1];
        if (ActionCtx.Num(last, "Count") != 1 || !last.TryGetProperty("Enemies", out var table) ||
            table.ValueKind != JsonValueKind.Array || table.GetArrayLength() != 1 || ActionCtx.Str(table[0], "Enemy") != enemy) return null;
        foreach (var wave in waves.EnumerateArray().SkipLast(1))
            if (wave.GetProperty("Enemies").EnumerateArray().Any(slot => ActionCtx.Str(slot, "Enemy") == enemy)) return null;
        return dungeon;
    }

    // Unknown prerequisites cannot establish access. A tool required to
    // enter must stay on the same skill's belt throughout gear search.
    internal static IReadOnlyDictionary<string, string?>? Pins(GameObject area, WorldSnapshot w, PlayerState player)
    {
        var pins = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (string key in new[] { "UnlockRequirements", "DisplayRequirements" })
        {
            if (!area.Json.TryGetProperty(key, out var needs) || needs.ValueKind != JsonValueKind.Array) continue;
            if (player.AllMet(needs) != true) return null;
            foreach (var req in needs.EnumerateArray())
            {
                if (ActionCtx.Str(req, "Type") != "MelvorBase:ToolbeltItemEquipped") continue;
                var d = req.GetProperty("Data");
                if (ActionCtx.Str(d, "Item") is not { } item ||
                    ActionCtx.Str(d.GetProperty("Component"), "Entity") is not { } skill ||
                    !w.Toolbelts.TryGetValue(skill, out var belt)) return null;
                var equipped = belt.FirstOrDefault(x => x.Value.Item == item);
                if (equipped.Key is null || equipped.Value.Quantity < ActionCtx.Num(d, "Quantity")) return null;
                if (skill == CombatFight.Entity) pins[CombatOptimizer.ToolbeltPrefix + equipped.Key] = item;
            }
        }
        return pins;
    }
}
