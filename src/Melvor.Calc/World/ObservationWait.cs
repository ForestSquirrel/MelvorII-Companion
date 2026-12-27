// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>
/// Completion time for independent single-credit studies. Count only complete
/// studies. A finite equipped stack can change both the odds and the interval.
/// </summary>
public sealed record ObservationWait(int Need, double TrainingHours, double Chance, double Rate,
    int Charges = 0, double BoostChance = 0, double BoostRate = 0)
{
    // TickTimer restarts before the study event consumes a potion. The last
    // charge improves this roll and sets the *next* interval, not the next roll.
    private long FastIntervals => Charges > 0 ? (long)Charges + 1 : 0;

    public double Hours(int studies)
    {
        long quick = Math.Min(studies, FastIntervals);
        return TrainingHours + (quick == 0 ? 0 : quick / BoostRate) + (studies - quick) / Rate;
    }

    public double ChanceBy(double hours)
    {
        if (hours <= TrainingHours) return 0;
        double span = hours - TrainingHours;
        double elapsed = FastIntervals == 0 ? 0 : FastIntervals / BoostRate;
        double count = span < elapsed ? span * BoostRate : FastIntervals + (span - elapsed) * Rate;
        return ByStudy((int)Math.Min(int.MaxValue, Math.Floor(count + 1e-8)));
    }

    public int StudiesAt(double probability)
    {
        if (!(probability > 0 && probability < 1)) throw new ArgumentOutOfRangeException(nameof(probability));
        if (Need < 1 || !(Chance > 0 && Chance <= 1) || !(Rate > 0) || Charges < 0 ||
            Charges > 0 && (!(BoostRate > 0) || !(BoostChance >= 0 && BoostChance <= 1)))
            throw new InvalidOperationException("The selected constellation has no valid study forecast.");
        int low = Need - 1, high = (int)Math.Min(int.MaxValue, Math.Ceiling(Need / Chance));
        while (ByStudy(high) < probability)
        {
            if (high == int.MaxValue) throw new InvalidOperationException("The forecast exceeds the study limit.");
            low = high;
            high = (int)Math.Min(int.MaxValue, 2L * high);
        }
        while (high - low > 1)
        {
            int middle = low + (high - low) / 2;
            if (ByStudy(middle) >= probability) high = middle;
            else low = middle;
        }
        return high;
    }

    internal double ByStudy(int studies)
    {
        if (studies < Need) return 0;
        int first = Math.Min(studies, Charges), rest = studies - first;
        if (first == 0 || rest == 0 || Chance == BoostChance)
            return Math.Clamp(1 - Probabilities(studies, rest == 0 ? BoostChance : Chance).Sum(), 0, 1);

        // Split the independent binomials at depletion. For each number of
        // successes before it, sum the probability of falling short afterwards.
        var a = Probabilities(first, BoostChance);
        var b = Probabilities(rest, Chance);
        double missing = 0, tail = 0;
        for (int i = 0; i < Need; i++)
        {
            tail += b[i];
            missing += a[Need - i - 1] * tail;
        }
        return Math.Clamp(1 - missing, 0, 1);
    }

    // Binomial PMF through Need-1. Retain the logs even when the first few
    // probabilities underflow for goals requiring thousands of observations.
    private double[] Probabilities(int n, double p)
    {
        var mass = new double[Need];
        if (p == 0 || n == 0) mass[0] = 1;
        else if (p == 1) { if (n < Need) mass[n] = 1; }
        else
        {
            double q = double.LogP1(-p), ratio = Math.Log(p) - q;
            double log = n * q;
            mass[0] = Math.Exp(log);
            for (int i = 1; i < Need && i <= n; i++)
            {
                log += Math.Log((n - i + 1d) / i) + ratio;
                mass[i] = Math.Exp(log);
            }
        }
        return mass;
    }
}
