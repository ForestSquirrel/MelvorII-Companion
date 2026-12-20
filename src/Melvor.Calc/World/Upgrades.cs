using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Calc.World;

/// <summary>An upgrade the player can buy: what it costs in items and currencies.</summary>
public sealed record Upgrade(string Id, string Name, IReadOnlyDictionary<string, double> Items, IReadOnlyDictionary<string, double> Currencies);

/// <summary>The upgrades a snapshot's player can buy now for a skill (EVENT_WORLD_MODEL §4.8 candidates).</summary>
public interface IUpgradeSource
{
    IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity);
}

public static class Upgrades
{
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
        return w with { Bank = bank, Currencies = cur, ShopPurchases = w.ShopPurchases.SetItem(u.Id, w.ShopPurchases.GetValueOrDefault(u.Id) + 1) };
    }

    /// <summary>
    /// Hours of detour to buy <paramref name="u"/>: what the bank lacks priced at its hours to obtain, what the currencies
    /// lack at the money rate; null when something lacking has no price (no way to get it, or no money rate for it).
    /// </summary>
    public static double? DetourHours(WorldSnapshot w, Upgrade u, IReadOnlyDictionary<string, double?> unitHours, CurrencyHours money)
    {
        double hours = 0;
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
