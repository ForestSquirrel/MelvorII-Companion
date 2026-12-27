// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

// A smaller stack has the same modifiers and spend chance. PassiveTools
// reads the remaining quantity from the current snapshot.
internal sealed class PassiveBelt
{
    private ImmutableSortedDictionary<string, ToolSlot>? _previous;

    private static bool SameItems(ImmutableSortedDictionary<string, ToolSlot> a, ImmutableSortedDictionary<string, ToolSlot> b) =>
        a.Count == b.Count && a.All(pair => b.GetValueOrDefault(pair.Key).Item == pair.Value.Item);

    public static bool OnlyStackChanges(WorldSnapshot a, WorldSnapshot b, string skill) =>
        a.Toolbelts.Count == b.Toolbelts.Count && a.Toolbelts.TryGetValue(skill, out var current) &&
        b.Toolbelts.TryGetValue(skill, out var old) && SameItems(current, old) &&
        a.Toolbelts.All(pair => pair.Key == skill || ReferenceEquals(pair.Value, b.Toolbelts.GetValueOrDefault(pair.Key)));

    public bool Changed(WorldSnapshot world, string skill)
    {
        var next = world.Toolbelts.GetValueOrDefault(skill);
        var old = _previous;
        if (ReferenceEquals(old, next)) return false;
        _previous = next;
        return next is null || old is null || !SameItems(next, old);
    }
}

/// <summary>
/// The farming rate function over the calculators: a recipe's cycle on a plot for the player in a snapshot (modifiers,
/// flowers the snapshot grows, the plot's watering, the compost given), plus the recipe's automation costs (wine) and
/// whether its automation requirements (Farmhand purchases) are met.
/// </summary>
internal sealed class WorldFarmRates(Lookups lk, CalcView calc, GuildProgress? progress = null) : IFarmRates
{
    // FarmRecipe reads watering on this plot and flower bonuses across all
    // plots. Crop timers and product counts vary on every sampled route.
    // Neither changes the rates. Preserve the order and multiplicity of
    // flowers used by Farming.FlowersFromSave.
    private readonly HashSet<string> _flowers = Farming.Flowers(lk.Data).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<ImmutableSortedDictionary<string, FarmingPlotSave>, string> _bonuses = new();
    private readonly RateCache<FarmCycle?> _cycles = new();
    private readonly RateCache<GrainBatch?> _mill = new();
    private readonly RateCache<IReadOnlyList<ToolUse>> _uses = new();
    private readonly ThreadLocal<WorldSnapshot?> _lastPlayer = new();

    public string Skill => Farming.Entity;

    // FarmRecipe and tool preservation read equipped items, never the number
    // left. Varying the rate key on each charge rebuilds every modifier for
    // every crop. Only normalize the key. Spend from the real snapshot.
    private WorldSnapshot RateInputs(WorldSnapshot world)
    {
        if (progress is not null) world = progress.ForRates(world);
        if (_lastPlayer.Value is { } last)
        {
            if (ReferenceEquals(world, last)) return last;
            if (!ReferenceEquals(world.Toolbelts, last.Toolbelts) && PassiveBelt.OnlyStackChanges(world, last, Skill))
                world = world with { Toolbelts = last.Toolbelts };
            if (DeclaredInputs.SamePlayer(world, last)) return last;
        }
        return _lastPlayer.Value = world;
    }

    public IReadOnlyList<ToolUse> Tools(WorldSnapshot w, string recipe) =>
        _uses.GetOrAdd(RateInputs(w), recipe, DeclaredInputs.Player,
            () => ToolbeltUse.For(lk.Data, calc.Modifiers(w), Skill, w.ToolbeltOf(Skill), lk.Data.Get("FarmingRecipe", recipe)));

    public GrainBatch? Mill(WorldSnapshot world, string recipe) =>
        _mill.GetOrAdd(RateInputs(world), recipe, DeclaredInputs.Player, () => lk.Data.Get("GrainMillRecipe", recipe) is { } r
            ? Farming.Mill(r, calc.Modifiers(world)) : null);

    private string Bonuses(WorldSnapshot world) =>
        _bonuses.GetValue(world.Plots, plots => string.Join('|', plots.Values
            .Where(s => s.State is FarmingPlotSave.ProvidingBonus or FarmingPlotSave.Growing &&
                s.Recipe is not null && _flowers.Contains(s.Recipe))
            .Select(s => $"{s.State}:{s.Recipe}")));

    public FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost)
    {
        bool water = world.Plots.TryGetValue(plot, out var p) && p.Watered;
        return _cycles.GetOrAdd(RateInputs(world), $"farm:{recipe}|{compost}|{water}|{Bonuses(world)}", DeclaredInputs.Player,
            () => Compute(world, recipe, compost, water));
    }

    // One forecast, with charge consumption but no changes of loadout.
    // A pet plan can check thousands of plots before the next level change.
    public IFarmRates ForTraining() => new TrainingRates(this);

    private sealed class TrainingRates(WorldFarmRates source) : IFarmRates
    {
        private readonly Dictionary<(int, string, string?, bool, string), FarmCycle?> _crops = [];
        private readonly Dictionary<(int, int, string), GrainBatch?> _batches = [];
        public string Skill => source.Skill;
        private readonly PassiveBelt _belt = new();
        private readonly Dictionary<(int, string), IReadOnlyList<ToolUse>> _uses = [];

        private string? _rank;

        private int Level(WorldSnapshot w)
        {
            string? rank = w.Guild.GetValueOrDefault(Skill)?.RankMin;
            if (_belt.Changed(w, Skill) || _rank != rank)
            {
                _rank = rank;
                _crops.Clear();
                _batches.Clear();
                _uses.Clear();
            }
            return ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(Skill).Value);
        }

        public IReadOnlyList<ToolUse> Tools(WorldSnapshot w, string recipe)
        {
            var key = (Level(w), recipe);
            if (!_uses.TryGetValue(key, out var tools)) _uses[key] = tools = source.Tools(w, recipe);
            return tools;
        }

        public FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost)
        {
            var key = (Level(world), recipe, compost, world.Plots[plot].Watered, source.Bonuses(world));
            if (!_crops.TryGetValue(key, out var value)) _crops[key] = value = source.Cycle(world, plot, recipe, compost);
            return value;
        }

        public GrainBatch? Mill(WorldSnapshot world, string recipe)
        {
            var key = (Level(world), ExperienceTable.SkillLevel(world.Xp.GetValueOrDefault(Ranching.Entity).Value), recipe);
            if (!_batches.TryGetValue(key, out var value)) _batches[key] = value = source.Mill(world, recipe);
            return value;
        }
    }

    private FarmCycle? Compute(WorldSnapshot world, string recipe, string? compost, bool water)
    {
        if (calc.FarmRecipe(world, recipe, compost, water) is not var (r, state) || lk.Data.Get("FarmingRecipe", recipe) is not { } obj) return null;
        var j = obj.Json;
        bool automatable = !j.TryGetProperty("AutomationRequirements", out var req) || req.ValueKind != JsonValueKind.Array
            || state?.AllMet(req) == true;
        bool freeWatering = j.TryGetProperty("FreeAutoWateringRequirements", out var waterReq) &&
            waterReq.ValueKind == JsonValueKind.Array && state?.AllMet(waterReq) == true;
        return FarmCycle.From(r, automatable, freeWatering);
    }
}

/// <summary>
/// The Ranching rate function over the Ranching calculator, with the player's modifiers in the snapshot. Enclosure
/// upgrades' own modifiers are not applied (the calculator does not either).
/// </summary>
internal sealed class WorldRanchRates(Lookups lk, CalcView calc) : IRanchRates
{
    // An animal's values read only the player's modifiers: cached by those inputs, so the lane's own changes (bank,
    // XP within a level, pastures, the clock) reuse them.
    private readonly ConcurrentDictionary<(string Player, string Animal, string? Variant), RanchAnimal?> _animals = new();
    private readonly ConcurrentDictionary<string, (double FoodHours, double MaintenanceHours, double Skip)> _clock = new(StringComparer.Ordinal);

    private readonly RateCache<IReadOnlyList<ToolUse>> _uses = new();
    private readonly Lazy<Dictionary<string, int>> _order = new(() =>
        MasteryView.Ids(lk.Data.Get(GameData.EntityConfigType, Ranching.Entity)!, "Land")
            .Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, StringComparer.Ordinal));

    public string Skill => Ranching.Entity;
    private sealed record Player(WorldSnapshot World, string Key);
    private readonly ThreadLocal<Player?> _lastPlayer = new();
    public string RateKey(WorldSnapshot w)
    {
        var previous = _lastPlayer.Value;
        if (ReferenceEquals(previous?.World, w)) return previous.Key;
        var key = previous is not null && DeclaredInputs.SamePlayer(w, previous.World)
            ? previous.Key : DeclaredInputs.PlayerKey(w);
        _lastPlayer.Value = new(w, key);
        return key;
    }
    public int LandPriority(string id) => _order.Value.GetValueOrDefault(id, int.MaxValue);
    public IReadOnlyList<ToolUse> Tools(WorldSnapshot w) =>
        _uses.GetOrAdd(w, "ranch:tools", DeclaredInputs.Player,
            () => ToolbeltUse.For(lk.Data, calc.Modifiers(w), Skill, w.ToolbeltOf(Skill), null));
    public EnclosureRepair? Repair(RanchingLandSave land) => WorldHerd.Repair(lk, land);

    // Pastures and the Grain Mill can level their respective skills.
    // Avoid recomputing a character key for every animal and feed tick.
    // A new save always gets a fresh cache.
    public IRanchRates ForHerdForecast() => new HerdRates(this);

    private sealed class HerdRates(WorldRanchRates source) : IRanchRates
    {
        private readonly Dictionary<((int, int) Levels, string Animal, string? Variant), RanchAnimal?> _variants = [];
        private readonly Dictionary<(int, int), (double FoodHours, double MaintenanceHours, double Skip)> _timers = [];
        public string Skill => source.Skill;
        private readonly Dictionary<(int, int), IReadOnlyList<ToolUse>> _uses = [];
        private readonly PassiveBelt _belt = new();
        public int LandPriority(string id) => source.LandPriority(id);
        public EnclosureRepair? Repair(RanchingLandSave land) => source.Repair(land);

        private (int, int) Levels(WorldSnapshot w)
        {
            if (_belt.Changed(w, Skill))
            {
                _variants.Clear();
                _timers.Clear();
                _uses.Clear();
            }
            return (ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(Skill).Value),
                ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(Farming.Entity).Value));
        }

        public IReadOnlyList<ToolUse> Tools(WorldSnapshot w)
        {
            var levels = Levels(w);
            if (!_uses.TryGetValue(levels, out var value)) _uses[levels] = value = source.Tools(w);
            return value;
        }

        public RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant)
        {
            var key = (Levels(world), animal, variant);
            if (!_variants.TryGetValue(key, out var value)) _variants[key] = value = source.Animal(world, land, animal, variant);
            return value;
        }

        private (double FoodHours, double MaintenanceHours, double Skip) Clock(WorldSnapshot w)
        {
            var levels = Levels(w);
            if (!_timers.TryGetValue(levels, out var value)) _timers[levels] = value = source.Clock(w);
            return value;
        }

        public double FoodHours(WorldSnapshot world) => Clock(world).FoodHours;
        public double MaintenanceHours(WorldSnapshot world) => Clock(world).MaintenanceHours;
        public double MaintenanceSkip(WorldSnapshot world, string land) => Clock(world).Skip;
    }

    public RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant) =>
        _animals.GetOrAdd((RateKey(world), animal, variant), static (key, ctx) =>
            ctx.lk.Data.Get("RanchingAnimal", key.Animal) is { } obj
                ? Ranching.LaneAnimal(ctx.lk.Data, obj, ctx.calc.Modifiers(ctx.world), key.Variant) : null, (lk, calc, world));

    private (double FoodHours, double MaintenanceHours, double Skip) Clock(WorldSnapshot world) =>
        _clock.GetOrAdd(RateKey(world), static (_, ctx) => Ranching.Clock(ctx.calc.Modifiers(ctx.world)), (calc, world));

    public double FoodHours(WorldSnapshot world) => Clock(world).FoodHours;

    public double MaintenanceHours(WorldSnapshot world) => Clock(world).MaintenanceHours;

    public double MaintenanceSkip(WorldSnapshot world, string land) => Clock(world).Skip;
}
