// SPDX-License-Identifier: MIT
using System.Diagnostics;

namespace Melvor.Calc;

public enum SurvivalMode { Off, Auto, Manual }

/// <summary>Direct hits at base fight stats, with ward gone and armour broken.
/// Includes individual stun exposures. These margins do not predict the probability of death.</summary>
public sealed record DirectHitScreen(int MaxHp, int? EatAt, int? AutoFloor, int? PeakHit, string? Attack,
    bool MultipleHits, int? BaseHit, string? Exposure)
{
    public int? AutoMargin => AutoFloor - PeakHit;
    public int? ManualMargin => MaxHp - PeakHit;
}

public sealed record SurvivalReview(string Mode, double WallMs, int? SelectedRank, IReadOnlyList<DirectHitScreen> Screens);

public static partial class CombatOptimizer
{
    // Keep the original ranking for comparison. No result is preferable to silently
    // using rank 1 when no candidate clears the requested direct-hit screen.
    private static SurvivalReview ReviewSurvival(OptimizerInput input, LoadoutPick[] picks,
        ParallelOptions options, SurvivalMode mode)
    {
        var clock = Stopwatch.StartNew();
        var screens = new DirectHitScreen[picks.Length];
        Parallel.For(0, picks.Length, options, i =>
            screens[i] = new CombatEngine(PickSetup(input, picks[i]), 1).DirectHits());
        int index = Array.FindIndex(screens, s => mode switch
        {
            SurvivalMode.Auto => s.AutoMargin > 0,
            SurvivalMode.Manual => s.ManualMargin > 0,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        });
        return new(mode.ToString(), clock.Elapsed.TotalMilliseconds, index < 0 ? null : index + 1, screens);
    }
}

public sealed partial class CombatEngine
{
    // Under unlimited food, a meal may still leave HP below the threshold.
    // Include the worst refill as well as the first HP value above the trigger.
    internal static int AutoFloor(int maxHp, int eatAt, int heal, double limit)
    {
        int floor = Math.Min(maxHp, eatAt + 1);
        for (int hp = 1; hp <= eatAt; hp++)
        {
            int n = (int)Math.Max(1, Math.Floor((limit * maxHp - hp) / heal));
            floor = Math.Min(floor, hp + n * heal);
        }
        return floor;
    }

    internal DirectHitScreen DirectHits() => DirectHits(BaseFightStats());

    private DirectHitScreen DirectHits(StatState stats)
    {
        var player = stats.P;
        int? trigger = null, floor = null;
        if (_food is { } food && _foodLeft > 0 && food.Threshold > 0)
        {
            int at = (int)Math.Round(food.Threshold * player.MaxHitpoints);
            trigger = at;
            if (at > 0) floor = AutoFloor(player.MaxHitpoints, at, food.Heal, food.Limit);
        }

        bool multi = EnemyAttackTable.Any(t => t.Chance > 0 && t.Attack.TotalHits > 1);
        var (peak, cause) = PeakDirectDamage(stats);
        var baseHit = peak;
        string? exposure = null;
        // A stun applied by one attack may still be active when another lands.
        // Price each possible stun independently. Overlap and uptime are unknown.
        var stuns = EnemyAttackTable.Where(t => t.Chance > 0)
            .SelectMany(t => t.Attack.PreHit.Concat(t.Attack.OnHit))
            .Where(a => a.ToTarget && a.Chance > 0).Select(a => a.Effect.Def)
            .Concat(_e.Triggers.Where(a => a.ToTarget && a.Chance > 0).Select(a => a.Effect.Def))
            .Where(d => d.Kind == EffectKind.Stun && d.Modifiers is not null).DistinctBy(d => d.Id);
        foreach (var stun in stuns)
        {
            if (peak is null || CombatModel.EffectStat(player, stats.Mods, "AvoidanceChance", stun.Id) >= 1) continue;
            var exposed = BaseFightStats([new Effect(stun, _p, _e) { ModMult = 1 }]);
            var (hit, attack) = PeakDirectDamage(exposed);
            if (hit is null || hit > peak) (peak, cause, exposure) = (hit, attack, stun.Id);
        }
        return new(player.MaxHitpoints, trigger, floor, peak, cause, multi, baseHit, exposure);
    }

    private (int? Hit, string? Attack) PeakDirectDamage(StatState stats)
    {
        var player = stats.P;
        var enemy = stats.E;
        int peak = 0;
        string? cause = null;
        foreach (var (attack, chance) in EnemyAttackTable)
        {
            if (chance <= 0) continue;
            if (stats.ImmuneP || player.DamageNegationChance >= 1 || attack.IsAvoidable && stats.HitEP <= 0) continue;
            foreach (var group in attack.Hits)
            {
                // Auto-eat can fire after each hit. Sum components within a hit only.
                int raw = 0;
                foreach (var f in group.Damage)
                {
                    var who = f.OfOther ? player : enemy;
                    switch (f.Type)
                    {
                        case "NormalDamage":
                        case "MaxHit": raw += (int)(who.MaxHit * f.Percent); break;
                        case "CurrentHitpoints":
                        case "MaxHitpoints": raw += (int)(who.MaxHitpoints * f.Percent); break;
                        case "Fixed": raw += f.Min; break;
                        case "FixedRange": raw += f.Max; break;
                        default: return (null, null); // e.g. depends on damage from a previous hit
                    }
                }
                if (enemy.CritChance > 0) raw = Math.Max(raw, (int)(raw * enemy.CritMultiplier));
                if (raw <= 0) continue;
                // Preserve ModifyAttackDamage's operation order and integer truncation.
                double amount = raw * (1 + enemy.PercentDamageDealt);
                amount *= 1 + (player.PercentDamageTaken + (stats.FromEP + stats.FromAtkEP));
                amount *= 1 - stats.ResEP;
                int damage = (int)Math.Max(amount, 1);
                if (damage > peak) (peak, cause) = (damage, attack.Id);
            }
        }
        return (peak, cause);
    }
}
