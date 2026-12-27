// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A treat an animal eats once a day: item, quantity, the satisfaction it gives while given.</summary>
public sealed record RanchTreat(string Item, double Quantity, double Satisfaction);

/// <summary>
/// One animal as the ranching lane needs it, for its current variant: the product tick's phases (one for a rolled
/// variant; the weighted adult variants for an adult not yet rolled, <see cref="RanchLane.AdultMix"/>), what it eats an
/// hour (after modifiers) and the chance the food is kept, its treats, pets, pack bonuses, lifespan and childhood,
/// and what buying another costs (currencies and items) and gives (XP).
/// </summary>
public sealed record RanchAnimal(
    IReadOnlyList<(double Weight, RanchTick Tick)> Phases,
    IReadOnlyDictionary<string, double> Eats,
    double FoodKeep,
    IReadOnlyList<RanchTreat> Treats,
    bool RequiresPets,
    IReadOnlyList<(int Count, double Satisfaction)> Pack,
    double LifeHours,
    double ChildHours,
    string? ChildVariant,
    IReadOnlyDictionary<string, double> PriceCurrencies,
    IReadOnlyDictionary<string, double> PriceItems,
    double PurchaseXp);

/// <summary>The Ranching rate function the lane reads (Host: over the Ranching calculator and the snapshot's modifiers).</summary>
public interface IRanchRates
{
    string Skill { get; }
    /// <summary>All inputs to animal rates, including tool charges. Null disables reuse between snapshots.</summary>
    string? RateKey(WorldSnapshot w) => null;
    int LandPriority(string id) => int.MaxValue;
    IReadOnlyList<ToolUse> Tools(WorldSnapshot w) => [];
    /// <summary>A fresh, isolated forecast in which only the herd advances.</summary>
    IRanchRates ForHerdForecast() => this;
    RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant);
    double FoodHours(WorldSnapshot world);
    double MaintenanceHours(WorldSnapshot world);
    /// <summary>The chance an enclosure's maintenance timer leaves it as it is (EnclosureMaintenanceSkipChance).</summary>
    double MaintenanceSkip(WorldSnapshot world, string land);
    /// <summary>Price of restoring the current tier in this enclosure.</summary>
    EnclosureRepair? Repair(RanchingLandSave land) => null;
}

/// <summary>The hourly product tick: products (each item's total over all animals floored), XP.</summary>
public sealed record RanchProduced(IReadOnlyDictionary<string, double> Items, double Xp) : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 0;
    internal ImmutableSortedDictionary<string, ToolSlot>? Toolbelt { get; init; }
}

/// <summary>The food timer: every animal eats (or gets hungrier).</summary>
public sealed record RanchFed() : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 1;
}

/// <summary>The maintenance timer: every enclosure with animals wears by 0.01 (unless skipped). Never repaired here.</summary>
public sealed record RanchWorn() : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 2;
}

/// <summary>A player action, separate from the wear timer and from purchases.</summary>
public sealed record EnclosureRepair(string Land, string Label, IReadOnlyDictionary<string, double> Items,
    IReadOnlyDictionary<string, double> Currencies) : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.Decision;
    protected override int Step => 9;

    // GetMaintenanceQuantity divides two integers before applying the
    // missing percentage. The game rounds each line up to at least one.
    public static int Quantity(long buildCost, double maintenance) =>
        Math.Max(1, (int)Math.Ceiling((buildCost / 1000) * (100.0 * (1.0 - maintenance))));
}

/// <summary>The daily treat timer: every animal eats its treats the bank has.</summary>
public sealed record RanchTreats() : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 3;
}

/// <summary>A child grew up: its adult variant is rolled (the lane carries the weighted mix).</summary>
public sealed record AnimalGrewUp(string Land, int Index, string Animal) : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 4;
}

/// <summary>
/// An animal died. With the pasture's auto-buy on for it and the price in hand another is bought (a rate change);
/// else its place stays empty — a decision.
/// </summary>
public sealed record AnimalDied(string Land, int Index, string Animal, bool Rebought) : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => Rebought ? EventKind.RateChange : EventKind.Decision;
    protected override int Step => 5;
}

/// <summary>PetTicks reached zero. The request remains until the player acts.</summary>
public sealed record AnimalWantsPets(string Land, int Index) : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.RateChange;
    protected override int Step => 6;
}

public sealed record AnimalsPetted(int Count) : LaneEvent(RanchLane.LaneId)
{
    public override EventKind Kind => EventKind.Decision;
    protected override int Step => 7;
}

/// <summary>
/// Every pasture as one lane, timer by timer as the game runs them (RanchingPassiveComponent, FINDINGS §ranching):
/// <list type="bullet">
/// <item>products and XP every hour: each animal gives quantity × happiness (doubling as its expected value), nothing
/// at hunger or safety 0; the total of each item over all animals is floored (the fraction is lost); XP is not;</item>
/// <item>food every food interval: unless the food is kept, the animal eats from the bank (hunger 1) or gets hungrier
/// by 0.1 — as the expected value of the keep roll;</item>
/// <item>maintenance every maintenance interval: an enclosure with animals loses 0.01 × (1 − skip chance); safety
/// follows it. A repair needs a separate manual action and all materials.</item>
/// <item>treats every 24 h, from the bank;</item>
/// <item>children grow up and animals die at their minute timers; a dead animal is rebought when the pasture's
/// auto-buy has it and the price is there.</item>
/// </list>
/// Satisfaction and happiness follow the game's UpdateSatisfaction / UpdateHappiness after each.
/// The saved illness stays in effect. Pet requests use the enclosure's minute clock.
/// </summary>
public sealed class RanchLane(IRanchRates rates) : ILane
{
    public const string LaneId = "ranch";

    /// <summary>The variant of an adult whose roll the lane leaves open: the weighted mix of its adult variants.</summary>
    public const string AdultMix = "*";

    private const double TreatHours = 24;
    private const int PetMinutes = 48 * 60;

    public string Id => LaneId;

    // ActiveLand follows the game's configured order, including Land 10 after Land 9.
    // Only the IDs stay fixed across ticks. Read each enclosure from the current save.
    private volatile string[]? _order;
    internal IEnumerable<KeyValuePair<string, RanchingLandSave>> InOrder(WorldSnapshot w)
    {
        var ids = _order;
        if (ids is null || ids.Length != w.Pastures.Count || !SameLands(ids, w))
            _order = ids = w.Pastures.Keys.OrderBy(rates.LandPriority).ToArray();
        foreach (var id in ids) yield return new(id, w.Pastures[id]);
    }

    private static bool SameLands(string[] ids, WorldSnapshot w)
    {
        foreach (string id in ids) if (!w.Pastures.ContainsKey(id)) return false;
        return true;
    }

    private PassiveTools? Tools(WorldSnapshot w) =>
        w.Toolbelts.GetValueOrDefault(rates.Skill) is { Count: > 0 } && rates.Tools(w) is { Count: > 0 } uses
            ? new PassiveTools(w, rates.Skill, uses) : null;

    public (double At, LaneEvent Event)? Next(LaneView view)
    {
        var w = view.World;
        if (w.RanchClock is not { } clock || !w.Pastures.Values.Any(l => l.Enclosure is not null && l.Animals.Count > 0)) return null;
        double due = double.PositiveInfinity;
        LaneEvent? first = null;
        bool Earlier(DateTime? at)
        {
            if (at is not { } t) return false;
            double h = Math.Max(view.Hours, view.HoursAt(t));
            if (h >= due - 1e-12) return false;
            due = h;
            return true;
        }
        // RanchingPassiveComponent.OnTick runs products before food,
        // wear, treats and the land queue. The save writes a different order.
        // Defer product and price calculations until the winning timer is known.
        Earlier(clock.Product);
        if (Earlier(clock.Food)) first = new RanchFed();
        if (Earlier(clock.Maintenance)) first = new RanchWorn();
        if (Earlier(clock.Treat)) first = new RanchTreats();
        // The enclosure handles animals in reverse, so a replacement
        // added at the end never receives this minute's tick.
        foreach (var (land, l) in InOrder(w))
            for (int i = l.Animals.Count - 1; i >= 0; i--)
            {
                var a = l.Animals[i];
                if (Earlier(a.DiesAt)) first = new AnimalDied(land, i, a.Animal, false);
                if (Earlier(a.GrowsAt)) first = new AnimalGrewUp(land, i, a.Animal);
                if (Earlier(a.WantsPetsAt)) first = new AnimalWantsPets(land, i);
            }
        if (!double.IsFinite(due)) return null;
        if (first is AnimalDied death && Rebuy(w, w.Pastures[death.Land], death.Animal) is not null)
            first = death with { Rebought = true };
        return (due, first ?? Produce(w));
    }

    internal static DateTime? NextMinute(RanchingLandSave land, DateTime after)
    {
        if (land.AnimalTick is not { } first || first > after) return land.AnimalTick;
        return first.AddMinutes(1 + (after.Ticks - first.Ticks) / TimeSpan.TicksPerMinute);
    }

    // The Guild listens to the enclosure's WantsPets transition. Use
    // individual buttons to avoid restarting every other animal's cooldown.
    private LaneOutcome Pet(LaneView view, int count)
    {
        var w = view.World;
        if (!view.Online || count < 1) return LaneOutcome.Same(w);
        var lands = w.Pastures;
        double xp = 0;
        foreach (var (land, l) in InOrder(w))
        {
            if (count == 0) break;
            if (!l.Purchased || l.Enclosure is null || !l.Animals.Any(a => a.WantsPets)) continue;
            var next = NextMinute(l, view.TimeAt(view.Hours))?.AddMinutes(PetMinutes - 1);
            var animals = l.Animals.ToList();
            for (int i = 0; i < animals.Count && count > 0; i++)
            {
                var a = animals[i];
                if (!a.WantsPets || rates.Animal(w, land, a.Animal, a.Variant)?.RequiresPets != true) continue;
                if (a.PetCount == 0) xp += 10;
                animals[i] = a with { WantsPets = false, WantsPetsAt = next, PetTicks = PetMinutes, PetCount = a.PetCount + 1 };
                count--;
            }
            lands = lands.SetItem(land, Settle(w, land, l with { Animals = animals }));
        }
        var tools = xp > 0 ? Tools(w) : null;
        tools?.Spend("GainExperience", (int)(xp / 10));
        var levels = xp > 0 ? w.Xp.SetItem(rates.Skill, new Flow(Value(w.Xp, rates.Skill) + xp)) : w.Xp;
        return PassiveTools.Apply(new LaneOutcome(w with { Pastures = lands, Xp = levels },
            ImmutableHashSet.Create(WorldInput.Pastures, WorldInput.Xp)), rates.Skill, tools?.Changed);
    }

    public LaneOutcome Fire(LaneEvent e, LaneView view)
    {
        var w = view.World;
        var clock = w.RanchClock!;
        DateTime Later(double hours) => view.TimeAt(view.Hours + hours);
        var pastures = ImmutableHashSet.Create(WorldInput.Pastures);
        switch (e)
        {
            case RanchProduced p:
            {
                var bank = w.Bank;
                foreach (var (item, q) in p.Items)
                    if (q > 0) bank = bank.SetItem(item, new Flow(Value(bank, item) + q));
                var xp = p.Xp > 0 ? w.Xp.SetItem(rates.Skill, new Flow(Value(w.Xp, rates.Skill) + p.Xp)) : w.Xp;
                var next = w with { Bank = bank, Xp = xp, RanchClock = clock with { Product = Later(1) } };
                return PassiveTools.Apply(new LaneOutcome(next, ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Xp)),
                    rates.Skill, p.Toolbelt);
            }
            case RanchFed:
            {
                var bank = w.Bank;
                var tools = Tools(w);
                Dictionary<string, double>? costs = view.ReportCosts ? [] : null;
                var lands = w.Pastures;
                foreach (var (land, l) in InOrder(w))
                {
                    if (l.Enclosure is null) continue;
                    var animals = l.Animals.ToList();
                    for (int i = 0; i < animals.Count; i++)
                    {
                        var a = animals[i];
                        // UpdateHunger raises AnimalFed even for an animal
                        // with no feed cost, before rolling food preservation.
                        tools?.Spend("RanchingAnimalFed");
                        if (rates.Animal(tools?.Rates ?? w, land, a.Animal, a.Variant) is not { } r) continue;
                        double eat = 1 - r.FoodKeep;
                        bool fed = r.Eats.All(kv => Value(bank, kv.Key) + 1e-9 >= kv.Value);
                        double hunger = fed ? eat * 1 + r.FoodKeep * a.Hunger : eat * Math.Max(0, a.Hunger - 0.1) + r.FoodKeep * a.Hunger;
                        if (fed) bank = Spend(bank, r.Eats, eat, costs);
                        if (a.Hunger != hunger) animals[i] = a with { Hunger = hunger };
                    }
                    lands = lands.SetItem(land, Settle(w, land, l with { Animals = animals }));
                }
                var next = w with { Bank = bank, Pastures = lands, RanchClock = clock with { Food = Later(rates.FoodHours(tools?.Rates ?? w)) } };
                return PassiveTools.Apply(new LaneOutcome(next, ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Pastures))
                    { Costs = costs }, rates.Skill, tools?.Changed);
            }
            case RanchWorn:
            {
                var lands = w.Pastures;
                foreach (var (land, l) in InOrder(w))
                {
                    if (l.Enclosure is null || l.Animals.Count == 0) continue;
                    double m = Math.Max(0, l.Maintenance - 0.01 * (1 - Math.Clamp(rates.MaintenanceSkip(w, land), 0, 1)));
                    lands = lands.SetItem(land, Settle(w, land, l with { Maintenance = m, Animals = l.Animals.Select(a => a with { Safety = m }).ToList() }));
                }
                var next = w with { Pastures = lands, RanchClock = clock with { Maintenance = Later(rates.MaintenanceHours(w)) } };
                return new LaneOutcome(next, pastures);
            }
            case RanchTreats:
            {
                var bank = w.Bank;
                Dictionary<string, double>? costs = view.ReportCosts ? [] : null;
                var lands = w.Pastures;
                foreach (var (land, l) in InOrder(w))
                {
                    if (l.Enclosure is null) continue;
                    var animals = l.Animals.ToList();
                    for (int i = 0; i < animals.Count; i++)
                        if (rates.Animal(w, land, animals[i].Animal, animals[i].Variant) is { } r)
                            (animals[i], bank) = Treat(animals[i], r, bank, costs);
                    lands = lands.SetItem(land, Settle(w, land, l with { Animals = animals }));
                }
                var next = w with { Bank = bank, Pastures = lands, RanchClock = clock with { Treat = Later(TreatHours) } };
                return new LaneOutcome(next, ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Pastures)) { Costs = costs };
            }
            case AnimalGrewUp g:
            {
                var l = w.Pastures[g.Land];
                var animals = l.Animals.ToList();
                animals[g.Index] = animals[g.Index] with { Variant = AdultMix, GrowsAt = null };
                return new LaneOutcome(w with { Pastures = w.Pastures.SetItem(g.Land, Settle(w, g.Land, l with { Animals = animals })) }, pastures);
            }
            case AnimalWantsPets p:
            {
                var land = w.Pastures[p.Land];
                var animals = land.Animals.ToList();
                animals[p.Index] = animals[p.Index] with { WantsPets = true, WantsPetsAt = null, PetTicks = 0 };
                return new LaneOutcome(w with { Pastures = w.Pastures.SetItem(p.Land, Settle(w, p.Land, land with { Animals = animals })) }, pastures);
            }
            case AnimalsPetted action:
                return Pet(view, action.Count);
            case HerdPurchase order:
                return Purchase(view, order);
            case EnclosureRepair repair:
            {
                if (!view.Online || !w.Pastures.TryGetValue(repair.Land, out var land) || !land.Purchased ||
                    land.Enclosure is null || land.Maintenance >= 1 || !CanPay(w, repair.Items, repair.Currencies))
                    return LaneOutcome.Same(w);
                var fixedLand = Settle(w, repair.Land, land with
                {
                    Maintenance = 1, Animals = land.Animals.Select(a => a with { Safety = 1 }).ToList(),
                });
                Dictionary<string, double>? costs = view.ReportCosts ? [] : null;
                var next = w with
                {
                    Bank = Spend(w.Bank, repair.Items, 1, costs), Currencies = Spend(w.Currencies, repair.Currencies, 1),
                    Pastures = w.Pastures.SetItem(repair.Land, fixedLand),
                };
                return new LaneOutcome(next, ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Currencies, WorldInput.Pastures))
                    { Costs = costs };
            }
            case AnimalDied d:
            {
                var l = w.Pastures[d.Land];
                var animals = l.Animals.ToList();
                animals.RemoveAt(d.Index);
                var next = w;
                Dictionary<string, double>? costs = view.ReportCosts ? [] : null;
                if (Rebuy(w, l, d.Animal) is { } r)
                    next = AddAnimal(w, l, animals, d.Animal, r, view.TimeAt(view.Hours), costs);
                next = next with { Pastures = next.Pastures.SetItem(d.Land, Settle(next, d.Land, l with { Animals = animals })) };
                return Paid(w, next, costs);
            }
            default:
                return LaneOutcome.Same(w);
        }
    }

    private WorldSnapshot AddAnimal(WorldSnapshot w, RanchingLandSave land, List<RanchingAnimalSave> animals,
        string animal, RanchAnimal r, DateTime now, Dictionary<string, double>? costs)
    {
        var bank = Spend(w.Bank, r.PriceItems, 1, costs);
        var currencies = Spend(w.Currencies, r.PriceCurrencies, 1);
        // An automatic replacement arrives on the minute boundary. A
        // manual purchase can happen partway through the same minute.
        var first = NextMinute(land, now) ?? now.AddMinutes(1);
        DateTime Due(double hours) => first.AddMinutes(Math.Max(0, Math.Round(hours * 60) - 1));
        var child = new RanchingAnimalSave(animal, false, 1, land.Maintenance, 0, r.RequiresPets, 0,
            r.ChildHours > 0 ? r.ChildVariant : AdultMix, [], r.LifeHours * 60, r.ChildHours * 60)
        {
            DiesAt = Due(r.LifeHours),
            GrowsAt = r.ChildHours > 0 ? Due(r.ChildHours) : null,
        };
        (child, bank) = Treat(child, r, bank, costs);
        animals.Add(child);
        var xp = r.PurchaseXp > 0 ? w.Xp.SetItem(rates.Skill, new Flow(Value(w.Xp, rates.Skill) + r.PurchaseXp)) : w.Xp;
        var tools = r.PurchaseXp > 0 ? Tools(w) : null;
        tools?.Spend("GainExperience");
        return w with
        {
            Bank = bank, Currencies = currencies, Xp = xp,
            Toolbelts = tools?.Changed is { } belt ? w.Toolbelts.SetItem(rates.Skill, belt) : w.Toolbelts,
        };
    }

    private LaneOutcome Purchase(LaneView view, HerdPurchase order)
    {
        var w = view.World;
        var land = w.Pastures.GetValueOrDefault(order.Land) ?? new(order.Land, false, null, 0, [], [], []);
        if (!view.Online || order.Count <= 0 || !CanPay(w, order.Items, order.Currencies)) return LaneOutcome.Same(w);
        var now = view.TimeAt(view.Hours);
        var costs = new Dictionary<string, double>();
        var next = w;
        if (order.Animal is { } animal)
        {
            if (!land.Purchased || land.Enclosure is null) return LaneOutcome.Same(w);
            var animals = land.Animals.ToList();
            for (int i = 0; i < order.Count; i++)
            {
                if (rates.Animal(next, order.Land, animal, null) is not { } r || !CanPay(next, r.PriceItems, r.PriceCurrencies))
                    return LaneOutcome.Same(w);
                next = AddAnimal(next, land, animals, animal, r, now, costs);
            }
            land = Settle(next, order.Land, land with { Animals = animals });
        }
        else
        {
            if (order.Enclosure is { } enclosure)
            {
                if (!land.Purchased || land.Enclosure == enclosure) return LaneOutcome.Same(w);
                land = Settle(w, order.Land, land with
                {
                    Enclosure = enclosure, Maintenance = 1, AnimalTick = land.AnimalTick ?? now.AddMinutes(1),
                    Animals = land.Animals.Select(a => a with { Safety = 1 }).ToList(),
                });
            }
            else if (!land.Purchased) land = land with { Purchased = true };
            else return LaneOutcome.Same(w);
            next = w with { Bank = Spend(w.Bank, order.Items, 1, costs), Currencies = Spend(w.Currencies, order.Currencies, 1) };
        }
        next = next with { Pastures = next.Pastures.SetItem(order.Land, land) };
        return Paid(w, next, costs);
    }

    private static LaneOutcome Paid(WorldSnapshot w, WorldSnapshot next, Dictionary<string, double>? costs)
    {
        var changed = ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Currencies, WorldInput.Xp, WorldInput.Pastures);
        if (!ReferenceEquals(w.Toolbelts, next.Toolbelts)) changed = changed.Add(WorldInput.Toolbelts);
        return new LaneOutcome(next, changed) { Costs = costs };
    }

    internal static bool CanPay(WorldSnapshot w, IReadOnlyDictionary<string, double> items, IReadOnlyDictionary<string, double> currencies) =>
        items.All(kv => Value(w.Bank, kv.Key) + 1e-9 >= kv.Value) &&
        currencies.All(kv => Value(w.Currencies, kv.Key) + 1e-9 >= kv.Value);

    public WorldSnapshot Delay(WorldSnapshot world, TimeSpan by)
    {
        if (world.RanchClock is not { } c) return world;
        DateTime? D(DateTime? t) => t + by;
        var lands = world.Pastures;
        foreach (var (land, l) in world.Pastures)
            lands = lands.SetItem(land, l with
            {
                AnimalTick = D(l.AnimalTick),
                Animals = l.Animals.Select(a => a with { DiesAt = D(a.DiesAt), GrowsAt = D(a.GrowsAt), WantsPetsAt = D(a.WantsPetsAt) }).ToList(),
            });
        return world with
        {
            RanchClock = new RanchingClockSave(D(c.Maintenance), D(c.Food), D(c.Product), D(c.Treat)),
            Pastures = lands,
        };
    }

    /// <summary>
    /// The product tick now: per animal (hunger and safety above 0) each product × happiness × (1 + doubling), summed per
    /// item over every pasture and floored; XP × happiness, summed.
    /// </summary>
    internal RanchProduced Produce(WorldSnapshot w)
    {
        if (rates.RateKey(w) is not { } key) return CalculateProducts(w);
        var known = _preview.Value;
        if (known is not null && ReferenceEquals(known.Lands, w.Pastures) && known.Rates == key) return known.Tick;
        var tick = CalculateProducts(w);
        _preview.Value = new(w.Pastures, key, tick);
        return tick;
    }

    // One pasture timer can compete with many active actions before it fires.
    private sealed record Preview(ImmutableSortedDictionary<string, RanchingLandSave> Lands, string Rates, RanchProduced Tick);
    private readonly ThreadLocal<Preview?> _preview = new();

    private RanchProduced CalculateProducts(WorldSnapshot w)
    {
        var items = new Dictionary<string, double>(StringComparer.Ordinal);
        var tools = Tools(w);
        double xp = 0;
        foreach (var (land, l) in InOrder(w))
        {
            if (l.Enclosure is null) continue;
            foreach (var a in l.Animals)
            {
                if (rates.Animal(w, land, a.Animal, a.Variant) is not { } r) continue;
                foreach (var (weight, t) in r.Phases)
                {
                    double happy = Happiness(a, t.FlatHappiness);
                    if (tools is null) xp += weight * t.Xp * happy;
                    if (a.Hunger <= 0 || a.Safety <= 0) continue;
                    foreach (var (item, q) in t.Products)
                        items[item] = items.GetValueOrDefault(item) + weight * q * happy * (1 + t.Doubling);
                }
            }
        }
        var output = items.ToDictionary(kv => kv.Key, kv => Math.Floor(kv.Value + 1e-9), StringComparer.Ordinal);
        if (tools is null) return new RanchProduced(output, xp);

        // Roll the whole herd's products first. The game then adds each
        // positive product once, followed by one XP award per animal.
        tools.Spend("ActionGainItem", output.Values.Count(q => q > 0));
        foreach (var (land, l) in InOrder(w))
        {
            if (l.Enclosure is null) continue;
            foreach (var a in l.Animals)
            {
                if (rates.Animal(tools.Rates, land, a.Animal, a.Variant) is not { } r) continue;
                double award = 0;
                foreach (var (weight, t) in r.Phases) award += weight * t.Xp * Happiness(a, t.FlatHappiness);
                xp += award;
                if (award > 0) tools.Spend("GainExperience");
            }
        }
        return new RanchProduced(output, xp) { Toolbelt = tools.Changed };
    }

    /// <summary>UpdateHappiness: 0.3 hunger + 0.3 safety (1 from 0.75 up) + 0.4 satisfaction − 0.3 when sick + flat, at least 0.</summary>
    public static double Happiness(RanchingAnimalSave a, double flat) =>
        Math.Max(0, a.Hunger * 0.3 + (a.Safety >= 0.75 ? 1 : a.Safety) * 0.3 + a.Satisfaction * 0.4 - (a.Sick ? 0.3 : 0) + flat);

    /// <summary>UpdateSatisfaction for every animal of a pasture: fed, safe, treats given, petted, pack bonuses.</summary>
    private RanchingLandSave Settle(WorldSnapshot w, string land, RanchingLandSave l)
    {
        // Most animals in one enclosure are the same species. Count
        // only if a pack bonus is possible. Keep the two separate sums
        // in the game's order even for tiny fractional bonuses.
        Dictionary<string, int>? counts = null;
        List<RanchingAnimalSave>? animals = null;
        for (int i = 0; i < l.Animals.Count; i++)
        {
            var a = l.Animals[i];
            if (rates.Animal(w, land, a.Animal, a.Variant) is not { } r) continue;
            double s = (a.Hunger >= 0.5 ? 0.5 : 0) + (a.Safety >= 0.5 ? 0.4 : 0);
            double treats = 0;
            foreach (var t in r.Treats)
                if (a.TreatsGiven.Contains(t.Item)) treats += t.Satisfaction;
            s += treats;
            if (r.RequiresPets && !a.WantsPets) s += 0.04;
            if (r.Pack.Count > 0)
            {
                if (counts is null)
                {
                    counts = new(StringComparer.Ordinal);
                    foreach (var other in l.Animals) counts[other.Animal] = counts.GetValueOrDefault(other.Animal) + 1;
                }
                double pack = 0;
                foreach (var p in r.Pack)
                    if (counts[a.Animal] >= p.Count) pack += p.Satisfaction;
                s += pack;
            }
            if (s != a.Satisfaction) (animals ??= l.Animals.ToList())[i] = a with { Satisfaction = s };
        }
        return animals is null ? l : l with { Animals = animals };
    }

    private static (RanchingAnimalSave, ImmutableSortedDictionary<string, Flow>) Treat(RanchingAnimalSave a, RanchAnimal r,
        ImmutableSortedDictionary<string, Flow> bank, Dictionary<string, double>? costs)
    {
        var given = new List<string>();
        foreach (var t in r.Treats)
            if (Value(bank, t.Item) + 1e-9 >= t.Quantity)
            {
                bank = bank.SetItem(t.Item, new Flow(Value(bank, t.Item) - t.Quantity));
                if (costs is not null) costs[t.Item] = costs.GetValueOrDefault(t.Item) + t.Quantity;
                given.Add(t.Item);
            }
        return (a with { TreatsGiven = given }, bank);
    }

    /// <summary>The animal to buy in place of a dead <paramref name="animal"/>: auto-buy on, its price in hand; else null.</summary>
    private RanchAnimal? Rebuy(WorldSnapshot w, RanchingLandSave l, string animal)
    {
        if (!l.AutoBuy.Contains(animal) || rates.Animal(w, l.Land, animal, null) is not { } r) return null;
        return CanPay(w, r.PriceItems, r.PriceCurrencies) ? r : null;
    }

    private static ImmutableSortedDictionary<string, Flow> Spend(ImmutableSortedDictionary<string, Flow> map,
        IReadOnlyDictionary<string, double> cost, double times, Dictionary<string, double>? costs = null)
    {
        foreach (var (k, v) in cost)
            if (v > 0 && times > 0)
            {
                map = map.SetItem(k, new Flow(Math.Max(0, Value(map, k) - v * times)));
                if (costs is not null) costs[k] = costs.GetValueOrDefault(k) + v * times;
            }
        return map;
    }

    private static double Value(ImmutableSortedDictionary<string, Flow> map, string key) => map.TryGetValue(key, out var f) ? f.Value : 0;
}
