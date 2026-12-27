// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// A measured training rate includes damage XP and a bonus on enemy death
/// for its base armour and ward. Keep estimating hits over elapsed time,
/// but only award the bonus once the enemy dies. Slayer pays separately.
/// </summary>
internal readonly record struct CombatXp(double PerHour, double KillsPerHour, double Bonus)
{
    internal static CombatXp For(PlanRow row, string skill, double perHour) =>
        new(perHour, row.ActionsPerHour, row.Training?.Run.XpOnKill?.GetValueOrDefault(skill) ?? 0);

    internal static double Carry(PlanRow? current, PlanRow next, double phase) =>
        current is { Skill: null, EnemyId: { } enemy } && next.Skill is null &&
        enemy == next.EnemyId && current.FightArea == next.FightArea ? phase : 0;

    private double DamageRate => Math.Max(0, PerHour - KillsPerHour * Bonus);

    internal double Earned(double hours, double? kills) =>
        kills is { } n && Bonus > 0 ? DamageRate * hours + n * Bonus : PerHour * hours;

    internal double Until(double gap, double phase)
    {
        if (gap <= 0) return 0;
        if (!(PerHour > 0)) return double.PositiveInfinity;
        if (!(Bonus > 0 && KillsPerHour > 0)) return gap / PerHour;

        // After n deaths the player has earned n full kills' worth of XP,
        // less the damage XP already earned on the starting enemy.
        double damage = DamageRate;
        double perKill = Bonus + damage / KillsPerHour;
        double n = Math.Max(1, Math.Ceiling((gap + phase * damage / KillsPerHour) / perKill - 1e-12));
        double onKill = (n - phase) / KillsPerHour;
        if (!(damage > 0)) return onKill;
        // The last hit XP can reach the target before that enemy dies.
        return Math.Min(onKill, (gap - (n - 1) * Bonus) / damage);
    }
}
