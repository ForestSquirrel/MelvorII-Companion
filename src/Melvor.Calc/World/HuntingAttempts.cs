// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

// Distribution of the number of attempts through the last catch.
// The timer, retracking and doubling rolls cannot change this count
// within a group. Journal changes supply the boundaries between groups.
internal sealed class HuntingAttempts(long first, double[] cdf)
{
    internal long Max => first + cdf.Length - 1;
    internal double By(long n) => n < first ? 0 : n >= Max ? 1 : cdf[n - first];

    internal static HuntingAttempts? For(IReadOnlyList<HuntGroup> groups, CancellationToken cancel)
    {
        if (groups.Count == 0 || groups.Any(g => g.Count <= 0) || groups.Sum(g => (long)g.Count) > int.MaxValue) return null;
        var rolls = new List<(Mass One, int Count)>();
        foreach (var group in groups.GroupBy(g => g.Chances))
        {
            cancel.ThrowIfCancellationRequested();
            if (Mass.One(group.Key) is not { } one) return null;
            rolls.Add((one, group.Sum(g => g.Count)));
        }
        var total = rolls.Sum(g => g.Count) > 4096 ? LongHunt(rolls, cancel) : ShortHunt(rolls, cancel);
        if (total is null) return null;
        var sum = total.Values;
        for (int i = 1; i < sum.Length; i++) sum[i] += sum[i - 1];
        for (int i = 0; i < sum.Length; i++) sum[i] /= sum[^1];
        return new(total.First, sum);
    }

    private static Mass? ShortHunt(List<(Mass One, int Count)> groups, CancellationToken cancel)
    {
        var total = new Mass(0, [1]);
        foreach (var (one, catches) in groups)
        {
            var power = one;
            // Binary powering avoids walking the individual catches.
            for (int count = catches; count > 0; count >>= 1)
            {
                if ((count & 1) != 0) total = total.Plus(power, cancel);
                if (count > 1) power = power.Plus(power, cancel);
                if (total is null || power is null) return null;
            }
        }
        return total;
    }

    // For long hunts recover the mass of the sum by Fourier inversion.
    // The generating function of independent catches multiplies, so each
    // group needs one power per frequency regardless of its catch count.
    // Use this only beyond the range of the cheaper short convolutions.
    private static Mass? LongHunt(List<(Mass One, int Count)> groups, CancellationToken cancel)
    {
        double mean = 0, variance = 0, adjacent = 0;
        long minimum = 0;
        int span = 0;
        foreach (var (one, count) in groups)
        {
            minimum += one.First * count;
            span = Math.Max(span, one.Values.Length - 1);
            double average = one.Mean;
            mean += (one.First + average) * count;
            for (int i = 0; i < one.Values.Length; i++)
            {
                double d = i - average;
                variance += d * d * one.Values[i] * count;
                if (i > 0) adjacent += one.Values[i - 1] * one.Values[i] * count;
            }
        }
        if (variance == 0) return new((long)Math.Round(mean), [1]);

        // Bernstein's bound puts less than exp(-36) in either tail of
        // the truncated one-catch distributions beyond this window.
        // This keeps wrap-around error below the precision of the inputs.
        double half = 12.0 * span;
        double radius = half + Math.Sqrt(half * half + 72 * variance);
        long first = Math.Max(minimum, (long)Math.Floor(mean - radius));
        long width = (long)Math.Ceiling(mean + radius) - first + 1;
        if (width > 4_000_000) return null;
        int n = (int)width;
        var values = new double[n];
        Array.Fill(values, 1.0); // frequency zero
        for (int k = 1; k <= n / 2; k++)
        {
            cancel.ThrowIfCancellationRequested();
            double angle = 2 * Math.PI * k / n;
            // Keep just the adjacent pairs in |φ|² to bound the uncomputed
            // frequencies. This bound decreases up to the Nyquist frequency.
            double sine = Math.Sin(angle / 2);
            if (2 * adjacent * sine * sine > 36) break;
            double log = 0, phase = (mean - first) * angle;
            foreach (var (one, count) in groups)
            {
                // Center the small angles. Form real-1 directly so raising
                // a value near 1 to a high power preserves the variance.
                double re = 0, im = 0;
                for (int i = 0; i < one.Values.Length; i++)
                {
                    double a = (i - one.Mean) * angle;
                    double h = Math.Sin(a / 2);
                    re -= 2 * one.Values[i] * h * h;
                    im += one.Values[i] * Math.Sin(a);
                }
                log += 0.5 * count * double.LogP1(Math.Max(-1, re * (2 + re) + im * im));
                phase += count * Math.Atan2(im, 1 + re);
            }
            if (log < -36) continue;
            double scale = Math.Exp(log) * (2 * k == n ? 1 : 2);
            var (sin, cos) = Math.SinCos(angle);
            var (y, x) = Math.SinCos(phase);
            for (int i = 0; i < n; i++)
            {
                values[i] += scale * x;
                (x, y) = (x * cos + y * sin, y * cos - x * sin);
            }
        }
        // Normalize together with the short-hunt result in For.
        for (int i = 0; i < n; i++) values[i] = Math.Max(0, values[i]);
        return new(first, values);
    }

    // Let M be the attempt on which we use the last of T traps.
    // P(M=m) = choose(m-1,T-1) (1-keep)^T keep^(m-T).
    // We may succeed on that same attempt. Each earlier exhaustion
    // removes exactly the catches that needed more than m attempts
    // but no more than our bait allows. Expand from the mode to avoid
    // underflow even when essentially no runs use just T attempts.
    internal double Covered(long traps, long bait, double keep)
    {
        long last = Math.Min(Max, bait);
        if (traps < 1 || last < first) return 0;
        double fit = By(last);
        if (traps >= last || keep >= 1) return fit;
        if (keep <= 0) return By(traps);
        double spend = 1 - keep;
        long peak = (long)Math.Min(last - 1, 1 + Math.Floor((traps - 1) / spend));
        double mass = Math.Exp(SpecialFunctions.LogGamma(peak) - SpecialFunctions.LogGamma(traps)
            - SpecialFunctions.LogGamma(peak - traps + 1) + traps * Math.Log(spend) + (peak - traps) * Math.Log(keep));
        double lost = 0;
        double p = mass;
        for (long m = peak; m >= traps && p > 1e-18; m--)
        {
            lost += p * (fit - By(m));
            if (m > traps) p *= (m - traps) / ((m - 1) * keep);
        }
        p = mass;
        for (long m = peak; m < last - 1 && p > 1e-18; m++)
        {
            p *= m * keep / (m - traps + 1);
            lost += p * (fit - By(m + 1));
        }
        return Math.Clamp(fit - lost, 0, fit);
    }

    private sealed record Mass(long First, double[] Values, double Mean = 0)
    {
        // Trim negligible tails during multiplication so the cost scales
        // with the spread, not the largest theoretically possible count.
        private const double Tail = 1e-16;

        internal static Mass? One(TrapChances odds)
        {
            double remaining = 1;
            var hits = new List<double>();
            for (int fails = 0; remaining > Tail; fails++)
            {
                if (fails >= 1024) return null;
                double success = Math.Clamp(odds.Success + fails * odds.IncreaseOnFailure, 0, 1);
                hits.Add(remaining * success);
                remaining *= 1 - success;
            }
            int index = hits.FindIndex(p => p > 0);
            if (index < 0) return null;
            double total = hits.Sum();
            var values = hits.Skip(index).Select(p => p / total).ToArray();
            return new(1 + index, values, values.Select((p, i) => p * i).Sum());
        }

        internal Mass? Plus(Mass other, CancellationToken cancel)
        {
            if ((long)Values.Length * other.Values.Length > 16_000_000) return null;
            var sum = new double[Values.Length + other.Values.Length - 1];
            for (int i = 0; i < Values.Length; i++)
            {
                if ((i & 63) == 0) cancel.ThrowIfCancellationRequested();
                for (int j = 0; j < other.Values.Length; j++) sum[i + j] += Values[i] * other.Values[j];
            }
            int left = 0, right = sum.Length;
            while (left + 1 < right && sum[left] < Tail) left++;
            while (left + 1 < right && sum[right - 1] < Tail) right--;
            return new(First + other.First + left, sum[left..right]);
        }
    }
}
