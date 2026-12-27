// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>
/// The global luck level (EVENT_WORLD_MODEL §4.2): how much a plan prepares for. It drives both the drop counts read by
/// decision predicates and the goal-mode objective; the UI names the presets in plain words, not as quantiles.
/// </summary>
public enum LuckLevel
{
    /// <summary>50%: you'll get there about half the time.</summary>
    Optimistic,
    /// <summary>84% (the default): about 5 times in 6.</summary>
    Practical,
    /// <summary>90%: 9 times in 10.</summary>
    Cautious,
    /// <summary>95%: 19 times in 20.</summary>
    VerySafe,
    /// <summary>99%: 99 times in 100.</summary>
    Paranoid,
}

public static class Luck
{
    public const LuckLevel Default = LuckLevel.Practical;

    /// <summary>The quantile a preset stands for.</summary>
    public static double Quantile(this LuckLevel level) => level switch
    {
        LuckLevel.Optimistic => 0.50,
        LuckLevel.Practical => 0.84,
        LuckLevel.Cautious => 0.90,
        LuckLevel.VerySafe => 0.95,
        LuckLevel.Paranoid => 0.99,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null),
    };

    /// <summary>
    /// The count of an unforked drop a predicate reads: the Poisson quantile of <paramref name="expected"/> at the luck
    /// level (<see cref="Poisson.AtLeast"/>). Replaces <c>expected − √expected</c>, which goes negative below an
    /// expected count of about 1 and is not a quantile.
    /// </summary>
    public static long Count(double expected, LuckLevel level = Default) => Poisson.AtLeast(expected, level.Quantile());
}

/// <summary>Drop counts as a Poisson process: the count by some time, given the expected count by then.</summary>
public static class Poisson
{
    /// <summary>P(X ≥ <paramref name="n"/>) for X ~ Poisson(<paramref name="mean"/>).</summary>
    public static double AtLeastChance(long n, double mean)
    {
        if (n <= 0) return 1;
        if (!(mean > 0)) return 0;
        return SpecialFunctions.GammaP(n, mean);
    }

    /// <summary>P(X ≤ <paramref name="k"/>) for X ~ Poisson(<paramref name="mean"/>).</summary>
    public static double Cdf(long k, double mean) => k < 0 ? 0 : !(mean > 0) ? 1 : SpecialFunctions.GammaQ(k + 1, mean);

    /// <summary>
    /// The count you have at least <paramref name="p"/> of the time: the largest n with P(X ≥ n) ≥ p. Never negative;
    /// 0 when nothing is expected. Infinite means give <see cref="long.MaxValue"/>.
    /// </summary>
    public static long AtLeast(double mean, double p)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(p, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(p, 1);
        if (!(mean > 0)) return 0;
        if (double.IsPositiveInfinity(mean)) return long.MaxValue;
        // P(X ≥ n) falls as n grows; search the largest n that still clears p. The answer lies below mean + 40·√mean + 40.
        long lo = 0, hi = (long)Math.Ceiling(mean + 40 * Math.Sqrt(mean) + 40);
        while (lo < hi)
        {
            long mid = lo + (hi - lo + 1) / 2;
            if (AtLeastChance(mid, mean) >= p) lo = mid; else hi = mid - 1;
        }
        return lo;
    }
}

/// <summary>
/// The time to the n-th arrival of a Poisson process with rate λ per hour: Erlang(n, λ), the forked "need N of a rare
/// item" model. It agrees with <see cref="Poisson.AtLeast"/>: you have n by <see cref="Quantile"/> at chance p exactly
/// when the Poisson quantile of λ·t at p reaches n.
/// </summary>
public static class Erlang
{
    /// <summary>The chance of n arrivals by <paramref name="hours"/>: 1 − Σₖ₌₀ⁿ⁻¹ e^(−λt)(λt)ᵏ/k!.</summary>
    public static double Cdf(long n, double rate, double hours) => Poisson.AtLeastChance(n, rate * Math.Max(0, hours));

    /// <summary>Hours by which the n-th arrival has come with chance <paramref name="p"/>; infinity at rate 0.</summary>
    public static double Quantile(long n, double rate, double p)
    {
        if (n <= 0) return 0;
        if (!(rate > 0)) return double.PositiveInfinity;
        return SpecialFunctions.GammaPInverse(n, p) / rate;
    }

    public static TimeDist Dist(long n, double rate) =>
        n <= 0 ? TimeDist.Fixed(0) : !(rate > 0) ? TimeDist.Never : new TimeDist(n / rate, n / (rate * rate));
}

/// <summary>
/// Competing stochastic events against the next deterministic event (EVENT_WORLD_MODEL §4.4): the first arrival comes at
/// rate Σλ, event i is the one with chance λᵢ/Σλ, and some event beats a deterministic one at T with chance 1 − e^(−Σλ·T).
/// </summary>
public static class Competing
{
    /// <summary>
    /// The fork before a deterministic event <paramref name="hours"/> away: the chance of each stochastic event coming
    /// first, the chance none does, and the expected arrival time given one does (the same whichever it is).
    /// </summary>
    public static ForkOdds Before(IReadOnlyList<double> rates, double hours)
    {
        double total = 0;
        foreach (double r in rates)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(r);
            total += r;
        }
        var each = new double[rates.Count];
        if (!(total > 0) || !(hours > 0)) return new ForkOdds(each, 1, 0);
        double some = double.IsPositiveInfinity(hours) ? 1 : -double.ExpM1(-total * hours);
        for (int i = 0; i < each.Length; i++) each[i] = rates[i] / total * some;
        return new ForkOdds(each, 1 - some, ArrivalGivenBefore(total, hours), ArrivalVarianceGivenBefore(total, hours));
    }

    /// <summary>E[τ | τ &lt; T] for τ ~ Exp(λ): 1/λ − T/(e^(λT) − 1); T/2 at λT → 0, 1/λ at T → ∞.</summary>
    public static double ArrivalGivenBefore(double rate, double hours)
    {
        if (double.IsPositiveInfinity(hours)) return 1 / rate;
        double x = rate * hours;
        if (x < 1e-5) return hours * (0.5 - x / 12);
        return 1 / rate - hours / double.ExpM1(x);
    }

    /// <summary>
    /// Var[τ | τ &lt; T] for τ ~ Exp(λ): 1/λ² − T²·e^(λT)/(e^(λT) − 1)²; T²/12 at λT → 0 (uniform), 1/λ² at T → ∞.
    /// </summary>
    public static double ArrivalVarianceGivenBefore(double rate, double hours)
    {
        if (double.IsPositiveInfinity(hours)) return 1 / (rate * rate);
        double x = rate * hours;
        if (x < 1e-2) return hours * hours * (1.0 / 12 - x * x / 240);
        double v = 1 / (rate * rate) - hours * hours / (double.ExpM1(x) * -double.ExpM1(-x));
        return Math.Max(0, v);
    }
}

/// <summary>
/// The odds of a fork: <see cref="Each"/>[i] that stochastic event i comes first, <see cref="None"/> that none comes
/// before the deterministic event, and <see cref="ArrivalHours"/> the expected arrival given one does (with its variance,
/// <see cref="ArrivalVariance"/>).
/// </summary>
public sealed record ForkOdds(IReadOnlyList<double> Each, double None, double ArrivalHours, double ArrivalVariance = 0);

/// <summary>
/// A completion time as mean and variance, fitted to a gamma for quantiles (EVENT_WORLD_MODEL §4.8: quantiles do not add
/// up through a tree, so fork children are combined as a distribution and the quantile is read from it).
/// </summary>
public readonly record struct TimeDist(double Mean, double Variance)
{
    public static TimeDist Fixed(double hours) => new(hours, 0);

    public static readonly TimeDist Never = new(double.PositiveInfinity, 0);

    public static TimeDist Exponential(double rate) => rate > 0 ? new(1 / rate, 1 / (rate * rate)) : Never;

    public bool IsFixed => Variance <= 1e-12 * Mean * Mean;

    /// <summary>This time followed by an independent one: means and variances add.</summary>
    public TimeDist Then(TimeDist next) => new(Mean + next.Mean, Variance + next.Variance);

    public TimeDist Plus(double hours) => new(Mean + hours, Variance);

    /// <summary>
    /// The fork's children combined by probability (law of total variance); probabilities are normalised to their sum.
    /// Any child that never finishes with positive probability makes the whole never finish.
    /// </summary>
    public static TimeDist Mix(IEnumerable<(double Probability, TimeDist Time)> children)
    {
        double total = 0, mean = 0, second = 0;
        foreach (var (p, t) in children)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(p);
            if (p == 0) continue;
            if (double.IsPositiveInfinity(t.Mean)) return Never;
            total += p;
            mean += p * t.Mean;
            second += p * (t.Variance + t.Mean * t.Mean);
        }
        if (!(total > 0)) throw new ArgumentException("A mix needs a child with positive probability.", nameof(children));
        mean /= total;
        second /= total;
        return new TimeDist(mean, Math.Max(0, second - mean * mean));
    }

    /// <summary>
    /// The time you're done by with chance <paramref name="p"/>, from a gamma with this mean and variance (shape m²/v,
    /// scale v/m); the mean itself when the time is fixed.
    /// </summary>
    public double Quantile(double p)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(p, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(p, 1);
        if (double.IsPositiveInfinity(Mean)) return double.PositiveInfinity;
        if (!(Mean > 0) || IsFixed) return Math.Max(0, Mean);
        double shape = Mean * Mean / Variance, scale = Variance / Mean;
        return scale * SpecialFunctions.GammaPInverse(shape, p);
    }

    public double Quantile(LuckLevel level) => Quantile(level.Quantile());

    /// <summary>The chance the time is at most <paramref name="hours"/>, from the same gamma (a step at a fixed time).</summary>
    public double Cdf(double hours)
    {
        if (double.IsPositiveInfinity(Mean)) return 0;
        if (!(Mean > 0) || IsFixed) return hours >= Mean ? 1 : 0;
        if (hours <= 0) return 0;
        double shape = Mean * Mean / Variance, scale = Variance / Mean;
        return SpecialFunctions.GammaP(shape, hours / scale);
    }
}

/// <summary>Log-gamma and the regularized incomplete gamma function with its inverse (after Numerical Recipes, 3rd ed. §6.1–6.2).</summary>
public static class SpecialFunctions
{
    private static readonly double[] LanczosCof =
    [
        57.1562356658629235, -59.5979603554754912, 14.1360979747417471, -0.491913816097620199,
        .339946499848118887e-4, .465236289270485756e-4, -.983744753048795646e-4, .158088703224912494e-3,
        -.210264441724104883e-3, .217439618115212643e-3, -.164318106536763890e-3, .844182239838527433e-4,
        -.261908384015814087e-4, .368991826595316234e-5,
    ];

    /// <summary>ln Γ(x) for x &gt; 0.</summary>
    public static double LogGamma(double x)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(x, 0);
        double y = x, tmp = x + 5.24218750000000000;
        tmp = (x + 0.5) * Math.Log(tmp) - tmp;
        double ser = 0.999999999999997092;
        foreach (double c in LanczosCof) ser += c / ++y;
        return tmp + Math.Log(2.5066282746310005 * ser / x);
    }

    /// <summary>The regularized lower incomplete gamma P(a, x) = γ(a, x)/Γ(a), for a &gt; 0, x ≥ 0.</summary>
    public static double GammaP(double a, double x)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(a, 0);
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        if (x == 0) return 0;
        if (double.IsPositiveInfinity(x)) return 1;
        return x < a + 1 ? Series(a, x) : 1 - ContinuedFraction(a, x);
    }

    /// <summary>Q(a, x) = 1 − P(a, x), computed without cancellation where it is small.</summary>
    public static double GammaQ(double a, double x)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(a, 0);
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        if (x == 0) return 1;
        if (double.IsPositiveInfinity(x)) return 0;
        return x < a + 1 ? 1 - Series(a, x) : ContinuedFraction(a, x);
    }

    private static double Prefactor(double a, double x) => Math.Exp(-x + a * Math.Log(x) - LogGamma(a));

    private static double Series(double a, double x)
    {
        double ap = a, del = 1 / a, sum = del;
        for (int i = 0; i < 10_000_000; i++)
        {
            ap++;
            del *= x / ap;
            sum += del;
            if (Math.Abs(del) < Math.Abs(sum) * 1e-16) break;
        }
        return Math.Min(1, sum * Prefactor(a, x));
    }

    private static double ContinuedFraction(double a, double x)
    {
        const double tiny = 1e-300;
        double b = x + 1 - a, c = 1 / tiny, d = 1 / b, h = d;
        for (int i = 1; i < 10_000_000; i++)
        {
            double an = -i * (i - a);
            b += 2;
            d = an * d + b;
            if (Math.Abs(d) < tiny) d = tiny;
            c = b + an / c;
            if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d;
            double del = d * c;
            h *= del;
            if (Math.Abs(del - 1) < 1e-16) break;
        }
        return Math.Min(1, Prefactor(a, x) * h);
    }

    /// <summary>The x with P(a, x) = p: Halley's method from Numerical Recipes' starting guess, bisection as a fallback.</summary>
    public static double GammaPInverse(double a, double p)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(a, 0);
        ArgumentOutOfRangeException.ThrowIfNegative(p);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(p, 1);
        if (p == 0) return 0;
        if (p == 1) return double.PositiveInfinity;
        double gln = LogGamma(a), a1 = a - 1, lna1 = 0, afac = 0, x, t;
        if (a > 1)
        {
            lna1 = Math.Log(a1);
            afac = Math.Exp(a1 * (lna1 - 1) - gln);
            double pp = p < 0.5 ? p : 1 - p;
            t = Math.Sqrt(-2 * Math.Log(pp));
            x = (2.30753 + t * 0.27061) / (1 + t * (0.99229 + t * 0.04481)) - t;
            if (p < 0.5) x = -x;
            x = Math.Max(1e-3, a * Math.Pow(1 - 1 / (9 * a) - x / (3 * Math.Sqrt(a)), 3));
        }
        else
        {
            t = 1 - a * (0.253 + a * 0.12);
            x = p < t ? Math.Pow(p / t, 1 / a) : 1 - Math.Log(1 - (p - t) / (1 - t));
        }
        for (int j = 0; j < 100; j++)
        {
            if (x <= 0) return 0;
            double err = GammaP(a, x) - p;
            t = a > 1 ? afac * Math.Exp(-(x - a1) + a1 * (Math.Log(x) - lna1)) : Math.Exp(-x + a1 * Math.Log(x) - gln);
            if (!(t > 0) || !double.IsFinite(t)) break;
            double u = err / t;
            double step = u / (1 - 0.5 * Math.Min(1, u * (a1 / x - 1)));
            x -= step;
            if (x <= 0) x = 0.5 * (x + step);
            if (Math.Abs(step) <= 1e-14 * x) return x;
        }
        return Bisect(a, p, x);
    }

    private static double Bisect(double a, double p, double guess)
    {
        // Geometric halving: tiny shapes put the answer far below 1 (a = 0.05, p = 1e-6 gives about 1e-120).
        double lo = double.Epsilon, hi = Math.Max(guess, a) + 1;
        while (GammaP(a, hi) < p) hi *= 2;
        if (GammaP(a, lo) >= p) return lo;
        for (int i = 0; i < 400 && hi - lo > 1e-15 * hi; i++)
        {
            double mid = hi / lo > 4 ? Math.Sqrt(lo) * Math.Sqrt(hi) : 0.5 * (lo + hi);
            if (GammaP(a, mid) < p) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }
}
