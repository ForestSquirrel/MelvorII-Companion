// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Calc.World;

/// <summary>
/// Wearable skill bonuses and outfit thresholds. Skilling outfits in the current data are toolbelt items:
/// try completing the set in one move even if no individual piece would justify the detour.
/// </summary>
public sealed class GearUpgrades(GameData data, ToolbeltUpgrades tools, bool forLevels = false, bool wornCounted = false) : IUpgradeSource
{
    private sealed record Piece(GameObject Item, JsonElement Equipment, GameObject Slot, string[] Occupies);
    private sealed record Outfit(GameObject Set, HashSet<string> Items, int Need);
    private readonly Dictionary<string, (List<Piece> Worn, List<Outfit> Outfits)> _bySkill = new(StringComparer.Ordinal);

    public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
    {
        if (!_bySkill.TryGetValue(skillEntity, out var gear)) _bySkill[skillEntity] = gear = For(skillEntity);
        if (gear.Worn.Count == 0 && gear.Outfits.Count == 0) return [];
        var result = new List<Upgrade>();
        var state = world.State(data);
        foreach (var piece in gear.Worn)
        {
            if (state.WornItems.Contains(piece.Item.Id) || !Met(state, piece.Equipment, "Requirements")
                || !Met(state, piece.Slot.Json, "UnlockRequirements")) continue;
            result.Add(new Upgrade($"gear:{piece.Slot.Id}:{piece.Item.Id}", piece.Item.DisplayName ?? piece.Item.Id,
                new Dictionary<string, double> { [piece.Item.Id] = 1 }, Upgrades.NoCost) { Apply = w => Equip(w, piece) });
        }
        if (gear.Outfits.Count == 0) return result;
        var open = tools.Available(world, skillEntity);
        var belt = world.Toolbelts.GetValueOrDefault(skillEntity);
        foreach (var outfit in gear.Outfits)
        {
            int need = outfit.Need - (belt?.Values.Count(t => outfit.Items.Contains(t.Item)) ?? 0);
            if (need <= 1) continue; // a single missing piece is already offered by ToolbeltUpgrades
            var candidates = open.Where(u => outfit.Items.Contains(u.Items.Keys.Single())).ToArray();
            foreach (var pieces in Combinations(candidates, 0, need))
            {
                var items = pieces.ToDictionary(p => p.Items.Keys.Single(), _ => 1.0, StringComparer.Ordinal);
                string name = $"{outfit.Set.DisplayName ?? outfit.Set.Id} ({outfit.Need} pieces) — "
                    + string.Join(", ", items.Keys.Select(id => data.Get("Item", id)?.DisplayName ?? id));
                result.Add(new Upgrade($"gear:{outfit.Set.Id}:{string.Join("+", items.Keys)}", name, items, Upgrades.NoCost)
                {
                    // The bundle has paid for all pieces. Each equipment change returns its replaced item once.
                    Apply = w => pieces.Aggregate(w, (s, u) => u.Apply!(s)),
                });
            }
        }
        return result;
    }

    private static bool Met(PlayerState state, JsonElement o, string key) =>
        !o.TryGetProperty(key, out var req) || state.AllMet(req) == true;

    // A pure currency bonus cannot speed up Slayer XP. Still consider mixed pieces,
    // attacks, combat stats and set members, and leave the full pool for coin goals.
    private bool OnlySlayerCoins(string item, JsonElement equipment, JsonElement bonus)
    {
        static bool Any(JsonElement o, string key) =>
            o.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0;
        return !Any(bonus, "Global") && !Any(bonus, "CombatEffect") && Any(bonus, "Component")
            && bonus.GetProperty("Component").EnumerateArray().All(c => c.TryGetProperty("Stat", out var stat)
                && ActionCtx.Str(stat, "StatsType") == "MelvorBase:SlayerTasks" && ActionCtx.Str(stat, "Name") == "PercentRewardCurrency")
            && !Any(equipment, "Attacks") && equipment.TryGetProperty("Stats", out var stats) && stats.ValueKind == JsonValueKind.Object
            && !Any(stats, "Stats") && !Any(stats, "PowerRatings") && !Any(stats, "ProtectionRatings")
            && !CombatMeta.Of(data).AllSetItems.Contains(item);
    }

    private (List<Piece>, List<Outfit>) For(string entity)
    {
        var worn = new List<Piece>();
        var outfits = new List<Outfit>();
        foreach (var item in data.OfType("Item"))
        {
            if (!item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object
                || !caps.TryGetProperty("MelvorBase:Equipment", out var eq) || eq.ValueKind != JsonValueKind.Object
                || !eq.TryGetProperty("Bonuses", out var bonus) || !Upgrades.Affects(bonus, entity)
                || eq.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == JsonValueKind.True
                || ActionCtx.Str(eq, "Type") is not { } type) continue;
            if (forLevels && entity == TrainingObjective.Slayer && OnlySlayerCoins(item.Id, eq, bonus)) continue;
            string[] occupies = eq.TryGetProperty("OccupiesSlots", out var more) && more.ValueKind == JsonValueKind.Array
                ? [.. more.EnumerateArray().Select(i => i.GetString()).OfType<string>()] : [];
            foreach (var slot in data.OfType("EquipmentSlot"))
                if ((ActionCtx.Str(slot.Json, "FitsType") ?? slot.Id) == type && !occupies.Contains(slot.Id))
                    worn.Add(new Piece(item, eq, slot, occupies));
        }
        foreach (var set in data.OfType("EquipmentSetBonus"))
        {
            if (!set.Json.TryGetProperty("Items", out var items) || !set.Json.TryGetProperty("Bonuses", out var tiers)) continue;
            foreach (var tier in tiers.EnumerateArray())
                if (tier.TryGetProperty("Modifiers", out var m) && Upgrades.Affects(m, entity))
                    outfits.Add(new Outfit(set, items.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToHashSet(StringComparer.Ordinal),
                        (int)ActionCtx.Num(tier, "ItemCount")));
        }
        return (worn, outfits);
    }

    private static IEnumerable<Upgrade[]> Combinations(Upgrade[] pieces, int at, int need)
    {
        if (need == 0) { yield return []; yield break; }
        for (int i = at; i <= pieces.Length - need; i++)
            foreach (var rest in Combinations(pieces, i + 1, need - 1))
                yield return [pieces[i], .. rest];
    }

    private WorldSnapshot Equip(WorldSnapshot w, Piece piece)
    {
        var displaced = piece.Occupies.Append(piece.Slot.Id).Select(slot => w.Worn.GetValueOrDefault(slot).Item)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        var worn = w.Worn;
        var bank = w.Bank;
        foreach (var (slot, old) in w.Worn)
        {
            if (old.Item is not { } id || !displaced.Contains(id)) continue;
            if (!old.IsOccupied && !(wornCounted && WorldSims.WornConsumable(data, id)))
            {
                var f = bank.GetValueOrDefault(id);
                bank = bank.SetItem(id, f with { Value = f.Value + Math.Max(1, old.Quantity) });
            }
            worn = worn.SetItem(slot, default);
        }
        worn = worn.SetItem(piece.Slot.Id, new WornSlot(piece.Item.Id, 1, false));
        foreach (string slot in piece.Occupies) worn = worn.SetItem(slot, new WornSlot(piece.Item.Id, 0, true));
        return w with { Worn = worn, Bank = bank };
    }
}
