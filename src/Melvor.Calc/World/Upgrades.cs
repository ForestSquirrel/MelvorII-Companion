// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Calc.World;

/// <summary>An upgrade the player can buy: what it costs in items and currencies.</summary>
public sealed record Upgrade(string Id, string Name, IReadOnlyDictionary<string, double> Items, IReadOnlyDictionary<string, double> Currencies)
{
    internal bool HasItems(WorldSnapshot w) => Items.All(p => w.Bank.GetValueOrDefault(p.Key).Value + 1e-9 >= p.Value);
    internal bool HasCurrencies(WorldSnapshot w) => Currencies.All(p => w.Currencies.GetValueOrDefault(p.Key).Value + 1e-9 >= p.Value);
    internal bool IsShop => WorkHours == 0 && Apply is null && Upgrades.Verb(Id) == "buy";
    internal bool PayInFull => IsShop || WorkHours == 0 && Upgrades.Verb(Id) == "equip";
    internal bool CollectItems => Items.Count > 0 && PayInFull;

    /// <summary>Time studying or doing tasks, in addition to the time to get any missing inputs.</summary>
    public double WorkHours { get; init; }

    // Level plans play the actual activities. WorkHours and Apply are
    // still useful to estimate the benefit before trying the route.
    internal GuildRoute? Guild { get; init; }

    /// <summary>What having it changes; null: one more shop purchase of <see cref="Id"/>.</summary>
    public Func<WorldSnapshot, WorldSnapshot>? Apply { get; init; }
}

/// <summary>The upgrades a snapshot's player can buy now for a skill (EVENT_WORLD_MODEL §4.8 candidates).</summary>
public interface IUpgradeSource
{
    IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity);

    /// <summary>Decision points need only the identities of possible upgrades, without pricing detours.</summary>
    IEnumerable<string> Ids(WorldSnapshot world, string skillEntity) => Available(world, skillEntity).Select(u => u.Id);
}

public static class Upgrades
{
    public static string Verb(string upgradeId) => upgradeId.Split(':', 2)[0] switch
    {
        "gear" or "toolbelt" => "equip",
        "astrology" => "unlock",
        "guild" => "earn",
        _ => "buy",
    };

    public static string Instruction(string id, string label, double hours)
    {
        string verb = Verb(id);
        return hours > 0 && verb == "equip" ? $"get and equip {label}" : $"{verb} {label}";
    }

    internal static IReadOnlyDictionary<string, double> NoCost { get; } = System.Collections.Immutable.ImmutableDictionary<string, double>.Empty;

    internal static bool Affects(JsonElement bonuses, string entity)
    {
        if (bonuses.ValueKind != JsonValueKind.Object) return false;
        if (bonuses.TryGetProperty("Global", out var g) && g.ValueKind == JsonValueKind.Array && g.GetArrayLength() > 0) return true;
        return bonuses.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Array
            && c.EnumerateArray().Any(m => m.TryGetProperty("LocalContext", out var l) && l.ValueKind == JsonValueKind.Object
                && l.TryGetProperty("Component", out var component) && component.ValueKind == JsonValueKind.Object && ActionCtx.Str(component, "Entity") == entity);
    }

    /// <summary>Hours in words for explanations: minutes under an hour.</summary>
    public static string Duration(double hours) =>
        hours < 1 ? $"{Math.Max(1, Math.Round(hours * 60)):0} min" : hours < 48 ? $"{hours:0.#} h" : $"{hours / 24:0.#} d";

    /// <summary>
    /// The snapshot after buying <paramref name="u"/>: one more purchase, its costs taken from the bank and currencies (what
    /// they lacked was got by the detour and spent at once, so they stop at 0).
    /// </summary>
    public static WorldSnapshot Buy(WorldSnapshot w, Upgrade u)
    {
        var bank = w.Bank;
        foreach (var (id, q) in u.Items)
        {
            var f = bank.TryGetValue(id, out var had) ? had : Flow.Zero;
            bank = bank.SetItem(id, f with { Value = Math.Max(0, f.Value - q) });
        }
        var cur = w.Currencies;
        foreach (var (id, q) in u.Currencies)
        {
            var f = cur.TryGetValue(id, out var had) ? had : Flow.Zero;
            cur = cur.SetItem(id, f with { Value = Math.Max(0, f.Value - q) });
        }
        var paid = w with { Bank = bank, Currencies = cur };
        return u.Apply is { } apply ? apply(paid) : paid with { ShopPurchases = w.ShopPurchases.SetItem(u.Id, w.ShopPurchases.GetValueOrDefault(u.Id) + 1) };
    }

    /// <summary>
    /// Hours of detour to buy <paramref name="u"/>: what the bank lacks priced at its hours to obtain, what the currencies
    /// lack at the money rate; null when something lacking has no price (no way to get it, or no money rate for it).
    /// </summary>
    public static double? DetourHours(WorldSnapshot w, Upgrade u, IReadOnlyDictionary<string, double?> unitHours, CurrencyHours money)
    {
        double hours = u.WorkHours;
        if (!double.IsFinite(hours) || hours < 0) return null;
        foreach (var (id, q) in u.Items)
        {
            double lack = q - (w.Bank.TryGetValue(id, out var f) ? f.Value : 0);
            if (lack <= 1e-9) continue;
            if (unitHours.GetValueOrDefault(id) is not { } h || !double.IsFinite(h) || h < 0) return null;
            hours += lack * h;
        }
        foreach (var (id, q) in u.Currencies)
        {
            double lack = q - (w.Currencies.TryGetValue(id, out var f) ? f.Value : 0);
            if (lack <= 1e-9) continue;
            if (!money.HoursPerUnit.TryGetValue(id, out var per) || !(per > 0)) return null;
            hours += lack * per;
        }
        return hours;
    }
}

/// <summary>
/// Shop purchases as upgrades: those of the skill's shop category (its id starts with the skill's name, e.g.
/// WoodcuttingUpgrades) or a subcategory named for it (AgilityMarkWoodcutting), that provide no items or currencies (an
/// upgrade, not a sale), whose requirements the player meets, under their buy limit.
/// </summary>
public sealed class ShopUpgrades(GameData data) : IUpgradeSource
{
    private readonly Dictionary<string, List<(GameObject Purchase, Upgrade Upgrade)>> _bySkill = new(StringComparer.Ordinal);

    public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
    {
        var list = Of(skillEntity);
        if (list.Count == 0) return [];
        var state = world.State(data);
        var open = new List<Upgrade>();
        foreach (var (p, u) in list)
        {
            int limit = (int)ActionCtx.Num(p.Json, "DefaultBuyLimit");
            if (limit > 0 && world.ShopPurchases.GetValueOrDefault(u.Id) >= limit) continue;
            if (p.Json.TryGetProperty("Requirements", out var r) && r.ValueKind == JsonValueKind.Array && r.GetArrayLength() > 0 && state.AllMet(r) != true) continue;
            open.Add(u);
        }
        return open;
    }

    private List<(GameObject, Upgrade)> Of(string skillEntity)
    {
        if (_bySkill.TryGetValue(skillEntity, out var cached)) return cached;
        string name = Local(skillEntity);
        var list = new List<(GameObject, Upgrade)>();
        foreach (var p in data.OfType("ShopPurchase"))
        {
            if (data.IsUnsold(p.Id)) continue;
            var j = p.Json;
            if (j.TryGetProperty("Provides", out var prov) && prov.ValueKind == JsonValueKind.Object
                && (NonEmpty(prov, "Items") || NonEmpty(prov, "Currencies"))) continue;
            string? sub = ActionCtx.Str(j, "Subcategory");
            string? cat = sub is null ? null : data.Get("ShopSubcategory", sub) is { } s ? ActionCtx.Str(s.Json, "Category") : null;
            bool mine = (cat is not null && Local(cat).StartsWith(name, StringComparison.Ordinal))
                || (sub is not null && Local(sub).EndsWith(name, StringComparison.Ordinal) && Local(sub).StartsWith("AgilityMark", StringComparison.Ordinal));
            if (!mine) continue;
            var items = new Dictionary<string, double>(StringComparer.Ordinal);
            var cur = new Dictionary<string, double>(StringComparer.Ordinal);
            if (j.TryGetProperty("Costs", out var c) && c.ValueKind == JsonValueKind.Object)
            {
                if (c.TryGetProperty("Items", out var ci) && ci.ValueKind == JsonValueKind.Array)
                    foreach (var x in ci.EnumerateArray())
                        if (ActionCtx.Str(x, "Item") is { } id) items[id] = items.GetValueOrDefault(id) + ActionCtx.Num(x, "Quantity");
                if (c.TryGetProperty("Currencies", out var cc) && cc.ValueKind == JsonValueKind.Array)
                    foreach (var x in cc.EnumerateArray())
                        if (ActionCtx.Str(x, "Currency") is { } id) cur[id] = cur.GetValueOrDefault(id) + ActionCtx.Num(x, "Quantity");
            }
            list.Add((p, new Upgrade(p.Id, p.DisplayName ?? p.Id, items, cur)));
        }
        return _bySkill[skillEntity] = list;
    }

    private static bool NonEmpty(JsonElement o, string key) =>
        o.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0;

    private static string Local(string id) => id[(id.IndexOf(':', StringComparison.Ordinal) + 1)..];
}

/// <summary>Several sources of upgrades as one.</summary>
public sealed class AnyUpgrades(params IUpgradeSource[] sources) : IUpgradeSource
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<WorldSnapshot, Dictionary<string, IReadOnlyList<Upgrade>>> _offers = new();

    public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
    {
        var cache = _offers.GetOrCreateValue(world);
        if (cache.TryGetValue(skillEntity, out var found)) return found;
        return cache[skillEntity] = [.. sources.SelectMany(s => s.Available(world, skillEntity))];
    }

    public IEnumerable<string> Ids(WorldSnapshot world, string skillEntity) => sources.SelectMany(s => s.Ids(world, skillEntity));
}

/// <summary>
/// Tools for the skill's toolbelt as upgrades: a tool (not a consumable: it cannot be equipped in quantity) that fits one of
/// the skill's slots the player has unlocked, whose requirements the player meets, other than the one in the slot. It costs
/// the tool itself (from the bank, else got by the detour); the tool it replaces goes back to the bank.
/// </summary>
public sealed class ToolbeltUpgrades(GameData data) : IUpgradeSource
{
    private readonly Dictionary<string, List<(string Slot, JsonElement SlotReqs, GameObject Item, JsonElement Reqs)>> _bySkill = new(StringComparer.Ordinal);

    public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
    {
        var tools = Of(skillEntity);
        if (tools.Count == 0) return [];
        var state = world.State(data);
        var belt = world.Toolbelts.GetValueOrDefault(skillEntity);
        var open = new List<Upgrade>();
        foreach (var (slot, slotReqs, item, reqs) in tools)
        {
            if (belt is not null && belt.TryGetValue(slot, out var had) && had.Item == item.Id) continue;
            if (Unmet(state, slotReqs) || Unmet(state, reqs)) continue;
            string entity = skillEntity, slotId = slot, itemId = item.Id;
            open.Add(new Upgrade($"toolbelt:{slot}:{item.Id}", $"{item.DisplayName ?? item.Id} (toolbelt)",
                new Dictionary<string, double>(StringComparer.Ordinal) { [item.Id] = 1 }, new Dictionary<string, double>())
            {
                Apply = w =>
                {
                    var old = w.Toolbelts.GetValueOrDefault(entity) is { } b && b.TryGetValue(slotId, out var t) ? t.Item : null;
                    // Equipped consumables are already in stock, or set aside for a from-scratch goal.
                    if (old is not null && !WorldSims.ToolbeltConsumable(data, old))
                    {
                        var f = w.Bank.TryGetValue(old, out var x) ? x : Flow.Zero;
                        w = w with { Bank = w.Bank.SetItem(old, f with { Value = f.Value + 1 }) };
                    }
                    return w.WithToolbelt(entity, new Dictionary<string, string?> { [slotId] = itemId });
                },
            });
        }
        return open;
    }

    private static bool Unmet(PlayerState state, JsonElement reqs) =>
        reqs.ValueKind == JsonValueKind.Array && reqs.GetArrayLength() > 0 && state.AllMet(reqs) != true;

    private List<(string, JsonElement, GameObject, JsonElement)> Of(string skillEntity)
    {
        if (_bySkill.TryGetValue(skillEntity, out var cached)) return cached;
        var slots = WorldSims.ToolbeltSlots(data, skillEntity)
            .ToDictionary(s => s.Slot.Id, s => (s.Id, Reqs: s.Slot.Json.TryGetProperty("UnlockRequirements", out var r) ? r : default), StringComparer.Ordinal);
        var list = new List<(string, JsonElement, GameObject, JsonElement)>();
        if (slots.Count > 0)
            foreach (var item in data.OfType("Item"))
            {
                if (WorldSims.ToolbeltCap(item) is not { } tb) continue;
                if (tb.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == JsonValueKind.True) continue;
                if (tb.TryGetProperty("ConsumesOn", out var c) && c.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) continue;
                if (ActionCtx.Str(tb, "FitsInSlot") is not { } fits) continue;
                var slot = slots.FirstOrDefault(kv => kv.Key == fits || kv.Value.Id == fits || Local(kv.Key) == Local(fits));
                if (slot.Key is null) continue;
                list.Add((slot.Value.Id, slot.Value.Reqs, item, tb.TryGetProperty("Requirements", out var r) ? r : default));
            }
        return _bySkill[skillEntity] = list;
    }

    private static string Local(string id) => id[(id.IndexOf(':', StringComparison.Ordinal) + 1)..];
}
