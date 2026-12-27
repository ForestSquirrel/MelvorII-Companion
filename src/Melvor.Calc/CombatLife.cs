// SPDX-License-Identifier: MIT
namespace Melvor.Calc;

/// <summary>Time from full health to death. Each simulator restart starts a new life.</summary>
internal readonly record struct CombatLife(int Count, double Mean, double Variance)
{
    internal static CombatChances Observe(CombatEngine engine, CombatSetupInput input, int seed)
    {
        var chances = engine.Chances;
        if (!chances.DropsLoot || engine.Tally.Deaths == 0 || engine.Tally.Kills == 0 || input.Supplies is not null)
            return chances;
        // Keep only completed intervals. The last, unfinished life is censored at the end of
        // the run. Neither a combat table nor the optimizer needs the extra sampling pass.
        var lives = new List<double>();
        Intervals(engine, lives);
        return chances with { Life = new Lazy<CombatLife?>(() => Measure(lives, input, seed)) };
    }

    private static void Intervals(CombatEngine engine, List<double> lives)
    {
        double last = 0;
        foreach (var e in engine.Log)
            if (e.Kind == "death")
            {
                lives.Add(e.Hours - last);
                last = e.Hours;
            }
    }

    private static CombatLife? Measure(List<double> lives, CombatSetupInput input, int seed)
    {
        // The ordinary table stops at 300 kills or ten hours. Only a selected risky fight
        // needs a better estimate. Bound the work even when deaths are very rare.
        const int aim = 96;
        if (lives.Count < aim)
        {
            var more = new CombatEngine(input, unchecked(seed + 1));
            more.Run(e => e.Tally.Deaths >= aim - lives.Count || e.Tally.Kills >= 6_000 || e.Tally.Events >= 150_000,
                (long)(48 * CombatEngine.TicksPerHour));
            Intervals(more, lives);
        }
        if (lives.Count < 20) return null;
        double m = lives.Average();
        return new CombatLife(lives.Count, m, lives.Sum(t => (t - m) * (t - m)) / (lives.Count - 1));
    }
}
