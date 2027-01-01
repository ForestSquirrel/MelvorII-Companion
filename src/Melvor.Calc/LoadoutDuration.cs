// SPDX-License-Identifier: MIT
namespace Melvor.Calc;

// All checkpoints advance the same seeded engine. Compare disjoint halves
// with equal kill counts, never cumulative rates with overlapping samples.
internal sealed class ConfirmationTrial(bool shortPace)
{
    internal bool Shortened { get; private set; }

    internal void Run(CombatEngine engine, long kills, long ticks, CancellationToken cancel = default)
    {
        var t = engine.Tally;
        void Advance(long target, long end) =>
            engine.Run(e =>
            {
                cancel.ThrowIfCancellationRequested();
                return e.Tally.Deaths > 0 || e.Tally.Kills >= target;
            }, end);

        // A weak or unknown auto-eat margin requires full exposure.
        long first = shortPace ? 32 : 64;
        if (engine.DirectHits().AutoMargin > 0 && kills > first * 2)
        {
            Advance(first, ticks);
            for (long target = first * 2; target < kills && t.Deaths == 0 && t.Ticks < ticks; target *= 2)
            {
                double half = t.Hours;
                Advance(target, ticks);
                if (t.Deaths > 0 || t.Ticks >= ticks || t.Kills != target) break;
                if (Math.Abs(t.Hours - 2 * half) > .06 * t.Hours / 2) continue;
                Shortened = target == 64;
                return;
            }
        }
        if (t.Deaths == 0 && t.Ticks < ticks) Advance(kills, ticks);
    }
}
