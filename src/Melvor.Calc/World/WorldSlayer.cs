// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;
using Stats = System.Collections.Immutable.ImmutableSortedDictionary<string, double>;

namespace Melvor.Calc.World;

/// <summary>Whole-kill awards in a stretch. Progress can include a doubled final point beyond the task length.</summary>
public sealed record SlayerGain(int PaidKills, double Xp, long Coins, IReadOnlyDictionary<string, double> Progress);

/// <summary>Assignment boundaries within a fight. Damage and supplies flow continuously, but only a kill pays Slayer.</summary>
internal static class WorldSlayer
{
    // Identical kills before a split or a redraw can occur in hundreds of loot samples.
    // Reuse the immutable section so its (large) canonical hash is computed just once.
    internal sealed class SharedStats
    {
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Stats,
            Dictionary<(string First, double A, string Second, double B), Stats>> _updates = new();

        internal Stats Add(Stats before, string first, double a, string second, double b)
        {
            var changes = _updates.GetOrCreateValue(before);
            var key = (first, a, second, b);
            // Independent supply draws can finish the same assignment together.
            lock (changes)
            {
                if (changes.TryGetValue(key, out var same)) return same;
                return changes[key] = Award(before, first, a, second, b);
            }
        }
    }

    private static Stats Award(Stats stats, string first, double a, string second, double b) =>
        stats.SetItem(first, stats.GetValueOrDefault(first) + a).SetItem(second, stats.GetValueOrDefault(second) + b);

    internal static bool Active(WorldSnapshot w, string enemy, string master) =>
        w.SlayerTasks.TryGetValue(master, out var t) && t.EnemyId == enemy && t.Progress < t.Length;

    // Loadouts can be cached across assignments. Check the paying masters again at the moment
    // a fight starts, even for a loadout found while optimizing a different goal in a pair.
    internal static bool Qualifies(WorldSnapshot w, PlanRow row) =>
        row.EnemyId is { } enemy && row.Slayer.Any(r => Active(w, enemy, r.Master));

    internal static IReadOnlyList<PlanRow> TaskRows(IWorldRates rates, WorldSnapshot w, CombatTarget target)
    {
        var rows = rates.TaskRows(w, target);
        return target.RequiresSlayer ? rows.Where(row => Qualifies(w, row)).ToList() : rows;
    }

    private static double Carry(WorldSnapshot w, string enemy) => w.CombatProgress.GetValueOrDefault(WorldCombat.SlayerPrefix + enemy);

    // Use the same roll whether a fight advances in one stretch or is split by a level, a lane or a shortage.
    private static int Points(SlayerReward reward, int progress, double completed, int sample) =>
        reward.DoubleChance <= 0 ? 1 : reward.DoubleChance >= 1 ||
        SlayerDraws.Stream(reward.Master, sample, (int)completed, progress).NextDouble() < reward.DoubleChance ? 2 : 1;

    internal static int UntilTarget(int kills, double gap, double perKill) =>
        perKill > 0 && gap <= kills * perKill ? Math.Max(1, (int)Math.Ceiling(gap / perKill - 1e-10)) : kills;

    /// <summary>Next task completion(s) or first whole kill that reaches a Slayer goal, whichever comes first.</summary>
    internal static double Next(WorldSnapshot w, PlanRow row, WorldGoal goal, LoopOptions options, double phase,
        List<(double Dt, WorldEvent Event)>? due = null)
    {
        if (row.Slayer.Count == 0 || row.EnemyId is not { } enemy || !(row.ActionsPerHour > 0)) return double.PositiveInfinity;
        var active = row.Slayer.Where(r => Active(w, enemy, r.Master)).ToArray();
        if (active.Length == 0) return double.PositiveInfinity;
        // Each master grants XP and immediately draws before the next master's kill handler runs.
        // Only the last kill in this batch needs a breakdown for the level used by each draw.
        double[]? finalXp = null;
        if (active.Length > 1 && due is not null && options.Slayer is { } draws)
        {
            active = [.. active.OrderBy(r => draws.Pools.GetValueOrDefault(r.Master)?.Priority ?? 0)
                .ThenBy(r => r.Master, StringComparer.Ordinal)];
            finalXp = new double[active.Length];
        }
        double gap = goal switch
        {
            SlayerGoal g when g.Measure != SlayerMeasure.Tasks => g.Target - g.Value(w),
            WorldGoal.Xp { Skill: CombatEngine.SlayerEntity } x => x.Total - SlayerGoal.Experience(w),
            CombatLevelSet group when group.Skills.Contains(CombatEngine.SlayerEntity) && group.Total > SlayerGoal.Experience(w)
                => group.Total - SlayerGoal.Experience(w),
            _ => double.PositiveInfinity,
        };
        bool coins = goal is SlayerGoal { Measure: SlayerMeasure.Coins };
        double levelGap = double.PositiveInfinity;
        // A Slayer level can unlock new gear during training for a different
        // combat skill. Only completed kills pay that XP, including double credit.
        // On other goals watch for Guild levels, even while counting coins.
        int level = goal is WorldGoal.Xp { Skill: CombatEngine.SlayerEntity } || row.Training is not null
            ? ExperienceTable.SkillLevel(SlayerGoal.Experience(w)) + 1
            : options.GuildProgress?.NextCombatLevel(w, CombatEngine.SlayerEntity, row) ?? 0;
        if (level is > 0 and <= ExperienceTable.SkillCap &&
            ExperienceTable.XpForLevel(level) - SlayerGoal.Experience(w) is var edge && edge > 0 &&
            (coins || edge < gap || edge == gap && goal is CombatLevelSet))
            levelGap = edge;
        int kills;
        var remaining = active.Select(r => w.SlayerTasks[r.Master].Length - w.SlayerTasks[r.Master].Progress).ToArray();
        if (active.All(r => r.DoubleChance is 0 or 1))
        {
            // With fixed progress the whole interval has a closed form, independent of the task length.
            kills = int.MaxValue;
            double perKill = 0, xpPerKill = 0;
            for (int i = 0; i < active.Length; ++i)
            {
                var r = active[i];
                int points = r.DoubleChance == 1 ? 2 : 1;
                if (finalXp is not null) finalXp[i] = points * r.Xp;
                kills = Math.Min(kills, (remaining[i] + points - 1) / points);
                perKill += points * (coins ? r.Coins : r.Xp);
                xpPerKill += points * r.Xp;
            }
            kills = UntilTarget(kills, gap, perKill);
            kills = UntilTarget(kills, levelGap, xpPerKill);
            for (int i = 0; i < active.Length; ++i) remaining[i] -= kills * (active[i].DoubleChance == 1 ? 2 : 1);
            gap -= kills * perKill;
            levelGap -= kills * xpPerKill;
        }
        else
        {
            kills = 0;
            do
            {
                ++kills;
                for (int i = 0; i < active.Length; ++i)
                {
                    var r = active[i];
                    int points = Points(r, w.SlayerTasks[r.Master].Length - remaining[i],
                        w.Statistics.GetValueOrDefault(SlayerGoal.CompletedKey(r.Master)), options.Slayer?.Sample ?? 0);
                    if (finalXp is not null) finalXp[i] = points * r.Xp;
                    remaining[i] -= points;
                    gap -= points * (coins ? r.Coins : r.Xp);
                    levelGap -= points * r.Xp;
                }
            } while (gap > 1e-9 && levelGap > 1e-9 && remaining.All(n => n > 0));
        }

        double hours = (kills - (options.WholeActions || goal.TrainsCombat ? phase : Carry(w, enemy))) / row.ActionsPerHour;
        if (due is null) return hours;
        double laterXp = 0;
        for (int i = active.Length - 1; i >= 0; --i)
        {
            if (remaining[i] <= 0) due.Add((hours, new SlayerCompleted(active[i].Master, enemy, active[i].LengthModifier)
                { HandlerIndex = i, LaterXp = laterXp }));
            laterXp += finalXp?[i] ?? 0;
        }
        if (levelGap <= 1e-9) due.Add((hours, new LevelUp(CombatEngine.SlayerEntity, level, [])));
        if (gap <= 1e-9 && (coins || levelGap > 1e-9))
            due.Add((hours, goal is CombatLevelSet ? new TrainingTargetReached(CombatEngine.SlayerEntity) : new GoalReached(goal.Name)));
        return hours;
    }

    /// <summary>Advance every matching master independently. An unfinished fight buys no progress.</summary>
    internal static (WorldSnapshot, SlayerGain?) Advance(WorldSnapshot w, PlanRow row, double actions, int sample,
        SharedStats? shared, double? completedKills = null)
    {
        if (row.Slayer.Count == 0 || row.EnemyId is not { } enemy) return (w, null);
        string key = WorldCombat.SlayerPrefix + enemy;
        // When the event loop tracks the current enemy, its phase already
        // accounts for any progress that survives into this fight.
        double total = completedKills ?? Carry(w, enemy) + actions;
        int kills = (int)Math.Floor(total + 1e-9);
        if (!Qualifies(w, row)) return (w, null);
        var carry = total - kills > 1e-9 ? w.CombatProgress.SetItem(key, total - kills) : w.CombatProgress.Remove(key);
        if (kills == 0) return (w with { CombatProgress = carry }, null);
        var tasks = w.SlayerTasks;
        double xp = 0;
        long coins = 0;
        int credits = 0;
        var progress = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var reward in row.Slayer)
        {
            if (!Active(w, enemy, reward.Master)) continue;
            var t = tasks[reward.Master];
            int points = 0;
            if (reward.DoubleChance is 0 or 1)
            {
                int perKill = reward.DoubleChance == 1 ? 2 : 1;
                int count = Math.Min(kills, (t.Length - t.Progress + perKill - 1) / perKill);
                points = count * perKill;
                credits += count;
            }
            else
            {
                double completed = w.Statistics.GetValueOrDefault(SlayerGoal.CompletedKey(reward.Master));
                for (int i = 0; i < kills && t.Progress + points < t.Length; ++i)
                {
                    points += Points(reward, t.Progress + points, completed, sample);
                    ++credits;
                }
            }
            tasks = tasks.SetItem(t.MasterId, t with { Progress = t.Progress + points });
            xp += reward.Xp * points;
            coins += reward.Coins * points;
            progress[t.MasterId] = points;
        }
        const string gained = "MelvorBase:SlayerCurrencyGained|" + CombatEngine.SlayerCoins;
        const string killed = "MelvorBase:SlayerTotalTaskEnemiesKilled";
        return (w with
        {
            SlayerTasks = tasks, CombatProgress = carry,
            Xp = w.Xp.SetItem(CombatEngine.SlayerEntity, new Flow(SlayerGoal.Experience(w) + xp, 0)),
            Currencies = w.Currencies.SetItem(CombatEngine.SlayerCoins, new Flow(SlayerGoal.Balance(w) + coins, 0)),
            Statistics = shared?.Add(w.Statistics, gained, coins, killed, credits) ?? Award(w.Statistics, gained, coins, killed, credits),
        }, new SlayerGain(kills, xp, coins, progress));
    }

    internal static (WorldSnapshot, SlayerCompleted) Complete(WorldSnapshot w, WorldSnapshot start, SlayerCompleted ev,
        SlayerDraws? draws, string? area, string? focus, SharedStats? shared)
    {
        string master = SlayerGoal.CompletedKey(ev.Master);
        string enemy = "MelvorBase:EnemyTasksCompleted|" + ev.Enemy;
        var old = w.SlayerTasks[ev.Master];
        int ordinal = (int)(w.Statistics.GetValueOrDefault(master) - start.Statistics.GetValueOrDefault(master));
        int level = ExperienceTable.SkillLevel(SlayerGoal.Experience(w) - ev.LaterXp);
        // Outside a Slayer forecast, stop at the last known task. A later observation supplies the actual redraw.
        var (next, auto, locked) = draws?.Draw(old, area, ev.LengthModifier, level, ordinal, focus) ?? (null, false, false);
        var cleared = old with { EnemyId = null, Progress = 0, Length = 0, Extended = false };
        return (w with
        {
            SlayerTasks = w.SlayerTasks.SetItem(ev.Master, next ?? cleared),
            Statistics = shared?.Add(w.Statistics, master, 1, enemy, 1) ?? Award(w.Statistics, master, 1, enemy, 1),
        }, ev with { Next = next, AutoSelected = auto, Locked = locked, DrawLevel = level });
    }
}
