// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Runtime.CompilerServices;
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Statistics = System.Collections.Immutable.ImmutableSortedDictionary<string, double>;
using Standings = System.Collections.Immutable.ImmutableSortedDictionary<string, Melvor.Calc.World.GuildRank>;

namespace Melvor.Calc.World;

/// <summary>Remember which simulated gains leave all rate requirements unchanged.
/// The real snapshot still carries every count for later goals and Guild tasks.</summary>
internal sealed class GuildRateInputs(GameData data)
{
    // Load once per data set. For example, 50 Dense Cave Trail completions
    // unlock Dense Coal, and the previous potion tier unlocks the next one.
    private sealed record Gate(double Value, string? Recipe);
    private sealed class Catalogue
    {
        internal readonly Dictionary<string, List<Gate>> Thresholds = new(StringComparer.Ordinal);
        internal readonly HashSet<string> RecipeSkills = new(StringComparer.Ordinal);
    }

    private static readonly ConditionalWeakTable<GameData, Catalogue> s_requirements = new();
    private readonly Catalogue _requirements = s_requirements.GetValue(data, Requirements);
    private readonly ConditionalWeakTable<Statistics, Statistics> _stats = new();
    private readonly ConditionalWeakTable<Standings, Standings> _ranks = new();

    private static Catalogue Requirements(GameData data)
    {
        var result = new Catalogue();
        foreach (var obj in data.AllObjects)
            if (obj.Type != "MasteryGuildTask")
                Visit(obj.Json, obj.Type.EndsWith("Recipe", StringComparison.Ordinal) ? obj.Id : null);
        return result;

        void Visit(JsonElement value, string? recipe)
        {
            if (value.ValueKind == JsonValueKind.Array)
                foreach (var child in value.EnumerateArray()) Visit(child, recipe);
            if (value.ValueKind != JsonValueKind.Object) return;
            if (ActionCtx.Str(value, "Statistic") is { } stat &&
                (ActionCtx.Str(value, "Item") ?? ActionCtx.Str(value, "Course")) is { } id)
            {
                string key = stat + WorldSnapshot.StatisticKeySeparator + id;
                if (!result.Thresholds.TryGetValue(key, out var thresholds)) result.Thresholds.Add(key, thresholds = []);
                thresholds.Add(new Gate(ActionCtx.Num(value, "Value"), recipe));
                if (recipe is not null && stat.EndsWith("ItemGained", StringComparison.Ordinal))
                    result.RecipeSkills.Add(stat[..^"ItemGained".Length]);
            }
            foreach (var property in value.EnumerateObject()) Visit(property.Value, recipe);
        }
    }

    // Only interrupt for a recipe in this choice set. A later level has
    // its own review, and a recipe excluded by the player stays excluded.
    internal (double Hours, RecipeThreshold Event)? NextRecipe(WorldSnapshot w, string entity,
        PlanRow row, IReadOnlyList<PlanRow> choices)
    {
        if (choices.Count <= 1 || !_requirements.RecipeSkills.Contains(entity)) return null;
        int level = ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(entity).Value);
        (double Hours, RecipeThreshold Event)? first = null;
        foreach (var (item, rate) in row.Gives)
        {
            if (!(rate > 0)) continue;
            string stat = entity + "ItemGained" + WorldSnapshot.StatisticKeySeparator + item;
            if (!_requirements.Thresholds.TryGetValue(stat, out var gates)) continue;
            double current = w.Statistics.GetValueOrDefault(stat);
            foreach (var gate in gates)
            {
                if (gate.Recipe is null || gate.Value <= current) continue;
                double hours = (gate.Value - current) / rate;
                if (first is not null && hours >= first.Value.Hours) continue;
                if (choices.Any(r => !r.Unlocked && r.RowId == gate.Recipe && r.LevelRequired <= level))
                    first = (hours, new RecipeThreshold(stat, item, gate.Value));
            }
        }
        return first;
    }

    internal bool ChangesRates(string key, double from, double to)
    {
        if (_requirements.Thresholds.TryGetValue(key, out var thresholds))
            foreach (var gate in thresholds)
                if (gate.Value <= 0 || from < gate.Value && to >= gate.Value) return true;
        return false;
    }

    internal void SameRates(Statistics before, Statistics after)
    {
        if (!ReferenceEquals(before, after))
            _stats.AddOrUpdate(after, _stats.TryGetValue(before, out var previous) ? previous : before);
    }

    internal void Points(Standings before, Standings after, string entity)
    {
        if (before[entity].RankMin == after[entity].RankMin && before[entity].RankMax == after[entity].RankMax)
            _ranks.AddOrUpdate(after, _ranks.TryGetValue(before, out var previous) ? previous : before);
    }

    internal WorldSnapshot ForRates(WorldSnapshot w)
    {
        _stats.TryGetValue(w.Statistics, out var stats);
        _ranks.TryGetValue(w.Guild, out var ranks);
        return stats is null && ranks is null ? w : w with { Statistics = stats ?? w.Statistics, Guild = ranks ?? w.Guild };
    }
}
