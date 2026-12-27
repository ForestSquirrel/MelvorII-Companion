// SPDX-License-Identifier: MIT
using Melvor.Core.Data;

namespace Melvor.Calc;

/// <summary>Legal starting prayers for a Guild fight, including a fixed or empty slot.
/// The two-slot game allows at most 42 × 42 cheap cost checks. Only the most expensive
/// player, enemy and combined choices need extra fight simulations.</summary>
internal sealed class PrayerChoices
{
    private readonly string[] _slots;
    private readonly int _minimum;
    private readonly Dictionary<string, int> _costs = new(StringComparer.Ordinal);
    internal IReadOnlyList<string?[]> Starts { get; }

    internal PrayerChoices(GameData data, Dictionary<string, List<string?>> pools, int minimum)
    {
        _minimum = minimum;
        _slots = [.. pools.Keys.Where(s => s.StartsWith(CombatOptimizer.PrayerPrefix, StringComparison.Ordinal))];
        var players = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in _slots.SelectMany(s => pools[s]).OfType<string>().Distinct(StringComparer.Ordinal))
            if (data.Get("Prayer", id) is { } p && PrayerRules.BaseCost(p) is > 0 and var cost)
            {
                _costs[id] = cost;
                if (CombatFight.PrayerOnPlayerTurn(p)) players.Add(id);
            }

        var selected = new string?[_slots.Length];
        var best = new (int Score, int Total, string?[]? Set)[3];
        Visit(0, 0, 0);
        Starts = best.Select(b => b.Set).OfType<string?[]>().Distinct().ToList();

        void Visit(int index, int player, int enemy)
        {
            if (index == _slots.Length)
            {
                int total = player + enemy;
                if (total < minimum) return;
                string?[]? choice = null;
                Keep(0, total);
                Keep(1, player);
                Keep(2, enemy);
                void Keep(int rank, int score)
                {
                    if (score > best[rank].Score || score == best[rank].Score && total > best[rank].Total)
                        best[rank] = (score, total, choice ??= [.. selected]);
                }
                return;
            }
            foreach (var id in pools[_slots[index]])
            {
                if (id is not null && (!_costs.ContainsKey(id) || Array.IndexOf(selected, id, 0, index) >= 0)) continue;
                selected[index] = id;
                if (id is null) Visit(index + 1, player, enemy);
                else if (players.Contains(id)) Visit(index + 1, player + _costs[id], enemy);
                else Visit(index + 1, player, enemy + _costs[id]);
            }
        }
    }

    internal bool Meets(IReadOnlyDictionary<string, string> gear)
    {
        int cost = 0;
        for (int i = 0; i < _slots.Length; i++)
        {
            if (!gear.TryGetValue(_slots[i], out var id)) continue;
            if (!_costs.TryGetValue(id, out int value)) return false;
            for (int j = 0; j < i; j++)
                if (gear.GetValueOrDefault(_slots[j]) == id) return false;
            cost += value;
        }
        return cost >= _minimum;
    }

    internal void Apply(Dictionary<string, string> gear, string?[] choices)
    {
        for (int i = 0; i < _slots.Length; i++)
            if (choices[i] is { } id) gear[_slots[i]] = id;
            else gear.Remove(_slots[i]);
    }
}
