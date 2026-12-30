// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Saves;

namespace Melvor.Core.Progress;

/// <summary>One route through the remaining tasks, in play order. Links to earlier outputs use the task key.</summary>
public sealed record GuideQuest(string Id, string Name, IReadOnlyList<GuideTask> Tasks);
public sealed record GuideTask(string Key, int Step, int Task, IReadOnlyList<GuideNode> Goals);
public sealed record GuideNode(string Label, string Status, IReadOnlyList<GuideNode> Children,
    string? Type = null, string? Id = null, string? Icon = null, string? From = null,
    double? Target = null, double? Current = null);

public sealed partial class QuestPlanner
{
    /// <summary>Build only on demand. The list's inexpensive unlock check doesn't walk ingredients.</summary>
    public IReadOnlyList<GuideQuest>? Guide(string id, PlayerState? state, IReadOnlyDictionary<string, long> stock)
    {
        if (Registered().FirstOrDefault(q => q.Id == id) is not { } quest) return null;
        return new GuideBuilder(this, data, index, skills, locations, state, stock).Build(quest);
    }

    private sealed class GuideBuilder(QuestPlanner planner, GameData data, ReverseIndex index, Skills skills,
        Locations locations, PlayerState? saved, IReadOnlyDictionary<string, long> stock)
    {
        private readonly List<GuideQuest> _quests = [];
        private readonly HashSet<string> _visited = [];
        private readonly HashSet<string> _claimed = [];
        private readonly HashSet<string> _path = [];
        private readonly HashSet<(string Type, string Id)> _actions = [];
        private readonly HashSet<string> _purchases = [];
        private readonly Dictionary<string, int> _levels = [];
        private readonly Dictionary<string, double> _bank = stock.ToDictionary(p => p.Key, p => (double)p.Value);
        private readonly Dictionary<string, (double Amount, string Task)> _made = [];
        private PlayerState? _state;
        private string _task = "";
        private int _remaining;

        public IReadOnlyList<GuideQuest> Build(GameObject quest)
        {
            _state = saved;
            Visit(quest, reference: saved?.QuestClaimed(quest.Id) == true);
            return _quests;
        }

        private static IEnumerable<JsonElement> Array(JsonElement e, string key) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray() : [];

        private static int Number(JsonElement e, string key, int fallback = 1) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number
                ? v.GetInt32() : fallback;

        private void Visit(GameObject quest, bool reference = false)
        {
            if (!_visited.Add(quest.Id)) return;
            var progress = reference ? null : saved?.Quests.GetValueOrDefault(quest.Id);
            var tasks = new List<GuideTask>();
            if (progress?.State is QuestState.Completed or QuestState.Claimed)
            {
                if (progress.State == QuestState.Completed)
                    tasks.Add(new(quest.Id, 0, 0, [new("Claim the quest reward", "action", [])]));
            }
            else
            {
                var requirements = new List<GuideNode>();
                foreach (var group in Groups(quest.Json))
                {
                    if (group.Count == 1 && Str(group[0], "Type") == "MelvorBase:QuestComplete"
                        && Str(Data(group[0]), "Quest") is { } id && data.Get(QuestType, id) is { } previous)
                    {
                        if (reference) requirements.Add(Condition(group));
                        else if (saved?.QuestClaimed(id) != true) Visit(previous);
                        if (!reference && !_claimed.Contains(id) && saved?.QuestClaimed(id) != true)
                            requirements.Add(new("Circular quest requirement", "unknown", []));
                    }
                    else requirements.Add(Condition(group));
                }
                if (requirements.Count > 0) tasks.Add(new(quest.Id, 0, 0, requirements));
                foreach (var (i, step) in Array(quest.Json, "Steps").Index())
                {
                    string sid = Str(step, "Id") ?? $"{i}";
                    if (progress?.Steps.GetValueOrDefault(sid) == QuestStepState.Complete) continue;
                    foreach (var (t, task) in Array(step, "TasksInOrder").Index())
                    {
                        string tid = Str(task, "Id") ?? $"{t}";
                        if (progress?.Tasks.GetValueOrDefault(sid)?.GetValueOrDefault(tid) == QuestStepState.Complete) continue;
                        _task = $"{quest.Id}/{sid}/{tid}";
                        _state = saved?.With(_claimed).AtTask(quest.Id, i, t);
                        _remaining = 160;
                        var goals = Array(task, "Goals").Select(Goal).ToList();
                        if (task.TryGetProperty("ConditionGoals", out var cg) && cg.ValueKind == JsonValueKind.Array)
                            goals.AddRange(PlayerState.ConditionGroups(cg).Select(Condition));
                        if (task.TryGetProperty("Costs", out var costs))
                            foreach (string type in new[] { "Item", "Currency" })
                                foreach (var c in Array(costs, type == "Item" ? "Items" : "Currencies"))
                                    if (Str(c, type) is { } item)
                                        goals.Add(Need(item, Number(c, "Quantity"), "Give", type: type));
                        tasks.Add(new(_task, i + 1, t + 1, goals));
                    }
                }
            }
            _quests.Add(new(quest.Id, quest.DisplayName ?? Skills.Name(quest.Id), tasks));
            // Only later quests may spend guaranteed rewards. Never finance a quest with its own reward.
            if (!reference && tasks.Count > 0 && quest.Json.TryGetProperty("Rewards", out var rewards))
            {
                _task = tasks[^1].Key;
                foreach (var reward in Array(rewards, "Items"))
                    if (Str(reward, "Item") is { } item) Credit(item, Number(reward, "Quantity"));
                foreach (var reward in Array(rewards, "Currency"))
                    if (Str(reward, "Currency") is { } currency) Credit(currency, Number(reward, "Quantity"));
            }
            _claimed.Add(quest.Id);
            _state = saved?.With(_claimed);
        }

        private GuideNode Goal(JsonElement goal)
        {
            var d = Data(goal);
            int count = Number(d, "MaxProgress");
            string? type = Str(goal, "Type");
            if (planner.GoalObject(goal) is not { } action)
                return new(Skills.Humanize(type), "unknown", []);
            if (action.Type == "Item")
            {
                string? entity = d.TryGetProperty("Component", out var c) ? Str(c, "Entity") : null;
                var gain = Need(action.Id, count, "Gain", gain: true, entity: entity);
                Credit(action.Id, count);
                return gain;
            }
            string verb = type switch
            {
                "MelvorBase:ArtisanCreateRecipe" => "Craft",
                "MelvorBase:CombatKillEnemy" => "Kill",
                "MelvorBase:CompleteDungeon" or "MelvorBase:AgilityCompleteCourse" => "Complete",
                "MelvorBase:MiningMineRock" => "Mine",
                "MelvorBase:WoodcuttingCutTree" => "Cut",
                "MelvorBase:FiremakingBurnRecipe" => "Burn",
                "MelvorBase:FarmingPlantRecipe" => "Plant",
                "MelvorBase:HuntingTrapAnimal" => "Trap",
                "MelvorBase:ThievingPickpocketTarget" => "Pickpocket",
                "MelvorBase:AstrologyObserveEvent" => "Observe",
                _ => Skills.Humanize(type),
            };
            var children = Requirements(action, count);
            if (Str(d, "PlayerCombatStyle") is { } style && children.All(n => !n.Label.Contains(Skills.Name(style))))
                children.Add(new($"Use {Skills.Name(style)}", "action", []));
            if (type == "MelvorBase:ArtisanCreateRecipe" && index.MainOutputOf(action.Type, action.Id) is { } output)
                Credit(output, count);
            return ActionNode(action, $"{verb} {Quantity(count)}", children);
        }

        private void Credit(string item, double count) => _made[item] = (_made.GetValueOrDefault(item).Amount + count, _task);

        private static string Quantity(double n) => n > 1 ? $"{n:0} × " : "";

        private GuideNode ActionNode(GameObject action, string prefix, List<GuideNode> children)
        {
            string? product = action.Type is "Enemy" or "Dungeon" or "CombatArea" or "Item" ? null : index.MainOutputOf(action.Type, action.Id);
            return new(prefix + (action.DisplayName ?? Skills.Name(action.Id)), "action", children,
                product is null ? action.Type : "Item", product ?? action.Id, action.Type is "Dungeon" or "CombatArea" ? null : action.Icon);
        }

        // Spend a stack only once across sibling recipes. Equipment remains available for later tasks.
        private GuideNode Need(string id, double amount, string verb = "", bool gain = false,
            bool equip = false, string? entity = null, string type = "Item")
        {
            var obj = data.Get(type, id);
            string label = (verb.Length == 0 ? "" : verb + " ") + Quantity(amount) + (obj?.DisplayName ?? Skills.Name(id));
            var made = _made.GetValueOrDefault(id);
            double planned = gain ? 0 : Math.Min(made.Amount, amount);
            double have = gain ? 0 : Math.Min(_bank.GetValueOrDefault(id), amount - planned);
            if (!gain && !equip)
            {
                if (planned > 0) _made[id] = (made.Amount - planned, made.Task);
                if (have > 0) _bank[id] -= have;
            }
            double missing = amount - have - planned;
            var children = new List<GuideNode>();
            string status = gain ? "action" : missing > 0 ? "needed" : planned > 0 ? "planned" : "met";
            if (missing > 0 && type == "Item")
            {
                if (_path.Count >= 12 || --_remaining < 0 || !_path.Add(id))
                    children.Add(new("Check other sources", "unknown", []));
                else
                {
                    var route = Source(id, missing, entity);
                    if (route is not null) children.Add(route);
                    else children.Add(new("Check sources for this item", "unknown", []));
                    _path.Remove(id);
                }
            }
            return new(label, status, children, type, id, obj?.Icon, planned > 0 && made.Task != _task ? made.Task : null,
                amount, saved is null || gain ? null : have);
        }

        // A parent recipe may already require the level for an ingredient's recipe.
        private bool Open(GameObject action) => Groups(action.Json).All(group => group.Any(r =>
            _state?.Check(r) == true || Str(r, "Type") == "MelvorBase:Level" &&
            Data(r).TryGetProperty("Component", out var c) && Str(c, "Entity") is { } skill &&
            _levels.GetValueOrDefault(skill) >= Number(Data(r), "Level")));

        private int Rank(GameObject action, IndexEdge edge)
        {
            // An enemy's own requirement list usually says nothing about access to its area.
            bool open = Open(action) && (action.Type != "Enemy" || locations.LootAreasOf(action.Id).Any(Open));
            if (action.Type == "Item") return _bank.GetValueOrDefault(action.Id) > 0 ? 0 : 7;
            bool direct = edge.Role == EdgeRole.Produces && edge.Chance is not < 1;
            if (direct && open) return 1;
            if (open && action.Type != "Dungeon") return 2;
            if (direct) return 3;
            if (open) return 4;
            return action.Type is "Enemy" or "Dungeon" ? 6 : 5;
        }

        private GuideNode? Source(string id, double missing, string? entity)
        {
            // Quest rewards are one-off and may require the very item being resolved.
            // Prefer an open method, then ordinary production over random drops.
            var ways = index.SourcesOf(id)
                .Where(e => e.SourceType != QuestType && locations.UnavailableReason(e.SourceType, e.SourceId) is null)
                .Where(e => entity is null || (entity == "MelvorBase:Combat" && e.SourceType == "Enemy")
                    || skills.GroupOf(e.SourceType, e.SourceId)?.Id == entity)
                .Where(e => e.SourceType != "Item" || e.Path.Contains("Openable", StringComparison.Ordinal) && !_path.Contains(e.SourceId))
                .Select(e => (Edge: e, Action: data.Get(e.SourceType, e.SourceId)))
                .Where(x => x.Action is not null && !index.InputsOf(x.Edge.SourceType, x.Edge.SourceId).Any(i => _path.Contains(i.TargetId)))
                .OrderBy(x => Rank(x.Action!, x.Edge))
                .ThenBy(x => x.Edge.SourceId != id)
                .ThenBy(x => Groups(x.Action!.Json).SelectMany(g => g).Where(r => Str(r, "Type") == "MelvorBase:Level")
                    .Select(r => Number(Data(r), "Level")).DefaultIfEmpty().Max())
                .ThenByDescending(x => x.Edge.Chance ?? 1);
            foreach (var (edge, source) in ways)
            {
                var action = source!;
                if (action.Type == "Enemy" && !locations.LootAreasOf(action.Id).Any()) continue;
                if (_state is not null && action.Json.TryGetProperty("DisplayRequirements", out var display)
                    && Array(action.Json, "DisplayRequirements").Any(r => Str(r, "Type") == "MelvorBase:QuestStepActive")
                    && _state.AllMet(display) == false) continue;
                double per = AcquisitionTree.PerAction(edge);
                if (per <= 0) continue;
                bool random = edge.Chance is < 1 || edge.MinQuantity != edge.MaxQuantity;
                double times = Math.Ceiling(missing / per);
                if (action.Type == "Item")
                    return new("Open " + (action.DisplayName ?? Skills.Name(action.Id)) + (random ? " · random drop" : ""),
                        "action", [Need(action.Id, random ? 1 : times)], "Item", action.Id, action.Icon);
                var inputs = Requirements(action, times, loot: true);
                string method = action.Type switch
                {
                    "Enemy" => "Defeat ",
                    "Dungeon" => "Complete ",
                    "ShopPurchase" => "Buy ",
                    _ => skills.GroupOf(action.Type, action.Id) is { } skill ? Skills.Name(skill.Id) + " · " : "",
                };
                var node = ActionNode(action, method, inputs);
                return random ? node with { Label = node.Label + " · random drop" } : node;
            }
            return null;
        }

        private static IEnumerable<List<JsonElement>> Groups(JsonElement json)
        {
            foreach (string key in RequirementKeys.Append("DisplayRequirements"))
                if (json.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var group in PlayerState.ConditionGroups(list)) yield return group;
        }

        private List<GuideNode> Requirements(GameObject action, double times, bool loot = false)
        {
            if (_actions.Count >= 12 || !_actions.Add((action.Type, action.Id)))
                return [new("Check requirements in game", "unknown", [])];
            var nodes = new List<GuideNode>();
            foreach (var group in Groups(action.Json))
            {
                // A recipe's own task gate is implicit in its position in the guide.
                if (group.Any(r => Str(r, "Type") is "MelvorBase:QuestStepActive" or "MelvorBase:QuestTaskGoalActive" && _state?.Check(r) == true)) continue;
                nodes.Add(Condition(group));
            }
            if (action.Type == "Enemy")
            {
                var areas = loot ? locations.LootAreasOf(action.Id) : locations.AreasOf(action.Id);
                var area = areas.OrderByDescending(Open).FirstOrDefault();
                if (area is not null)
                    nodes.Add(ActionNode(area, "In ", Requirements(area, 1)));
            }
            foreach (var input in index.InputsOf(action.Type, action.Id))
            {
                if (input.TargetType is not ("Item" or "Currency") || input.Cost is CostKind.Automation or CostKind.Upkeep) continue;
                double need = (input.Quantity ?? input.MinQuantity ?? 1) * (input.Cost == CostKind.PerAction ? times : 1);
                nodes.Add(Need(input.TargetId, Math.Ceiling(need), type: input.TargetType));
            }
            _actions.Remove((action.Type, action.Id));
            return nodes;
        }

        private GuideNode Condition(List<JsonElement> group)
        {
            if (group.Count == 1)
            {
                var d = Data(group[0]);
                if (Str(group[0], "Type") == "MelvorBase:Level" && d.TryGetProperty("Component", out var c)
                    && Str(c, "Entity") is { } skill)
                    _levels[skill] = Math.Max(_levels.GetValueOrDefault(skill), Number(d, "Level"));
                return Condition(group[0]);
            }
            foreach (var r in group)
                if (_state?.Check(r) == true) return Condition(r);
            return new("Any one of these", "choice", group.Select(Condition).ToList());
        }

        private GuideNode Condition(JsonElement r)
        {
            string tag = Str(r, "Type") ?? "";
            var d = Data(r);
            bool? met = _state?.Check(r);
            var progress = _state?.Progress(r);
            string? item = Str(d, "Item");
            string? enemy = Str(d, "Enemy");
            string? dungeon = Str(d, "Dungeon");
            string? quest = Str(d, "Quest");
            string? skill = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Component", out var c) ? Str(c, "Entity") : null;
            bool level = tag == "MelvorBase:Level" && skill is not null;
            string label = level ? $"{Skills.Name(skill!)} {Number(d, "Level")}" : skills.DescribeRequirement(tag, d);
            string? type = level ? "Skill" : item is not null ? "Item" : enemy is not null ? "Enemy"
                : dungeon is not null ? "Dungeon" : quest is not null ? "Quest" : null;
            var children = new List<GuideNode>();
            if (met != true && item is not null && tag is "MelvorBase:ToolbeltItemEquipped" or "MelvorBase:EquipmentItemEquipped")
            {
                label = "Equip " + planner.Name(item) + (tag == "MelvorBase:ToolbeltItemEquipped" ? " on toolbelt" : "");
                children.Add(Need(item, 1, equip: true));
            }
            if (met != true && enemy is not null && locations.AreasOf(enemy)
                .Where(a => !_actions.Contains((a.Type, a.Id))).OrderByDescending(Open).FirstOrDefault() is { } area)
                children.Add(ActionNode(area, "In ", Requirements(area, 1)));
            if (met != true && dungeon is not null && data.Get("Dungeon", dungeon) is { } instance)
                children.AddRange(Requirements(instance, 1));
            if (met != true && Str(d, "ShopPurchase") is { } shop && data.Get("ShopPurchase", shop) is { } purchase
                && _purchases.Add(shop))
                children.AddRange(Requirements(purchase, Number(d, "Amount")));
            return new(label, met switch { true => "met", false => "needed", _ => "unknown" }, children, type,
                level ? skill : item ?? enemy ?? dungeon ?? quest, level ? Skills.Icon(skill!) : null,
                Target: progress?.Target, Current: progress?.Current);
        }
    }
}
