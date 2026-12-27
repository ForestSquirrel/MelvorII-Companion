// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// A planner context per setup (equipment, purchases, bonuses and assignments).
/// Within it, reuse a skill's table only at matching levels and unlocks. Build fresh
/// modifiers and combat inputs from the projected snapshot on a miss.
/// </summary>
internal sealed class WorldPlanRates(PlannerView planner, PlanRequestDto request, string? observedEntity = null,
    bool combatResupply = false, bool preferredBait = false, HuntingActivity? observedHunt = null, TrainingSelection? trainingAt = null) : IWorldRates
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Bait =
        new Dictionary<string, IReadOnlyDictionary<string, string>> { ["hunting"] = new Dictionary<string, string> { ["bait"] = "on" } };
    internal WorldTraining Training { get; } = planner.Training(request.Loadout, request.ItemLists(), trainingAt);
    public PlanLists Lists => Training.Lists;
    public IReadOnlyDictionary<string, string>? Sources { get; init; }
    internal WorldPrices? Prices { get; init; }
    private LazyHours? _replacement;
    internal IReadOnlyDictionary<string, double?> ReplacementHours => Prices is null ? UnitHours
        : _replacement ??= new LazyHours(id => Prices.Hours(id, Training.Cancellation));
    internal WorldGoldDto? Gold(WorldRun? run) => run is null ? null : Prices?.Report(run, Training.Cancellation);
    internal IReadOnlyDictionary<string, string>? Hunting { get; init; }
    internal bool CompareTraps => Hunting?.GetValueOrDefault("compareTraps") == "on";
    internal bool MayShop => !request.FightSupplies || Sources?.Values.Contains(Planner.BuySource) == true;
    internal bool GetOutside(string item) => Sources?.GetValueOrDefault(item) == Planner.BuySource;
    internal Action<string, int, int>? LootProgress { get; set; }
    internal bool SearchLoot { get; } = request.AlwaysBestLoadout || request.LootEnemies is { Count: > 0 } ||
        request.Goals.Any(g => g.BestLoadout is { Count: > 0 });

    // From scratch sets aside starting supplies. Owned gear can still be
    // selected. Both balances already exclude the protected bank copies.
    internal sealed record FightStock(WorldSnapshot Owned, WorldSnapshot Supplies);
    internal FightStock? SetAside { get; set; }
    internal GuildProgress? GuildProgress
    {
        get => Training.GuildProgress;
        set => Training.GuildProgress = value;
    }

    internal void OnSave(WorldSnapshot world, WorldSnapshot? full = null)
    {
        SetAside = full is null ? null : new(full, world);
        Training.OnSave(world);
        _actual?.OnSave(world);
        if (!_usedFights && !SearchLoot) return;
        // A new save can change owned gear and available combat supplies.
        // Exact gear/assignment matches still use the host's fight cache.
        _byShape.Clear();
        _first = world;
    }

    // Filter the original yields, before a watched drop is stripped out for sampling.
    // Reuse the filtered table across rollouts. Fights produce incidental loot, so
    // only their costs, explicit drop targets and selected food are restricted.
    private readonly ConditionalWeakTable<IReadOnlyList<PlanRow>, List<PlanRow>> _allowed = new();

    private IReadOnlyList<PlanRow> Allowed(IReadOnlyList<PlanRow> rows) =>
        Lists.Banned.Count == 0 && (Hunting is null || rows.FirstOrDefault()?.Hunt is null)
            ? rows : _allowed.GetValue(rows, Filter);

    private List<PlanRow> Filter(IReadOnlyList<PlanRow> rows)
    {
        var kept = new List<PlanRow>(rows.Count);
        foreach (var row in rows)
        {
            if (row.EnemyId is null ? Lists.Bans(row) : Lists.Banned.Overlaps(row.Costs.Keys)) continue;
            if (row.Meal?.Item is { } meal && Lists.Banned.Contains(meal)) continue;
            if (Hunting is not null && row.Hunt is { } hunt)
            {
                kept.Add(row with { Name = $"{row.Name} · {hunt.Name}" });
                continue;
            }
            // Keep the measured HP demand even if the simulator used an excluded
            // food. The event loop must find a replacement or block the fight.
            kept.Add(row.Eats is { Food: { } food } need && Lists.Banned.Contains(food)
                ? row with { Eats = need with { Food = null, FoodItemHp = 0 } } : row);
        }
        return kept;
    }

    private sealed class Context(PlanRatesWorld rates, string startingLevels)
    {
        public PlanRatesWorld Rates { get; } = rates;
        public ConcurrentDictionary<PlanLevelInputs.Key, IReadOnlyList<PlanRow>> Activities { get; } = new();
        public ConcurrentDictionary<(PlanLevelInputs.Key Levels, string Traps), HuntTable> Hunts { get; } = new();
        private readonly ConcurrentDictionary<string, PlanRatesWorld> _projections = new(StringComparer.Ordinal);

        // A calculator's modifiers and combat inputs are built with the snapshot. Its XP argument
        // alone can update row unlocks but cannot rebuild those modifiers.
        public PlanRatesWorld At(WorldPlanRates owner, WorldSnapshot world)
        {
            string levels = owner.Inputs(world).Base;
            return levels == startingLevels ? Rates :
                _projections.GetOrAdd(levels, static (_, s) => s.Owner.Create(s.World), (Owner: owner, World: world));
        }
        public void DiscardProjections() => _projections.Clear();
        public ConcurrentDictionary<(string Levels, string Item), IReadOnlyList<PlanRecipe>> Recipes { get; } = new();
    }

    private readonly ConcurrentDictionary<string, IReadOnlyList<PlanRecipe>> _outside = new(StringComparer.Ordinal);
    // Within a fixed setup, one animal's journal level changes only
    // that animal's rows. Keep the methods together, including variants
    // with an empty toolbelt. Guild tasks still see the full snapshot.
    private sealed class HuntTable
    {
        private readonly Dictionary<string, IReadOnlyList<PlanRow>> _tables = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Animal, bool Discovered, int Level), IReadOnlyList<PlanRow>> _animals = [];
        private string[]? _ids;
        private readonly Dictionary<(string Animal, string? Variant), int> _order = [];

        public IReadOnlyList<PlanRow>? Known(string animal, JournalEntry entry)
        {
            lock (_tables)
                return _animals.GetValueOrDefault((animal, entry.Discovered, MoreProgressReader.JournalLevel(entry.Xp.Value)));
        }

        public IReadOnlyList<PlanRow> Rows(WorldPlanRates owner, WorldSnapshot w, string journal)
        {
            lock (_tables)
            {
                if (_tables.TryGetValue(journal, out var cached)) return cached;
                (string, bool, int) Key(string id)
                {
                    var entry = w.Journal.GetValueOrDefault(id, new JournalEntry(true, default));
                    return (id, entry.Discovered, MoreProgressReader.JournalLevel(entry.Xp.Value));
                }
                var changed = _ids?.Where(id => !_animals.ContainsKey(Key(id))).ToHashSet(StringComparer.Ordinal);
                if (changed is not { Count: 0 })
                {
                    var rows = owner.Create(w, changed).Rows(w, "hunting");
                    _ids ??= rows.Select(r => r.RowId).Distinct(StringComparer.Ordinal).ToArray();
                    // The calculator returns each trap tier and toolbelt
                    // setup in turn. Keep that order for ties after filtering.
                    foreach (var row in rows) _order.TryAdd((row.RowId, row.Variant), _order.Count);
                    foreach (var group in rows.GroupBy(r => r.RowId))
                        _animals[Key(group.Key)] = owner.Allowed(group.ToArray());
                }
                return _tables[journal] = _ids!.SelectMany(id => _animals[Key(id)])
                    .OrderBy(row => _order[(row.RowId, row.Variant)]).ToArray();
            }
        }
    }

    private readonly ConcurrentDictionary<string, Context> _byShape = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<WorldSnapshot, string> _shapes = new();
    private sealed record LastLevels(WorldSnapshot World, string Traps, string Base, string Journal, string Key);
    private readonly ThreadLocal<LastLevels?> _levels = new();
    private readonly Lazy<LazyHours> _units = new(() => new LazyHours(planner.Context(request).Rates.UnitHours));

    /// <summary>Prices at the solve's root, shared by task selection and upgrade detours.</summary>
    public IReadOnlyDictionary<string, double?> UnitHours => _units.Value;

    /// <summary>Rates contexts built so far (one per snapshot shape).</summary>
    public int Contexts => _byShape.Count;

    /// <summary>Discard what-if contexts and old statistics after a solve or save. Foods and technique caps use the root.</summary>
    internal void Retain(WorldSnapshot current)
    {
        _actual?.Retain(current);
        LootProgress = null;
        Training.Progress = null;
        Training.Cancellation = default;
        string shape = RateShape(current);
        string? root = _first is null ? null : RateShape(_first);
        foreach (var (key, context) in _byShape)
            if (key != shape && key != root) _byShape.TryRemove(key, out _);
            else context.DiscardProjections(); // Keep the tables without retaining every sampled bank.
    }

    public string? SkillEntity(string skillKey) => skillKey == ProductGoal.Inventory ? ProductGoal.BankEntity
        : CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity ?? WorldCombat.Entity(skillKey);

    public string? SkillKey(string entity) => CalcView.SkillKeys.FirstOrDefault(s => s.Entity == entity).Key ?? WorldCombat.Key(entity);

    public IReadOnlyList<PlanFood> Foods()
    {
        var rates = For(null);
        IReadOnlyList<PlanFood> foods;
        lock (rates) foods = rates.Foods();
        return Lists.Banned.Count == 0 ? foods : [.. foods.Where(f => !Lists.Banned.Contains(f.ItemId))];
    }

    // Recheck the snapshot's combat levels and gear. A new save may also change the inventory.
    private bool _usedFights;
    private PlanRatesWorld Fights(WorldSnapshot world)
    {
        _usedFights = true;
        return ContextFor(world).At(this, world);
    }

    public IReadOnlyList<PlanRow> PrayerSupplies(WorldSnapshot world, string item, CancellationToken cancel = default)
    {
        if (Lists.Banned.Contains(item) || !planner.CanDrop(item)) return [];
        var rates = Fights(world);
        lock (rates) return Allowed(rates.PrayerDropRows(item, LootProgress, cancel.CanBeCanceled ? cancel : Training.Cancellation));
    }

    // Sampled waits reach the same levels with different XP and inventory. Avoid rebuilding
    // and sorting a full XP dictionary for every ingredient. Costs still use the current bank.
    public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot world)
    {
        if (Lists.Banned.Contains(itemId)) return [];
        // An outside order is independent of levels, stock and equipment.
        // No source overrides are applied to SavedRates or observation.
        if (GetOutside(itemId))
        {
            _first ??= world;
            return _outside.GetOrAdd(itemId, static (item, host) =>
                [WorldSources.Order(item, host.ItemRef(item).Name)], planner);
        }
        var context = ContextFor(world);
        return context.Recipes.GetOrAdd((SupplyLevels(world), itemId), static (key, state) =>
        {
            // The planner's per-setup recipe and row tables are mutable.
            // Serialize cache misses, leaving sampled hits independent.
            IReadOnlyList<PlanRecipe> recipes;
            lock (state.Rates) recipes = state.Rates.Recipes(key.Item, state.World);
            return state.Banned.Count == 0 ? recipes : [.. recipes.Where(r => !state.Banned.Overlaps(r.Costs.Keys))];
        }, (context.Rates, World: world, Lists.Banned));
    }

    // Keep supplier offers, projected calculators and Hunting rows in
    // agreement when a previous activity uses or makes the last trap.
    public string SupplyLevels(WorldSnapshot world) => Inputs(world).Key;

    private LastLevels Inputs(WorldSnapshot world)
    {
        var last = _levels.Value;
        if (last is not null && ReferenceEquals(last.World, world)) return last;
        string traps = CompareTraps ? "" : last is not null && ReferenceEquals(last.World.Bank, world.Bank)
            ? last.Traps : planner.TrapStock(world, Hunting);
        if (last is not null && last.Traps == traps && ReferenceEquals(last.World.Journal, world.Journal)
            && (ReferenceEquals(last.World.Xp, world.Xp) ||
            DeclaredInputs.SameLevels(last.World, world)))
            return _levels.Value = last with { World = world };
        // WorldSnapshot.Xp is sorted by entity.
        string key = string.Join('|', world.Xp.Select(p => $"{p.Key}/{ExperienceTable.SkillLevel(p.Value.Value)}"));
        var journal = JournalLevels(world.Journal);
        key += "|traps:" + traps;
        return _levels.Value = new(world, traps, key, journal, key + "|journal:" + journal);
    }

    public (object Setup, string Levels)? SupplyKey(WorldSnapshot world) =>
        SearchLoot || observedEntity is not null ? null : (ContextFor(world), SupplyLevels(world));

    public int TechniqueCap(string techniqueId) => For(null).TechniqueCap(techniqueId);

    public IReadOnlyList<PlanRow> JournalRows(WorldSnapshot world, string animal, JournalEntry entry)
    {
        // Only this animal's journal is changing. Look it up before
        // allocating a snapshot and indexing the entire projected table.
        if (observedHunt is null && ContextFor(world).Hunts.TryGetValue(
            (planner.LevelInputs.For(world, WorldSims.Hunting), Inputs(world).Traps), out var table) &&
            table.Known(animal, entry) is { } rows) return rows;
        return Rows(world with { Journal = world.Journal.SetItem(animal, entry) }, WorldSims.Hunting);
    }

    public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
    {
        if (skillKey == ProductGoal.Inventory)
        {
            _first ??= world;
            return [];
        }
        if (WorldCombat.DropOf(skillKey) is { } drop)
        {
            if (Lists.Banned.Contains(drop) || !planner.CanDrop(drop)) return [];
            // The projected planner owns mutable enemy, area and row tables.
            // Draws at other levels can use their own tables independently.
            var rates = Fights(world);
            lock (rates) return Allowed(rates.DropRows(drop, LootProgress, Training.Cancellation));
        }
        if (WorldCombat.IsTarget(skillKey))
        {
            var rates = Fights(world);
            lock (rates) return Allowed(rates.Rows(world, skillKey));
        }
        if (!WorldCombat.IsTraining(skillKey))
        {
            var context = ContextFor(world);
            if (skillKey == "agility")
            {
                // Technique levels can change within one Agility level. Its own calculator
                // already keys by skill and technique levels.
                var rates = context.At(this, world);
                lock (rates) return Allowed(rates.Rows(world, skillKey));
            }
            var levels = planner.LevelInputs.For(world, skillKey);
            if (skillKey == "hunting")
            {
                var inputs = Inputs(world);
                return context.Hunts.GetOrAdd((levels, inputs.Traps), static _ => new()).Rows(this, world, inputs.Journal);
            }
            return context.Activities.GetOrAdd(levels, static (key, s) =>
            {
                var rates = s.Context.At(s.Owner, s.World);
                lock (rates) return s.Owner.Allowed(rates.Rows(s.World, key.Skill));
            }, (Owner: this, Context: context, World: world));
        }
        _first ??= world;
        return Allowed(Training.Rows(world, WorldCombat.Entity(skillKey)!, For(null).Foods()));
    }

    public IReadOnlyList<PlanRow> TrainingRows(WorldSnapshot world, string skillKey, string enemy, OptimizerCandidate current) =>
        Allowed(Training.Rows(world, WorldCombat.Entity(skillKey)!, For(null).Foods(), enemy, current));

    public IReadOnlyList<PlanRow> SharedTraining(WorldSnapshot world, string primary, IReadOnlyList<string> pending,
        string? enemy, OptimizerCandidate? current)
    {
        _first ??= world;
        return Allowed(Training.SharedRows(world, primary, pending, For(null).Foods(), enemy, current));
    }

    public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target) => Allowed(Fights(world).TaskRows(world, target));

    public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target, Action<string, int, int>? progress, CancellationToken cancel) =>
        Allowed(Fights(world).TaskRows(target, progress, cancel));

    internal void PrepareTask(WorldSnapshot world, CombatTarget target, Action<string, int, int> progress, CancellationToken cancel) =>
        Fights(world).TaskRows(target, progress, cancel);

    // A banned row can still be the activity the player actually ran.
    private WorldPlanRates? _actual;
    public IWorldRates SavedRates => !SearchLoot && Lists.Banned.Count == 0 && Lists.Free.Count == 0 && Sources is null && Hunting is null ? this :
        _actual ??= new WorldPlanRates(planner, ObservedSettings());

    private PlanRequestDto ObservedSettings() =>
        request with { Goals = [], Whitelist = null, Blacklist = null, AlwaysBestLoadout = false, LootEnemies = null };

    public IWorldRates ForObservation(string entity, HuntingActivity? hunting = null) =>
        new WorldPlanRates(planner, ObservedSettings(), entity, observedHunt: hunting);

    private WorldSnapshot? _first;

    private PlanRatesWorld For(WorldSnapshot? world) => ContextFor(world).Rates;

    private Context ContextFor(WorldSnapshot? world)
    {
        world ??= _first ?? throw new InvalidOperationException("No snapshot seen yet.");
        _first ??= world;
        string shape = RateShape(world);
        if (_byShape.TryGetValue(shape, out var cached)) return cached;
        return _byShape.GetOrAdd(shape, new Context(Create(world), Inputs(world).Base));
    }

    private PlanRatesWorld Create(WorldSnapshot world, IReadOnlySet<string>? animals = null)
    {
        string? bonus = observedEntity is null ? null : ObservedAurora.From(world, observedEntity)?.EventId;
        var options = observedHunt is not null
            ? new Dictionary<string, IReadOnlyDictionary<string, string>> { ["hunting"] = planner.ObservedHunting(observedHunt, world) }
            : Hunting is not null ? new Dictionary<string, IReadOnlyDictionary<string, string>> { ["hunting"] = Hunting }
            : preferredBait ? Bait : null;
        // Charge the food in either mode. A replay can spend only what is in the bank and
        // recalculates without the bonus on the last serving. A plan can also get supplies.
        return new PlanRatesWorld(planner.RatesFor(world, request, bonus, combatResupply,
            fundFood: observedEntity is null || HasMeal(world), itemsInPlan: Lists, sources: Sources, fightStock: SetAside, animals: animals),
            options: options, skillKeys: CalcView.SkillKeys.Select(s => s.Key));
    }

    // A replay can cross the last meal. Only the presence of the selected
    // food affects its rates, not the exact quantity. Plans explicitly fund it.
    // Replaying a hunt can also replace a trap or lose bait as inventory changes.
    private sealed record LastShape(WorldSnapshot World, WorldSnapshot Fixed, string Hash);
    private readonly ThreadLocal<LastShape?> _lastShape = new();

    private string RateShape(WorldSnapshot world)
    {
        if (observedHunt is not null) return world.Hash;
        // A supplier can visit hundreds of different bank balances with
        // the same setup. Still check a replay's last meal every time.
        var last = _lastShape.Value;
        if (last is null || !ReferenceEquals(last.World, world))
        {
            var setup = FixedInputs(GuildProgress?.ForRates(world) ?? world);
            string hash;
            if (last is not null && setup.SharesSections(last.Fixed)) hash = last.Hash;
            else if (!_shapes.TryGetValue(world, out hash!))
            {
                hash = setup.Hash;
                _shapes.AddOrUpdate(world, hash);
            }
            _lastShape.Value = last = new(world, setup, hash);
        }
        return HasMeal(world) ? last.Hash + "|fed" : last.Hash;
    }

    private bool HasMeal(WorldSnapshot world) =>
        observedEntity is not null && world.Food.TryGetValue(observedEntity, out var item) && world.Bank.GetValueOrDefault(item).Value >= 1;

    // Journal XP and its earning rate can change on each catch. A
    // calculator only needs discovery and the current level per animal.
    private static readonly ConditionalWeakTable<ImmutableSortedDictionary<string, JournalEntry>, string> Journals = new();
    private static string JournalLevels(ImmutableSortedDictionary<string, JournalEntry> journal) =>
        Journals.GetValue(journal, static source => string.Join('|', source.Select(pair =>
            $"{pair.Key}/{(pair.Value.Discovered ? 1 : 0)}/{MoreProgressReader.JournalLevel(pair.Value.Xp.Value)}")));

    /// <summary>The snapshot without what a plan moves: two snapshots of one shape give the same rows at the same levels.</summary>
    public static string Shape(WorldSnapshot w) => FixedInputs(w).Hash;

    private static WorldSnapshot FixedInputs(WorldSnapshot w) => w with
    {
        Time = default,
        Xp = WorldSnapshot.Empty<Flow>(),
        Bank = WorldSnapshot.Empty<Flow>(),
        GuildTasks = WorldSnapshot.Empty<Melvor.Core.Progress.SavedMasteryTask>(),
        CombatProgress = WorldSnapshot.Empty<double>(),
        Currencies = WorldSnapshot.Empty<Flow>(),
        Techniques = WorldSnapshot.Empty<Flow>(),
        Journal = WorldSnapshot.Empty<JournalEntry>(),
        Plots = WorldSnapshot.Empty<Melvor.Core.Saves.FarmingPlotSave>(),
        GrainMill = null,
        Pastures = WorldSnapshot.Empty<Melvor.Core.Saves.RanchingLandSave>(),
        RanchClock = null,
    };
}
