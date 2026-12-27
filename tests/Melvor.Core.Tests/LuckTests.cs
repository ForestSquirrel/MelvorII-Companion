// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>The luck maths of EVENT_WORLD_MODEL Phase 5a: Poisson quantiles, Erlang, competing events, gamma fits.</summary>
public class LuckTests
{
    private static double Factorial(int n) { double f = 1; for (int i = 2; i <= n; i++) f *= i; return f; }

    /// <summary>P(X ≥ n) by summing the Poisson pmf directly.</summary>
    private static double AtLeastDirect(long n, double mean)
    {
        double below = 0, term = Math.Exp(-mean);
        for (long k = 0; k < n; k++) { below += term; term *= mean / (k + 1); }
        return 1 - below;
    }

    [Fact]
    public void Log_gamma_matches_factorials_and_half()
    {
        for (int n = 1; n <= 30; n++)
            Assert.Equal(Math.Log(Factorial(n - 1)), SpecialFunctions.LogGamma(n), 1e-12 * Math.Max(1, Math.Log(Factorial(n - 1))) + 1e-13);
        Assert.Equal(0.5 * Math.Log(Math.PI), SpecialFunctions.LogGamma(0.5), 13);
    }

    [Theory]
    [InlineData(1, 0.3)]
    [InlineData(3, 2.0)]
    [InlineData(10, 4.5)]
    [InlineData(10, 25.0)]
    [InlineData(40, 38.0)]
    public void Gamma_p_matches_poisson_sums_for_whole_shapes(int n, double x)
    {
        Assert.Equal(AtLeastDirect(n, x), SpecialFunctions.GammaP(n, x), 12);
        Assert.Equal(1 - AtLeastDirect(n, x), SpecialFunctions.GammaQ(n, x), 12);
    }

    [Fact]
    public void Gamma_p_inverse_round_trips()
    {
        foreach (double a in new[] { 0.05, 0.3, 1, 2.5, 10, 137.2, 1e4, 1e6 })
            foreach (double p in new[] { 1e-6, 0.01, 0.16, 0.5, 0.84, 0.95, 0.99, 1 - 1e-9 })
            {
                double x = SpecialFunctions.GammaPInverse(a, p);
                Assert.True(Math.Abs(SpecialFunctions.GammaP(a, x) - p) < 1e-10, $"a={a} p={p} x={x} P={SpecialFunctions.GammaP(a, x)}");
            }
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(1.0)]
    [InlineData(4.2)]
    [InlineData(57.0)]
    [InlineData(1234.5)]
    public void Poisson_quantile_is_the_largest_count_held_that_often(double mean)
    {
        foreach (LuckLevel level in Enum.GetValues<LuckLevel>())
        {
            double p = level.Quantile();
            long n = Luck.Count(mean, level);
            Assert.True(n >= 0);
            Assert.True(AtLeastDirectSafe(n, mean) >= p - 1e-12, $"mean {mean} {level}: P(X≥{n}) < {p}");
            Assert.True(AtLeastDirectSafe(n + 1, mean) < p + 1e-12, $"mean {mean} {level}: P(X≥{n + 1}) ≥ {p}");
        }
    }

    private static double AtLeastDirectSafe(long n, double mean) => mean < 700 ? AtLeastDirect(n, mean) : Poisson.AtLeastChance(n, mean);

    [Fact]
    public void Poisson_quantile_never_goes_negative_where_the_old_rule_did()
    {
        Assert.Equal(0, Luck.Count(0));
        Assert.Equal(0, Luck.Count(0.4)); // old rule: 0.4 − √0.4 < 0
        Assert.Equal(1, Luck.Count(0.8, LuckLevel.Optimistic)); // P(X ≥ 1) = 1 − e^−0.8 = 0.55
        Assert.Equal(long.MaxValue, Luck.Count(double.PositiveInfinity));
        // Higher luck levels never promise more.
        long last = long.MaxValue;
        foreach (LuckLevel level in Enum.GetValues<LuckLevel>()) { long n = Luck.Count(80, level); Assert.True(n <= last); last = n; }
    }

    [Fact]
    public void Erlang_agrees_with_the_poisson_quantile()
    {
        foreach (long n in new long[] { 1, 2, 5, 30, 400 })
            foreach (double rate in new[] { 0.01, 0.7, 12.0 })
                foreach (LuckLevel level in Enum.GetValues<LuckLevel>())
                {
                    double t = Erlang.Quantile(n, rate, level.Quantile());
                    Assert.Equal(level.Quantile(), Erlang.Cdf(n, rate, t), 9);
                    // Just after t, you hold n at the luck level; just before, not.
                    Assert.True(Luck.Count(rate * t * (1 + 1e-7), level) >= n);
                    Assert.True(Luck.Count(rate * t * (1 - 1e-7), level) < n);
                }
        Assert.Equal(0, Erlang.Quantile(0, 1, 0.84));
        Assert.Equal(double.PositiveInfinity, Erlang.Quantile(3, 0, 0.84));
    }

    [Fact]
    public void Erlang_quantile_matches_sampled_arrivals()
    {
        var rng = new Random(20261220);
        const int n = 7, runs = 200_000;
        const double rate = 2.5;
        var times = new double[runs];
        for (int r = 0; r < runs; r++)
        {
            double t = 0;
            for (int k = 0; k < n; k++) t += -Math.Log(1 - rng.NextDouble()) / rate;
            times[r] = t;
        }
        Array.Sort(times);
        foreach (LuckLevel level in Enum.GetValues<LuckLevel>())
        {
            double p = level.Quantile();
            double sampled = times[(int)(p * runs)];
            Assert.True(Math.Abs(sampled - Erlang.Quantile(n, rate, p)) < 0.02 * sampled, $"{level}: {sampled} vs {Erlang.Quantile(n, rate, p)}");
        }
    }

    [Fact]
    public void Competing_events_split_by_rate_and_beat_the_deadline_as_one()
    {
        double[] rates = [0.2, 0.5, 1.3];
        const double t = 0.8;
        var fork = Competing.Before(rates, t);
        Assert.Equal(1, fork.Each.Sum() + fork.None, 12);
        Assert.Equal(Math.Exp(-2.0 * t), fork.None, 12);
        Assert.Equal(0.5 / 0.2, fork.Each[1] / fork.Each[0], 12);

        // Sample: first arrival of three exponentials against the deadline.
        var rng = new Random(7);
        const int runs = 400_000;
        var wins = new int[3];
        int none = 0;
        double arrivals = 0;
        for (int r = 0; r < runs; r++)
        {
            int best = -1;
            double first = t;
            for (int i = 0; i < 3; i++)
            {
                double a = -Math.Log(1 - rng.NextDouble()) / rates[i];
                if (a < first) { first = a; best = i; }
            }
            if (best < 0) none++; else { wins[best]++; arrivals += first; }
        }
        for (int i = 0; i < 3; i++) Assert.Equal(fork.Each[i], (double)wins[i] / runs, 2);
        Assert.Equal(fork.None, (double)none / runs, 2);
        Assert.Equal(fork.ArrivalHours, arrivals / (runs - none), 2);
    }

    [Fact]
    public void Competing_edge_cases()
    {
        var none = Competing.Before([0, 0], 5);
        Assert.Equal(1, none.None);
        Assert.All(none.Each, p => Assert.Equal(0, p));

        var forever = Competing.Before([2.0], double.PositiveInfinity);
        Assert.Equal(0, forever.None);
        Assert.Equal(0.5, forever.ArrivalHours, 12);

        // Tiny λT: the arrival given it comes first is about half the window, continuous across the series cut-over.
        Assert.Equal(0.5, Competing.ArrivalGivenBefore(1e-9, 1), 9);
        Assert.Equal(Competing.ArrivalGivenBefore(1, 0.99999e-5), Competing.ArrivalGivenBefore(1, 1.00001e-5), 9);
        Assert.Equal(1 / 3.0 - 10 / double.ExpM1(30), Competing.ArrivalGivenBefore(3, 10), 12);
    }

    [Fact]
    public void Gamma_fit_is_exact_for_exponential_and_erlang_times()
    {
        foreach (double p in new[] { 0.5, 0.84, 0.99 })
        {
            Assert.Equal(-Math.Log(1 - p) / 3, TimeDist.Exponential(3).Quantile(p), 10);
            Assert.Equal(Erlang.Quantile(12, 0.4, p), Erlang.Dist(12, 0.4).Quantile(p), 8);
        }
        Assert.Equal(5, TimeDist.Fixed(5).Quantile(LuckLevel.Paranoid));
        Assert.Equal(double.PositiveInfinity, TimeDist.Never.Quantile(0.5));
    }

    [Fact]
    public void Mixing_fork_children_keeps_mean_and_total_variance()
    {
        // A fork: 30% the drop comes early (done in 2 h, var 1), 70% it doesn't (10 h, var 4).
        var mix = TimeDist.Mix([(0.3, new TimeDist(2, 1)), (0.7, new TimeDist(10, 4))]);
        Assert.Equal(0.3 * 2 + 0.7 * 10, mix.Mean, 12);
        double second = 0.3 * (1 + 4) + 0.7 * (4 + 100);
        Assert.Equal(second - mix.Mean * mix.Mean, mix.Variance, 12);
        // Unnormalised weights give the same.
        Assert.Equal(mix, TimeDist.Mix([(3, new TimeDist(2, 1)), (7, new TimeDist(10, 4))]));
        // Any never-finishing child makes the whole never finish.
        Assert.Equal(TimeDist.Never, TimeDist.Mix([(0.99, TimeDist.Fixed(1)), (0.01, TimeDist.Never)]));
        // Higher luck levels ask for more time.
        Assert.True(mix.Quantile(LuckLevel.Paranoid) > mix.Quantile(LuckLevel.Practical));
        Assert.True(mix.Quantile(LuckLevel.Practical) > mix.Quantile(LuckLevel.Optimistic));
    }

    [Fact]
    public void Sequencing_adds_means_and_variances()
    {
        var a = TimeDist.Exponential(2).Then(TimeDist.Exponential(2)).Plus(1.5);
        Assert.Equal(1 + 1.5, a.Mean, 12);
        Assert.Equal(0.5, a.Variance, 12);
    }
}
