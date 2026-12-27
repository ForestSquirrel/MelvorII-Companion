// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using static Melvor.Calc.ActionCtx;

namespace Melvor.Host;

/// <summary>One enclosure must hold the full target. Keep other occupants and their slots.</summary>
internal sealed class WorldHerd(Lookups lk, CalcView calc, GameObject species, int size)
{
    public static int? Largest(WorldSnapshot w, WorldSkillTaskDto task) =>
        task.HerdSize is null ? null : w.Pastures.Values.Where(l => l.Purchased && l.Enclosure is not null)
            .Select(l => l.Animals.Count(a => a.Animal == task.Animal!.Id)).DefaultIfEmpty().Max();

    private sealed record Choice(HerdOrder Plan, bool Locked, bool Excluded, double MissingGp, double MissingItems,
        double CostGp, double CostItems, int Capacity);

    private IEnumerable<GameObject> Tiers(string? id)
    {
        var seen = new HashSet<string>();
        while (id is not null && seen.Add(id) && lk.Data.Get("RanchingEnclosure", id) is { } tier)
        {
            yield return tier;
            id = Str(tier.Json, "UpgradesTo");
        }
    }

    private static Dictionary<string, double> Costs(GameObject obj, string kind)
    {
        var entries = obj.Json.GetProperty("Costs").GetProperty(kind == "Item" ? "Items" : "Currencies");
        return entries.EnumerateArray().ToDictionary(x => Str(x, kind)!, x => Num(x, "Quantity"));
    }

    internal static EnclosureRepair? Repair(Lookups lk, RanchingLandSave land)
    {
        if (!land.Purchased || land.Enclosure is not { } id || land.Maintenance >= 1 ||
            lk.Data.Get("RanchingEnclosure", id) is not { } tier) return null;
        Dictionary<string, double> Charge(string kind) => Costs(tier, kind)
            .ToDictionary(kv => kv.Key, kv => (double)EnclosureRepair.Quantity((long)kv.Value, land.Maintenance));
        string where = lk.NameOf("RanchingLand", land.Land);
        return new(land.Land, $"Repair {lk.NameOf("RanchingEnclosure", id)} on {where}", Charge("Item"), Charge("Currency"));
    }

    public HerdOrder Plan(WorldSnapshot w, PlanLists lists)
    {
        var player = w.State(lk.Data);
        var config = lk.Data.Get(GameData.EntityConfigType, Ranching.Entity)!;
        var name = lk.NameOf("RanchingAnimal", species.Id);
        var price = Ranching.LaneAnimal(lk.Data, species, calc.Modifiers(w), null);
        var choices = new List<Choice>();
        var missing = new Dictionary<GameObject, List<string>>();
        List<string> Needs(GameObject obj)
        {
            if (missing.TryGetValue(obj, out var cached)) return cached;
            List<string> unmet = [];
            foreach (string key in new[] { "Requirements", "DisplayRequirements" })
            {
                if (!obj.Json.TryGetProperty(key, out var requirements) || requirements.ValueKind != JsonValueKind.Array ||
                    player.AllMet(requirements) == true) continue;
                foreach (var r in requirements.EnumerateArray().Where(r => player.Check(r) != true))
                    unmet.Add(lk.Skills.DescribeRequirement(Str(r, "Type")!, r.GetProperty("Data")));
            }
            return missing[obj] = unmet;
        }

        // BuildEnclosureView and RanchingEnclosureView both list every
        // later tier. UpgradeTo charges only the chosen tier. Building
        // another enclosure on top would remove the existing herd.
        var roots = MasteryView.Ids(config, "Enclosures").Select(id => Tiers(id).FirstOrDefault()).OfType<GameObject>()
            .Where(x => x.Json.GetProperty("Animals").EnumerateArray().Any(a => a.GetString() == species.Id)).ToList();
        foreach (var id in MasteryView.Ids(config, "Land"))
        {
            if (lk.Data.Get("RanchingLand", id) is not { } land) continue;
            var saved = w.Pastures.GetValueOrDefault(id);
            string? existing = saved?.Enclosure;
            int have = saved?.Animals.Count(a => a.Animal == species.Id) ?? 0;
            int other = (saved?.Animals.Count ?? 0) - have;
            int buy = size - have;
            string where = lk.NameOf("RanchingLand", id);
            if (buy <= 0)
                return new([], new Stuck($"{where} already holds {have} × {name}. The Guild flag is still unset. Check after the next herd count change and save."));
            var tiers = existing is not null ? Tiers(existing) : roots.SelectMany(r => Tiers(r.Id));
            foreach (var tier in tiers)
            {
                int limit = (int)Num(tier.Json, "AnimalLimit");
                if (other + size > limit || !tier.Json.GetProperty("Animals").EnumerateArray().Any(a => a.GetString() == species.Id)) continue;
                var steps = new List<HerdPurchase>();
                var locks = new List<string>(Needs(species));
                if (saved?.Purchased != true)
                {
                    locks.AddRange(Needs(land));
                    steps.Add(new(id, $"Buy {where}", Costs(land, "Item"), Costs(land, "Currency")));
                }
                if (tier.Id != existing)
                {
                    locks.AddRange(Needs(tier));
                    string building = lk.NameOf("RanchingEnclosure", tier.Id);
                    string label = existing is null ? $"Build {building} on {where}" : $"Upgrade {where} to {building}";
                    steps.Add(new(id, label, Costs(tier, "Item"), Costs(tier, "Currency"), Enclosure: tier.Id));
                }
                Dictionary<string, double> Batch(IReadOnlyDictionary<string, double> amounts) =>
                    amounts.ToDictionary(x => x.Key, x => x.Value * buy);
                steps.Add(new(id, $"Buy {buy} × {name} on {where}", Batch(price.PriceItems), Batch(price.PriceCurrencies),
                    Animal: species.Id, Count: buy));
                choices.Add(Check(w, lists, steps, locks, limit));
            }
        }
        // Prefer a usable setup, then fewer purchases, then lower costs.
        return choices.OrderBy(c => c.Locked).ThenBy(c => c.Excluded)
            .ThenBy(c => c.MissingGp).ThenBy(c => c.MissingItems)
            .ThenBy(c => c.Plan.Steps.Count).ThenBy(c => c.CostGp).ThenBy(c => c.CostItems).ThenBy(c => c.Capacity)
            .Select(c => c.Plan).FirstOrDefault() ??
            new([], new Stuck($"Make room for {size} × {name} in one enclosure or free a plot of land. This plan keeps all existing enclosures and animals."));
    }

    private Choice Check(WorldSnapshot w, PlanLists lists, List<HerdPurchase> steps, List<string> locks, int capacity)
    {
        var items = steps.SelectMany(s => s.Items).Where(k => !lists.Free.Contains(k.Key)).GroupBy(k => k.Key)
            .ToDictionary(g => g.Key, g => g.Sum(v => v.Value));
        double gp = steps.Sum(s => s.Currencies.GetValueOrDefault(UnitCosts.Gold));
        double lack = Math.Max(0, gp - w.Currencies.GetValueOrDefault(UnitCosts.Gold).Value);
        bool excluded = items.Keys.Any(lists.Banned.Contains);
        var needs = new List<string>();
        if (locks.Count > 0) needs.Add("Requirements left to meet — " + string.Join(", ", locks.Distinct()));
        if (lack > 0) needs.Add($"Get {lack:N0} more GP ({gp:N0} total)");
        var targets = new Dictionary<string, double>();
        double missing = 0;
        foreach (var (id, count) in items)
        {
            string item = lk.NameOf("Item", id);
            if (lists.Banned.Contains(id)) { needs.Add($"{item} is excluded"); continue; }
            double gap = Math.Ceiling(count - w.Stock(id));
            if (gap <= 0) continue;
            missing += gap;
            targets[id] = count + w.ReservedBank.GetValueOrDefault(id);
            needs.Add($"Get {gap:N0} × {item}");
        }
        string route = string.Join(" → ", steps.Select(s => s.Label));
        Stuck? reason = needs.Count == 0 ? null : new Stuck($"{route}. {string.Join(". ", needs)}.")
            { StockTargets = !excluded && targets.Count > 0 ? targets : null };
        return new Choice(new HerdOrder(steps, reason), locks.Count > 0, excluded, lack, missing, gp, items.Values.Sum(), capacity);
    }
}
