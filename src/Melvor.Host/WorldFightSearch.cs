// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;

namespace Melvor.Host;

/// <summary>Bound the expensive owned-gear searches while retaining the Planner's original candidates.</summary>
internal static class WorldFightSearch
{
    // Fast kills and frequent enemy misses can have almost opposite rankings.
    internal static int Limit(string? measure) => PlannerView.TaskFightsSearched + (measure switch
    {
        null => 0,
        "evades" => 2,
        _ => 1,
    });

    // When the leading setup will exhaust the wallet, try a separate gear search
    // for that enemy. Turning off prayers can also change the best weapon or tools.
    internal static PlanCombatSource? PrayerRetry(CombatTarget goal, IEnumerable<PlanCombatSource> offers, double wallet)
    {
        if (goal.MinPrayerCost > 0 || goal.Measure == "prayerPoints" || goal.Dungeon is not null || goal.Need <= 0) return null;
        var (fight, rate) = offers.Where(f => f.KillsPerHour > 0 && f.Loadout is not null)
            .Select(f => (Fight: f, Rate: CombatSchedule.Rate(f.Config(f.Loadout!, f.Style, f.Stance, goal.MinHit)
                with { OnSlayerTask = f.Slayer.Count > 0, HitRates = f.HitRates }, goal)))
            .Where(x => x.Rate > 0).OrderBy(x => x.Fight.Chances?.DeathsPerHour > 0).ThenByDescending(x => x.Rate)
            .FirstOrDefault();
        return fight is { Prayer.ActivationCost: > 0 } &&
            Math.Max(fight.Prayer.ActivationCost, fight.Prayer.SpentPerHour * goal.Need / rate) > wallet + 1e-9 ? fight : null;
    }

    /// <summary>The actual owned-gear search space. Finding an item once does not mean we still own it.</summary>
    internal static string GearKey(OptimizerInput input)
    {
        // A second copy can fill a second ring slot. Beyond the number of matching slots,
        // consuming another arrow or potion only changes stock, which is checked separately.
        var copies = input.Slots.SelectMany(s => s.Pool).GroupBy(id => id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => Math.Min(g.Count(), input.Copies?.GetValueOrDefault(g.Key, long.MaxValue) ?? long.MaxValue));
        var key = new
        {
            input.Levels, input.BaseMods.Entries, input.BaseMods.CombatEffects, input.Slots, copies,
            input.Pinned, input.Start, input.Food, input.Spells, input.StartStance, input.StartSpell,
            input.Style, input.Stance, input.BigHitAt, input.FinalKills, input.FinalTop, input.RecordHits, input.ExploreEvades,
            input.SlayerTask, input.SlayerTargets,
        };
        // This key is repeated on each loadout and plan row. Keep it small.
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key)));
    }

    // The full and supply-restricted searches can independently find the same setup.
    // Equal rates alone do not mean the fights use the same equipment or inputs.
    internal static bool SameSetup(OptimizeCandidateDto a, OptimizeCandidateDto b)
    {
        static bool SameSlots(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right) =>
            left.Count == right.Count && left.All(p => right.GetValueOrDefault(p.Key) == p.Value);
        return a.Stance.Id == b.Stance.Id && a.Spell?.Id == b.Spell?.Id && a.Imbuement?.Id == b.Imbuement?.Id
            && SameSlots(a.Equipment, b.Equipment) && SameSlots(a.Toolbelt, b.Toolbelt)
            && a.Prayers.Select(p => p.Id).SequenceEqual(b.Prayers.Select(p => p.Id));
    }

    /// <summary>A faster measured finalist may cost more supplies. The world compares both complete routes.</summary>
    internal static OptimizerCandidate? Faster(OptimizerResult result, string measure)
    {
        double PerHour(OptimizerCandidate c) => c.Run.KillsPerHour <= 0 ? 0 : measure switch
        {
            "damage" => c.Run.EnemyHpDamagePerHour,
            "evades" => c.Run.EvadesPerHour,
            "prayerPoints" => c.Run.Prayer.CreditPerHour,
            "hits" => c.Run.BigHitsPerHour,
            "slayerCoins" => c.Run.Slayer.Sum(r => r.Coins * (1 + r.DoubleChance)) * c.Run.KillsPerHour,
            "slayerXp" => c.Run.Slayer.Sum(r => r.Xp * (1 + r.DoubleChance)) * c.Run.KillsPerHour,
            _ when GuildFightRates.Supports(measure) => c.Run.Guild.Rate(measure),
            _ => c.Run.KillsPerHour,
        };
        var first = result.Best.FirstOrDefault();
        double baseline = first is null ? 0 : PerHour(first);
        var candidates = measure == "evades" ? result.Best.Concat(result.EvadeCandidates) : result.Best;
        return candidates.Where(c => PerHour(c) > baseline && double.IsFinite(PerHour(c)) &&
                (first is null || c.Run.DeathsPerHour <= first.Run.DeathsPerHour))
            .OrderByDescending(PerHour).FirstOrDefault();
    }

    internal static IReadOnlyList<CombatEnemyRowDto> Enemies(IEnumerable<CombatEnemyRowDto> candidates,
        bool damage, int? minHit, string? measure)
    {
        if (measure is not null && GuildFightRates.Supports(measure))
        {
            // Use saved-gear observations when available. Keep a second way to pick an
            // enemy for effects the current gear cannot produce or fast fights never trigger.
            var all = candidates.ToList();
            int n = Limit(measure);
            var measured = all.Where(e => e.Measures?.Guild.Rate(measure) > 0)
                .OrderBy(e => e.Values.GetValueOrDefault("deaths") > 0)
                .ThenByDescending(e => e.Measures!.Guild.Rate(measure)).Take(n / 2);
            var other = all.OrderBy(e => e.Values.GetValueOrDefault("deaths") > 0)
                .ThenByDescending(e => measure switch
                {
                    "autoEat" or "lifesteal" => e.Values.GetValueOrDefault("taken") ?? 0,
                    "stuns" => e.Values.GetValueOrDefault("kills") ?? 0,
                    _ => (e.Values.GetValueOrDefault("kills") ?? 0) * e.Hp,
                }).ThenByDescending(e => e.Hp);
            return [.. measured.Concat(other).DistinctBy(e => e.Id).Take(n)];
        }
        var ranked = candidates.Where(e => minHit is null || e.Hp >= minHit)
            .OrderByDescending(e => (e.Values["kills"] ?? 0) * (damage || minHit is not null ? e.Hp : 1))
            .ThenBy(e => e.Hp).ToList();
        var picks = ranked.Take(PlannerView.TaskFightsSearched).ToList();
        int limit = Limit(measure);
        if (picks.Count >= limit || picks.Count == ranked.Count) return picks;

        // The seeded current-gear table already ran these fights. Use actual damage, incoming
        // misses and threshold crossings to widen the set. They do not prove a task can be done.
        double Rate(CombatEnemyRowDto e) => measure switch
        {
            "damage" => e.Measures?.EnemyHpDamagePerHour ?? 0,
            "evades" => e.Measures?.EvadesPerHour ?? 0,
            "prayerPoints" => e.Measures?.Prayer.CreditPerHour ?? 0,
            "hits" when minHit is { } hit => e.Measures?.Hits?.AtLeast(hit) ?? 0,
            _ => e.Values["kills"] ?? 0,
        };
        picks.AddRange(ranked.Skip(picks.Count).OrderByDescending(Rate).Take(limit - picks.Count));
        return picks;
    }
}
