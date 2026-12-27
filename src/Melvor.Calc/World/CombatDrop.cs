// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Calc.World;

/// <summary>Total of one item per enemy kill, including all tables, doubling and burial bonuses.</summary>
public sealed class CombatDrop : StackDistribution
{
    internal CombatDrop(string item, IEnumerable<(int Amount, double Probability)> outcomes) : base(item, outcomes) { }

    internal static CombatDrop? For(GameData data, string enemy, string item, CombatChances chances)
    {
        if (!chances.DropsLoot || data.Get("Enemy", enemy) is not { } e ||
            !e.Json.TryGetProperty("Drops", out var drops) || drops.ValueKind != JsonValueKind.Object) return null;
        bool bury = data.Get("Item", item)?.Json is { } def && def.TryGetProperty("Capabilities", out var c)
            && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Bury", out _);
        return Read(drops, item, chances.ItemDouble, bury ? chances.BuryDouble : 0);
    }

    // CombatLootComponent.ProvideDrops. Rows in one table are mutually exclusive. Different
    // tables roll independently and the same item can also be fixed. Apply the one shared double
    // to the sum only after combining the stacks (each with its own buriable roll).
    internal static CombatDrop? Read(JsonElement drops, string item, double itemDouble, double buryDouble)
    {
        var sum = new Dictionary<int, double> { [0] = 1 };
        static void Add(Dictionary<int, double> dist, int q, double p)
        {
            if (p > 0) dist[q] = dist.GetValueOrDefault(q) + p;
        }
        void Range(Dictionary<int, double> dist, JsonElement row, double weight)
        {
            int min = Math.Max(0, (int)ActionCtx.Num(row, "MinQuantity"));
            int max = Math.Max(min, (int)ActionCtx.Num(row, "MaxQuantity"));
            double probability = weight / (max - min + 1);
            for (int q = min; q <= max; q++)
            {
                Add(dist, q, probability * (1 - buryDouble));
                Add(dist, q * 2, probability * buryDouble);
            }
        }
        void Combine(Dictionary<int, double> roll)
        {
            if (roll.Count == 0) return;
            Add(roll, 0, 1 - roll.Values.Sum());
            var next = new Dictionary<int, double>();
            foreach (var (a, pa) in sum)
                foreach (var (b, pb) in roll)
                    Add(next, a + b, pa * pb);
            sum = next;
        }

        if (drops.TryGetProperty("FixedItems", out var fixedItems))
            foreach (var row in fixedItems.EnumerateArray())
                if (ActionCtx.Str(row, "Item") == item)
                {
                    var roll = new Dictionary<int, double>();
                    Range(roll, row, 1);
                    Combine(roll);
                }
        if (drops.TryGetProperty("ItemTables", out var tables))
            foreach (var table in tables.EnumerateArray())
            {
                double chance = Math.Clamp(ActionCtx.Num(table, "Chance"), 0, 1);
                if (chance == 0 || !table.TryGetProperty("Table", out var rows)) continue;
                double total = rows.EnumerateArray().Sum(x => ActionCtx.Num(x, "Weight"));
                if (!(total > 0)) continue;
                var roll = new Dictionary<int, double>();
                foreach (var row in rows.EnumerateArray())
                    if (ActionCtx.Str(row, "Item") == item)
                        Range(roll, row, chance * ActionCtx.Num(row, "Weight") / total);
                Combine(roll);
            }
        var result = new Dictionary<int, double>();
        foreach (var (q, p) in sum)
            if (q > 0)
            {
                Add(result, q, p * (1 - itemDouble));
                Add(result, q * 2, p * itemDouble);
            }
        return result.Count == 0 ? null : new CombatDrop(item, result.Select(x => (x.Key, x.Value)));
    }
}
