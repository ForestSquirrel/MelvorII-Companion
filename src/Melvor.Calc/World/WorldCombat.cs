// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Data;

namespace Melvor.Calc.World;

/// <summary>Outcomes of the full simulated clears for this loadout. Time is the boss's own interval.</summary>
public sealed record BossDeadline(string GoalId, int TimeMs, int InTime, double? TargetChance);
public sealed record DungeonStep(string Id, string Boss, int Samples, IReadOnlyList<BossDeadline> Deadlines)
{
    internal static DungeonStep? For(PlanRow row, WorldGoal goal, IReadOnlyDictionary<string, double>? advances)
    {
        if (row.FightConfig?.Dungeon is not { } rates || row.EnemyId is not { } boss) return null;
        var limits = new List<BossDeadline>();
        if (goal is WorldGoal.Combat single) Add(single.Target);
        else if (goal is PairedFights pair)
            foreach (var task in pair.Tasks)
                if (advances?.ContainsKey(task.Target.GoalId) == true) Add(task.Target);
        return new(rates.Id, boss, rates.Count(boss), limits);

        void Add(CombatTarget target)
        {
            if (target.Dungeon is { TimeMs: { } limit } d && d.Id == rates.Id && d.Boss == boss)
                limits.Add(new(target.GoalId, limit, rates.Count(boss, limit), d.Chance));
        }
    }
}

/// <summary>
/// Combat skills as world-model skills: a goal of Attack, Strength, Defence, Hitpoints, Ranged, Magic, Prayer or Slayer
/// trains at a spot selected for the projected levels and gear. The Planner adapter also supports a single fixed
/// spot. Each row gives XP to every skill the fight trains (<see cref="PlanRow.XpTo"/>), puts its
/// drops to the bank, takes its ammo, runes and potions, and eats food the loop picks (<see cref="PlanRow.Eats"/>).
/// </summary>
public static class WorldCombat
{
    /// <summary>The row variant of the same enemy with a loadout whose consumables the bank has.</summary>
    public const string Stocked = "stocked";

    public static readonly IReadOnlyList<(string Key, string Entity)> Skills =
    [
        ("attack", "MelvorBase:Attack"), ("strength", "MelvorBase:Strength"), ("defence", "MelvorBase:Defence"),
        ("hitpoints", "MelvorBase:Hitpoints"), ("ranged", "MelvorBase:Ranged"), ("magic", "MelvorBase:Magic"),
        ("prayer", "MelvorBase:Prayer"), ("slayer", "MelvorBase:Slayer"),
    ];

    /// <summary>
    /// A kill goal's key: <c>enemy:&lt;enemy id&gt;</c>. Its rows fight that enemy (kills are the actions); XP goes to Hitpoints
    /// (every fight trains it) and, through <see cref="PlanRow.XpTo"/>, to the rest.
    /// </summary>
    public const string EnemyPrefix = "enemy:";

    /// <summary>A manual counter shared by several enemies. Actual fight rows still name one enemy.</summary>
    public const string EnemiesPrefix = "enemies:";

    /// <summary>A combat Guild task has its own counter and can admit several enemies.</summary>
    public const string TaskPrefix = "task:";

    public const string SlayerPrefix = "slayer:";

    /// <summary>A pair containing at least one manual combat goal. The key does not identify a single enemy.</summary>
    public const string PairPrefix = "pair:";

    /// <summary>A combat loot goal or supplier. Its rows fight enemies that drop this item with the current gear.</summary>
    public const string DropPrefix = "drop:";

    internal const string Hitpoints = "MelvorBase:Hitpoints";
    internal const string DamageStat = CombatFight.Entity + "DamageDealtToEnemy";
    internal const string EvadeStat = CombatFight.Entity + "EvadedEnemy";
    public const string GainedStat = CombatFight.Entity + "ItemGained";

    /// <summary>Lifetime kills of a particular enemy, including kills before the current plan.</summary>
    public static double Kills(WorldSnapshot w, string enemy) =>
        w.Statistics.GetValueOrDefault(CombatFight.Entity + "EnemyKilled" + WorldSnapshot.StatisticKeySeparator + enemy);

    /// <summary>
    /// Only unfiltered kills, player damage to health and enemy misses have a lifetime counter per enemy.
    /// CombatEnemyHit has no damage threshold. The saved stance cannot establish what was used between saves.
    /// </summary>
    public static string? Counter(CombatTarget target)
    {
        if (target.Dungeon is not null || target.RequiresSlayer || target.MinPrayerCost > 0 || target.Style is not null || target.Stance is not null || target.MinHit is not null) return null;
        return target.Measure switch
        {
            "kills" => CombatFight.Entity + "EnemyKilled",
            "damage" => DamageStat,
            "evades" => EvadeStat,
            _ => null,
        };
    }

    /// <summary>Lifetime combat loot, including items spent since they dropped. The counter spans all enemies.</summary>
    public static double Gained(WorldSnapshot w, string item) =>
        w.Statistics.GetValueOrDefault(GainedStat + WorldSnapshot.StatisticKeySeparator + item);

    public static bool IsTarget(string key) => key.StartsWith(EnemyPrefix, StringComparison.Ordinal) || key.StartsWith(EnemiesPrefix, StringComparison.Ordinal) ||
        key.StartsWith(TaskPrefix, StringComparison.Ordinal) || key.StartsWith(PairPrefix, StringComparison.Ordinal) ||
        key.StartsWith(SlayerPrefix, StringComparison.Ordinal);

    public static bool IsTraining(string key) => Skills.Any(s => s.Key == key);

    public static string? Entity(string key) => IsTarget(key) || key.StartsWith(DropPrefix, StringComparison.Ordinal)
        ? Hitpoints : Skills.FirstOrDefault(s => s.Key == key).Entity;

    /// <summary>The enemy of a kill goal's key, or null.</summary>
    public static string? EnemyOf(string key) => key.StartsWith(EnemyPrefix, StringComparison.Ordinal) ? key[EnemyPrefix.Length..] : null;

    public static string? DropOf(string key) => key.StartsWith(DropPrefix, StringComparison.Ordinal) ? key[DropPrefix.Length..] : null;

    /// <summary>
    /// The rows of a kill goal: the enemy with the best loadout you own (the planner's task search), and with one whose
    /// supplies the bank has; none when nothing you own kills it.
    /// </summary>
    public static IReadOnlyList<PlanRow> EnemyRows(IPlanRates rates, string enemyId) =>
        Fights(rates.TaskFights([enemyId], null, null, false, null, CancellationToken.None).Where(f => f.EnemyId == enemyId));

    /// <summary>Each loadout has its own yield, including the variant that can run on bank supplies.</summary>
    public static IReadOnlyList<PlanRow> TaskRows(IPlanRates rates, CombatTarget target,
        Action<string, int, int>? progress = null, CancellationToken cancel = default) =>
        Fights(rates.TargetFights(target, progress, cancel), target: target);

    /// <summary>CombatSources checks access. Some listed enemies still have zero kills or no yield with this setup.</summary>
    public static IReadOnlyList<PlanRow> DropRows(IPlanRates rates, string item,
        Action<string, int, int>? progress = null, CancellationToken cancel = default) =>
        Fights(rates.CombatSources(item, progress, cancel), item);

    internal static IReadOnlyList<PlanRow> Fights(IEnumerable<PlanCombatSource> fights, string? item = null, CombatTarget? target = null)
    {
        var rows = new List<PlanRow>();
        var seen = new HashSet<(string Enemy, string? Variant)>();
        foreach (var f in fights)
        {
            Add(f, null);
            if (f.Stocked is { } s && s.EnemyId == f.EnemyId) Add(s, Stocked);
        }
        return rows;

        void Add(PlanCombatSource f, string? variant)
        {
            if (item is not null && !(f.Gives.GetValueOrDefault(item) is > 0 and < double.PositiveInfinity)) return;
            if (Fight(f, variant, target) is not { } row) return;
            // Keep each measured setup distinct from the saved one and from
            // other setups on the same enemy, including the stocked variant.
            if (item is not null && f.Loadout is { } gear)
                row = row with { Variant = gear, FightLoadout = gear };
            if (target is not null)
            {
                double perHour = CombatSchedule.Rate(row.FightConfig!, target);
                if (!(perHour is > 0 and < double.PositiveInfinity)) return;
                // The default and stocked variants keep their stable names. Extra loadouts for
                // the same enemy must replay the specific gear that earned this rate.
                if (!seen.Add((f.EnemyId, variant)) && f.Loadout is not null)
                    row = row with { Variant = f.Loadout };
                row = row with { FightProgressPerHour = perHour, FightLoadout = f.Loadout };
            }
            rows.Add(row);
        }
    }

    // A completely preserved input still has to be present. Include it
    // in the normal supply checks without inventing hourly consumption.
    private static IReadOnlyDictionary<string, double> CombatCosts(IReadOnlyDictionary<string, double> costs, CombatReplay? replay)
    {
        if (replay?.FirstAttack is not { } inputs) return costs;
        Dictionary<string, double>? copy = null;
        foreach (string id in inputs.Keys)
            if (!costs.ContainsKey(id)) (copy ??= new(costs, StringComparer.Ordinal))[id] = 0;
        return copy ?? costs;
    }

    internal static PlanRow WithPrayers(PlanRow row, PrayerUsage prayer)
    {
        if (prayer.ActivationCost <= 0) return row;
        if (prayer.SpentPerHour <= 0) return row with { Prayer = prayer };
        var costs = new Dictionary<string, double>(row.Costs, StringComparer.Ordinal) { [PrayerRules.Points] = prayer.SpentPerHour };
        return row with { Costs = costs, Prayer = prayer };
    }

    private static IReadOnlyDictionary<string, double>? Gold(double perHour) =>
        perHour is > 0 and < double.PositiveInfinity ? new Dictionary<string, double> { [UnitCosts.Gold] = perHour } : null;

    internal static PlanRow? Fight(PlanCombatSource f, string? variant, CombatTarget? target = null)
    {
        if (!(f.KillsPerHour is > 0 and < double.PositiveInfinity)) return null;
        // A saved setup used for loot also trains the Guild. Recover the
        // actual stance used in that fight before testing task conditions.
        var input = f.Replay?.Input;
        string? stance = f.Stance ?? (input is null ? target?.Stance : CombatFight.Stance(input.Data, input.Loadout));
        string? style = f.Style ?? (input is not null && stance is not null ? CombatFight.StyleOf(input.Data, stance) : target?.Style);
        string id = EnemyPrefix + f.EnemyId;
        var others = f.XpPerHour.Where(kv => kv.Key != Hitpoints && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var row = new PlanRow(id, f.Name + (variant == Stocked ? " (with the bank's supplies)" : ""), true, 0,
            f.XpPerHour.GetValueOrDefault(Hitpoints), f.KillsPerHour,
            f.Gives.Where(kv => kv.Value > 0 && kv.Key is not (CombatEngine.SlayerCoins or UnitCosts.Gold))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            CombatCosts(f.Costs, f.Replay), variant, Earns: Gold(f.GoldPerHour))
        {
            XpTo = others,
            FightConfig = f.Config(f.Loadout ?? id, style, stance, target?.MinHit)
                with { HitRates = f.HitRates, OnSlayerTask = f.Slayer.Count > 0 },
            Slayer = f.Slayer, FightArea = f.FightArea, Chances = f.Chances, Replay = f.Replay,
            EnemyId = f.EnemyId,
            Eats = f.FoodHp,
        };
        return WithPrayers(row, f.Prayer);
    }

    public static string? Key(string entity) => Skills.FirstOrDefault(s => s.Entity == entity).Key;

    /// <summary>The training rows for one combat skill: the best spot, and the same enemy with what the bank has.</summary>
    public static IReadOnlyList<PlanRow> Rows(IPlanRates rates, string entity, IReadOnlyDictionary<string, double> xp)
    {
        if (rates.CombatXpPerHour([entity], xp, null, CancellationToken.None) is not { } spot) return [];
        var rows = new List<PlanRow>();
        if (Row(spot, entity, null) is { } plain) rows.Add(plain);
        if (spot.Stocked is { } stocked && Row(stocked, entity, Stocked) is { } alt) rows.Add(alt);
        return rows;
    }

    /// <summary>Stable across level changes. A different enemy or any manual setup change starts a new instruction.</summary>
    public static string TrainingKey(TrainingSpot spot) =>
        TrainingSetup(spot.Target.Enemy.Id, spot.Target.Area?.Id, spot.Best);

    public static string TrainingSetup(string enemy, string? area, OptimizerCandidate gear)
    {
        static string Slots(IReadOnlyDictionary<string, string> slots) =>
            string.Join(",", slots.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));
        return string.Join("|", enemy, area, gear.Stance, gear.Spell, gear.Imbuement,
            Slots(gear.Equipment), Slots(gear.Toolbelt), string.Join(",", gear.Prayers.Order(StringComparer.Ordinal)));
    }

    /// <summary>A finalist measured at this decision, with its own inputs and all side XP.</summary>
    public static PlanRow? TrainingRow(GameData data, TrainingSpot training, string entity, IReadOnlyList<PlanFood> foods)
    {
        var run = training.Best.Run;
        var xp = new Dictionary<string, double>(run.XpBySkill, StringComparer.Ordinal);
        if (run.PrayerXpPerHour > 0) xp[TrainingObjective.Prayer] = run.PrayerXpPerHour;
        Dictionary<string, double> Items(IReadOnlyDictionary<string, double> raw) =>
            raw.Where(p => p.Value > 0 && double.IsFinite(p.Value) && data.Get("Item", p.Key) is not null)
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var food = run.FoodPerHour > 0 ? foods.FirstOrDefault(f => f.ItemId == run.Food && f.Hp > 0) : null;
        var key = TrainingKey(training);
        var enemy = training.Target.Enemy;
        var spot = new PlanCombatSpot(xp, key, Items(run.DropsPerHour), Items(run.UsedPerHour),
            food is null ? null : new PlanFoodNeed(food.Hp * run.FoodPerHour, food.ItemId, food.Hp))
        {
            EnemyId = enemy.Id, Enemy = enemy.DisplayName ?? enemy.Id, FightArea = training.Target.Area?.Id,
            GoldPerHour = run.DropsPerHour.GetValueOrDefault(UnitCosts.Gold),
            KillsPerHour = run.KillsPerHour, Slayer = run.Slayer, Chances = run.Chances, Replay = run.Replay,
        };
        if (Row(spot, entity, key) is not { } row) return null;
        string stance = training.Best.Stance;
        var config = new CombatConfig(key, enemy.Id, CombatFight.StyleOf(data, stance), stance, null,
            run.KillsPerHour, run.EnemyHpDamagePerHour, run.BigHitsPerHour, run.EvadesPerHour)
        {
            HitRates = run.HitRates, Prayer = run.Prayer, Guild = run.Guild, OnSlayerTask = run.Slayer.Count > 0,
        };
        return WithPrayers(row with { Training = training.Best, FightLoadout = key, FightConfig = config }, run.Prayer);
    }

    private static PlanRow? Row(PlanCombatSpot spot, string entity, string? variant)
    {
        double own = spot.XpPerHour.GetValueOrDefault(entity);
        if (!(own > 0)) return null;
        var others = spot.XpPerHour.Where(kv => kv.Key != entity && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        string name = (spot.Enemy ?? "Training spot") + (variant == Stocked ? " (with the bank's supplies)" : "");
        return new PlanRow("fight:" + entity, name, true, 0, own, spot.KillsPerHour,
            spot.Gives ?? new Dictionary<string, double>(), CombatCosts(spot.Costs ?? new Dictionary<string, double>(), spot.Replay), variant,
            Earns: Gold(spot.GoldPerHour))
        {
            XpTo = others,
            EnemyId = spot.EnemyId, Slayer = spot.Slayer, FightArea = spot.FightArea, Chances = spot.Chances, Replay = spot.Replay,
            Eats = spot.FoodHp is { PerHour: > 0 } f ? f : null,
        };
    }
}
