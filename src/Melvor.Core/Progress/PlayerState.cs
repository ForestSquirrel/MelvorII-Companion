// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Core.Progress;

/// <summary>
/// What the save says about the player, for checking requirements/conditions the way the game does.
/// <see cref="Check"/> returns null for condition kinds not read from the save yet, so callers can
/// tell "not met" from "unknown".
/// </summary>
public sealed class PlayerState
{
    public IReadOnlyDictionary<string, double> Xp { get; private init; }
    public AllStatistics Stats { get; }
    public IReadOnlyDictionary<string, int> ShopPurchases { get; }
    public IReadOnlySet<string> Pets { get; }
    public IReadOnlyDictionary<string, ConstellationNodes> Astrology { get; }
    public IReadOnlySet<string> ToolbeltItems { get; private init; }
    public IReadOnlySet<string> WornItems { get; private init; }
    /// <summary>Agility technique → level (uncapped curve; requirement levels never exceed a cap).</summary>
    public IReadOnlyDictionary<string, int> TechniqueLevels { get; }
    /// <summary>Hunting journal levels of every animal with an entry.</summary>
    public IReadOnlyList<int> JournalLevels { get; }
    public (int RareSpecies, int Collectables) JournalCounts { get; }
    /// <summary>Quest id → progress (absent: unstarted).</summary>
    public IReadOnlyDictionary<string, QuestProgress> Quests { get; }
    /// <summary>Agility shortcuts created over all courses (AgilityActionComponent.TotalShotcutsBuilt).</summary>
    public int AgilityShortcuts { get; }

    private readonly GameData? _data;
    private readonly Lazy<IReadOnlyDictionary<string, GuildStanding>>? _guild;
    private bool _readingGuild;

    /// <summary>
    /// Mastery Guild standings (skill → points range), rebuilt from the save on first use; null without game data.
    /// No guild task's condition depends on a rank, so evaluating them from here can't recurse into itself.
    /// </summary>
    public IReadOnlyDictionary<string, GuildStanding>? Guild
    {
        get
        {
            if (_guild is null || _readingGuild) return null;
            if (_guild.IsValueCreated) return _guild.Value;
            _readingGuild = true;
            try { return _guild.Value; }
            finally { _readingGuild = false; }
        }
    }

    /// <summary>What-if: quests counted as claimed although the save hasn't claimed them yet.</summary>
    public IReadOnlySet<string> AssumedClaimed { get; private init; } = new HashSet<string>();
    /// <summary>What-if: this quest step counted as the active one (earlier steps complete).</summary>
    public (string Quest, int Step)? AssumedActiveStep { get; private init; }
    /// <summary>What-if: an "item equipped" condition counts as met when this says the item can be had and put on.</summary>
    public Func<string, bool>? CanEquip { get; private init; }

    private PlayerState(PlayerState o)
    {
        Xp = o.Xp; Stats = o.Stats; ShopPurchases = o.ShopPurchases; Pets = o.Pets; Astrology = o.Astrology;
        ToolbeltItems = o.ToolbeltItems; WornItems = o.WornItems; TechniqueLevels = o.TechniqueLevels;
        JournalLevels = o.JournalLevels; JournalCounts = o.JournalCounts; Quests = o.Quests;
        AgilityShortcuts = o.AgilityShortcuts; _data = o._data; _guild = o._guild;
    }

    /// <summary>
    /// The same player with quests assumed claimed and/or a quest step assumed active, and/or other skill XP
    /// (the planner's later levels), optionally checking requirements on different equipment or a different toolbelt.
    /// </summary>
    public PlayerState With(IEnumerable<string>? claimed = null, (string Quest, int Step)? activeStep = null, Func<string, bool>? canEquip = null,
        IReadOnlyDictionary<string, double>? xp = null, IReadOnlySet<string>? toolbeltItems = null,
        IReadOnlySet<string>? wornItems = null) => new(this)
    {
        Xp = xp ?? Xp,
        ToolbeltItems = toolbeltItems ?? ToolbeltItems,
        WornItems = wornItems ?? WornItems,
        AssumedClaimed = claimed is null ? AssumedClaimed : claimed.ToHashSet(StringComparer.Ordinal),
        AssumedActiveStep = activeStep ?? AssumedActiveStep,
        AssumedTask = activeStep is null ? AssumedTask : null,
        CanEquip = canEquip ?? CanEquip,
    };

    private int? AssumedTask { get; init; }

    internal PlayerState AtTask(string quest, int step, int task) =>
        new(this) { AssumedClaimed = AssumedClaimed, AssumedActiveStep = (quest, step), AssumedTask = task };

    public bool QuestClaimed(string quest) =>
        AssumedClaimed.Contains(quest) || Quests.GetValueOrDefault(quest)?.State == QuestState.Claimed;

    private QuestStepState StepState(string quest, int step)
    {
        // A claimed quest can be opened as a reference guide for its original tasks.
        if (QuestClaimed(quest) && !(AssumedTask.HasValue && AssumedActiveStep?.Quest == quest))
            return QuestStepState.Complete;
        if (AssumedActiveStep is { } a && a.Quest == quest)
            return step < a.Step ? QuestStepState.Complete : step == a.Step ? QuestStepState.Active : QuestStepState.Inactive;
        return Quests.GetValueOrDefault(quest)?.Steps.GetValueOrDefault(step.ToString(System.Globalization.CultureInfo.InvariantCulture)) ?? QuestStepState.Inactive;
    }

    private QuestStepState TaskState(string quest, int step, int task)
    {
        var st = StepState(quest, step);
        if (st != QuestStepState.Active) return st;
        if (AssumedActiveStep is { } a && a.Quest == quest && a.Step == step)
            return AssumedTask is null || AssumedTask == task ? QuestStepState.Active : QuestStepState.Inactive;
        var tasks = Quests.GetValueOrDefault(quest)?.Tasks.GetValueOrDefault(step.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return tasks?.GetValueOrDefault(task.ToString(System.Globalization.CultureInfo.InvariantCulture)) ?? QuestStepState.Active;
    }

    /// <summary>
    /// A player from parts already read (a world snapshot, a what-if): no save behind it. <paramref name="guild"/> is the
    /// Mastery Guild standing as read before (skill → standing); null leaves MasteryGuildRank requirements unknown.
    /// </summary>
    public PlayerState(PlayerStateParts parts, GameData? data = null, IReadOnlyDictionary<string, GuildStanding>? guild = null)
    {
        Xp = parts.Xp; Stats = parts.Stats; ShopPurchases = parts.ShopPurchases; Pets = parts.Pets; Astrology = parts.Astrology;
        ToolbeltItems = parts.ToolbeltItems; WornItems = parts.WornItems; TechniqueLevels = parts.TechniqueLevels;
        JournalLevels = parts.JournalLevels; JournalCounts = parts.JournalCounts; Quests = parts.Quests;
        AgilityShortcuts = parts.AgilityShortcuts;
        _data = data;
        if (data is not null && guild is not null)
            _guild = new Lazy<IReadOnlyDictionary<string, GuildStanding>>(() => guild);
    }

    /// <param name="data">Game data, to rebuild Mastery Guild ranks for MasteryGuildRank requirements (unknown without it).</param>
    public PlayerState(SaveFile save, GameData? data = null)
    {
        AgilityShortcuts = save.ReadAgilityShortcuts().Count;
        _data = data;
        if (data is not null)
            _guild = new Lazy<IReadOnlyDictionary<string, GuildStanding>>(() =>
                new MasteryGuild(data).Read(save, this).ToDictionary(g => g.Skill, StringComparer.Ordinal));
        Xp = save.ReadExperience();
        Stats = save.ReadAllStatistics();
        ShopPurchases = save.ReadShopPurchases();
        Pets = save.ReadUnlockedPets();
        Astrology = save.ReadAstrology();
        ToolbeltItems = save.ReadToolbelts().Values.SelectMany(s => s.Values.Select(v => v.Item)).ToHashSet(StringComparer.Ordinal);
        WornItems = save.ReadEquipment()?.Slots.Where(s => s.ItemId is not null).Select(s => s.ItemId!).ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>();
        TechniqueLevels = save.ReadAgilityTechniques().ToDictionary(kv => kv.Key, kv => MoreProgressReader.TechniqueLevel(kv.Value, 999), StringComparer.Ordinal);
        JournalLevels = save.ReadHuntingJournal().Values.Select(e => MoreProgressReader.JournalLevel(e.Xp)).ToList();
        JournalCounts = save.ReadHuntingJournalCounts();
        Quests = save.ReadQuests();
    }

    public int Level(string skill) => ExperienceTable.SkillLevel(Xp.GetValueOrDefault(skill));

    /// <summary>For progress toward XP goals only. Use Level for every game requirement and effect.</summary>
    public int VirtualLevel(string skill) => ExperienceTable.LevelFromXp(Xp.GetValueOrDefault(skill));

    /// <summary>All requirements met? null when one can't be checked. IsOr entries form an any-of group.</summary>
    public bool? AllMet(JsonElement requirements)
    {
        if (requirements.ValueKind != JsonValueKind.Array) return true;
        bool unknown = false;
        foreach (var group in ConditionGroups(requirements))
        {
            var results = group.Select(Check).ToArray();
            if (results.Contains(true)) continue;
            if (!results.Contains(null)) return false;
            unknown = true;
        }
        return unknown ? null : true;
    }

    // IsOr joins the preceding condition. Every group must have a passing alternative.
    internal static IEnumerable<List<JsonElement>> ConditionGroups(JsonElement requirements)
    {
        var group = new List<JsonElement>();
        foreach (var r in requirements.EnumerateArray())
        {
            bool or = r.TryGetProperty("Data", out var d) && d.ValueKind == JsonValueKind.Object
                && d.TryGetProperty("IsOr", out var o) && o.ValueKind == JsonValueKind.True;
            if (!or && group.Count > 0) { yield return group; group = []; }
            group.Add(r);
        }
        if (group.Count > 0) yield return group;
    }

    /// <summary>
    /// Numeric progress of a countable condition (level, node counts, statistics…): the player's current
    /// value and the target. null for yes/no conditions and kinds not read from the save yet.
    /// </summary>
    public (double Current, double Target)? Progress(JsonElement cond)
    {
        string type = cond.TryGetProperty("Type", out var t) ? t.GetString() ?? "" : "";
        var d = cond.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        double Value(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        string? Str(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string? Entity() => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object
            && c.TryGetProperty("Entity", out var e) ? e.GetString() : null;

        switch (type)
        {
            case "MelvorBase:Level":
                return Entity() is { } skill ? (Level(skill), Value("Level")) : null;
            case "MelvorBase:ShopPurchase":
                return Str("ShopPurchase") is { } p ? (ShopPurchases.GetValueOrDefault(p), Math.Max(1, Value("Amount"))) : null;
            case "MelvorBase:AstrologyMinorNodeUnlockCount":
            case "MelvorBase:AstrologyMajorNodeUnlockCount":
                if (Str("Constellation") is not { } con) return null;
                var nodes = Astrology.GetValueOrDefault(con);
                return (nodes is null ? 0 : type.Contains("Minor") ? nodes.Minor.Count : nodes.Major.Count, Value("Count"));
            case "MelvorBase:AgilityTechniqueLevel":
                return Str("Technique") is { } tech ? (TechniqueLevels.GetValueOrDefault(tech, 1), Value("Level")) : null;
            case "MelvorBase:AgilityNumTechniquesLevel":
                return (TechniqueLevels.Values.Count(l => l >= Value("Level")), Value("NumTechniques"));
            case "MelvorBase:HuntingMaxLevelAnimals":
                return (JournalLevels.Count(l => l >= Value("Level")), Value("Count"));
            case "MelvorBase:HuntingUniqueRareSpeciesFound":
                return (JournalCounts.RareSpecies, Value("Count"));
            case "MelvorBase:HuntingUniqueCollectablesFound":
                return (JournalCounts.Collectables, Value("Count"));
            case "MelvorBase:ValueStatistic":
                return Str("Statistic") is { } simple ? (SimpleStatistic(simple), Value("Value")) : null;
            case "MelvorBase:AgilityShortcutsCreated":
                return (AgilityShortcuts, Value("Count"));
            case "MelvorBase:MasteryGuildRank":
                // Points ≥ GetPointsForRank(rank); only a number when the points are known exactly.
                return GuildRankPoints(Entity(), Str("Rank")) is { } g && g.Min == g.Max ? (g.Min, g.Need) : null;
        }
        // "Statistic X for object Y ≥ Value" (ItemStatistic, EnemyStatistic, SlayerMasterStatistic, …).
        if (Str("Statistic") is { } statistic && d.ValueKind == JsonValueKind.Object)
        {
            string? key = d.EnumerateObject().Where(p => p.Name != "Statistic" && p.Value.ValueKind == JsonValueKind.String)
                .Select(p => p.Value.GetString()).FirstOrDefault();
            if (key is not null)
                return (Stats.Keyed.ContainsKey(statistic) ? Stats.Get(statistic, key) : 0, Value("Value")); // never recorded: 0
        }
        return null;
    }

    /// <summary>
    /// A simple statistic's value. Aggregate statistics are computed by the game from live state and are
    /// not in the save (AggregateStatistic.ComputeValue), so the ones we can rebuild are derived here.
    /// </summary>
    private double SimpleStatistic(string id) => id switch
    {
        // TotalMajor/MinorNodesUnlockedStatistic: Σ MajorNodeUnlockCount / MinorNodeUnlockCount over constellations.
        "MelvorBase:AstrologyTotalMajorNodesUnlocked" => Astrology.Values.Sum(n => n.Major.Count),
        "MelvorBase:AstrologyTotalMinorNodesUnlocked" => Astrology.Values.Sum(n => n.Minor.Count),
        _ => Stats.Simple.GetValueOrDefault(id),
    };

    /// <summary>A skill's guild points range and the points a rank needs; null without game data or ids.</summary>
    private (int Min, int Max, int Need)? GuildRankPoints(string? skill, string? rank)
    {
        if (skill is null || rank is null || _data is null || Guild is not { } guild) return null;
        var g = guild.GetValueOrDefault(skill);
        int min = g?.PointsMin ?? 0, max = g?.PointsMax ?? 0;
        return (min, max, MasteryGuild.PointsForRank(_data, rank, g?.TotalPoints ?? 0));
    }

    /// <summary>One condition { Type, Data }. null = kind not read from the save yet.</summary>
    public bool? Check(JsonElement cond)
    {
        if (Progress(cond) is { } progress) return progress.Current >= progress.Target;
        string type = cond.TryGetProperty("Type", out var t) ? t.GetString() ?? "" : "";
        var d = cond.TryGetProperty("Data", out var dd) && dd.ValueKind == JsonValueKind.Object ? dd : default;
        double Value(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        string? Str(string k) => d.ValueKind == JsonValueKind.Object && d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        switch (type)
        {
            case "MelvorBase:MasteryGuildRank":
            {
                string? skill = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object
                    && c.TryGetProperty("Entity", out var e) ? e.GetString() : null;
                if (GuildRankPoints(skill, Str("Rank")) is not { } g) return null;
                return g.Min >= g.Need ? true : g.Max < g.Need ? false : null;
            }
            // Countable kinds Progress couldn't resolve (missing skill/purchase/technique id): not met.
            case "MelvorBase:Level":
            case "MelvorBase:ShopPurchase":
            case "MelvorBase:AgilityTechniqueLevel":
                return false;
            case "MelvorBase:PetUnlocked":
                return Str("Pet") is { } pet && Pets.Contains(pet);
            case "MelvorBase:ToolbeltItemEquipped":
                return Str("Item") is { } tool && (ToolbeltItems.Contains(tool) || CanEquip?.Invoke(tool) == true);
            case "MelvorBase:EquipmentItemEquipped":
                return Str("Item") is { } gear && (WornItems.Contains(gear) || CanEquip?.Invoke(gear) == true);
            case "MelvorBase:AstrologyMajorNodeUnlocked":
                return Str("MajorNode") is { } major && Astrology.Values.Any(n => n.Major.Contains(major));
            // QuestsComponent conditions: complete = Claimed; step/goal active only while that step (task) is.
            case "MelvorBase:QuestComplete":
                return Str("Quest") is { } quest && QuestClaimed(quest);
            case "MelvorBase:QuestStepComplete":
                return Str("Quest") is { } q1 && StepState(q1, (int)Value("Step")) == QuestStepState.Complete;
            case "MelvorBase:QuestStepActive":
            {
                if (Str("Quest") is not { } q2) return null;
                bool hasTask = d.TryGetProperty("Task", out var tk) && tk.ValueKind == JsonValueKind.Number;
                return hasTask ? TaskState(q2, (int)Value("Step"), tk.GetInt32()) == QuestStepState.Active
                    : StepState(q2, (int)Value("Step")) == QuestStepState.Active;
            }
            case "MelvorBase:QuestTaskGoalActive":
                return Str("Quest") is { } q3 && TaskState(q3, (int)Value("Step"), (int)Value("Task")) == QuestStepState.Active;
        }
        return null;
    }
}

/// <summary>What a <see cref="PlayerState"/> holds, for building one without a save (see its constructors).</summary>
public sealed record PlayerStateParts(
    IReadOnlyDictionary<string, double> Xp,
    AllStatistics Stats,
    IReadOnlyDictionary<string, int> ShopPurchases,
    IReadOnlySet<string> Pets,
    IReadOnlyDictionary<string, ConstellationNodes> Astrology,
    IReadOnlySet<string> ToolbeltItems,
    IReadOnlySet<string> WornItems,
    IReadOnlyDictionary<string, int> TechniqueLevels,
    IReadOnlyList<int> JournalLevels,
    (int RareSpecies, int Collectables) JournalCounts,
    IReadOnlyDictionary<string, QuestProgress> Quests,
    int AgilityShortcuts);
