// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// The event loop's rate functions: a skill's activities (calculator rows) for the player a snapshot describes.
/// Rows depend on the snapshot only, so a changed snapshot (a level-up, an item) gives changed rates.
/// </summary>
public interface IWorldRates
{
    /// <summary>The skill entity of a calculator key, or null.</summary>
    string? SkillEntity(string skillKey);

    /// <summary>The skill's rows for the player in <paramref name="world"/>.</summary>
    IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey);

    /// <summary>Candidate methods for this animal at a projected journal level. Other animals may be omitted.</summary>
    IReadOnlyList<PlanRow> JournalRows(WorldSnapshot world, string animal, JournalEntry entry) =>
        Rows(world with { Journal = world.Journal.SetItem(animal, entry) }, WorldSims.Hunting);

    /// <summary>Rows with the original yields for sourcing an upgrade, even when its drop is watched.</summary>
    IWorldRates EquipmentSources => this;

    /// <summary>Supply fights measured without the prayers that need replenishment.</summary>
    IReadOnlyList<PlanRow> PrayerSupplies(WorldSnapshot world, string item, CancellationToken cancel = default) => [];

    /// <summary>Re-measure the current training setup as well as today's alternatives.</summary>
    IReadOnlyList<PlanRow> TrainingRows(WorldSnapshot world, string skillKey, string enemy, OptimizerCandidate current) => Rows(world, skillKey);

    /// <summary>Training rows with XP attributed to the same primary skill throughout a shared target.</summary>
    IReadOnlyList<PlanRow> SharedTraining(WorldSnapshot world, string primary, IReadOnlyList<string> pending,
        string? enemy, OptimizerCandidate? current) => Rows(world, WorldCombat.Key(primary)!);

    /// <summary>Fights searched for a particular combat task, including its style and hit threshold.</summary>
    IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target) => [];

    /// <summary>A cancellable search for a fight encountered while sampling future assignments.</summary>
    IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target, Action<string, int, int>? progress, CancellationToken cancel)
        => TaskRows(world, target);

    /// <summary>Alternative simulated methods also need to check the plan's item restrictions.</summary>
    PlanLists Lists => PlanLists.None;

    /// <summary>Specific activities, enemies or recipes chosen per item, using the Planner's source keys.</summary>
    IReadOnlyDictionary<string, string>? Sources => null;

    /// <summary>Observed actions and their actual costs are independent of the plan's item lists.</summary>
    IWorldRates SavedRates => this;

    /// <summary>Replay with the saved bonus, actual food stock and the active animal's trap and bait.</summary>
    IWorldRates ForObservation(string entity, HuntingActivity? hunting = null) => this;

    /// <summary>An Agility technique's level cap (1 when unknown).</summary>
    int TechniqueCap(string techniqueId);

    /// <summary>The calculator key of a skill entity (for the unlocks of a level a lane's XP reached), or null.</summary>
    string? SkillKey(string entity) => null;

    /// <summary>Every combat food, with the HP one eaten item is worth (what a fight's <see cref="PlanRow.Eats"/> eats).</summary>
    IReadOnlyList<PlanFood> Foods() => [];

    /// <summary>Upgrades, openables and shop purchases that give the item, checked against the player in <paramref name="world"/>.</summary>
    IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot world) => [];

    /// <summary>
    /// With the setup fixed between upgrades, which levels determine the supplier rows
    /// and recipe lists? Return null if these also depend on inventory, exact XP or other moving inputs.
    /// </summary>
    string? SupplyLevels(WorldSnapshot world) => null;

    /// <summary>
    /// Identical keys allow independent draws to share ordinary skill rows,
    /// raw enemy drops and recipes. Food choice, stock and payments still depend
    /// on the draw. Providers without this guarantee leave sharing disabled.
    /// </summary>
    (object Setup, string Levels)? SupplyKey(WorldSnapshot world) => null;
}

/// <summary>
/// Automatic shopping applies only to items spent by a fight. A skilling
/// row using the same item still has to get its own supplies normally.
/// </summary>
public sealed class FightShopping(PlanLists lists, Func<string, string> itemName)
{
    internal bool Covers(PlanRow row, string item) =>
        row.EnemyId is not null && item != PrayerRules.Points && !lists.Banned.Contains(item);

    internal PlanRecipe Order(string item) => WorldSources.Order(item, itemName(item));
}

/// <summary>
/// A choice constrains how a particular item is acquired. The same action
/// can still make other items, and its incidental output always counts.
/// </summary>
public static class WorldSources
{
    public const string Outside = "outside";

    public static PlanRecipe Order(string item, string name) =>
        new(Planner.BuySource, Outside, $"Get {name} outside the plan",
            new Dictionary<string, double> { [item] = 1 }, new Dictionary<string, double>(),
            new Dictionary<string, double>(), true, null, null, new Dictionary<string, double>());

    public static string Row(string skill, string id) => $"row:{skill}/{id}";
    public static string Enemy(string id) => WorldCombat.EnemyPrefix + id;

    public static bool AllowsSource(this IWorldRates rates, string item, string skill, PlanRow row) =>
        rates.Sources?.GetValueOrDefault(item) is not { } choice ||
        choice == (row.EnemyId is { } id ? Enemy(id) : Row(skill, row.RowId));

    public static IReadOnlyList<PlanRecipe> SelectedRecipes(this IWorldRates rates, string item, WorldSnapshot w)
    {
        if (rates.Sources?.GetValueOrDefault(item) is not { } choice) return rates.Recipes(item, w);
        if (choice.StartsWith("row:", StringComparison.Ordinal) || WorldCombat.EnemyOf(choice) is not null) return [];
        return [.. rates.Recipes(item, w).Where(r => r.Key == choice)];
    }
}

/// <summary>
/// <see cref="IWorldRates"/> over the planner's rates: rows for the snapshot's XP (and technique XP for Agility, as
/// the planner asks), with per-skill calculator options. What the equivalence gate runs both engines on.
/// </summary>
public sealed class PlanRatesWorld(IPlanRates rates, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? options = null,
    IEnumerable<string>? skillKeys = null) : IWorldRates
{
    private readonly Dictionary<string, string> _keyOf = (skillKeys ?? []).Select(k => (Key: k, Entity: rates.SkillEntity(k)))
        .Where(x => x.Entity is not null).GroupBy(x => x.Entity!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal);
    // The Planner simulates a fixed setup once. Reuse its fights across rollouts and level changes.
    private readonly Dictionary<string, IReadOnlyList<PlanRow>> _drops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<PlanRow>> _prayerDrops = new(StringComparer.Ordinal);
    private readonly Dictionary<(CombatTarget Target, string Enemies), IReadOnlyList<PlanRow>> _tasks = [];
    private static readonly IReadOnlySet<string> NoEnemies = new HashSet<string>();

    public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target) => TaskRows(target, null, default);

    public IReadOnlyList<PlanRow> TaskRows(CombatTarget target, Action<string, int, int>? progress, CancellationToken cancel)
    {
        // A replan can change the remaining amount without changing which loadouts qualify.
        // Redraws can recreate an equivalent set with a different object identity.
        var key = (target with { Need = 0, Enemies = NoEnemies }, string.Join("|", target.Enemies.Order(StringComparer.Ordinal)));
        return _tasks.TryGetValue(key, out var rows) ? rows : _tasks[key] = WorldCombat.TaskRows(rates, target, progress, cancel);
    }

    public string? SkillKey(string entity) => _keyOf.GetValueOrDefault(entity) ?? WorldCombat.Key(entity);

    public string? SkillEntity(string skillKey) => skillKey == ProductGoal.Inventory ? ProductGoal.BankEntity
        : rates.SkillEntity(skillKey) ?? WorldCombat.Entity(skillKey);

    public IReadOnlyList<PlanFood> Foods() => rates.Foods();

    public IReadOnlyList<PlanRow> PrayerSupplies(WorldSnapshot world, string item, CancellationToken cancel = default) =>
        PrayerDropRows(item, null, cancel);

    public IReadOnlyList<PlanRow> PrayerDropRows(string item, Action<string, int, int>? progress, CancellationToken cancel) =>
        _prayerDrops.TryGetValue(item, out var rows) ? rows :
            _prayerDrops[item] = WorldCombat.Fights(rates.PrayerSupplies(item, cancel, progress), item);

    public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot world) =>
        rates.Recipes(itemId, world.Xp.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal));

    public IReadOnlyList<PlanRow> DropRows(string item, Action<string, int, int>? progress, CancellationToken cancel) =>
        _drops.TryGetValue(item, out var rows) ? rows : _drops[item] = WorldCombat.DropRows(rates, item, progress, cancel);

    public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
    {
        if (WorldCombat.DropOf(skillKey) is { } item) return DropRows(item, null, default);
        if (WorldCombat.EnemyOf(skillKey) is { } enemy) return WorldCombat.EnemyRows(rates, enemy);
        // A task can only be searched through WorldGoal.Combat, with the proper restrictions.
        if (WorldCombat.IsTarget(skillKey)) return [];
        var xp = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (k, v) in world.Xp) xp[k] = v.Value;
        if (rates.SkillEntity(skillKey) is null && WorldCombat.Entity(skillKey) is { } combat) return WorldCombat.Rows(rates, combat, xp);
        if (skillKey == "agility")
            foreach (var (k, v) in world.Techniques) xp[k] = v.Value;
        return rates.Rows(skillKey, xp, options?.GetValueOrDefault(skillKey));
    }

    public int TechniqueCap(string techniqueId) => rates.Technique(techniqueId)?.Cap ?? 1;
}
