using System.Text;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Core.Progress;

/// <summary>A skill's Mastery Guild standing. Ranks are a range when some tasks can't be checked yet.</summary>
public sealed record GuildStanding(
    string Skill, int TotalPoints, int PointsMin, int PointsMax,
    string? RankMin, string? RankMax, int TasksDone, int TasksUnknown, IReadOnlyList<string> UnknownConditions);

/// <summary>
/// Rebuilds Mastery Guild ranks from the save, as MasteryGuildComponent does on load: a task counts
/// when its goal is complete (saved progress/flag, or its linked task's progress), its condition goal
/// is met (evaluated here), and its trigger goal fired (saved flag). Points = category BasePoints per
/// completed task; rank = highest with points ≥ ceil(total × PointPercentRequired).
/// </summary>
public sealed class MasteryGuild(GameData data)
{
    private const string ComponentId = "MasteryGuild";

    private sealed record SavedTask(double Progress, bool GoalComplete, bool TriggerMet);

    private IReadOnlySet<string> _pets = new HashSet<string>();
    private IReadOnlyDictionary<string, ConstellationNodes> _astrology = new Dictionary<string, ConstellationNodes>();

    public IReadOnlyList<GuildStanding> Read(SaveFile save, IReadOnlySet<string>? pets = null,
        IReadOnlyDictionary<string, ConstellationNodes>? astrology = null)
    {
        var stats = save.ReadAllStatistics();
        var xp = save.ReadExperience();
        _pets = pets ?? save.ReadUnlockedPets();
        _astrology = astrology ?? save.ReadAstrology();
        var result = new List<GuildStanding>();
        foreach (var entity in data.OfType(GameData.EntityConfigType))
        {
            if (!entity.Json.TryGetProperty("MasteryGuildTasks", out var taskList) || taskList.ValueKind != JsonValueKind.Array) continue;
            var saved = save.HasComponent(entity.Id, ComponentId) ? ReadTasks(save, entity.Id) : [];
            result.Add(Evaluate(entity, taskList, saved, stats, xp));
        }
        return result;
    }

    /// <summary>MasteryGuildComponent.ReadFrom: bool hasCategory, [category], count × { task, region { bool hasGoal, [goalId, region { double progress, bool complete, bool active, … }], bool triggerMet } }.</summary>
    private static Dictionary<string, SavedTask> ReadTasks(SaveFile save, string entity)
    {
        var tasks = new Dictionary<string, SavedTask>(StringComparer.Ordinal);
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
            tasks[task] = new SavedTask(progress, complete, trigger);
        }
        return tasks;
    }

    private GuildStanding Evaluate(GameObject entity, JsonElement taskList, Dictionary<string, SavedTask> saved,
        AllStatistics stats, IReadOnlyDictionary<string, double> xp)
    {
        var tasks = taskList.EnumerateArray().Select(x => x.TryGetProperty("Id", out var id) ? id.GetString() : x.GetString())
            .OfType<string>().Select(id => data.Get("MasteryGuildTask", id)).OfType<GameObject>().ToList();
        int total = 0, min = 0, max = 0, done = 0, unknown = 0;
        var unknownKinds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            var j = task.Json;
            int points = j.TryGetProperty("Category", out var c) && c.GetString() is { } cat && data.Get("MasteryGuildCategory", cat) is { } category
                && category.Json.TryGetProperty("BasePoints", out var bp) ? bp.GetInt32() : 0;
            total += points;
            saved.TryGetValue(task.Id, out var s);

            bool? goalMet = true;
            if (j.TryGetProperty("Goal", out var goal) && goal.ValueKind == JsonValueKind.Object)
            {
                double maxProgress = goal.TryGetProperty("Data", out var gd) && gd.TryGetProperty("MaxProgress", out var mp) ? mp.GetDouble() : 1;
                double progress = s?.Progress ?? 0;
                // Linked tasks share progress (ActiveMasteryGuildTask.UpdateForLinkedTaskProgress).
                if (j.TryGetProperty("LinkedTask", out var lt) && lt.GetString() is { } linked && saved.TryGetValue(linked, out var ls))
                    progress = Math.Max(progress, ls.Progress);
                goalMet = (s?.GoalComplete ?? false) || progress >= maxProgress;
            }
            bool? conditionMet = true;
            if (j.TryGetProperty("ConditionGoal", out var cond) && cond.ValueKind == JsonValueKind.Object)
            {
                conditionMet = Condition(cond, stats, xp);
                if (conditionMet is null) unknownKinds.Add(Skills.Name(cond.GetProperty("Type").GetString()!));
            }
            bool triggerOk = !(j.TryGetProperty("TriggerGoal", out var trig) && trig.ValueKind == JsonValueKind.Object) || (s?.TriggerMet ?? false);

            bool definitelyDone = goalMet == true && conditionMet == true && triggerOk;
            bool maybeDone = goalMet == true && conditionMet != false && triggerOk;
            if (definitelyDone) { min += points; max += points; done++; }
            else if (maybeDone) { max += points; unknown++; }
        }
        return new GuildStanding(entity.Id, total, min, max, RankFor(entity, total, min), RankFor(entity, total, max), done, unknown, [.. unknownKinds]);
    }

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

    /// <summary>Evaluates a condition goal; null when this kind can't be checked from the save yet.</summary>
    private bool? Condition(JsonElement cond, AllStatistics stats, IReadOnlyDictionary<string, double> xp)
    {
        string type = cond.GetProperty("Type").GetString()!;
        var d = cond.TryGetProperty("Data", out var dd) ? dd : default;
        double Value(string k) => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        string? Str(string k) => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        if (type == "MelvorBase:Level")
        {
            string? skill = d.TryGetProperty("Component", out var comp) && comp.TryGetProperty("Entity", out var e) ? e.GetString() : null;
            return skill is not null && ExperienceTable.LevelFromXp(xp.GetValueOrDefault(skill)) >= Value("Level");
        }
        if (type == "MelvorBase:PetUnlocked" && Str("Pet") is { } pet)
            return _pets.Contains(pet);
        if (type is "MelvorBase:AstrologyMinorNodeUnlockCount" or "MelvorBase:AstrologyMajorNodeUnlockCount" && Str("Constellation") is { } con)
        {
            var nodes = _astrology.GetValueOrDefault(con);
            int count = nodes is null ? 0 : type.Contains("Minor") ? nodes.Minor.Count : nodes.Major.Count;
            return count >= Value("Count");
        }
        if (type == "MelvorBase:ValueStatistic" && Str("Statistic") is { } simple)
            return stats.Simple.GetValueOrDefault(simple) >= Value("Value");
        // "Statistic X for object Y ≥ Value": the one string field besides Statistic names the key.
        if (Str("Statistic") is { } statistic && stats.Keyed.ContainsKey(statistic))
        {
            string? key = d.EnumerateObject().Where(p => p.Name != "Statistic" && p.Value.ValueKind == JsonValueKind.String)
                .Select(p => p.Value.GetString()).FirstOrDefault();
            if (key is not null) return stats.Get(statistic, key) >= Value("Value");
        }
        return null;
    }
}
