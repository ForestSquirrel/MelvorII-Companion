// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>One entry in a master's draw list. An area lock can prevent fighting a draw without removing its odds.</summary>
public sealed record SlayerEnemy(string Enemy, string Area, bool Locked = false);

/// <summary>In area and enemy order, after the game's demo and player blocks. Duplicate entries count separately.</summary>
public sealed record SlayerPool(string Master, int BaseLength, IReadOnlyList<SlayerEnemy> Entries, int Priority = 0)
{
    public (int Min, int Max) Lengths(int level, double modifier)
    {
        int Length(int n) => Math.Max(1, (int)(n * (1 + modifier)));
        return (Length(BaseLength), Length(BaseLength + 3 * level));
    }

    public SlayerEnemy? First(string? enemy) => Entries.FirstOrDefault(e => e.Enemy == enemy);
}

public enum SlayerMeasure { Tasks, Coins, Level }

/// <summary>
/// A goal at one master. Targets are absolute completed tasks, wallet balance or total Slayer XP.
/// Replacements, extensions and progress resets never imply a completion.
/// </summary>
public sealed record SlayerGoal(string Master, SlayerMeasure Measure, double Target) : WorldGoal
{
    public string Key => WorldCombat.SlayerPrefix + Master;
    public static string CompletedKey(string master) => "MelvorBase:SlayerMasterTasksCompleted|" + master;
    public double Completed(WorldSnapshot w) => w.Statistics.GetValueOrDefault(CompletedKey(Master));
    public static double Balance(WorldSnapshot w) => w.Currencies.GetValueOrDefault(CombatEngine.SlayerCoins).Value;
    public static double Experience(WorldSnapshot w) => w.Xp.GetValueOrDefault(CombatEngine.SlayerEntity).Value;

    public double Value(WorldSnapshot w) => Measure switch
    {
        SlayerMeasure.Coins => Balance(w),
        SlayerMeasure.Level => Experience(w),
        _ => Completed(w),
    };

    // A relative rounding tolerance can forgive one or more missing coins at large balances.
    public bool Met(WorldSnapshot w) => Target - Value(w) <= (Measure == SlayerMeasure.Level ? 1e-9 : 0);

    public CombatTarget? Fight(WorldSnapshot w)
    {
        if (Met(w) || w.SlayerTasks.GetValueOrDefault(Master) is not { EnemyId: { } enemy } task || task.Length <= task.Progress)
            return null;
        string metric = Measure switch { SlayerMeasure.Coins => "slayerCoins", SlayerMeasure.Level => "slayerXp", _ => "kills" };
        return new CombatTarget(Key, task.Length - task.Progress, metric, new HashSet<string>(StringComparer.Ordinal) { enemy }, null, null)
            { RequiresSlayer = true };
    }

    internal IReadOnlyList<PlanRow> Fights(IWorldRates rates, WorldSnapshot w)
    {
        if (Fight(w) is not { } target) return [];
        var result = new List<PlanRow>();
        foreach (var row in rates.TaskRows(w, target))
        {
            if (row.EnemyId is null || !target.Enemies.Contains(row.EnemyId) || !row.Slayer.Any(r => r.Master == Master)) continue;
            // Rate for choosing between loadouts. Actual awards are discrete and capped by each assignment.
            double perKill = row.Slayer.Where(r => WorldSlayer.Active(w, row.EnemyId, r.Master)).Sum(r =>
                (1 + r.DoubleChance) * (Measure switch
                {
                    SlayerMeasure.Coins => r.Coins,
                    SlayerMeasure.Level => r.Xp,
                    _ => r.Master == Master ? 1 : 0,
                }));
            if (perKill > 0) result.Add(row with { FightProgressPerHour = row.ActionsPerHour * perKill });
        }
        return result;
    }
}

/// <summary>Completion always replaces the assignment when possible. Automatic enemy selection is a separate rule.</summary>
public sealed record SlayerCompleted(string Master, string Enemy, double LengthModifier) : WorldEvent
{
    internal int HandlerIndex { get; init; }
    internal double LaterXp { get; init; }
    public SlayerTask? Next { get; init; }
    public bool AutoSelected { get; init; }
    public int DrawLevel { get; init; }
    public bool Locked { get; init; }
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 5;
    public override string Key => $"{WorldCombat.SlayerPrefix}{HandlerIndex:D4}|{Master}";
}

/// <summary>
/// A repeatable sample of future assignments. Stratify the chosen master's first draw across the full list and
/// across length bands within each entry. Later draws and other masters have independent streams.
/// </summary>
public sealed record SlayerDraws(IReadOnlyDictionary<string, SlayerPool> Pools, int Sample = 0, int Samples = 1)
{
    internal static Random Stream(string master, int sample, int ordinal, int position)
    {
        // String.GetHashCode is process-specific. A replay must be stable across app launches.
        // Adjacent seeds of seeded System.Random produce strongly correlated first values. Mix the
        // counters before seeding, so consecutive task lengths and enemies do not follow a pattern.
        ulong seed = 193;
        foreach (char c in master) seed = unchecked(seed * 31 + c);
        unchecked
        {
            seed += (ulong)sample * 0x9E3779B97F4A7C15UL + (ulong)ordinal * 0xD1B54A32D192ED03UL + (ulong)position;
            seed = (seed ^ (seed >> 30)) * 0xBF58476D1CE4E5B9UL;
            seed = (seed ^ (seed >> 27)) * 0x94D049BB133111EBUL;
            return new Random((int)(seed ^ (seed >> 31)));
        }
    }

    internal (SlayerTask? Next, bool AutoSelected, bool Locked) Draw(SlayerTask old, string? area, double modifier,
        int level, int ordinal, string? focus)
    {
        if (!Pools.TryGetValue(old.MasterId, out var pool) || pool.Entries.Count == 0) return (null, false, false);
        var random = Stream(old.MasterId, Sample, ordinal, -1);
        int n = pool.Entries.Count;
        bool first = ordinal == 0 && focus == old.MasterId && Sample >= 0 && Sample < Samples && Samples % n == 0;
        var entry = pool.Entries[first ? Sample % n : random.Next(n)];
        var (min, max) = pool.Lengths(level, modifier);
        double fraction = first ? (Sample / n + random.NextDouble()) / (Samples / n) : random.NextDouble();
        int length = min + (int)(fraction * (max - min + 1));
        var task = old with { EnemyId = entry.Enemy, Length = length, Progress = 0, Extended = false };
        bool select = old.AutoSlayer && area is not null && pool.First(old.EnemyId)?.Area == area;
        return (task, select, pool.First(entry.Enemy)!.Locked);
    }
}
