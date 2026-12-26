using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// <see cref="IWorldRates"/> over the planner's rates for any snapshot (EVENT_WORLD_MODEL Phase 6): a snapshot with a shop
/// purchase, other gear or another toolbelt gets rows computed for it. One planner rates context per snapshot
/// <em>shape</em> (everything but time, levels, bank, currencies, technique XP, plots and pastures), so moving along a plan
/// reuses the planner's per-level row cache, and only a what-if (an upgrade) builds a new one.
/// </summary>
internal sealed class WorldPlanRates(PlannerView planner, PlanRequestDto request, string? observedEntity = null,
    bool combatResupply = false, bool preferredBait = false, HuntingActivity? observedHunt = null) : IWorldRates
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Bait =
        new Dictionary<string, IReadOnlyDictionary<string, string>> { ["hunting"] = new Dictionary<string, string> { ["bait"] = "on" } };
    internal WorldTraining Training { get; } = planner.Training(request.Loadout);

    private sealed class Context(PlanRatesWorld rates)
    {
        public PlanRatesWorld Rates { get; } = rates;
        public ConcurrentDictionary<(string Levels, string Item), IReadOnlyList<PlanRecipe>> Recipes { get; } = new();
    }

    private readonly ConcurrentDictionary<string, Context> _byShape = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<WorldSnapshot, string> _shapes = new();
    private readonly ConditionalWeakTable<WorldSnapshot, string> _levels = new();
    private readonly Lazy<LazyHours> _units = new(() => new LazyHours(planner.Context(request).Rates.UnitHours));

    /// <summary>Prices at the solve's root, shared by task selection and upgrade detours.</summary>
    public IReadOnlyDictionary<string, double?> UnitHours => _units.Value;

    /// <summary>Rates contexts built so far (one per snapshot shape).</summary>
    public int Contexts => _byShape.Count;

    /// <summary>Discard what-if contexts and old statistics after a solve or save. Foods and technique caps use the root.</summary>
    internal void Retain(WorldSnapshot current)
    {
        Training.Progress = null;
        Training.Cancellation = default;
        string shape = _shapes.GetValue(current, RateShape);
        string? root = _first is null ? null : _shapes.GetValue(_first, RateShape);
        foreach (string key in _byShape.Keys)
            if (key != shape && key != root) _byShape.TryRemove(key, out _);
    }

    public string? SkillEntity(string skillKey) => skillKey == ProductGoal.Inventory ? ProductGoal.BankEntity
        : CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity ?? WorldCombat.Entity(skillKey);

    public string? SkillKey(string entity) => CalcView.SkillKeys.FirstOrDefault(s => s.Entity == entity).Key ?? WorldCombat.Key(entity);

    public IReadOnlyList<PlanFood> Foods() => For(null).Foods();

    public IReadOnlyList<PlanRow> PrayerSupplies(WorldSnapshot world, string item, CancellationToken cancel = default) =>
        For(world).PrayerSupplies(world, item, cancel.CanBeCanceled ? cancel : Training.Cancellation);

    // Sampled waits reach the same levels with different XP and inventory. Avoid rebuilding
    // and sorting a full XP dictionary for every ingredient. Costs still use the current bank.
    public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot world)
    {
        var context = ContextFor(world);
        return context.Recipes.GetOrAdd((SupplyLevels(world), itemId),
            static (key, state) => state.Rates.Recipes(key.Item, state.World), (context.Rates, World: world));
    }

    // Same dependency as PlannerView.Rates.Recipes. WorldSnapshot.Xp is sorted by entity.
    public string SupplyLevels(WorldSnapshot world) => _levels.GetValue(world, static w => string.Join('|', w.Xp.Select(p =>
        $"{p.Key}/{Melvor.Core.Saves.ExperienceTable.LevelFromXp(p.Value.Value)}")));

    public int TechniqueCap(string techniqueId) => For(null).TechniqueCap(techniqueId);

    public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
    {
        if (!WorldCombat.IsTraining(skillKey)) return For(world).Rows(world, skillKey);
        _first ??= world;
        return Training.Rows(world, WorldCombat.Entity(skillKey)!, Foods());
    }

    public IReadOnlyList<PlanRow> TrainingRows(WorldSnapshot world, string skillKey, string enemy, OptimizerCandidate current) =>
        Training.Rows(world, WorldCombat.Entity(skillKey)!, Foods(), enemy, current);

    public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target) => For(world).TaskRows(world, target);

    public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target, Action<string, int, int>? progress, CancellationToken cancel) =>
        For(world).TaskRows(target, progress, cancel);

    internal void PrepareTask(WorldSnapshot world, CombatTarget target, Action<string, int, int> progress, CancellationToken cancel) =>
        For(world).TaskRows(target, progress, cancel);

    public IWorldRates ForObservation(string entity, HuntingActivity? hunting = null) =>
        new WorldPlanRates(planner, request, entity, observedHunt: hunting);

    private WorldSnapshot? _first;

    private PlanRatesWorld For(WorldSnapshot? world) => ContextFor(world).Rates;

    private Context ContextFor(WorldSnapshot? world)
    {
        world ??= _first ?? throw new InvalidOperationException("No snapshot seen yet.");
        _first ??= world;
        string shape = _shapes.GetValue(world, RateShape);
        if (_byShape.TryGetValue(shape, out var cached)) return cached;
        string? bonus = observedEntity is null ? null : ObservedAurora.From(world, observedEntity)?.EventId;
        var options = observedHunt is not null
            ? new Dictionary<string, IReadOnlyDictionary<string, string>> { ["hunting"] = planner.ObservedHunting(observedHunt, world) }
            : preferredBait ? Bait : null;
        // Charge the food in either mode. A replay can spend only what is in the bank and
        // recalculates without the bonus on the last serving. A plan can also get supplies.
        var rates = new PlanRatesWorld(planner.RatesFor(world, request, bonus, combatResupply, fundFood: observedEntity is null || HasMeal(world)),
            options: options, skillKeys: CalcView.SkillKeys.Select(s => s.Key));
        return _byShape.GetOrAdd(shape, new Context(rates));
    }

    // A replay can cross the last meal. Only the presence of the selected
    // food affects its rates, not the exact quantity. Plans explicitly fund it.
    // Replaying a hunt can also replace a trap or lose bait as inventory changes.
    private string RateShape(WorldSnapshot world) =>
        observedHunt is not null ? world.Hash :
        HasMeal(world) ? Shape(world) + "|fed" : Shape(world);

    private bool HasMeal(WorldSnapshot world) =>
        observedEntity is not null && world.Food.TryGetValue(observedEntity, out var item) && world.Bank.GetValueOrDefault(item).Value >= 1;

    /// <summary>The snapshot without what a plan moves: two snapshots of one shape give the same rows at the same levels.</summary>
    public static string Shape(WorldSnapshot w) => (w with
    {
        Time = default,
        Xp = WorldSnapshot.Empty<Flow>(),
        Bank = WorldSnapshot.Empty<Flow>(),
        GuildTasks = WorldSnapshot.Empty<Melvor.Core.Progress.SavedMasteryTask>(),
        CombatProgress = WorldSnapshot.Empty<double>(),
        Currencies = WorldSnapshot.Empty<Flow>(),
        Techniques = WorldSnapshot.Empty<Flow>(),
        Plots = WorldSnapshot.Empty<Melvor.Core.Saves.FarmingPlotSave>(),
        Pastures = WorldSnapshot.Empty<Melvor.Core.Saves.RanchingLandSave>(),
        RanchClock = null,
    }).Hash;
}
