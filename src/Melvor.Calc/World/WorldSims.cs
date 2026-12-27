// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// What a simulator runs with besides the snapshot: the action, a toolbelt override (slot → item, null: empty), the food
/// (null: the snapshot's chosen food; "none": no food), how many (null: the bank's), Hunting's trap, trapless and bait, and
/// unlimited supplies.
/// </summary>
public sealed record SimLoadout(string Action, IReadOnlyDictionary<string, string?>? Toolbelt = null, string? Food = null, long? FoodCount = null,
    string? Trap = null, bool Trapless = false, bool Bait = false, bool Unlimited = false);

/// <summary>
/// A simulator ready to run, with the calculator's expected rates per hour for the same loadout (items, currencies, species)
/// and XP per hour, the survival numbers (Thieving), the food and how many it starts with (null: unlimited or none).
/// </summary>
public sealed record SimBuild(SkillSim Sim, IReadOnlyDictionary<string, double> Expected, double? ExpectedXp, SurvivalInfo? Survival,
    string? FoodId, long? FoodAtStart);

/// <summary>
/// The per-tick simulators (Thieving, Hunting) built from a world snapshot instead of the save (EVENT_WORLD_MODEL Phase 5b):
/// levels, modifiers, toolbelts, chosen food, bank and Hunting journal all come from the snapshot, so a what-if snapshot
/// simulates the what-if. A null snapshot is "no save": level 99 and no bank.
/// </summary>
public static class WorldSims
{
    public const string Thieving = "thieving";
    public const string Hunting = "hunting";

    private static readonly Dictionary<string, string> Entities = new(StringComparer.Ordinal)
    {
        [Thieving] = Melvor.Calc.Thieving.Entity,
        [Hunting] = Melvor.Calc.Hunting.Entity,
    };

    /// <summary>The skill entity of a simulator key, or null.</summary>
    public static string? EntityOf(string key) => Entities.GetValueOrDefault(key);

    /// <summary>The skill's toolbelt slots (EntityConfig.ToolbeltSlots) in game order.</summary>
    public static IEnumerable<(string Id, GameObject Slot)> ToolbeltSlots(GameData data, string entity)
    {
        if (data.Get(GameData.EntityConfigType, entity) is not { } cfg || !cfg.Json.TryGetProperty("ToolbeltSlots", out var ts)) yield break;
        foreach (var s in ts.EnumerateArray())
            if (ActionCtx.Str(s, "Id") is { } id && data.Get("ToolbeltSlot", id) is { } slot) yield return (id, slot);
    }

    public static JsonElement? ToolbeltCap(GameObject i) =>
        i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Toolbelt", out var t) ? t : null;

    /// <summary>Stackable supplies already counted in the planner's stock while equipped.</summary>
    public static bool ToolbeltConsumable(GameData data, string itemId) =>
        data.Get("Item", itemId) is { } item && ToolbeltCap(item) is { ValueKind: JsonValueKind.Object } tb
        && tb.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == JsonValueKind.True
        && tb.TryGetProperty("ConsumesOn", out var on) && on.ValueKind == JsonValueKind.Array && on.GetArrayLength() > 0;

    /// <summary>Ammunition (including thrown weapons) and charged equipment such as lit lanterns.</summary>
    public static bool WornConsumable(GameData data, string itemId) =>
        data.Get("Item", itemId) is { } item && item.Json.TryGetProperty("Capabilities", out var caps) && caps.ValueKind == JsonValueKind.Object
        && caps.TryGetProperty("MelvorBase:Equipment", out var gear) && gear.ValueKind == JsonValueKind.Object
        && (ActionCtx.Str(gear, "AmmoType") is not null || gear.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == JsonValueKind.True
            && gear.TryGetProperty("ConsumesOn", out var on) && on.ValueKind == JsonValueKind.Array && on.GetArrayLength() > 0);

    /// <summary>Equipped supplies included in the planner's stock but unavailable to sell in the bank.</summary>
    public static IEnumerable<(string Item, int Quantity)> EquippedSupplies(GameData data, WorldSnapshot w)
    {
        foreach (var belt in w.Toolbelts.Values)
            foreach (var slot in belt.Values)
                if (slot.Quantity > 0 && ToolbeltConsumable(data, slot.Item))
                    yield return (slot.Item, slot.Quantity);
        foreach (var slot in w.Worn.Values)
            if (slot is { Item: { } id, IsOccupied: false, Quantity: > 0 } && WornConsumable(data, id))
                yield return (id, slot.Quantity);
    }

    public static JsonElement? FoodCap(GameObject i) =>
        i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("MelvorBase:Food", out var f) ? f : null;

    /// <summary>The food a loadout runs with: the snapshot's chosen one unless the loadout names one ("none": no food).</summary>
    public static string? FoodOf(WorldSnapshot? world, string entity, SimLoadout l) =>
        l.Food switch { null or "" => world?.Food.GetValueOrDefault(entity), "none" => null, var f => f };

    /// <summary>The player's modifiers with the loadout's toolbelt and food, and the player (levels and requirements as the snapshot has them).</summary>
    public static (ModifierSet Mods, PlayerState? State) Loadout(GameData data, WorldSnapshot? world, string entity,
        IReadOnlyDictionary<string, string?>? toolbelt, string? foodId)
    {
        var state = world?.State(data);
        ModifierSet mods;
        if (world is null) mods = PlayerModifiers.Build(data, (SaveFile?)null);
        else
        {
            var w = toolbelt is null ? world : world.WithToolbelt(entity, toolbelt);
            mods = w.Modifiers(data, state);
        }
        return (SkillFood.With(mods, foodId is null ? null : data.Get("Item", foodId), entity), state);
    }

    /// <summary>
    /// Consumable tools of the loadout for this action. Quantity: the snapshot's toolbelt count for an unchanged slot, else
    /// the bank's count; a tool you don't own (a what-if) or unlimited supplies: plenty.
    /// </summary>
    public static IReadOnlyList<ToolUse> Tools(GameData data, WorldSnapshot? world, string entity, SimLoadout l, ModifierSet mods, GameObject action)
    {
        var saved = world?.ToolbeltOf(entity) ?? new Dictionary<string, (string Item, int Quantity)>();
        var bank = world?.BankCounts();
        var slots = new Dictionary<string, (string Item, int Quantity)>(saved, StringComparer.Ordinal);
        foreach (var (slot, item) in l.Toolbelt ?? new Dictionary<string, string?>())
            if (string.IsNullOrEmpty(item)) slots.Remove(slot);
            else slots[slot] = (item, saved.TryGetValue(slot, out var had) && had.Item == item ? had.Quantity : (int)Math.Min(int.MaxValue, bank?.GetValueOrDefault(item) ?? 0));
        const long Plenty = long.MaxValue / 4;
        return ToolbeltUse.For(data, mods, entity, slots, action)
            .Select(t => t with { Quantity = l.Unlimited || t.Quantity <= 0 ? Plenty : t.Quantity }).ToList();
    }

    /// <summary>Calculator rates per hour of everything a Thieving or Hunting action gives (items, currencies, species) and its XP per hour.</summary>
    public static (Dictionary<string, double> Rates, double? XpPerHour) Expected(GameData data, WorldSnapshot? world, string key, string actionId,
        ModifierSet mods, PlayerState? state, int level, HuntingSetup hs)
    {
        var rates = new Dictionary<string, double>(StringComparer.Ordinal);
        switch (key)
        {
            case Thieving when data.Get("ThievingRecipe", actionId) is { } recipe:
            {
                var calc = Melvor.Calc.Thieving.Calculate(data, recipe, mods, level, RecipeRequirements.OtherThanLevel(state));
                foreach (var i in calc.Items) rates[i.ItemId] = rates.GetValueOrDefault(i.ItemId) + i.PerHour;
                if (calc.CurrencyId is { } cur) rates[cur] = calc.CurrencyPerHour;
                return (rates, calc.XpPerHour);
            }
            case Hunting when data.Get("HuntingAnimal", actionId) is { } animal:
            {
                var journal = world?.HuntingJournal() ?? new Dictionary<string, (bool, double)>();
                var calc = Melvor.Calc.Hunting.Calculate(data, animal, mods, level, state, journal, world?.BankCounts(), hs);
                foreach (var i in calc.Items) rates[i.ItemId] = rates.GetValueOrDefault(i.ItemId) + i.PerHour;
                var st = calc.Stats!;
                double total = Math.Max(1e-9, st.Species.Sum(x => x.Weight));
                foreach (var (sid, w) in st.Species) rates[sid] = calc.CatchesPerHour * st.RareSpeciesChance * w / total;
                return (rates, calc.XpPerHour);
            }
        }
        return (rates, null);
    }

    internal static (string Name, IReadOnlyList<(string Item, int Qty, double Chance, bool Collectable)> Extras)
        Species(GameData data, string id)
    {
        var sp = data.Get("HuntingAnimalSpecies", id);
        return (sp?.DisplayName ?? id, sp is not null && sp.Json.TryGetProperty("ExtraProducts", out var ex)
            ? [.. ex.EnumerateArray().Select(e => (ActionCtx.Str(e, "Item") ?? "", (int)ActionCtx.Num(e, "Quantity"),
                ActionCtx.Num(e, "Chance"), e.TryGetProperty("IsCollectable", out var ic) && ic.ValueKind == JsonValueKind.True))]
            : []);
    }

    /// <summary>
    /// A Thieving or Hunting simulator for the snapshot and loadout, with the calculator's expected rates; null for an
    /// unknown key or action.
    /// </summary>
    public static SimBuild? Build(GameData data, WorldSnapshot? world, string key, SimLoadout l, SimStop stop, int? seed)
    {
        if (EntityOf(key) is not { } entity) return null;
        var bank = world?.BankCounts();
        string? foodId = FoodOf(world, entity, l);
        long count = l.Unlimited ? long.MaxValue / 4 : l.FoodCount ?? (foodId is null ? 0 : bank?.GetValueOrDefault(foodId) ?? 0);
        // FoodComponent.LoadBonuses and InventoryItemQuantityChangedHandler
        // apply a selected food's bonuses only while the bank has some.
        string? activeFood = count > 0 ? foodId : null;
        var (mods, state) = Loadout(data, world, entity, l.Toolbelt, activeFood);
        double xp = state?.Xp.GetValueOrDefault(entity) ?? ExperienceTable.XpForLevel(99);
        int level = ExperienceTable.SkillLevel(xp);
        string Name(string id) => data.Get("Item", id)?.DisplayName ?? Skills.Name(id);

        switch (key)
        {
            case Thieving:
            {
                if (data.Get("ThievingRecipe", l.Action) is not { } recipe) return null;
                var (aurora, auroraMods) = AuroraRules.Sim(data, entity, mods, state);
                var cache = new Dictionary<(int, bool), ThievingStats>();
                var otherReqs = RecipeRequirements.OtherThanLevel(state);
                ThievingStats At(int lv, bool au) => cache.TryGetValue((lv, au), out var s) ? s : cache[(lv, au)] = Melvor.Calc.Thieving.Calculate(data, recipe, au ? auroraMods : mods, lv, otherReqs).Stats!;
                var (expected, expectedXp) = Expected(data, world, key, l.Action, mods, state, level, HuntingSetup.Default);
                var survival = SurvivalInfo.For(mods, entity, state?.Level("MelvorBase:Hitpoints") ?? 10, activeFood);
                SimFood? food = null;
                long? foodAtStart = null;
                if (foodId is not null && data.Get("Item", foodId) is { } fo && FoodCap(fo) is not null)
                {
                    var (heal, limit, pres) = SurvivalInfo.FoodStats(mods, entity, fo);
                    food = new SimFood(foodId, count, heal, limit, pres);
                    foodAtStart = l.Unlimited ? null : count;
                }
                var belts = world?.Toolbelts.ToDictionary(kv => kv.Key,
                    kv => kv.Value.ToDictionary(s => s.Key, s => (s.Value.Item, s.Value.Quantity), StringComparer.Ordinal), StringComparer.Ordinal)
                    ?? new Dictionary<string, Dictionary<string, (string Item, int Quantity)>>();
                var toolbelt = PlayerModifiers.ApplyOverride(belts, l.Toolbelt is null ? null
                        : new Dictionary<string, IReadOnlyDictionary<string, string?>> { [entity] = l.Toolbelt.ToDictionary(kv => kv.Key, kv => string.IsNullOrEmpty(kv.Value) ? null : kv.Value) })
                    .GetValueOrDefault(entity);
                var slots = ToolbeltSlots(data, entity).Select(s =>
                {
                    var eq = toolbelt is not null && toolbelt.TryGetValue(s.Id, out var e) ? e : default;
                    bool canQty = eq.Item is not null && data.Get("Item", eq.Item) is { } it && ToolbeltCap(it) is { } tb
                        && tb.TryGetProperty("CanEquipQuantity", out var cq) && cq.ValueKind == JsonValueKind.True;
                    return new SimToolbeltSlot(s.Id, eq.Item, Math.Max(eq.Quantity, 1), canQty);
                }).ToList();
                var overrideNow = new Dictionary<string, string?>(l.Toolbelt ?? new Dictionary<string, string?>(), StringComparer.Ordinal);
                void Refresh()
                {
                    mods = Loadout(data, world, entity, overrideNow, activeFood).Mods;
                    auroraMods = AuroraRules.Sim(data, entity, mods, state).WithBonuses;
                    cache.Clear();
                }
                void NoFood() { activeFood = null; Refresh(); }
                void NoTool(string slot) { overrideNow[slot] = null; Refresh(); }
                var sim = new ThievingSim(recipe, At, xp, survival, food, slots, Name, stop, seed, NoFood).WithAurora(aurora)
                    .WithTools(Tools(data, world, entity, l, mods, recipe), NoTool, Name);
                return new SimBuild(sim, expected, expectedXp, survival, foodId, foodAtStart);
            }
            case Hunting:
            {
                if (data.Get("HuntingAnimal", l.Action) is not { } animal) return null;
                var journal = world?.HuntingJournal() ?? new Dictionary<string, (bool, double)>();
                var entry = journal.TryGetValue(animal.Id, out var je) ? je : (true, 0.0);
                var trapType = ActionCtx.Str(animal.Json, "TrapType");
                var byType = new Dictionary<string, string>();
                if (l.Trap is { Length: > 0 } t && trapType is not null) byType[trapType] = t;
                var (aurora, auroraMods) = AuroraRules.Sim(data, entity, mods, state);
                var cache = new Dictionary<(int, int, bool, bool), HuntingStats>();
                HuntingStats At(int lv, int jl, bool bait, bool au)
                {
                    if (cache.TryGetValue((lv, jl, bait, au), out var s)) return s;
                    // Only the journal level matters for the stats.
                    var j2 = new Dictionary<string, (bool, double)>(journal) { [animal.Id] = (entry.Item1, MoreProgressReader.JournalXpFor(jl)) };
                    return cache[(lv, jl, bait, au)] = Melvor.Calc.Hunting.Calculate(data, animal, au ? auroraMods : mods, lv, state, j2, bank, new HuntingSetup(byType, l.Trapless, bait)).Stats!;
                }
                var hs = new HuntingSetup(byType, l.Trapless, l.Bait);
                var (expected, expectedXp) = Expected(data, world, key, l.Action, mods, state, level, hs);
                var calc = Melvor.Calc.Hunting.Calculate(data, animal, mods, level, state, journal, bank, hs);
                var st = calc.Stats!;
                long Have(string? id) => id is null ? 0 : l.Unlimited ? long.MaxValue / 4 : bank?.GetValueOrDefault(id) ?? 0;
                var loadout = l;
                var sim = new HuntingSim((lv, jl, bait, au) => At(lv, jl, bait && l.Bait, au), xp, entry.Item2, st.Trapless ? 0 : Have(st.TrapItem), l.Bait ? Have(st.BaitItem) : 0,
                    Name, sid => Species(data, sid), stop, seed).WithAurora(aurora).WithTools(Tools(data, world, entity, l, mods, animal), slot =>
                    {
                        var overrideNow = new Dictionary<string, string?>(loadout.Toolbelt ?? new Dictionary<string, string?>(), StringComparer.Ordinal) { [slot] = null };
                        loadout = loadout with { Toolbelt = overrideNow };
                        mods = Loadout(data, world, entity, loadout.Toolbelt, foodId).Mods;
                        auroraMods = AuroraRules.Sim(data, entity, mods, state).WithBonuses;
                        cache.Clear();
                    }, Name);
                return new SimBuild(sim, expected, expectedXp, null, foodId, null);
            }
        }
        return null;
    }
}
