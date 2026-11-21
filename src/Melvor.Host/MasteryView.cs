using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;

namespace Melvor.Host;

/// <summary>
/// The Mastery workspace: per skill, the mastery guild task list with saved progress and completion,
/// the categories and their base points, and the ranks with their rewards and progress.
/// </summary>
internal sealed class MasteryView(Lookups lk, SaveWatcher? save)
{
    private GameData Data => lk.Data;
    private ReverseIndex Index => lk.Index;

    public IReadOnlyList<MasterySkillDto> List()
    {
        var infos = Infos();
        return Entities()
            .OrderBy(e => Skills.Name(e.Id), StringComparer.Ordinal)
            .Select(e =>
            {
                infos.TryGetValue(e.Id, out var info);
                return new MasterySkillDto(
                    e.Id, Skills.Name(e.Id), Skills.Icon(e.Id),
                    info?.PointsMin ?? 0, info?.PointsMax ?? 0, TotalPoints(e),
                    info?.RankMin is { } r ? NameOf("MasteryGuildRank", r) : null,
                    info?.TasksDone ?? 0, info?.TasksUnknown ?? 0, info?.Tasks.Count ?? Ids(e, "MasteryGuildTasks").Count);
            })
            .ToList();
    }

    public MasteryDto? Detail(string skill)
    {
        var entity = Data.Get(GameData.EntityConfigType, skill);
        if (entity is null || !entity.Json.TryGetProperty("MasteryGuildTasks", out var tasks) || tasks.ValueKind != JsonValueKind.Array)
            return null;
        var infos = Infos();
        infos.TryGetValue(skill, out var info);
        var byTask = info?.Tasks.ToDictionary(t => t.TaskId, StringComparer.Ordinal) ?? new Dictionary<string, MasteryTaskInfo>(StringComparer.Ordinal);

        var categories = Ids(entity, "MasteryGuildCategories").Select(id => CategoryDto(entity, id, info)).ToList();
        var taskDtos = Ids(entity, "MasteryGuildTasks").Select(id => Data.Get("MasteryGuildTask", id))
            .OfType<GameObject>().Select(t => TaskDto(t, byTask.GetValueOrDefault(t.Id))).ToList();
        var ranks = RankDtos(entity, info);
        var (current, currentMax, next, progress) = RankProgress(entity, info);

        return new MasteryDto(
            entity.Id, Skills.Name(entity.Id), Skills.Icon(entity.Id),
            categories, taskDtos, ranks,
            info?.PointsMin ?? 0, info?.PointsMax ?? 0, TotalPoints(entity),
            current, currentMax, next, progress,
            info?.TasksDone ?? 0, info?.TasksUnknown ?? 0, info?.Tasks.Count ?? taskDtos.Count,
            info?.UnknownConditions ?? []);
    }

    /// <summary>Per-skill state from the save (via the SaveWatcher's cached task progress).</summary>
    private IReadOnlyDictionary<string, MasteryGuildInfo> Infos()
    {
        if (save?.Current is not { } current) return new Dictionary<string, MasteryGuildInfo>(StringComparer.Ordinal);
        return new MasteryGuild(Data).Analyze(save.Mastery, new PlayerState(current))
            .ToDictionary(g => g.Skill, StringComparer.Ordinal);
    }

    private IEnumerable<GameObject> Entities() =>
        Data.OfType(GameData.EntityConfigType)
            .Where(e => e.Json.TryGetProperty("MasteryGuildTasks", out var t) && t.ValueKind == JsonValueKind.Array);

    /// <summary>Total points for the skill: Σ category BasePoints over its tasks (independent of the save).</summary>
    private int TotalPoints(GameObject entity)
    {
        int total = 0;
        foreach (var task in Ids(entity, "MasteryGuildTasks").Select(id => Data.Get("MasteryGuildTask", id)).OfType<GameObject>())
            if (task.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat
                && Data.Get("MasteryGuildCategory", cat) is { } category
                && category.Json.TryGetProperty("BasePoints", out var bp))
                total += bp.GetInt32();
        return total;
    }

    private MasteryCategoryDto CategoryDto(GameObject entity, string id, MasteryGuildInfo? info)
    {
        var cat = Data.Get("MasteryGuildCategory", id);
        int basePoints = 0;
        if (cat is not null && cat.Json.TryGetProperty("BasePoints", out var bp)) basePoints = bp.GetInt32();
        int taskCount = 0, done = 0;
        if (info is { } i)
            foreach (var t in i.Tasks)
                if (t.CategoryId == id) { taskCount++; if (t.Complete == true) done++; }
        else
            taskCount = Ids(entity, "MasteryGuildTasks").Count(tid =>
                Data.Get("MasteryGuildTask", tid) is { } t && t.Json.TryGetProperty("Category", out var c) && c.GetString() == id);
        return new MasteryCategoryDto(id, cat?.DisplayName ?? Skills.Name(id), cat?.Icon, basePoints, taskCount, done);
    }

    private MasteryTaskDto TaskDto(GameObject task, MasteryTaskInfo? info)
    {
        string? custom = task.Json.TryGetProperty("CustomDescription", out var cd) && cd.ValueKind == JsonValueKind.String ? cd.GetString() : null;
        var reqs = Requirements(task, info);
        string name = !string.IsNullOrEmpty(custom) ? Lookups.PlainText(custom)!
            : string.Join(" · ", reqs.Select(r => r.Label));
        string category = task.Json.TryGetProperty("Category", out var c) && c.GetString() is { } cat ? cat : "";
        string? icon = task.Icon is { Length: > 0 } i ? i : null;
        return new MasteryTaskDto(task.Id, name, icon,
            category.Length > 0 ? NameOf("MasteryGuildCategory", category) : "",
            info?.BasePoints ?? 0, reqs, State(info), info?.GoalProgress, info?.GoalMax);
    }

    private IReadOnlyList<MasteryRequirementDto> Requirements(GameObject task, MasteryTaskInfo? info)
    {
        var parts = new List<MasteryRequirementDto>();
        var j = task.Json;
        if (j.TryGetProperty("Goal", out var goal) && goal.ValueKind == JsonValueKind.Object)
            parts.Add(GoalPart(goal, info));
        if (j.TryGetProperty("ConditionGoal", out var cond) && cond.ValueKind == JsonValueKind.Object)
            parts.Add(ConditionPart(cond, info));
        if (j.TryGetProperty("TriggerGoal", out var trig) && trig.ValueKind == JsonValueKind.Object)
            parts.Add(TriggerPart(trig, info));
        return parts;
    }

    private MasteryRequirementDto GoalPart(JsonElement goal, MasteryTaskInfo? info)
    {
        string type = Str(goal, "Type") ?? "";
        var d = goal.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        double? max = info?.GoalMax ?? (Num(d, "MaxProgress") > 1 ? Num(d, "MaxProgress") : null);
        double? qty = max is > 1 ? max : null;
        var target = RefOf(d);
        string label = GoalVerb(type) + (qty is { } q ? $" ×{q:0.##}" : "");
        return new MasteryRequirementDto("goal", label, target, qty, info?.GoalProgress, max, info?.GoalComplete, Jump(target));
    }

    private MasteryRequirementDto ConditionPart(JsonElement cond, MasteryTaskInfo? info)
    {
        string type = Str(cond, "Type") ?? "";
        var d = cond.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        var target = RefOf(d);
        double v = Num(d, "Value");
        return new MasteryRequirementDto("condition", lk.Skills.DescribeRequirement(type, d), target,
            v > 1 ? v : null, null, null, info?.ConditionMet, Jump(target));
    }

    private MasteryRequirementDto TriggerPart(JsonElement trig, MasteryTaskInfo? info)
    {
        string type = Str(trig, "Type") ?? "";
        var d = trig.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        var target = RefOf(d);
        return new MasteryRequirementDto("trigger", lk.Skills.DescribeRequirement(type, d), target,
            null, null, null, info?.TriggerMet, Jump(target));
    }

    private IReadOnlyList<MasteryRankDto> RankDtos(GameObject entity, MasteryGuildInfo? info)
    {
        var ranks = OrderedRanks(entity);
        var bonuses = Ids(entity, "MasteryGuildBonuses").Select(id => Data.Get("MasteryGuildBonus", id)).OfType<GameObject>().ToList();
        int total = TotalPoints(entity);
        int points = info?.PointsMin ?? 0;
        return ranks.Select(r =>
        {
            double pct = r.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0;
            int required = (int)Math.Ceiling(total * pct);
            return new MasteryRankDto(r.Id, r.DisplayName ?? Skills.Name(r.Id), pct, required,
                points >= required, RankRewards(r.Id, bonuses));
        }).ToList();
    }

    /// <summary>Effect lines of the bonuses gated on this rank.</summary>
    private IReadOnlyList<EffectLineDto> RankRewards(string rankId, IReadOnlyList<GameObject> bonuses)
    {
        var lines = new List<EffectLineDto>();
        foreach (var b in bonuses)
        {
            if (!b.Json.TryGetProperty("Requirements", out var reqs) || reqs.ValueKind != JsonValueKind.Array) continue;
            bool gates = reqs.EnumerateArray().Any(r =>
                r.TryGetProperty("Data", out var rd) && rd.ValueKind == JsonValueKind.Object
                && rd.TryGetProperty("Rank", out var rank) && rank.GetString() == rankId);
            if (!gates) continue;
            if (b.Json.TryGetProperty("Rewards", out var rw) && rw.TryGetProperty("Bonuses", out var bon) && bon.ValueKind == JsonValueKind.Object)
                lines.AddRange(lk.Lines(bon));
        }
        return lines;
    }

    private (string? Current, string? CurrentMax, string? Next, double? Progress) RankProgress(GameObject entity, MasteryGuildInfo? info)
    {
        if (info is null) return (null, null, null, null);
        var ranks = OrderedRanks(entity);
        if (ranks.Count == 0) return (null, null, null, null);
        string? current = info.RankMin is { } r ? NameOf("MasteryGuildRank", r) : null;
        string? currentMax = info.RankMax is { } rm ? NameOf("MasteryGuildRank", rm) : null;
        int idx = ranks.FindIndex(r => r.Id == info.RankMax);
        if (idx < 0) idx = ranks.FindIndex(r => r.Id == info.RankMin);
        if (idx < 0) return (current, currentMax, null, null);
        if (idx + 1 >= ranks.Count) return (current, currentMax, null, 1); // at the top rank
        var nextRank = ranks[idx + 1];
        double curPts = PointsFor(ranks[idx], info.TotalPoints);
        double nextPts = PointsFor(nextRank, info.TotalPoints);
        double progress = nextPts > curPts ? Math.Clamp((info.PointsMin - curPts) / (nextPts - curPts), 0, 1) : 1;
        return (current, currentMax, nextRank.DisplayName ?? Skills.Name(nextRank.Id), progress);
    }

    private static double PointsFor(GameObject rank, int total) =>
        (int)Math.Ceiling(total * (rank.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0));

    private List<GameObject> OrderedRanks(GameObject entity) =>
        Ids(entity, "MasteryGuildRanks").Select(id => Data.Get("MasteryGuildRank", id)).OfType<GameObject>()
            .OrderBy(r => r.Json.TryGetProperty("PointPercentRequired", out var p) ? p.GetDouble() : 0).ToList();

    /// <summary>Data keys that name an object, with the type to look it up as (null = whatever has that id).</summary>
    private static readonly (string Key, string? Type)[] TargetKeys =
    [
        ("Item", "Item"), ("Enemy", "Enemy"), ("Dungeon", "Dungeon"), ("Recipe", null),
        ("Animal", "RanchingAnimal"), ("Pet", "Pet"), ("PotionGroup", "HerblorePotionGroup"),
        ("Subcategory", "RecipeSubcategory"), ("Category", "RecipeCategory"), ("Currency", "Currency"),
        ("Obstacle", "AgilityObstacle"), ("Constellation", "AstrologyConstellation"),
        ("Location", "ThievingLocation"), ("Technique", "AgilityTechnique"), ("Master", "SlayerMaster"),
        ("RecipeType", "ThievingRecipeType"), ("Species", "HuntingAnimalSpecies"), ("Course", "AgilityCourse"),
        ("Event", "AstrologyTimedEvent"), ("MajorNode", "AstrologyNode"), ("ShopPurchase", "ShopPurchase"),
        ("Quest", "Quest"),
    ];

    private ObjectRefDto? RefOf(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object) return null;
        foreach (var (key, type) in TargetKeys)
            if (Str(d, key) is { } id) return Resolve(type, id);
        return null;
    }

    private ObjectRefDto Resolve(string? type, string id) =>
        type is not null && Data.Get(type, id) is not null ? lk.Ref(type, id)
        : Data.ById(id).FirstOrDefault() is { } o ? lk.Ref(o.Type, id)
        : lk.Ref(type ?? "Unknown", id);

    /// <summary>Item a non-item ref (recipe, category…) produces, for bank comparison / Ctrl+click.</summary>
    private string? Jump(ObjectRefDto? r) =>
        r is { } x && x.Type is not ("Item" or "Enemy" or "Dungeon" or "CombatArea" or "Skill" or "Pet" or "Currency")
            ? Index.MainOutputOf(x.Type, x.Id)
            : null;

    private static string GoalVerb(string type) => Skills.Name(type) switch
    {
        "ArtisanCreateRecipe" => "Craft",
        "ArtisanCompleteStep" => "Complete steps",
        "CookRecipe" => "Cook",
        "FiremakingBurnRecipe" => "Burn",
        "MiningMineRock" => "Mine",
        "WoodcuttingCutTree" => "Cut",
        "WoodcuttingDamageTree" => "Damage",
        "WoodcuttingInstantCut" => "Instantly cut",
        "FishingFishRecipe" => "Fish",
        "FarmingHarvestRecipe" => "Harvest",
        "FarmingRecipeGrown" => "Grow",
        "HuntingTrapAnimal" => "Trap",
        "ActionGainItem" => "Gain",
        "ActionGainItemValue" => "Gain value",
        "ArtisanPreserveItem" => "Preserve",
        "PreserveCookingItem" => "Preserve",
        "PreserveHerbloreItem" => "Preserve",
        "CombatKillEnemy" => "Kill",
        "CombatKillEnemyTime" => "Kill",
        "CombatDamageEnemy" => "Damage",
        "HerbloreBrewPotionCategory" => "Brew",
        "HerbloreBrewPotionGroup" => "Brew",
        "RanchingPetAnimal" => "Pet",
        "ThievingPickpocketTargetType" => "Pickpocket",
        _ => Skills.Humanize(type),
    };

    private static string State(MasteryTaskInfo? info) => info?.Complete switch
    {
        true => "Complete",
        null => "Unknown",
        false => (info.GoalProgress ?? 0) > 0 ? "InProgress" : "NotStarted",
    };

    private string NameOf(string type, string id) => lk.NameOf(type, id);

    private static IReadOnlyList<string> Ids(GameObject entity, string key)
    {
        if (!entity.Json.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        return arr.EnumerateArray().Select(x => x.TryGetProperty("Id", out var id) ? id.GetString() : x.GetString())
            .OfType<string>().ToList();
    }

    private static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double Num(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
