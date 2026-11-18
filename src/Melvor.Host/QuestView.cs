using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// The Quests workspace: every quest the game registers, its saved state, its steps in order and what
/// each needs (goals, item costs, conditions), plus whether it can be finished from here.
/// </summary>
internal sealed class QuestView(Lookups lk, SaveWatcher? save)
{
    private QuestPlanner Planner => Unlocks?.Planner ?? throw new InvalidOperationException("planner not wired");
    public Unlocks? Unlocks { get; set; }

    private GameData Data => lk.Data;
    private Skills Skills => lk.Skills;

    public IReadOnlyList<QuestDto> List()
    {
        var state = Unlocks?.Current?.State ?? (save?.Current is { } s ? new PlayerState(s) : null);
        var (completable, blocked) = state is null
            ? (new HashSet<string>(), new Dictionary<string, string>(StringComparer.Ordinal))
            : Planner.Plan(state);

        var list = new List<QuestDto>();
        foreach (var q in Planner.Registered().OrderBy(q => q.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? Name(cat) : "")
                 .ThenBy(q => IndexOf(q.Id)))
        {
            var progress = state?.Quests.GetValueOrDefault(q.Id);
            string questState = progress?.State.ToString() ?? QuestState.Unstarted.ToString();
            list.Add(new QuestDto(
                q.Id, q.DisplayName ?? Skills.Name(q.Id), q.Icon, Category(q), Lookups.PlainText(Description(q)),
                questState, Skills.DescribeRequirements(q), completable.Contains(q.Id),
                blocked.GetValueOrDefault(q.Id), Steps(q, progress)));
        }
        return list;
    }

    private int IndexOf(string questId)
    {
        int i = 0;
        foreach (var q in Planner.Registered())
        {
            if (q.Id == questId) return i;
            i++;
        }
        return int.MaxValue;
    }

    private string Category(GameObject q) => q.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? Name(cat) : "";

    private string? Description(GameObject q) => q.Json.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;

    private string Name(string id) => lk.NameOf(id);

    private IReadOnlyList<QuestStepDto> Steps(GameObject q, QuestProgress? progress)
    {
        var result = new List<QuestStepDto>();
        if (!q.Json.TryGetProperty("Steps", out var steps) || steps.ValueKind != JsonValueKind.Array) return result;
        int i = 0;
        foreach (var step in steps.EnumerateArray())
        {
            string stepId = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string desc = step.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? Lookups.PlainText(d.GetString() ?? "") ?? "" : "";
            var goals = new List<string>();
            if (step.TryGetProperty("TasksInOrder", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
                foreach (var task in tasks.EnumerateArray())
                    goals.AddRange(TaskLines(task));
            string stepState = progress is null ? "Inactive" : StepState(progress, stepId);
            result.Add(new QuestStepDto(stepId, desc, stepState, goals));
            i++;
        }
        return result;
    }

    /// <summary>The saved step state, with the active step shown while the quest is in progress.</summary>
    private static string StepState(QuestProgress progress, string stepId)
    {
        var st = progress.Steps.GetValueOrDefault(stepId);
        if (st == QuestStepState.Complete) return "Complete";
        if (progress.State == QuestState.Claimed || progress.State == QuestState.Completed) return "Complete";
        if (progress.State == QuestState.InProgress && st == QuestStepState.Active) return "Active";
        return "Inactive";
    }

    private IReadOnlyList<string> TaskLines(JsonElement task)
    {
        var lines = new List<string>();
        if (task.TryGetProperty("Goals", out var goals) && goals.ValueKind == JsonValueKind.Array)
            foreach (var g in goals.EnumerateArray())
                lines.Add(GoalLine(g));
        if (task.TryGetProperty("Costs", out var costs) && costs.ValueKind == JsonValueKind.Object
            && costs.TryGetProperty("Items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var c in items.EnumerateArray())
                if (Str(c, "Item") is { } item)
                    lines.Add($"Give {Name(item)} ×{Num(c, "Quantity"):0}");
        if (task.TryGetProperty("ConditionGoals", out var cg) && cg.ValueKind == JsonValueKind.Array && cg.GetArrayLength() > 0)
        {
            using var doc = JsonDocument.Parse($"{{\"Requirements\":{cg.GetRawText()}}}");
            var req = Skills.DescribeRequirements(new GameObject("", "", doc.RootElement));
            if (req is not null) lines.Add(req);
        }
        return lines;
    }

    private string GoalLine(JsonElement goal)
    {
        string type = Str(goal, "Type") ?? "";
        var d = goal.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        double max = Num(d, "MaxProgress");
        string qty = max > 1 ? $" ×{max:0}" : "";
        string? target = null;
        foreach (var key in new[] { "Item", "Enemy", "Dungeon", "Recipe", "Target", "Animal", "Course", "Event" })
            if (Str(d, key) is { } t) { target = t; break; }
        string name = target is null ? Skills.Humanize(type) : Name(target);
        return type switch
        {
            "MelvorBase:CombatKillEnemy" => $"Kill {name}{qty}",
            "MelvorBase:CompleteDungeon" => $"Complete {name}{qty}",
            "MelvorBase:ActionGainItem" => $"Get {name}{qty}{(SkillOf(d) is { } s ? $" ({s})" : "")}",
            _ => $"{Skills.Humanize(type)}{(target is null ? "" : $" {name}")}{qty}",
        };
    }

    private string? SkillOf(JsonElement d)
    {
        if (d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object && Str(c, "Entity") is { } entity)
            return Skills.Name(entity);
        return null;
    }

    private static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double Num(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
