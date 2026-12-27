using System.Runtime.CompilerServices;
using System.Text.Json;
using Melvor.Core.Data;
using Statistics = System.Collections.Immutable.ImmutableSortedDictionary<string, double>;
using Standings = System.Collections.Immutable.ImmutableSortedDictionary<string, Melvor.Calc.World.GuildRank>;

namespace Melvor.Calc.World;

/// <summary>Remember which simulated gains leave all rate requirements unchanged.
/// The real snapshot still carries every count for later goals and Guild tasks.</summary>
internal sealed class GuildRateInputs(GameData data)
{
    // Load once per data set. For example, 50 Dense Cave Trail completions
    // unlock Dense Coal, and the previous potion tier unlocks the next one.
    private static readonly ConditionalWeakTable<GameData, Dictionary<string, List<double>>> s_requirements = new();
    private readonly Dictionary<string, List<double>> _requirements = s_requirements.GetValue(data, Requirements);
    private readonly ConditionalWeakTable<Statistics, Statistics> _stats = new();
    private readonly ConditionalWeakTable<Standings, Standings> _ranks = new();

    private static Dictionary<string, List<double>> Requirements(GameData data)
    {
        var result = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var obj in data.AllObjects)
            if (obj.Type != "MasteryGuildTask") Visit(obj.Json);
        return result;

        void Visit(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Array)
                foreach (var child in value.EnumerateArray()) Visit(child);
            if (value.ValueKind != JsonValueKind.Object) return;
            if (ActionCtx.Str(value, "Statistic") is { } stat &&
                (ActionCtx.Str(value, "Item") ?? ActionCtx.Str(value, "Course")) is { } id)
            {
                string key = stat + WorldSnapshot.StatisticKeySeparator + id;
                if (!result.TryGetValue(key, out var thresholds)) result.Add(key, thresholds = []);
                thresholds.Add(ActionCtx.Num(value, "Value"));
            }
            foreach (var property in value.EnumerateObject()) Visit(property.Value);
        }
    }

    internal bool ChangesRates(string key, double from, double to)
    {
        if (_requirements.TryGetValue(key, out var thresholds))
            foreach (double threshold in thresholds)
                if (threshold <= 0 || from < threshold && to >= threshold) return true;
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
