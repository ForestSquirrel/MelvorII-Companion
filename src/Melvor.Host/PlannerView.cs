using System.Globalization;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// One goal of a plan, as the UI sends it. Kind: "level" (Skill, Target, Method fastest|selfsufficient|chosen, Rows),
/// "action" (Skill, RowId — or Rows, any of which counts — Count), "item" (Item, Quantity, UseBank), "combat" (Skills, Target, XpPerHour from a training
/// spot or null), "note" (Text). Group/GroupLabel: the Mastery Guild task the goal came from (UI grouping only).
/// </summary>
public sealed record PlanGoalDto(string Id, string Kind, string? Skill = null, int? Target = null, string? Method = null,
    IReadOnlyList<string>? Rows = null, string? RowId = null, string? RowName = null, double? Count = null, string? Item = null,
    double? Quantity = null, bool? UseBank = null, IReadOnlyList<string>? Skills = null, Dictionary<string, double>? XpPerHour = null,
    string? Text = null, string? Label = null, string? Group = null, string? GroupLabel = null, IReadOnlyList<string>? BestLoadout = null,
    Dictionary<string, string>? Sources = null, Dictionary<string, Dictionary<string, string>>? Options = null,
    IReadOnlyList<string>? Enemies = null, string? Style = null, string? Stance = null, string? Measure = null);

/// <summary>A way to get a step's item: key (goal "sources" value), name, skill (rows), its icon, items per hour now, usable now.</summary>
/// HoursPerUnit: hours per item with its inputs from scratch (what the planner compares); Kind: row, enemy, shop, open, upgrade;
/// Note: why it isn't usable, or a warning (rare drop).
public sealed record PlanSourceDto(string Key, string Name, ObjectRefDto? Skill, string? Icon, double PerHour, bool Available,
    double? HoursPerUnit = null, string? Note = null, string Kind = "row");

/// <summary>
/// AlwaysBestLoadout: every fight uses the best loadout you own (searched per enemy), not only the goals' BestLoadout enemies.
/// Whitelist: item ids taken as free and unlimited; Blacklist: item ids treated as nonexistent (<see cref="PlanLists"/>).
/// Overnight: fewer, longer jobs (overnight friendly mode, WIP; see <see cref="Planner"/>). FightSupplies: food, ammo, runes and
/// potions a fight uses are got as sub-steps (off: the bank's, then the shopping list).
/// </summary>
public sealed record PlanRequestDto(IReadOnlyList<PlanGoalDto> Goals, bool AlwaysBestLoadout = false,
    IReadOnlyList<string>? Whitelist = null, IReadOnlyList<string>? Blacklist = null, bool Overnight = false, bool FightSupplies = true);

/// <summary>The Planner's default item lists: farming produce (whitelist), pickaxes that come from geodes (blacklist).</summary>
public sealed record PlanListsDto(IReadOnlyList<ObjectRefDto> Whitelist, IReadOnlyList<ObjectRefDto> Blacklist);

/// <summary>A stretch of one calculator row (Row: its id, source type and name) between two levels of Skill (calculator key).</summary>
/// BankInputs: true when the stretch ran on the bank's own inputs, false when its inputs were got for it, null when it spends none.
/// NoPotion: the row without the toolbelt's consumables.
public sealed record PlanSegmentDto(string Skill, ObjectRefDto Row, int FromLevel, int ToLevel, double XpPerHour, double Hours, double Actions,
    bool? BankInputs = null, bool NoPotion = false);

/// <summary>A skill's levels over a step (or the plan) and its XP when that started (StartXp), for live progress.</summary>
public sealed record PlanSkillChangeDto(ObjectRefDto Skill, int FromLevel, int ToLevel, double XpGained, double StartXp);

public sealed record PlanQuantityDto(ObjectRefDto Item, double Quantity);

/// <summary>
/// One goal worked out (or, under Children, an input an item goal needed first). Hours: its own; TotalHours: with
/// its children. Missing: inputs the bank lacked; FromBank: what it took from the bank. Combat: the training spot a
/// combat goal searched (enemy, loadout, XP per hour). Options: the calculator options that shape this step's rows (hunting:
/// the trap of each trap type it uses, trapless, bait), with the goal's choices selected; null when the step has none.
/// </summary>
public sealed record PlanStepDto(string GoalId, string Title, double Hours, double TotalHours, bool Reached, ObjectRefDto? Item,
    string? Skill, string? RowId, TrainSpotDto? Combat, ObjectRefDto? Enemy, double Kills, OptimizeCandidateDto? Loadout,
    IReadOnlyList<ObjectRefDto> DroppedBy, string? Source, IReadOnlyList<PlanSourceDto> Sources, IReadOnlyList<PlanSegmentDto> Segments, IReadOnlyList<PlanSkillChangeDto> Skills,
    IReadOnlyList<PlanQuantityDto> Consumed, IReadOnlyList<PlanQuantityDto> Produced, IReadOnlyList<PlanQuantityDto> Missing,
    IReadOnlyList<PlanQuantityDto> FromBank, IReadOnlyList<string> Notes, IReadOnlyList<PlanStepDto> Children,
    IReadOnlyList<CalcOptionDto>? Options = null, IReadOnlyList<PlanQuantityDto>? Free = null, IReadOnlyList<PlanQuantityDto>? Currencies = null);

/// <summary>An item no step could make: how many, and the hours to get one (and all) from scratch when known.</summary>
public sealed record PlanShoppingDto(ObjectRefDto Item, double Quantity, double? UnitHours, double? Hours);

/// <summary>
/// InputSkills/UsesCombat: what of the save the plan depends on beyond the bank and the skills it levels itself (those are
/// its progress); InputSignature: their state when it was computed (compare with GET /api/plan/inputs to know whether a save re-read changes the plan).
/// </summary>
public sealed record PlanResultDto(IReadOnlyList<PlanStepDto> Steps, double TotalHours, IReadOnlyList<PlanSkillChangeDto> Skills,
    IReadOnlyList<PlanShoppingDto> Shopping, IReadOnlyList<PlanQuantityDto> BankChange, IReadOnlyList<string> Notes,
    IReadOnlyList<string> InputSkills, bool UsesCombat, string InputSignature, IReadOnlyDictionary<string, double> StartBank,
    IReadOnlyList<PlanQuantityDto>? Free = null, IReadOnlyList<PlanQuantityDto>? Currencies = null);

public sealed record PlanInputsDto(string Signature);

/// <summary>The current save's XP per skill (entity id), for the Planner's live progress bars.</summary>
public sealed record PlanProgressDto(IReadOnlyDictionary<string, double> Xp);

/// <summary>A Mastery Guild task turned into plan goals (one per unfinished requirement).</summary>
public sealed record PlanTaskDto(string TaskId, string Name, ObjectRefDto Skill, int Points, IReadOnlyList<PlanGoalDto> Goals);

/// <summary>
/// The Planner: runs an ordered list of goals (<see cref="Planner"/>) against the calculators at the levels the plan
/// reaches, as a background job; and turns Mastery Guild tasks into goals.
/// </summary>
internal sealed class PlannerView(Lookups lk, SaveWatcher? save, CalcView calc, ItemView items, SimView sim, MasteryView mastery, CombatView combat)
{
    private readonly JobSlot<JobStatusDto<PlanResultDto>> _job = new();

    public JobStatusDto<PlanResultDto> Start(PlanRequestDto req)
    {
        if (save?.Current is null || calc.State is not { } state)
            throw new InvalidOperationException("The Planner needs a save: none is loaded.");
        var goals = req.Goals.Select(ToGoal).ToList();
        var bank = save.Bank.ToDictionary(kv => kv.Key, kv => (double)kv.Value, StringComparer.Ordinal);
        // Skilling consumables already on a toolbelt (potions) are owned stock too: rows spend them before more are made.
        var belts = save.Current.ReadToolbelts();
        foreach (var (key, entity) in CalcView.SkillKeys)
            foreach (var (_, (item, qty)) in belts.GetValueOrDefault(entity) ?? [])
                if (qty > 0 && Consumable(item)) bank[item] = bank.GetValueOrDefault(item) + qty;
        // So are fight supplies outside the bank: potions on the combat toolbelt, worn ammo.
        foreach (var (_, (item, qty)) in belts.GetValueOrDefault(Melvor.Calc.CombatFight.Entity) ?? [])
            if (qty > 0 && Consumable(item)) bank[item] = bank.GetValueOrDefault(item) + qty;
        foreach (var sl in save.Current.ReadEquipment()?.Slots ?? [])
            if (sl.ItemId is { } worn && !sl.IsOccupied && sl.Quantity > 0 && Ammo(worn)) bank[worn] = bank.GetValueOrDefault(worn) + sl.Quantity;
        var job = _job.Start(new JobStatusDto<PlanResultDto>("", "starting", 0, goals.Count, 0, 0, false, null, null), (job, cancel, report) =>
        {
            var bestFor = req.Goals.SelectMany(g => g.BestLoadout ?? []).ToHashSet(StringComparer.Ordinal);
            var rates = new Rates(lk, calc, items, sim, combat, DroppedBy(), state, _combatCache, CombatSignature(state), bestFor, _loadoutCache,
                req.AlwaysBestLoadout, belts);
            var lists = new PlanLists((req.Whitelist ?? []).ToHashSet(StringComparer.Ordinal), (req.Blacklist ?? []).ToHashSet(StringComparer.Ordinal));
            var planner = new Planner(rates, state.Xp, bank, cancel, lists, req.Overnight, req.FightSupplies);
            var result = planner.Run(goals, p =>
                report(new JobStatusDto<PlanResultDto>(job.Id, p.Phase, p.Phase == "planning" ? p.GoalsDone : p.Done,
                    p.Phase == "planning" ? p.Goals : p.Total, p.Fraction, 0, false, null, null)));
            var dto = Dto(result, rates, goals, state);
            return new JobStatusDto<PlanResultDto>(job.Id, "done", goals.Count, goals.Count, 1, 0, true, null, dto);
        });
        return Status(job.Id)!;
    }

    /// <summary>The pickaxes whose damaged form only drops from geodes (Smithing repairs it): both forms are blacklisted by default.</summary>
    private static readonly string[] DefaultBlacklist =
    [
        "StonersPickaxe", "StonersPickaxeDamaged", "EssenceImbuedPickaxe", "EssenceImbuedPickaxeDamaged",
        "InfernalPickaxe", "InfernalPickaxeDamaged", "GemstonePickaxe", "GemstonePickaxeDamaged",
    ];

    /// <summary>Default lists: every Farming recipe's product (whitelist) and the geode pickaxes (blacklist).</summary>
    public PlanListsDto DefaultLists()
    {
        var produce = new List<string>();
        foreach (var r in lk.Data.OfType("FarmingRecipe"))
            if (r.Json.TryGetProperty("Product", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Object
                && Melvor.Calc.ActionCtx.Str(p, "Item") is { } id && lk.Data.Get("Item", id) is not null && !produce.Contains(id))
                produce.Add(id);
        var banned = DefaultBlacklist.Select(i => GameData.Qualify("MelvorBase", i)).Where(i => lk.Data.Get("Item", i) is not null);
        return new(produce.Select(ItemRef).ToList(), banned.Select(ItemRef).ToList());
    }

    /// <summary>Ammo (arrows, bolts, knives…): equipment with an ammo type, spent as it is used.</summary>
    private bool Ammo(string itemId) =>
        lk.Data.Get("Item", itemId) is { } it && it.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Equipment", out var eq) && eq.ValueKind == System.Text.Json.JsonValueKind.Object
        && Melvor.Calc.ActionCtx.Str(eq, "AmmoType") is not null;

    /// <summary>A toolbelt item spent as it is used (a potion): stackable with ConsumesOn triggers.</summary>
    private bool Consumable(string itemId) =>
        lk.Data.Get("Item", itemId) is { } it && it.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Toolbelt", out var tb) && tb.ValueKind == System.Text.Json.JsonValueKind.Object
        && tb.TryGetProperty("CanEquipQuantity", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.True
        && tb.TryGetProperty("ConsumesOn", out var on) && on.ValueKind == System.Text.Json.JsonValueKind.Array && on.GetArrayLength() > 0;

    public JobStatusDto<PlanResultDto>? Status(string id) => _job.Get(id) is { } job ? job.Status() : null;

    /// <summary>Training searches by skill set and combat setup, kept across plan runs (the search takes tens of seconds).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TrainSpotDto?> _combatCache = new(StringComparer.Ordinal);

    /// <summary>Best-loadout searches by enemy and combat setup, kept across plan runs.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)?> _loadoutCache =
        new(StringComparer.Ordinal);

    /// <summary>What the training search depends on: combat skill levels, worn items, slots still locked, items ever found (new gear).</summary>
    private string CombatSignature(PlayerState state) =>
        string.Join(",", SimView.TrainableSkills.Select(s => state.Level(s).ToString(CultureInfo.InvariantCulture)))
        + "|" + string.Join(",", state.WornItems.Order(StringComparer.Ordinal))
        + "|" + string.Join(",", sim.LockedSlotPins().Keys.Order(StringComparer.Ordinal))
        + "|" + (save?.Current is null ? 0 : save.Found.Count).ToString(CultureInfo.InvariantCulture);

    private IReadOnlyDictionary<string, HashSet<string>>? _droppedBy;

    /// <summary>Item → the enemies whose drop table names it (game data only, built once).</summary>
    private IReadOnlyDictionary<string, HashSet<string>> DroppedBy()
    {
        if (_droppedBy is not null) return _droppedBy;
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var e in lk.Data.OfType("Enemy"))
            if (e.Json.TryGetProperty("Drops", out var d)) Walk(d, e.Id);
        return _droppedBy = map;

        void Walk(System.Text.Json.JsonElement el, string enemy)
        {
            switch (el.ValueKind)
            {
                case System.Text.Json.JsonValueKind.String:
                    if (el.GetString() is { } id && lk.Data.Get("Item", id) is not null)
                        (map.TryGetValue(id, out var set) ? set : map[id] = new HashSet<string>(StringComparer.Ordinal)).Add(enemy);
                    break;
                case System.Text.Json.JsonValueKind.Object:
                    foreach (var p in el.EnumerateObject()) Walk(p.Value, enemy);
                    break;
                case System.Text.Json.JsonValueKind.Array:
                    foreach (var x in el.EnumerateArray()) Walk(x, enemy);
                    break;
            }
        }
    }

    /// <summary>The current save's state of what a plan depends on (levels of these skills, and the combat setup).</summary>
    public PlanInputsDto Inputs(IReadOnlyList<string> skills, bool combat) =>
        new(calc.State is { } state ? Signature(state, skills, combat) : "");

    private string Signature(PlayerState state, IReadOnlyList<string> skills, bool combat) =>
        string.Join(",", skills.Order(StringComparer.Ordinal).Select(s => $"{s}={state.Level(s)}")) + (combat ? "|" + CombatSignature(state) : "");

    public bool Cancel(string id) => _job.Cancel(id);

    private static PlanGoal ToGoal(PlanGoalDto g) => ToGoalKind(g) with
    {
        Sources = g.Sources,
        Options = g.Options?.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, string>)kv.Value, StringComparer.Ordinal),
    };

    private static PlanGoal ToGoalKind(PlanGoalDto g) => g.Kind switch
    {
        "level" => new SkillLevelGoal(g.Id, g.Skill ?? "", g.Target ?? 1, g.Method switch
        {
            "selfsufficient" => LevelMethod.SelfSufficient,
            "chosen" => LevelMethod.Chosen,
            _ => LevelMethod.Fastest,
        }, g.Rows ?? []) { UseBank = g.UseBank ?? true },
        "action" => new ActionGoal(g.Id, g.Skill ?? "", g.RowId is { } one ? [one] : g.Rows ?? [], g.Count ?? 0) { UseBank = g.UseBank ?? true },
        "item" => new ItemGoal(g.Id, g.Item ?? "", g.Quantity ?? 0, g.UseBank ?? true),
        "kill" => new KillGoal(g.Id, (g.Enemies ?? []).Select(e => GameData.Qualify("MelvorBase", e)).ToList(), g.Count ?? 0,
            g.Style, g.Stance, g.Measure == "damage", g.Label),
        "combat" => new CombatLevelGoal(g.Id, (g.Skills ?? []).Select(s => GameData.Qualify("MelvorBase", s)).ToList(), g.Target ?? 1,
            g.XpPerHour?.ToDictionary(kv => GameData.Qualify("MelvorBase", kv.Key), kv => kv.Value, StringComparer.Ordinal), g.Label),
        _ => new NoteGoal(g.Id, g.Text ?? g.Label ?? ""),
    };

    // ---- result → DTO ---------------------------------------------------------------------------------------------

    private ObjectRefDto SkillRef(string keyOrEntity)
    {
        string entity = keyOrEntity.Contains(':') ? keyOrEntity
            : CalcView.SkillKeys.FirstOrDefault(s => s.Key == keyOrEntity).Entity ?? keyOrEntity;
        return new ObjectRefDto(entity, "Skill", Skills.Name(entity), Skills.Icon(entity));
    }

    private ObjectRefDto EnemyRef(string id) => lk.Ref("Enemy", id) with { Icon = lk.Data.Get("Enemy", id)?.Icon };

    private ObjectRefDto ItemRef(string id) => lk.Ref(lk.Data.Get("Item", id) is null ? "Currency" : "Item", id);

    private IReadOnlyList<PlanQuantityDto> Quantities(IReadOnlyDictionary<string, double> q) =>
        q.Where(kv => Math.Abs(kv.Value) > 1e-9).OrderByDescending(kv => Math.Abs(kv.Value))
            .Select(kv => new PlanQuantityDto(ItemRef(kv.Key), kv.Value)).ToList();

    private PlanSkillChangeDto Skill(PlanSkillChange s) => new(SkillRef(s.Skill), s.FromLevel, s.ToLevel, s.XpGained, s.StartXp);

    private PlanResultDto Dto(PlanResult r, Rates rates, IReadOnlyList<PlanGoal> goals, PlayerState state)
    {
        // Skills whose level shaped the plan: every skill a step levelled or used (their start level sets the rates).
        var skills = new HashSet<string>(StringComparer.Ordinal);
        var bankItems = new HashSet<string>(StringComparer.Ordinal);
        void Walk(PlanStep s)
        {
            if (s.ItemId is not null) bankItems.Add(s.ItemId);
            foreach (var k in s.Skills) skills.Add(k.Skill);
            foreach (var seg in s.Segments) if (rates.SkillEntity(seg.Skill) is { } e) skills.Add(e);
            foreach (var c in s.Children) Walk(c);
        }
        foreach (var s in r.Steps) Walk(s);
        foreach (var g in goals)
            if (g switch { SkillLevelGoal l => l.Skill, ActionGoal a => a.Skill, _ => null } is { } key && rates.SkillEntity(key) is { } e) skills.Add(e);
        bool combat = goals.Any(g => g is CombatLevelGoal { XpPerHour: null });
        // Skills the plan itself levels are its progress (the live bars show it), not a reason to recompute.
        skills.ExceptWith(r.Skills.Select(k => k.Skill));
        var list = skills.Order(StringComparer.Ordinal).ToList();
        return new(
            r.Steps.Select(s => Step(s, rates, goals.FirstOrDefault(g => g.Id == s.GoalId)?.Options)).ToList(), r.TotalHours, r.Skills.Select(Skill).ToList(),
            r.Shopping.Select(l => new PlanShoppingDto(ItemRef(l.ItemId), l.Quantity, l.UnitHours, l.UnitHours * l.Quantity)).ToList(),
            Quantities(r.BankChange), r.Notes, list, combat, Signature(state, list, combat),
            bankItems.ToDictionary(i => i, i => (double)(save?.Bank.GetValueOrDefault(i) ?? 0), StringComparer.Ordinal),
            Quantities(r.Free ?? new Dictionary<string, double>()), Quantities(r.Currencies ?? new Dictionary<string, double>()));
    }

    public PlanProgressDto Progress() => new(calc.State?.Xp ?? new Dictionary<string, double>());

    private PlanStepDto Step(PlanStep s, Rates rates, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? options) => new(
        s.GoalId, s.Title, s.Hours, s.TotalHours, s.Reached, s.ItemId is null ? null : ItemRef(s.ItemId), s.Skill, s.RowId,
        s.CombatSpot is null ? null : _combatCache.GetValueOrDefault(s.CombatSpot),
        s.Enemy is null ? null : EnemyRef(s.Enemy), s.Kills,
        s.FightLoadout is null ? null : _loadoutCache.GetValueOrDefault(s.FightLoadout)?.Loadout,
        s.DroppedBy.Select(EnemyRef).ToList(), s.Source,
        s.Sources.Select(o => new PlanSourceDto(o.Key, o.Name, o.Skill is null ? null : SkillRef(o.Skill),
            o.Key.StartsWith("enemy:", StringComparison.Ordinal) ? lk.Data.Get("Enemy", o.Key[6..])?.Icon
                : o.Key.StartsWith("row:", StringComparison.Ordinal) ? o.Skill is null ? null : rates.RowRef(o.Skill, o.Key[(o.Key.IndexOf('/') + 1)..], o.Name).Icon
                : ItemRecipes.Icon(lk, o.Key),
            o.PerHour, o.Available, o.HoursPerUnit, o.Note, o.Key[..Math.Max(0, o.Key.IndexOf(':'))])).ToList(),
        s.Segments.Select(x => new PlanSegmentDto(x.Skill, rates.RowRef(x.Skill, x.RowId, x.Name), x.FromLevel, x.ToLevel, x.XpPerHour, x.Hours, x.Actions,
            x.BankInputs, x.Variant == PlanRow.NoPotion)).ToList(),
        s.Skills.Select(Skill).ToList(), Quantities(s.Consumed), Quantities(s.Produced), Quantities(s.Missing), Quantities(s.FromBank),
        s.Notes, s.Children.Select(c => Step(c, rates, options)).ToList(), HuntingOptions(s, rates, options?.GetValueOrDefault("hunting")),
        Quantities(s.Free), Quantities(s.Currencies));

    /// <summary>
    /// A step's hunting setup: the trap option of each trap type its animals use, and trapless / bait when one of them
    /// allows it (the Hunting calculator's options, with the goal's choices).
    /// </summary>
    private IReadOnlyList<CalcOptionDto>? HuntingOptions(PlanStep s, Rates rates, IReadOnlyDictionary<string, string>? chosen)
    {
        var animals = s.Segments.Where(x => x.Skill == "hunting").Select(x => x.RowId).ToHashSet(StringComparer.Ordinal);
        if (s.Skill == "hunting" && s.RowId is not null) animals.Add(s.RowId);
        if (animals.Count == 0) return null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in animals)
        {
            if (lk.Data.Get("HuntingAnimal", id) is not { } a) continue;
            if (Melvor.Calc.ActionCtx.Str(a.Json, "TrapType") is { } tt) keys.Add("trap:" + tt);
            if (a.Json.TryGetProperty("EnableTrapless", out var et) && et.ValueKind == System.Text.Json.JsonValueKind.True) keys.Add("trapless");
            if (Melvor.Calc.ActionCtx.Str(a.Json, "PreferredBait") is not null) keys.Add("bait");
        }
        var list = rates.CalcOptions("hunting", chosen).Where(o => keys.Contains(o.Key)).ToList();
        return list.Count == 0 ? null : list;
    }

    // ---- Mastery Guild task → goals -------------------------------------------------------------------------------

    /// <summary>
    /// One goal per unfinished requirement: crafting a recipe → do it the remaining times; gaining an item → get that
    /// many (bank not counted: the task counts gains); equipping → get one (bank counts) and a checklist line; killing or
    /// damaging enemies → a kill goal on the eligible enemies; anything else (conditions) → a checklist line with its progress.
    /// </summary>
    public PlanTaskDto? MasteryTask(string taskId)
    {
        if (mastery.Task(taskId) is not { } found) return null;
        var (skill, task) = found;
        var goals = new List<PlanGoalDto>();
        string group = "mt:" + task.Id;
        string groupLabel = $"{Skills.Name(skill)} mastery: {task.Name}";
        int n = 0;
        string Id() => $"{group}#{n++}";
        string? taskSkill = calc.SkillKey(skill);
        var fight = mastery.CombatGoal(task.Id);
        foreach (var r in task.Requirements)
        {
            if (r.Met == true) continue;
            if (fight is not null && r.Kind == "goal" && (r.Ref is null || r.Ref.Type == "Enemy") && r.Max is { } total)
            {
                double left = Math.Max(0, total - (r.Progress ?? 0));
                if (left <= 0) continue;
                goals.Add(new PlanGoalDto(Id(), "kill", Count: left, Label: r.Label, Group: group, GroupLabel: groupLabel,
                    Enemies: fight.Enemies, Style: fight.Style, Stance: fight.Stance, Measure: fight.Damage ? "damage" : "kills"));
                if (fight.Unplanned.Count > 0)
                    goals.Add(new PlanGoalDto(Id(), "note", Text: $"{r.Label}: also {string.Join(", ", fight.Unplanned)} (not planned)", Group: group, GroupLabel: groupLabel));
                fight = null;
                continue;
            }
            double? remaining = r.Max is { } max ? Math.Max(0, max - (r.Progress ?? 0)) : r.Quantity;
            string progress = r.Max is { } m ? $" ({r.Progress ?? 0:N0} / {m:N0})" : "";
            string? rowSkill = r.Ref is { } rf && CalcSourceTypes.Contains(rf.Type) && lk.Skills.SkillOf(rf.Type, rf.Id) is { } ent ? calc.SkillKey(ent) : null;
            List<string>? matching = r.Kind == "goal" && rowSkill is null && taskSkill is not null && r.Ref is { } cat && r.Ref.Type != "Item"
                ? MatchingRows(taskSkill, [cat.Id, .. r.Extras.Where(e => e.Ref is not null).Select(e => e.Ref!.Id)]) : null;
            if (r.Kind == "goal" && rowSkill is not null && remaining is > 0)
                goals.Add(new PlanGoalDto(Id(), "action", Skill: rowSkill, RowId: r.Ref!.Id, RowName: r.Ref.Name, Count: Math.Ceiling(remaining.Value),
                    Label: r.Label, Group: group, GroupLabel: groupLabel));
            else if (matching is { Count: > 0 } && remaining is > 0)
                goals.Add(new PlanGoalDto(Id(), "action", Skill: taskSkill, Rows: matching, Count: Math.Ceiling(remaining.Value),
                    Label: r.Label, Group: group, GroupLabel: groupLabel));
            else if (r.Ref is null && LevelCondition(r.Label) is { } lv)
                goals.Add(lv.Combat
                    ? new PlanGoalDto(Id(), "combat", Skills: [lv.Skill], Target: lv.Level, Label: null, Group: group, GroupLabel: groupLabel)
                    : new PlanGoalDto(Id(), "level", Skill: lv.Skill, Target: lv.Level, Method: "selfsufficient", Group: group, GroupLabel: groupLabel));
            else if (r.Ref is { Type: "Item" } item && (r.Before ?? "").StartsWith("Equip", StringComparison.Ordinal))
            {
                if ((r.Owned ?? 0) < 1)
                    goals.Add(new PlanGoalDto(Id(), "item", Item: item.Id, Quantity: 1, UseBank: true, Label: r.Label, Group: group, GroupLabel: groupLabel));
                goals.Add(new PlanGoalDto(Id(), "note", Text: r.Label, Group: group, GroupLabel: groupLabel));
            }
            else if ((r.Ref?.Type == "Item" || r.Jump is not null) && remaining is > 0 && r.Kind != "trigger")
                goals.Add(new PlanGoalDto(Id(), "item", Item: r.Ref?.Type == "Item" ? r.Ref.Id : r.Jump, Quantity: Math.Ceiling(remaining.Value), UseBank: false,
                    Label: r.Label, Group: group, GroupLabel: groupLabel));
            else
                goals.Add(new PlanGoalDto(Id(), "note", Text: r.Label + progress, Group: group, GroupLabel: groupLabel));
        }
        if (goals.Count == 0)
            goals.Add(new PlanGoalDto(Id(), "note", Text: task.State == "Complete" ? "Task already complete." : task.Name, Group: group, GroupLabel: groupLabel));
        return new PlanTaskDto(task.Id, task.Name, SkillRef(skill), task.Points, goals);
    }

    /// <summary>
    /// The skill's calculator rows whose recipe names every one of <paramref name="refs"/> (as its category,
    /// subcategory, potion group, recipe type… or one of its goal categories): "craft any [Copper Gear] [Melee Weapons]".
    /// </summary>
    private List<string> MatchingRows(string skillKey, IReadOnlyList<string> refs)
    {
        if (calc.SourceType(skillKey) is not { } type || CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity is not { } entity) return [];
        var rows = new List<string>();
        foreach (var o in lk.Data.OfType(type))
        {
            if (lk.Skills.SkillOf(type, o.Id) != entity) continue;
            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in o.Json.EnumerateObject())
                if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String && p.Value.GetString() is { } v) values.Add(v);
                else if (p.Name == "GoalCategories" && p.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var g in p.Value.EnumerateArray())
                        if (g.ValueKind == System.Text.Json.JsonValueKind.String && g.GetString() is { } gv) values.Add(gv);
            if (refs.All(values.Contains)) rows.Add(o.Id);
        }
        return rows;
    }

    /// <summary>"Agility 80": a skill (calculator key, or a combat skill entity) and level, or null.</summary>
    private (string Skill, int Level, bool Combat)? LevelCondition(string label)
    {
        int space = label.LastIndexOf(' ');
        if (space <= 0 || !int.TryParse(label[(space + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int level)) return null;
        string name = label[..space];
        foreach (var (key, entity) in CalcView.SkillKeys)
            if (Skills.Name(entity) == name) return (key, level, false);
        foreach (var entity in SimView.TrainableSkills)
            if (Skills.Name(entity) == name) return (entity, level, true);
        return null;
    }

    /// <summary>Source types the calculators have rows for.</summary>
    private static readonly HashSet<string> CalcSourceTypes =
    [
        "WoodcuttingRecipe", "FishingRecipe", "MiningRecipe", "ThievingRecipe", "ArtisanRecipe", "FiremakingRecipe", "CookingRecipe",
        "AstrologyConstellation", "HerbloreRecipe", "HuntingAnimal", "FarmingRecipe", "RanchingAnimal",
    ];

    // ---- the calculators for the planner --------------------------------------------------------------------------

    /// <summary>
    /// The planner's view of the calculators: rows at the plan's levels (a what-if player with the plan's XP; cached
    /// per skill and level set within one plan), producers from the rate book, unit hours from scratch, combat spots.
    /// </summary>
    private sealed class Rates(Lookups lk, CalcView calc, ItemView items, SimView sim, CombatView combat,
        IReadOnlyDictionary<string, HashSet<string>> droppedBy, PlayerState state,
        System.Collections.Concurrent.ConcurrentDictionary<string, TrainSpotDto?> combatCache, string combatSignature,
        IReadOnlySet<string> bestFor,
        System.Collections.Concurrent.ConcurrentDictionary<string, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)?> loadoutCache,
        bool alwaysBest, IReadOnlyDictionary<string, Dictionary<string, (string Item, int Quantity)>> belts) : IPlanRates
    {
        private static readonly IReadOnlyDictionary<string, string?> NoOptions = new Dictionary<string, string?>();
        private readonly Dictionary<string, IReadOnlyList<CalcOptionDto>> _calcOptions = new(StringComparer.Ordinal);

        private static string OptionsKey(IReadOnlyDictionary<string, string>? options) =>
            options is null ? "" : string.Join(";", options.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));

        private static IReadOnlyDictionary<string, string?> Opts(IReadOnlyDictionary<string, string>? options) =>
            options is null ? NoOptions : options.ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.Ordinal);

        /// <summary>A calculator's options with these choices selected (from a plan run's tables, else the current levels).</summary>
        public IReadOnlyList<CalcOptionDto> CalcOptions(string skillKey, IReadOnlyDictionary<string, string>? options)
        {
            string key = skillKey + "|" + OptionsKey(options);
            if (_calcOptions.TryGetValue(key, out var cached)) return cached;
            return _calcOptions[key] = calc.Table(skillKey, Opts(options), state)?.Options ?? [];
        }
        private readonly Dictionary<string, IReadOnlyList<PlanRow>> _rows = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string? Icon, string Type)> _rowInfo = new(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, double?>? _unitHours;

        public string ItemName(string itemId) => lk.NameOf("Item", itemId);

        public string SkillName(string keyOrEntity) =>
            Skills.Name(keyOrEntity.Contains(':') ? keyOrEntity : SkillEntity(keyOrEntity) ?? keyOrEntity);

        public string? SkillEntity(string skillKey) => CalcView.SkillKeys.FirstOrDefault(s => s.Key == skillKey).Entity;

        public IReadOnlyList<PlanRow> Rows(string skillKey, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null)
        {
            string levels = string.Join(",", xp.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => Melvor.Core.Saves.ExperienceTable.LevelFromXp(kv.Value).ToString(CultureInfo.InvariantCulture)));
            string key = skillKey + "|" + OptionsKey(options) + "|" + levels;
            if (_rows.TryGetValue(key, out var cached)) return cached;
            var who = state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal));
            var table = calc.Table(skillKey, Opts(options), who);
            if (table is not null) _calcOptions[skillKey + "|" + OptionsKey(options)] = table.Options;
            var rows = table is null ? [] : table.Rows.Select(r =>
            {
                _rowInfo[skillKey + "|" + r.Id] = (r.Icon, calc.SourceType(skillKey) ?? "CalcRow");
                return ToRow(r);
            }).ToList();
            // Rows that spend toolbelt consumables (potions) also come without them: the planner takes the faster in total time.
            if (table is not null && SkillEntity(skillKey) is { } entity && belts.GetValueOrDefault(entity) is { Count: > 0 } belt)
            {
                var spent = table.Rows.SelectMany(r => r.Costs.Where(c => c.When.StartsWith("toolbelt", StringComparison.Ordinal)).Select(c => c.Item.Id))
                    .ToHashSet(StringComparer.Ordinal);
                var slots = belt.Where(kv => spent.Contains(kv.Value.Item)).Select(kv => kv.Key).ToList();
                if (slots.Count > 0)
                {
                    var bare = new Dictionary<string, string>(options ?? new Dictionary<string, string>(), StringComparer.Ordinal);
                    foreach (var slot in slots) bare["tb:" + slot] = "none";
                    var withTools = table.Rows.Where(r => r.Costs.Any(c => c.When.StartsWith("toolbelt", StringComparison.Ordinal))).Select(r => r.Id)
                        .ToHashSet(StringComparer.Ordinal);
                    if (calc.Table(skillKey, Opts(bare), who) is { } plain)
                        rows.AddRange(plain.Rows.Where(r => withTools.Contains(r.Id))
                            .Select(r => ToRow(r) with { Name = r.Name + " (no consumables)", Variant = PlanRow.NoPotion }));
                }
            }
            return _rows[key] = rows;
        }

        private readonly Dictionary<string, IReadOnlyList<PlanRecipe>> _recipes = new(StringComparer.Ordinal);

        public IReadOnlyList<PlanRecipe> Recipes(string itemId, IReadOnlyDictionary<string, double> xp)
        {
            string key = itemId + "|" + string.Join(",", xp.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => Melvor.Core.Saves.ExperienceTable.LevelFromXp(kv.Value).ToString(CultureInfo.InvariantCulture)));
            if (_recipes.TryGetValue(key, out var cached)) return cached;
            return _recipes[key] = ItemRecipes.For(lk, itemId, state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal)));
        }

        private static PlanRow ToRow(CalcRowDto r)
        {
            double V(string k) => r.Values.TryGetValue(k, out var v) && v is { } d && double.IsFinite(d) ? d : 0;
            double xp = V("xp");
            double xpPer = r.Breakdown.FirstOrDefault(b => b.Name == "XP per action")?.Value ?? 0;
            double actions = V("crafts") > 0 ? V("crafts") : V("runs") > 0 ? V("runs") : xpPer > 0 ? xp / xpPer : 0;
            var gives = r.Items.Where(i => i.Item.Type == "Item" && i.PerHour > 0).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            // Toolbelt consumables (potions) are inputs too: equipped ones joined the plan's bank, more get made or bought.
            var costs = r.Costs.Where(i => i.Item.Type == "Item" && i.PerHour > 0).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            return new PlanRow(r.Id, r.Name, r.Unlocked, r.LevelRequired, xp, actions, gives, costs);
        }

        public ObjectRefDto RowRef(string skillKey, string rowId, string name) =>
            _rowInfo.TryGetValue(skillKey + "|" + rowId, out var i) ? new ObjectRefDto(rowId, i.Type, name, i.Icon) : new ObjectRefDto(rowId, "CalcRow", name, null);

        public IReadOnlyList<PlanProducer> Producers(string itemId) =>
            calc.Producers(itemId)
                .Where(e => calc.SourceType(e.Skill) is not { } type || lk.Locations.UnavailableReason(type, e.RowId) is null)
                .Select(e => new PlanProducer(e.Skill, e.RowId)).ToList();

        public double? UnitHours(string itemId) => (_unitHours ??= items.UnitHoursFromScratch()).GetValueOrDefault(itemId);

        /// <summary>With "always best loadout", how many of an item's droppers get a loadout search.</summary>
        private const int AlwaysBestMax = 4;

        private CombatDto? _fights;
        private bool _fightsFailed;

        public IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel)
        {
            if (!droppedBy.TryGetValue(itemId, out var enemyIds) || !EnsureFights(progress, cancel)) return [];
            var reachable = _fights!.Enemies
                .Where(e => enemyIds.Contains(e.Id) && (sim.Unlocks?.Enemy(e.Id) ?? Access.Open) != Access.Locked).ToList();
            // "Always best loadout": search the enemies that drop the most of it per kill (a common drop like bones has
            // dozens of droppers; each search takes seconds).
            var searched = alwaysBest
                ? reachable.OrderByDescending(e => e.Drops.Where(d => d.Item.Id == itemId).Sum(d => d.Chance * d.Quantity))
                    .Take(AlwaysBestMax).Select(e => e.Id).ToHashSet(StringComparer.Ordinal)
                : [];
            return reachable
                .Select(e => bestFor.Contains(e.Id) || searched.Contains(e.Id) ? Best(e) : new PlanCombatSource(e.Id, e.Name, e.Values["kills"] ?? 0,
                    e.XpBySkill ?? new Dictionary<string, double>(),
                    Sum(e.Drops), Sum(e.Used), null, e.Hp))
                .ToList();

            // The enemy's rates with the best loadout you own (searched once per enemy and combat setup).
            PlanCombatSource Best(CombatEnemyRowDto e)
            {
                string key = e.Id + "|" + combatSignature;
                if (!loadoutCache.TryGetValue(key, out var found))
                    loadoutCache[key] = found = sim.BestLoadout(e.Id, progress is null ? null : p => progress("optimizing", p.Done, p.Total), cancel);
                return FromRun(e, found, key);
            }
        }

        /// <summary>An enemy's rates from a searched loadout's run (0 kills when nothing could fight it); potions it uses are costs.</summary>
        private PlanCombatSource FromRun(CombatEnemyRowDto e, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)? found, string key)
        {
            if (found is not { Run: var run }) return new PlanCombatSource(e.Id, e.Name, 0, new Dictionary<string, double>(), Zero(e.Drops), new Dictionary<string, double>(), key, e.Hp);
            var xp = new Dictionary<string, double>(run.XpBySkill, StringComparer.Ordinal);
            if (run.PrayerXpPerHour > 0) xp["MelvorBase:Prayer"] = xp.GetValueOrDefault("MelvorBase:Prayer") + run.PrayerXpPerHour;
            var gives = Zero(e.Drops);
            foreach (var (id, q) in run.DropsPerHour) if (lk.Data.Get("Item", id) is not null && double.IsFinite(q) && q >= 0) gives[id] = q;
            var costs = run.UsedPerHour.Where(kv => lk.Data.Get("Item", kv.Key) is not null && double.IsFinite(kv.Value) && kv.Value > 0)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            return new PlanCombatSource(e.Id, e.Name, run.KillsPerHour, xp, gives, costs, key, e.Hp);

            static Dictionary<string, double> Zero(IEnumerable<ItemRateDto> rates) =>
                rates.GroupBy(r => r.Item.Id).ToDictionary(g => g.Key, _ => 0.0, StringComparer.Ordinal);
        }

        /// <summary>Enemies searched per kill/damage task: ranked by the All enemies table (current gear), the best few searched.</summary>
        private const int TaskFightsSearched = 3;

        public IReadOnlyList<PlanCombatSource> TaskFights(IReadOnlyList<string> enemyIds, string? style, string? stance, bool damage,
            Action<string, int, int>? progress, CancellationToken cancel)
        {
            if (!EnsureFights(progress, cancel)) return [];
            var wanted = enemyIds.ToHashSet(StringComparer.Ordinal);
            // Likeliest first: most kills (damage: kills × HP) per hour with the current gear; then the weakest.
            var picks = _fights!.Enemies
                .Where(e => wanted.Contains(e.Id) && !lk.Locations.IsDungeonOnly(e.Id) && (sim.Unlocks?.Enemy(e.Id) ?? Access.Open) != Access.Locked)
                .OrderByDescending(e => (e.Values["kills"] ?? 0) * (damage ? e.Hp : 1)).ThenBy(e => e.Hp)
                .Take(TaskFightsSearched).ToList();
            var list = new List<PlanCombatSource>();
            for (int i = 0; i < picks.Count; i++)
            {
                var e = picks[i];
                string key = $"{e.Id}|{style}|{stance}|{combatSignature}";
                int at = i;
                if (!loadoutCache.TryGetValue(key, out var found))
                    loadoutCache[key] = found = sim.BestLoadout(e.Id, progress is null ? null : p => progress($"optimizing {at + 1}/{picks.Count}", p.Done, p.Total),
                        cancel, style, stance);
                list.Add(FromRun(e, found, key));
            }
            return list;
        }

        /// <summary>
        /// Every enemy with the current gear (the All enemies table; cached there across save re-reads), once per plan run;
        /// false when it failed.
        /// </summary>
        private bool EnsureFights(Action<string, int, int>? progress, CancellationToken cancel)
        {
            if (_fightsFailed) return false;
            if (_fights is not null) return true;
            try
            {
                _fights = combat.Compute(new CombatRequest(null, null, null, null, null), cancel,
                    progress is null ? null : (done, total) => progress("fighting", done, total));
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                _fightsFailed = true;
                return false;
            }
        }

        private static Dictionary<string, double> Sum(IEnumerable<ItemRateDto> rates)
        {
            var d = new Dictionary<string, double>(StringComparer.Ordinal);
            // Zero rates stay (an enemy your gear can't kill still names the drop).
            foreach (var r in rates) if (double.IsFinite(r.PerHour) && r.PerHour >= 0) d[r.Item.Id] = d.GetValueOrDefault(r.Item.Id) + r.PerHour;
            return d;
        }

        public PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
            Action<string, int, int>? progress, CancellationToken cancel)
        {
            // The training search works from the save's levels and gear, so one search per skill set and combat setup
            // serves every level and every later plan run until that setup changes.
            string key = string.Join(",", skills.Order(StringComparer.Ordinal)) + "|" + combatSignature;
            if (!combatCache.TryGetValue(key, out var spot))
                combatCache[key] = spot = sim.TrainingSpot(skills, progress is null ? null : (phase, done, total) => progress("training", done, total), cancel);
            return spot is null ? null : new PlanCombatSpot(spot.XpBySkill, key);
        }
    }
}
