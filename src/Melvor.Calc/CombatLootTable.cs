// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Calc;

/// <summary>
/// The enemy or dungeon rewards for a single combat run. Parse the ranges,
/// weights and average payouts once. Leave the rolls to the combat engine.
/// </summary>
internal sealed class CombatLootTable
{
    internal readonly record struct Stack(string? Id, int Min, int Max, bool Buriable);
    internal readonly record struct Choice(Stack Item, double Cumulative, bool Rare);
    internal readonly record struct Table(double Chance, int Total, Choice[]? Choices);

    public GameObject Source { get; }
    public Stack[] Items { get; }
    public Table[] Tables { get; }
    public Stack[] Currencies { get; }
    // Keep repeated IDs separate. A fixed item may also drop from one or
    // more tables. Combining the amounts changes the floating point sum.
    public (string Id, double Amount)[] Expected { get; }

    public CombatLootTable(GameData data, GameObject source, JsonElement drops,
        double itemDoubling, double buryDoubling, double currencyDoubling)
    {
        Source = source;
        var expected = new List<(string, double)>();
        double itemX = 1 + Math.Clamp(itemDoubling, 0, 1);
        double buryX = 1 + Math.Clamp(buryDoubling, 0, 1);
        double currencyX = 1 + Math.Clamp(currencyDoubling, 0, 1);

        Stack Read(JsonElement row, double chance, bool money = false)
        {
            if (ActionCtx.Str(row, money ? "Currency" : "Item") is not { } id) return default;
            double min = ActionCtx.Num(row, "MinQuantity"), max = ActionCtx.Num(row, "MaxQuantity");
            bool bury = !money && data.Get("Item", id)?.Json is { } item
                && item.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
                && c.TryGetProperty("MelvorBase:Bury", out _);
            double mean = (Math.Floor(min) + Math.Max(Math.Floor(min), Math.Floor(max))) / 2;
            double qty = chance * mean;
            if (bury) qty *= buryX;
            if (qty != 0) expected.Add((id, qty * (money ? currencyX : itemX)));
            return new Stack(id, (int)min, (int)max, bury);
        }

        Table ParseTable(JsonElement table)
        {
            double chance = ActionCtx.Num(table, "Chance");
            if (!table.TryGetProperty("Table", out var rows)) return new(chance, 0, null);
            double total = rows.EnumerateArray().Sum(x => ActionCtx.Num(x, "Weight"));
            int rollMax = Math.Max(1, (int)total);
            double sum = 0;
            var choices = new Choice[rows.GetArrayLength()];
            int i = 0;
            foreach (var row in rows.EnumerateArray())
            {
                double weight = ActionCtx.Num(row, "Weight");
                double share = total > 0 ? Math.Clamp(chance, 0, 1) * weight / total : 0;
                sum += weight;
                choices[i++] = new(Read(row, share), sum, chance * weight / rollMax < 0.01);
            }
            return new(chance, rollMax, choices);
        }

        Items = drops.TryGetProperty("FixedItems", out var fi) ? [.. fi.EnumerateArray().Select(x => Read(x, 1))] : [];
        Tables = drops.TryGetProperty("ItemTables", out var it) ? [.. it.EnumerateArray().Select(ParseTable)] : [];
        Currencies = drops.TryGetProperty("FixedCurrencies", out var fc) ? [.. fc.EnumerateArray().Select(x => Read(x, 1, true))] : [];
        Expected = [.. expected];
    }
}
