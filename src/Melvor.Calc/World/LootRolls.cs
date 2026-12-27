// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// A reproducible sequence of whole-action loot rolls. One sample follows the entire run, including
/// supply fights. Preparing an event previews this sequence. Only advancing time commits rolls.
/// </summary>
internal sealed record LootRolls(int Sample = -1, int Count = 1, long Cursor = 0, string? Source = null,
    StackDistribution? Drop = null, double Phase = 0, double UntilHit = 0, bool Approximate = false)
{
    internal sealed record Gear(string Item, Func<PlanRow, StackDistribution?> Table, LootRolls? Rolls = null);
    internal Gear[]? Equipment { get; init; }
    // Keep the sampled remaining wait for a Thieving target across supply
    // stops. The supplier uses its own draws within the same sample.
    internal LootRolls? Ingredients { get; init; }

    internal LootRolls SupplyStream() =>
        (Ingredients ?? new LootRolls(Cursor: 1L << 56)) with { Sample = Sample, Count = Count, Equipment = Equipment };

    internal LootRolls AfterSupply(LootRolls next) =>
        this with { Ingredients = next, Equipment = next.Equipment, Approximate = Approximate || next.Approximate };

    internal sealed record Batch(double Hours, double Quantity, bool Reached, LootRolls Next)
    {
        internal string? Rank { get; init; }
        private IReadOnlyDictionary<string, double>? Extra { get; init; }

        internal double Amount(string item, double expected) =>
            item == Next.Drop?.Item ? Quantity : Extra?.GetValueOrDefault(item, expected) ?? expected;

        // Only roll side items the script actually wants to equip. Their own
        // stack tables are exact, but correlations with the primary roll are
        // approximated by independent draws. Keep draws stable across levels.
        internal Batch WithGear(PlanRow row, double phase, bool whole)
        {
            if (Next.Equipment is not { } equipment || Hours <= 0) return this;
            var later = (Gear[])equipment.Clone();
            var extra = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 0; i < equipment.Length; i++)
            {
                var gear = equipment[i];
                if (!row.Gives.ContainsKey(gear.Item) || gear.Table(row) is not { } table) continue;
                var stream = gear.Rolls ?? new LootRolls(Next.Sample, Next.Count, Cursor: (i + 1L) << 32);
                var batch = stream.Roll(row.RowId, table, row.ActionsPerHour, Hours, double.PositiveInfinity, 0, whole, phase);
                extra[gear.Item] = batch.Quantity;
                later[i] = gear with { Rolls = batch.Next };
            }
            return extra.Count == 0 ? this : this with { Extra = extra, Next = Next with { Equipment = later, Approximate = true } };
        }
    }
    internal readonly record struct Window(double Hours, double Stock, double UsePerHour, double Minimum);
    private LootWait.Hit[]? History { get; init; }
    private int HitIndex { get; init; }
    private double HistoryChance { get; init; }

    // Sample once in each equal-probability interval. In the five intervals containing the
    // UI's quantiles, use those probabilities so the corresponding finish actions are exact.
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
    /// Stop at the next deterministic event or the first action that pays the target. An item goal
    /// can require new drops or the quantity left after paying for the actions.
    /// Keep the entire last stack.
    /// </summary>
    internal Batch Roll(string source, StackDistribution drop, double actionsPerHour, double hours, double needed,
        double costPerAction, bool wholeActions, double actionPhase, Window? training = null,
        (double Left, string Rank)? promotion = null)
    {
        double phase = wholeActions ? actionPhase : source == Source ? Phase : 0;
        bool continuing = source == Source && drop.SameStacks(Drop);
        double untilHit = continuing ? UntilHit : 0;
        var history = continuing ? History : null;
        double historyChance = history is null ? drop.Chance : HistoryChance;
        int index = continuing ? HitIndex : 0;
        double cap = Math.Floor(phase + hours * actionsPerHour + 1e-9);
        double paid = 0, actions = 0;
        long cursor = Cursor;
        bool approximate = Approximate;
        double NextDraw() => Uniform(Sample, Count, cursor++);
        // With fractional rates, costs from the earlier part of an action have already been spent.
        if (!wholeActions) needed -= phase * costPerAction;
        bool reached = false;
        // A rank counts gross loot, including stacks spent on the way.
        // Keep the draw for the original request when splitting a sampled run.
        double untilRank = promotion?.Left ?? double.PositiveInfinity;
        if (drop.Certain)
        {
            double net = drop.Max - costPerAction;
            double target = net > 0 ? Math.Max(1, Math.Ceiling(needed / net - 1e-10)) : double.PositiveInfinity;
            cap = Math.Min(cap, Math.Max(1, Math.Ceiling(untilRank / drop.Max - 1e-10)));
            reached = double.IsFinite(target) && target <= cap;
            actions = Math.Min(cap, target);
            paid = actions * drop.Max;
        }
        else
        {
            if (cursor == 0 && costPerAction == 0 && needed is > 0 and <= int.MaxValue &&
                drop.Wait(Math.Max(1, (int)Math.Ceiling(needed - 1e-9))) is { } wait)
                history = wait.History(NextDraw(), NextDraw);
            double logMiss = double.LogP1(-drop.Chance);
            // An action's drop chance can change at a level boundary. Keep the
            // sampled percentile of the wait still ahead. Given W=k, the draw
            // lies uniformly between 1-(1-p)^(k-1) and 1-(1-p)^k. Invert that
            // same draw with the new chance, in log space for long waits.
            double Rescale(double count, double oldChance)
            {
                if (oldChance == drop.Chance) return count;
                if (drop.Chance == 1) return 1;
                double before = count <= 1 ? 0 : (count - 1) * double.LogP1(-oldChance);
                double tail = before + double.LogP1(-NextDraw() * oldChance);
                return Math.Max(1, Math.Ceiling(tail / logMiss));
            }
            if (untilHit > 0) untilHit = Rescale(untilHit, Drop!.Chance);
            // Once the bank covers the remaining training time, another miss would
            // cost XP. Stop at that action even if a larger batch was planned.
            double stop = double.PositiveInfinity;
            // A payment on the last kill before a level or timer can cover the
            // remaining window. Check it before ending the batch at that boundary.
            while (true)
            {
                if (training is { } w && w.Stock + paid > 0 && w.Stock + paid >= w.Minimum)
                {
                    double spare = w.Hours - (w.Stock + paid) / w.UsePerHour;
                    stop = Math.Max(actions, Math.Ceiling(phase + Math.Max(0, spare) * actionsPerHour - 1e-9));
                    cap = Math.Min(cap, stop);
                }
                if (actions >= cap) break;
                if (untilHit == 0 && history is not null && index < history.Length)
                    untilHit = Rescale(history[index].Wait, historyChance);
                if (untilHit == 0)
                {
                    // For a very large request, sample a block far from the final action using its
                    // normal approximation. Leave at least eight standard deviations of headroom
                    // and resolve the finish with the discrete table. A short wait stays exact.
                    double gap = Math.Min(needed + costPerAction * actions, untilRank) - paid;
                    double block = Math.Min(cap - actions, Math.Floor(gap / (2 * drop.Mean)));
                    if (double.IsFinite(block) && block * drop.Chance >= 4096 &&
                        block * drop.Mean + 8 * Math.Sqrt(block * drop.Variance) < gap)
                    {
                        double z = Math.Sqrt(-2 * Math.Log(NextDraw())) * Math.Cos(Math.Tau * NextDraw());
                        paid += drop.Block(block, block * drop.Mean + z * Math.Sqrt(block * drop.Variance));
                        actions += block;
                        approximate = true;
                        continue;
                    }
                    untilHit = drop.Chance == 1 ? 1 : Math.Max(1, Math.Ceiling(double.LogP1(-NextDraw()) / logMiss));
                }
                if (untilHit > cap - actions)
                {
                    untilHit -= cap - actions;
                    actions = cap;
                    break;
                }
                actions += untilHit;
                untilHit = 0;
                paid += history is not null && index < history.Length ? history[index++].Stack
                    : drop.FixedStack ? drop.Max : drop.Stack(NextDraw());
                if (paid - costPerAction * actions >= needed - 1e-9) { reached = true; break; }
                if (paid >= untilRank - 1e-9) break;
            }
            if (actions >= stop) reached = true;
        }

        bool promoted = !reached && promotion.HasValue && paid >= untilRank - 1e-9;
        double elapsed = reached || promoted ? (actions - phase) / actionsPerHour : hours;
        double remainder = reached || promoted || wholeActions ? 0 : phase + elapsed * actionsPerHour - actions;
        var next = this with
        {
            Cursor = cursor, Source = source, Drop = drop, UntilHit = untilHit, Phase = Math.Max(0, remainder), Approximate = approximate,
            History = history, HistoryChance = historyChance, HitIndex = index,
        };
        return new Batch(elapsed, paid, reached, next) { Rank = promoted ? promotion?.Rank : null };
    }
}
