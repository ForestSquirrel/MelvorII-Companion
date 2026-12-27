// SPDX-License-Identifier: MIT
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>Whether a source can be used: now, once quests you can finish from here are done, or not.</summary>
internal enum Access { Open, AfterQuests, Locked }

/// <summary>
/// Save-wide unlock state, rebuilt when the save changes: the player's state, the quests they could finish
/// (<see cref="QuestPlanner"/>) and the state with those claimed. Without a save everything is open.
/// </summary>
internal sealed class Unlocks(Lookups lk, SaveWatcher? save)
{
    public sealed record Snapshot(SaveFile Save, PlayerState State, PlayerState WithQuests,
        IReadOnlySet<string> Completable, IReadOnlyDictionary<string, string> Blocked);

    private Snapshot? _snap;
    private readonly object _lock = new();

    public QuestPlanner Planner { get; } = new(lk.Data, lk.Index, lk.Skills, lk.Locations);

    public Snapshot? Current
    {
        get
        {
            var current = save?.Current;
            if (current is null) return null;
            lock (_lock)
            {
                if (_snap is { } s && ReferenceEquals(s.Save, current)) return s;
                var state = new PlayerState(current, lk.Data);
                var (completable, blocked) = Planner.Plan(state);
                return _snap = new Snapshot(current, state, state.With(completable), completable, blocked);
            }
        }
    }

    /// <summary>An action, area, dungeon or purchase: its requirements now, or with completable quests claimed.</summary>
    public Access Of(GameObject? o)
    {
        if (Current is not { } s || o is null) return Access.Open;
        if (QuestPlanner.ObjectDoable(o, s.State)) return Access.Open;
        return QuestPlanner.ObjectDoable(o, s.WithQuests) ? Access.AfterQuests : Access.Locked;
    }

    /// <summary>Best access over a set (any open wins over after-quests over locked).</summary>
    public static Access Best(IEnumerable<Access> all)
    {
        var best = Access.Locked;
        foreach (var a in all)
            if (a < best) best = a;
        return best;
    }

    /// <summary>An enemy's drops: some loot area you can enter.</summary>
    public Access Enemy(string enemyId) => Current is null ? Access.Open : Best(lk.Locations.LootAreasOf(enemyId).Select(Of));

    /// <summary>A quest's rewards: once, if unclaimed and finishable.</summary>
    public Access Quest(string questId) => Current is not { } s ? Access.Open
        : s.State.QuestClaimed(questId) ? Access.Locked
        : s.Completable.Contains(questId) ? Access.AfterQuests : Access.Locked;

    /// <summary>
    /// A way to get an item, by its source kind (null: can't tell, e.g. opening a chest). Skill actions with a
    /// calculator row use the row's own unlock (levels, toolbelt…) and fall back to quests when that's what's missing.
    /// </summary>
    public Access? Source(IndexEdge e, RateEntry? rate)
    {
        if (Current is null) return null;
        switch (e.SourceType)
        {
            case "Enemy": return Enemy(e.SourceId);
            case "Item": return null;
            case QuestPlanner.QuestType: return Quest(e.SourceId);
        }
        var o = lk.Data.Get(e.SourceType, e.SourceId);
        var access = Of(o);
        if (rate is not null && !rate.Unlocked && access == Access.Open) return Access.Locked; // level or other calculator lock
        if (rate is not null && rate.Unlocked) return Access.Open;
        return access;
    }
}
