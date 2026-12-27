// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// Food bonuses for a non-combat skill (FoodComponent.LoadBonuses): the selected food's
/// Food.Bonuses.Modifiers count while its Bonuses.Component is this skill's Food component and the
/// bank still holds some. E.g. sushi → Thieving stealth, soups → Agility damage taken.
/// </summary>
public static class SkillFood
{
    public static JsonElement? Bonuses(GameObject item) =>
        item.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Food", out var f) && f.ValueKind == JsonValueKind.Object
        && f.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object ? b : null;

    /// <summary>Does this food's bonus apply in <paramref name="skillEntity"/>'s food slot?</summary>
    public static bool AffectsSkill(GameObject item, string skillEntity) =>
        Bonuses(item) is { } b && b.TryGetProperty("Component", out var comp) && comp.ValueKind == JsonValueKind.Object
        && ActionCtx.Str(comp, "Entity") == skillEntity && ActionCtx.Str(comp, "Component") == "Food";

    /// <summary>Foods whose bonuses apply to the skill, in data order.</summary>
    public static IReadOnlyList<GameObject> ForSkill(GameData data, string skillEntity) =>
        data.OfType("Item").Where(i => AffectsSkill(i, skillEntity)).ToList();

    /// <summary>Copy of <paramref name="mods"/> plus the food's bonuses when they apply to the skill.</summary>
    public static ModifierSet With(ModifierSet mods, GameObject? food, string skillEntity)
    {
        if (food is null || !AffectsSkill(food, skillEntity) || Bonuses(food) is not { } b || !b.TryGetProperty("Modifiers", out var m)) return mods;
        var copy = new ModifierSet();
        copy.AddEntries(mods);
        copy.Add(new ModifierSource("Food", food.DisplayName ?? food.Id), m);
        return copy;
    }
}
