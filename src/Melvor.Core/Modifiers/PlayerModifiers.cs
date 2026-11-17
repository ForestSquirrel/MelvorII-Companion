using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Core.Modifiers;

/// <summary>
/// Builds the player's ModifierSet from the save. Read so far: worn equipment (+ set bonuses),
/// every skill's toolbelt, shop purchases (× quantity bought). The other game sources are named in
/// <see cref="ModifierSet.NotYetRead"/> so calculators can show what isn't counted.
/// </summary>
public static class PlayerModifiers
{
    /// <summary>Modifier sources in the game (ModifierSystem callers) not read from the save yet.</summary>
    public static readonly string[] Pending =
    [
        "Mastery Guild ranks/bonuses", "Pets", "Astrology constellations", "Agility obstacles",
        "Firemaking bonfire", "Fishing bait", "Hunting/Ranching/Farming state", "Prayers", "Rare events",
    ];

    public static ModifierSet Build(GameData data, SaveFile? save)
    {
        var set = new ModifierSet();
        set.NotYetRead.AddRange(Pending);
        if (save is null) return set;

        // Equipment: each worn item's bonuses, and set bonuses whose item count is reached.
        var worn = save.ReadEquipment()?.Slots.Where(s => s.ItemId is not null && !s.IsOccupied).Select(s => s.ItemId!).ToHashSet()
            ?? [];
        foreach (var id in worn)
            if (data.Get("Item", id) is { } item && Capability(item, "MelvorBase:Equipment") is { } eq && eq.TryGetProperty("Bonuses", out var b))
                set.Add(new ModifierSource("Equipment", item.DisplayName ?? id), b);
        foreach (var setBonus in data.OfType("EquipmentSetBonus"))
        {
            if (!setBonus.Json.TryGetProperty("Items", out var items) || !setBonus.Json.TryGetProperty("Bonuses", out var tiers)) continue;
            int count = items.EnumerateArray().Count(i => i.GetString() is { } s && worn.Contains(s));
            foreach (var tier in tiers.EnumerateArray())
                if (tier.TryGetProperty("ItemCount", out var ic) && count >= ic.GetInt32() && tier.TryGetProperty("Modifiers", out var mods))
                    set.Add(new ModifierSource("Equipment set", $"{setBonus.DisplayName} ({ic.GetInt32()} pieces)"), mods);
        }

        // Toolbelts (tools, potions, catalysts) in every skill.
        foreach (var (entity, slots) in save.ReadToolbelts())
            foreach (var (_, (itemId, _)) in slots)
                if (data.Get("Item", itemId) is { } item && Capability(item, "MelvorBase:Toolbelt") is { } tb && tb.TryGetProperty("Bonuses", out var b))
                    set.Add(new ModifierSource($"{Skills.Name(entity)} toolbelt", item.DisplayName ?? itemId), b);

        // Shop purchases: bonuses × quantity bought (ShopComponent.AddOrUpdateBonusesFromPurchase).
        foreach (var (purchaseId, quantity) in save.ReadShopPurchases())
            if (quantity > 0 && data.Get("ShopPurchase", purchaseId) is { } p
                && p.Json.TryGetProperty("Provides", out var prov) && prov.TryGetProperty("Bonuses", out var b) && b.ValueKind == JsonValueKind.Object)
                set.Add(new ModifierSource("Shop", quantity > 1 ? $"{p.DisplayName} ×{quantity}" : p.DisplayName ?? purchaseId), b, quantity);

        return set;
    }

    private static JsonElement? Capability(GameObject item, string name) =>
        item.Json.TryGetProperty("Capabilities", out var caps) && caps.TryGetProperty(name, out var c) ? c : null;
}
