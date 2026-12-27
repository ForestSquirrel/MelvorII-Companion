// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;

namespace Melvor.Host;

/// <summary>
/// Ways to get an item that take (about) no time of their own: shop purchases, opening an openable (geodes, chests…)
/// and item upgrades. Read off the reverse index: what one use gives (expected values) and costs.
/// </summary>
internal static class ItemRecipes
{
    /// <summary>The only currency the planner takes as free.</summary>
    public const string Gold = "MelvorBase:GoldPieces";

    /// <summary>
    /// Every recipe that gives <paramref name="itemId"/>; <paramref name="state"/>: the player (levels as the plan has
    /// them) to check requirements and buy limits against, null: all open.
    /// </summary>
    public static IReadOnlyList<PlanRecipe> For(Lookups lk, string itemId, PlayerState? state)
    {
        var list = new List<PlanRecipe>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in lk.Index.SourcesOf(itemId))
        {
            string? kind = e.SourceType switch
            {
                "ShopPurchase" => PlanRecipe.Shop,
                "ItemUpgrade" => PlanRecipe.Upgrade,
                "Item" when e.Path.Contains("Openable", StringComparison.Ordinal) => PlanRecipe.Open,
                _ => null,
            };
            if (kind is null || !seen.Add(e.SourceType + "|" + e.SourceId)) continue;
            if (lk.Locations.UnavailableReason(e.SourceType, e.SourceId) is not null) continue;
            if (Build(lk, kind, e.SourceType, e.SourceId, state) is { } r && r.Gives.GetValueOrDefault(itemId) > 0) list.Add(r);
        }
        return list;
    }

    // Prefer common, low-value bones first. Actual stack sizes are checked at each conversion.
    internal static IReadOnlyList<PlanRecipe> Burials(GameData data, WorldSnapshot world, PlayerState state)
    {
        var mods = world.Modifiers(data, state);
        return data.OfType("Item").Select(item => (Item: item, Points: PrayerRules.BuryReward(item, mods)))
            .Where(x => x.Points > 0).OrderBy(x => x.Points)
            .Select(x => new PlanRecipe($"bury:{x.Item.Id}", PlanRecipe.Bury, $"Bury {x.Item.DisplayName ?? x.Item.Id}",
                new Dictionary<string, double> { [PrayerRules.Points] = x.Points }, new Dictionary<string, double> { [x.Item.Id] = 1 },
                new Dictionary<string, double>(), true, null, null, new Dictionary<string, double>())).ToList();
    }

    private static PlanRecipe? Build(Lookups lk, string kind, string type, string id, PlayerState? state)
    {
        var gives = new Dictionary<string, double>(StringComparer.Ordinal);
        var chances = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var o in lk.Index.Outgoing(id).Where(o => o.SourceType == type && o.TargetType == "Item" && o.Role.IsSource()))
        {
            double per = AcquisitionTree.PerAction(o);
            if (!(per > 0)) continue;
            gives[o.TargetId] = gives.GetValueOrDefault(o.TargetId) + per;
            // Chance that one use gives any (several entries for one item: the likeliest).
            chances[o.TargetId] = Math.Max(chances.GetValueOrDefault(o.TargetId), o.Chance ?? 1);
        }
        if (gives.Count == 0) return null;
        var costs = new Dictionary<string, double>(StringComparer.Ordinal);
        var currencies = new Dictionary<string, double>(StringComparer.Ordinal);
        // An openable spends itself.
        if (kind == PlanRecipe.Open) costs[id] = 1;
        foreach (var c in lk.Index.InputsOf(type, id).Where(c => c.Cost == CostKind.PerAction))
        {
            double q = c.Quantity ?? c.MinQuantity ?? 1;
            if (c.TargetType == "Item") costs[c.TargetId] = costs.GetValueOrDefault(c.TargetId) + q;
            else if (c.TargetType == "Currency") currencies[c.TargetId] = currencies.GetValueOrDefault(c.TargetId) + q;
        }
        var obj = lk.Data.Get(type, id);
        string name = kind switch
        {
            PlanRecipe.Shop => $"Shop: {obj?.DisplayName ?? lk.NameOf(type, id)}",
            PlanRecipe.Open => $"Open {lk.NameOf("Item", id)}",
            _ => $"Upgrade to {lk.NameOf("Item", lk.Index.MainOutputOf(type, id) ?? id)}",
        };
        string? why = null;
        double? maxUses = null;
        if (currencies.Keys.FirstOrDefault(k => k != Gold) is { } other)
            why = $"costs {lk.NameOf("Currency", other)} (only GP is planned)";
        else if (state is not null && kind != PlanRecipe.Open && obj is not null && !QuestPlanner.ObjectDoable(obj, state))
            why = lk.Skills.DescribeRequirements(obj) is { Length: > 0 } req ? $"needs {req}" : "requirements not met";
        if (kind == PlanRecipe.Shop && obj is not null && obj.Json.TryGetProperty("DefaultBuyLimit", out var lim)
            && lim.ValueKind == JsonValueKind.Number && lim.GetDouble() > 0)
        {
            maxUses = Math.Max(0, lim.GetDouble() - (state?.ShopPurchases.GetValueOrDefault(id) ?? 0));
            if (maxUses <= 0 && why is null) why = "buy limit reached";
        }
        return new PlanRecipe($"{kind}:{id}", kind, name, gives, costs, currencies, why is null, why, maxUses, chances);
    }

    /// <summary>The icon of a recipe key ("shop:id", "open:item", "upgrade:id").</summary>
    public static string? Icon(Lookups lk, string key)
    {
        int colon = key.IndexOf(':');
        if (colon <= 0) return null;
        string kind = key[..colon], id = key[(colon + 1)..];
        return kind switch
        {
            PlanRecipe.Shop => lk.Data.Get("ShopPurchase", id)?.Icon,
            PlanRecipe.Open => lk.Data.Get("Item", id)?.Icon,
            PlanRecipe.Upgrade => lk.Data.Get("Item", lk.Index.MainOutputOf("ItemUpgrade", id) ?? id)?.Icon,
            _ => null,
        };
    }
}
