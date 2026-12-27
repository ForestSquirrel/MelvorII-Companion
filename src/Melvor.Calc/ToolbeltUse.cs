// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// A stackable toolbelt item spent by a trigger (ToolbeltCapability.ConsumesOn → ActiveToolbeltSlot:
/// on each activation, unless the toolbelt preservation chance saves it, quantity − 1; at 0 the item is
/// unequipped and its bonuses end). Trigger is the trigger type without namespace (GainExperience,
/// CookRecipe, ThievingActionPerformed…; ActionGainCurrency=&lt;currency&gt; when filtered on one); Success: only on successful (true) / failed (false) actions.
/// </summary>
public sealed record ToolUse(string SlotId, string ItemId, string Trigger, double Chance, double Preservation, long Quantity, bool? Success)
{
    /// <summary>Probability one trigger event spends one item.</summary>
    public double PerEvent => Chance * (1 - Preservation);

    /// <summary>Events key for the trigger (with ":success"/":fail" when restricted).</summary>
    public string EventKey => Success switch { true => Trigger + ":success", false => Trigger + ":fail", _ => Trigger };
}

public static class ToolbeltUse
{
    /// <summary>
    /// The skill's equipped consumable tools and how they're spent, for one action. Triggers on other
    /// skills, with conditions we can't evaluate, or whose filters exclude the action are left out.
    /// </summary>
    /// <param name="slots">The skill's toolbelt: slot id → (item, quantity).</param>
    /// <param name="action">The recipe/animal/constellation done (its Category, Subcategory, RecipeType and Steps are matched).</param>
    public static IReadOnlyList<ToolUse> For(GameData data, ModifierSet mods, string skillEntity,
        IReadOnlyDictionary<string, (string Item, int Quantity)>? slots, GameObject? action)
    {
        var list = new List<ToolUse>();
        if (slots is null) return list;
        foreach (var (slotId, (itemId, qty)) in slots)
        {
            if (data.Get("Item", itemId) is not { } item || Toolbelt(item) is not { } tb) continue;
            if (!(tb.TryGetProperty("CanEquipQuantity", out var cq) && cq.ValueKind == JsonValueKind.True)) continue;
            if (!tb.TryGetProperty("ConsumesOn", out var triggers) || triggers.ValueKind != JsonValueKind.Array) continue;
            double pres = Preservation(data, mods, skillEntity, slotId, itemId);
            foreach (var t in triggers.EnumerateArray())
            {
                var d = t.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
                if (d.ValueKind != JsonValueKind.Object) continue;
                string? entity = d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object ? ActionCtx.Str(c, "Entity") : null;
                if (entity != skillEntity) continue;
                if (d.TryGetProperty("Conditions", out var cond) && cond.ValueKind == JsonValueKind.Array && cond.GetArrayLength() > 0) continue;
                if (!Matches(d, action)) continue;
                bool? success = Bool(d, "SuccessfulActionOnly") == true || Bool(d, "MustBeSuccessful") == true ? true
                    : Bool(d, "FailedActionOnly") == true ? false : null;
                double chance = d.TryGetProperty("Chance", out var ch) && ch.ValueKind == JsonValueKind.Number ? ch.GetDouble() : 1;
                string type = (ActionCtx.Str(t, "Type") ?? "").Replace("MelvorBase:", "");
                // ActionGainCurrency filtered on a currency: events are counted per currency ("ActionGainCurrency=<id>").
                if (ActionCtx.Str(d, "Currency") is { } currency) type += "=" + currency;
                list.Add(new ToolUse(slotId, itemId, type, Math.Clamp(chance, 0, 1), pres, Math.Max(0, qty), success));
            }
        }
        return list;
    }

    private static bool? Bool(JsonElement d, string key) =>
        d.TryGetProperty(key, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    /// <summary>The trigger's object filters against the action (unset fields match anything).</summary>
    private static bool Matches(JsonElement d, GameObject? action)
    {
        foreach (var key in new[] { "Category", "Subcategory", "RecipeType", "Location" })
            if (ActionCtx.Str(d, key) is { } want && (action is null || ActionCtx.Str(action.Json, key) != want)) return false;
        foreach (var key in new[] { "Recipe", "Animal", "Constellation", "Course", "Path", "Obstacle" })
            if (ActionCtx.Str(d, key) is { } want && (action is null || action.Id != want)) return false;
        if (d.TryGetProperty("MinRecipeSteps", out var ms) && ms.ValueKind == JsonValueKind.Number
            && (action is null || ActionCtx.Num(action.Json, "Steps") < ms.GetDouble())) return false;
        return true;
    }

    /// <summary>Toolbelt PreservationChance (ToolbeltStats, context: component, slot type, slot category, item).</summary>
    public static double Preservation(GameData data, ModifierSet mods, string skillEntity, string slotId, string itemId)
    {
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(skillEntity, "Toolbelt"), $"Item={itemId}" };
        if (data.Get("ToolbeltSlot", slotId) is { } slot && ActionCtx.Str(slot.Json, "FitsType") is { } type)
        {
            ctx.Add($"SlotType={type}");
            if (data.Get("ToolbeltSlotType", type) is { } st && ActionCtx.Str(st.Json, "Category") is { } cat) ctx.Add($"SlotCategory={cat}");
        }
        return Math.Clamp(mods.Query("MelvorBase:Toolbelt", "PreservationChance", ctx).Total, 0, 1);
    }

    private static JsonElement? Toolbelt(GameObject item) =>
        item.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Toolbelt", out var t) ? t : null;

    /// <summary>Items spent per hour by these tools, given trigger events per hour (keys: Trigger or Trigger:success/:fail).</summary>
    public static IEnumerable<(ToolUse Tool, double PerHour)> Rates(IEnumerable<ToolUse> tools, IReadOnlyDictionary<string, double> eventsPerHour) =>
        tools.Select(t => (t, (eventsPerHour.TryGetValue(t.EventKey, out var e) ? e : t.Success is null ? 0 : eventsPerHour.GetValueOrDefault(t.Trigger)) * t.PerEvent))
            .Where(x => x.Item2 > 0);
}
