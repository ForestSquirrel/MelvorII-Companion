// SPDX-License-Identifier: MIT
namespace Melvor.Calc;

// One comparison on the best projected legal outfit. The ratio measures
// exposure without healing. The auto-eat check is a separate constraint.
internal sealed record PilotMatchup(string Grade, double? Ratio, double? KillSeconds, double? SurvivalSeconds,
    int? Margin, bool Guard, double HitChance, double EnemyHitChance, string? Weapon);

public sealed partial class CombatEngine
{
    internal PilotMatchup Matchup(LoadoutPick pick)
    {
        var stats = BaseFightStats();
        var screen = DirectHits(stats);
        var p = stats.P;
        // The ranking already includes the player's special attacks and
        // hit spacing. Remove downtime before comparing the two directions.
        double kill = pick.EstimatedKph > 0
            ? Math.Max(p.AttackInterval, 3600000 / pick.EstimatedKph - _respawnMs)
            : double.PositiveInfinity;
        double survival = Incoming(stats).SurvivalMs;
        double ratio = survival / kill;
        string grade = !double.IsFinite(kill) || ratio < .75 ? "behind" : ratio >= 4 ? "ahead" : "close";
        bool guard = screen.AutoMargin is not { } m || m <= 0 || m < .1 * screen.AutoFloor;
        return new(grade, double.IsFinite(ratio) ? ratio : null, double.IsFinite(kill) ? kill / 1000 : null,
            double.IsFinite(survival) ? survival / 1000 : null, screen.AutoMargin, guard, stats.HitPE, stats.HitEP,
            pick.Equipment.GetValueOrDefault(CombatOptimizer.WeaponSlotId));
    }

    private (double SurvivalMs, double HitsPerMs, double DamagePerHit) Incoming(StatState stats)
    {
        var p = stats.P;
        var e = stats.E;
        double factor = (1 + e.PercentDamageDealt) *
            (1 + p.PercentDamageTaken + stats.FromEP + stats.FromAtkEP) * (1 - stats.ResEP);
        double on = 0, off = 0, breaks = 0, landed = 0, delay = 0;
        foreach (var (attack, chance) in EnemyAttackTable)
        {
            if (chance <= 0) continue;
            delay += chance * (attack.Hits.Sum(h => h.Count * h.Interval) - (attack.Hits.LastOrDefault()?.Interval ?? 0));
            foreach (var group in attack.Hits)
            {
                // Approximate conditional damage with normal damage. Keep the
                // full direct-hit screen for bursts and unknown formulas.
                int lo = e.MinHit, hi = e.MaxHit;
                if (group.Damage is [{ OfOther: false } f])
                {
                    if (f.Type is "NormalDamage" or "MaxHit")
                    {
                        lo = (int)((f.Type == "MaxHit" ? e.MaxHit : e.MinHit) * f.Percent);
                        hi = (int)(e.MaxHit * f.Percent);
                    }
                    else if (f.Type is "Fixed" or "FixedRange")
                        (lo, hi) = (f.Min, f.Type == "Fixed" ? f.Min : f.Max);
                }
                double weight = chance * group.Count * (attack.IsAvoidable ? stats.HitEP : 1);
                var mean = CombatModel.StrikeMeans(lo, hi, e.CritChance, e.CritMultiplier, p.DamageNegationChance, factor, p.Armour);
                on += weight * mean.On;
                off += weight * mean.Off;
                breaks += weight * mean.Breaks;
                landed += weight;
            }
        }
        double hits = landed > 0 && !stats.ImmuneP
            ? CombatModel.ExpectedHits(on / landed, off / landed, breaks / landed, p.Armour, p.MaxWard, p.MaxHitpoints)
            : double.PositiveInfinity;
        double survival = landed > 0 ? Math.Max(1, hits / landed) * (e.AttackInterval + delay) : double.PositiveInfinity;
        return (survival, landed / (e.AttackInterval + delay), p.MaxHitpoints / hits);
    }
}

internal sealed class PilotBudget(PilotMatchup matchup, int limit)
{
    internal bool AllowShortLeader => !matchup.Guard;
    internal bool CheckEffects => matchup.Grade is "close" or "behind";
    internal bool CheckProjection => AllowShortLeader && matchup.Grade == "ahead" && Kills == 8;
    internal int Kills => matchup.Guard ? limit : Math.Min(limit,
        matchup.Grade switch { "ahead" => 8, "behind" => 16, _ => limit });

    // Reopen the full shortlist if none of the leading outfits survives.
    internal IReadOnlyList<LoadoutPick> First(IReadOnlyList<LoadoutPick> picks)
    {
        if (matchup.Grade != "ahead" || matchup.Guard || picks.Count == 0) return picks;
        double best = picks[0].EstimatedKph;
        var stances = new HashSet<string>();
        var weapons = new HashSet<string?>();
        var boosted = picks.FirstOrDefault(p => p.Imbuement is not null);
        return picks.Where((p, i) =>
        {
            bool first = stances.Add(p.Stance);
            bool newWeapon = weapons.Add(p.Equipment.GetValueOrDefault(CombatOptimizer.WeaponSlotId));
            // Repeated stances of one weapon can otherwise crowd out its competitors.
            return i < 6 || p.EstimatedKph >= .97 * best || newWeapon && i < 10 && p.EstimatedKph >= .90 * best ||
                p.EstimatedKph >= .65 * best && (first || p.Imbuement is null && p.Equipment == boosted?.Equipment);
        }).ToArray();
    }
}
