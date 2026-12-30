// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Saves;

namespace Melvor.Core.Progress;

public sealed record QuestBlock(string Text, string? Type = null, string? Id = null, int? Step = null);

/// <summary>
/// Which unclaimed quests the player could finish with what they've unlocked now (levels, areas, purchases…,
/// not the bank). A quest is completable when its requirements are met (earlier quests counting once they're
/// completable themselves) and, step by step in order with that step taken as active, every unfinished task's
/// goals (kill this enemy, make/gain this item, cut this tree…), condition goals and item costs can be done.
/// Levels aren't raised along the way: a step behind a level you don't have makes the quest not completable.
/// </summary>
public sealed partial class QuestPlanner(GameData data, ReverseIndex index, Skills skills, Locations locations)
{
    public const string QuestType = "Quest";

    /// <summary>Object requirement lists the game checks before an action/area/purchase can be done.</summary>
    public static readonly string[] RequirementKeys =
        ["UnlockRequirements", "Requirements", "AccessRequirements", "SecondaryRequirements", "BuyRequirements", "PurchaseRequirements"];

    /// <summary>Quests the game registers (EntityConfig Quests.Quests), in order; the data has placeholder quests too.</summary>
    public IReadOnlyList<GameObject> Registered()
    {
        if (_registered is not null) return _registered;
        var list = new List<GameObject>();
        if (data.Get(GameData.EntityConfigType, "MelvorBase:Quests") is { } cfg && cfg.Json.TryGetProperty("Quests", out var qs) && qs.ValueKind == JsonValueKind.Array)
            foreach (var q in qs.EnumerateArray())
                if (Str(q, "Id") is { } id && data.Get(QuestType, id) is { } quest) list.Add(quest);
        return _registered = list;
    }

    private List<GameObject>? _registered;

    /// <summary>Claimed quests plus every quest that could be completed in order from here.</summary>
    public IReadOnlySet<string> Completable(PlayerState state) => Plan(state).Completable;

    /// <summary>Completable quests, and for the others the first thing in the way ("Step 3: …").</summary>
    public (IReadOnlySet<string> Completable, IReadOnlyDictionary<string, string> Blocked) Plan(PlayerState state, IDictionary<string, QuestBlock>? reasons = null)
    {
        reasons?.Clear();
        var done = Registered().Select(q => q.Id).Where(state.QuestClaimed).ToHashSet(StringComparer.Ordinal);
        var blocked = new Dictionary<string, string>(StringComparer.Ordinal);
        bool changed = true;
        while (changed)
        {
            changed = false;
            var assumed = state.With(done);
            foreach (var q in Registered())
            {
                if (done.Contains(q.Id)) continue;
                if (Blocker(q, q.Id, assumed) is { } why)
                {
                    blocked[q.Id] = why.Text;
                    if (reasons is not null) reasons[q.Id] = why;
                    continue;
                }
                reasons?.Remove(q.Id);
                done.Add(q.Id);
                blocked.Remove(q.Id);
                changed = true;
            }
        }
        return (done, blocked);
    }

    /// <summary>Null when the quest can be finished; else what stops it.</summary>
    private QuestBlock? Blocker(GameObject quest, string id, PlayerState state)
    {
        if (Met(state.With(canEquip: item => Gettable(item, state)), quest.Json, "Requirements") == false)
        {
            string text = "Requirements: " + (skills.DescribeRequirements(quest) ?? "not met");
            return ConditionBlock(text, quest.Json.GetProperty("Requirements"), state);
        }
        var progress = state.Quests.GetValueOrDefault(id);
        if (!quest.Json.TryGetProperty("Steps", out var steps) || steps.ValueKind != JsonValueKind.Array) return null;
        // Items the quest has you make or loot along the way: held for later equip conditions and costs.
        var gained = new HashSet<string>(StringComparer.Ordinal);
        int i = 0;
        foreach (var step in steps.EnumerateArray())
        {
            string stepId = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool stepDone = progress?.Steps.GetValueOrDefault(stepId) == QuestStepState.Complete;
            if (step.TryGetProperty("TasksInOrder", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
            {
                int t = 0;
                foreach (var task in tasks.EnumerateArray())
                {
                    string taskId = t++.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    bool done = stepDone || progress?.Tasks.GetValueOrDefault(stepId)?.GetValueOrDefault(taskId) == QuestStepState.Complete;
                    if (!done)
                    {
                        var context = state.AtTask(id, i, t - 1);
                        var active = context.With(canEquip: item => gained.Contains(item) || Gettable(item, context));
                        if (TaskBlocker(task, active, gained) is { } why)
                            return why with { Text = $"Step {i + 1}: {why.Text}", Step = i };
                    }
                    foreach (var item in GoalItems(task)) gained.Add(item);
                }
            }
            i++;
        }
        return null;
    }

    private static IEnumerable<string> GoalItems(JsonElement task) =>
        task.TryGetProperty("Goals", out var goals) && goals.ValueKind == JsonValueKind.Array
            ? goals.EnumerateArray().Select(g => Str(Data(g), "Item")).OfType<string>() : [];

    private static QuestBlock ConditionBlock(string text, JsonElement conditions, PlayerState state)
    {
        foreach (var group in PlayerState.ConditionGroups(conditions))
        {
            if (!group.All(c => state.Check(c) == false)) continue;
            var d = Data(group[0]);
            foreach (string key in new[] { "Quest", "Item", "Enemy", "Dungeon", "ShopPurchase" })
                if (Str(d, key) is { } id) return new(text, key, id);
            break;
        }
        return new(text);
    }

    private QuestBlock? TaskBlocker(JsonElement task, PlayerState s, HashSet<string> gained)
    {
        var made = new HashSet<string>(gained, StringComparer.Ordinal);
        if (task.TryGetProperty("Goals", out var goals) && goals.ValueKind == JsonValueKind.Array)
            foreach (var g in goals.EnumerateArray())
            {
                if (!GoalDoable(g, s))
                {
                    var target = GoalObject(g);
                    return new(GoalText(g), target?.Type, target?.Id);
                }
                if (Str(Data(g), "Item") is { } item) { made.Add(item); gained.Add(item); }
            }
        if (task.TryGetProperty("ConditionGoals", out var cg) && cg.ValueKind == JsonValueKind.Array && s.AllMet(cg) == false)
            return ConditionBlock(skills.DescribeRequirements(new GameObject("", "", JsonDocument.Parse($"{{\"Requirements\":{cg.GetRawText()}}}").RootElement)) ?? "condition not met", cg, s);
        if (task.TryGetProperty("Costs", out var costs) && costs.ValueKind == JsonValueKind.Object
            && costs.TryGetProperty("Items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var c in items.EnumerateArray())
                if (Str(c, "Item") is { } item && !made.Contains(item) && !Gettable(item, s)) return new($"can't get {Name(item)} yet", "Item", item);
        return null;
    }

    private string Name(string id) => data.ById(id).Select(o => o.DisplayName).FirstOrDefault(n => n is not null) ?? Skills.Name(id);

    /// <summary>"Kill Sea Griffin", "Get True-Shot Potion (Herblore)", "Stone Debris"… with what locks it.</summary>
    private string GoalText(JsonElement goal)
    {
        var d = Data(goal);
        string? target = null;
        foreach (var key in new[] { "Item", "Enemy", "Dungeon", "Recipe", "Target", "Animal", "Course", "Event" })
            if (Str(d, key) is { } t) { target = t; break; }
        string what = target is null ? Skills.Humanize(Str(goal, "Type")) : Name(target);
        string verb = Str(goal, "Type") switch
        {
            "MelvorBase:CombatKillEnemy" => "kill ",
            "MelvorBase:CompleteDungeon" => "complete ",
            "MelvorBase:ActionGainItem" => "get ",
            _ => "",
        };
        // The level/requirement behind it, from the first object that would do it.
        string? req = null;
        if (target is not null)
        {
            var o = Str(goal, "Type") == "MelvorBase:ActionGainItem"
                ? index.SourcesOf(target).Select(e => data.Get(e.SourceType, e.SourceId)).FirstOrDefault(x => x is not null)
                : GoalObject(goal);
            if (o is not null && o.Type != "Enemy") req = skills.DescribeRequirements(o);
        }
        return verb + what + (req is null ? "" : $" (needs {req})");
    }

    private bool GoalDoable(JsonElement goal, PlayerState s)
    {
        string type = Str(goal, "Type") ?? "";
        var d = Data(goal);
        if (d.ValueKind != JsonValueKind.Object) return true;
        switch (type)
        {
            case "MelvorBase:ActionGainItem":
            {
                if (Str(d, "Item") is not { } item) return true;
                string? entity = d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object ? Str(c, "Entity") : null;
                return index.SourcesOf(item).Any(e => (entity is null || skills.GroupOf(e.SourceType, e.SourceId)?.Id == entity) && SourceDoable(e, s));
            }
            case "MelvorBase:CombatKillEnemy":
                return Str(d, "Enemy") is not { } enemy || EnemyFightable(enemy, s);
        }
        return GoalObject(goal) is not { } action || ObjectDoable(action, s);
    }

    // Recipes often share their id with their product, which has no action requirements.
    private GameObject? GoalObject(JsonElement goal)
    {
        var d = Data(goal);
        foreach (var key in new[] { "Item", "Enemy", "Dungeon", "Recipe", "Target", "Animal", "Course", "Event" })
        {
            if (Str(d, key) is not { } id) continue;
            string type = key switch
            {
                "Recipe" => Str(goal, "Type") switch
                {
                    "MelvorBase:MiningMineRock" => "MiningRecipe",
                    "MelvorBase:WoodcuttingCutTree" => "WoodcuttingRecipe",
                    "MelvorBase:FarmingPlantRecipe" => "FarmingRecipe",
                    "MelvorBase:FiremakingBurnRecipe" => "FiremakingRecipe",
                    _ => "ArtisanRecipe",
                },
                "Target" => "ThievingRecipe",
                "Animal" => "HuntingAnimal",
                "Course" => "AgilityCourse",
                "Event" => "AstrologyObservationEvent",
                _ => key,
            };
            return data.Get(type, id) ?? data.ById(id).FirstOrDefault();
        }
        return null;
    }

    /// <summary>Some way to get the item is open now (its inputs aren't followed).</summary>
    private bool Gettable(string item, PlayerState s) =>
        index.SourcesOf(item).Any(e => e.Role.IsSource() && locations.UnavailableReason(e.SourceType, e.SourceId) is null && SourceDoable(e, s));

    private bool SourceDoable(IndexEdge e, PlayerState s) => e.SourceType switch
    {
        "Enemy" => locations.LootAreasOf(e.SourceId).Any(a => ObjectDoable(a, s)),
        "Item" or QuestType => false,
        _ => ObjectDoable(data.Get(e.SourceType, e.SourceId), s),
    };

    private bool EnemyFightable(string enemy, PlayerState s) => locations.AreasOf(enemy).Any(a => ObjectDoable(a, s));

    /// <summary>Requirements and display requirements (quest-only actions show only while their step is active) met.</summary>
    public static bool ObjectDoable(GameObject? o, PlayerState s)
    {
        if (o is null) return false;
        foreach (var k in RequirementKeys)
            if (Met(s, o.Json, k) == false) return false;
        return Met(s, o.Json, "DisplayRequirements") != false;
    }

    private static bool? Met(PlayerState s, JsonElement o, string key) =>
        o.TryGetProperty(key, out var r) && r.ValueKind == JsonValueKind.Array ? s.AllMet(r) : true;

    private static JsonElement Data(JsonElement goal) =>
        goal.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;

    private static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
