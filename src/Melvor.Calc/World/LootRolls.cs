namespace Melvor.Calc.World;

/// <summary>
/// A reproducible sequence of whole-kill loot rolls. One sample follows the entire run, including
/// supply fights. Preparing an event previews this sequence. Only advancing time commits rolls.
/// </summary>
internal sealed record LootRolls(int Sample = -1, int Count = 1, long Cursor = 0, string? Enemy = null,
    CombatDrop? Drop = null, double Phase = 0, double UntilHit = 0, bool Approximate = false)
{
    internal sealed record Batch(double Hours, double Quantity, bool Reached, LootRolls Next);
    internal readonly record struct Window(double Hours, double Stock, double UsePerHour, double Minimum);
    private LootWait.Hit[]? History { get; init; }
    private int HitIndex { get; init; }

    // Sample once in each equal-probability interval. In the five intervals containing the
    // UI's quantiles, use those probabilities so the corresponding finish kills are exact.
    private static readonly double[] Presets = Enum.GetValues<LuckLevel>().Select(l => l.Quantile()).ToArray();
    private static double Position(int sample, int count)
    {
        foreach (double p in Presets)
            if (Math.Ceiling(p * count) - 1 == sample) return p;
        return (sample + 0.5) / count;
    }

    // Balance the first wait across all paths. Further rolls depend only on the sample and cursor.
    // In particular a split at a Hitpoints level, a food change or the offline cap draws no new wait.
    private static double Uniform(int sample, int count, long draw)
    {
        if (draw == 0 && count > 1) return Position(sample, count);
        ulong z = ((ulong)draw * 0x9E3779B97F4A7C15UL) + (ulong)(sample + 1) * 0xD1B54A32D192ED03UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return ((uint)((z ^ (z >> 31)) >> 32) + 0.5) / 4294967296.0;
    }

    /// <summary>
    /// Stop at the next deterministic event or the first kill that pays the target. For combat loot
    /// the target is gross new loot. When supplying a skill it is the stock still missing, including
    /// anything spent by the fight itself. Quantities in the last stack are never clipped.
    /// </summary>
    internal Batch Roll(string enemy, CombatDrop drop, double killsPerHour, double hours, double needed,
        double costPerKill, bool wholeActions, double actionPhase, Window? training = null)
    {
        double phase = wholeActions ? actionPhase : enemy == Enemy ? Phase : 0;
        bool continuing = enemy == Enemy && drop == Drop;
        double untilHit = continuing ? UntilHit : 0;
        var history = continuing ? History : null;
        int index = continuing ? HitIndex : 0;
        double cap = Math.Floor(phase + hours * killsPerHour + 1e-9);
        double paid = 0, kills = 0;
        long cursor = Cursor;
        bool approximate = Approximate;
        double NextDraw() => Uniform(Sample, Count, cursor++);
        // With fractional rates, costs from the earlier part of a kill have already been spent.
        if (!wholeActions) needed -= phase * costPerKill;
        bool reached = false;
        if (drop.Certain)
        {
            double net = drop.Max - costPerKill;
            double target = net > 0 ? Math.Max(1, Math.Ceiling(needed / net - 1e-10)) : double.PositiveInfinity;
            reached = double.IsFinite(target) && target <= cap;
            kills = Math.Min(cap, target);
            paid = kills * drop.Max;
        }
        else
        {
            if (cursor == 0 && costPerKill == 0 && needed is > 0 and <= int.MaxValue &&
                drop.Wait(Math.Max(1, (int)Math.Ceiling(needed - 1e-9))) is { } wait)
                history = wait.History(NextDraw(), NextDraw);
            double logMiss = double.LogP1(-drop.Chance);
            // Once the bank covers the remaining training time, another miss would
            // cost XP. Stop at that kill even if a larger batch was planned.
            double stop = double.PositiveInfinity;
            while (kills < cap)
            {
                if (training is { } w && w.Stock + paid > 0 && w.Stock + paid >= w.Minimum)
                {
                    double spare = w.Hours - (w.Stock + paid) / w.UsePerHour;
                    stop = Math.Max(kills, Math.Ceiling(phase + Math.Max(0, spare) * killsPerHour - 1e-9));
                    cap = Math.Min(cap, stop);
                    if (kills >= cap) break;
                }
                if (untilHit == 0 && history is not null && index < history.Length)
                    untilHit = history[index].Wait;
                if (untilHit == 0)
                {
                    // For a very large request, sample a block far from the final kill using its
                    // normal approximation. Leave at least eight standard deviations of headroom
                    // and resolve the finish with the discrete table. A short wait stays exact.
                    double gap = needed + costPerKill * kills - paid;
                    double block = Math.Min(cap - kills, Math.Floor(gap / (2 * drop.Mean)));
                    if (double.IsFinite(block) && block * drop.Chance >= 4096 &&
                        block * drop.Mean + 8 * Math.Sqrt(block * drop.Variance) < gap)
                    {
                        double z = Math.Sqrt(-2 * Math.Log(NextDraw())) * Math.Cos(Math.Tau * NextDraw());
                        paid += drop.Block(block, block * drop.Mean + z * Math.Sqrt(block * drop.Variance));
                        kills += block;
                        approximate = true;
                        continue;
                    }
                    untilHit = drop.Chance == 1 ? 1 : Math.Max(1, Math.Ceiling(double.LogP1(-NextDraw()) / logMiss));
                }
                if (untilHit > cap - kills)
                {
                    untilHit -= cap - kills;
                    kills = cap;
                    break;
                }
                kills += untilHit;
                untilHit = 0;
                paid += history is not null && index < history.Length ? history[index++].Stack
                    : drop.FixedStack ? drop.Max : drop.Stack(NextDraw());
                if (paid - costPerKill * kills >= needed - 1e-9) { reached = true; break; }
            }
            if (kills >= stop) reached = true;
        }

        double elapsed = reached ? (kills - phase) / killsPerHour : hours;
        double remainder = reached || wholeActions ? 0 : phase + elapsed * killsPerHour - kills;
        var next = this with
        {
            Cursor = cursor, Enemy = enemy, Drop = drop, UntilHit = untilHit, Phase = Math.Max(0, remainder), Approximate = approximate,
            History = history, HitIndex = index,
        };
        return new Batch(elapsed, paid, reached, next);
    }
}
