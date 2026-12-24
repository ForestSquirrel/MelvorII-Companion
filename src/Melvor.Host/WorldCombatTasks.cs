using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Host;

/// <summary>Progress and Max are absolute Guild values. OpenEnemies counts accessible matches before loadout search.</summary>
public sealed record WorldGuildTaskDto(string Id, ObjectRefDto Skill, string Category, int Points, string Label,
    string Measure, double Progress, double Max, int OpenEnemies, string? Unavailable)
{
    public int SearchLimit => Math.Min(OpenEnemies, PlannerView.TaskFightsSearched);
    public int? CommonEnemies { get; init; }
}

/// <summary>Both tasks in request order. SharedHours counts only fight time credited to both.</summary>
public sealed record WorldGuildPairDto(IReadOnlyList<WorldGuildTaskDto> Tasks, bool CanShare, double SharedHours);

internal sealed record GuildPair(GuildFights Goal, IReadOnlyList<WorldGuildTaskDto> Tasks)
{
    public string Key => WorldCombat.TaskPrefix + string.Join("+", Tasks.Select(t => t.Id));
    public static string Name(IReadOnlyList<WorldGuildTaskDto> tasks) =>
        string.Join(" + ", tasks.Select(t => t.Skill.Name + " · " + t.Label));
}

/// <summary>Only the definitions are cached. Resolve each named task against the save used for this run.</summary>
internal sealed class WorldCombatTasks(Lookups lk, MasteryView mastery)
{
    private readonly Lazy<IReadOnlyDictionary<string, GuildCombatTask>> _tasks = new(mastery.CombatTasks);

    public string Name(string id)
    {
        var task = _tasks.Value[id];
        return $"{Skills.Name(task.Skill)} · {task.Label}";
    }

    private HashSet<string> Accessible(WorldSnapshot world)
    {
        var player = world.State(lk.Data);
        // A quest the player could finish does not make an area open for the current plan.
        return lk.Data.OfType("Enemy").Where(e => lk.Locations.LootAreasOf(e.Id).Any(a => QuestPlanner.ObjectDoable(a, player)))
            .Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
    }

    private static WorldGuildTaskDto Describe(GuildCombatTask task, WorldSnapshot world, IReadOnlySet<string> open)
    {
        int count = task.Fight.Enemies.Count(open.Contains);
        double progress = task.Counter.Read(world.GuildTasks);
        var skill = new ObjectRefDto(task.Skill, "Skill", Skills.Name(task.Skill), Skills.Icon(task.Skill));
        string? reason = progress >= task.Counter.Max ? null
            : task.Unsupported ?? (count == 0 ? "No matching enemy is in an area you can enter now." : null);
        return new WorldGuildTaskDto(task.Counter.TaskId, skill, task.Category, task.Points, task.Label, task.Fight.Measure,
            progress, task.Counter.Max, count, reason);
    }

    private CombatTarget Target(GuildCombatTask task, IReadOnlySet<string> open)
    {
        var f = task.Fight;
        // A stance restricts the style even if the task does not name one.
        string? style = f.Style;
        if (style is null && f.Stance is { } id && lk.Data.Get("AttackStance", id) is { } stance)
            style = Melvor.Calc.ActionCtx.Str(stance.Json, "CombatStyle");
        return new CombatTarget(task.Counter.TaskId, task.Counter.Max, f.Measure,
            f.Enemies.Where(open.Contains).ToHashSet(StringComparer.Ordinal), style, f.Stance, f.MinHit);
    }

    public IReadOnlyList<WorldGuildTaskDto> Unfinished(WorldSnapshot world, string? withTaskId = null)
    {
        var open = Accessible(world);
        var tasks = _tasks.Value;
        var list = tasks.Values.Select(t => Describe(t, world, open)).Where(t => t.Progress < t.Max).ToList();
        if (withTaskId is null || !list.Any(t => t.Id == withTaskId && t.Unavailable is null)) return list;
        var first = Target(tasks[withTaskId], open);
        for (int i = 0; i < list.Count; i++)
        {
            var t = list[i];
            if (t.Id != withTaskId && t.Unavailable is null)
                list[i] = t with { CommonEnemies = GuildFights.CommonEnemies(first, Target(tasks[t.Id], open)) };
        }
        return list;
    }

    public GuildPair ResolvePair(WorldSnapshot world, WorldPlanRequestDto req)
    {
        if (!string.Equals(req.Mode, "task", StringComparison.OrdinalIgnoreCase) || req.TaskId is null || req.SecondTaskId is null ||
            req.SecondTaskId == req.TaskId)
            throw new InvalidOperationException("Choose two different combat Mastery Guild tasks.");
        var open = Accessible(world);
        var first = Resolve(world, req, open);
        var second = Resolve(world, req with { TaskId = req.SecondTaskId }, open);
        return new GuildPair(new GuildFights(first.Goal, second.Goal), [first.Info, second.Info]);
    }

    public (WorldGoal.Combat Goal, WorldGuildTaskDto Info) Resolve(WorldSnapshot world, WorldPlanRequestDto req) =>
        Resolve(world, req, Accessible(world));

    private (WorldGoal.Combat Goal, WorldGuildTaskDto Info) Resolve(WorldSnapshot world, WorldPlanRequestDto req, IReadOnlySet<string> open)
    {
        if (req.TaskId is null || !_tasks.Value.TryGetValue(req.TaskId, out var task))
            throw new InvalidOperationException("Choose a combat Mastery Guild task.");
        if (req.Enemy is not null || req.Measure is not null || req.Count is not null || req.Kills is not null ||
            req.MinHit is not null || req.Style is not null || req.Stance is not null)
            throw new InvalidOperationException("The selected Guild task determines its own target and combat restrictions.");
        var info = Describe(task, world, open);
        if (info.Unavailable is { } why) throw new InvalidOperationException(why);
        var target = Target(task, open);
        return (new WorldGoal.Combat(target, task.Counter).Remaining(info.Progress), info);
    }
}
