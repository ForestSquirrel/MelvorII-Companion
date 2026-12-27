// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record FishingResult(
    string RecipeId, string Name, string? Icon, string? Location, int LevelRequired, bool Unlocked,
    double MinIntervalMs, double MaxIntervalMs, double FishChance, double DoublingChance,
    double XpPerAction, double ActionsPerHour, double XpPerHour, double JunkGpPerHour,
    IReadOnlyList<ItemRate> Items, IReadOnlyList<StatBreakdown> Breakdown, string? PriorityItem = null);

/// <summary>
/// Fishing, ported from FishingActionComponent / FishingActionStats (0.11.6). Each cast waits a
/// uniform random time in [min, max]; then fish (FishChance, else a junk reroll chance) picked by
/// weight with a random quantity (doubling ×2), or 1 junk (+1 on doubling; turned into GP when
/// JunkToGP &gt; 0); special items roll in ascending chance order, first hit wins, with a chance of a
/// second special roll; XP every cast.
/// Priority fish (RollForPriorityProduct): before the normal roll, a cast rolls the fish chance (no junk reroll)
/// and the weighted fish; if that fish is the priority one it is caught, otherwise the cast continues with the
/// normal roll. So P(priority) = f·w + (1 − f·w)·g·w, other fish (1 − f·w)·g·wᵢ, junk (1 − f·w)(1 − g), with
/// f the fish chance, g = f + (1 − f)·reroll and w the weight shares. On a one-fish spot it is a second fish roll.
/// </summary>
public static class Fishing
{
    public const string Entity = "MelvorBase:Fishing";
    private const string StatsType = "MelvorBase:FishingAction";

    /// <param name="priority">Priority fish item for a recipe id (null: none); ignored when the recipe doesn't have that fish.</param>
    public static IReadOnlyList<FishingResult> All(GameData data, Skills skills, ModifierSet mods, int level, Func<string, string?>? priority = null) =>
        ActionCtx.Recipes(data, skills, "FishingRecipe", Entity)
            .Select(r => Calculate(data, r, mods, level, priority?.Invoke(r.Id))).OrderBy(r => r.LevelRequired).ToList();

    /// <summary>Fish items a recipe can catch (RandomProducts), in data order.</summary>
    public static IEnumerable<string> FishOf(GameObject recipe) =>
        recipe.Json.TryGetProperty("RandomProducts", out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Select(x => ActionCtx.Str(x, "Item")).OfType<string>() : [];

    public static FishingResult Calculate(GameData data, GameObject recipe, ModifierSet mods, int level, string? priorityItem = null)
    {
        var j = recipe.Json;
        string? location = ActionCtx.Str(j, "Location");
        var a = new ActionCtx(mods, Entity, StatsType, "Action", ("Recipe", recipe.Id), ("Location", location));

        var flatMin = a.Q("FlatMinInterval", "GlobalFlatActionInterval");
        var flatMax = a.Q("FlatMaxInterval", "GlobalFlatActionInterval");
        var pctMin = a.Q("PercentMinInterval", "GlobalPercentActionInterval");
        var pctMax = a.Q("PercentMaxInterval", "GlobalPercentActionInterval");
        double baseMin = ActionCtx.Num(j, "BaseMinInterval"), baseMax = ActionCtx.Num(j, "BaseMaxInterval");
        double min = Math.Floor((baseMin + flatMin.Total) * (1 + pctMin.Total));
        double max = Math.Floor((baseMax + flatMax.Total) * (1 + pctMax.Total));
        if (max < min) max = min;
        double avgInterval = (min + max) / 2;
        a.Add("Interval", avgInterval, $"uniform between floor(({baseMin} + flat) × (1 + %)) and floor(({baseMax} + flat) × (1 + %))",
            ("FlatMinInterval", flatMin), ("PercentMinInterval", pctMin), ("FlatMaxInterval", flatMax), ("PercentMaxInterval", pctMax));

        var flatFish = a.Q("FlatFishChance");
        var incFish = a.Q("IncreasedFishChance");
        var reroll = a.Q("JunkRerollChance");
        double baseFish = ActionCtx.Num(j, "FishChance");
        double fish = Math.Clamp((baseFish + flatFish.Total) * (1 + incFish.Total), 0, 1);
        double normalFish = fish + (1 - fish) * Math.Clamp(reroll.Total, 0, 1);

        // Priority pre-roll: fish chance × the priority fish's weight share.
        double totalWeight = j.TryGetProperty("RandomProducts", out var prods) && prods.ValueKind == JsonValueKind.Array
            ? prods.EnumerateArray().Sum(p => ActionCtx.Num(p, "Weight")) : 0;
        if (priorityItem is not null && !FishOf(recipe).Contains(priorityItem)) priorityItem = null;
        double priorityShare = priorityItem is null || totalWeight <= 0 ? 0
            : prods.EnumerateArray().Where(p => ActionCtx.Str(p, "Item") == priorityItem).Sum(p => ActionCtx.Num(p, "Weight")) / totalWeight;
        double pre = fish * priorityShare;
        double gotFish = pre + (1 - pre) * normalFish;
        a.Add("Fish chance", gotFish, priorityItem is null
                ? $"({baseFish} + flat) × (1 + increased); a junk roll is rerolled into fish with the reroll chance"
                : $"priority pre-roll {pre:P2} (fish chance × {priorityShare:P1} share), then the normal roll ({normalFish:P2} with junk reroll)",
            ("FlatFishChance", flatFish), ("IncreasedFishChance", incFish), ("JunkRerollChance", reroll));

        var doubling = a.Q("DoublingChance");
        double dbl = Math.Clamp(doubling.Total, 0, 1);
        a.Add("Doubling chance", dbl, "doubles the fish (and adds 1 junk, or the special item)", ("DoublingChance", doubling));
        double xp = a.Xp(ActionCtx.Num(j, "BaseExperience"));

        double actions = avgInterval > 0 ? 3_600_000 / avgInterval : 0;
        var items = new List<ItemRate>();

        // Fish by weight; quantity uniform in [min, max].
        if (j.TryGetProperty("RandomProducts", out var products) && products.ValueKind == JsonValueKind.Array)
        {
            double total = products.EnumerateArray().Sum(p => ActionCtx.Num(p, "Weight"));
            // Several entries of the same fish share the pre-roll: count it once, spread by weight.
            foreach (var p in products.EnumerateArray())
            {
                double share = total > 0 ? ActionCtx.Num(p, "Weight") / total : 0;
                string item = p.GetProperty("Item").GetString()!;
                double chance = (1 - pre) * normalFish * share + (item == priorityItem ? fish * share : 0);
                double qty = (ActionCtx.Num(p, "MinQuantity") + ActionCtx.Num(p, "MaxQuantity")) / 2;
                items.Add(new ItemRate(item, actions * chance * qty * (1 + dbl), chance, (int)qty, item == priorityItem ? "per cast (priority)" : "per cast"));
            }
        }
        // Junk: 1 (+1 on doubling); JunkToGP converts it to GP instead.
        var junkToGp = a.Q("JunkToGP");
        double junkPerHour = actions * (1 - gotFish) * (1 + dbl);
        double junkGp = 0;
        string? junk = ActionCtx.Str(j, "JunkItem");
        if (junk is not null)
        {
            if (junkToGp.Total > 0)
            {
                double sell = data.Get("Item", junk) is { } ji && ji.Json.TryGetProperty("SellsFor", out var sf) ? ActionCtx.Num(sf, "Quantity") : 0;
                junkGp = junkPerHour * sell * junkToGp.Total;
            }
            else items.Add(new ItemRate(junk, junkPerHour, 1 - gotFish, 1, "per cast"));
        }
        a.Add("Junk to GP", junkToGp.Total, "share of junk's sell value paid in GP instead of the junk", ("JunkToGP", junkToGp));

        // Specials: ascending chance, first hit wins; second roll with SecondSpecialItemChance.
        if (j.TryGetProperty("SpecialProducts", out var specials) && specials.ValueKind == JsonValueKind.Array)
        {
            var list = specials.EnumerateArray().Select(s =>
            {
                string item = s.GetProperty("Item").GetString()!;
                double flat = a.QWith("FlatSpecialProductChance", ("Item", item)).Total;
                double inc = a.QWith("IncreasedSpecialProductChance", ("Item", item)).Total;
                int q = (int)ActionCtx.Num(s, "Quantity") + (int)a.QWith("FlatSpecialProductQuantity", ("Item", item)).Total;
                double c = ActionCtx.Num(s, "Chance");
                return (Item: item, Chance: Math.Clamp(c + flat + c * inc, 0, 1), Qty: q);
            }).OrderBy(s => s.Chance).ToList();
            double none = 1;
            var first = new List<(string Item, double P, int Qty)>();
            foreach (var s in list)
            {
                first.Add((s.Item, none * s.Chance, s.Qty));
                none *= 1 - s.Chance;
            }
            double second = Math.Clamp(a.Q("SecondSpecialItemChance").Total, 0, 1);
            double any = 1 - none;
            foreach (var (item, p, q) in first)
                items.Add(new ItemRate(item, actions * p * (1 + second * any) * q * (1 + dbl), p, q, "special"));
        }

        int lvl = ActionCtx.LevelRequired(recipe, Entity);
        return new FishingResult(recipe.Id, recipe.DisplayName ?? recipe.Id, recipe.Icon,
            location is null ? null : data.Get("FishingLocation", location)?.DisplayName, lvl, level >= lvl,
            min, max, gotFish, dbl, xp, actions, actions * xp, junkGp, items, a.Breakdown, priorityItem);
    }

    /// <summary>Bait items (FishingBait capability) for the bait picker.</summary>
    public static IEnumerable<GameObject> Baits(GameData data) => data.OfType("Item").Where(i =>
        i.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:FishingBait", out _));

    /// <summary>Adds the chosen bait's bonuses (FishingBaitComponent adds them while bait is held).</summary>
    public static void AddBait(ModifierSet mods, GameObject bait)
    {
        if (bait.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:FishingBait", out var fb)
            && fb.TryGetProperty("Bonuses", out var b))
            mods.Add(new ModifierSource("Bait", bait.DisplayName ?? bait.Id), b);
    }
}
