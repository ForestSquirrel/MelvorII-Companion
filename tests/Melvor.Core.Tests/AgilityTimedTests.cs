// SPDX-License-Identifier: MIT
using Melvor.Calc;

namespace Melvor.Core.Tests;

public class AgilityTimedTests
{
    [Fact]
    public void Clean_path_takes_the_sum_of_its_intervals()
    {
        var d = Agility.RunTimeDistribution([(0.9, 0, 0, 100), (0.5, 0, 0, 200), (1, 0, 0, 0)]);
        Assert.Equal(1.0, d[300], 12);
        Assert.Single(d);
    }

    [Fact]
    public void Repeats_add_time_and_skips_remove_it()
    {
        // Obstacle 0 always passes; obstacle 1 (60 ticks) fails half the time and always repeats; obstacle 2 may be skipped.
        var d = Agility.RunTimeDistribution([(1, 0, 0, 30), (0.5, 0, 1, 60), (1, 0.25, 0, 90)]);
        // k tries of obstacle 1 with P = 0.5^k; obstacle 2 adds 90 unless skipped (25 %).
        Assert.Equal(0.5 * 0.75, d[30 + 60 + 90], 12);
        Assert.Equal(0.5 * 0.25, d[30 + 60], 12);
        Assert.Equal(0.25 * 0.75, d[30 + 120 + 90], 12);
        Assert.Equal(1.0, d.Values.Sum(), 9);
    }

    [Fact]
    public void Matches_a_monte_carlo_of_the_game_loop()
    {
        var obs = new (double P, double Skip, double Repeat, long Ticks)[] { (0.8, 0, 0.5, 50), (0.7, 0.2, 0.3, 80), (0.9, 0.1, 0, 40), (0.6, 0.3, 0.6, 70) };
        var exact = Agility.RunTimeDistribution(obs);
        var rng = new Random(5);
        var counts = new Dictionary<long, int>();
        int runs = 200_000;
        for (int run = 0; run < runs; run++)
        {
            // ActiveAgilityCoursePath: Start resets the clock; a fail restarts unless it repeats; a skip is rolled on arrival after a normal completion.
            long t = 0;
            int i = 0;
            while (true)
            {
                t += obs[i].Ticks;
                if (rng.NextDouble() < obs[i].P)
                {
                    if (i == obs.Length - 1) break;
                    i++;
                    if (rng.NextDouble() < obs[i].Skip)
                    {
                        if (i == obs.Length - 1) break;
                        i++;
                    }
                }
                else if (rng.NextDouble() >= obs[i].Repeat) { t = 0; i = 0; }
            }
            counts[t] = counts.GetValueOrDefault(t) + 1;
        }
        double meanExact = exact.Sum(kv => kv.Key * kv.Value);
        double meanMc = counts.Sum(kv => (double)kv.Key * kv.Value) / runs;
        Assert.InRange(meanMc, meanExact * 0.99, meanExact * 1.01);
        foreach (var (t, p) in exact.Where(kv => kv.Value > 0.02))
            Assert.InRange(counts.GetValueOrDefault(t) / (double)runs, p - 0.01, p + 0.01);
    }
}
