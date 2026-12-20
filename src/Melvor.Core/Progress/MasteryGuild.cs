using System.Text;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Core.Progress;

/// <summary>A skill's Mastery Guild standing. Ranks are a range when some tasks can't be checked yet.</summary>
public sealed record GuildStanding(
    string Skill, int TotalPoints, int PointsMin, int PointsMax,
    string? RankMin, string? RankMax, int TasksDone, int TasksUnknown, IReadOnlyList<string> UnknownConditions);

/// <summary>Saved state of one mastery guild task (goal progress + flag, trigger flag).</summary>
public sealed record SavedMasteryTask(double Progress, bool GoalComplete, bool TriggerMet);

/// <summary>A task as the game evaluates it: what is met and whether it is complete.</summary>
public sealed record MasteryTaskInfo(
    string TaskId, string CategoryId, int BasePoints,
    bool HasGoal, double? GoalProgress, double? GoalMax, bool GoalComplete,
    bool HasCondition, bool? ConditionMet, double? ConditionProgress, double? ConditionMax,
    bool HasTrigger, bool TriggerMet,
    /// <summary>Complete: true/false; null when a condition can't be checked yet.</summary>
    bool? Complete);

/// <summary>A skill's full mastery guild state (standing + per-task detail).</summary>
public sealed record MasteryGuildInfo(
    string Skill, int TotalPoints, int PointsMin, int PointsMax,
    string? RankMin, string? RankMax, int TasksDone, int TasksUnknown,
    IReadOnlyList<string> UnknownConditions,
    IReadOnlyList<MasteryTaskInfo> Tasks);

/// <summary>
/// Rebuilds Mastery Guild ranks from the save, as MasteryGuildComponent does on load: a task counts
/// when its goal is complete (saved progress/flag, or its linked task's progress), its condition goal
/// is met (evaluated here), and its trigger goal fired (saved flag). Points = category BasePoints per
/// completed task; rank = highest with points ≥ ceil(total × PointPercentRequired).
/// </summary>
public sealed class MasteryGuild(GameData data)
{
    public const string ComponentId = "MasteryGuild";

    public IReadOnlyList<GuildStanding> Read(SaveFile save, PlayerState? state = null) =>
        Analyze(save, state).Select(Standing).ToList();

    /// <summary>Full per-skill state, reading task progress straight from the save.</summary>
    public IReadOnlyList<MasteryGuildInfo> Analyze(SaveFile save, PlayerState? state = null) =>
        Analyze(ReadAllTasks(save), state ?? new PlayerState(save));

    /// <summary>Full per-skill state from already-read task progress (e.g. the SaveWatcher cache).</summary>
    public IReadOnlyList<MasteryGuildInfo> Analyze(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SavedMasteryTask>> saved, PlayerState state)
    {
        var result = new List<MasteryGuildInfo>();
        foreach (var entity in data.OfType(GameData.EntityConfigType))
        {
            if (!entity.Json.TryGetProperty("MasteryGuildTasks", out var taskList) || taskList.ValueKind != JsonValueKind.Array)
                continue;
            saved.TryGetValue(entity.Id, out var tasks);
            result.Add(Evaluate(entity, taskList, tasks ?? new Dictionary<string, SavedMasteryTask>(), state));
        }
        return result;
    }

    public static GuildStanding Standing(MasteryGuildInfo g) =>
        new(g.Skill, g.TotalPoints, g.PointsMin, g.PointsMax, g.RankMin, g.RankMax, g.TasksDone, g.TasksUnknown, g.UnknownConditions);

    /// <summary>Re-evaluate just the skill affected by a projected task or level change.</summary>
    public MasteryGuildInfo? AnalyzeSkill(string skill, IReadOnlyDictionary<string, SavedMasteryTask> tasks, PlayerState state) =>
        data.Get(GameData.EntityConfigType, skill) is { } entity
        && entity.Json.TryGetProperty("MasteryGuildTasks", out var list) && list.ValueKind == JsonValueKind.Array
            ? Evaluate(entity, list, tasks, state) : null;

    /// <summary>MasteryGuildComponent.ReadFrom: bool hasCategory, [category], count × { task, region { bool hasGoal, [goalId, region { double progress, bool complete, bool active, … }], bool triggerMet } }.</summary>
    public static IReadOnlyDictionary<string, SavedMasteryTask> ReadTasks(SaveFile save, string entity)
    {
        var tasks = new Dictionary<string, SavedMasteryTask>(StringComparer.Ordinal);
        using var r = save.OpenComponent(entity, ComponentId);
        if (r.ReadBoolean()) r.ReadString();
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string task = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            using var t = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
            double progress = 0;
            bool complete = false;
            if (t.ReadBoolean())
            {
                t.ReadString(); // goal id
                byte[] goal = t.ReadBytes(t.ReadInt32());
                if (goal.Length >= 9)
                {
                    progress = BitConverter.ToDouble(goal, 0);
                    complete = goal[8] != 0;
                }
            }
            bool trigger = t.BaseStream.Position < region.Length && t.ReadBoolean();
            tasks[task] = new SavedMasteryTask(progress, complete, trigger);
        }
        return tasks;
    }

    /// <summary>Every entity's saved mastery task progress, for the SaveWatcher to cache.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, SavedMasteryTask>> ReadAllTasks(SaveFile save)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, SavedMasteryTask>>(StringComparer.Ordinal);
        foreach (var (entity, comps) in save.Entities)
            if (comps.ContainsKey(ComponentId))
                result[entity] = ReadTasks(save, entity);
        return result;
    }

    private MasteryGuildInfo Evaluate(GameObject entity, JsonElement taskList, IReadOnlyDictionary<string, SavedMasteryTask> saved, PlayerState state)
    {
        var tasks = taskList.EnumerateArray().Select(x => x.TryGetProperty("Id", out var id) ? id.GetString() : x.GetString())
            .OfType<string>().Select(id => data.Get("MasteryGuildTask", id)).OfType<GameObject>().ToList();
        int total = 0, min = 0, max = 0, done = 0, unknown = 0;
        var unknownKinds = new SortedSet<string>(StringComparer.Ordinal);
        var taskInfos = new List<MasteryTaskInfo>(tasks.Count);
        foreach (var task in tasks)
        {
            var j = task.Json;
            int points = j.TryGetProperty("Category", out var c) && c.GetString() is { } cat && data.Get("MasteryGuildCategory", cat) is { } category
                && category.Json.TryGetProperty("BasePoints", out var bp) ? bp.GetInt32() : 0;
            total += points;
            saved.TryGetValue(task.Id, out var s);

            bool hasGoal = j.TryGetProperty("Goal", out var goal) && goal.ValueKind == JsonValueKind.Object;
            double? goalProgress = null, goalMax = null;
            bool goalComplete = true;
            if (hasGoal)
            {
                double maxProgress = goal.TryGetProperty("Data", out var gd) && gd.TryGetProperty("MaxProgress", out var mp) ? mp.GetDouble() : 1;
                double progress = s?.Progress ?? 0;
                // Linked tasks share progress (ActiveMasteryGuildTask.UpdateForLinkedTaskProgress).
                if (j.TryGetProperty("LinkedTask", out var lt) && lt.GetString() is { } linked && saved.TryGetValue(linked, out var ls))
                    progress = Math.Max(progress, ls.Progress);
                goalProgress = progress;
                goalMax = maxProgress;
                goalComplete = (s?.GoalComplete ?? false) || progress >= maxProgress;
            }

            bool hasCondition = j.TryGetProperty("ConditionGoal", out var cond) && cond.ValueKind == JsonValueKind.Object;
            bool? conditionMet = true;
            double? condProgress = null, condMax = null;
            if (hasCondition)
            {
                conditionMet = state.Check(cond);
                if (state.Progress(cond) is { } cp) (condProgress, condMax) = (cp.Current, cp.Target);
                if (conditionMet is null) unknownKinds.Add(Skills.Name(cond.GetProperty("Type").GetString()!));
            }

            bool hasTrigger = j.TryGetProperty("TriggerGoal", out var trig) && trig.ValueKind == JsonValueKind.Object;
            bool triggerMet = !hasTrigger || (s?.TriggerMet ?? false);

            bool definitelyDone = goalComplete && conditionMet == true && triggerMet;
            bool maybeDone = goalComplete && conditionMet != false && triggerMet;
            if (definitelyDone) { min += points; max += points; done++; }
            else if (maybeDone) { max += points; unknown++; }

            taskInfos.Add(new MasteryTaskInfo(task.Id,
                j.TryGetProperty("Category", out var cc) && cc.GetString() is { } cid ? cid : "",
                points, hasGoal, goalProgress, goalMax, goalComplete, hasCondition, conditionMet, condProgress, condMax, hasTrigger, triggerMet,
                definitelyDone ? true : maybeDone ? null : false));
        }
        return new MasteryGuildInfo(entity.Id, total, min, max,
            RankFor(entity, total, min), RankFor(entity, total, max), done, unknown, [.. unknownKinds], taskInfos);
    }

    /// <summary>Points a rank needs: ceil(total × PointPercentRequired) (MasteryGuildComponent.GetPointsForRank).</summary>
    public static int PointsForRank(GameData data, string rank, int total) =>
        data.Get("MasteryGuildRank", rank) is { } r && r.Json.TryGetProperty("PointPercentRequired", out var p)
            ? (int)Math.Ceiling(total * p.GetDouble()) : int.MaxValue;

    /// <summary>Highest rank with points ≥ ceil(total × PointPercentRequired) (MasteryGuildComponent.GetRankForPoints).</summary>
    private string? RankFor(GameObject entity, int total, int points)
    {
        if (!entity.Json.TryGetProperty("MasteryGuildRanks", out var ranks)) return null;
        var ordered = ranks.EnumerateArray()
            .Select(x => x.TryGetProperty("Id", out var id) ? id.GetString() : x.GetString()).OfType<string>()
            .Select(id => data.Get("MasteryGuildRank", id)).OfType<GameObject>()
            .OrderBy(r => r.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0).ToList();
        if (ordered.Count == 0) return null;
        var current = ordered[0];
        for (int i = 1; i < ordered.Count; i++)
        {
            double pct = ordered[i].Json.GetProperty("PointPercentRequired").GetDouble();
            if (points < Math.Ceiling(total * pct)) break;
            current = ordered[i];
        }
        return current.Id;
    }
}
