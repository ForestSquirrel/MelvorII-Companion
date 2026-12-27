// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>
/// First action that collects a given quantity. Separate positive stacks from the wait for them.
/// For j paying actions keep the probability the target still needs more. Mixing that with the
/// binomial count of paying actions gives the finish CDF, without enumerating all the misses.
/// </summary>
internal sealed class LootWait(StackDistribution drop, int target, double[] missing, List<double[]> sums)
{
    internal static LootWait? Build(StackDistribution drop, int target)
    {
        if (drop.FixedStack)
        {
            int hits = 1 + (target - 1) / drop.Max;
            return hits <= 256 ? new LootWait(drop, target, Enumerable.Repeat(1.0, hits).ToArray(), []) : null;
        }
        // Keep the table bounded for large goals. The caller can also sample the original rolls
        // directly, without building any of these partial-sum distributions.
        if (target > 2048) return null;
        var sums = new List<double[]> { new double[target] };
        sums[0][0] = 1;
        var missing = new List<double> { 1 };
        int work = 0;
        while (sums.Count < 128 && sums.Count * target <= 64 * 1024)
        {
            var next = new double[target];
            var prior = sums[^1];
            for (int i = 0; i < target; i++)
            {
                if (prior[i] <= 0) continue;
                foreach (var (q, p) in drop.Outcomes)
                {
                    if (i + q >= target) break;
                    if (++work > 1_000_000) return null;
                    next[i + q] += prior[i] * p;
                }
            }
            double left = next.Sum();
            if (left < 1e-13) return new LootWait(drop, target, [.. missing], sums);
            missing.Add(Math.Min(missing[^1], left));
            sums.Add(next);
        }
        return null;
    }

    // Binomial PMF through the largest relevant number of successes. Log recurrence also
    // works for a very rare drop with millions of attempts, without subtracting log factorials.
    private void Successes(long actions, Span<double> mass)
    {
        if (drop.Chance == 1)
        {
            mass.Clear();
            if (actions < mass.Length) mass[(int)actions] = 1;
            return;
        }
        double log = actions * double.LogP1(-drop.Chance);
        double odds = drop.Chance / (1 - drop.Chance);
        for (int i = 0; i < mass.Length; ++i)
        {
            mass[i] = i <= actions ? Math.Exp(log) : 0;
            if (i < actions) log += Math.Log((actions - i) * odds / (i + 1));
        }
    }

    internal double ChanceBy(long actions)
    {
        if (actions <= 0) return 0;
        Span<double> mass = stackalloc double[missing.Length];
        Successes(actions, mass);
        double before = 0;
        for (int i = 0; i < mass.Length; ++i) before += missing[i] * mass[i];
        return Math.Clamp(1 - before, 0, 1);
    }

    internal long Quantile(double p)
    {
        long lo = 0, hi = 1;
        while (hi < (1L << 52) && ChanceBy(hi) < p - 1e-12) hi *= 2;
        while (hi - lo > 1)
        {
            long mid = lo + (hi - lo) / 2;
            if (ChanceBy(mid) >= p - 1e-12) hi = mid;
            else lo = mid;
        }
        return hi;
    }

    internal readonly record struct Hit(long Wait, int Stack);

    // Reconstruct a real history conditional on this finish action. If a potion runs out, the
    // bank must receive only the stacks from actions actually completed before that interruption.
    internal Hit[] History(double p, Func<double> random)
    {
        long last = Quantile(p);
        int prior = missing.Length - 1;
        if (!drop.FixedStack)
        {
            Span<double> mass = stackalloc double[missing.Length];
            Successes(last - 1, mass);
            // P(j successes before the last action) × P(the (j+1)th stack completes the target).
            for (int i = 0; i < mass.Length; ++i)
                mass[i] *= missing[i] - (i + 1 < missing.Length ? missing[i + 1] : 0);
            prior = Pick(mass, random());
        }
        var values = new int[prior + 1];
        if (drop.FixedStack) Array.Fill(values, drop.Max);
        else
        {
            // Select the subtotal just before the last stack. Then sample the earlier stacks
            // backwards given that subtotal. Each one uses the previous partial-sum distribution.
            double[] weights = new double[target];
            int pos = 0;
            double tail = 0;
            for (int subtotal = target - 1; subtotal >= 0; subtotal--)
            {
                while (pos < drop.Outcomes.Count && drop.Outcomes[pos].Stack < target - subtotal)
                    tail += drop.Outcomes[pos++].P;
                weights[subtotal] = sums[prior][subtotal] * Math.Max(0, 1 - tail);
            }
            int amount = Pick(weights, random());
            int need = target - amount;
            double below = drop.Outcomes.TakeWhile(x => x.Stack < need).Sum(x => x.P);
            values[prior] = drop.Stack(below + random() * (1 - below));
            for (int i = prior - 1; i >= 0; i--)
            {
                double roll = random() * sums[i + 1][amount];
                foreach (var (q, probability) in drop.Outcomes)
                {
                    if (q > amount) break;
                    double w = probability * sums[i][amount - q];
                    if (w > 0) values[i] = q;
                    if ((roll -= w) <= 0) break;
                }
                amount -= values[i];
            }
        }

        // Conditional on the number, earlier successful actions are a uniform subset.
        var times = new HashSet<long>();
        for (long i = last - prior; i < last; ++i)
            if (!times.Add(1 + (long)(random() * i))) times.Add(i);
        var hits = new Hit[values.Length];
        long prev = 0;
        int j = 0;
        foreach (long at in times.Order().Append(last))
        {
            hits[j] = new Hit(at - prev, values[j]);
            j++;
            prev = at;
        }
        return hits;
    }

    private static int Pick(ReadOnlySpan<double> weights, double u)
    {
        double total = 0;
        foreach (double w in weights) total += w;
        double roll = u * total;
        int last = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            if (!(weights[i] > 0)) continue;
            last = i;
            if ((roll -= weights[i]) <= 0) return i;
        }
        return last;
    }
}
