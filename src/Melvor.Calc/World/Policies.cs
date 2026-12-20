using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// What a policy is asked at a choice: the state, the run hour, the skill's rows there, the activity running (null:
/// none yet, or it stalled), the events that caused the choice (empty at the start) and whether an away period starts
/// now (the choice is what runs through it).
/// </summary>
public sealed record Choice(WorldSnapshot World, double Hours, string Skill, IReadOnlyList<PlanRow> Rows, PlanRow? Current,
    IReadOnlyList<WorldEvent> Cause, bool LeavingNow)
{
    /// <summary>The level of a skill entity in <see cref="World"/>.</summary>
    public int Level(string entity) => ExperienceTable.LevelFromXp(World.Xp.TryGetValue(entity, out var f) ? f.Value : 0, Planner.LevelCap);
}

/// <summary>
/// Chooses the activity. Called at the start, after every event batch while the player is online, and when they come
/// back. Rate-change events let a policy re-rank (no branch); only decision events will be branch points for the search.
/// </summary>
public interface IActivityPolicy
{
    /// <summary>The row to run, or null for none.</summary>
    PlanRow? Choose(Choice choice);

    /// <summary>
    /// An action to take at this choice before picking the activity (buy an upgrade), or null. The loop applies it, runs its
    /// detour (no activity) and asks again when the detour ends.
    /// </summary>
    WorldAction? Act(Choice choice) => null;

    /// <summary>A copy for a branch of a forked run (a policy that keeps state copies it; a stateless one is itself).</summary>
    IActivityPolicy Branch() => this;
}

/// <summary>Today's planner's Fastest (or Chosen) level pick: the most XP per hour among unlocked rows.</summary>
public sealed class FastestPolicy(IReadOnlySet<string>? chosen = null) : IActivityPolicy
{
    public PlanRow? Choose(Choice choice) => Planner.PickFastest(choice.Rows, chosen);
}

/// <summary>
/// Replays a plan's choices: the stretches of a step (row, variant and the level it ran to), in order. A stretch is
/// left once the skill reaches its end level; the last one runs on. Rolls today's planner's choices out on the event
/// loop (the equivalence gate).
/// </summary>
public sealed class ScriptPolicy(string entity, IReadOnlyList<PlanSegment> segments) : IActivityPolicy
{
    private int _at;

    public PlanRow? Choose(Choice choice)
    {
        if (segments.Count == 0) return null;
        int level = choice.Level(entity);
        while (_at < segments.Count - 1 && level >= segments[_at].ToLevel) _at++;
        var seg = segments[_at];
        return choice.Rows.FirstOrDefault(r => r.RowId == seg.RowId && r.Variant == seg.Variant);
    }

    public IActivityPolicy Branch() => new ScriptPolicy(entity, segments) { _at = _at };
}

/// <summary>
/// Something the player does at a choice besides picking an activity (EVENT_WORLD_MODEL §4.8 candidates): a snapshot
/// rewrite (an upgrade bought, its costs paid) and the <see cref="Hours"/> of detour it needs first (getting what the bank
/// lacks), during which the activity does not run.
/// </summary>
public sealed record WorldAction(string Id, string Label, double Hours, Func<WorldSnapshot, WorldSnapshot> Apply);

/// <summary>
/// What the game does without the player (EVENT_WORLD_MODEL §4.9): keeps the activity it was given, and stops when that
/// cannot run. The prediction an observed save is checked against.
/// </summary>
/// <remarks>A consumable (potion) running out does not stop the game: it goes on without it (the bare variant).</remarks>
public sealed class HoldPolicy(string rowId, string? variant) : IActivityPolicy
{
    public PlanRow? Choose(Choice c)
    {
        var held = c.Rows.FirstOrDefault(r => r.RowId == rowId && r.Variant == variant) ?? c.Rows.FirstOrDefault(r => r.RowId == rowId);
        if (held is null || held.Variant == PlanRow.NoPotion) return held;
        bool Short(PlanRow r) => r.Costs.Any(kv => kv.Value > 0 && !(c.World.Bank.TryGetValue(kv.Key, out var f) && f.Value > 1e-9));
        return Short(held) && c.Rows.FirstOrDefault(r => r.RowId == rowId && r.Variant == PlanRow.NoPotion) is { } bare && !Short(bare) ? bare : held;
    }
}

/// <summary>
/// The most XP per hour among rows that can run now: every input in the bank, or free. Null when none can (the run
/// stops). The default for a plan on what the player owns, where today's Fastest pick may name a row with no inputs.
/// </summary>
public sealed class RunnablePolicy(Func<string, bool>? isFree = null) : IActivityPolicy
{
    public PlanRow? Choose(Choice c) => Planner.PickFastest(c.Rows.Where(r => CanRun(r, c.World, isFree)).ToList());

    public static bool CanRun(PlanRow r, WorldSnapshot w, Func<string, bool>? isFree) =>
        r.Unlocked && r.Costs.All(kv => kv.Value <= 0 || (isFree?.Invoke(kv.Key) ?? false) || (w.Bank.TryGetValue(kv.Key, out var f) && f.Value > 1e-9));
}
