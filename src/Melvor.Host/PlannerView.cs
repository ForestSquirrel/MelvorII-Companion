// SPDX-License-Identifier: MIT
using System.Globalization;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using UnitCosts = Melvor.Calc.World.UnitCosts;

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
    IReadOnlyList<string>? Enemies = null, string? Style = null, string? Stance = null, string? Measure = null, string? Technique = null,
    int? MinHit = null, bool? Overnight = null, bool? FightSupplies = null, double? GoldTarget = null,
    Dictionary<string, Dictionary<string, bool>>? SellOverrides = null);

/// <summary>A way to get a step's item: key (goal "sources" value), name, skill (rows), its icon, items per hour now, usable now.</summary>
/// HoursPerUnit: hours per item with its inputs from scratch (what the planner compares); Kind: row, enemy, shop, open, upgrade;
/// Note: why it isn't usable, or a warning (rare drop).
public sealed record PlanSourceDto(string Key, string Name, ObjectRefDto? Skill, string? Icon, double PerHour, bool Available,
    double? HoursPerUnit = null, string? Note = null, string Kind = "row", IReadOnlyList<PlanQuantityDto>? Takes = null);

/// <summary>
/// AlwaysBestLoadout: every fight uses the best loadout you own (searched per enemy), not only the goals' BestLoadout enemies.
/// Whitelist: item ids taken as free and unlimited; Blacklist: item ids treated as nonexistent (<see cref="PlanLists"/>).
/// Overnight: fewer, longer jobs (overnight friendly mode, WIP; see <see cref="Planner"/>). FightSupplies: food, ammo, runes and
/// potions a fight uses are got as sub-steps (off: the bank's, then the shopping list). Loadout: settings of every loadout and
/// training search the plan makes (null: defaults).
/// </summary>
public sealed record PlanRequestDto(IReadOnlyList<PlanGoalDto> Goals, bool AlwaysBestLoadout = false,
    IReadOnlyList<string>? Whitelist = null, IReadOnlyList<string>? Blacklist = null, bool Overnight = false, bool FightSupplies = true,
    PlanFarmingDto? Farming = null, bool MergeShared = false, PlanLoadoutDto? Loadout = null, IReadOnlyList<string>? SellByDefault = null)
{
    // The old Planner stores these IDs on goals but applies the union to
    // the whole plan. The world model supplies the same set directly.
    internal IReadOnlySet<string>? LootEnemies { get; init; }
    internal IReadOnlySet<string> EnemiesToSearch() =>
        LootEnemies ?? Goals.SelectMany(g => g.BestLoadout ?? []).ToHashSet(StringComparer.Ordinal);

    internal PlanLists ItemLists() => Whitelist is not { Count: > 0 } && Blacklist is not { Count: > 0 }
        ? PlanLists.None
        : new PlanLists((Whitelist ?? []).ToHashSet(StringComparer.Ordinal), (Blacklist ?? []).ToHashSet(StringComparer.Ordinal));
}

/// <summary>Farming for the plan: compost on every plot that takes it (null: none); plots per category id the plan may use (missing: every unlocked one).</summary>
public sealed record PlanFarmingDto(string? Compost = null, Dictionary<string, int>? Plots = null);

/// <summary>What the passive lanes can use: Farming categories (plots unlocked in the save of all), composts, the save's pastures.</summary>
public sealed record PlanPassiveSetupDto(IReadOnlyList<PlanFarmCategoryDto> Categories, IReadOnlyList<PlanQuantityDto> Composts,
    IReadOnlyList<PlanPastureDto> Pastures);

public sealed record PlanFarmCategoryDto(string Id, string Name, string? Icon, int Unlocked, int Total);

/// <summary>A pasture the save holds: its enclosure (null: none built), how many animals it holds, the animals in it.</summary>
public sealed record PlanPastureDto(string Land, string Name, string? Enclosure, int Capacity, IReadOnlyList<PlanQuantityDto> Animals);

/// <summary>A passive lane over the plan (<see cref="PlanPassiveReport"/>).</summary>
public sealed record PlanPassiveDto(string Lane, string Name, string Kind, double Hours, double Waited,
    IReadOnlyList<PlanQuantityDto> Gave, IReadOnlyList<PlanQuantityDto> Took, IReadOnlyList<PlanSkillXpDto> Xp);

public sealed record PlanSkillXpDto(ObjectRefDto Skill, double Xp);

/// <summary>The Planner's default item lists: an empty whitelist, pickaxes that come from geodes (blacklist).</summary>
public sealed record PlanListsDto(IReadOnlyList<ObjectRefDto> Whitelist, IReadOnlyList<ObjectRefDto> Blacklist);

/// <summary>A stretch of one calculator row (Row: its id, source type and name) between two levels of Skill (calculator key).</summary>
/// BankInputs: true when the stretch ran on the bank's own inputs, false when its inputs were got for it, null when it spends none.
/// NoPotion: the row without the toolbelt's consumables. Makes / Uses: what the stretch makes and spends. Reason: why the plan
/// switched to it from the stretch before (null for the first).
public sealed record PlanSegmentDto(string Skill, ObjectRefDto Row, int FromLevel, int ToLevel, double XpPerHour, double Hours, double Actions,
    bool? BankInputs = null, bool NoPotion = false, IReadOnlyList<PlanQuantityDto>? Makes = null, IReadOnlyList<PlanQuantityDto>? Uses = null,
    string? Reason = null);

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
    IReadOnlyList<CalcOptionDto>? Options = null, IReadOnlyList<PlanQuantityDto>? Free = null, IReadOnlyList<PlanQuantityDto>? Currencies = null,
    double Wait = 0, string? Lane = null, double Quantity = 0, IReadOnlyDictionary<string, double>? Advances = null,
    IReadOnlyList<PlanSale>? Sales = null, PlanGold? Gold = null);

/// <summary>An item no step could make: how many, and the hours to get one (and all) from scratch when known.</summary>
public sealed record PlanShoppingDto(ObjectRefDto Item, double Quantity, double? UnitHours, double? Hours);

/// <summary>
/// InputSkills/UsesCombat: what of the save the plan depends on beyond the bank and the skills it levels itself (those are
/// its progress); InputSignature: their state when it was computed (compare with GET /api/plan/inputs to know whether a save re-read changes the plan).
/// </summary>
public sealed record PlanResultDto(IReadOnlyList<PlanStepDto> Steps, double TotalHours, IReadOnlyList<PlanSkillChangeDto> Skills,
    IReadOnlyList<PlanShoppingDto> Shopping, IReadOnlyList<PlanQuantityDto> BankChange, IReadOnlyList<string> Notes,
    IReadOnlyList<string> InputSkills, bool UsesCombat, string InputSignature, IReadOnlyDictionary<string, double> StartBank,
    IReadOnlyList<PlanQuantityDto>? Free = null, IReadOnlyList<PlanQuantityDto>? Currencies = null,
    IReadOnlyList<PlanPassiveDto>? Passive = null, IReadOnlyList<PlanUpkeepDto>? RanchUpkeep = null,
    IReadOnlyList<PlanSkillChangeDto>? Techniques = null, IReadOnlyList<PlanDemandDto>? Demand = null,
    IReadOnlyList<PlanSharedStepDto>? SharedSteps = null, PlanBaselineDto? Baseline = null, double? UnmergedHours = null);

/// <summary>
/// What the save held when the plan was computed: XP per skill (entity id) and the bank count of every item a step
/// makes, spends or is about. Live progress (POST /api/plan/progress) is measured against it.
/// </summary>
public sealed record PlanBaselineDto(IReadOnlyDictionary<string, double> Xp, IReadOnlyDictionary<string, double> Bank, long Wallet = 0);

/// <summary>XP one plan step gains in a skill (entity id), from the XP it starts at in the plan.</summary>
public sealed record PlanTrackXpDto(string Skill, double StartXp, double XpGained);

/// <summary>
/// One plan step for live progress: its path in the step tree ("0/2/1"), goal id, the item it is about, its own hours,
/// and what it makes and spends itself (item id → quantity) and the XP it gains.
/// </summary>
public sealed record PlanTrackNodeDto(string Path, string GoalId, string? Item, double Hours, IReadOnlyDictionary<string, double> Produced,
    IReadOnlyDictionary<string, double> Consumed, IReadOnlyList<PlanTrackXpDto> Xp);

/// <summary>POST /api/plan/progress: a computed plan's steps and the baseline it was computed from.</summary>
public sealed record PlanTrackRequestDto(IReadOnlyList<PlanTrackNodeDto> Nodes, PlanBaselineDto Baseline);

/// <summary>
/// Live progress against the current save: share done (0–1) per step path that can be measured and per goal id, and
/// the save's XP per skill.
/// </summary>
public sealed record PlanTrackDto(IReadOnlyDictionary<string, double> Nodes, IReadOnlyDictionary<string, double> Goals, IReadOnlyDictionary<string, double> Xp, long Wallet = 0);

/// <summary>One goal's share of an item (see <see cref="PlanDemandShare"/>).</summary>
public sealed record PlanDemandShareDto(double Need, double Bank, double Make, double Buy);

/// <summary>
/// An item across the plan's goals: goal key (the UI's goal tab: Group, else the goal's Id) → its need, bank, make and
/// buy. In order of first appearance.
/// </summary>
public sealed record PlanDemandDto(ObjectRefDto Item, IReadOnlyDictionary<string, PlanDemandShareDto> PerGoal);

/// <summary>One goal's part of a shared step: hours, actions, kills, and how many of its main item it makes.</summary>
public sealed record PlanSharedShareDto(double Hours, double Actions, double Kills, double Quantity);

/// <summary>
/// A step two or more goals have (same calculator rows, enemy and loadout, or training spot), merged: what it does and
/// each goal's part (goal key as in <see cref="PlanDemandDto"/>). Hours: all goals' together.
/// </summary>
public sealed record PlanSharedStepDto(string Key, string Title, ObjectRefDto? Item, ObjectRefDto? Row, string? SkillName, ObjectRefDto? Enemy,
    IReadOnlyDictionary<string, PlanSharedShareDto> PerGoal, double Hours);

/// <summary>What the save's pastures use over the plan's hours, by kind (Food, Treats, Maintenance, Replacements): not in the plan's steps.</summary>
public sealed record PlanUpkeepDto(string Kind, IReadOnlyList<PlanQuantityDto> Items);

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
    private readonly Lazy<PlanLevelInputs> _levelInputs = new(() => new PlanLevelInputs(lk, calc));
    internal PlanLevelInputs LevelInputs => _levelInputs.Value;
    private MoneyView? _money;
    internal MoneyView Money => LazyInitializer.EnsureInitialized(ref _money,
        () => new MoneyView(lk) { Calc = calc, Combat = combat, Planner = this });

    /// <summary>Goal key of merged mode's shared-item goals (<see cref="PlanMerge"/>): they belong to no goal tab.</summary>
    public const string SharedTab = "shared";

    /// <summary>Maximum enemies per task to search with owned loadouts after ranking with current gear.</summary>
    internal const int TaskFightsSearched = 3;

    /// <summary>What a plan run starts from: the planner's rates, the save's XP, owned stock (bank, toolbelt consumables, worn ammo),
    /// technique XP and the plan's item lists.</summary>
    internal sealed record PlanContext(IPlanRates Rates, IReadOnlyDictionary<string, double> Xp, Dictionary<string, double> Bank,
        IReadOnlyDictionary<string, double> Techniques, PlanLists Lists);

    /// <summary>The rates and starting state a plan request runs on (what <see cref="Start"/> hands the planner).</summary>
    internal PlanContext Context(PlanRequestDto req, bool fundFood = false)
    {
        if (save?.Current is null || calc.State is not { } state)
            throw new InvalidOperationException("The Planner needs a save: none is loaded.");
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
        var bestFor = req.EnemiesToSearch();
        var loadout = (req.Loadout ?? PlanLoadoutDto.Default).Normalized();
        var rates = new Rates(lk, calc, items, sim, combat, DroppedBy(), state, _combatCache, CombatSignature(state) + "|" + loadout.Key, bestFor, new(StringComparer.Ordinal),
            req.AlwaysBestLoadout, belts, Setup(req.Farming), bank, loadout, fundFood: fundFood, itemsInPlan: req.ItemLists())
        {
            KillPrayerBudget = save.Current.ReadWallet().GetValueOrDefault(Melvor.Calc.PrayerRules.Points)
        };
        return new PlanContext(rates, state.Xp, bank, save.Current.ReadAgilityTechniques(), req.ItemLists());
    }

    // Only the first or last usable trap of an automatic type can
    // change the selection. A player-selected trap is independent of stock.
    private readonly Lazy<(string Option, string Id)[]> _traps = new(() => lk.Data.OfType("HuntingTrapType")
        .SelectMany(t => Melvor.Calc.Hunting.TrapsOfType(lk.Data, t.Id).Select(i => ("trap:" + t.Id, i.Id))).ToArray());

    internal string TrapStock(Melvor.Calc.World.WorldSnapshot world, IReadOnlyDictionary<string, string>? chosen) =>
        string.Create(_traps.Value.Length, (Traps: _traps.Value, World: world, Chosen: chosen), static (span, state) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                var (option, id) = state.Traps[i];
                span[i] = state.Chosen?.ContainsKey(option) != true && state.World.Stock(id) >= 1 ? '1' : '0';
            }
        });

    // ActiveHuntingAnimal keeps the chosen trap until it runs out. With auto-swap on, the
    // last compatible item in registry order with at least one left replaces it.
    internal IReadOnlyDictionary<string, string> ObservedHunting(HuntingActivity hunt, Melvor.Calc.World.WorldSnapshot world)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (lk.Data.Get("HuntingAnimal", hunt.Animal) is not { } animal) return options;
        // Live quantities are whole. A journal change can interrupt
        // continuous replay partway through spending the last unit.
        // Keep its bonus until the same zero boundary as InputRunsOut.
        bool Have(string id) => world.Bank.GetValueOrDefault(id) is
            { Value: >= 1 } or { Value: > 1e-9, Rate: < 0 };
        if (hunt.UseBait && Melvor.Calc.ActionCtx.Str(animal.Json, "PreferredBait") is { } bait && Have(bait))
            options["bait"] = "on";
        if (hunt.Trapless) options["trapless"] = "on";
        else if (hunt.Trap is { } trap && Melvor.Calc.ActionCtx.Str(animal.Json, "TrapType") is { } type)
        {
            if (hunt.AutoSwap && !Have(trap))
                trap = Melvor.Calc.Hunting.TrapsOfType(lk.Data, type).LastOrDefault(t => Have(t.Id))?.Id ?? trap;
            options["trap:" + type] = trap;
        }
        return options;
    }

    /// <summary>
    /// The planner's rates for a what-if snapshot (EVENT_WORLD_MODEL Phase 6): rows read the snapshot's shop purchases,
    /// gear, toolbelts and modifiers instead of the save's. Its bank and levels are the plan's to move.
    /// </summary>
    internal IPlanRates RatesFor(Melvor.Calc.World.WorldSnapshot world, PlanRequestDto req, string? observedBonus = null,
        bool combatResupply = false, bool fundFood = false, PlanLists? itemsInPlan = null,
        IReadOnlyDictionary<string, string>? sources = null, WorldPlanRates.FightStock? fightStock = null, IReadOnlySet<string>? animals = null)
    {
        if (save?.Current is null || calc.State is not { } live)
            throw new InvalidOperationException("The Planner needs a save: none is loaded.");
        var state = Melvor.Calc.World.WorldPlayer.State(world, lk.Data);
        var belts = world.Toolbelts.ToDictionary(kv => kv.Key,
            kv => kv.Value.ToDictionary(t => t.Key, t => (t.Value.Item, t.Value.Quantity), StringComparer.Ordinal), StringComparer.Ordinal);
        var bank = (fightStock?.Supplies ?? world).Bank.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal);
        var bestFor = req.EnemiesToSearch();
        var loadout = (req.Loadout ?? PlanLoadoutDto.Default).Normalized();
        return new Rates(lk, calc, items, sim, combat, DroppedBy(), state, _combatCache, CombatSignature(live) + "|" + loadout.Key, bestFor, _loadoutCache,
            req.AlwaysBestLoadout, belts, Setup(req.Farming), bank, loadout, world, observedBonus, combatResupply, fundFood, itemsInPlan, sources)
        {
            Traps = _traps, Animals = animals,
            // Search the selected prayers. Actual replay uses paid prayers.
            Gear = fightStock is null && world.ActivePrayers is null ? world
                : world with { Bank = fightStock?.Owned.Bank ?? world.Bank, ActivePrayers = null },
        };
    }

    /// <summary>Runs the original Planner. Planner v2 starts its own job in WorldView.Start.</summary>
    public JobStatusDto<PlanResultDto> Start(PlanRequestDto req, PlannerDiagnostics? diagnostics = null)
    {
        var run = save?.Current is { } current ? diagnostics?.Begin(current, req) : null;
        try { return StartCalculation(req, run is null ? null : run.Observe); }
        catch (Exception ex)
        {
            run?.Fail(ex.Message);
            throw;
        }
    }

    private JobStatusDto<PlanResultDto> StartCalculation(PlanRequestDto req,
        Action<JobStatusDto<PlanResultDto>, string?>? observe)
    {
        var ctx = Context(req);
        var state = calc.State!;
        var goals = req.Goals.Select(ToGoal).ToList();
        var (rates, bank, lists, techniques) = (ctx.Rates, ctx.Bank, ctx.Lists, ctx.Techniques);
        var wallet = save?.Current?.ReadWallet().GetValueOrDefault(UnitCosts.Gold) ?? 0;
        var stock = save?.Bank ?? [];
        var mods = calc.Live?.Modifiers(lk.Data, state);
        var sell = (req.SellByDefault ?? []).ToHashSet(StringComparer.Ordinal);
        PlanSales Sales() => new(wallet, stock, id => MoneyView.SellGp(lk.Data, id, mods), sell);
        var job = _job.Start(new JobStatusDto<PlanResultDto>("", "starting", 0, goals.Count, 0, 0, false, null, null), (job, cancel, report) =>
        {
            Action<PlanProgress> progress = p =>
                report(new JobStatusDto<PlanResultDto>(job.Id, p.Phase, p.Phase == "planning" ? p.GoalsDone : p.Done,
                    p.Phase == "planning" ? p.Goals : p.Total, p.Fraction, 0, false, null, null));
            var result = new Planner(rates, state.Xp, bank, cancel, lists, req.Overnight, req.FightSupplies, techniques).Run(goals, progress, Sales());
            var tabs = req.Goals.ToDictionary(g => g.Id, g => g.Group ?? g.Id, StringComparer.Ordinal);
            string Key(string id) => id.StartsWith(PlanMerge.Prefix, StringComparison.Ordinal) ? SharedTab : tabs.GetValueOrDefault(id, id);
            // Merged mode: plan again with the items two or more goals make run first, sized for all of them.
            double? plain = null;
            var planned = goals;
            if (req.MergeShared && PlanMerge.SharedFirst(goals, result, Key, bank) is { Count: > 0 } first)
            {
                plain = result.TotalHours;
                planned = [.. first, .. goals];
                result = new Planner(rates, state.Xp, bank, cancel, lists, req.Overnight, req.FightSupplies, techniques).Run(planned, progress, Sales());
            }
            var dto = Dto(result, (Rates)rates, planned, state, Key, wallet, stock) with { UnmergedHours = plain };
            return new JobStatusDto<PlanResultDto>(job.Id, "done", goals.Count, goals.Count, 1, 0, true, null, dto);
        }, observe: observe);
        return Status(job.Id)!;
    }

    /// <summary>The pickaxes whose damaged form only drops from geodes (Smithing repairs it): both forms are blacklisted by default.</summary>
    private static readonly string[] DefaultBlacklist =
    [
        "StonersPickaxe", "StonersPickaxeDamaged", "EssenceImbuedPickaxe", "EssenceImbuedPickaxeDamaged",
        "InfernalPickaxe", "InfernalPickaxeDamaged", "GemstonePickaxe", "GemstonePickaxeDamaged",
    ];

    /// <summary>
    /// Default lists: an empty whitelist (Farming produce comes from the plots now, as a passive lane) and the geode
    /// pickaxes (blacklist).
    /// </summary>
    public PlanListsDto DefaultLists()
    {
        var banned = DefaultBlacklist.Select(i => GameData.Qualify("MelvorBase", i)).Where(i => lk.Data.Get("Item", i) is not null);
        return new([], banned.Select(ItemRef).ToList());
    }

    /// <summary>Ammo (arrows, bolts, knives…): equipment with an ammo type, spent as it is used.</summary>
    internal bool Ammo(string itemId) =>
        lk.Data.Get("Item", itemId) is { } it && it.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Equipment", out var eq) && eq.ValueKind == System.Text.Json.JsonValueKind.Object
        && Melvor.Calc.ActionCtx.Str(eq, "AmmoType") is not null;

    /// <summary>A toolbelt item spent as it is used (a potion): stackable with ConsumesOn triggers.</summary>
    private bool Consumable(string itemId) => Consumable(lk, itemId);

    internal static bool Consumable(Lookups lk, string itemId) => Melvor.Calc.World.WorldSims.ToolbeltConsumable(lk.Data, itemId);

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

    /// <summary>Potential drops for the picker. Access and yield are checked when the job runs.</summary>
    internal IEnumerable<string> CombatDropItems => DroppedBy().Keys;
    internal bool CanDrop(string item) => DroppedBy().ContainsKey(item);

    internal IEnumerable<(string Id, bool Open)> DropEnemies(string item) =>
        DroppedBy().TryGetValue(item, out var ids)
            ? ids.Where(id => !lk.Locations.IsDungeonOnly(id)).Select(id => (id, sim.Unlocks?.Enemy(id) != Access.Locked))
            : [];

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
        string.Join(",", skills.Order(StringComparer.Ordinal).Select(s => $"{s}={state.VirtualLevel(s)}")) + (combat ? "|" + CombatSignature(state) : "");

    public bool Cancel(string id) => _job.Cancel(id);

    private static PlanGoal ToGoal(PlanGoalDto g) => ToGoalKind(g) with
    {
        Sources = g.Sources,
        SellOverrides = g.SellOverrides,
        Options = g.Options?.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, string>)kv.Value, StringComparer.Ordinal),
        Overnight = g.Overnight,
        FightSupplies = g.FightSupplies,
    };

    private static PlanGoal ToGoalKind(PlanGoalDto g) => g.Kind switch
    {
        "level" => new SkillLevelGoal(g.Id, g.Skill ?? "", g.Target ?? 1, g.Method switch
        {
            "selfsufficient" => LevelMethod.SelfSufficient,
            "chosen" => LevelMethod.Chosen,
            _ => LevelMethod.Fastest,
        }, g.Rows ?? []) { UseBank = g.UseBank ?? true },
        "action" => new ActionGoal(g.Id, g.Skill ?? "", g.RowId is { } one ? [one] : g.Rows ?? [], g.Count ?? 0) { UseBank = g.UseBank ?? true, GoldTarget = g.GoldTarget },
        "item" => new ItemGoal(g.Id, g.Item ?? "", g.Quantity ?? 0, g.UseBank ?? true),
        "technique" => new TechniqueGoal(g.Id, GameData.Qualify("MelvorBase", g.Technique ?? ""), g.Target ?? 1) { UseBank = g.UseBank ?? true },
        "kill" => new KillGoal(g.Id, (g.Enemies ?? []).Select(e => GameData.Qualify("MelvorBase", e)).ToList(), g.Count ?? 0,
            g.Style, g.Stance, g.Measure == "damage", g.Label) { MinHit = g.Measure == "hits" ? g.MinHit : null, Evades = g.Measure == "evades" },
        "combat" => new CombatLevelGoal(g.Id, (g.Skills ?? []).Select(s => GameData.Qualify("MelvorBase", s)).ToList(), g.Target ?? 1,
            g.XpPerHour?.ToDictionary(kv => GameData.Qualify("MelvorBase", kv.Key), kv => kv.Value, StringComparer.Ordinal), g.Label),
        _ => new NoteGoal(g.Id, g.Text ?? g.Label ?? ""),
    };

    // ---- result → DTO ---------------------------------------------------------------------------------------------

    internal ObjectRefDto SkillRef(string keyOrEntity)
    {
        string entity = keyOrEntity.Contains(':') ? keyOrEntity
            : CalcView.SkillKeys.FirstOrDefault(s => s.Key == keyOrEntity).Entity ?? keyOrEntity;
        return new ObjectRefDto(entity, "Skill", Skills.Name(entity), Skills.Icon(entity));
    }

    private ObjectRefDto EnemyRef(string id) => lk.Ref("Enemy", id) with { Icon = lk.Data.Get("Enemy", id)?.Icon };

    internal ObjectRefDto ItemRef(string id) => lk.Ref(lk.Data.Get("Item", id) is null ? "Currency" : "Item", id);

    internal IReadOnlyList<PlanQuantityDto> Quantities(IReadOnlyDictionary<string, double> q) =>
        q.Where(kv => Math.Abs(kv.Value) > 1e-9).OrderByDescending(kv => Math.Abs(kv.Value))
            .Select(kv => new PlanQuantityDto(ItemRef(kv.Key), kv.Value)).ToList();

    private PlanSkillChangeDto Skill(PlanSkillChange s) => new(SkillRef(s.Skill), s.FromLevel, s.ToLevel, s.XpGained, s.StartXp);

    private PlanResultDto Dto(PlanResult r, Rates rates, IReadOnlyList<PlanGoal> goals, PlayerState state, Func<string, string> goalKey, long wallet, IReadOnlyDictionary<string, long> stock)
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
        var touched = new HashSet<string>(bankItems, StringComparer.Ordinal);
        void Touch(PlanStep s)
        {
            touched.UnionWith(s.Produced.Keys);
            touched.UnionWith(s.Sales.Select(x => x.Item));
            touched.UnionWith(s.Consumed.Keys);
            touched.UnionWith(s.FromBank.Keys);
            foreach (var c in s.Children) Touch(c);
        }
        foreach (var s in r.Steps) Touch(s);
        foreach (var g in goals)
            if (g switch { SkillLevelGoal l => l.Skill, ActionGoal a => a.Skill, TechniqueGoal => "agility", _ => null } is { } key && rates.SkillEntity(key) is { } e) skills.Add(e);
        bool combat = goals.Any(g => g is CombatLevelGoal { XpPerHour: null });
        // Skills the plan itself levels are its progress (the live bars show it), not a reason to recompute.
        skills.ExceptWith(r.Skills.Select(k => k.Skill));
        var list = skills.Order(StringComparer.Ordinal).ToList();
        return new(
            r.Steps.Select(s => Step(s, rates, goals.FirstOrDefault(g => g.Id == s.GoalId)?.Options)).ToList(), r.TotalHours, r.Skills.Select(Skill).ToList(),
            r.Shopping.Select(l => new PlanShoppingDto(ItemRef(l.ItemId), l.Quantity, l.UnitHours, l.UnitHours * l.Quantity)).ToList(),
            Quantities(r.BankChange), r.Notes, list, combat, Signature(state, list, combat),
            bankItems.ToDictionary(i => i, i => (double)stock.GetValueOrDefault(i), StringComparer.Ordinal),
            Quantities(r.Free ?? new Dictionary<string, double>()), Quantities(r.Currencies ?? new Dictionary<string, double>()),
            (r.Passive ?? []).Select(p => new PlanPassiveDto(p.Lane, p.Name, p.Kind, p.Hours, p.Waited, Quantities(p.Gave), Quantities(p.Took),
                p.Xp.Select(kv => new PlanSkillXpDto(SkillRef(kv.Key), kv.Value)).ToList())).ToList(),
            r.TotalHours > 0
                ? rates.RanchUpkeepPerHour(state.Xp).OrderBy(kv => Array.IndexOf(UpkeepOrder, kv.Key))
                    .Select(kv => new PlanUpkeepDto(kv.Key, Quantities(kv.Value.ToDictionary(x => x.Key, x => x.Value * r.TotalHours)))).ToList()
                : [],
            (r.Techniques ?? []).Select(t => new PlanSkillChangeDto(lk.Ref("AgilityTechnique", t.Skill), t.FromLevel, t.ToLevel, t.XpGained, t.StartXp)).ToList(),
            PlanDemand.Demand(r.Steps, goalKey).Select(l => new PlanDemandDto(ItemRef(l.ItemId),
                l.PerGoal.ToDictionary(kv => kv.Key, kv => new PlanDemandShareDto(kv.Value.Need, kv.Value.Bank, kv.Value.Make, kv.Value.Buy)))).ToList(),
            PlanDemand.Shared(r.Steps, goalKey).Select(x => new PlanSharedStepDto(x.Key, x.Title, x.ItemId is null ? null : ItemRef(x.ItemId),
                x.Skill is not null && x.RowId is not null ? rates.RowRef(x.Skill, x.RowId, x.Title) : null,
                x.Skill is null ? null : SkillRef(x.Skill).Name, x.Enemy is null ? x.CombatSpot is null ? null : _combatCache.GetValueOrDefault(x.CombatSpot)?.Enemy : EnemyRef(x.Enemy),
                x.PerGoal.ToDictionary(kv => kv.Key, kv => new PlanSharedShareDto(kv.Value.Hours, kv.Value.Actions, kv.Value.Kills, kv.Value.Quantity)), x.Hours)).ToList(),
            new PlanBaselineDto(new Dictionary<string, double>(state.Xp, StringComparer.Ordinal),
                touched.ToDictionary(i => i, i => (double)stock.GetValueOrDefault(i), StringComparer.Ordinal), wallet));
    }

    private static readonly string[] UpkeepOrder = ["Food", "Treats", "Maintenance", "Replacements"];

    /// <summary>
    /// The passive lanes' setup: plots per Farming category the plan may use (those unlocked in the save, at most the
    /// number asked for), compost (none unless asked), and the save's pastures that hold animals.
    /// </summary>
    private PassiveSetup Setup(PlanFarmingDto? farming)
    {
        var unlocked = UnlockedPlots();
        var plots = unlocked.ToDictionary(kv => kv.Key,
            kv => farming?.Plots?.TryGetValue(kv.Key, out var want) == true ? Math.Clamp(want, 0, kv.Value) : kv.Value, StringComparer.Ordinal);
        string? compost = farming?.Compost is { Length: > 0 } c && lk.Data.Get("Item", c) is not null ? c : null;
        var lands = RanchPastures.Lands(save?.Current);
        return new PassiveSetup(plots, compost, lands);
    }

    /// <summary>Farming category id → plots the save has unlocked in it.</summary>
    private Dictionary<string, int> UnlockedPlots()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in save?.Current?.ReadFarmingPlots() ?? [])
            if (p.State != Melvor.Core.Saves.FarmingPlotSave.Locked && lk.Data.Get("FarmingPlot", p.Plot) is { } plot
                && Melvor.Calc.ActionCtx.Str(plot.Json, "Category") is { } cat)
                counts[cat] = counts.GetValueOrDefault(cat) + 1;
        return counts;
    }

    /// <summary>The Planner's farming and ranching setup: categories with their unlocked plots, composts you own, pastures.</summary>
    public PlanPassiveSetupDto PassiveSetupInfo()
    {
        var unlocked = UnlockedPlots();
        var cats = lk.Data.OfType("FarmingCategory").Select(c => new PlanFarmCategoryDto(c.Id, c.DisplayName ?? c.Id, c.Icon, unlocked.GetValueOrDefault(c.Id),
            lk.Data.OfType("FarmingPlot").Count(p => Melvor.Calc.ActionCtx.Str(p.Json, "Category") == c.Id))).Where(c => c.Total > 0).ToList();
        var composts = Melvor.Calc.Farming.Composts(lk.Data).Select(i => new PlanQuantityDto(ItemRef(i.Id), save?.Bank.GetValueOrDefault(i.Id) ?? 0)).ToList();
        var pastures = (save?.Current?.ReadRanching() ?? []).Where(l => l.Purchased).Select(l =>
        {
            var encl = l.Enclosure is { } e ? lk.Data.Get("RanchingEnclosure", e) : null;
            return new PlanPastureDto(l.Land, lk.NameOf("RanchingLand", l.Land), encl?.DisplayName, encl is null ? 0 : (int)Melvor.Calc.ActionCtx.Num(encl.Json, "AnimalLimit"),
                l.Animals.GroupBy(a => a.Animal, StringComparer.Ordinal).Select(g => new PlanQuantityDto(lk.Ref("RanchingAnimal", g.Key)
                    with { Icon = lk.Data.Get("RanchingAnimal", g.Key)?.Icon }, g.Count())).ToList());
        }).ToList();
        return new PlanPassiveSetupDto(cats, composts, pastures);
    }

    public PlanProgressDto Progress() => new(calc.State?.Xp ?? new Dictionary<string, double>());

    /// <summary>
    /// Live progress of a computed plan (<see cref="PlanTracking"/>) against the current save's XP and bank, measured
    /// from the plan's baseline; no planning.
    /// </summary>
    /// <remarks>Deprecated. The interactive Planner follows the world run through WorldView.TrackWithRoute.</remarks>
    public PlanTrackDto Track(PlanTrackRequestDto req)
    {
        var xp = calc.State?.Xp ?? new Dictionary<string, double>();
        var bank = (save?.Bank ?? []).ToDictionary(kv => kv.Key, kv => (double)kv.Value, StringComparer.Ordinal);
        var nodes = req.Nodes.Select(n => new ProgressNode(n.Path, n.GoalId, n.Item, n.Hours, n.Produced, n.Consumed,
            n.Xp.Select(x => new ProgressXp(x.Skill, x.StartXp, x.XpGained)).ToList())).ToList();
        var r = PlanTracking.Compute(nodes, new ProgressBaseline(req.Baseline.Xp, req.Baseline.Bank), xp, bank);
        return new PlanTrackDto(r.Nodes, r.Goals, xp, save?.Current?.ReadWallet().GetValueOrDefault(UnitCosts.Gold) ?? 0);
    }

    private readonly WorldTraining.Library _training = new();

    internal WorldTraining Training(PlanLoadoutDto? settings, PlanLists? lists = null, Melvor.Calc.TrainingSelection? selection = null) =>
        new(sim, lk.Data, settings, _training) { Lists = lists ?? PlanLists.None, Selection = selection };

    internal OptimizeCandidateDto? FightLoadout(string? key, Melvor.Calc.OptimizerCandidate? training = null) =>
        training is not null ? sim.CandidateDto(training) : key is null ? null : _loadoutCache.GetValueOrDefault(key)?.Loadout;

    private PlanStepDto Step(PlanStep s, Rates rates, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? options) => new(
        s.GoalId, s.Title, s.Hours, s.TotalHours, s.Reached, s.ItemId is null ? null : ItemRef(s.ItemId), s.Skill, s.RowId,
        s.CombatSpot is null ? null : _combatCache.GetValueOrDefault(s.CombatSpot),
        s.Enemy is null ? null : EnemyRef(s.Enemy), s.Kills,
        rates.Loadout(s.FightLoadout),
        s.DroppedBy.Select(EnemyRef).ToList(), s.Source,
        s.Sources.Select(o => new PlanSourceDto(o.Key, o.Name, o.Skill is null ? null : SkillRef(o.Skill),
            o.Key.StartsWith("enemy:", StringComparison.Ordinal) ? lk.Data.Get("Enemy", o.Key[6..])?.Icon
                : o.Key.StartsWith("row:", StringComparison.Ordinal) ? o.Skill is null ? null : rates.RowRef(o.Skill, o.Key[(o.Key.IndexOf('/') + 1)..], o.Name).Icon
                : o.Key.StartsWith(Planner.PassivePrefix, StringComparison.Ordinal) ? PassiveIcon(o.Key[Planner.PassivePrefix.Length..])
                : ItemRecipes.Icon(lk, o.Key),
            o.PerHour, o.Available, o.HoursPerUnit, o.Note, SourceKind(o.Key), o.Takes is { Count: > 0 } t ? Quantities(t) : null)).ToList(),
        s.Segments.Select(x => new PlanSegmentDto(x.Skill, rates.RowRef(x.Skill, x.RowId, x.Name), x.FromLevel, x.ToLevel, x.XpPerHour, x.Hours, x.Actions,
            x.BankInputs, x.Variant == PlanRow.NoPotion, x.Gives is { Count: > 0 } g ? Quantities(g) : null, x.Costs is { Count: > 0 } c ? Quantities(c) : null,
            x.Reason)).ToList(),
        s.Skills.Select(Skill).ToList(), Quantities(s.Consumed), Quantities(s.Produced), Quantities(s.Missing), Quantities(s.FromBank),
        s.Notes, s.Children.Select(c => Step(c, rates, options)).ToList(), HuntingOptions(s, rates, options?.GetValueOrDefault("hunting")),
        Quantities(s.Free), Quantities(s.Currencies), s.Wait, s.Lane, s.Quantity, s.Advances.Count > 0 ? s.Advances : null,
        s.Sales.Count > 0 ? s.Sales : null, s.Gold);

    /// <summary>Source kind: the key's prefix (row, enemy, shop, open, upgrade); passive producers: farm or ranch.</summary>
    private static string SourceKind(string key)
    {
        if (key.StartsWith(Planner.PassivePrefix, StringComparison.Ordinal))
            return key[Planner.PassivePrefix.Length..].StartsWith(PlanPassive.Farm, StringComparison.Ordinal) ? PlanPassive.Farm : PlanPassive.Ranch;
        return key[..Math.Max(0, key.IndexOf(':'))];
    }

    /// <summary>A passive key's icon: "farm:recipe" → the recipe; "ranch:land/animal/item" and "hint:animal" → the animal.</summary>
    private string? PassiveIcon(string key)
    {
        int colon = key.IndexOf(':');
        if (colon < 0) return null;
        string kind = key[..colon], rest = key[(colon + 1)..];
        return kind switch
        {
            "farm" => lk.Data.Get("FarmingRecipe", rest.Split('#')[0])?.Icon,
            "ranch" => lk.Data.Get("RanchingAnimal", rest.Split('/').ElementAtOrDefault(1) ?? "")?.Icon,
            "hint" => lk.Data.Get("RanchingAnimal", rest)?.Icon,
            _ => null,
        };
    }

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
                    Enemies: fight.Enemies, Style: fight.Style, Stance: fight.Stance, Measure: fight.Measure,
                    MinHit: fight.MinHit));
                if (fight.Unplanned.Count > 0)
                    goals.Add(new PlanGoalDto(Id(), "note", Text: $"{r.Label}: also {string.Join(", ", fight.Unplanned)} (not planned)", Group: group, GroupLabel: groupLabel));
                fight = null;
                continue;
            }
            double? remaining = r.Max is { } max ? Math.Max(0, max - (r.Progress ?? 0)) : r.Quantity;
            string progress = r.Max is { } m ? $" ({r.Progress ?? 0:N0} / {m:N0})" : "";
            // Agility: a technique to a level; a course completed N times (any of its paths); N techniques at a level.
            if (r.Ref is { Type: "AgilityTechnique" } tech && r.Quantity is { } techLevel)
            {
                goals.Add(new PlanGoalDto(Id(), "technique", Target: (int)techLevel, Label: r.Label, Group: group, GroupLabel: groupLabel, Technique: tech.Id));
                continue;
            }
            if (r.Ref is { Type: "AgilityCourse" } course && remaining is > 0 && CourseRows(course.Id) is { Count: > 0 } paths)
            {
                goals.Add(new PlanGoalDto(Id(), "action", Skill: "agility", Rows: paths, Count: Math.Ceiling(remaining.Value),
                    Label: r.Label, Group: group, GroupLabel: groupLabel));
                continue;
            }
            if (r.Ref is null && TechniquesCondition(r.Label) is { } nt)
            {
                var levels = (save?.Current?.ReadAgilityTechniques() ?? []);
                var techs = lk.Data.OfType("AgilityTechnique").Select(t => (Id: GameData.Qualify("MelvorBase", t.Id),
                    Xp: levels.GetValueOrDefault(GameData.Qualify("MelvorBase", t.Id)), Cap: (int)Math.Max(1, Melvor.Calc.ActionCtx.Num(t.Json, "LevelCap")))).ToList();
                double want = Melvor.Core.Saves.MoreProgressReader.TechniqueXpFor(nt.Level);
                int have = techs.Count(t => Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(t.Xp, t.Cap) >= nt.Level);
                // The ones closest to the level make up the rest.
                foreach (var t in techs.Where(t => Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(t.Xp, t.Cap) < nt.Level && t.Cap >= nt.Level)
                    .OrderBy(t => want - t.Xp).Take(Math.Max(0, nt.Count - have)))
                    goals.Add(new PlanGoalDto(Id(), "technique", Target: nt.Level, Label: r.Label, Group: group, GroupLabel: groupLabel, Technique: t.Id));
                continue;
            }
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

    /// <summary>An Agility course's calculator rows (one per path: "course/path").</summary>
    private List<string> CourseRows(string courseId) =>
        lk.Data.Get("AgilityCourse", courseId) is { } c && c.Json.TryGetProperty("Paths", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Array
            ? p.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(x => $"{GameData.Qualify("MelvorBase", c.Id)}/{GameData.Qualify("MelvorBase", x.GetString()!)}").ToList()
            : [];

    /// <summary>"5 techniques at level 25": how many techniques and the level, or null.</summary>
    private static (int Count, int Level)? TechniquesCondition(string label)
    {
        var m = System.Text.RegularExpressions.Regex.Match(label, @"^(\d+) techniques at level (\d+)$");
        return m.Success ? (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : null;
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
        bool alwaysBest, IReadOnlyDictionary<string, Dictionary<string, (string Item, int Quantity)>> belts, PassiveSetup setup,
        IReadOnlyDictionary<string, double> stock, PlanLoadoutDto loadout, Melvor.Calc.World.WorldSnapshot? world = null, string? observedBonus = null,
        bool combatResupply = false, bool fundFood = false, PlanLists? itemsInPlan = null,
        IReadOnlyDictionary<string, string>? sources = null) : IPlanRates
    {
        public double? KillPrayerBudget { get; init; }
        public string? KillWarning { get; private set; }
        internal OptimizeCandidateDto? Loadout(string? key) => key is null ? null : loadoutCache.GetValueOrDefault(key)?.Loadout;

        private static readonly IReadOnlyDictionary<string, string?> NoOptions = new Dictionary<string, string?>();
        private readonly Dictionary<string, IReadOnlyList<CalcOptionDto>> _calcOptions = new(StringComparer.Ordinal);

        public Lazy<(string Option, string Id)[]>? Traps { get; init; }
        public IReadOnlySet<string>? Animals { get; init; }

        private static string OptionsKey(IReadOnlyDictionary<string, string>? options) =>
            options is null ? "" : string.Join(";", options.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));

        private static IReadOnlyDictionary<string, string?> Opts(IReadOnlyDictionary<string, string>? options) =>
            options is null ? NoOptions : options.ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.Ordinal);

        /// <summary>A calculator's options with these choices selected (from a plan run's tables, else the current levels).</summary>
        public IReadOnlyList<CalcOptionDto> CalcOptions(string skillKey, IReadOnlyDictionary<string, string>? options)
        {
            string key = skillKey + "|" + OptionsKey(options);
            if (_calcOptions.TryGetValue(key, out var cached)) return cached;
            return _calcOptions[key] = calc.Table(skillKey, Opts(options), state, world)?.Options ?? [];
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
                .Select(kv => Technique(kv.Key) is { } t ? "t" + Melvor.Core.Saves.MoreProgressReader.TechniqueLevel(kv.Value, t.Cap).ToString(CultureInfo.InvariantCulture)
                    : Melvor.Core.Saves.ExperienceTable.SkillLevel(kv.Value).ToString(CultureInfo.InvariantCulture)));
            string key = skillKey + "|" + OptionsKey(options) + "|" + levels;
            if (_rows.TryGetValue(key, out var cached)) return cached;
            if (skillKey == "hunting" && Traps is not null && options?.GetValueOrDefault("compareTraps") == "on")
                return _rows[key] = HuntingRows(xp, options, Traps.Value);
            // Farming and Ranching are passive: one row, every plot (or pasture) the plan may use at once.
            if (skillKey == "farming")
                return _rows[key] = FarmTables(xp).Select(t => FarmRow(t.Table, t.Bare)).OfType<PlanRow>().ToList();
            if (skillKey == "ranching") return _rows[key] = RanchRow(xp) is { } rr ? [rr] : [];
            // Check the actual belt first. WithRequiredTools can then price a missing consumable and leave a matching permanent key in place.
            var who = state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal));
            var table = calc.Table(skillKey, Opts(options), who, world, observedBonus, skillKey == "hunting" ? Animals : null, fundFood);
            if (table is not null) _calcOptions[skillKey + "|" + OptionsKey(options)] = table.Options;
            var rows = table is null ? [] : table.Rows.Select(r =>
            {
                _rowInfo[skillKey + "|" + r.Id] = (r.Icon, calc.SourceType(skillKey) ?? "CalcRow");
                return ToRow(r);
            }).ToList();
            if (table is not null) WithRequiredTools(skillKey, options, who, table, rows);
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
                    // A chest with neither Lockpick nor its key cannot be opened. Keep unrelated locked rows for later levels.
                    string? type = calc.SourceType(skillKey);
                    withTools.RemoveWhere(id => type is not null && RequiredTools(type, id, entity).Any());
                    if (withTools.Count > 0 && calc.Table(skillKey, Opts(bare), who, world, observedBonus, withTools, fundFood) is { } plain)
                        rows.AddRange(plain.Rows.Select(r => ToRow(r) with { Name = r.Name + " (no consumables)", Variant = PlanRow.NoPotion }));
                }
            }
            // A safe target can help make the selected food itself (for example
            // picking up Sushi Base at the Cooking Stall). Recalculate without
            // the bonus and only allow this alternative if no hit can land.
            if (fundFood && rows.Any(r => r.Meal is { KeepOne: true }))
            {
                var plain = new Dictionary<string, string>(options ?? new Dictionary<string, string>(), StringComparer.Ordinal) { ["food"] = "none" };
                var held = rows.Where(r => r.Meal is { KeepOne: true }).Select(r => (r.RowId, r.Variant)).ToHashSet();
                rows.AddRange(Rows(skillKey, xp, plain).Where(r => r.Meal is null && held.Contains((r.RowId, r.Variant)))
                    .Select(r => r with { Name = r.Name + " (without food bonus)", Variant = "nofood" + r.Variant }));
            }
            if (skillKey == "hunting" && Traps is not null && options?.GetValueOrDefault("stockForLuck") == "on")
                for (int i = 0; i < rows.Count; i++) rows[i] = WithHuntingInputs(rows[i]);
            return _rows[key] = rows;
        }

        // Require a trap before the preservation roll. Charge the expected
        // consumption across all attempts per catch, including zero at full preservation.
        private static PlanRow WithHuntingInputs(PlanRow row)
        {
            var required = new Dictionary<string, double>(StringComparer.Ordinal);
            var costs = row.Costs;
            if (row.Hunt?.Trap is { } trap)
            {
                required[trap] = 1;
                if (!costs.ContainsKey(trap)) costs = new Dictionary<string, double>(costs) { [trap] = 0 };
            }
            if (row.Hunt?.Bait is { } bait) required[bait] = 1;
            return row with { Costs = costs, RecipeInputs = required };
        }

        // Each animal uses one family. One table per tier covers every
        // alternative without taking a product across unrelated families.
        private IReadOnlyList<PlanRow> HuntingRows(IReadOnlyDictionary<string, double> xp,
            IReadOnlyDictionary<string, string> options, (string Option, string Id)[] traps)
        {
            var setup = new Dictionary<string, string>(options, StringComparer.Ordinal);
            setup.Remove("compareTraps");
            setup.Remove("stockForLuck");
            var families = traps.Where(t => !setup.ContainsKey(t.Option))
                .GroupBy(t => t.Option, t => t.Id).Select(g => (g.Key, Ids: g.ToArray())).ToArray();
            var seen = new HashSet<(string, string?, string?)>();
            var result = new List<PlanRow>();
            for (int i = 0; i == 0 || families.Any(f => f.Ids.Length > i); i++)
            {
                foreach (var (key, ids) in families)
                    if (i < ids.Length) setup[key] = ids[i];
                foreach (var row in Rows("hunting", xp, setup))
                {
                    string? trap = row.Hunt?.Trap;
                    if (!seen.Add((row.RowId, row.Variant, trap))) continue;
                    result.Add(WithHuntingInputs(row) with
                    {
                        Variant = trap is null ? row.Variant : $"trap:{trap}/{row.Variant}",
                    });
                }
            }
            return result;
        }

        /// <summary>
        /// Rows that require a consumable toolbelt item not on the save's toolbelt (a Sightings Log, spent per rock mined): their
        /// rates with it put in its slot, so it is a cost the plan takes from the bank (toolbelt stock joined it) or gets first.
        /// </summary>
        private void WithRequiredTools(string skillKey, IReadOnlyDictionary<string, string>? options, PlayerState who, CalcTableDto table, List<PlanRow> rows)
        {
            if (SkillEntity(skillKey) is not { } entity || calc.SourceType(skillKey) is not { } type) return;
            var gated = new List<(string RowId, string Slot, string Item)>();
            foreach (var r in table.Rows.Where(r => !r.Unlocked))
                foreach (var (slot, item) in RequiredTools(type, r.Id, entity))
                    if (!r.Costs.Any(c => c.Item.Id == item)) gated.Add((r.Id, slot, item));
            foreach (var g in gated.GroupBy(x => (x.Slot, x.Item)))
            {
                var with = new Dictionary<string, string>(options ?? new Dictionary<string, string>(), StringComparer.Ordinal) { ["tb:" + g.Key.Slot] = g.Key.Item };
                var targets = g.Select(x => x.RowId).ToHashSet(StringComparer.Ordinal);
                if (calc.Table(skillKey, Opts(with), who, world, observedBonus, targets, fundFood) is not { } t) continue;
                foreach (var (rowId, _, _) in g)
                {
                    int at = rows.FindIndex(x => x.RowId == rowId && x.Variant is null);
                    if (at >= 0 && t.Rows.FirstOrDefault(x => x.Id == rowId) is { } r
                        && r.Costs.Any(c => c.Item.Id == g.Key.Item)) rows[at] = ToRow(r);
                }
            }
        }

        /// <summary>The consumable toolbelt items an action requires equipped (ToolbeltItemEquipped), with the skill's slot each fits.</summary>
        private IEnumerable<(string Slot, string Item)> RequiredTools(string type, string rowId, string entity)
        {
            if (lk.Data.Get(type, rowId) is not { } action) yield break;
            foreach (string key in new[] { "Requirements", "AccessRequirements" })
            {
                if (!action.Json.TryGetProperty(key, out var reqs) || reqs.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                foreach (var req in reqs.EnumerateArray())
                {
                    if (Melvor.Calc.ActionCtx.Str(req, "Type") != "MelvorBase:ToolbeltItemEquipped" || !req.TryGetProperty("Data", out var d)
                        || Melvor.Calc.ActionCtx.Str(d, "Item") is not { } item || !Consumable(lk, item)) continue;
                    if (ToolSlot(entity, item) is { } slot) yield return (slot, item);
                }
            }
        }

        /// <summary>The skill's toolbelt slot an item fits (its FitsInSlot is the slot's FitsType), or null.</summary>
        private string? ToolSlot(string entity, string itemId)
        {
            if (lk.Data.Get("Item", itemId) is not { } it || !it.Json.TryGetProperty("Capabilities", out var c)
                || !c.TryGetProperty("MelvorBase:Toolbelt", out var tb) || Melvor.Calc.ActionCtx.Str(tb, "FitsInSlot") is not { } fits) return null;
            if (lk.Data.Get(GameData.EntityConfigType, entity) is not { } cfg || !cfg.Json.TryGetProperty("ToolbeltSlots", out var ts)
                || ts.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
            foreach (var s in ts.EnumerateArray())
                if (Melvor.Calc.ActionCtx.Str(s, "Id") is { } id && lk.Data.Get("ToolbeltSlot", id) is { } slot
                    && Melvor.Calc.ActionCtx.Str(slot.Json, "FitsType") == fits) return id;
            return null;
        }

        private readonly Dictionary<string, IReadOnlyList<PlanRecipe>> _recipes = new(StringComparer.Ordinal);

        public IReadOnlyList<PlanRecipe> Recipes(string itemId, IReadOnlyDictionary<string, double> xp)
        {
            string key = itemId + "|" + string.Join(",", xp.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => Melvor.Core.Saves.ExperienceTable.SkillLevel(kv.Value).ToString(CultureInfo.InvariantCulture)));
            if (_recipes.TryGetValue(key, out var cached)) return cached;
            var player = state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal));
            return _recipes[key] = itemId == Melvor.Calc.PrayerRules.Points && world is not null
                ? ItemRecipes.Burials(lk.Data, world, player) : ItemRecipes.For(lk, itemId, player);
        }

        private static PlanRow ToRow(CalcRowDto r)
        {
            double V(string k) => r.Values.TryGetValue(k, out var v) && v is { } d && double.IsFinite(d) ? d : 0;
            double xp = V("xp");
            double actions = r.CompletionsPerHour ?? (V("crafts") > 0 ? V("crafts") : V("runs"));
            var gives = r.Items.Where(i => i.Item.Type == "Item" && i.PerHour > 0).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            // Toolbelt consumables (potions) are inputs too: equipped ones joined the plan's bank, more get made or bought.
            // Even fully preserved ingredients must be present at the start of the craft.
            var costs = r.Costs.Where(i => i.Item.Type == "Item" && (i.PerHour > 0 || r.RecipeInputs?.ContainsKey(i.Item.Id) == true)).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            // Agility: technique XP per hour (course runs).
            var progress = r.Progress?.Where(p => p.Target.Type == "AgilityTechnique" && p.PerHour > 0)
                .ToDictionary(p => GameData.Qualify("MelvorBase", p.Target.Id), p => p.PerHour, StringComparer.Ordinal);
            // Firemaking can supply Prayer Points. Other currencies are still display-only.
            var earns = r.Items.Where(i => i.Item.Type == "Currency" && i.PerHour > 0).GroupBy(i => i.Item.Id)
                .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour), StringComparer.Ordinal);
            if (earns.Count == 0 && V("gp") > 0) earns[UnitCosts.Gold] = V("gp");
            return new PlanRow(r.Id, r.Name, r.Unlocked, r.LevelRequired, xp, actions, gives, costs,
                Progress: progress is { Count: > 0 } ? progress : null, Earns: earns.Count > 0 ? earns : null)
            {
                KnowledgePerHour = V("knowledge"), Thieving = r.Thieving, Hunt = r.Hunt, SimToolbelt = r.SimToolbelt,
                JournalXpPerCatch = r.JournalXpPerCatch, Trapping = r.Trapping,
                Requirement = r.Unlocked ? null : r.Requirement, Meal = r.Meal, Guild = r.Guild, RecipeInputs = r.RecipeInputs,
            };
        }

        public (string Name, int Cap)? Technique(string techniqueId) =>
            lk.Data.Get("AgilityTechnique", techniqueId) is { } t
                ? (t.DisplayName ?? t.Id, (int)Math.Max(1, Melvor.Calc.ActionCtx.Num(t.Json, "LevelCap"))) : null;

        public ObjectRefDto RowRef(string skillKey, string rowId, string name) =>
            _rowInfo.TryGetValue(skillKey + "|" + rowId, out var i) ? new ObjectRefDto(rowId, i.Type, name, i.Icon) : new ObjectRefDto(rowId, "CalcRow", name, null);

        public IReadOnlyList<PlanProducer> Producers(string itemId) =>
            calc.Producers(itemId)
                .Where(e => calc.SourceType(e.Skill) is not { } type || lk.Locations.UnavailableReason(type, e.RowId) is null)
                .Select(e => new PlanProducer(e.Skill, e.RowId)).ToList();

        private Melvor.Calc.World.UnitCostSolver? _supplySolver;

        public double? UnitHours(string itemId)
        {
            if (KillPrayerBudget.HasValue && _taskSearch is not null)
                return (_supplySolver ??= items.SupplySolver()).Hours(itemId);
            return (_unitHours ??= items.UnitHoursFromScratch()).GetValueOrDefault(itemId);
        }

        /// <summary>With "always best loadout", how many of an item's droppers get a loadout search.</summary>
        private const int AlwaysBestMax = 4;

        private CombatDto? _fights;
        private bool _fightsFailed;

        // ---- passive lanes: Farming plots and the save's pastures ----------------------------------------------------

        private readonly Dictionary<string, IReadOnlyList<CalcRowDto>> _passiveTables = new(StringComparer.Ordinal);

        private static string Levels(IReadOnlyDictionary<string, double> xp) => string.Join(",", xp.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => Melvor.Core.Saves.ExperienceTable.SkillLevel(kv.Value).ToString(CultureInfo.InvariantCulture)));

        /// <summary>A calculator's rows at the plan's levels with these options (per plot / per animal), cached.</summary>
        private IReadOnlyList<CalcRowDto> PassiveTable(string skillKey, IReadOnlyDictionary<string, string> options, IReadOnlyDictionary<string, double> xp)
        {
            string key = skillKey + "|" + OptionsKey(options) + "|" + Levels(xp);
            if (_passiveTables.TryGetValue(key, out var t)) return t;
            var who = state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal));
            return _passiveTables[key] = calc.Table(skillKey, Opts(options), who, world)?.Rows ?? [];
        }

        /// <summary>Farming rows per plot; <paramref name="bare"/>: with the Farming toolbelt emptied (its consumables, e.g. Poison Pods, not used).</summary>
        private IReadOnlyList<CalcRowDto> FarmTable(IReadOnlyDictionary<string, double> xp, bool bare = false)
        {
            var options = setup.Compost is { } c ? new Dictionary<string, string> { ["compost"] = c } : new Dictionary<string, string>();
            if (bare) foreach (var slot in FarmBelt) options["tb:" + slot] = "none";
            return PassiveTable("farming", options, xp);
        }

        /// <summary>Farming toolbelt slots holding something: a variant without them is judged too.</summary>
        private IReadOnlyList<string> FarmBelt => belts.GetValueOrDefault("MelvorBase:Farming")?.Keys.ToList() ?? [];

        /// <summary>The Farming tables to judge: as set up, and without the toolbelt when it holds anything.</summary>
        private IEnumerable<(IReadOnlyList<CalcRowDto> Table, bool Bare)> FarmTables(IReadOnlyDictionary<string, double> xp)
        {
            yield return (FarmTable(xp), false);
            if (FarmBelt.Count > 0) yield return (FarmTable(xp, true), true);
        }

        private string? FarmCategory(string recipeId) => lk.Data.Get("FarmingRecipe", recipeId) is { } r ? Melvor.Calc.ActionCtx.Str(r.Json, "Category") : null;

        /// <summary>
        /// A Farming level goal's row: on every category with plots the plan may use, the unlocked recipe with the most XP
        /// per hour, on all of them at once (seeds and compost as inputs). Keeps those categories' lanes busy.
        /// </summary>
        private PlanRow? FarmRow(IReadOnlyList<CalcRowDto> table, bool bare)
        {
            var best = new Dictionary<string, (CalcRowDto Row, double Xp)>(StringComparer.Ordinal);
            foreach (var r in table)
            {
                if (!r.Unlocked || FarmCategory(r.Id) is not { } cat || setup.Plots.GetValueOrDefault(cat) <= 0) continue;
                double x = r.Values.GetValueOrDefault("xp") ?? 0;
                if (x > 0 && (!best.TryGetValue(cat, out var b) || x > b.Xp)) best[cat] = (r, x);
            }
            if (best.Count == 0) return null;
            var gives = new Dictionary<string, double>(StringComparer.Ordinal);
            var costs = new Dictionary<string, double>(StringComparer.Ordinal);
            double xpSum = 0;
            var parts = new List<string>();
            foreach (var (cat, (r, x)) in best.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                int plots = setup.Plots[cat];
                var row = ToRow(r);
                foreach (var (id, q) in row.Gives) gives[id] = gives.GetValueOrDefault(id) + q * plots;
                foreach (var (id, q) in row.Costs) costs[id] = costs.GetValueOrDefault(id) + q * plots;
                xpSum += x * plots;
                parts.Add($"{r.Name} × {plots}");
            }
            return new PlanRow("farm:all", "Plots: " + string.Join(", ", parts) + (bare ? " (no consumables)" : ""), true, 1, xpSum, 0, gives, costs,
                bare ? PlanRow.NoPotion : null, best.Keys.Select(c => PlanPassive.Farm + ":" + c).ToList());
        }

        /// <summary>One animal of a pasture's kind with the save's care (hunger, safety, satisfaction, treats given; averaged).</summary>
        private PlanRow? AnimalRow(IReadOnlyList<Melvor.Core.Saves.RanchingAnimalSave> group, IReadOnlyDictionary<string, double> xp)
        {
            return PassiveTable("ranching", RanchPastures.AnimalOptions(group), xp).FirstOrDefault(r => r.Id == group[0].Animal) is { } row ? ToRow(row) : null;
        }

        private static IEnumerable<IGrouping<string, Melvor.Core.Saves.RanchingAnimalSave>> Kinds(Melvor.Core.Saves.RanchingLandSave land) =>
            land.Animals.GroupBy(a => a.Animal, StringComparer.Ordinal);

        /// <summary>A Ranching level goal's row: every pasture as the save has it (its animals, their care), all at once.</summary>
        private PlanRow? RanchRow(IReadOnlyDictionary<string, double> xp)
        {
            var gives = new Dictionary<string, double>(StringComparer.Ordinal);
            var costs = new Dictionary<string, double>(StringComparer.Ordinal);
            var lanes = new List<string>();
            var parts = new List<string>();
            double xpSum = 0;
            foreach (var land in setup.Lands)
                foreach (var kind in Kinds(land))
                {
                    if (AnimalRow(kind.ToList(), xp) is not { } row) continue;
                    int n = kind.Count();
                    // Upkeep (food, treats, maintenance) is listed under the plan, not spent by its steps.
                    foreach (var (id, q) in row.Gives) { gives[id] = gives.GetValueOrDefault(id) + q * n; lanes.Add($"{PlanPassive.Ranch}:{land.Land}/{id}"); }
                    xpSum += row.XpPerHour * n;
                    parts.Add($"{n} {lk.NameOf("RanchingAnimal", kind.Key)}");
                }
            return xpSum > 0 ? new PlanRow("ranch:all", "Pastures: " + string.Join(", ", parts), true, 1, xpSum, 0, gives, costs, Lanes: lanes.Distinct().ToList()) : null;
        }

        public IReadOnlyList<PlanPassive> Passives(string itemId, IReadOnlyDictionary<string, double> xp)
        {
            var list = new List<PlanPassive>();
            // Farming: recipes whose product it is, on the plots the plan may use in their category (with and without the
            // toolbelt's consumables; the planner takes the one that costs less time).
            foreach (var (table, bare) in FarmTables(xp))
            foreach (var r in table)
            {
                var row = ToRow(r);
                if (bare && FarmTable(xp).FirstOrDefault(x => x.Id == r.Id) is { } withTools
                    && !withTools.Costs.Any(c => c.When.StartsWith("toolbelt", StringComparison.Ordinal)))
                    continue; // the toolbelt doesn't touch this recipe: no second option
                if (row.Gives.GetValueOrDefault(itemId) <= 0 || FarmCategory(r.Id) is not { } cat) continue;
                int plots = setup.Plots.GetValueOrDefault(cat);
                string catName = lk.NameOf("FarmingCategory", cat);
                string? why = !r.Unlocked ? $"needs Farming {r.LevelRequired}" : plots <= 0 ? $"no {catName} plot unlocked or allowed" : null;
                int n = Math.Max(plots, 1);
                list.Add(new PlanPassive($"farm:{r.Id}" + (bare ? "#bare" : ""), $"{PlanPassive.Farm}:{cat}", $"{catName} ({n} plot{(n > 1 ? "s" : "")})",
                    $"{r.Name} on {n} {catName} plot{(n > 1 ? "s" : "")}" + (bare ? " (no consumables)" : ""), PlanPassive.Farm, "MelvorBase:Farming", why is null,
                    new Dictionary<string, double> { [itemId] = row.Gives[itemId] * n }, row.Costs.ToDictionary(kv => kv.Key, kv => kv.Value * n),
                    row.XpPerHour * n, why));
            }
            // Ranching: the save's pastures as they are. A pasture's products come together, so each has its own lane and a
            // share of the XP. Pastures run (and eat) whatever the plan does: their upkeep is listed under the plan, not spent here.
            foreach (var land in setup.Lands)
            {
                var kinds = Kinds(land).Select(k => (Kind: k, Row: AnimalRow(k.ToList(), xp), N: k.Count())).Where(k => k.Row is not null).ToList();
                int products = kinds.SelectMany(k => k.Row!.Gives.Where(g => g.Value > 0).Select(g => g.Key)).Distinct().Count();
                foreach (var (kind, row, n) in kinds)
                {
                    if (row!.Gives.GetValueOrDefault(itemId) <= 0) continue;
                    string landName = lk.NameOf("RanchingLand", land.Land);
                    string animals = $"{n} {lk.NameOf("RanchingAnimal", kind.Key)}";
                    double share = 1.0 / Math.Max(1, products);
                    list.Add(new PlanPassive($"ranch:{land.Land}/{kind.Key}/{itemId}", $"{PlanPassive.Ranch}:{land.Land}/{itemId}", $"{landName} ({animals})",
                        $"{landName}: {animals}", PlanPassive.Ranch, "MelvorBase:Ranching", true,
                        new Dictionary<string, double> { [itemId] = row.Gives[itemId] * n }, new Dictionary<string, double>(),
                        row.XpPerHour * n * share));
                }
            }
            if (!list.Any(p => p.Kind == PlanPassive.Ranch) && RanchHint(itemId, xp) is { } hint) list.Add(hint);
            return list;
        }

        /// <summary>
        /// When no pasture gives the item but an animal does: one change that would (one pasture, one animal type) — swap the
        /// animals of a pasture whose enclosure takes it, else build one on free land — as an unavailable source with the cost.
        /// </summary>
        private PlanPassive? RanchHint(string itemId, IReadOnlyDictionary<string, double> xp)
        {
            var table = PassiveTable("ranching", new Dictionary<string, string>(), xp);
            var animal = table.Select(r => (Row: r, Rate: ToRow(r).Gives.GetValueOrDefault(itemId))).Where(x => x.Rate > 0)
                .OrderByDescending(x => x.Row.Unlocked).ThenByDescending(x => x.Rate).FirstOrDefault();
            if (animal.Row is null) return null;
            string name = lk.NameOf("RanchingAnimal", animal.Row.Id);
            string price = CostText(lk.Data.Get("RanchingAnimal", animal.Row.Id), "PurchaseCosts");
            static bool Holds(GameObject e, string a) => e.Json.TryGetProperty("Animals", out var x) && x.ValueKind == System.Text.Json.JsonValueKind.Array
                && x.EnumerateArray().Any(v => v.GetString() == a);
            static int Limit(GameObject e) => (int)Melvor.Calc.ActionCtx.Num(e.Json, "AnimalLimit");
            string text;
            int count;
            if (!animal.Row.Unlocked) { text = $"hint: {name} needs Ranching {animal.Row.LevelRequired}"; count = 1; }
            else if (setup.Lands.Select(l => (Land: l, Encl: l.Enclosure is { } id ? lk.Data.Get("RanchingEnclosure", id) : null))
                         .FirstOrDefault(x => x.Encl is not null && Holds(x.Encl, animal.Row.Id)) is { Encl: { } encl } swap)
            {
                count = Limit(encl);
                text = $"hint: put {count} {name} in {lk.NameOf("RanchingLand", swap.Land.Land)} instead (its {encl.DisplayName} holds them; {price} each)";
            }
            else if (lk.Data.OfType("RanchingEnclosure").Where(e => Holds(e, animal.Row.Id) && QuestPlanner.ObjectDoable(e, state.With(xp: new Dictionary<string, double>(xp, StringComparer.Ordinal))))
                         .OrderBy(Limit).FirstOrDefault() is { } build)
            {
                count = Limit(build);
                text = $"hint: build {build.DisplayName} ({CostText(build, "Costs")}) on a free pasture and add {count} {name} ({price} each)";
            }
            else { text = $"hint: {name} gives it, but no enclosure for it is open to you yet"; count = 1; }
            return new PlanPassive($"hint:{animal.Row.Id}", $"{PlanPassive.Ranch}:hint/{itemId}", name, $"Ranching: {count} {name}", PlanPassive.Ranch,
                "MelvorBase:Ranching", false, new Dictionary<string, double> { [itemId] = animal.Rate * count }, new Dictionary<string, double>(), 0, text);
        }

        private string CostText(GameObject? o, string prop)
        {
            if (o is null || !o.Json.TryGetProperty(prop, out var c) || c.ValueKind != System.Text.Json.JsonValueKind.Object) return "free";
            var parts = new List<string>();
            foreach (var (arr, type, key) in new[] { ("Items", "Item", "Item"), ("Currencies", "Currency", "Currency") })
                if (c.TryGetProperty(arr, out var xs) && xs.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var x in xs.EnumerateArray())
                        parts.Add($"{Melvor.Calc.ActionCtx.Num(x, "Quantity"):N0} {lk.NameOf(type, Melvor.Calc.ActionCtx.Str(x, key) ?? "")}");
            return parts.Count == 0 ? "free" : string.Join(", ", parts);
        }

        /// <summary>
        /// The save's pastures' upkeep per hour, by kind: Food (what the animals eat), Treats (the ones given), Maintenance
        /// (enclosure repairs: 1 % lost per hour with animals in it, repaired at 75 % for ⌈⌊build cost ÷ 1,000⌋ × 25⌉ of each
        /// build item, at least 1; base rates, modifiers not counted) and Replacements (animals bought again when they die,
        /// spread over a life).
        /// </summary>
        public Dictionary<string, Dictionary<string, double>> RanchUpkeepPerHour(IReadOnlyDictionary<string, double> xp)
        {
            var kinds = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
            void Add(string kind, string id, double q)
            {
                if (!(q > 0)) return;
                if (!kinds.TryGetValue(kind, out var d)) kinds[kind] = d = new Dictionary<string, double>(StringComparer.Ordinal);
                d[id] = d.GetValueOrDefault(id) + q;
            }
            HashSet<string> Ids(GameObject? o, string prop, string key) => o is not null && o.Json.TryGetProperty(prop, out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array
                ? a.EnumerateArray().Select(x => Melvor.Calc.ActionCtx.Str(x, key)).OfType<string>().ToHashSet(StringComparer.Ordinal) : [];
            foreach (var land in setup.Lands)
            {
                foreach (var kind in Kinds(land))
                {
                    if (AnimalRow(kind.ToList(), xp) is not { } row) continue;
                    var animal = lk.Data.Get("RanchingAnimal", kind.Key);
                    var food = Ids(animal, "Eats", "Item");
                    var treats = Ids(animal, "Treats", "Item");
                    int n = kind.Count();
                    foreach (var (id, q) in row.Costs)
                        Add(food.Contains(id) ? "Food" : treats.Contains(id) ? "Treats" : "Replacements", id, q * n);
                }
                if (land.Animals.Count > 0 && land.Enclosure is { } eid && lk.Data.Get("RanchingEnclosure", eid) is { } encl
                    && encl.Json.TryGetProperty("Costs", out var c) && c.TryGetProperty("Items", out var its) && its.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var it in its.EnumerateArray())
                    {
                        double perRepair = Math.Max(1, Math.Ceiling(Math.Floor(Melvor.Calc.ActionCtx.Num(it, "Quantity") / 1000) * 25));
                        Add("Maintenance", Melvor.Calc.ActionCtx.Str(it, "Item") ?? "", perRepair / 25);
                    }
            }
            return kinds;
        }

        // Apply the chosen enemy before ranking droppers for the gear search.
        // A specific enemy can be outside the usual shortlist for common loot.
        private bool SelectedEnemy(string item, string enemy) =>
            sources?.GetValueOrDefault(item) is not { } choice || choice == Melvor.Calc.World.WorldSources.Enemy(enemy);

        // Use the area and levels at the start of this goal for the shortlist,
        // saved gear and optimized fights. Reuse the Planner's quest policy.
        private readonly Dictionary<string, GameObject?> _fightAreas = new(StringComparer.Ordinal);
        private PlayerState? _afterQuests;
        private GameObject? Area(string enemy)
        {
            if (_fightAreas.TryGetValue(enemy, out var cached)) return cached;
            var areas = lk.Locations.LootAreasOf(enemy);
            var area = areas.FirstOrDefault(a => QuestPlanner.ObjectDoable(a, state));
            if (area is null && areas.Count != 0)
            {
                if (sim.Unlocks is null) area = areas[0];
                else
                {
                    _afterQuests ??= state.With(sim.Unlocks.Planner.Plan(state).Completable);
                    area = areas.FirstOrDefault(a => QuestPlanner.ObjectDoable(a, _afterQuests));
                }
            }
            return _fightAreas[enemy] = area;
        }

        private bool CanFight(string enemy) => world is null
            ? !lk.Locations.IsDungeonOnly(enemy) && sim.Unlocks?.Enemy(enemy) != Access.Locked
            : Area(enemy) is not null;

        private IReadOnlyList<CombatEnemyRowDto> Eligible(IReadOnlySet<string> ids, CancellationToken cancel,
            Action<string, int, int>? progress, bool prayersOff = false) =>
            ids.Count == 0 ? [] : combat.TaskEnemies(ids, cancel,
                progress is null ? null : (done, total) => progress("fighting", done, total),
                prayersOff, world, world is null ? null : Area);

        public IReadOnlyList<PlanCombatSource> PrayerSupplies(string itemId, CancellationToken cancel, Action<string, int, int>? progress = null)
        {
            if (!droppedBy.TryGetValue(itemId, out var enemyIds)) return [];
            return LootSources(itemId, enemyIds, progress, cancel, prayersOff: true);
        }

        private IReadOnlyList<PlanCombatSource> LootSources(string itemId, IEnumerable<string> enemyIds,
            Action<string, int, int>? progress, CancellationToken cancel, bool prayersOff = false)
        {
            var ids = enemyIds.Where(id => SelectedEnemy(itemId, id) && CanFight(id)).ToHashSet(StringComparer.Ordinal);
            return LootChoices(itemId, Eligible(ids, cancel, progress, prayersOff), progress, cancel, prayersOff);
        }

        private PlanCombatSource CurrentFight(CombatEnemyRowDto e) => new(e.Id, e.Name, e.Values["kills"] ?? 0,
            e.XpBySkill ?? new Dictionary<string, double>(),
            Sum(e.Drops), Sum(e.Used), null, e.Hp, FoodHp: FoodNeed(e.Values.GetValueOrDefault("food") ?? 0, CurrentFood()))
        {
            GoldPerHour = e.Values.GetValueOrDefault("gp") ?? 0,
            EnemyHpDamagePerHour = e.Measures?.EnemyHpDamagePerHour, EvadesPerHour = e.Measures?.EvadesPerHour ?? 0,
            HitRates = e.Measures?.Hits, Guild = e.Measures?.Guild ?? default,
            Slayer = e.Measures?.Slayer ?? [], FightArea = (world is null ? lk.Locations.AreasOf(e.Id).FirstOrDefault() : Area(e.Id))?.Id,
            Chances = e.Measures?.Chances, Replay = e.Measures?.Replay, Prayer = e.Measures?.Prayer ?? default,
        };

        public IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel)
        {
            if (!droppedBy.TryGetValue(itemId, out var enemyIds)) return [];
            if (world is not null) return LootSources(itemId, enemyIds, progress, cancel);
            if (!EnsureFights(progress, cancel)) return [];
            var reachable = _fights!.Enemies
                .Where(e => enemyIds.Contains(e.Id) && SelectedEnemy(itemId, e.Id) && (sim.Unlocks?.Enemy(e.Id) ?? Access.Open) != Access.Locked).ToList();
            var searched = alwaysBest
                ? Droppers(reachable, itemId).Select(e => e.Id).ToHashSet(StringComparer.Ordinal)
                : [];
            return [.. reachable.Select(e => bestFor.Contains(e.Id) || searched.Contains(e.Id) ? Best(e) : CurrentFight(e))];

            // The enemy's rates with the best loadout you own (searched once per enemy and combat setup).
            PlanCombatSource Best(CombatEnemyRowDto e)
            {
                string key = e.Id + "|" + combatSignature;
                if (!loadoutCache.TryGetValue(key, out var found))
                    loadoutCache[key] = found = sim.BestLoadout(e.Id, progress is null ? null : p => progress("optimizing", p.Done, p.Total), cancel, settings: loadout);
                return WithStocked(e, found, key, exclude => sim.BestLoadout(e.Id, progress is null ? null : p => progress("optimizing (bank supplies)", p.Done, p.Total),
                    cancel, exclude: exclude, settings: loadout));
            }
        }

        // Use the same shortlist in both planners. One common item can drop
        // from dozens of enemies, and each loadout search can take seconds.
        private static List<CombatEnemyRowDto> Droppers(IEnumerable<CombatEnemyRowDto> rows, string itemId) =>
            [.. rows.OrderByDescending(e => e.Drops.Where(d => d.Item.Id == itemId).Sum(d => d.Chance * d.Quantity))
                .Take(AlwaysBestMax)];

        private bool CompareLootGear => world is not null && (alwaysBest || bestFor.Count > 0);

        // A faster kill can still lose on supplies, drop doubling or deaths.
        // Compare compatible saved gear and the searched setups as separate
        // rows in the world model, each with its own loot odds and food needs.
        private IReadOnlyList<PlanCombatSource> LootChoices(string itemId, IReadOnlyList<CombatEnemyRowDto> enemies,
            Action<string, int, int>? progress, CancellationToken cancel, bool prayersOff = false)
        {
            var list = new List<PlanCombatSource>();
            bool compare = CompareLootGear;
            if (!compare || SavedGearAllowed(world!, prayersOff))
                foreach (var e in enemies)
                {
                    var saved = CurrentFight(e);
                    list.Add(prayersOff ? saved with { Name = $"{e.Name} (current gear, prayers off)" }
                        : compare ? saved with { Name = $"{e.Name} (current gear)" } : saved);
                }
            if (!compare) return list;
            // Named enemies can fall outside the four highest yields. Keep
            // the shortlist and add only other eligible enemies once.
            var picks = alwaysBest ? Droppers(enemies, itemId) : [];
            var chosen = picks.Concat(enemies.Where(e => bestFor.Contains(e.Id))).DistinctBy(e => e.Id);
            list.AddRange(LoadoutFights([.. chosen.Select(FightPick.From)], null, null, progress, cancel, null, "kills", 0, loot: true, prayersOff));
            return list;
        }

        private bool SavedGearAllowed(Melvor.Calc.World.WorldSnapshot w, bool prayersOff)
        {
            if (!prayersOff && loadout.Prayers == "none" && w.Prayers.Count > 0) return false;
            if (loadout.Imbuement == "none" && w.Spell.Imbuement is not null) return false;
            var banned = itemsInPlan?.Banned;
            if (w.Worn.Values.Any(s => s.Item is { } id && banned?.Contains(id) == true)) return false;
            return !w.Toolbelts.TryGetValue(Melvor.Calc.CombatFight.Entity, out var belt) ||
                !belt.Values.Any(t => banned?.Contains(t.Item) == true ||
                    loadout.NonConsumableToolbelt && Melvor.Calc.World.WorldSims.ToolbeltConsumable(lk.Data, t.Item));
        }

        private string? _food;
        private bool _foodRead;
        private IReadOnlyList<PlanFood>? _foods;

        /// <summary>The save's combat food (what the All enemies table fights with), read once per plan run.</summary>
        private string? CurrentFood()
        {
            if (world is not null) return world.Food.GetValueOrDefault(Melvor.Calc.CombatFight.Entity);
            if (_foodRead) return _food;
            _foodRead = true;
            try { _food = combat.Resolve(new CombatRequest(null, null, null, null, null)).Food; } catch (Exception) { _food = null; }
            return _food;
        }

        /// <summary>Every combat food with the HP one eaten item is worth in combat (heal per food with your modifiers ÷ (1 − preservation)).</summary>
        public IReadOnlyList<PlanFood> Foods()
        {
            if (_foods is not null) return _foods;
            return _foods = combat.Foods(world).Select(f => new PlanFood(f.ItemId, f.Hp)).ToList();
        }

        /// <summary>A fight's food as HP per hour: items eaten per hour × what one of its food is worth (null: none eaten).</summary>
        private PlanFoodNeed? FoodNeed(double foodPerHour, string? food, bool keepFood = false)
        {
            if ((!keepFood && !(foodPerHour > 0)) || !double.IsFinite(foodPerHour) || food is null) return null;
            double hp = Foods().FirstOrDefault(f => f.ItemId == food)?.Hp ?? 0;
            return hp > 0 ? new PlanFoodNeed(foodPerHour * hp, food, hp) : null;
        }

        // Stable kill goals check both full-goal and one-hour supply needs.
        // Food is selected separately by the planner.
        private HashSet<string> Short(Melvor.Calc.RunSummary run, double? kills, IReadOnlyDictionary<string, double>? bank)
        {
            double hours = kills is > 0 && run.KillsPerHour > 0 ? kills.Value / run.KillsPerHour : 1;
            return run.UsedPerHour.Where(kv => kv.Value > 0 && double.IsFinite(kv.Value) && lk.Data.Get("Item", kv.Key) is not null
                    && itemsInPlan?.Free.Contains(kv.Key) != true && (bank ?? stock).GetValueOrDefault(kv.Key) < kv.Value * hours)
                .Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>
        /// A loadout search again without the consumables the bank is short of (and those the new one is short of, a few rounds):
        /// what the plan can fight with from stock. Null when the first already lasts, or nothing does.
        /// </summary>
        private T? StockedSearch<T>(Melvor.Calc.RunSummary run, Func<IReadOnlySet<string>, T?> search, Func<T, Melvor.Calc.RunSummary?> runOf, double? kills = null, IReadOnlyDictionary<string, double>? bank = null) where T : class
        {
            var exclude = Short(run, kills, bank);
            if (exclude.Count == 0) return null;
            for (int round = 0; round < 3; round++)
            {
                if (search(exclude) is not { } found || runOf(found) is not { } r) return null;
                var more = Short(r, kills, bank);
                more.ExceptWith(exclude);
                if (more.Count == 0) return found;
                exclude.UnionWith(more);
            }
            return null;
        }

        /// <summary>The fight from a searched loadout, with its stocked variant (<see cref="PlanCombatSource.Stocked"/>) when the bank is short of its consumables.</summary>
        private PlanCombatSource WithStocked(CombatEnemyRowDto e, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)? found, string key,
            Func<IReadOnlySet<string>, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)?> search)
        {
            var source = FromRun(FightPick.From(e), found, key);
            if (found is not { Run: var run } || !(run.KillsPerHour > 0)) return source;
            string altKey = key + "|stocked";
            if (!loadoutCache.TryGetValue(altKey, out var alt))
                loadoutCache[altKey] = alt = StockedSearch(run, ex => search(ex) is { } x ? new Box(x) : null, b => b.Value.Run)?.Value;
            return alt is { Run.KillsPerHour: > 0 } ? source with { Stocked = FromRun(FightPick.From(e), alt, altKey) with { BankSupplies = true } } : source;
        }

        private sealed record Box((OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run) Value);

        // Only used to shortlist alternatives. Actual recipes and supplier chains run in the world model.
        private Dictionary<string, bool>? _supplySources;

        private bool HasSource(string item)
        {
            _supplySources ??= new(StringComparer.Ordinal);
            if (_supplySources.TryGetValue(item, out var found)) return found;
            return _supplySources[item] = Producers(item).Any(p => p.Skill != "agility") ||
                world is not null && Recipes(item, world.Xp.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal))
                    .Any(r => r.Available && !(r.MaxUses < 1) && r.Gives.GetValueOrDefault(item) > 0);
        }

        /// <summary>What a run uses per hour: ammo, runes, potions (its food: <see cref="FoodNeed"/>, the planner picks which).</summary>
        private Dictionary<string, double> Supplies(Melvor.Calc.RunSummary run) =>
            run.UsedPerHour.Where(kv => lk.Data.Get("Item", kv.Key) is not null && double.IsFinite(kv.Value) && kv.Value > 0)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        /// <summary>An enemy's rates from a searched loadout's run (0 kills when nothing could fight it); what it uses are costs, its food a need.</summary>
        private PlanCombatSource FromRun(FightPick e, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)? found, string key)
        {
            if (found is not { Run: var run }) return new PlanCombatSource(e.Id, e.Name, 0, new Dictionary<string, double>(), Zero(e.Drops), new Dictionary<string, double>(), key, e.Hp);
            var xp = new Dictionary<string, double>(run.XpBySkill, StringComparer.Ordinal);
            if (run.PrayerXpPerHour > 0) xp["MelvorBase:Prayer"] = xp.GetValueOrDefault("MelvorBase:Prayer") + run.PrayerXpPerHour;
            var gives = Zero(e.Drops);
            foreach (var (id, q) in run.DropsPerHour) if (lk.Data.Get("Item", id) is not null && double.IsFinite(q) && q >= 0) gives[id] = q;
            var costs = Supplies(run);
            string stance = found.Value.Loadout.Stance.Id;
            // A boss row's actions are boss kills, never the sum of all the waves.
            double kills = run.Dungeon?.PerHour(e.Id) ?? run.KillsPerHour;
            var food = FoodNeed(run.FoodPerHour, run.Food, keepFood: run.Guild.AutoEat > 0);
            var guild = food?.Food is { } meal && itemsInPlan?.Banned.Contains(meal) != true
                ? run.Guild : run.Guild with { AutoEat = 0 };
            return new PlanCombatSource(e.Id, e.Name, kills, xp, gives, costs, key, e.Hp, run.BigHitsPerHour, food)
            {
                GoldPerHour = run.DropsPerHour.GetValueOrDefault(UnitCosts.Gold),
                EvadesPerHour = run.EvadesPerHour, EnemyHpDamagePerHour = run.EnemyHpDamagePerHour, Prayer = run.Prayer,
                Stance = stance, HitRates = run.HitRates, Slayer = run.Slayer, FightArea = run.Dungeon?.Id ?? (world is null ? sim.Target(e.Id)?.Area : Area(e.Id))?.Id,
                Dungeon = run.Dungeon, Guild = guild, Chances = run.Chances, Replay = run.Replay,
                Style = lk.Data.Get("AttackStance", stance) is { } st ? Melvor.Calc.ActionCtx.Str(st.Json, "CombatStyle") : null,
            };

            static Dictionary<string, double> Zero(IEnumerable<ItemRateDto> rates) =>
                rates.GroupBy(r => r.Item.Id).ToDictionary(g => g.Key, _ => 0.0, StringComparer.Ordinal);
        }

        private readonly IReadOnlyDictionary<string, IReadOnlyList<string>>? _assignments =
            world?.SlayerTasks.Values.Where(t => t.Progress < t.Length).SlayerTaskEnemies()
                .ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value.Select(t => t.MasterId).ToArray(), StringComparer.Ordinal);

        internal Melvor.Calc.World.WorldSnapshot? Gear { get; init; }
        private SimView.TaskSearch? _taskSearch;
        private SimView.TaskSearch? _prayersOffSearch;
        private sealed record FightPick(string Id, string Name, int Hp, IReadOnlyList<ItemRateDto> Drops,
            DungeonTarget? Dungeon = null, IReadOnlyDictionary<string, string?>? EntryTools = null)
        {
            public static FightPick From(CombatEnemyRowDto e) => new(e.Id, e.Name, e.Hp, e.Drops);
        }
        private sealed record TaskChoice(string Key, (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)? Best,
            (OptimizeCandidateDto Loadout, Melvor.Calc.RunSummary Run)? Faster);

        private sealed record KillRequest(double Count, IReadOnlyDictionary<string, double> Bank, double Points);

        public IReadOnlyList<PlanCombatSource> KillFights(KillGoal goal, IReadOnlyDictionary<string, double> bank,
            double points, Action<string, int, int>? progress, CancellationToken cancel)
        {
            KillWarning = null;
            return FindFights(goal.Enemies, goal.Style, goal.Stance, false, progress, cancel, null, null,
                request: new(goal.Count, bank, points));
        }

        public PlanCombatSource? SinglePrayer(PlanCombatSource source, CancellationToken cancel)
        {
            if (_prayersOffSearch is null || source.Loadout is not { } key || loadoutCache.GetValueOrDefault(key) is not { } original ||
                sim.Target(source.EnemyId) is not { } target || _taskSearch is not { } search) return null;
            var alt = search.SinglePrayer(target.Enemy, target.Area, original.Loadout, cancel);
            if (alt is null) return null;
            string id = key + "|single";
            loadoutCache[id] = alt;
            return FromRun(new(source.EnemyId, source.Name, (int)source.Hitpoints, []), alt, id);
        }

        public PlanCombatSource? ConfirmKill(PlanCombatSource source, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (source.Loadout is not { } key || loadoutCache.GetValueOrDefault(key) is not { } original ||
                sim.Target(source.EnemyId) is not { } target || _taskSearch is not { } search) return null;
            var id = key + "|confirm";
            if (!loadoutCache.TryGetValue(id, out var measured))
            {
                var pick = original.Loadout;
                var input = search.Input with { Enemy = target.Enemy, Area = target.Area };
                var setup = new Melvor.Calc.LoadoutPick(pick.Stance.Id, pick.Spell?.Id, pick.Equipment, pick.Toolbelt,
                    pick.Prayers.Select(p => p.Id).ToArray(), pick.Imbuement?.Id, pick.KillsPerHour);
                var confirmed = search.Confirm(input, setup, cancel);
                loadoutCache[id] = measured = confirmed;
            }
            return measured is null ? null : FromRun(new(source.EnemyId, source.Name, (int)source.Hitpoints, []), measured, id);
        }

        public PlanCombatSource? FoodAlternative(PlanCombatSource source, double foodHoursPerHour, CancellationToken cancel)
        {
            if (source.Loadout is not { } key || loadoutCache.GetValueOrDefault(key) is not { } original ||
                sim.Target(source.EnemyId) is not { } target || _taskSearch is not { } search) return null;
            var alternative = search.FoodAlternative(target.Enemy, target.Area, original.Loadout, foodHoursPerHour, cancel);
            if (alternative is not { Run.DeathsPerHour: 0, Run.KillsPerHour: > 0 } safe ||
                safe.Run.UsedPerHour.Any(p => p.Value > 0 && itemsInPlan?.Banned.Contains(p.Key) == true)) return null;
            string id = key + "|food|" + foodHoursPerHour.ToString("R", CultureInfo.InvariantCulture);
            loadoutCache[id] = safe;
            return FromRun(new(source.EnemyId, source.Name, (int)source.Hitpoints, []), safe, id);
        }

        public IReadOnlyList<PlanCombatSource> TaskFights(IReadOnlyList<string> enemyIds, string? style, string? stance, bool damage,
            Action<string, int, int>? progress, CancellationToken cancel, int? minHit = null) =>
            FindFights(enemyIds, style, stance, damage, progress, cancel, minHit, null);

        public IReadOnlyList<PlanCombatSource> TargetFights(CombatTarget target, Action<string, int, int>? progress, CancellationToken cancel)
        {
            if (target.Measure == "autoEat" && world is not null &&
                (!world.Food.TryGetValue(Melvor.Calc.CombatFight.Entity, out var food) || itemsInPlan?.Banned.Contains(food) == true))
                return [];
            if (target.Dungeon is { } dungeon)
            {
                if (world is null || target.Measure != "kills" || !target.Enemies.Contains(dungeon.Boss) ||
                    lk.Data.Get("Enemy", dungeon.Boss) is not { } boss ||
                    WorldDungeons.ForBoss(lk, boss.Id) is not { } area || dungeon.Id != area.Id ||
                    WorldDungeons.Pins(area, world, state) is not { } pins ||
                    pins.Values.Any(id => id is not null && itemsInPlan?.Banned.Contains(id) == true)) return [];
                var pick = new FightPick(boss.Id, $"{area.DisplayName} · {boss.DisplayName}", EnemyView.BaseHitpoints(boss), [], dungeon, pins);
                return LoadoutFights([pick], target.Style, target.Stance, progress, cancel, null, target.Measure, target.MinPrayerCost);
            }
            return FindFights([.. target.Enemies.Where(id => !target.RequiresSlayer || _assignments?.ContainsKey(id) == true)],
                target.Style, target.Stance, target.Measure == "damage", progress, cancel, target.MinHit, target.Measure, target.MinPrayerCost, target);
        }

        private IReadOnlyList<PlanCombatSource> FindFights(IReadOnlyList<string> enemyIds, string? style, string? stance, bool damage,
            Action<string, int, int>? progress, CancellationToken cancel, int? minHit, string? measure, int minPrayerCost = 0, CombatTarget? target = null, KillRequest? request = null)
        {
            cancel.ThrowIfCancellationRequested();
            var wanted = enemyIds.Where(CanFight).ToHashSet(StringComparer.Ordinal);
            if (wanted.Count == 0) return [];
            // The original Planner can reuse the single fight. Projected plans
            // also use the selected enemy's area, stats and Slayer assignment.
            IEnumerable<CombatEnemyRowDto> candidates;
            if (world is null && wanted.Count == 1 && _fights is null)
            {
                if (lk.Data.Get("Enemy", wanted.Single()) is not { } enemy || combat.SingleEnemy(enemy, cancel) is not { } fight) return [];
                candidates = [fight.Row];
            }
            else if (_fights is not null)
                candidates = _fights.Enemies.Where(e => wanted.Contains(e.Id));
            else
                candidates = Eligible(wanted, cancel, progress);
            var picks = WorldFightSearch.Enemies(candidates, damage, minHit, measure).Select(FightPick.From).ToList();
            var offers = LoadoutFights(picks, style, stance, progress, cancel, minHit, measure, minPrayerCost, request: request);
            if (world is null && request is not null)
            {
                var funded = new List<PlanCombatSource>();
                var retry = new HashSet<string>(StringComparer.Ordinal);
                foreach (var f in Setups(offers))
                {
                    if (!(f.KillsPerHour > 0)) continue;
                    if (Planner.Affordable(f.Prayer, request.Count / f.KillsPerHour, request.Points))
                        funded.Add(f with { Stocked = null });
                    else
                    {
                        retry.Add(f.EnemyId);
                    }
                }
                // Turning prayers off can change the best gear as well as survival.
                if (retry.Count > 0)
                    funded.AddRange(LoadoutFights(picks.Where(p => retry.Contains(p.Id)).ToList(),
                        style, stance, progress, cancel, minHit, measure, minPrayerCost, prayersOff: true, request: request));
                return funded;
            }
            if (!combatResupply || target is null || world is null || loadout.Prayers == "none") return offers;
            static IEnumerable<PlanCombatSource> Setups(IReadOnlyList<PlanCombatSource> list) =>
                list.SelectMany(f => f.Stocked is { } stocked ? new[] { f, stocked } : [f]);
            var setups = Setups(offers).ToList();
            if (WorldFightSearch.PrayerRetry(target, setups, world.Stock(Melvor.Calc.PrayerRules.Points)) is not { } leading)
                return offers;
            var pick = picks.First(p => p.Id == leading.EnemyId);
            var alternatives = LoadoutFights([pick], target.Style, target.Stance, progress, cancel, target.MinHit, target.Measure,
                0, prayersOff: true);
            var result = offers.ToList();
            var seen = setups.Where(f => f.EnemyId == pick.Id && f.Loadout is not null)
                .Select(f => loadoutCache.GetValueOrDefault(f.Loadout!)?.Loadout).OfType<OptimizeCandidateDto>().ToList();
            foreach (var alt in Setups(alternatives))
            {
                if (alt.Loadout is not { } key || loadoutCache.GetValueOrDefault(key) is not { } entry ||
                    entry.Run.DeathsPerHour > (leading.Chances?.DeathsPerHour ?? 0) ||
                    seen.Any(s => WorldFightSearch.SameSetup(s, entry.Loadout))) continue;
                seen.Add(entry.Loadout);
                result.Add(alt with { Stocked = null });
            }
            return result;
        }

        private IReadOnlyList<PlanCombatSource> LoadoutFights(IReadOnlyList<FightPick> picks, string? style, string? stance,
            Action<string, int, int>? progress, CancellationToken cancel, int? minHit, string? measure, int minPrayerCost,
            bool loot = false, bool prayersOff = false, KillRequest? request = null)
        {
            var list = new List<PlanCombatSource>();
            for (int i = 0; i < picks.Count; i++)
            {
                var e = picks[i];
                var match = world is null || e.Dungeon is not null ? sim.Target(e.Dungeon?.Id ?? e.Id)
                    : lk.Data.Get("Enemy", e.Id) is { } enemy ? (enemy, Area(e.Id), false) : default;
                if (match is not { } target) continue;
                // Multi-wave rates cannot award a whole dungeon's kills to a
                // single Slayer assignment. Leave incidental assignments out.
                var gear = e.Dungeon is not null
                    ? new SimView.TaskSearch(sim, target.Enemy, target.Area, loadout,
                        new Dictionary<string, IReadOnlyList<string>>(), Gear, e.EntryTools)
                    : prayersOff
                    ? _prayersOffSearch ??= new SimView.TaskSearch(sim, target.Enemy, target.Area, loadout with { Prayers = "none" }, _assignments, Gear)
                    : _taskSearch ??= new SimView.TaskSearch(sim, target.Enemy, target.Area, loadout, _assignments, Gear);
                string key = $"{e.Id}|{target.Area?.Id}|{style}|{stance}|{minHit}|{gear.Key}";
                if (e.Dungeon is { } dungeon) key += $"|boss|{dungeon.TimeMs}";
                string? guild = Melvor.Calc.GuildFightRates.Supports(measure) ? measure : null;
                if (guild is not null) key += $"|guild|{guild}";
                bool spendPrayer = measure == "prayerPoints";
                if (minPrayerCost > 0) key += $"|prayer|{minPrayerCost}|{spendPrayer}";
                int at = i;
                TaskChoice Search(IReadOnlySet<string>? exclude = null, string? reason = null)
                {
                    cancel.ThrowIfCancellationRequested();
                    // Stock changes between saves. Cache the exact exclusions, then recheck the
                    // bank on each request rather than retaining a stock decision for this enemy.
                    if (itemsInPlan?.Banned is { Count: > 0 } banned)
                        exclude = exclude is null ? banned : exclude.Concat(banned).ToHashSet(StringComparer.Ordinal);
                    string k = exclude is null ? key : key + "|omit|" + string.Join(",", exclude.Order(StringComparer.Ordinal));
                    string variant = k + "|rate|" + measure;
                    if (!loadoutCache.TryGetValue(k, out var best) || (measure is not null && !loadoutCache.ContainsKey(variant)))
                    {
                        string phase = $"optimizing {at + 1}/{picks.Count}" + (reason is null ? "" : $" ({reason})");
                        var choices = gear.Find(target.Enemy, target.Area, progress is null ? null : p => progress(phase, p.Done, p.Total),
                            cancel, style, stance, minHit, exclude, measure == "evades", minPrayerCost, spendPrayer, e.Dungeon, guild);
                        if (request is not null && exclude is null && gear.Warning is { } warning)
                            KillWarning ??= $"{e.Name} — {warning}";
                        foreach (var (metric, better) in choices.Alternatives) loadoutCache[k + "|rate|" + metric] = better;
                        loadoutCache[k] = best = choices.Best;
                    }
                    return new TaskChoice(k, best, measure is null ? null : loadoutCache.GetValueOrDefault(variant));
                }

                var direct = Search();
                List<TaskChoice>? trials = request is not null ? [] : null;
                TaskChoice Retry(IReadOnlySet<string> exclude)
                {
                    var choice = Search(exclude, "bank supplies");
                    trials?.Add(choice);
                    return choice;
                }
                var primary = FromRun(e, direct.Best, direct.Key);
                double? goal = request?.Count;
                var bank = direct.Best is { Run.KillsPerHour: > 0 } normal
                    ? StockedSearch(normal.Run, Retry, b => b.Best?.Run, goal, request?.Bank) : null;
                // Keep options which use some replenishable resources. Excluding
                // the entire deficit together can remove every competitive spell.
                if (request is not null && direct.Best is { Run.KillsPerHour: > 0 } firstRun &&
                    goal > firstRun.Run.KillsPerHour)
                {
                    StockedSearch(firstRun.Run, Retry, b => b.Best?.Run, bank: request?.Bank);
                }

                if (bank?.Best is { Run.KillsPerHour: > 0 } stocked)
                    primary = primary with { Stocked = FromRun(e, stocked, bank.Key) with { BankSupplies = true } };
                int first = list.Count;
                list.Add(primary);
                var offered = new List<OptimizeCandidateDto>();
                if (direct.Best is { } winner) offered.Add(winner.Loadout);
                if (bank?.Best is { } available) offered.Add(available.Loadout);
                AddMeasured(direct);
                if (bank is not null) AddMeasured(bank);
                if (trials is not null)
                    foreach (var trial in trials)
                    {
                        if (trial.Key == bank?.Key || trial.Best is not { } other) continue;
                        if (Offer(other.Loadout)) list.Add(FromRun(e, other, trial.Key));
                        AddMeasured(trial);
                    }
                if (!loot && combatResupply && direct.Best is { } original)
                {
                    PlanCombatSource? Without(IReadOnlySet<string> exclude)
                    {
                        var alt = Search(exclude, "craft supplies");
                        AddMeasured(alt);
                        if (alt.Best is not { } replacement) return null;
                        var changed = replacement.Loadout.ToolbeltItems.Where(t => !original.Loadout.Toolbelt.Values.Contains(t.Id)).ToList();
                        string label = changed.Count > 0 ? string.Join(", ", changed.Select(t => t.Name))
                            : "no " + string.Join(" or ", exclude.Order(StringComparer.Ordinal).Select(ItemName));
                        return FromRun(e, replacement, alt.Key) with { Name = $"{e.Name} ({label})" };
                    }
                    foreach (var alt in Melvor.Calc.World.PairedFights.SupplyChoices(primary, stock, HasSource, Without))
                        if (alt.Loadout is { } id && loadoutCache[id] is { } supply && Offer(supply.Loadout))
                            list.Add(alt);

                    // A fast kill or event rate can cost hours of gathering Prayer Points.
                    // Keep the paid offers, then replay each distinct setup without prayers.
                    if (minPrayerCost == 0 && !spendPrayer)
                    {
                        int end = list.Count;
                        for (int j = first; j < end; j++) WithoutPrayers(list[j]);
                        if (primary.Stocked is { } fromBank) WithoutPrayers(fromBank);
                    }
                }

                void WithoutPrayers(PlanCombatSource source)
                {
                    if (source.Loadout is not { } id || loadoutCache.GetValueOrDefault(id) is not { } paid ||
                        paid.Loadout.Prayers.Count == 0 || !Offerable(paid.Loadout with { Prayers = [] })) return;
                    cancel.ThrowIfCancellationRequested();
                    string bareKey = id + "|no-prayers";
                    var bare = loadoutCache.GetOrAdd(bareKey,
                        _ => gear.WithoutPrayers(target.Enemy, target.Area, paid.Loadout, minHit));
                    if (bare is not { } found || found.Run.DeathsPerHour > paid.Run.DeathsPerHour) return;
                    offered.Add(found.Loadout);
                    list.Add(FromRun(e, found, bareKey));
                }

                bool Offerable(OptimizeCandidateDto gear) => !offered.Any(other => WorldFightSearch.SameSetup(gear, other));

                bool Offer(OptimizeCandidateDto gear)
                {
                    if (!Offerable(gear)) return false;
                    offered.Add(gear);
                    return true;
                }

                void AddMeasured(TaskChoice choice)
                {
                    if (request is not null)
                        for (int j = 0; ; j++)
                        {
                            string id = choice.Key + "|rate|near-" + j;
                            if (loadoutCache.GetValueOrDefault(id) is not { } other) break;
                            if (Offer(other.Loadout)) list.Add(FromRun(e, other, id));
                        }
                    if (choice.Faster is not { } faster || !Offer(faster.Loadout)) return;
                    string kind = measure switch
                    {
                        "evades" => "more evades", "damage" => "more HP damage", "hits" => "more qualifying hits",
                        "prayerPoints" => "more base Prayer Points",
                        "slayerCoins" => "more Slayer coins", "slayerXp" => "more Slayer XP",
                        "kills" when e.Dungeon?.TimeMs is not null => "more kills in time",
                        "stuns" => "more Stuns", "bleed" => "more Bleed damage", "ward" => "more damage blocked by Ward",
                        "lifesteal" => "more lifesteal", "autoEat" => "more Auto Eat healing", _ => "faster kills",
                    };
                    list.Add(FromRun(e, faster, choice.Key + "|rate|" + measure) with { Name = $"{e.Name} ({kind})" });
                }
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

        private PlanCombatSpot Spot(TrainSpotDto spot, string key)
        {
            if (spot.Run is not { } run) return new PlanCombatSpot(spot.XpBySkill, key) { Enemy = spot.Enemy.Name, EnemyId = spot.Enemy.Id };
            var gives = run.DropsPerHour.Where(kv => lk.Data.Get("Item", kv.Key) is not null && double.IsFinite(kv.Value) && kv.Value > 0)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            return new PlanCombatSpot(spot.XpBySkill, key, gives, Supplies(run), FoodNeed(run.FoodPerHour, run.Food))
                { Enemy = spot.Enemy.Name, EnemyId = spot.Enemy.Id, KillsPerHour = run.KillsPerHour,
                    GoldPerHour = run.DropsPerHour.GetValueOrDefault(UnitCosts.Gold), Slayer = run.Slayer, FightArea = spot.Target?.Area?.Id,
                    Chances = run.Chances, Replay = run.Replay };
        }

        public PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
            Action<string, int, int>? progress, CancellationToken cancel)
        {
            // The training search works from the save's levels and gear, so one search per skill set and combat setup
            // serves every level and every later plan run until that setup changes.
            string key = string.Join(",", skills.Order(StringComparer.Ordinal)) + "|" + combatSignature;
            if (_assignments is not null)
                key += "|tasks|" + string.Join(";", _assignments.Select(p => p.Key + "=" + string.Join(",", p.Value)));
            if (!combatCache.TryGetValue(key, out var spot))
                combatCache[key] = spot = sim.TrainingSpot(skills, progress is null ? null : (phase, done, total) => progress("training", done, total), cancel, loadout, _assignments);
            if (spot is null) return null;
            var plain = Spot(spot, key);
            if (spot.Run is not { } run || spot.Target is not { } target) return plain;
            // The bank short of the spot's consumables: the same enemy again with what it has.
            string altKey = key + "|stocked";
            if (!combatCache.TryGetValue(altKey, out var alt))
                combatCache[altKey] = alt = StockedSearch(run, ex => sim.TrainingSpotWithout(skills, target, ex, cancel, loadout, _assignments), d => d.Run);
            return alt is null ? plain : plain with { Stocked = Spot(alt, altKey) };
        }
    }
}

/// <summary>The passive lanes a plan may use: plots per Farming category, compost (null: none), the save's pastures with animals.</summary>
internal sealed record PassiveSetup(IReadOnlyDictionary<string, int> Plots, string? Compost, IReadOnlyList<Melvor.Core.Saves.RanchingLandSave> Lands);
