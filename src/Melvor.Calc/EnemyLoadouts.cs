// SPDX-License-Identifier: MIT
using Melvor.Core.Progress;

namespace Melvor.Calc;

/// <summary>One immutable player and settings snapshot. Sequential searches may share
/// equipment projections across enemies and identical confirmations across supply retries.</summary>
public sealed class EnemyLoadouts(PlayerState player, LoadoutCatalog catalog)
{
    private readonly Dictionary<(PreparedOptimizerPool, string?, string?, int?), CombatOptimizer.RankSession> _sessions = [];
    private readonly LightSearch _search = new();

    public OptimizerResult Find(OptimizerInput input, PreparedOptimizerPool pool, IReadOnlySet<string>? excluded,
        bool idle, CancellationToken cancel, Action<OptimizerProgress>? progress, bool alternatives = false)
    {
        cancel.ThrowIfCancellationRequested();
        progress?.Invoke(new("screening", 0, 1));
        var key = (pool, input.Style, input.Stance, input.BigHitAt);
        if (!_sessions.TryGetValue(key, out var session))
            _sessions[key] = session = new(input, player, catalog) { ExcludedSupplies = excluded, CacheStats = !idle };
        int jobs = Environment.ProcessorCount;
        var ranking = session.PlannerPicks(input.Enemy, input.Area, jobs, cancel);
        progress?.Invoke(new("screening", 1, 1));
        cancel.ThrowIfCancellationRequested();
        progress?.Invoke(new("simulating", 0, ranking.Picks.Count));
        var runs = _search.Measure(input, pool, player, ranking.Picks, jobs, cancel, alternatives: alternatives);
        cancel.ThrowIfCancellationRequested();
        progress?.Invoke(new("simulating", ranking.Picks.Count, ranking.Picks.Count));

        // Resource trials can preserve the original leader to drive the next
        // supply exclusion. The simulator always reports raw throughput order.
        var best = runs.Candidates.Where(c => c.Run.KillsPerHour > 0 && c.Run.DeathsPerHour == 0 &&
            (input.BigHitAt is null || c.Run.BigHitsPerHour > 0) &&
            !c.Run.UsedPerHour.Any(p => p.Value > 0 && excluded?.Contains(p.Key) == true)).ToList();
        if (!idle && input.BigHitAt is null) best = best.OrderByDescending(c => c.Run.KillsPerHour).ToList();
        int simulated = runs.Pilots + runs.Finals;
        var notes = new List<string>();
        if (best.Count == 0 && input.BigHitAt is { } minimum && runs.Candidates.Length > 0 &&
            runs.Candidates.All(c => c.Run.BigHitsPerHour == 0))
            notes.Add($"No surviving finalist landed a hit of at least {minimum} damage.");
        else if (best.Count == 0 && _search.Risk is { } risk)
        {
            notes.Add(risk.Class switch
            {
                null => "Peak damage is unknown. Auto-eat and manual survival are uncertain.",
                "auto" => "No eligible loadout completed the auto-eat checks.",
                "manual" when risk.Hit.AutoFloor is null => "Manual eating required for this loadout. Auto-eat is unavailable.",
                _ => Warning(risk.Hit)
            });
            if (!idle && risk.Class == "manual")
            {
                var p = risk.Pick;
                var gear = new CombatLoadout(p.Equipment, p.Stance, p.Spell, p.Prayers, input.Food, input.SlayerTask, input.SlayerTargets);
                if (pool.Replay(input.Enemy, input.Area, gear, p.Toolbelt, p.Imbuement, input.BigHitAt, input.FinalKills, true, null, cancel: cancel) is { } observed)
                {
                    best.Add(observed);
                    notes.Add("Rates below are from auto-eat. Manual play was not simulated.");
                }
                simulated++;
            }
        }
        return new(best, ranking.Outfits, simulated, notes) { Pilots = runs.Pilots };
    }

    public static OptimizerCandidate? Confirm(OptimizerInput input, PreparedOptimizerPool pool, LoadoutPick pick, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var setup = CombatOptimizer.PickSetup(input, pick);
        if (new ScreenedPick(pick, new CombatEngine(setup, 1).DirectHits()).Class != "auto") return null;
        var run = CombatFight.Summarize(setup, 2400, 500, 837197, true, true, reuseStats: true, cancel: cancel);
        cancel.ThrowIfCancellationRequested();
        if (run.DeathsPerHour > 0 || !(run.KillsPerHour > 0)) return null;
        double ammo = pick.Equipment.Values.Where(id => pool.GetInfo(id)?.AmmoType is not null).Sum(id => run.UsedPerHour.GetValueOrDefault(id));
        return new(pick.Equipment, pick.Toolbelt, pick.Prayers, pick.Imbuement, pick.Stance, pick.Spell, run, 0, ammo);
    }

    public static string Warning(DirectHitScreen hit) => hit.ManualMargin switch
    {
        <= 0 => "One hit can kill at full HP. Manual eating cannot prevent that.",
        > 0 when hit.AutoMargin <= 0 => "Manual eating required for this loadout. Auto-eat cannot cover the peak hit.",
        _ => "Deaths observed. Manual survival is uncertain."
    };

    // Compare each supply separately. Saving an arrow cannot pay for a rune.
    public static IEnumerable<OptimizerCandidate> Alternatives(OptimizerResult result, double floor = 0)
    {
        if (result.Best.FirstOrDefault() is not { Run.DeathsPerHour: 0 } best) yield break;
        var eligible = result.Best.Where(c => c.Run.DeathsPerHour == 0 && c.Run.KillsPerHour > 0 &&
            c.Run.KillsPerHour >= floor * best.Run.KillsPerHour).ToArray();
        static bool Dominates(OptimizerCandidate a, OptimizerCandidate b)
        {
            double ratio = a.Run.KillsPerHour / b.Run.KillsPerHour;
            return ratio >= 1 && a.Run.FoodPerHour <= b.Run.FoodPerHour * ratio &&
                a.Run.Prayer.ActivationCost <= b.Run.Prayer.ActivationCost &&
                a.Run.PrayerPointsPerHour <= b.Run.PrayerPointsPerHour * ratio &&
                a.Run.UsedPerHour.All(p => p.Value <= b.Run.UsedPerHour.GetValueOrDefault(p.Key) * ratio);
        }
        for (int i = 1; i < eligible.Length; i++)
            if (!eligible.Take(i).Any(c => Dominates(c, eligible[i]))) yield return eligible[i];
    }
}
