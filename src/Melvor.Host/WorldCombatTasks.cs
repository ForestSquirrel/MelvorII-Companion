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

    public IReadOnlyList<WorldGuildTaskDto> Unfinished(WorldSnapshot world)
    {
        var open = Accessible(world);
        return _tasks.Value.Values.Select(t => Describe(t, world, open)).Where(t => t.Progress < t.Max).ToList();
    }

    public (WorldGoal.Combat Goal, WorldGuildTaskDto Info) Resolve(WorldSnapshot world, WorldPlanRequestDto req)
    {
        if (req.TaskId is null || !_tasks.Value.TryGetValue(req.TaskId, out var task))
            throw new InvalidOperationException("Choose a combat Mastery Guild task.");
        if (req.Enemy is not null || req.Measure is not null || req.Count is not null || req.Kills is not null ||
            req.MinHit is not null || req.Style is not null || req.Stance is not null)
            throw new InvalidOperationException("The selected Guild task determines its own target and combat restrictions.");
        var open = Accessible(world);
        var info = Describe(task, world, open);
        if (info.Unavailable is { } why) throw new InvalidOperationException(why);
        var f = task.Fight;
        var target = new CombatTarget(info.Id, info.Max, info.Measure, f.Enemies.Where(open.Contains).ToHashSet(StringComparer.Ordinal),
            f.Style, f.Stance, f.MinHit);
        return (new WorldGoal.Combat(target, task.Counter).Remaining(info.Progress), info);
    }
}
