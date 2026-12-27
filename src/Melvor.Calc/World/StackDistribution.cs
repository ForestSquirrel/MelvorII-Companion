// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>
/// Quantity of an item per completed action. The chance of a positive stack and its
/// conditional distribution let a forecast skip misses without losing excess items.
/// </summary>
public class StackDistribution
{
    private readonly double[] _cdf;
    private readonly int[] _stacks;
    public string Item { get; }
    public double Chance { get; }
    public double Mean { get; }
    public double Variance { get; }
    public bool FixedStack => _stacks.Length == 1;
    public bool Certain => FixedStack && Chance == 1;
    public int Min => _stacks[0];
    public int Max => _stacks[^1];
    private readonly int _stride;
    internal IReadOnlyList<(int Stack, double P)> Outcomes { get; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, LootWait?> _waits = new();

    internal StackDistribution(string item, IEnumerable<(int Amount, double Probability)> outcomes)
    {
        Item = item;
        var positive = outcomes.Where(x => x.Amount > 0 && x.Probability > 0).OrderBy(x => x.Amount).ToList();
        double total = positive.Sum(x => x.Probability);
        if (!(total > 0)) throw new ArgumentException("A loot table needs a positive stack.", nameof(outcomes));
        Chance = total >= 1 - 1e-12 ? 1 : total;
        double cumulative = 0;
        _stacks = positive.Select(x => x.Amount).ToArray();
        int first = Chance == 1 ? Min : 0;
        foreach (int stack in _stacks)
        {
            int diff = stack - first;
            while (diff > 0) (_stride, diff) = (diff, _stride % diff);
        }
        Outcomes = positive.Select(x => (x.Amount, x.Probability / total)).ToArray();
        _cdf = positive.Select(x => (cumulative += x.Probability) / total).ToArray();
        Mean = Chance * positive.Sum(x => x.Probability * x.Amount) / total;
        Variance = (1 - Chance) * Mean * Mean + Chance * positive.Sum(x => x.Probability * (x.Amount - Mean) * (x.Amount - Mean)) / total;
    }

    /// <summary>Stack size on a paying action at uniform draw u in [0,1).</summary>
    internal int Stack(double u)
    {
        if (FixedStack) return Max;
        int i = Array.BinarySearch(_cdf, u);
        return _stacks[Math.Min(i >= 0 ? i + 1 : ~i, _stacks.Length - 1)];
    }

    internal LootWait? Wait(int need) => _waits.GetOrAdd(need, target => LootWait.Build(this, target));

    // Keep an approximated block on the same grid as an actual sum of stacks. With
    // guaranteed 3 or 9 per action, for example, five kills can pay 15, 21, 27, ... 45.
    internal double Block(double kills, double estimate)
    {
        double low = Chance == 1 ? kills * Min : 0;
        if (_stride == 0) return low;
        return Math.Clamp(low + _stride * Math.Round((estimate - low) / _stride), low, kills * Max);
    }

    // Levelling up may change success chance without changing the mix of paying stacks.
    internal bool SameStacks(StackDistribution? other)
    {
        if (this == other) return true;
        if (other is null || Item != other.Item || Outcomes.Count != other.Outcomes.Count) return false;
        for (int i = 0; i < Outcomes.Count; i++)
            if (Outcomes[i].Stack != other.Outcomes[i].Stack || Math.Abs(Outcomes[i].P - other.Outcomes[i].P) > 1e-12)
                return false;
        return true;
    }
}
