// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>
/// Sorted finish times for complete sampled routes. Blocked draws count
/// as infinite. Keep just the timeline closest to the requested percentile.
/// </summary>
public record RouteForecast(WorldRun Example, IReadOnlyList<double> Times, LuckLevel Luck, int ExampleIndex)
{
    public double ReachedChance => (double)Times.Count(double.IsFinite) / Times.Count;
    public double ChanceBy(double hours) => (double)Times.Count(t => t <= hours && double.IsFinite(t)) / Times.Count;
    public double HoursAt(double p) => Times[Math.Clamp((int)Math.Ceiling(p * Times.Count) - 1, 0, Times.Count - 1)];
    public double Hours => HoursAt(Luck.Quantile());
    public bool Reached => double.IsFinite(Hours);
    public bool Incomplete => AtLimit(Example);

    internal static bool AtLimit(WorldRun run) =>
        run.Events.LastOrDefault()?.Event is Stuck { Why: Stuck.Limit or Stuck.DateLimit };

    internal static int SelectSample((double Hours, int Sample)[] results, LuckLevel luck)
    {
        Array.Sort(results);
        int selected = (int)Math.Ceiling(luck.Quantile() * results.Length) - 1;
        // Show a typical success if too few routes reach the chosen percentile.
        int index = double.IsFinite(results[selected].Hours) ? selected : results.Count(p => double.IsFinite(p.Hours)) / 2;
        return results[index].Sample;
    }
}
