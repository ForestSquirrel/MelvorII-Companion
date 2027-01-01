// SPDX-License-Identifier: MIT
namespace Melvor.Calc;

public sealed partial class CombatEngine
{
    // Compare single-slot changes on the same weapon. Reuse the direct-hit
    // snapshot and normal attack model. Only pilots measure actual KPH.
    internal (int Margin, double Kph) SwapValue()
    {
        var stats = BaseFightStats();
        int margin = DirectHits(stats).AutoMargin ?? int.MinValue;
        if (margin == int.MinValue || stats.ImmuneE || stats.HitPE <= 0 ||
            stats.P.DarknessPenalty >= CombatModel.MaxDarkness) return (margin, 0);
        return (margin, 3600000 / (_respawnMs + DirectTime(stats, out _, out _)));
    }

    private static double DirectTime(StatState stats, out double hits, out double mean)
    {
        var p = stats.P;
        var e = stats.E;
        double factor = (1 + p.PercentDamageDealt) *
            (1 + e.PercentDamageTaken + stats.FromPE + stats.FromAtkPE) * (1 - stats.ResPE);
        hits = CombatModel.LandedHitsToKill(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier,
            e.DamageNegationChance, factor, e.Armour, e.MaxWard, e.MaxHitpoints, out mean);
        return Math.Max(1, hits / stats.HitPE + .5) * p.AttackInterval;
    }
}
