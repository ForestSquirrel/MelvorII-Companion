// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;
using Mass = System.Collections.Generic.Dictionary<int, double>;

namespace Melvor.Calc.World;

/// <summary>
/// Distribution of one item per completed Thieving target. Failures and stuns
/// affect the completion rate. Only successful stages give loot.
/// </summary>
internal static class ThievingDrop
{
    private static readonly Mass Nothing = new() { [0] = 1 };

    internal static StackDistribution? For(GameObject recipe, ThievingStats stats, string item)
    {
        Mass OnSuccess(GameObject source, ThievingStats s) =>
            Combine(Table(source, "CommonDropTable", s, item, s.CommonChance), Table(source, "RareDropTable", s, item, s.RareChance));

        var stage = OnSuccess(recipe, stats);
        if (stats.SameAreaChance > 0 && stats.SameArea is { Count: > 0 } targets)
        {
            // One shared chance to pickpocket the area. Each other NPC then
            // rolls its own success and loot, with its own Fortune and doubling.
            var area = Nothing;
            foreach (var t in targets)
                area = Combine(area, Mix(Nothing, OnSuccess(t.Recipe, t.Stats), t.Stats.SuccessChance));
            stage = Combine(stage, Mix(Nothing, area, stats.SameAreaChance));
        }

        // A skip advances two stages but pays for just one successful action.
        // As in SuccessesToComplete, solve for n stages remaining using n-1 and n-2.
        var prior = Nothing;
        var total = Nothing;
        if (stage != Nothing)
            for (int n = 1; n <= stats.Stages; n++)
                (prior, total) = (total, Combine(stage, Mix(total, prior, stats.SkipStage)));
        total = Combine(total, Table(recipe, "CompletionDropTable", stats, item, 1));
        return total == Nothing ? null : new StackDistribution(item, total.Select(kv => (kv.Key, kv.Value)));
    }

    private static Mass Table(GameObject recipe, string key, ThievingStats stats, string item, double chance)
    {
        if (chance <= 0 || !recipe.Json.TryGetProperty(key, out var table) || table.ValueKind != JsonValueKind.Array) return Nothing;
        double weight = table.EnumerateArray().Sum(x => ActionCtx.Num(x, "Weight"));
        if (weight <= 0) return Nothing;
        var roll = new Mass();
        foreach (var entry in table.EnumerateArray())
        {
            if (ActionCtx.Str(entry, "Item") != item) continue;
            int min = (int)ActionCtx.Num(entry, "MinQuantity");
            int max = Math.Max(min, (int)ActionCtx.Num(entry, "MaxQuantity"));
            double p = chance * ActionCtx.Num(entry, "Weight") / weight / (max - min + 1);
            for (int q = min; q <= max; q++)
            {
                int stack = Thieving.FortuneQuantity(q, stats.Fortune);
                if (stack <= 0) continue;
                Add(roll, stack, p * (1 - stats.Doubling));
                Add(roll, 2 * stack, p * stats.Doubling);
            }
        }
        if (roll.Count == 0) return Nothing;
        Add(roll, 0, 1 - roll.Values.Sum());
        return roll;
    }

    private static void Add(Mass mass, int q, double p)
    {
        if (p > 0) mass[q] = mass.GetValueOrDefault(q) + p;
    }

    // Alternative outcomes.
    private static Mass Mix(Mass a, Mass b, double chanceB)
    {
        if (chanceB <= 0 || a == b) return a;
        if (chanceB >= 1) return b;
        var result = new Mass();
        foreach (var (q, p) in a) Add(result, q, p * (1 - chanceB));
        foreach (var (q, p) in b) Add(result, q, p * chanceB);
        return result;
    }

    // Independent rolls can both pay.
    private static Mass Combine(Mass a, Mass b)
    {
        if (a == Nothing) return b;
        if (b == Nothing) return a;
        var result = new Mass();
        foreach (var (qa, pa) in a)
            foreach (var (qb, pb) in b)
                Add(result, qa + qb, pa * pb);
        return result;
    }
}
