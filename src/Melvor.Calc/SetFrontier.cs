// SPDX-License-Identifier: MIT
namespace Melvor.Calc;

/// <summary>Each row indexes the surviving choices in Slots order. Rows with
/// different set bonuses or unmodelled effects never compete against each other.</summary>
public sealed record SetFrontier(string[] Slots, int Before, int[][] Rows)
{
    internal static SetFrontier? Build(Dictionary<string, List<string?>> slots, EquipmentProjection stats,
        List<(CombatMeta.SetBonusDef Set, int Count)> tiers)
    {
        if (tiers.Count == 0) return null;
        var pieces = tiers.SelectMany(t => t.Set.Items).ToHashSet();
        var group = slots.Where(s => s.Value.OfType<string>().Any(pieces.Contains)).Select(s => s.Key).ToArray();
        // Keep the independent frontiers if the component is large or shares a
        // copy budget outside the group. No partial enumeration is used for cuts.
        const int limit = 8192;
        int product = 1;
        var vectors = new Dictionary<string, Dictionary<string, double>>();
        foreach (var slot in group)
        {
            if (slot == CombatOptimizer.WeaponSlotId || product > limit / slots[slot].Count) return null;
            product *= slots[slot].Count;
            foreach (var id in slots[slot].OfType<string>())
            {
                if (slots.Any(s => s.Key != slot && s.Value.Contains(id))) return null;
                if (stats.Comparable(slot, id)) vectors[id] = stats.Vector(id);
            }
        }

        string[] axes = [.. vectors.Values.SelectMany(v => v.Keys).Distinct().Where(k => !stats.Unused(k))];
        int[] direction = [.. axes.Select(stats.Direction)];
        var sums = vectors.ToDictionary(kv => kv.Key, kv => axes.Select(k => kv.Value.GetValueOrDefault(k)).ToArray());
        var frontiers = new Dictionary<string, List<(int[] Row, double[] Total)>>();
        var row = new int[group.Length];

        bool Dominates(double[] b, double[] a)
        {
            bool better = false;
            for (int i = 0; i < direction.Length; i++)
            {
                if (a[i] == b[i]) continue;
                if (direction[i] * (b[i] - a[i]) <= 0) return false;
                better = true;
            }
            return better;
        }

        void Visit(int depth)
        {
            if (depth < group.Length)
            {
                for (int i = 0; i < slots[group[depth]].Count; i++)
                {
                    row[depth] = i;
                    Visit(depth + 1);
                }
                return;
            }

            var bucket = new List<string>();
            var total = new double[axes.Length];
            var worn = new HashSet<string>();
            for (int i = 0; i < group.Length; i++)
            {
                string slot = group[i];
                if (slots[slot][row[i]] is not { } id) continue;
                worn.Add(id);
                if (stats.PresenceMatters(slot)) bucket.Add($"filled:{i}");
                if (!sums.TryGetValue(id, out var values)) bucket.Add($"item:{i}/{row[i]}");
                else for (int k = 0; k < total.Length; k++) total[k] += values[k];
            }
            for (int i = 0; i < tiers.Count; i++)
                if (worn.Count(tiers[i].Set.Items.Contains) >= tiers[i].Count) bucket.Add($"tier:{i}");

            string key = string.Join('|', bucket);
            if (!frontiers.TryGetValue(key, out var kept)) frontiers[key] = kept = [];
            if (kept.Any(p => Dominates(p.Total, total))) return;
            kept.RemoveAll(p => Dominates(total, p.Total));
            kept.Add((row.ToArray(), total));
        }

        Visit(0);
        return new(group, product, [.. frontiers.Values.SelectMany(f => f.Select(p => p.Row))]);
    }
}
