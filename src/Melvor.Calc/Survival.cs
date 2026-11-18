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
