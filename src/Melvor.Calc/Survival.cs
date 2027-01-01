// SPDX-License-Identifier: MIT
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>How dangerous a skill's single worst hit is compared with the player's auto-eat.</summary>
public enum HitRisk { None, Safe, Careful, Deadly }

/// <summary>
/// Health and auto-eat in one skill (Thieving, Agility, later Combat). Every skill shares the global
/// hitpoints (TrackableCharacterHealth over PlayerComponent.GlobalHealth) but has its own food.
/// Max HP = Hitpoints level × 10 (CharacterStats.BaseMaxHitpoints; 0.11.6 data has no max HP modifiers).
/// Auto-eat (FoodComponent.AutoEat) fires when HP ≤ round(threshold × max HP) and eats up to the limit,
/// threshold = clamp(0.25 + FlatAutoEatThreshold). So between hits HP can be as low as that + 1:
/// <see cref="AutoEatHp"/>. A hit of AutoEatHp or more can kill.
/// </summary>
public sealed record SurvivalInfo(int MaxHp, double Threshold, int AutoEatHp, string? FoodId)
{
    public bool HasFood => FoodId is not null;

    public static SurvivalInfo For(ModifierSet mods, string skillEntity, int hitpointsLevel, string? foodId)
    {
        int maxHp = Math.Max(1, hitpointsLevel * 10);
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(skillEntity, "Food") };
        double threshold = Math.Clamp(0.25 + mods.Query("MelvorBase:CombatFood", "FlatAutoEatThreshold", ctx, "GlobalFlatAutoEatThreshold").Total, 0, 1);
        return new SurvivalInfo(maxHp, threshold, (int)Math.Round(threshold * maxHp, MidpointRounding.ToEven) + 1, foodId);
    }

    /// <summary>
    /// Auto-eat with this food (CombatFoodStats / FoodComponent.AutoEat): HP healed per food eaten
    /// (max(1, ⌊max(1, ⌊base × (1 + %) + flat⌋) × efficiency⌋)), the HP fraction it eats up to, and the
    /// chance a meal costs no food.
    /// </summary>
    public static (int HealPerFood, double Limit, double Preservation) FoodStats(ModifierSet mods, string skillEntity, GameObject food)
    {
        return FoodStats(mods, skillEntity, food, out _);
    }

    internal static (int HealPerFood, double Limit, double Preservation) FoodStats(
        ModifierSet mods, string skillEntity, GameObject food, out int manualHeal)
    {
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(skillEntity, "Food"), $"Item={food.Id}" };
        double Q(string stat, params string[] groups) => mods.Query("MelvorBase:CombatFood", stat, ctx, groups).Total;
        double baseHeal = food.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Food", out var f)
            ? ActionCtx.Num(f, "BaseHealing") : 0;
        int healing = Math.Max((int)(baseHeal * (1 + Q("PercentHealing")) + Q("FlatHealing")), 1);
        manualHeal = healing;
        double efficiency = Math.Max(1 + Q("FlatAutoEatEfficiency", "GlobalFlatAutoEatEfficiency"), 0.01);
        int perFood = Math.Max((int)(healing * efficiency), 1);
        double limit = Math.Clamp(1 + Q("FlatAutoEatLimit", "GlobalFlatAutoEatLimit"), 0, 1);
        return (perFood, limit, Math.Clamp(Q("FoodPreservationChance"), 0, 1));
    }

    /// <summary>
    /// Long-run food spent per point of rolled damage in a skill. Thieving
    /// and Agility both roll 1..maxHit. A lethal hit ends the run without
    /// auto-eating. Start the next run at full HP, as the game does.
    /// </summary>
    public double FoodPerDamage(int maxHit, int healing, double limit, double preservation)
    {
        int eatAt = AutoEatHp - 1;
        if (maxHit < 1 || eatAt <= 0 || preservation >= 1) return 0;
        int missing = MaxHp - eatAt;
        // No death and every food heals its full amount, even on a hit
        // landing exactly on the threshold. Only preservation matters.
        if (maxHit <= eatAt && healing <= missing) return (1 - preservation) / healing;

        // Between meals the amount of missing HP only increases. Sweep it
        // in ascending order, spreading each hit's probability uniformly
        // over the next maxHit deficits with a running sum. Feed the HP
        // left after each meal into the next cycle until the mix is stable.
        var start = new double[MaxHp];
        var next = new double[MaxHp];
        var changes = new double[MaxHp + 1];
        start[0] = 1;
        double perHit = 0;
        for (int cycle = 0; cycle < 64; cycle++)
        {
            double incoming = 0, hits = 0, food = 0;
            Array.Clear(next);
            Array.Clear(changes);
            for (int lost = 0; lost < MaxHp; lost++)
            {
                incoming += changes[lost];
                double hit = start[lost];
                if (lost < missing) hit += incoming;
                else if (incoming > 0)
                {
                    int count = Math.Max(1, (int)Math.Floor((limit * MaxHp - (MaxHp - lost)) / healing));
                    food += incoming * count;
                    next[Math.Max(0, lost - count * healing)] += incoming;
                }
                if (hit <= 0) continue;
                hits += hit;
                double p = hit / maxHit;
                changes[lost + 1] += p;
                int end = lost + maxHit + 1;
                if (end < MaxHp) changes[end] -= p;
                else next[0] += p * (end - MaxHp); // Death resets HP and spends no food.
            }
            perHit = food / hits;
            double change = 0;
            for (int i = 0; i < MaxHp; i++) change += Math.Abs(next[i] - start[i]);
            if (change < 1e-10) break;
            (start, next) = (next, start);
        }
        return perHit * (1 - preservation) / ((1 + maxHit) / 2.0);
    }

    /// <summary>
    /// Safe: max hit &lt; 90 % of the auto-eat HP. Careful: 90 % ≤ max hit ≤ auto-eat HP − 1.
    /// Deadly: max hit ≥ auto-eat HP, or no food selected in this skill. None: the hit can't happen.
    /// </summary>
    public HitRisk Risk(double maxHit, bool canBeHit = true)
    {
        if (!canBeHit || maxHit <= 0) return HitRisk.None;
        if (!HasFood || maxHit >= AutoEatHp) return HitRisk.Deadly;
        return maxHit >= 0.9 * AutoEatHp ? HitRisk.Careful : HitRisk.Safe;
    }
}
