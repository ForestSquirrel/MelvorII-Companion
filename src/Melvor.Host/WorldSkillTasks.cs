// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using static Melvor.Calc.ActionCtx;

namespace Melvor.Host;

/// <summary>A named Guild task with an absolute counter or condition supplied by the game.</summary>
public sealed record WorldSkillTaskDto(string Id, string Key, ObjectRefDto Skill, string Category, int Points,
    string Label, string Unit, string Rule, double Progress, double Max, string? Unavailable, string? Setup = null, ObjectRefDto? Master = null)
{
    public bool Combat => WorldCombat.IsTraining(Key);
    public ObjectRefDto? CombatItem { get; init; }
    public ObjectRefDto? PassiveItem { get; init; }
    public bool RanchTask { get; init; }
    public bool PassiveTraining { get; init; }
    public int? TargetLevel { get; init; }
    public ObjectRefDto? Animal { get; init; }
    public int? HerdSize { get; init; }
    public int? LargestHerd { get; init; }
    public ObjectRefDto? EquipItem { get; init; }
    public ObjectRefDto? Pet { get; init; }
    // Long pet routes can otherwise spend most of the time on points and potions.
    public PlanLoadoutDto? PaidLoadout => Pet is not null && Key is "slayer" or "ranged" or "magic" or "hitpoints"
        ? new PlanLoadoutDto(Prayers: "none", NonConsumableToolbelt: true) : null;
    public bool NodeTask { get; init; }
    public bool ObservationTask { get; init; }
    public bool JournalTask { get; init; }
}

internal sealed record SkillTask(WorldSkillTaskDto Info, GuildWork? Work, IReadOnlySet<string>? Rows = null)
{
    public WorldEquipment? Equipment { get; init; }
    public StudyGoal? Study { get; init; }
    public HuntingGoal? Hunt { get; init; }
    public WorldHerd? Herd { get; init; }

    public WorldGoal Goal(WorldSnapshot w, string? master = null, LuckLevel luck = Luck.Default)
    {
        if (Study is { } study) return study;
        if (Hunt is { } hunt) return hunt;
        if (Equipment is { Target: var equip }) return new ProductGoal(equip.Item, 1) { Equip = equip };
        var work = Work ?? throw new InvalidOperationException(Info.Unavailable);
        if (Info.PassiveTraining) return new PassiveTraining(work);
        if (work.Pet is { } pet)
        {
            double xp = work.PetTarget(w, luck);
            return work.Key == "slayer" && master is not null
                ? new SlayerGoal(master, SlayerMeasure.Level, xp) { Work = work }
                : new WorldGoal.Xp(pet.Entity, xp) { Work = work };
        }
        double left = work.Left(w);
        return work.Measure switch
        {
            GuildMeasure.Assignments => new SlayerGoal(work.Subject!, SlayerMeasure.Tasks, work.Max) { Work = work },
            GuildMeasure.CombatLoot => new WorldGoal.Made(work.Subject!, left) { Work = work },
            GuildMeasure.Level when work.Key == "slayer" && master is not null =>
                new SlayerGoal(master, SlayerMeasure.Level, ExperienceTable.XpForLevel((int)work.Max)) { Work = work },
            GuildMeasure.Level => new WorldGoal.Xp(work.Subject!, ExperienceTable.XpForLevel((int)work.Max)) { Work = work },
            GuildMeasure.Technique => new WorldGoal.Technique(work.Subject!, MoreProgressReader.TechniqueXpFor((int)work.Max)) { Work = work },
            GuildMeasure.Techniques => new TechniqueSet(work.Units!) { Work = work },
            GuildMeasure.ItemGained => new ProductGoal(work.Subject!, left, Gain: true) { Work = work },
            GuildMeasure.Harvest => new ProductGoal(Info.PassiveItem!.Id, left, Gain: true) { Work = work },
            GuildMeasure.AnimalHours or GuildMeasure.PetAnimals => new RanchGoal(work, Info.Animal?.Name),
            GuildMeasure.Herd => new RanchGoal(work, Info.Animal!.Name) { Order = Herd!.Plan },
            _ => new WorldGoal.Actions(left) { RowIds = Rows, Work = work },
        };
    }
}

/// <summary>Compile game definitions once. Never infer a counter or a source from the translated task label.</summary>
internal sealed class WorldSkillTasks(Lookups lk, CalcView calc, MasteryView mastery)
{
    private readonly Lazy<IReadOnlyDictionary<string, SkillTask>> _tasks = new(() => Build(lk, calc, mastery));

    public GuildProgress Progress(WorldCombatTasks? combat = null) => new(lk.Data, _tasks.Value.Values
        .Where(t => t.Info.Key != "ranching" && t.Work is not null)
        .Select(t => new GuildProgress.Rule(t.Info.Skill.Id, t.Work!, t.Rows, t.Info.Points)),
        combat is null ? null : combat.Progress);

    public WorldRankCreditDto Credit(string id)
    {
        var info = _tasks.Value[id].Info;
        return new(id, info.Label, info.Points);
    }

    public bool Supports(string id) => _tasks.Value.TryGetValue(id, out var t) && (t.Work is not null || t.Equipment is not null);

    public IReadOnlyList<WorldSkillTaskDto> Unfinished(WorldSnapshot world, IWorldRates rates, IWorldRates baited)
    {
        var guild = new MasteryGuild(lk.Data);
        var result = new List<WorldSkillTaskDto>();
        foreach (var group in _tasks.Value.Values.GroupBy(t => t.Info.Skill.Id))
        {
            var infos = guild.AnalyzeSkill(group.Key, world.GuildTasks, world.State(lk.Data))!.Tasks
                .ToDictionary(t => t.TaskId, StringComparer.Ordinal);
            foreach (var task in group)
            {
                var info = task.Info;
                var saved = infos[info.Id];
                // The game rebuilds discovery counts from keyed statistics
                // on load. A cached journal total can lag those counters.
                if (task.Hunt is { } hunt ? hunt.Target.Left(world) <= 0 : saved.Complete is true) continue;
                if (task.Equipment is { } gear)
                {
                    result.Add(gear.Describe(lk, info, world));
                    continue;
                }
                result.Add(info with
                {
                    Progress = task.Work?.Read(world) ?? saved.GoalProgress ?? saved.ConditionProgress ?? 0,
                    Max = task.Work?.Max ?? saved.GoalMax ?? saved.ConditionMax ?? 1,
                    Setup = Setup(task, world, rates, baited),
                    LargestHerd = WorldHerd.Largest(world, info),
                    Unavailable = task.Study?.Blocked(world) ?? info.Unavailable,
                });
            }
        }
        return result;
    }

    // A toolbelt change can make a locked row available. Keep these tasks selectable
    // and distinguish the opening equipment from an unsupported rule.
    private static string? Setup(SkillTask task, WorldSnapshot w, IWorldRates rates, IWorldRates baited)
    {
        if (task.Work is not { } work || task.Study is not null || task.Hunt is not null) return null;
        if (task.Info.PassiveItem is not null) return null;
        if (task.Info.RanchTask)
        {
            if (task.Herd is not null) return null;
            if (task.Info.Animal is not { } animal) return null;
            return w.Pastures.Values.Any(l => l.Purchased && l.Enclosure is not null && l.AnimalTick is not null &&
                l.Animals.Any(a => a.Animal == animal.Id)) ? null : $"Keep {animal.Name} in an active enclosure first.";
        }
        if (task.Info.Master is { } master)
        {
            var assignment = w.SlayerTasks.GetValueOrDefault(master.Id);
            return assignment?.EnemyId is not null && assignment.Progress < assignment.Length ? null
                : $"Get an assignment from {master.Name} first.";
        }
        if (work.Key == "slayer" && !w.SlayerTasks.Values.Any(t => t.EnemyId is not null && t.Progress < t.Length))
            return "Get a Slayer assignment first.";
        // Enemy access and drop rates are checked by the combat job. Opening
        // the picker must not launch simulations for every possible enemy.
        if (work.Measure is GuildMeasure.Level or GuildMeasure.Pet or GuildMeasure.CombatLoot) return null;
        var rows = task.Goal(w).Rows(work.Measure == GuildMeasure.Bait ? baited : rates, w, work.Key);
        if (rows.Any(r => r.Unlocked && work.Rate(r) > 0)) return null;
        if (rows.Any(r => r.Unlocked)) return "No credit with the current setup. Plan to check available upgrades.";
        if (rows.MinBy(r => r.LevelRequired) is not { } row) return "No matching activity with the current setup.";
        return row.Requirement is { } requirement ? $"{row.Name} requires {requirement}."
            : $"{row.Name} is locked. Check level {row.LevelRequired} and requirements.";
    }

    public SkillTask Resolve(WorldSnapshot world, WorldPlanRequestDto req)
    {
        if (req.TaskId is null || !_tasks.Value.TryGetValue(req.TaskId, out var task))
            throw new InvalidOperationException("Choose a Guild task for skilling, levels, Slayer, loot, equipment or pets.");
        if (req.SecondTaskId is not null || req.SecondFight is not null || req.Then is not null || req.Goals is not null ||
            (req.MasterId is not null && task.Work is not { Key: "slayer", Measure: GuildMeasure.Level or GuildMeasure.Pet }) ||
            req.Skill is not null || req.TargetLevel is not null || req.Item is not null || req.Quantity is not null ||
            req.Count is not null || req.Rows is not null || req.FromScratch || req.Enemy is not null || req.Kills is not null ||
            req.Measure is not null || req.MinHit is not null || req.Style is not null || req.Stance is not null || req.Hours is not null)
            throw new InvalidOperationException("The selected Guild task determines its own skill, activities, target and progress.");
        if (task.Equipment is { } gear) return task with { Info = gear.Describe(lk, task.Info, world) };
        if (task.Work is not { } work) throw new InvalidOperationException(task.Info.Unavailable);
        return task with { Info = task.Info with
        {
            Progress = work.Read(world), Unavailable = task.Study?.Blocked(world), LargestHerd = WorldHerd.Largest(world, task.Info),
        }};
    }

    private static IReadOnlyDictionary<string, SkillTask> Build(Lookups lk, CalcView calc, MasteryView mastery)
    {
        var result = new Dictionary<string, SkillTask>(StringComparer.Ordinal);
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var item in lk.Data.OfType("Item"))
            if (item.Json.TryGetProperty("SellsFor", out var sale) && Str(sale, "Currency") == "MelvorBase:GoldPieces")
                values[item.Id] = Num(sale, "Quantity");
        foreach (var (key, entity) in CalcView.SkillKeys.Concat(WorldCombat.Skills))
        {
            if (lk.Data.Get(GameData.EntityConfigType, entity) is not { } skill) continue;
            var tasks = MasteryView.Ids(skill, "MasteryGuildTasks").Select(id => lk.Data.Get("MasteryGuildTask", id)).OfType<GameObject>().ToList();
            var counters = MasteryGuild.GoalCounters(tasks);
            bool combat = WorldCombat.IsTraining(key);
            var recipes = !combat && key is not ("farming" or "ranching") && calc.SourceType(key) is { } source
                ? Recipes(lk.Data, lk.Skills, source, entity).ToList() : [];
            var skillRef = new ObjectRefDto(entity, "Skill", Skills.Name(entity), Skills.Icon(entity));
            foreach (var task in tasks)
            {
                // Combat event goals use the separate enemy / pairing catalogue.
                bool equipment = task.Json.TryGetProperty("TriggerGoal", out var trigger) && trigger.ValueKind == JsonValueKind.Object
                    && Str(trigger, "Type") == "MelvorBase:EquipmentItemEquipped";
                if (combat && !equipment && (!task.Json.TryGetProperty("ConditionGoal", out var condition) ||
                    condition.ValueKind != JsonValueKind.Object ||
                    !SupportedCombatCondition(key, Str(condition, "Type")))) continue;
                var info = new WorldSkillTaskDto(task.Id, key, skillRef,
                    Str(task.Json, "Category") is { } cat ? lk.NameOf("MasteryGuildCategory", cat) : "",
                    mastery.BasePoints(task), mastery.TaskLabel(task), "", "", 0, 0, null);
                result.Add(task.Id, Compile(lk, calc, info, task.Json, counters.GetValueOrDefault(task.Id), recipes, values));
            }
        }
        return result;
    }

    private static bool SupportedCombatCondition(string key, string? type) => type switch
    {
        "MelvorBase:Level" or "MelvorBase:PetUnlocked" => true,
        "MelvorBase:SlayerMasterStatistic" => key == "slayer",
        "MelvorBase:ItemStatistic" => key == "prayer",
        _ => false,
    };

    private static SkillTask Compile(Lookups lk, CalcView calc, WorldSkillTaskDto info, JsonElement task, GuildTaskCounter? counter,
        List<GameObject> recipes, IReadOnlyDictionary<string, double> values)
    {
        var data = lk.Data;
        SkillTask Blocked(string why) => new(info with { Unavailable = why }, null);
        SkillTask Plan(GuildWork work, IReadOnlySet<string>? rows = null)
        {
            if (work.Max <= 0 || rows is { Count: 0 }) return Blocked("No calculator activity matches these requirements.");
            var (unit, rule) = info.Master is { } master
                ? ("assignments", $"Finish whole assignments for {master.Name}. Rerolls and assignments for other masters give no credit.")
                : Explain(work.Measure, info.Skill.Name);
            return new SkillTask(info with
            {
                Max = work.Max, Unit = unit, Rule = rule,
                TargetLevel = work.Measure == GuildMeasure.Level ? (int)work.Max : null,
                PassiveTraining = work.Measure == GuildMeasure.Level && info.Key is "farming" or "ranching",
            }, work, rows);
        }

        var parts = new[] { "Goal", "ConditionGoal", "TriggerGoal" }
            .Where(k => task.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.Object).ToList();
        if (parts.Count != 1) return Blocked("This task has several requirements. Check each one in Mastery.");
        var main = task.GetProperty(parts[0]);
        if (!main.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object || Str(main, "Type") is not { } type)
            return Blocked("This task has no configured counter.");
        if (parts[0] == "TriggerGoal" && type == "MelvorBase:RanchingSameAnimalCount" && info.Key == "ranching" &&
            d.TryGetProperty("Component", out var component) && Str(component, "Entity") == Ranching.Entity && Str(component, "Component") == "Passive" &&
            d.TryGetProperty("SameEnclosure", out var same) && same.ValueKind == JsonValueKind.True &&
            d.TryGetProperty("MinimumCount", out var limit) && limit.TryGetInt32(out int size) && size > 0 &&
            (!d.TryGetProperty("Conditions", out var rules) || rules.ValueKind == JsonValueKind.Null) &&
            (!d.TryGetProperty("Chance", out var chance) || chance.ValueKind == JsonValueKind.Null) &&
            Str(d, "Animal") is { } speciesId && data.Get("RanchingAnimal", speciesId) is { } species)
        {
            info = info with { RanchTask = true, HerdSize = size, Animal = lk.Ref("RanchingAnimal", speciesId) };
            return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.Herd, 1) { Subject = speciesId }) with { Herd = new(lk, calc, species, size) };
        }
        if (parts[0] == "TriggerGoal")
            return WorldEquipment.Compile(lk, info, type, d) ?? Blocked("This trigger has requirements the planner cannot verify.");
        if (d.TryGetProperty("Conditions", out var extra) && extra.ValueKind != JsonValueKind.Null ||
            d.TryGetProperty("Component", out var c) && Str(c, "Entity") != info.Skill.Id)
            return Blocked("This task has additional conditions the planner cannot verify.");

        if (info.Key is "farming" or "ranching" && !(parts[0] == "ConditionGoal" && type is "MelvorBase:Level" or "MelvorBase:PetUnlocked"))
        {
            if (info.Key == "ranching" && parts[0] == "ConditionGoal" && type == "MelvorBase:RanchingAnimalStatistic" &&
                Str(d, "Statistic") == RanchGoal.AliveStat && Str(d, "Animal") is { } animal &&
                data.Get("RanchingAnimal", animal) is not null && Num(d, "Value") is > 0 and var hours &&
                hours <= TimeSpan.MaxValue.TotalHours)
            {
                var target = lk.Ref("RanchingAnimal", animal);
                info = info with { RanchTask = true, Animal = target };
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.AnimalHours, hours)
                    { Subject = animal, Statistic = RanchGoal.AliveStat + WorldSnapshot.StatisticKeySeparator + animal });
            }
            if (info.Key == "ranching" && parts[0] == "Goal" && type == "MelvorBase:RanchingPetAnimal" &&
                counter is not null && Str(c, "Component") == "Passive" && Str(d, "Animal") is null && Str(d, "Variant") is null)
            {
                info = info with { RanchTask = true };
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.PetAnimals, counter.Max) { Counter = counter });
            }
            if (parts[0] == "Goal" && info.Key == "farming" && type == "MelvorBase:FarmingHarvestRecipe" &&
                counter is not null && Str(c, "Component") == "Passive" && Str(d, "Category") is null &&
                Str(d, "Subcategory") is null && Str(d, "Recipe") is { } recipe &&
                data.Get("FarmingRecipe", recipe) is { } crop && !Farming.IsFlower(crop) &&
                crop.Json.TryGetProperty("Product", out var product) && Str(product, "Item") is { } harvested)
            {
                info = info with { PassiveItem = lk.Ref("Item", harvested) };
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.Harvest, counter.Max)
                    { Subject = recipe, Counter = counter });
            }
            if (parts[0] != "ConditionGoal" || type != "MelvorBase:ItemStatistic" ||
                Str(d, "Statistic") != info.Skill.Id + "ItemGained" || Str(d, "Item") is not { } passive ||
                !lk.Index.SourcesOf(passive).Any(s => s.SourceType == (info.Key == "farming" ? "FarmingRecipe" : "RanchingAnimal")))
                return Blocked("This passive task has no planned route yet. Check its progress in Mastery.");
            info = info with { PassiveItem = lk.Ref("Item", passive) };
        }

        if (parts[0] == "ConditionGoal")
        {
            if (type == "MelvorBase:PetUnlocked")
            {
                if (Str(c, "Component") != "Pets" || Str(d, "Pet") is not { } petId ||
                    data.Get("Pet", petId) is not { } definition || SkillPet.From(definition) is not { } pet ||
                    pet.Entity != info.Skill.Id)
                    return Blocked("This pet has no supported XP trigger for this skill.");
                return new SkillTask(info with
                {
                    Pet = lk.Ref("Pet", pet.Id), Unit = "unlock", Max = 1,
                    PassiveTraining = info.Key is "farming" or "ranching",
                    Rule = $"Each {info.Skill.Name} XP gain rolls for {definition.DisplayName}. Stop when the pet unlocks. Earlier misses leave the same odds.",
                }, new GuildWork(info.Id, info.Key, GuildMeasure.Pet, 1) { Pet = pet });
            }
            var stat = Str(d, "Statistic");
            string StatKey(string id) => stat + WorldSnapshot.StatisticKeySeparator + id;
            if (info.Key == WorldSims.Hunting)
            {
                bool journal = c.ValueKind == JsonValueKind.Object && Str(c, "Component") == "Journal";
                GuildMeasure? journalMeasure = type switch
                {
                    "MelvorBase:HuntingMaxLevelAnimals" when journal => GuildMeasure.JournalLevels,
                    "MelvorBase:HuntingUniqueRareSpeciesFound" when journal => GuildMeasure.RareSpecies,
                    "MelvorBase:HuntingUniqueCollectablesFound" when journal => GuildMeasure.Collectables,
                    "MelvorBase:HuntingAnimalSpecies" when stat == HuntingGoal.SpeciesStat => GuildMeasure.NamedSpecies,
                    _ => null,
                };
                if (journalMeasure is { } kind)
                {
                    double count = Num(d, kind == GuildMeasure.NamedSpecies ? "Value" : "Count");
                    if (HuntingGoal.Create(data, info.Id, kind, count, Num(d, "Level"), Str(d, "Species")) is not { } goal)
                        return Blocked("This Hunting journal target has no supported animal or discovery.");
                    var (unit, rule) = kind switch
                    {
                        GuildMeasure.JournalLevels => ("journals", $"Reach journal level {goal.JournalLevel} on each animal. Tracking and catches give journal XP."),
                        GuildMeasure.RareSpecies => ("species", "Trap distinct rare species. Repeat catches of a known species give no extra credit."),
                        GuildMeasure.Collectables => ("collectables", "Find different journal collectables. A rare catch can miss its collectable. Selling a find keeps the credit."),
                        _ => ("catches", $"Trap {lk.NameOf("HuntingAnimalSpecies", goal.Target.Subject!)}. Other variants do not count."),
                    };
                    return new SkillTask(info with
                    {
                        JournalTask = true, Unit = unit, Rule = rule, Max = count,
                    }, goal.Target) { Hunt = goal };
                }
            }
            if (info.Key == "astrology")
            {
                if (type == "MelvorBase:AstrologyEventStatistic" && stat == ObservationGoal.Statistic && Str(d, "Event") is { } id)
                {
                    if (ObservationGoal.Create(data, info.Id, id, Num(d, "Value")) is not { } observation)
                        return Blocked("This observation has no supported study roll.");
                    string rule = observation.Constellation is { } name
                        ? $"Study {name}. Only the named observation counts when the constellation rolls its event table."
                        : "Study any available constellation. A sighting counts once, regardless of the item quantity or doubling.";
                    return new SkillTask(info with
                    {
                        ObservationTask = true, Unit = "sightings", Rule = rule, Max = observation.Work!.Max,
                    }, observation.Work) { Study = observation };
                }
                GuildMeasure? node = type switch
                {
                    "MelvorBase:AstrologyMinorNodeUnlockCount" => GuildMeasure.MinorNodes,
                    "MelvorBase:AstrologyMajorNodeUnlockCount" => GuildMeasure.MajorNodes,
                    "MelvorBase:ValueStatistic" when stat == "MelvorBase:AstrologyTotalMinorNodesUnlocked" => GuildMeasure.MinorNodes,
                    "MelvorBase:ValueStatistic" when stat == "MelvorBase:AstrologyTotalMajorNodesUnlocked" => GuildMeasure.MajorNodes,
                    _ => null,
                };
                if (node is { } unit)
                {
                    bool total = type == "MelvorBase:ValueStatistic";
                    string? star = Str(d, "Constellation");
                    double max = Num(d, total ? "Value" : "Count");
                    if (max <= 0 || !double.IsInteger(max) ||
                        (total ? star is not null : star is null || data.Get("AstrologyConstellation", star) is null || Str(c, "Component") != "Action"))
                        return Blocked("The required constellation or node count is unknown.");
                    var target = new GuildWork(info.Id, info.Key, unit, max) { Subject = star };
                    info = info with { NodeTask = true };
                    return Plan(target) with { Study = new NodeGoal(data, target) };
                }
            }
            if (info.Key == "prayer" && type == "MelvorBase:ItemStatistic" &&
                stat == WorldCombat.GainedStat && Str(d, "Item") is { } drop && data.Get("Item", drop) is not null)
            {
                info = info with { CombatItem = lk.Ref("Item", drop) };
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.CombatLoot, Num(d, "Value"))
                    { Subject = drop, Statistic = StatKey(drop) });
            }
            if (type == "MelvorBase:SlayerMasterStatistic" && info.Key == "slayer" &&
                stat == "MelvorBase:SlayerMasterTasksCompleted" && Str(d, "Master") is { } master &&
                data.Get("SlayerMaster", master) is not null)
            {
                var whom = lk.Ref("SlayerMaster", master);
                info = info with { Master = whom };
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.Assignments, Num(d, "Value"))
                    { Subject = master, Statistic = SlayerGoal.CompletedKey(master) });
            }
            if (type == "MelvorBase:ItemStatistic" && stat == info.Skill.Id + "ItemGained" && Str(d, "Item") is { } item)
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.ItemGained, Num(d, "Value")) { Statistic = StatKey(item), Subject = item });
            if (type == "MelvorBase:AgilityCourseStatistic" && stat == "MelvorBase:AgilityCourseCompleted" &&
                Str(d, "Course") is { } course && data.Get("AgilityCourse", course) is { } obj &&
                obj.Json.TryGetProperty("Paths", out var paths) && paths.ValueKind == JsonValueKind.Array)
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.Action, Num(d, "Value")) { Statistic = StatKey(course) },
                    paths.EnumerateArray().Select(p => course + "/" + GameData.Qualify("MelvorBase", p.GetString()!)).ToHashSet(StringComparer.Ordinal));
            if (type == "MelvorBase:Level" && Num(d, "Level") is > 0 and <= ExperienceTable.SkillCap)
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.Level, Num(d, "Level")) { Subject = info.Skill.Id });
            if (type == "MelvorBase:AgilityTechniqueLevel" && Str(d, "Technique") is { } tech &&
                data.Get("AgilityTechnique", tech) is { } technique && (int)Num(technique.Json, "LevelCap") is var cap && cap >= Num(d, "Level"))
                return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.Technique, Num(d, "Level")) { Subject = tech, TechniqueCap = cap });
            if (type == "MelvorBase:AgilityNumTechniquesLevel")
            {
                int level = (int)Num(d, "Level");
                var targets = data.OfType("AgilityTechnique").Where(t => Num(t.Json, "LevelCap") >= level)
                    .ToDictionary(t => t.Id, _ => MoreProgressReader.TechniqueXpFor(level), StringComparer.Ordinal);
                if (level > 1 && targets.Count == Num(d, "NumTechniques"))
                    return Plan(new GuildWork(info.Id, info.Key, GuildMeasure.Techniques, targets.Count) { Units = targets });
            }
            return Blocked(type switch
            {
                "MelvorBase:AgilityNumTechniquesLevel" => "Choose the individual technique tasks for now.",
                "MelvorBase:AgilityShortcutsCreated" => "Building shortcuts is not planned yet.",
                _ => "This condition has no planned route yet. Check its progress in Mastery.",
            });
        }
        if (counter is null) return Blocked("No saved goal counter is defined for this task.");

        bool Flag(string name) => d.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        var measure = type switch
        {
            "MelvorBase:WoodcuttingCutTree" or "MelvorBase:MiningMineRock" or "MelvorBase:FiremakingBurnRecipe"
                or "MelvorBase:HuntingTrapAnimalLocation" or "MelvorBase:ThievingPickpocketTargetType" => GuildMeasure.Action,
            "MelvorBase:FishingFishRecipe" => GuildMeasure.Fish,
            "MelvorBase:CookRecipe" or "MelvorBase:ArtisanCreateRecipe" => Flag("UseOutputQuantity") ? GuildMeasure.Products : GuildMeasure.Action,
            "MelvorBase:ArtisanCreateRecipeGoalCategory" or "MelvorBase:HerbloreBrewPotionGroup"
                or "MelvorBase:HerbloreBrewPotionCategory" => GuildMeasure.Products,
            "MelvorBase:ArtisanCompleteStep" => GuildMeasure.Steps,
            "MelvorBase:ActionGainItemValue" when Str(d, "Currency") == "MelvorBase:GoldPieces" && Str(d, "Item") is null => GuildMeasure.Value,
            "MelvorBase:ArtisanPreserveItem" or "MelvorBase:PreserveCookingItem" or "MelvorBase:PreserveHerbloreItem" => GuildMeasure.Preserved,
            "MelvorBase:ArtisanSkipStep" => GuildMeasure.Skipped,
            "MelvorBase:WoodcuttingDamageTree" => GuildMeasure.Damage,
            "MelvorBase:WoodcuttingInstantCut" => GuildMeasure.Instant,
            "MelvorBase:MiningEarlyBreak" => GuildMeasure.Early,
            "MelvorBase:HuntingTrapAnimal" when Str(d, "Species") is null && !(Flag("WithoutFail") && Flag("UsingBait")) =>
                Flag("WithoutFail") ? GuildMeasure.FirstTry : Flag("UsingBait") ? GuildMeasure.Bait : GuildMeasure.Action,
            _ => (GuildMeasure?)null,
        };
        if (measure is null) return Blocked("This event has no planned route yet.");
        var work = new GuildWork(info.Id, info.Key, measure.Value, counter.Max) { Counter = counter };
        var rows = recipes.Where(r => Matches(r, d)).ToList();
        if (measure == GuildMeasure.Bait)
        {
            if (rows.Count != 1 || Str(rows[0].Json, "PreferredBait") is not { } bait)
                return Blocked("No preferred bait is defined for this animal.");
            work = work with { Subject = bait };
        }
        if (measure == GuildMeasure.Value) work = work with { Units = values };
        if (measure is GuildMeasure.Steps or GuildMeasure.Preserved)
        {
            var weights = rows.ToDictionary(r => r.Id, r => measure == GuildMeasure.Steps ? Num(r.Json, "Steps")
                : IngredientCount(r.Json, Str(d, "Item")), StringComparer.Ordinal);
            rows.RemoveAll(r => weights[r.Id] <= 0);
            work = work with { Units = weights };
        }
        return Plan(work, rows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal));
    }

    private static double IngredientCount(JsonElement recipe, string? item)
    {
        if (!recipe.TryGetProperty("Ingredients", out var ingredients) || ingredients.ValueKind != JsonValueKind.Object
            || !ingredients.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array) return 0;
        // OnRecipePreserved publishes the original ingredient amounts even with a cost modifier.
        return items.EnumerateArray().Where(i => item is null || Str(i, "Item") == item).Sum(i => Num(i, "Quantity"));
    }

    private static bool Matches(GameObject recipe, JsonElement d)
    {
        bool Match(string field, string? recipeField = null) =>
            Str(d, field) is not { } expected || Str(recipe.Json, recipeField ?? field) == expected;
        if ((Str(d, "Recipe") ?? Str(d, "Animal")) is { } id && recipe.Id != id) return false;
        if (!Match("Category") || !Match("Subcategory") || !Match("PotionGroup") || !Match("Potency") ||
            !Match("TargetType", "RecipeType") || !Match("Location", recipe.Type == "ThievingRecipe" ? "Category" : "Location")) return false;
        return Str(d, "GoalCategory") is not { } goal || recipe.Json.TryGetProperty("GoalCategories", out var categories)
            && categories.ValueKind == JsonValueKind.Array && categories.EnumerateArray().Any(v => v.GetString() == goal);
    }

    private static (string Unit, string Rule) Explain(GuildMeasure measure, string skill) => measure switch
    {
        GuildMeasure.Fish => ("catches", "Only casts that catch fish count. Junk, extra items and doubling add no catches."),
        GuildMeasure.Products => ("items", "Earn credit for each primary item produced, including extra quantities and doubling."),
        GuildMeasure.Harvest => ("harvests", "Harvest the named crop once per credit. Each regrowth counts. Doubling, cutting trees and buying logs give no extra harvests."),
        GuildMeasure.AnimalHours => ("animal hours", "Each animal of this kind earns one minute per enclosure tick, even as a child. Two animals earn two hours per hour together. Keep Auto Buy funded for replacements."),
        GuildMeasure.PetAnimals => ("animals petted", "Pet animals asking for attention individually. Pet all resets every pettable animal’s 48-hour cooldown. Only animals asking for attention earn credit."),
        GuildMeasure.Herd => ("herd", "Keep all required animals in one enclosure at the same time. Children count. An upgrade keeps the other animals. Following checks the saved Guild flag."),
        GuildMeasure.Steps => ("steps", "Completing the recipe credits its base step count, including steps skipped."),
        GuildMeasure.ItemGained => ("items", $"Only items gained through {skill} count. Existing stock, purchases and other skills give no credit."),
        GuildMeasure.MinorNodes => ("minor nodes", "Spend minor points on any eligible nodes. Each unlock increases knowledge per study in that constellation. Unspent points give no Guild credit."),
        GuildMeasure.MajorNodes => ("major nodes", "Unlock four minor nodes in one constellation to earn a major point there. Only spending the point on a major node counts."),
        GuildMeasure.CombatLoot => ("items", "Only combat loot counts. Each item in a stack gives credit, even if you later use or sell it."),
        GuildMeasure.Value => ("GP", $"Earn the base sale value of items gained through {skill}. Keep the items. Coins earned directly give no credit."),
        GuildMeasure.Preserved => ("ingredients", "Preserving ingredients gives credit for the recipe’s base quantities. Buying or gathering them gives none."),
        GuildMeasure.Skipped => ("skips", "Each step skipped while more than one step remains counts once."),
        GuildMeasure.Damage => ("damage", "Each hit credits the full damage roll, even when it exceeds the remaining tree health."),
        GuildMeasure.Instant => ("instant cuts", "Only an instant cut while the tree has more than one HP counts."),
        GuildMeasure.Early => ("early breaks", "Only a successful break roll counts. Filling the prospecting bar alone gives no credit."),
        GuildMeasure.FirstTry => ("first tries", "Only catches on the first trap attempt count. Failed attempts still take time and use supplies."),
        GuildMeasure.Bait => ("baited catches", "Enable preferred bait. Each trap attempt spends one. Only successful traps with bait count."),
        GuildMeasure.Level => ("levels", $"Reach the required {skill} level. Progress comes from your saved XP."),
        GuildMeasure.Technique => ("levels", "Run a path that trains this technique. Progress comes from its own XP."),
        GuildMeasure.Techniques => ("techniques", "A course can train several techniques. Each counts once when it reaches the required level."),
        _ when skill == "Agility" => ("runs", "Any completed path on the named course counts as one run."),
        _ => ("actions", "Each completed activity that meets the task requirements counts once, regardless of item quantity."),
    };
}
