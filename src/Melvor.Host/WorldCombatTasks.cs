// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Host;

/// <summary>Progress and Max are absolute Guild values. OpenEnemies counts accessible matches before loadout search.</summary>
public sealed record WorldGuildTaskDto(string Id, ObjectRefDto Skill, string Category, int Points, string Label,
    string Measure, double Progress, double Max, int OpenEnemies, string? Unavailable)
{
    public int SearchLimit => Math.Min(OpenEnemies, WorldFightSearch.Limit(Measure));
    public int? CommonEnemies { get; init; }
    public bool RequiresSlayer { get; init; }
    public int MinPrayerCost { get; init; }
    public ObjectRefDto? Dungeon { get; init; }
    public int? TimeLimitMs { get; init; }
    public ObjectRefDto? CombatFood { get; init; }
}

/// <summary>Both tasks in request order. SharedHours counts only fight time credited to both.</summary>
public sealed record WorldGuildPairDto(IReadOnlyList<WorldGuildTaskDto> Tasks, bool CanShare, double SharedHours);

/// <summary>Manual progress starts at zero. Guild progress includes credit earned before the plan.</summary>
public sealed record WorldPairGoalDto(string Id, double Progress, WorldGuildTaskDto? Guild = null,
    ObjectRefDto? Enemy = null, WorldCombatGoalDto? Combat = null)
{
    public double Max => Guild?.Max ?? Combat!.Count;
    public string Measure => Guild?.Measure ?? Combat!.Measure;
    public string Name => Guild is { } g ? $"{g.Skill.Name} · {g.Label}" : $"{Enemy?.Name ?? Combat!.EnemyNames} · {Max:N0} {(Measure == "damage" ? "HP damage" : Measure)}" +
        (Combat!.MinHit is { } hit ? $" of {hit:N0}+ HP" : "") +
        ((Combat.Stance ?? Combat.Style) is { } restriction ? $" · {restriction}" : "");

    internal string Key => Guild?.Id ?? $"{Enemy?.Id ?? string.Join(",", Combat!.Enemies!.Select(e => e.Id))}:{Measure}";

    internal WorldPairGoalDto At(double done) => this with
    {
        Progress = done, Guild = Guild is { } g ? g with { Progress = done } : null,
    };
}

public sealed record WorldCombatPairDto(IReadOnlyList<WorldPairGoalDto> Goals, bool CanShare, double SharedHours);

internal sealed record CombatPair(PairedFights Goal, IReadOnlyList<WorldPairGoalDto> Goals)
{
    public string Mode => Goals[0].Guild is null ? "kills" : "task";
    public string Key => (Goals.All(g => g.Guild is not null) ? WorldCombat.TaskPrefix : WorldCombat.PairPrefix) +
        string.Join("+", Goals.Select(g => g.Key));

    public static string Name(IReadOnlyList<WorldPairGoalDto> goals) => string.Join(" + ", goals.Select(g => g.Name));

    // Preserve the original two-Guild-task response for saved plans and older clients.
    public static IReadOnlyList<WorldGuildTaskDto>? GuildOnly(IReadOnlyList<WorldPairGoalDto>? goals) =>
        goals is not null && goals.All(g => g.Guild is not null) ? [.. goals.Select(g => g.Guild!)] : null;
}

/// <summary>Only the definitions are cached. Resolve each named task against the save used for this run.</summary>
internal sealed class WorldCombatTasks(Lookups lk, MasteryView mastery)
{
    private readonly Lazy<IReadOnlyDictionary<string, GuildCombatTask>> _tasks = new(mastery.CombatTasks);
    private ILookup<string, GuildProgress.FightRule>? _byEnemy;

    // Keep this index shared across jobs. A fight already running has
    // passed the unlock checks, including unlocks earned earlier in a list.
    internal IEnumerable<GuildProgress.FightRule> Progress(string enemy) =>
        LazyInitializer.EnsureInitialized(ref _byEnemy, IndexByEnemy)[enemy];

    private ILookup<string, GuildProgress.FightRule> IndexByEnemy() => _tasks.Value.Values
        .Where(t => t.Unsupported is null)
        .Select(t => new GuildProgress.FightRule(t.Skill, t.Counter, Target(t, null), t.Points))
        .SelectMany(t => t.Target.Enemies.Select(id => (id, t)))
        .ToLookup(p => p.id, p => p.t, StringComparer.Ordinal);

    public bool Supports(string id) => _tasks.Value.TryGetValue(id, out var t) && t.Unsupported is null;

    public string Name(string id)
    {
        var task = _tasks.Value[id];
        return $"{Skills.Name(task.Skill)} · {task.Label}";
    }

    private sealed record Routes(IReadOnlySet<string> Enemies, IReadOnlySet<string> Dungeons)
    {
        public bool Allows(CombatTaskGoal fight, string enemy) => fight.Dungeon is { } d
            ? enemy == d.Boss && Dungeons.Contains(d.Id) : Enemies.Contains(enemy);
    }

    private Routes Accessible(WorldSnapshot world)
    {
        var player = world.State(lk.Data);
        // A quest the player could finish does not make an area open for the current plan.
        var enemies = lk.Data.OfType("Enemy").Where(e => lk.Locations.LootAreasOf(e.Id).Any(a => QuestPlanner.ObjectDoable(a, player)))
            .Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var dungeons = lk.Data.OfType("Dungeon").Where(d => WorldDungeons.Pins(d, world, player) is not null)
            .Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        return new(enemies, dungeons);
    }

    private WorldGuildTaskDto Describe(GuildCombatTask task, WorldSnapshot world, Routes open, int maxPrayer)
    {
        int count = task.Fight.Enemies.Count(id => open.Allows(task.Fight, id) && (!task.Fight.RequiresSlayer || Assigned(world, id)));
        var dungeon = task.Fight.Dungeon is { } d ? lk.Ref("Dungeon", d.Id) : null;
        double progress = task.Counter.Read(world.GuildTasks);
        var skill = new ObjectRefDto(task.Skill, "Skill", Skills.Name(task.Skill), Skills.Icon(task.Skill));
        string? reason = progress >= task.Counter.Max ? null
            : task.Unsupported ?? (task.Fight.MinPrayerCost > maxPrayer
                ? $"Active prayers must cost at least {task.Fight.MinPrayerCost} base points. Your unlocked prayers and slots allow {maxPrayer}."
                : task.Fight.Measure == "autoEat" && !world.Food.ContainsKey(CombatFight.Entity) ? "Select food for Combat in the game to earn Auto Eat healing."
                : count > 0 ? null : dungeon is not null ? $"The {dungeon.Name} dungeon is locked. Check its entry requirements and required tools."
                : task.Fight.RequiresSlayer
                ? "No active Slayer assignment matches this task in an area you can enter now."
                : "No matching enemy is in an area you can enter now.");
        return new WorldGuildTaskDto(task.Counter.TaskId, skill, task.Category, task.Points, task.Label, task.Fight.Measure,
            progress, task.Counter.Max, count, reason)
        {
            RequiresSlayer = task.Fight.RequiresSlayer, MinPrayerCost = task.Fight.MinPrayerCost,
            Dungeon = dungeon, TimeLimitMs = task.Fight.Dungeon?.TimeMs,
            CombatFood = task.Fight.Measure == "autoEat" && world.Food.TryGetValue(CombatFight.Entity, out var item)
                ? lk.Ref("Item", item) : null,
        };
    }

    private static bool Assigned(WorldSnapshot world, string enemy) =>
        world.SlayerTasks.Values.Any(t => t.EnemyId == enemy && t.Progress < t.Length);

    // Keep the full eligible set when following. A later save may assign another enemy.
    private CombatTarget Target(GuildCombatTask task, Routes? open, WorldSnapshot? current = null)
    {
        var f = task.Fight;
        string? style = EffectiveStyle(f.Style, f.Stance);
        return new CombatTarget(task.Counter.TaskId, task.Counter.Max, f.Measure,
            f.Enemies.Where(id => (open is null || open.Allows(f, id)) && (current is null || !f.RequiresSlayer || Assigned(current, id)))
                .ToHashSet(StringComparer.Ordinal), style, f.Stance, f.MinHit)
            { RequiresSlayer = f.RequiresSlayer, MinPrayerCost = f.MinPrayerCost, Dungeon = f.Dungeon };
    }

    public IReadOnlyList<WorldGuildTaskDto> Unfinished(WorldSnapshot world, string? withTaskId = null)
    {
        var open = Accessible(world);
        var tasks = _tasks.Value;
        int maxPrayer = PrayerRules.MaxBaseCost(lk.Data, world.State(lk.Data));
        var list = tasks.Values.Select(t => Describe(t, world, open, maxPrayer)).Where(t => t.Progress < t.Max).ToList();
        if (withTaskId is null || !list.Any(t => t.Id == withTaskId && t.Unavailable is null)) return list;
        var first = Target(tasks[withTaskId], open, world);
        for (int i = 0; i < list.Count; i++)
        {
            var t = list[i];
            if (t.Id != withTaskId && t.Unavailable is null)
                list[i] = t with { CommonEnemies = PairedFights.CommonEnemies(first, Target(tasks[t.Id], open, world)) };
        }
        return list;
    }

    // A stance restricts the style even if the request or task does not name one.
    private string? EffectiveStyle(string? style, string? stance) =>
        style ?? (stance is { } id && lk.Data.Get("AttackStance", id) is { } st
            ? Melvor.Calc.ActionCtx.Str(st.Json, "CombatStyle") : null);

    public CombatPair ResolvePair(WorldSnapshot world, WorldPlanRequestDto req)
    {
        bool guild = string.Equals(req.Mode, "task", StringComparison.OrdinalIgnoreCase);
        if (!guild && (!string.Equals(req.Mode, "kills", StringComparison.OrdinalIgnoreCase) || req.TaskId is not null))
            throw new InvalidOperationException("Pair an enemy goal or a combat Guild task with one other combat goal.");
        if ((req.SecondTaskId is null) == (req.SecondFight is null))
            throw new InvalidOperationException("Choose one second combat goal.");
        if (req.SecondTaskId is not null && req.SecondTaskId == req.TaskId)
            throw new InvalidOperationException("Choose two different combat Mastery Guild tasks.");

        var open = guild || req.SecondTaskId is not null ? Accessible(world) : null;
        var first = guild ? Guild(req) : Manual(req, "manual:1");
        var second = req.SecondFight is { } f
            ? Manual(new WorldPlanRequestDto("kills", Enemy: f.Enemy, Enemies: f.Enemies, Measure: f.Measure, Count: f.Count,
                MinHit: f.MinHit, Style: f.Style, Stance: f.Stance), "manual:2")
            : Guild(new WorldPlanRequestDto("task", TaskId: req.SecondTaskId, Luck: req.Luck));
        return new CombatPair(new PairedFights(first.Goal, second.Goal), [first.Info, second.Info]);

        (WorldGoal.Combat Goal, WorldPairGoalDto Info) Guild(WorldPlanRequestDto request)
        {
            var (goal, t) = Resolve(world, request, open!);
            return (goal, new WorldPairGoalDto(t.Id, t.Progress, Guild: t));
        }

        (WorldGoal.Combat Goal, WorldPairGoalDto Info) Manual(WorldPlanRequestDto request, string id)
        {
            var t = WorldView.EnemyTarget(lk.Data, request);
            var goal = new WorldGoal.Combat(t with { GoalId = id, Style = EffectiveStyle(t.Style, t.Stance) });
            var combat = WorldView.Describe(lk, goal);
            var enemy = combat.Enemies is null ? lk.Ref("Enemy", t.GoalId) with { Icon = lk.Data.Get("Enemy", t.GoalId)?.Icon } : null;
            return (goal, new WorldPairGoalDto(id, 0, Enemy: enemy, Combat: combat));
        }
    }

    public (WorldGoal.Combat Goal, WorldGuildTaskDto Info) Resolve(WorldSnapshot world, WorldPlanRequestDto req) =>
        Resolve(world, req, Accessible(world));

    private (WorldGoal.Combat Goal, WorldGuildTaskDto Info) Resolve(WorldSnapshot world, WorldPlanRequestDto req, Routes open)
    {
        if (req.TaskId is null || !_tasks.Value.TryGetValue(req.TaskId, out var task))
            throw new InvalidOperationException("Choose a combat Mastery Guild task.");
        if (req.Enemy is not null || req.Measure is not null || req.Count is not null || req.Kills is not null ||
            req.MinHit is not null || req.Style is not null || req.Stance is not null)
            throw new InvalidOperationException("The selected Guild task determines its own target and combat restrictions.");
        var info = Describe(task, world, open, PrayerRules.MaxBaseCost(lk.Data, world.State(lk.Data)));
        if (info.Unavailable is { } why) throw new InvalidOperationException(why);
        var target = Target(task, open);
        if (target.Dungeon is { TimeMs: not null } timed)
            target = target with { Dungeon = timed with { Chance = WorldView.LuckOf(req.Luck).Quantile() } };
        return (new WorldGoal.Combat(target, task.Counter).Remaining(info.Progress), info);
    }
}
