// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text.Json;
using Melvor.Core.Progress;

namespace Melvor.Calc;

internal sealed record ScreenedPick(LoadoutPick Pick, DirectHitScreen Hit)
{
    // Null means the damage formula could not be bounded. Never infer safety
    // from an unsupported component, even if a short pilot survives.
    internal string? Class => Hit.ManualMargin switch
    {
        null => null,
        <= 0 => "lethal",
        _ when Hit.AutoMargin > 0 || Hit.PeakHit == 0 => "auto",
        _ => "manual"
    };
}

public sealed partial class LightSearch
{
    internal ScreenedPick[] Partition(OptimizerInput input, PreparedOptimizerPool pool, PlayerState player,
        IReadOnlyList<LoadoutPick> picks, ParallelOptions parallel, PilotMatchup matchup)
    {
        // Only generate defensive proposals if the leading outfit needs them.
        // Screen every proposed outfit, including combined swaps, before the
        // first pilot. Do not extrapolate a bound to unvisited gear.
        IEnumerable<LoadoutPick> proposals = picks;
        if (!(matchup.Margin > 0))
        {
            var seeds = picks.DistinctBy(p => p.Equipment.GetValueOrDefault(CombatOptimizer.WeaponSlotId)).Take(2);
            proposals = picks.Concat(seeds.SelectMany(p => Defensive(input, pool, player, p, parallel)));
        }
        var unique = proposals.DistinctBy(PickKey).ToArray();
        var result = new ScreenedPick[unique.Length];
        Parallel.For(0, unique.Length, parallel, i =>
        {
            var p = unique[i];
            result[i] = new(p, new CombatEngine(CombatOptimizer.PickSetup(input, p), 1).DirectHits());
        });
        return result;
    }
}
