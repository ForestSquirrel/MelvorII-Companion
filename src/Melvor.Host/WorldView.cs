// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// A question from the Planner to the world model. Mode <c>goal</c>: <see cref="Skill"/> to
/// <see cref="TargetLevel"/>; mode <c>advance</c>: what to do for the next <see cref="Hours"/> hours, measured on reference
/// <see cref="Goals"/> (null: the generated set). <see cref="Luck"/>: a <see cref="LuckLevel"/> name.
/// <see cref="FreeInputs"/> treats supplies as free. Otherwise they come from the bank, including toolbelt consumables.
/// <see cref="FightSupplies"/> makes missing combat consumables. False adds them to the shopping list.
/// Offline time comes from the saves when tracking a plan.
/// </summary>
public sealed record WorldPlanRequestDto(string Mode = "goal", string? Skill = null, int? TargetLevel = null, double? Hours = null,
    string? Luck = null, bool FreeInputs = false, IReadOnlyList<WorldRefGoalDto>? Goals = null,
    IReadOnlyList<WorldThenDto>? Then = null, string? Enemy = null, double? Kills = null,
    string? Item = null, int? Quantity = null, bool CombatSuppliers = false,
    string? Measure = null, int? Count = null, int? MinHit = null, string? Style = null, string? Stance = null,
    string? TaskId = null, string? SecondTaskId = null, WorldEnemyRequestDto? SecondFight = null, string? MasterId = null,
    IReadOnlyList<string>? Rows = null, bool FromScratch = false, PlanLoadoutDto? Loadout = null,
    IReadOnlyList<string>? Whitelist = null, IReadOnlyList<string>? Blacklist = null, bool AlwaysBestLoadout = false,
    bool ProtectLocked = false, IReadOnlyDictionary<string, long>? Keep = null,
    IReadOnlyDictionary<string, string>? Sources = null, IReadOnlyList<WorldSequenceGoalDto>? Sequence = null,
    bool MergeShared = false, IReadOnlyDictionary<string, WorldFarmChoiceDto>? Farming = null, bool GatherPlanting = false,
    bool RepairPastures = false, bool GatherUpkeep = false, string? Technique = null, IReadOnlyList<string>? TrainWith = null,
    TrainingSelection? TrainAt = null, IReadOnlyDictionary<string, string>? Hunting = null, IReadOnlyList<string>? BestLoadout = null,
    bool FightSupplies = true, IReadOnlyList<string>? Enemies = null, bool FastestXp = false, bool QuickPlan = false)
{
    internal IReadOnlyDictionary<string, PlotChoice>? PlotOrders { get; init; }
    internal WorldPrices? Prices { get; init; }
    internal string? RankId { get; init; }
    internal string? OpeningRow { get; init; }
    internal PlanRequestDto RateSettings() => new([], AlwaysBestLoadout: AlwaysBestLoadout, Whitelist: Whitelist, Blacklist: Blacklist, Loadout: Loadout, FightSupplies: FightSupplies)
        { LootEnemies = BestLoadout?.ToHashSet(StringComparer.Ordinal) };
}

/// <summary>A second manual combat goal with its own count, measure and optional restrictions.</summary>
public sealed record WorldEnemyRequestDto(string? Enemy = null, string? Measure = null, int? Count = null,
    int? MinHit = null, string? Style = null, string? Stance = null, IReadOnlyList<string>? Enemies = null);

/// <summary>Combat goal for this run. Count is the amount remaining. Style and stance are display names.</summary>
public sealed record WorldCombatGoalDto(string Measure, double Count, int? MinHit, string? Style, string? Stance, string? TrackingNote,
    IReadOnlyList<ObjectRefDto>? Enemies = null)
{
    internal string? EnemyNames => Enemies is null ? null : string.Join(" or ", Enemies.Select(e => e.Name));
    public int? SearchLimit => Enemies is null ? null : Math.Min(Enemies.Count, WorldFightSearch.Limit(Measure));
}

public sealed record WorldCombatProgressDto(string Measure, double Target, double Done);

/// <summary>A skill a goal can name (calculator key, or a combat skill's key), its level in the save; Combat: trains by fighting.</summary>
public sealed record WorldGoalSkillDto(string Key, string Name, string? Icon, int Level, bool Combat);

/// <summary>A goal after the first (goal mode): a skill (calculator key) to a level, planned from where the one before ends.</summary>
public sealed record WorldThenDto(string Skill, int Level);

/// <summary>Explicit training restrictions on a level goal. Empty rows allow every activity.</summary>
public sealed record WorldLevelChoiceDto(bool FromScratch, IReadOnlyDictionary<string, string> Rows,
    IReadOnlyList<WorldGoalSkillDto>? Group = null, string? Spot = null, bool FastestXp = false)
{
    internal WorldLevelChoiceDto At(WorldSnapshot w) => Group is null ? this : this with
    {
        Group = [.. Group.Select(g => g with
        {
            Level = ExperienceTable.LevelFromXp(w.Xp.GetValueOrDefault(WorldCombat.Entity(g.Key)!).Value, Planner.LevelCap),
        })],
    };

    internal string? GroupName => Group is null ? null : string.Join(" + ", Group.Select(s => s.Name));
}

/// <summary>Saved progress on an ordered plan. Position is one-based. Production goals use their own units.</summary>
public sealed record WorldListProgressDto(int Position, IReadOnlyList<WorldTrackedGoalDto> Goals,
    IReadOnlyDictionary<string, WorldItemSourceDto>? SourceOverrides = null);
public sealed record WorldTrackedGoalDto(string Skill, string SkillName, int Level, int TargetLevel, WorldProductionDto? Production = null,
    IReadOnlyList<int>? SharedFor = null, bool Skipped = false, WorldLevelChoiceDto? LevelChoice = null, string? Note = null,
    WorldCombatProgressDto? Combat = null, double? TargetDrops = null, double? DropsDone = null);

/// <summary>Whole-list comparisons from the same save. A reason explains keeping the original order.</summary>
public sealed record WorldMergeDto(bool Applied, double? OriginalHours, double? GroupedHours, string? Reason);

/// <summary>
/// One list entry with the chosen and default world-model times from the same projected start.
/// A blocked entry explains why the goal is out of reach.
/// </summary>
public sealed record WorldPartDto(string Skill, string SkillName, string? SkillIcon, int FromLevel, int TargetLevel, double StartHours,
    double? Hours, double? BaselineHours, bool Reached, string? OutOfReach, WorldProductionDto? Production = null,
    IReadOnlyList<PlanShoppingDto>? Shopping = null, IReadOnlyList<int>? SharedFor = null,
    WorldLevelChoiceDto? LevelChoice = null, string? Note = null, WorldCombatGoalDto? Combat = null, int? Quantity = null,
    IReadOnlyDictionary<string, WorldItemSourceDto>? Sources = null, WorldGoldDto? Gold = null, SupplyBatchComparison? Batching = null)
{
    public WorldLedgerDto? Ledger { get; init; }
    public IReadOnlyList<WorldAltDto>? BestWays { get; init; }
    public IReadOnlyList<WorldAltDto>? Upgrades { get; init; }
    public WorldConfidenceDto? Confidence { get; init; }
}

/// <summary>A reference goal of advance mode: a skill (calculator key) to a level (fractional: an effective level).</summary>
public sealed record WorldRefGoalDto(string Skill, double Level);

/// <summary>The step to take now: run an activity or buy an upgrade, until <see cref="Until"/> (an event) after <see cref="UntilHours"/>.</summary>
public sealed record WorldNextDto(string Kind, string What, double UntilHours, string Until,
    IReadOnlyList<PlanQuantityDto>? NeededItems = null);

/// <summary>A stretch of the plan: run hours, what runs (or a detour / nothing), the levels, XP per hour, online or away.</summary>
public sealed record WorldStretchDto(double From, double To, string Kind, string? RowId, string? Name, int FromLevel, int ToLevel, double XpPerHour, bool Online,
    WorldLootDto? Loot = null, WorldFightDto? Fight = null, WorldProductionStepDto? Production = null, WorldMealDto? Meal = null,
    int? GoalNumber = null, PlanQuantityDto? Outside = null)
{
    // Keep the fight or hunt through goal-list assembly. The wire format only carries the result.
    public IReadOnlyList<WorldRankCreditDto>? RankCredits { get; init; }
    internal WorldStretch? Encounter { get; init; }
    public string? ActionIcon { get; init; }
    public WorldWorkDto? Work { get; init; }
    public WorldHuntingStockDto? HuntingStock { get; init; }
    public IReadOnlyList<PlanQuantityDto>? Payment { get; init; }
    public IReadOnlyList<PlanQuantityDto>? EquipItems { get; init; }
    public IReadOnlyList<WorldTrainingRateDto>? GroupRates { get; init; }
}

/// <summary>Individual XP earned per hour in one shared training fight.</summary>
public sealed record WorldTrainingRateDto(string Skill, int FromLevel, int ToLevel, double XpPerHour);

/// <summary>Expected auto-eat use in a skill. KeepOne is an unspent bonus requirement.</summary>
public sealed record WorldMealDto(string Skill, ObjectRefDto? Food, double Quantity, string? Risk, bool KeepOne);

public sealed record WorldDungeonDto(ObjectRefDto Area, ObjectRefDto Boss, int Samples, IReadOnlyList<BossDeadline> Deadlines);

public sealed record WorldLossSlotDto(string Slot, ObjectRefDto Item, bool Stack);
public sealed record WorldDeathPenaltyDto(int Slots, bool Protected, IReadOnlyList<WorldLossSlotDto> Items);

public sealed record WorldCombatStockLineDto(ObjectRefDto Item, bool Equip, long Available, long Ready, int Reserve, long? WithRefills, long? PlanStart = null);
public sealed record WorldCombatStockDto(string Enemy, double Chance, int Samples, long? Kills, int Covered,
    int CoveredWithRefills, int Prepared, IReadOnlyList<WorldCombatStockLineDto> Items, IReadOnlyList<PlanQuantityDto> Targets,
    PlanQuantityDto? Drop = null);

public sealed record WorldHuntingStockLineDto(ObjectRefDto Item, long Available, long Ready, double ExpectedUse);
public sealed record WorldHuntingStockDto(string Animal, int Catches, double Chance, double Covered, double Prepared,
    IReadOnlyList<WorldHuntingStockLineDto> Items, IReadOnlyList<PlanQuantityDto> Targets);

/// <summary>One measure or separate credits by goal ID. Kills, XP, supplies and loot cover the same fight.</summary>
public sealed record WorldFightDto(
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    double Progress, double Kills, IReadOnlyList<PlanQuantityDto> Supplies, IReadOnlyList<PlanSkillXpDto> Xp,
    IReadOnlyList<PlanQuantityDto> Drops, OptimizeCandidateDto? Loadout, IReadOnlyDictionary<string, double>? GuildAdvances = null,
    IReadOnlyDictionary<string, double>? CombatAdvances = null, WorldSlayerGainDto? Slayer = null)
{
    public double DirectGp { get; init; }
    public IReadOnlyList<PlanQuantityDto>? FirstAttack { get; init; }
    public int PrayerBaseCost { get; init; }
    public int PrayerActivation { get; init; }
    public WorldDungeonDto? Dungeon { get; init; }
    public double DeathsPerHour { get; init; }
    public WorldDeathPenaltyDto? DeathPenalty { get; init; }
}

/// <summary>One fight stretch for the goal or an input. An explicit drop chance means whole rolls for the target.</summary>
public sealed record WorldLootDto(PlanQuantityDto Target, double Kills, IReadOnlyList<PlanQuantityDto> Supplies,
    IReadOnlyList<PlanSkillXpDto> Xp, IReadOnlyList<PlanQuantityDto> OtherDrops, WorldSlayerGainDto? Slayer = null,
    double? ChancePerKill = null, int? MinStack = null, int? MaxStack = null, double DeathsPerHour = 0)
{
    public double DirectGp { get; init; }
    public IReadOnlyList<PlanQuantityDto>? FirstAttack { get; init; }
    public OptimizeCandidateDto? Loadout { get; init; }
    public WorldDeathPenaltyDto? DeathPenalty { get; init; }
    public int PrayerBaseCost { get; init; }
    public int PrayerActivation { get; init; }
}

/// <summary>Probability of reaching the goal with available supplies, and exposure to deaths on the example route.</summary>
public sealed record WorldLootForecastDto(int Samples, double? ReachedChance, bool Approximate, double? DeathChance);

/// <summary>Why: a choice of the plan that differs from the default route, when, and the hours it saves against not taking it.</summary>
public sealed record WorldChoiceDto(double AtHours, string What, double SavesHours);

/// <summary>Another first move (best ways: activities; next upgrades: shop buys): its time to the goal, against the plan's, or why it is not an option.</summary>
public sealed record WorldAltDto(string Kind, string Id, string Name, double? Hours, double? VsPlanHours, double? DetourHours, string? Reason,
    double? EquipChance = null)
{
    public string? Variant { get; init; }
    public IReadOnlyList<PlanQuantityDto>? Requirements { get; init; }
    public double? SavesHours { get; init; }
    public string? Effect { get; init; }
    public string? SourceKey { get; init; }
}

/// <summary>Chance of being done by a time.</summary>
public sealed record WorldChanceDto(double Hours, double Chance);

/// <summary>What to do on an observable outcome of the first watched activity, and its total probability.</summary>
public sealed record WorldResponseDto(string Activity, string Item, bool Dropped, double ByHours, bool OnReturn, string What, double Chance);

/// <summary>
/// Confidence: the plan's time at the luck level and the median, the chance of being done by a few times, and whether
/// any chance event (a rare drop, a death in a gap) was forked (false: the plan's time is exact).
/// </summary>
public sealed record WorldConfidenceDto(string Luck, string LuckLabel, double AtLuckHours, double MedianHours, IReadOnlyList<WorldChanceDto> Chances, bool Forked)
{
    public IReadOnlyList<WorldResponseDto> Responses { get; init; } = [];
}

/// <summary>An advance-mode reference goal: the skill, the level, hours it needs at today's best rate, and whether it was generated.</summary>
public sealed record WorldRefGoalResultDto(string Skill, string SkillName, string SkillIcon, double Level, double? HoursNow, bool Generated,
    double? SavedHours = null, double? CombatXpPerHour = null, double? CreditedXp = null);

/// <summary>Advance mode, one skill: hours its plan for the horizon saves on the reference goals (and the default route's), its first step.</summary>
public sealed record WorldSkillPlanDto(string Skill, string SkillName, string SkillIcon, double SavedHours, double DefaultSavedHours, string? Next,
    IReadOnlyList<WorldChoiceDto> Why);

public sealed record WorldPlanResultDto(string Mode, string? Skill, string? SkillName, string? SkillIcon, int? FromLevel, int? TargetLevel,
    double? HorizonHours, double? BaselineHours, double? BestHours, double SavedHours, bool Reached, WorldNextDto? Next,
    IReadOnlyList<WorldStretchDto> Stretches, IReadOnlyList<WorldChoiceDto> Why, IReadOnlyList<WorldAltDto> BestWays,
    IReadOnlyList<WorldAltDto> Upgrades, string? OutOfReach, WorldConfidenceDto? Confidence,
    IReadOnlyList<WorldRefGoalResultDto>? ReferenceGoals, IReadOnlyList<WorldSkillPlanDto>? Skills,
    string SnapshotTime, double SearchMs, int Rollouts, bool Tracking, IReadOnlyList<WorldPartDto>? Parts = null, double? Kills = null,
    int? Quantity = null, WorldCombatGoalDto? Combat = null, WorldGuildTaskDto? GuildTask = null, WorldGuildPairDto? GuildPair = null,
    WorldCombatPairDto? CombatPair = null, WorldSlayerPlanDto? Slayer = null, WorldLootForecastDto? LootForecast = null,
    WorldProductionDto? Production = null, IReadOnlyDictionary<string, long>? ReservedBank = null,
    IReadOnlyDictionary<string, WorldItemSourceDto>? Sources = null, IReadOnlyList<PlanShoppingDto>? Shopping = null,
    WorldMergeDto? Merge = null, IReadOnlyList<WorldPassiveDto>? Passive = null,
    IReadOnlyList<PlanQuantityDto>? StockTargets = null, CombatRisk? CombatRisk = null, WorldCombatStockDto? CombatStock = null,
    WorldLevelChoiceDto? LevelChoice = null, WorldGoldDto? Gold = null, CombatTiming? CombatTiming = null)
{
    // A part's FromLevel already includes earlier work. Keep the saved
    // starting level of each requested skill for the whole list as well.
    public IReadOnlyDictionary<string, int>? StartingLevels { get; init; }
    public bool CombatStopped { get; init; }
    public WorldLedgerDto? Ledger { get; init; }
    public Guid? TrackingId { get; init; }
    public SupplyBatchComparison? Batching { get; init; }
}

/// <summary>A finding of a save against the tracked plan (see <see cref="InterruptKind"/>).</summary>
public sealed record WorldInterruptDto(string Kind, double Hours, string What, double? Predicted, double? Observed);

/// <summary>
/// The tracked plan against the saves: the next step, how far ahead (positive) or behind of the plan the player is in
/// hours, the plan's hours left now and as expected from when it was made, the last save's findings, and whether it
/// re-planned (and why, or why the plan stayed).
/// </summary>
public sealed record WorldTrackDto(bool Tracking, string? Skill, string? SkillName, int? TargetLevel, string? Next, string Status, double? AheadHours,
    double? PlanHours, double? ExpectedHours, string? LastSave, IReadOnlyList<WorldInterruptDto> Interrupts, bool Replanned, bool Switched,
    string? Why, int Saves, int DriftEntries, string? DriftLog, double? TargetKills = null, double? KillsDone = null,
    double? TargetDrops = null, double? DropsDone = null)
{
    public Guid? TrackingId { get; init; }
    public WorldRecapDto? Recap { get; init; }
    public WorldRemainingDto? Remaining { get; init; }
    internal Lazy<WorldRemainingDto>? CurrentRoute { get; init; }
    public WorldLevelChoiceDto? LevelChoice { get; init; }
    public WorldGoldDto? Gold { get; init; }
    /// <summary>Present only while this particular checklist line awaits manual confirmation.</summary>
    public Guid? NoteId { get; init; }
    public WorldListProgressDto? LevelList { get; init; }
    public WorldListProgressDto? Sequence { get; init; }
    public IReadOnlyList<PlanShoppingDto>? Shopping { get; init; }
    public IReadOnlyList<WorldPassiveDto>? Passive { get; init; }
    public double? WaitHours { get; init; }
    public IReadOnlyDictionary<string, long>? ReservedBank { get; init; }
    /// <summary>The effective level in an Advance comparison can be partway through a whole level.</summary>
    public double? ReferenceLevel { get; init; }
    /// <summary>Conditional on the latest save. Times start at that save.</summary>
    public IReadOnlyList<WorldResponseDto> Responses { get; init; } = [];
    public double? ReachedChance { get; init; }
    public WorldCombatProgressDto? Combat { get; init; }
    public IReadOnlyList<WorldGuildTaskDto>? GuildTasks { get; init; }
    public WorldNextDto? GuildStep { get; init; }
    public WorldFightDto? GuildFight { get; init; }
    public IReadOnlyList<WorldPairGoalDto>? CombatGoals { get; init; }
    public WorldNextDto? CombatStep { get; init; }
    public WorldFightDto? CombatFight { get; init; }
    public WorldLootDto? CombatLoot { get; init; }
    public CombatRisk? CombatRisk { get; init; }
    public WorldCombatStockDto? CombatStock { get; init; }
    public CombatTiming? CombatTiming { get; init; }
    public WorldSlayerStatusDto? Slayer { get; init; }
    public WorldHuntingStockDto? HuntingStock { get; init; }
    public WorldProductionDto? Production { get; init; }
}

/// <summary>The Planner engine: goal and advance plans as background jobs, and the tracked plan kept in step with the saves.</summary>
internal sealed partial class WorldView
{
    private readonly Lookups lk;
    private readonly SaveWatcher? watcher;
    private readonly CalcView calc;
    private readonly PlannerView planner;
    private readonly WorldCombatTasks tasks;
    private readonly WorldSkillTasks skillTasks;
    private readonly string? driftLog;
    private readonly JobSlot<JobStatusDto<WorldPlanResultDto>> _job = new();
    private readonly Lock _gate = new();
    private TrackedPlan? _tracked;

    private abstract class TrackedPlan(Guid character, DateTime start)
    {
        public GoalList? List { get; init; }
        public Guid Character { get; } = character;
        public IReadOnlyDictionary<string, long>? Reserve { get; init; }
        public IReadOnlyDictionary<string, Flow>? SetAside { get; init; }
        public DateTime Seen { get; set; } = start;
        public WorldSnapshot? PreviousSave { get; set; }
        public bool Observing { get; set; }
        public WorldTrackDto Status { get; set; } = null!;
    }

    // Waiting for a source or a manual step has no simulated activity.
    private sealed class Paused(Guid character, DateTime start) : TrackedPlan(character, start)
    {
        public PendingItem? Pending { get; init; }
        public bool Advancing { get; set; }
    }

    private sealed class Tracked(PlanTracker tracker, WorldPlanRates rates, string skill, int? target, Guid character, DateTime start, double hours)
        : TrackedPlan(character, start)
    {
        public PlanTracker Tracker { get; } = tracker;
        public WorldPlanRates Rates { get; } = rates;
        public string Skill { get; } = skill;
        public int? Target { get; } = target;
        public double? ReferenceLevel { get; init; }
        public DateTime Start { get; } = start;
        public double StartHours { get; } = hours;
        public WorldProductionDto? Production { get; init; }
        public WorldLevelChoiceDto? LevelChoice { get; init; }
        public ProductGoal? Product { get; init; }
        public IReadOnlyList<WorldPairGoalDto>? PairGoals { get; init; }
    }

    public WorldView(Lookups lk, SaveWatcher? watcher, CalcView calc, PlannerView planner, MasteryView mastery, string? driftLog)
    {
        this.lk = lk;
        this.watcher = watcher;
        this.calc = calc;
        this.planner = planner;
        tasks = new WorldCombatTasks(lk, mastery);
        skillTasks = new WorldSkillTasks(lk, calc, mastery);
        this.driftLog = driftLog;
        if (watcher is not null) watcher.Changed += RequestObservation;
    }

    /// <summary>Calculator keys the world model plans (farming and ranching run as lanes, not as an activity).</summary>
    private static List<string> Keys => CalcView.SkillKeys.Select(k => k.Key).Where(k => k is not ("farming" or "ranching")).ToList();

    private static string? EntityOf(string key) => CalcView.SkillKeys.FirstOrDefault(k => k.Key == key).Entity ?? WorldCombat.Entity(key);

    // Fight keys have a Hitpoints entity for the event loop, but aren't valid level goals.
    private static string? LevelEntity(string key) =>
        WorldCombat.IsTarget(key) || WorldCombat.DropOf(key) is not null ? null : EntityOf(key);

    private SaveFile Current => watcher?.Current ?? throw new InvalidOperationException("Load a save to use the Planner.");

    private static IReadOnlyDictionary<string, long>? Reserved(WorldSnapshot world) =>
        world.ReservedBank.Count == 0 ? null : world.ReservedBank;

    /// <summary>Reserve bank copies before adding usable toolbelt and equipment stacks.</summary>
    private WorldSnapshot Now(SaveFile? read = null, bool protectLocked = false, IReadOnlyDictionary<string, long>? keep = null)
    {
        var world = calc.Snapshot(read ?? Current).ReserveStock(protectLocked, keep);
        var bank = world.Bank;
        foreach (var (id, quantity) in WorldSims.EquippedSupplies(lk.Data, world))
            bank = bank.SetItem(id, new Flow(bank.GetValueOrDefault(id).Value + quantity));
        return world with { Bank = bank };
    }

    internal static LuckLevel LuckOf(string? name) => Enum.TryParse<LuckLevel>(name, true, out var l) ? l : Luck.Default;

    /// <summary>The five luck levels in plain words.</summary>
    internal static string LuckLabel(LuckLevel l) => l switch
    {
        LuckLevel.Optimistic => "Half the time (50%)",
        LuckLevel.Practical => "5 times in 6 (84%)",
        LuckLevel.Cautious => "9 times in 10 (90%)",
        LuckLevel.VerySafe => "19 times in 20 (95%)",
        LuckLevel.Paranoid => "99 times in 100 (99%)",
        _ => l.ToString(),
    };

    private static readonly IReadOnlyList<string> UpgradeSkills = Keys;
    private static readonly IReadOnlyList<string> SupplySkills = UpgradeSkills.Where(k => k != "agility").ToArray();

    private SavedSupplies SavedLanes(WorldPlanRates rates, WorldPlanRequestDto req) =>
        new(req.Sources ?? new Dictionary<string, string>(), new WorldFarmRates(lk, calc, rates.GuildProgress), new WorldRanchRates(lk, calc),
            rates.Lists, ItemName, id => lk.NameOf("FarmingPlot", id), req.PlotOrders)
        {
            GatherPlanting = req.GatherPlanting && !req.FreeInputs, RepairPastures = req.RepairPastures,
            GatherUpkeep = req.GatherUpkeep && !req.FreeInputs,
        };

    private SearchOptions Options(WorldPlanRates rates, WorldPlanRequestDto req, TimeSpan budget)
    {
        Func<string, bool>? free = req.FreeInputs ? _ => true :
            rates.Lists.Free.Count > 0 ? rates.Lists.Free.Contains : null;
        return new SearchOptions
        {
            Budget = budget,
            UnitHours = rates.UnitHours,
            Loop = new LoopOptions
            {
                IsFree = free, Techniques = req.Skill == "agility" ? TechniqueEvents.All : TechniqueEvents.GoalOnly,
                HuntingOrders = !req.FreeInputs && rates.Hunting?.GetValueOrDefault("stockForLuck") == "on" ? new(LuckOf(req.Luck)) : null,
                ReplacementHours = rates.ReplacementHours,
                GuildProgress = rates.GuildProgress ??= skillTasks.Progress(tasks),
                // Inputs from the bank: what runs short is gathered by any skill's row (a plan across skills).
                Suppliers = req.FreeInputs ? [] :
                    req.Sources?.Values.Any(v => v.StartsWith("row:agility/", StringComparison.Ordinal)) == true ? UpgradeSkills : SupplySkills,
                CombatSuppliers = !req.FreeInputs && req.CombatSuppliers,
                FightShopping = req.FreeInputs || req.FightSupplies ? null : new(rates.Lists, ItemName),
                Passive = req.Sources?.Values.Any(SavedSupplies.IsSource) == true ? SavedLanes(rates, req) : null,
            },
            Luck = LuckOf(req.Luck),
        };
    }

    private static bool IncludesDrop(WorldPlanRequestDto req, string mode) =>
        mode == "drops" || mode == "sequence" && req.Sequence?.Any(g => g?.Mode == "drops") == true;

    // Normalize once at the job boundary. Preserve the same restrictions on
    // every replay, including the alternatives and later goals of a list.
    internal static PlanLoadoutDto? SearchLoadout(WorldPlanRequestDto req, WorldSkillTaskDto? task = null, bool prayerTask = false)
    {
        if (req.Loadout is not { } settings) return req.FreeInputs ? null : task?.PaidLoadout;
        string mode = req.Mode.ToLowerInvariant();
        bool loot = (req.AlwaysBestLoadout || req.BestLoadout is { Count: > 0 }) &&
            (req.CombatSuppliers || IncludesDrop(req, mode) || task?.CombatItem is not null);
        IEnumerable<string> goals = mode switch
        {
            "goal" => (req.Then ?? []).Select(g => g.Skill).Prepend(req.Skill ?? "").Concat(req.TrainWith ?? []),
            "sequence" => (req.Sequence ?? []).Where(g => g.Mode == "goal").SelectMany(g => (g.TrainWith ?? []).Prepend(g.Skill!)),
            "advance" => (req.Goals ?? []).Select(g => g.Skill),
            "skilltask" when task is { Combat: true, CombatItem: null, EquipItem: null } => [task.Key],
            "slayer" => ["slayer"],
            "task" or "kills" => [],
            "item" or "actions" or "technique" or "skilltask" or "drops" when loot => [],
            _ => throw new InvalidOperationException("Loadout settings need a combat training, fight or Slayer goal."),
        };
        if (!loot && mode is ("goal" or "advance" or "sequence") && !goals.Any(WorldCombat.IsTraining) &&
            !(mode == "sequence" && req.Sequence?.Any(g => g.Mode == "kills") == true))
            throw new InvalidOperationException("Add a combat skill to use loadout settings.");
        var selected = settings.Normalized();
        if (selected.Prayers == "none" && (prayerTask || goals.Contains("prayer")))
            throw new InvalidOperationException("This goal needs active prayers. Allow prayers in the loadout search.");
        return selected;
    }

    private IUpgradeSource UpgradeSources(WorldPlanRates rates, bool forLevels, bool guild, WorldPlanRequestDto? level = null)
    {
        var training = level?.Rows?.ToHashSet(StringComparer.Ordinal);
        // Optional rank and node detours can finish a level by themselves.
        // They obey the same activity choice as direct training at this save.
        bool fastest = level?.FastestXp == true;
        string? FastestStudy(WorldSnapshot w) => Planner.PickFastest(rates.Rows(w, "astrology"), training)?.RowId;
        var tools = new ToolbeltUpgrades(lk.Data);
        var offers = new AnyUpgrades(new ShopUpgrades(lk.Data), tools, new GearUpgrades(lk.Data, tools, forLevels: forLevels, wornCounted: true),
            new AstrologyUpgrades(lk.Data, level?.Skill == "astrology" ? training : null,
                fastest && level?.Skill == "astrology" ? FastestStudy : null),
            guild ? new GuildUpgrades(lk.Data, rates, rates.UnitHours, rates.Lists.Free, training, fastest,
                schedule: level is not null, freeInputs: level?.FreeInputs == true) : new AnyUpgrades());
        return rates.Lists.Banned.Count == 0 ? offers : new AllowedUpgrades(offers, rates.Lists.Banned);
    }

    private sealed class AllowedUpgrades(IUpgradeSource offers, IReadOnlySet<string> excluded) : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string skillEntity) =>
            [.. offers.Available(w, skillEntity).Where(u => !excluded.Overlaps(u.Items.Keys))];
    }

    private WorldPlanRequestDto CheckLists(WorldPlanRequestDto req)
    {
        if (req.BestLoadout is { } enemies)
        {
            var ids = enemies.Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Any(id => string.IsNullOrWhiteSpace(id) || lk.Data.Get("Enemy", id)?.Id != id))
                throw new InvalidOperationException("Choose known enemies for loot gear searches.");
            req = req with { BestLoadout = ids.Length == 0 ? null : ids };
        }
        if (req.Sources is not null)
            req = req with { Sources = req.Sources.Count == 0 ? null : new Dictionary<string, string>(req.Sources, StringComparer.Ordinal) };
        if (req.Keep is not null)
        {
            foreach (var (id, amount) in req.Keep)
                if (string.IsNullOrWhiteSpace(id) || lk.Data.Get("Item", id) is null || amount is < 1 or > int.MaxValue)
                    throw new InvalidOperationException("Choose a known item and a positive whole number up to 2,147,483,647 to keep.");
            req = req with { Keep = new Dictionary<string, long>(req.Keep, StringComparer.Ordinal) };
        }
        if (req.Whitelist is null && req.Blacklist is null) return req;
        string[] Items(IReadOnlyList<string>? list)
        {
            if (list is null) return [];
            var ids = list.Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Any(id => string.IsNullOrWhiteSpace(id) || lk.Data.Get("Item", id) is null))
                throw new InvalidOperationException("An item in the free or excluded list is unknown. Check the item lists.");
            return ids;
        }
        var free = Items(req.Whitelist);
        var excluded = Items(req.Blacklist);
        if (free.Intersect(excluded, StringComparer.Ordinal).Any())
            throw new InvalidOperationException("An item cannot be both free and excluded.");
        return req with { Whitelist = free, Blacklist = excluded };
    }

    public JobStatusDto<WorldPlanResultDto> Start(WorldPlanRequestDto req) => Start(req, Current);

    internal PlannerDiagnostics? Diagnostics { get; init; }

    private JobStatusDto<WorldPlanResultDto> Start(WorldPlanRequestDto req, SaveFile save)
    {
        var run = Diagnostics?.Begin(save, req, source is not null);
        try { return StartCalculation(req, save, run is null ? null : run.Observe); }
        catch (Exception ex)
        {
            run?.Fail(ex.Message);
            throw;
        }
    }

    private JobStatusDto<WorldPlanResultDto> StartCalculation(WorldPlanRequestDto req, SaveFile save,
        Action<JobStatusDto<WorldPlanResultDto>, string?>? observe)
    {
        if (string.IsNullOrWhiteSpace(req.Mode)) throw new InvalidOperationException("Choose a planning mode.");
        req = CheckLists(req) with { Prices = new WorldPrices(planner.Money, calc.Snapshot(save)) };
        var world = Now(save, req.ProtectLocked, req.Keep);
        var skillTask = string.Equals(req.Mode, "skilltask", StringComparison.OrdinalIgnoreCase) ? skillTasks.Resolve(world, req) : null;
        if (skillTask?.Info.PassiveItem is not null) req = PassiveSources(req, save, skillTask.Info);
        if (skillTask?.Info.RanchTask == true && (req.Sources?.Count > 0 || req.Farming?.Count > 0 || req.GatherPlanting || req.GatherUpkeep))
            throw new InvalidOperationException("This task uses the saved herd. Remove the ingredient sources.");
        if (skillTask?.Info.PassiveTraining == true && (req.Sources?.Count > 0 || req.Farming?.Count > 0 || req.GatherPlanting || req.GatherUpkeep))
            throw new InvalidOperationException("This task uses the saved plots or pastures. Remove the ingredient sources.");
        var selected = CheckSources(req, save, out var plots);
        var mode = req.Mode.ToLowerInvariant();
        if (req.FastestXp && mode != "goal") throw new InvalidOperationException("Choose a skill level to rank activities by XP per hour.");
        if (req.Enemies is not null && mode != "kills") throw new InvalidOperationException("Choose an enemy goal for a set of enemies.");
        req = req with { PlotOrders = plots, Farming = mode == "sequence" ? req.Farming : null };
        if (req.BestLoadout is not null && !req.CombatSuppliers && !IncludesDrop(req, mode) && skillTask?.Info.CombatItem is null)
            throw new InvalidOperationException("Choose a combat drop or enable fighting for supplies to search gear for specific enemies.");
        req = req with { Hunting = HuntingChoice(mode, req.Hunting) };
        if (mode == "technique") req = req with { Mode = mode, Skill = req.Skill ?? "agility" };
        else if (req.Technique is not null) throw new InvalidOperationException("Choose a technique goal to train a specific Agility technique.");
        if (mode == "goal")
        {
            ValidateTraining(req.Skill, req.Rows, req.FromScratch, req.TrainWith, req.FastestXp);
            req = req with { Rows = req.Rows?.ToArray(), TrainWith = req.TrainWith?.ToArray(), TrainAt = TrainingChoice(req.Skill, req.TrainAt) };
        }
        else if (req.TrainWith is not null || req.TrainAt is not null) throw new InvalidOperationException("Choose a combat level goal for these training settings.");
        if (mode == "sequence" || mode == "goal" && req.Then is { Count: > 0 })
            return StartSequence(save, world, req, selected, observe);
        if (req.MergeShared) throw new InvalidOperationException("Add a second goal to group shared supplies.");
        if (req.Sequence is not null) throw new InvalidOperationException("Choose sequence mode for a goal list.");
        if (string.Equals(req.Mode, "slayer", StringComparison.OrdinalIgnoreCase)) return StartSlayer(save, world, req, selected, observe);
        if (req.MasterId is not null && skillTask is null) throw new InvalidOperationException("Choose a Slayer goal to select a master.");
        if (skillTask is { Info.Combat: true, Equipment: null } && skillTask is not { Info.Key: "prayer", Work.Measure: GuildMeasure.Level or GuildMeasure.Pet })
            req = req with { CombatSuppliers = false };
        if (skillTask is { Info.Key: "slayer", Equipment: null } slayer && slayer.Info.Progress < slayer.Info.Max)
            return StartSlayer(save, world, req, selected, observe, slayer);
        bool advance = string.Equals(req.Mode, "advance", StringComparison.OrdinalIgnoreCase);
        bool item = string.Equals(req.Mode, "item", StringComparison.OrdinalIgnoreCase);
        bool production = item || mode is "actions" or "technique";
        if (production) ValidateProduction(req, item);
        if (skillTask?.Equipment is { Target: var equip })
        {
            production = item = true;
            req = req with { Item = equip.Item, Quantity = 1, CombatSuppliers = req.CombatSuppliers && !equip.Ready(world) };
        }
        else if (skillTask?.Info.PassiveItem is { } output)
        {
            production = item = true;
            req = req with { Item = output.Id };
        }
        else if (skillTask is { Info.CombatItem: null } named)
        {
            production = named.Work!.Measure is not (GuildMeasure.Level or GuildMeasure.Pet) || named.Info.PassiveTraining;
            req = req with { Skill = named.Info.Key, TargetLevel = named.Work.Measure == GuildMeasure.Level ? (int)named.Info.Max : null };
            if (named.Study is not null || named.Info.RanchTask || named.Info.PassiveTraining)
                req = req with { CombatSuppliers = false, FreeInputs = false };
        }
        var pair = req.SecondTaskId is null && req.SecondFight is null ? null : tasks.ResolvePair(world, req);
        (WorldGoal.Combat Goal, WorldGuildTaskDto Info)? task = pair is null && string.Equals(req.Mode, "task", StringComparison.OrdinalIgnoreCase)
            ? tasks.Resolve(world, req) : null;
        var fight = task?.Goal ?? (pair is null && string.Equals(req.Mode, "kills", StringComparison.OrdinalIgnoreCase)
            ? new WorldGoal.Combat(EnemyTarget(lk.Data, req)) : null);
        bool manualDrop = string.Equals(req.Mode, "drops", StringComparison.OrdinalIgnoreCase);
        bool drops = manualDrop || skillTask?.Info.CombatItem is not null;
        if (manualDrop) ValidateDrop(req, selected);
        else if (skillTask?.Info.CombatItem is { } loot) ValidateDropSource(loot.Id, selected);
        if (!advance && !production && fight is null && pair is null && !drops && (req.Skill is null || LevelEntity(req.Skill) is null))
            throw new InvalidOperationException($"Unknown skill \"{req.Skill}\".");
        if (advance)
        {
            if (req.Hours is not > 0 || !double.IsFinite(req.Hours.Value)) throw new InvalidOperationException("Choose a positive number of hours.");
            if (req.Goals is { Count: 0 }) throw new InvalidOperationException("Add a reference goal or return to the generated set.");
            if (req.Goals?.Any(g => g is null || string.IsNullOrWhiteSpace(g.Skill) || LevelEntity(g.Skill) is null ||
                g.Skill is "agility" or "farming" or "ranching" || !double.IsFinite(g.Level) || g.Level is < 1 or > Planner.LevelCap) == true)
                throw new InvalidOperationException($"Choose a reference skill from the list and a level between 1 and {Planner.LevelCap}.");
            if (req.Goals?.All(g => WorldCombat.IsTraining(g.Skill) && g.Skill != "prayer") == true)
                req = req with { CombatSuppliers = false };
        }
        req = req with { Loadout = SearchLoadout(req, skillTask?.Info, fight?.Target.MinPrayerCost > 0
            || pair?.Goal.Tasks.Any(t => t.Target.MinPrayerCost > 0) == true) };
        var job = _job.Start(new JobStatusDto<WorldPlanResultDto>("", "starting", 0, 3, 0, 0, false, null, null), (job, cancel, report) =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            JobStatusDto<WorldPlanResultDto> Finish(WorldPlanResultDto plan) => new("", "done", 3, 3, 1, 0, true, null,
                Identify(plan, cancel) with { SearchMs = clock.Elapsed.TotalMilliseconds, ReservedBank = Reserved(world), Sources = selected });
            if (skillTask is { } finishedSkill && finishedSkill.Info.Progress >= finishedSkill.Info.Max)
                return Finish(NoTaskRun(world, finishedSkill, true, "Guild task already complete"));
            if (skillTask is { Info.Unavailable: { } blocked })
                return Finish(NoTaskRun(world, skillTask, false, blocked));
            if (skillTask?.Info.PassiveItem is { } passive &&
                selected?.GetValueOrDefault(passive.Id) is { Available: false, Reason: { } setup })
                return Finish(NoTaskRun(world, skillTask, false, setup));
            if (pair is not null)
                return Finish(PlanPair(save, world, req, pair, report, cancel));
            if (task is { } finished && finished.Goal.Target.Need <= 0)
            {
                // A named task can be complete by the time it is run again. Leave any active tracker in place.
                var done = new WorldPlanResultDto("task", WorldCombat.TaskPrefix + finished.Info.Id, tasks.Name(finished.Info.Id),
                    finished.Info.Skill.Icon, null, null, null, 0, 0, 0, true, new WorldNextDto("done", "Guild task already complete", 0, ""),
                    [], [], [], [], null, null, null, null, world.Time.ToString("o"), clock.Elapsed.TotalMilliseconds, 0, false,
                    Combat: Describe(lk, finished.Goal), GuildTask: finished.Info);
                return Finish(done);
            }
            if (req.Technique is not null && CompletedTechnique(world, req) is { } doneTechnique)
                return Finish(doneTechnique);
            if (item && skillTask is null && !req.FromScratch && world.OwnedStock(req.Item!) >= req.Quantity!.Value)
                return Finish(NoItemRun(world, req, true, [], "You already have enough."));
            var rates = new WorldPlanRates(planner, req.RateSettings(),
                combatResupply: fight is not null && !req.FreeInputs,
                preferredBait: skillTask?.Work?.Measure == GuildMeasure.Bait, trainingAt: req.TrainAt) { Sources = req.Sources, Hunting = req.Hunting, Prices = req.Prices };
            rates.Training.Cancellation = cancel;
            rates.LootProgress = (phase, done, total) => report(new("", phase == "fighting" ? phase : "loot-gear", done, total, 0, 0, false, null, null));
            if (fight is null && !drops && !production)
            {
                rates.OnSave(world);
                rates.Training.FreeInputs = req.FreeInputs;
                rates.Training.Progress = (entity, phase, done, total) =>
                    report(new("", "training-" + phase, done, total, 0, 0, false, null, null, TrainingSkill: Skills.Name(entity)));
            }
            if (fight is not null)
                rates.PrepareTask(world, fight.Target, (phase, done, total) => report(new("", phase, done, total, 0, 0, false, null, null)), cancel);
            var shop = UpgradeSources(rates, forLevels: fight is null && !drops, guild: skillTask is null || item || !production,
                level: mode == "goal" ? req : null);
            report(new("", "searching", 0, 3, 0, 0, false, null, null));
            if (advance) return Finish(Advance(save, world, rates, shop, req, cancel));
            var plan = fight is not null || drops ? CombatGoal(world, rates, shop, req, fight, task?.Info, skillTask, report, cancel)
                : production ? Production(save, world, rates, shop, req, item, report, cancel, skillTask)
                : Goal(world, rates, shop, req, report, cancel, skillTask);
            return Finish(CheckRoute(plan.Result, world, LuckOf(req.Luck), cancel, () => Activate(save, plan, cancel)));
        }, observe: observe);
        return job.Status();
    }

    public JobStatusDto<WorldPlanResultDto>? Status(string id) => _job.Get(id) is { } job ? job.Status() : null;

    public bool Cancel(string id) => _job.Cancel(id);

    private SearchOptions GoalOptions(SearchOptions options, WorldSnapshot w, WorldPlanRates rates, IUpgradeSource shop, string key, WorldGoal goal)
    {
        // Even with unlimited action inputs, an upgrade can require
        // regular supplies or Agility Marks for the shop.
        bool gather = !WorldCombat.IsTraining(key);
        // Recipe XP arrives on completion. Stopping partway through a sword
        // leaves both its inputs and XP in the wrong state for the next goal.
        bool crafts = goal is WorldGoal.Xp { Work: null } &&
            calc.SourceType(key) is "ArtisanRecipe" or "HerbloreRecipe" or "CookingRecipe" or "FiremakingRecipe";
        options = options with { Loop = options.Loop with
        {
            WholeActions = options.Loop.WholeActions || crafts || key == "hunting" && (rates.CompareTraps || options.Loop.HuntingOrders is not null),
            EquipmentSuppliers = gather ? UpgradeSkills : null,
            Techniques = key == "agility" ? TechniqueEvents.All : TechniqueEvents.GoalOnly,
        } };
        // Level plans only display and follow the run at their chosen luck.
        // Keep full histories for adaptive choices and fixed-time windows.
        var fork = new ForkOptions
        {
            Cancellation = options.Fork.Cancellation,
            SupplyExample = gather && goal is WorldGoal.Xp ? options.Luck : null,
            // Gear searches and passive lanes have their own mutable state.
            SupplyWorkers = gather && goal is WorldGoal.Xp && options.Loop.CombatSuppliers && !rates.SearchLoot &&
                options.Loop.Passive is null && options.Loop.Lanes.Count == 0 ? Math.Clamp(Environment.ProcessorCount - 1, 1, 4) : 1,
        };
        if (WorldSims.EntityOf(key) is not { } entity) return options with
        {
            Odds = gather ? options.Odds ?? new SimOdds(lk.Data) : null,
            Fork = fork,
        };
        var watch = ForkOptions.UpgradeDrops(w, goal.Rows(rates, w, key), shop.Available(w, entity));
        return options with
        {
            Odds = options.Odds ?? new SimOdds(lk.Data),
            Fork = fork with { Watch = watch, WatchOnce = true },
        };
    }

    // Several level or rate changes may split one opportunity into adjacent windows. Sum the
    // probabilities of the leaves that give the same advice, without counting later decisions twice.
    internal IReadOnlyList<WorldResponseDto> Responses(BranchTree tree)
    {
        // The outcome can still happen on paths that miss the goal by the deadline.
        var outcomes = tree.Leaves.Where(l => l.Decisions.Count > 0).ToList();
        if (!outcomes.Any(l => l.Decisions[0].Changed)) return [];
        return outcomes.Select(l =>
        {
            var d = l.Decisions[0];
            var window = d.Windows.LastOrDefault(w => w.Dropped is not null) ?? d.Windows[^1];
            string item = window.Dropped is { } id ? ItemName(id) : string.Join(" or ", window.Items.Select(ItemName));
            double by = d.OnReturn || window.Dropped is null ? d.Hours : window.Until;
            string? next = d.Next?.Name;
            string what = d.Step switch
            {
                SearchStep.Default => next is null ? "continue the plan" : $"run {next}",
                SearchStep.Buy when next is not null => $"{HorizonSearch.Describe(d.Step)}, then run {next}",
                _ => HorizonSearch.Describe(d.Step),
            };
            return new WorldResponseDto(window.Name, item, window.Dropped is not null, double.IsFinite(by) ? by : d.Hours,
                d.OnReturn, what, l.Probability);
        }).GroupBy(r => (r.Activity, r.Item, r.Dropped, r.OnReturn, r.What))
            .Select(g => g.First() with { ByHours = g.Max(r => r.ByHours), Chance = g.Sum(r => r.Chance) })
            .OrderByDescending(r => r.Chance).ToList();
    }

    // The old Planner stores these same calculator options under options.hunting.
    // Accept only choices the Hunting calculator offers. An invalid trap would
    // otherwise silently fall back to a different item in the bank.
    private IReadOnlyDictionary<string, string>? HuntingChoice(string mode, IReadOnlyDictionary<string, string>? options)
    {
        if (options is not { Count: > 0 }) return null;
        if (mode is not ("goal" or "actions" or "item" or "technique"))
            throw new InvalidOperationException("Set up Hunting on an individual level, activity, item or technique goal.");
        var copy = new Dictionary<string, string>(options, StringComparer.Ordinal);
        foreach (var (key, value) in copy)
        {
            if (key is "bait" or "trapless" or "compareTraps" or "stockForLuck" && value == "on") continue;
            if (key.StartsWith("trap:", StringComparison.Ordinal) && lk.Data.Get("HuntingTrapType", key[5..]) is { } type &&
                type.Id == key[5..] && Hunting.TrapsOfType(lk.Data, type.Id).Any(t => t.Id == value)) continue;
            throw new InvalidOperationException("Choose a valid trap for each type or enable trap comparison, extra stock, trapless mode or preferred bait.");
        }
        return copy;
    }

    private static void ValidateTraining(string? key, IReadOnlyList<string>? rows, bool scratch, IReadOnlyList<string>? trainWith, bool fastestXp)
    {
        if (trainWith is not null && (key is null || !WorldCombat.IsTraining(key) || trainWith.Count == 0 ||
            trainWith.Any(k => !WorldCombat.IsTraining(k)) || trainWith.Prepend(key).Distinct().Count() != trainWith.Count + 1))
            throw new InvalidOperationException("Choose distinct combat skills for a shared level target.");
        if (fastestXp && (key is null || !Keys.Contains(key)))
            throw new InvalidOperationException("Choose a non-combat level to rank training activities by XP per hour.");
        if (rows is null && !scratch) return;
        if (key is null || !Keys.Contains(key))
            throw new InvalidOperationException("Choose a non-combat skill to select activities or set aside starting stock.");
        if (rows is not null && (rows.Count == 0 || rows.Any(string.IsNullOrWhiteSpace)))
            throw new InvalidOperationException("Choose at least one training activity or allow all activities.");
    }

    // Freeze the identifiers before starting a job. Only the local fight
    // simulator may supply XP, kill rates, costs or loot for a chosen setup.
    private static TrainingSelection? TrainingChoice(string? key, TrainingSelection? spot)
    {
        if (spot is null) return null;
        static bool Missing(string? s) => string.IsNullOrWhiteSpace(s);
        if (key is null || !WorldCombat.IsTraining(key) || Missing(spot.Enemy) || Missing(spot.Stance) ||
            spot.Equipment is null || spot.Toolbelt is null || spot.Prayers is null ||
            spot.Equipment.Concat(spot.Toolbelt).Any(p => Missing(p.Key) || Missing(p.Value)) ||
            spot.Prayers.Any(Missing) || spot.Spell is not null && Missing(spot.Spell) || spot.Imbuement is not null && Missing(spot.Imbuement))
            throw new InvalidOperationException("Select an enemy and a complete setup in Combat Training for this level.");
        return spot with
        {
            Equipment = new Dictionary<string, string>(spot.Equipment, StringComparer.Ordinal),
            Toolbelt = new Dictionary<string, string>(spot.Toolbelt, StringComparer.Ordinal),
            Prayers = spot.Prayers.ToArray(),
        };
    }

    private string TrainingName(TrainingSelection spot)
    {
        string? Item(string slot) => spot.Equipment.TryGetValue(slot, out var item) ? ItemName(item) : null;
        return string.Join(" · ", new[] { lk.NameOf("Enemy", spot.Enemy), lk.NameOf("AttackStance", spot.Stance),
            spot.Spell is null ? null : lk.NameOf("MagicSpell", spot.Spell), Item("MelvorBase:Weapon") ?? "Unarmed",
            Item("MelvorBase:Ammo") }.OfType<string>());
    }

    private string TrainingBlock(TrainingSelection spot, string key, WorldGoal goal, WorldRun run, WorldPlanRates rates, LoopOptions options)
    {
        var end = run.End;
        IReadOnlyList<string> pending = goal is CombatLevelSet group ? group.Pending(end) : [WorldCombat.Entity(key)!];
        if (pending.Contains(TrainingObjective.Slayer) && !end.SlayerTasks.Values.Any(t => t.EnemyId == spot.Enemy && t.Progress < t.Length))
            return $"No remaining Slayer assignment for {lk.NameOf("Enemy", spot.Enemy)}. Choose an assigned enemy or use Slayer for future assignments.";
        if (!new TrainingObjective(pending).Allows(lk.Data, spot.Stance))
        {
            var trained = TrainingObjective.StanceGains(lk.Data, spot.Stance);
            var missingXp = new TrainingObjective(pending).StanceSkills.Except(trained).Select(Skills.Name);
            return $"{lk.NameOf("AttackStance", spot.Stance)} cannot train {string.Join(" and ", missingXp)}. Choose a different stance or allow a search.";
        }
        if (pending.Contains(TrainingObjective.Prayer) && spot.Prayers.Count == 0)
            return "This setup has no active prayers. Choose a fight with prayers or allow a search.";

        string stop = run.Hours > 0 ? $"Stopped after {Fmt(run.Hours)}" : "Cannot start";
        string why = $"{stop} with {TrainingName(spot)}.";
        var rows = goal.Rows(rates, end, key);
        if (rows.Count > 0) return $"{why} {Missing(rows, run, rates, options.IsFree, whole: options.WholeActions, passive: options.Passive)}";
        var items = spot.Equipment.Values.Concat(spot.Toolbelt.Values).ToArray();
        if (items.FirstOrDefault(rates.Lists.Banned.Contains) is { } excluded)
            return $"{why} {ItemName(excluded)} is excluded by the item lists.";
        var tpl = rates.Training.Prepare(end, TrainingObjective.Hitpoints).Input.Template;
        var missing = items.GroupBy(id => id).FirstOrDefault(g => tpl.Copies?.GetValueOrDefault(g.Key) < g.Count());
        if (missing is not null)
            return $"{why} Need {missing.Count()} × {ItemName(missing.Key)} available. Check protected stock.";
        return $"{why} Check enemy access, unlocked slots, equipment, spells and item lists, or allow a search.";
    }

    private WorldLevelChoiceDto? LevelChoice(WorldPlanRequestDto req, WorldSnapshot w, WorldPlanRates rates)
    {
        string? spot = req.TrainAt is { } fixedSpot ? TrainingName(fixedSpot) : null;
        if (req.TrainWith is { } others)
            return new(false, new Dictionary<string, string>(), others.Prepend(req.Skill!).Select(key =>
            {
                string entity = WorldCombat.Entity(key)!;
                int level = ExperienceTable.LevelFromXp(Value(w.Xp, entity), Planner.LevelCap);
                return new WorldGoalSkillDto(key, Skills.Name(entity), Skills.Icon(entity), level, true);
            }).ToArray(), spot);
        if (spot is not null) return new(false, new Dictionary<string, string>(), Spot: spot);
        if (req.Rows is null) return req.FromScratch || req.FastestXp
            ? new(req.FromScratch, new Dictionary<string, string>(), FastestXp: req.FastestXp) : null;
        var ids = req.Rows.ToHashSet(StringComparer.Ordinal);
        // A locked or excluded activity is a valid choice. Explain why the
        // route is blocked instead of dropping the restriction or changing it.
        var names = rates.SavedRates.Rows(w, req.Skill!).Where(r => ids.Contains(r.RowId))
            .DistinctBy(r => r.RowId).ToDictionary(r => r.RowId, r => r.Name, StringComparer.Ordinal);
        if (names.Count != ids.Count)
            throw new InvalidOperationException($"One or more training activities are missing from {Skills.Name(EntityOf(req.Skill!)!)}. Choose again.");
        return new(req.FromScratch, names, FastestXp: req.FastestXp);
    }

    // Sampled policies share the upgrade sources, which lazily fill
    // per-skill tables. Finish enumerating the offers under the same lock.
    private sealed class SharedOffers(IUpgradeSource source) : IUpgradeSource
    {
        private readonly Lock _gate = new();

        public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string entity)
        {
            lock (_gate) return source.Available(world, entity);
        }

        public IEnumerable<string> Ids(WorldSnapshot world, string entity)
        {
            lock (_gate) return source.Ids(world, entity).ToArray();
        }
    }

    private PlannedGoal Goal(WorldSnapshot world, WorldPlanRates rates, IUpgradeSource shop, WorldPlanRequestDto req,
        Action<JobStatusDto<WorldPlanResultDto>> report, CancellationToken cancel, SkillTask? task = null)
    {
        string key = req.Skill!;
        string entity = EntityOf(key)!;
        if (task is null && req.FromScratch)
            rates.SetAside = new(world, Available(world, world.Bank));
        var choice = task is null ? LevelChoice(req, world, rates) : null;
        int from = choice?.Group?.Min(g => g.Level) ?? ExperienceTable.LevelFromXp(Value(world.Xp, entity), Planner.LevelCap);
        var luck = LuckOf(req.Luck);
        int? target = task?.Work?.Pet is null ? Math.Clamp(req.TargetLevel ?? from + 1, 1, Planner.LevelCap) : null;
        var held = choice?.FromScratch == true ? world.Bank : null;
        world = rates.SetAside?.Supplies ?? world;
        WorldGoal goal = task is not null ? task.Goal(world, luck: luck)
            : choice?.Group is { } group ? new CombatLevelSet([.. group.Select(g => WorldCombat.Entity(g.Key)!)], ExperienceTable.XpForLevel(target!.Value))
            : new WorldGoal.Xp(entity, ExperienceTable.XpForLevel(target!.Value))
                { RowIds = req.Rows?.ToHashSet(StringComparer.Ordinal), FastestXp = req.FastestXp };
        var opts = GoalOptions(Options(rates, req, TimeSpan.FromSeconds(4)), world, rates, shop, key, goal);
        if (opts.Fork.SupplyWorkers > 1) shop = new SharedOffers(shop);
        opts = opts with { Fork = opts.Fork with { Cancellation = cancel } };
        var policy = new RunnablePolicy(opts.Loop.IsFree, opts.MinGainHours);
        bool training = WorldCombat.IsTraining(key);
        bool complete = target <= from;
        if (!complete && !training && goal is WorldGoal.Xp levelGoal)
            opts = HorizonSearch.CompareSupplyOrders(world, rates, key, levelGoal, policy, opts);
        var empty = new WorldRun(world, world, [], [], true, 0);
        var s = complete ? new SearchResult(empty, empty, [], [], 0, 0, 0, 0, TimeSpan.Zero, false)
            : HorizonSearch.Solve(world, rates, shop, key, goal, policy, opts);
        cancel.ThrowIfCancellationRequested();
        report(new("", "alternatives", 1, 3, 1 / 3.0, 0, false, null, null));
        // A list's Slayer leg can spend all known tasks in different orders. Keep its
        // alternative openings to the beam width. Standalone Slayer uses the master search.
        var alts = complete ? [] : HorizonSearch.Alternatives(world, rates, shop, key, goal, policy, opts,
            topRows: entity == TrainingObjective.Slayer || req.TrainWith?.Contains("slayer") == true ? opts.TopRows : 12,
            openingRow: req.OpeningRow);
        int tried = s.Evaluated;
        if (!complete && training)
        {
            tried += alts.Count(a => double.IsFinite(a.Hours));
            alts = WithGear(alts, goal.Rows(rates, world, key));
        }
        var opening = complete ? null : req.OpeningRow;
        if (opts.Odds is null && opening is null) s = HorizonSearch.IncludeAlternatives(s, alts, training ? opts.MinGainHours : 0);
        else
            (s, alts) = HorizonSearch.CompareLoot(s, alts, world, rates, shop, key, goal, policy, opts, opening);
        cancel.ThrowIfCancellationRequested();
        report(new("", "confidence", 2, 3, 2 / 3.0, 0, false, null, null));

        var originalRollouts = s.Evaluated;
        // A selected comparison must keep its quoted supply schedule as well as its activity.
        if (opening is null) (s, opts) = SupplyBatches.Compare(s, world, rates, shop, key, goal, policy, opts);
        tried += s.Evaluated - originalRollouts;
        var timeline = s.Timeline;
        bool reached = double.IsFinite(s.BestScore);
        double best = reached ? s.BestScore : double.NaN;
        var confidence = reached ? Confidence(s.Tree, luck, best) : null;

        string? outOfReach = null;
        if (target <= from) outOfReach = goal is CombatLevelSet ? "All selected skills already reached the target." : $"Already level {from}.";
        else if (s.Tree is { LootIncomplete: true }) outOfReach = LootLimit;
        else if (!reached && s.Tree is { ReachedChance: > 0 } partial)
            outOfReach = $"This plan reaches the goal {partial.ReachedChance:P0} of the time, below the selected {luck.Quantile():P0}.";
        else if (!reached && req.TrainAt is { } chosen)
            outOfReach = TrainingBlock(chosen, key, goal, s.Best, rates, opts.Loop);
        else if (!reached && goal is CombatLevelSet levels)
        {
            var pending = levels.Pending(s.Best.End);
            double slayerGap = levels.Total - Value(s.Best.End.Xp, TrainingObjective.Slayer);
            outOfReach = pending.Contains(TrainingObjective.Slayer) && OutOfAssignments(s.Best.End)
                ? $"The known assignments run out about {Math.Max(1, slayerGap):N0} Slayer XP short of level {target}. Choose Slayer and a master to plan future assignments."
                : $"No available fight finishes {string.Join(", ", pending.Select(Skills.Name))}. Check equipment and supplies.";
        }
        else if (!reached && target is { } levelTarget && AssignmentLimit(entity, levelTarget, s.Best) is { } limit) outOfReach = limit;
        else if (!reached && task is not null)
        {
            var end = s.Best.End;
            int level = ExperienceTable.LevelFromXp(Value(end.Xp, entity), Planner.LevelCap);
            string at = target is null ? $"{Math.Max(0, Value(end.Xp, entity) - Value(world.Xp, entity)):N0} extra {Skills.Name(entity)} XP" : $"level {level}";
            outOfReach = $"Stopped at {at} after {Fmt(s.Best.Hours)}. {Missing(rates.Rows(end, key), s.Best, rates, opts.Loop.IsFree, whole: false, passive: opts.Loop.Passive)}";
        }
        else if (!reached && goal is WorldGoal.Xp xp && (xp.RowIds is not null || xp.FastestXp ||
            s.Best.Events.LastOrDefault()?.Event is Stuck { UnavailableIngredients.Count: > 0 }))
        {
            var end = s.Best.End;
            var rows = goal.Rows(rates, end, key);
            var choices = xp.Choices(rows);
            outOfReach = rows.Count == 0 ? "Every chosen activity uses or produces an excluded item. Check the item lists."
                : rows.All(r => !r.Unlocked) ? Locked(rows.MinBy(r => r.LevelRequired)!)
                : rows.All(r => !r.Unlocked || r.XpPerHour <= 0) ? "No available chosen activity gives XP."
                : Missing(choices, s.Best, rates, opts.Loop.IsFree, whole: opts.Loop.WholeActions, passive: opts.Loop.Passive,
                    suggestCombat: (xp.FastestXp || opts.Loop.WholeActions) && !req.FreeInputs && !req.CombatSuppliers);
            if (s.Best.Hours > 0 && opts.Loop.WholeActions)
                outOfReach = $"Stopped at level {ExperienceTable.LevelFromXp(Value(end.Xp, entity), Planner.LevelCap)} after {Fmt(s.Best.Hours)}. {outOfReach}";
            if (xp.FastestXp && choices.Count > 0)
            {
                outOfReach = $"Rank by XP/h selected {choices[0].Name}. {outOfReach}";
                if (rows.Count(r => r.Unlocked && r.XpPerHour > 0) > 1)
                    outOfReach += " Turn off Rank by XP/h to compare total time.";
            }
        }
        else if (!reached)
            outOfReach = s.Best.Events.Select(e => e.Event).OfType<Stuck>().LastOrDefault() is { } stuck
                ? $"Nothing gets there from what you have: {stuck.Why} at {Fmt(s.Best.Hours)} (level {ExperienceTable.LevelFromXp(Value(s.Best.End.Xp, entity), Planner.LevelCap)})."
                : "Nothing gets there.";

        bool incomplete = s.Tree is { LootIncomplete: true };
        var info = task is null ? null : TaskInfo(task, luck, req.Loadout);
        var detail = LevelMaterials(timeline, goal);
        var result = new WorldPlanResultDto(task is null ? "goal" : "skilltask", key, choice?.GroupName ?? Skills.Name(entity), Skills.Icon(entity), from, target, null,
            double.IsFinite(s.BaselineScore) ? s.BaselineScore : null, reached ? best : null, reached && double.IsFinite(s.BaselineScore) ? s.SavedHours : 0, reached,
            incomplete ? null : NextOf(timeline, key, production: detail, pet: task?.Info.Pet?.Name),
            incomplete ? [] : Stretches(timeline, key, production: goal), incomplete ? [] : Why(s.Choices),
            Alts(alts, best, "row"), Alts(alts, best, "buy", s.Choices), outOfReach, confidence, null, null,
            world.Time.ToString("o"), 0, tried, false, LootForecast: LootOutlook(s), Production: info, LevelChoice: choice,
            Shopping: incomplete ? null : Shopping(timeline, rates), Passive: incomplete ? null : Passive(timeline, rates),
            Gold: incomplete ? null : rates.Gold(timeline)) { Batching = s.Batching, Ledger = incomplete ? null : Ledger(timeline, held) };
        if (result.Confidence is { Forked: false } && result.Stretches.Any(x => x.Loot is not null || x.Fight is not null))
            result = result with { Confidence = null };
        return new(result, complete ? null : new GoalPath(world, rates, shop, key, goal, target, policy, opts, s, held));
    }

    private static WorldGoal? LevelMaterials(WorldRun timeline, WorldGoal goal) =>
        goal.Work is not null || timeline.Stretches.Any(s => s.ForUpgrade is not null)
            || timeline.Events.Any(e => e.Event is Converted { Costs: not null }) ? goal : null;

    private static bool OutOfAssignments(WorldSnapshot world) =>
        world.SlayerTasks.Values.All(t => t.EnemyId is null || t.Progress >= t.Length);

    private static string? AssignmentLimit(string entity, int target, WorldRun run) =>
        entity == TrainingObjective.Slayer && OutOfAssignments(run.End)
            ? $"The known assignments run out before level {target}. Choose Slayer and a master to plan future assignments."
            : null;

    private void ValidateDrop(WorldPlanRequestDto req, IReadOnlyDictionary<string, WorldItemSourceDto>? selected)
    {
        if (req.Item is null || !planner.CombatDropItems.Contains(req.Item))
            throw new InvalidOperationException($"Unknown combat drop \"{req.Item}\".");
        if (req.Quantity is not >= 1)
            throw new InvalidOperationException("A combat drop goal needs a positive quantity.");
        ValidateDropSource(req.Item, selected);
    }

    private void ValidateDropSource(string item, IReadOnlyDictionary<string, WorldItemSourceDto>? selected)
    {
        if (selected?.GetValueOrDefault(item) is { Kind: not "enemy" })
            throw new InvalidOperationException($"Choose an enemy as the source for {ItemName(item)} or remove the choice to compare all enemies.");
    }

    /// <summary>Validate before starting a job so a bad request cannot displace a running search.</summary>
    internal static CombatTarget EnemyTarget(GameData data, WorldPlanRequestDto req)
    {
        var enemies = new SortedSet<string>(StringComparer.Ordinal);
        void Add(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || data.Get("Enemy", id) is not { } enemy)
                throw new InvalidOperationException($"Unknown enemy \"{id}\".");
            enemies.Add(enemy.Id);
        }
        if (req.Enemy is { } one) Add(one);
        if (req.Enemies is not null)
            foreach (var id in req.Enemies) Add(id);
        if (enemies.Count == 0) throw new InvalidOperationException("Choose at least one enemy.");
        string measure = req.Measure ?? "kills";
        if (measure is not ("kills" or "damage" or "hits" or "evades"))
            throw new InvalidOperationException("Choose kills, damage, hits or evades.");
        // Existing named plans sent only Kills. Keep reading them without treating a kill count as another unit.
        double count = req.Count ?? (measure == "kills" ? Math.Floor(req.Kills ?? 0) : 0);
        if (!(count is >= 1 and <= int.MaxValue))
            throw new InvalidOperationException("A combat goal needs a positive count.");
        if (measure == "hits" && req.MinHit is not >= 1)
            throw new InvalidOperationException("A hit goal needs a positive minimum hit.");
        if (measure != "hits" && req.MinHit is not null)
            throw new InvalidOperationException("Only a hit goal can have a minimum hit.");
        if (req.Style is { } style && data.Get("CombatStyle", style) is null)
            throw new InvalidOperationException($"Unknown combat style \"{style}\".");
        if (req.Stance is { } stance)
        {
            var st = data.Get("AttackStance", stance) ?? throw new InvalidOperationException($"Unknown attack stance \"{stance}\".");
            if (req.Style is not null && st.Json.GetProperty("CombatStyle").GetString() != req.Style)
                throw new InvalidOperationException("Choose a stance that belongs to the selected combat style.");
        }
        return new CombatTarget(string.Join(",", enemies), count, measure, enemies, req.Style, req.Stance, req.MinHit);
    }

    private static string EnemyKey(CombatTarget target) =>
        (target.Enemies.Count == 1 ? WorldCombat.EnemyPrefix : WorldCombat.EnemiesPrefix) + target.GoalId;

    internal static WorldCombatGoalDto Describe(Lookups lk, WorldGoal.Combat goal)
    {
        var t = goal.Target;
        string? note = goal.GuildTask is not null || WorldCombat.Counter(t) is not null ? null : t.MinHit is not null
            ? "Estimate only. The save has no per-enemy count of hits at or above a damage threshold."
            : "Estimate only. The save does not break down enemy totals by player style or stance.";
        return new WorldCombatGoalDto(t.Measure, t.Need, t.MinHit,
            t.Style is null ? null : lk.NameOf("CombatStyle", t.Style),
            t.Stance is null ? null : lk.NameOf("AttackStance", t.Stance), note,
            goal.GuildTask is null && t.Enemies.Count > 1 ? [.. t.Enemies.Order(StringComparer.Ordinal).Select(id =>
                lk.Ref("Enemy", id) with { Icon = lk.Data.Get("Enemy", id)?.Icon })] : null);
    }

    private const string LootLimit = "The loot forecast reached its time or event limit. Choose a smaller target.";

    private WorldConfidenceDto Confidence(BranchTree? tree, LuckLevel luck, double best) => tree is null
        ? new(luck.ToString(), LuckLabel(luck), best, best, [new WorldChanceDto(best, 1)], false)
        : new(luck.ToString(), LuckLabel(luck), best, tree.HoursAt(0.5),
            [.. new[] { 1.0, 1.1, 1.25, 1.5 }.Select(f => new WorldChanceDto(best * f, tree.ChanceBy(best * f)))], tree.Forks > 0)
            { Responses = Responses(tree) };

    private WorldCombatStockDto? StockForFight(WorldSnapshot world, WorldStretch step, LuckLevel luck, CancellationToken cancel,
        (CombatTiming Timing, CombatStock? Stock)? loot)
    {
        var check = loot is { } replay ? replay.Stock : CombatStock.Measure(world.CurrentHitpoints, step, luck, cancel);
        if (step.EnemyId is not { } id || check is null) return null;
        var items = check.Items.Select(x =>
        {
            long before = Math.Max(0, (long)Math.Floor(world.Stock(x.Item) + 1e-8));
            return new WorldCombatStockLineDto(planner.ItemRef(x.Item), x.Equip, x.Available, x.Ready, x.Reserve, x.WithRefills,
                before != x.Available ? before : null);
        }).ToList();
        // Item goals use absolute quantities. Add the shortfall to everything already owned,
        // including protected copies. Stock available at the fight includes earlier supply steps.
        var targets = check.Covered >= check.Chance * check.Samples ? [] : items.Where(x => x.Ready > x.Available && x.Item.Id != PrayerRules.Points)
            .Select(x => new PlanQuantityDto(x.Item, world.OwnedStock(x.Item.Id) + x.Ready - x.Available)).ToList();
        return new(EnemyRef(id).Name, check.Chance, check.Samples, check.Kills, check.Covered, check.CoveredWithRefills,
            check.Prepared, items, targets, loot?.Timing.Drop is { } drop ? new(planner.ItemRef(drop.Item), drop.Quantity) : null);
    }

    private WorldHuntingStockDto? StockForHunt(WorldSnapshot world, WorldStretch step, LuckLevel luck, CancellationToken cancel)
    {
        if (step.RowId is not { } animal || HuntingStock.Measure(step, luck, cancel) is not { } stock) return null;
        var items = stock.Items.Select(i => new WorldHuntingStockLineDto(planner.ItemRef(i.Item), i.Available,
            i.Ready, step.Costs.GetValueOrDefault(i.Item))).ToList();
        // A separate item goal replaces any top-up the original plan
        // would have made. Keep protected copies and prior net spending.
        var targets = items.Where(i => i.Ready > i.Available).Select(i =>
        {
            double used = Math.Max(0, world.Stock(i.Item.Id) - i.Available);
            return new PlanQuantityDto(i.Item, i.Ready + used + world.ReservedBank.GetValueOrDefault(i.Item.Id));
        }).ToList();
        return new(lk.NameOf("HuntingAnimal", animal), stock.Catches, stock.Chance, stock.Covered, stock.Prepared, items, targets);
    }

    /// <summary>Check the selected route after assembling the goals, without sampling every search candidate.</summary>
    private WorldPlanResultDto WithActivityRisk(WorldPlanResultDto plan, WorldSnapshot world, LuckLevel luck, CancellationToken cancel)
    {
        if (!plan.Stretches.Any(s => s.Encounter is not null)) return plan;
        var fights = plan.Stretches.Select(s => s.Encounter).OfType<WorldStretch>().Where(s => s.EnemyId is not null);
        var first = fights.FirstOrDefault();
        bool incomplete = plan.Slayer?.MoreSteps == true || plan.LootForecast is { Samples: 0 };
        var risk = incomplete || first is null ? null : CombatRisk.Measure(world.CurrentHitpoints, fights, cancel);
        // A refill, gear change or different enemy can change the drop odds and the available payments.
        // Only run to the full target when this fight is the entire combat plan.
        var drops = !incomplete && plan is { Mode: "drops", Reached: true, Quantity: { } quantity } &&
            first is not null && first.Skill == plan.Skill && !fights.Skip(1).Any()
            ? CombatTiming.MeasureLoot(world.CurrentHitpoints, first, quantity, luck, cancel) : null;
        int index = 0;
        WorldStretchDto Finish(WorldStretchDto s)
        {
            if (s.Encounter is not { } encounter) return s;
            if (encounter.EnemyId is null)
                return s with { Encounter = null, HuntingStock = StockForHunt(world, encounter, luck, cancel) };
            var penalty = risk?.PenaltyAt(index++);
            return s with
            {
                Encounter = null,
                Fight = penalty is not null && s.Fight is { DeathPenalty: null } f ? f with { DeathPenalty = DeathPenalty(penalty) } : s.Fight,
                Loot = penalty is not null && s.Loot is { DeathPenalty: null } l ? l with { DeathPenalty = DeathPenalty(penalty) } : s.Loot,
            };
        }
        return plan with
        {
            CombatRisk = risk, Stretches = [.. plan.Stretches.Select(Finish)],
            CombatStock = first is null || plan.LootForecast is { Samples: 0 } || plan.Slayer is { Samples: 0 } ? null : StockForFight(world, first, luck, cancel, drops),
            CombatTiming = incomplete || first is null ? null : drops?.Timing ?? CombatTiming.Measure(world.CurrentHitpoints, first, luck, cancel),
            LootForecast = risk is not null && plan.LootForecast is { } loot ? loot with { DeathChance = risk.DeathChance } : plan.LootForecast,
        };
    }

    private static WorldLootForecastDto? LootOutlook(SearchResult search)
    {
        if (search.Tree is not { } tree) return null;
        if (tree.LootIncomplete) return new WorldLootForecastDto(0, null, false, null);
        if (tree.LootSamples == 0) return null;
        return new WorldLootForecastDto(tree.LootSamples, Math.Clamp(tree.ReachedChance, 0, 1), tree.ApproximateLoot || tree.FoldedChance > 0,
            search.Timeline.LootDeathChance());
    }

    /// <summary>Fight for a Guild task, a manual target, or combat drops.</summary>
    private PlannedGoal CombatGoal(WorldSnapshot world, WorldPlanRates rates, IUpgradeSource shop, WorldPlanRequestDto req,
        WorldGoal.Combat? fight, WorldGuildTaskDto? task, SkillTask? lootTask, Action<JobStatusDto<WorldPlanResultDto>> report,
        CancellationToken cancel)
    {
        WorldGoal goal = fight is not null ? fight : lootTask?.Goal(world) ?? new WorldGoal.Made(req.Item!, req.Quantity!.Value);
        var drop = goal as WorldGoal.Made;
        string key = task is not null ? WorldCombat.TaskPrefix + task.Id
            : drop is not null ? WorldCombat.DropPrefix + drop.Item : EnemyKey(fight!.Target);
        var production = lootTask is null ? null : TaskInfo(lootTask);
        var opts = Options(rates, req, TimeSpan.FromSeconds(4));
        if (fight?.Target.Dungeon is not null) opts = opts with { Loop = opts.Loop with { WholeActions = true } };
        else if (fight?.Target.Measure == "kills" && !req.FreeInputs)
            opts = opts with { Loop = opts.Loop with { KillSupplies = new(opts.Luck, cancel) } };
        if (drop is not null) opts = opts with { Odds = new SimOdds(lk.Data), Fork = new ForkOptions { Cancellation = cancel } };
        // Measure the eligible droppers before starting the timed search.
        var rows = goal.Rows(rates, world, key);
        bool compareGear = fight is not null || rates.SearchLoot;
        if (compareGear) opts = opts with { TopRows = Math.Max(opts.TopRows, rows.Count) };
        (SearchResult, IReadOnlyList<Alternative>, IActivityPolicy) Compare(SearchOptions options)
        {
            IActivityPolicy fallback = new RunnablePolicy(options.Loop.IsFree);
            var search = HorizonSearch.Solve(world, rates, shop, key, goal, fallback, options);
            cancel.ThrowIfCancellationRequested();
            report(new("", "alternatives", 1, 3, 1 / 3.0, 0, false, null, null));
            var offers = HorizonSearch.Alternatives(world, rates, shop, key, goal, fallback, options, compareGear ? rows.Count : 12);
            if (drop is not null)
            {
                (search, offers) = HorizonSearch.CompareLoot(search, offers, world, rates, shop, key, goal, fallback, options);
                return (search, offers, fallback);
            }
            search = HorizonSearch.IncludeAlternatives(search, offers);
            return CombatLoop.ComparePrayers(world, rates, shop, key, goal, rows, options.Loop, search, offers, fallback, cancel);
        }

        // Shopping takes no time. When the bank can already sustain
        // the projected fight, defer checking spare stock until the
        // winner is known. Recheck all offers if the order changes time.
        var preview = opts.Loop.KillSupplies is { } orders && opts.Loop.FightShopping is not null && rows.Count > 1
            ? opts with { Loop = opts.Loop with { KillSupplies = orders with { Preview = true } } } : opts;
        var (s, alts, policy) = Compare(preview);
        if (!ReferenceEquals(preview, opts))
        {
            var final = HorizonSearch.Evaluate(world, rates, shop, key, goal, policy, s.Steps, opts.Loop).Run;
            if (final.Reached && s.Best.Reached && Math.Abs(final.Hours - s.BestScore) < 1e-9)
                s = s with { Best = final };
            else (s, alts, policy) = Compare(opts);
        }
        if (compareGear) alts = WithGear(alts, rows);
        (s, opts) = SupplyBatches.Compare(s, world, rates, shop, key, goal, policy, opts);
        bool reached = double.IsFinite(s.BestScore);
        double best = reached ? s.BestScore : double.NaN;
        var timeline = s.Timeline;
        var target = fight?.Target;
        var e = task is not null ? task.Skill with { Name = tasks.Name(task.Id) } : drop is not null ? lk.Ref("Item", drop.Item)
            : target!.Enemies.Count == 1 ? EnemyRef(target.Enemies.Single()) : null;
        string? outOfReach = reached ? null
            : s.Tree is { LootIncomplete: true } ? LootLimit
            : s.Tree is { ReachedChance: > 0 } partial ? $"Only {partial.ReachedChance:P1} of loot routes finish with these supplies. The requested chance is {opts.Luck.Quantile():P0}."
            : drop is not null && rates.Lists.Banned.Contains(drop.Item) ? $"{e!.Name} is excluded. Remove it from the item list to plan this drop."
            : target?.RequiresSlayer == true && s.Best.Events.Any(e => e.Event is SlayerCompleted)
                ? "The current assignments end before this Guild task is complete. Check the next draw for another qualifying enemy."
            : rows.Count == 0 ? target?.Measure switch
            {
                null when rates.SearchLoot => "No accessible enemy yielded this item with the loadouts checked. Review the gear settings and exclusions.",
                null => "No accessible enemy yields this item with your current setup.",
                "hits" => $"None of the loadouts checked produced a hit of at least {target.MinHit:N0} HP.",
                "evades" => "None of the loadouts checked produced any evades.",
                "prayerPoints" => "No winning setup earned Prayer Points toward this task against an eligible enemy.",
                "autoEat" => "No winning setup healed with Auto Eat against these enemies. Check your selected combat food and exclusions.",
                "lifesteal" => "No winning setup restored HP with lifesteal. Check your lifesteal gear and whether the enemy can hurt you.",
                "bleed" => "No winning setup dealt Bleed damage. The enemy has to survive until Bleed deals damage.",
                "stuns" => "No winning setup applied Stun with the required combat style. Check your gear and combat tools.",
                "ward" => "No winning setup lost damage to Ward against the eligible enemies.",
                "kills" when target.Dungeon is { TimeMs: { } limit } =>
                    $"No tested setup killed the boss within {limit / 1000d:0.###} s of spawning. Try different gear or supplies.",
                "kills" when target.Dungeon is not null =>
                    "No tested setup cleared this dungeon. Check the entry tools, gear and exclusions.",
                _ => "The search found no winning loadout for the eligible fights. Check the area and combat restrictions.",
            }
            : target?.Dungeon is not null && s.Best.Hours <= 1e-9 &&
                WorldDungeons.Shortfall(world, rows, opts.Loop.IsFree, ItemName) is { } shortfall ? shortfall
            : s.Best.Events.Select(x => x.Event).OfType<Stuck>().LastOrDefault() is { } stuck ? $"{stuck.Why} at {Fmt(s.Best.Hours)}." : "Nothing gets there.";
        var combat = fight is null ? null : Describe(lk, fight);
        cancel.ThrowIfCancellationRequested();
        var confidence = reached && s.Tree is { LootSamples: > 1 } ? Confidence(s.Tree, opts.Luck, best) : null;
        bool incomplete = s.Tree is { LootIncomplete: true };
        string mode = lootTask is not null ? "skilltask" : task is not null ? "task" : drop is not null ? "drops" : "kills";
        var supplies = opts.Loop.KillSupplies is not null && opts.Loop.FightShopping is null ? fight : null;
        var result = new WorldPlanResultDto(mode, key, e?.Name ?? combat!.EnemyNames, e?.Icon, null, null, null,
            double.IsFinite(s.BaselineScore) ? s.BaselineScore : null, reached ? best : null, reached && double.IsFinite(s.BaselineScore) ? s.SavedHours : 0, reached,
            incomplete ? null : NextOf(timeline, key), incomplete ? [] : Stretches(timeline, key, production: supplies), incomplete ? [] : Why(s.Choices),
            Alts(alts, best, "row"), Alts(alts, best, "buy", s.Choices), outOfReach, confidence, null, null,
            world.Time.ToString("o"), 0, s.Evaluated, false)
            { Batching = s.Batching, Ledger = incomplete ? null : Ledger(timeline),
                Kills = task is null && target is { Measure: "kills" } ? target.Need : null, Quantity = drop is null ? null : (int)Math.Ceiling(drop.Quantity),
                Combat = combat, GuildTask = task, LootForecast = LootOutlook(s), Production = production,
                Shopping = incomplete ? null : Shopping(timeline, rates), Passive = incomplete ? null : Passive(timeline, rates),
                Gold = incomplete ? null : rates.Gold(timeline) };
        return new(result, new(world, rates, shop, key, goal, null, policy, opts, s));
    }

    private WorldPlanResultDto PlanPair(SaveFile save, WorldSnapshot world, WorldPlanRequestDto req, CombatPair pair,
        Action<JobStatusDto<WorldPlanResultDto>> report, CancellationToken cancel)
    {
        string name = CombatPair.Name(pair.Goals);
        var guild = CombatPair.GuildOnly(pair.Goals);
        if (guild is not null && pair.Goal.Tasks.All(t => t.Target.Need <= 0))
            return new WorldPlanResultDto("task", pair.Key, name, null, null, null, null, 0, 0, 0, true,
                new WorldNextDto("done", "Both Guild tasks already complete", 0, ""), [], [], [], [], null, null, null, null,
                world.Time.ToString("o"), 0, 0, false, GuildPair: new WorldGuildPairDto(guild, false, 0));

        var rates = new WorldPlanRates(planner, req.RateSettings(), combatResupply: !req.FreeInputs) { Sources = req.Sources, Prices = req.Prices };
        rates.Training.Cancellation = cancel;
        if (rates.SearchLoot)
            rates.LootProgress = (_, done, total) => report(new("", "loot-gear", done, total, 0, 0, false, null, null));
        // An evade search also populates the kill and damage choices for the same gear.
        foreach (var target in pair.Goal.Searches.OrderByDescending(t => t.Measure == "evades"))
        {
            cancel.ThrowIfCancellationRequested();
            rates.PrepareTask(world, target, (phase, done, total) => report(new("", phase, done, total, 0, 0, false, null, null)), cancel);
        }
        report(new("", "searching", 0, 3, 0, 0, false, null, null));
        var opts = Options(rates, req, TimeSpan.FromSeconds(4));
        if (pair.Goal.Tasks.Any(t => t.Target.Dungeon is not null))
            opts = opts with { Loop = opts.Loop with { WholeActions = true } };
        var plan = CombatLoop.PlanPair(world, rates, pair.Key, pair.Goal, opts, cancel);
        cancel.ThrowIfCancellationRequested();
        var s = plan.Search;
        var best = s.Best;
        double shared = best.Stretches.Where(x => x.CombatAdvances?.Count > 1).Sum(x => x.Hours);
        string? blocked = null;
        if (!best.Reached)
        {
            var missing = pair.Goals.Where((_, i) => PairedFights.Left(best.End, pair.Goal.Tasks[i]) > 1e-9).Select(g => g.Name);
            blocked = $"The loadouts and supplies checked could not finish {string.Join(" and ", missing)}.";
            if (pair.Goal.Tasks.Any(t => t.Target.RequiresSlayer && PairedFights.Left(best.End, t) > 1e-9)
                && best.Events.Any(e => e.Event is SlayerCompleted))
                blocked += " Check the next Slayer assignment for another qualifying enemy.";
        }
        var rows = pair.Goal.Rows(rates, world, pair.Key);
        var alternatives = WithGear(plan.Alternatives, rows);
        var result = new WorldPlanResultDto(pair.Mode, pair.Key, name, null, null, null, null, s.Baseline.Reached ? s.Baseline.Hours : null,
            best.Reached ? best.Hours : null, s.Baseline.Reached && best.Reached ? s.SavedHours : 0, best.Reached,
            NextOf(best, pair.Key, pair.Goals), Stretches(best, pair.Key), Why(s.Choices), Alts(alternatives, s.BestScore, "row"), [],
            blocked, null, null, null, world.Time.ToString("o"), 0, s.Evaluated, false,
            GuildPair: guild is null ? null : new WorldGuildPairDto(guild, plan.CanShare, shared),
            CombatPair: guild is null ? new WorldCombatPairDto(pair.Goals, plan.CanShare, shared) : null,
            Shopping: Shopping(best, rates), Passive: Passive(best, rates), Gold: rates.Gold(best)) { Ledger = Ledger(best) };
        return CheckRoute(result, world, opts.Luck, cancel, () => best.Reached && pair.Goal.Trackable &&
            Follow(save, world, rates, new AnyUpgrades(), pair.Key, plan.Goal, null,
                plan.Policy, opts, s.Steps, cancel, pairGoals: pair.Goals));
    }

    public IReadOnlyList<WorldGuildTaskDto> CombatTasks(string? withTaskId = null) => tasks.Unfinished(Now(), withTaskId);

    public IReadOnlyList<ObjectRefDto> DropItems() => planner.CombatDropItems.Select(id => lk.Ref("Item", id)).OrderBy(i => i.Name).ToList();

    private ObjectRefDto EnemyRef(string id) => lk.Ref("Enemy", id) with { Icon = lk.Data.Get("Enemy", id)?.Icon };

    private PlanTracker CreateTracker(WorldPlanRates rates, IUpgradeSource shop, string key, WorldGoal goal,
        IActivityPolicy policy, SearchOptions opts, double reviewHours = double.PositiveInfinity) =>
        new(rates, shop, key, goal, policy, new TrackerOptions
        {
            Search = opts with
            {
                Budget = TimeSpan.FromSeconds(2), Fork = opts.Fork with { Cancellation = default },
                Loop = opts.Loop with { KillSupplies = opts.Loop.KillSupplies is null ? null : new(opts.Luck) },
            },
            ReviewHours = reviewHours, DriftLogPath = driftLog, Stocked = true,
            Lanes = () => new SaveLanes(new WorldFarmRates(lk, calc), new WorldRanchRates(lk, calc)),
            Fight = new CombatObservations(lk.Data).Rates,
            DungeonStyle = w => lk.Data.Get("AttackStance", w.ActiveLoadout(lk.Data).StanceId!) is { } stance
                ? Melvor.Calc.ActionCtx.Str(stance.Json, "CombatStyle") : null,
            SlayerPools = w => SimView.AssignmentPools(lk.Data, w),
        });

    private bool Follow(SaveFile save, WorldSnapshot world, WorldPlanRates rates, IUpgradeSource shop, string key, WorldGoal goal, int? target,
        IActivityPolicy policy, SearchOptions opts, IReadOnlyList<SearchStep> steps, CancellationToken cancel, BranchTree? tree = null,
        double reviewHours = double.PositiveInfinity, IReadOnlyList<WorldPairGoalDto>? pairGoals = null, RouteForecast? forecast = null,
        WorldProductionDto? production = null, IReadOnlyDictionary<string, Flow>? setAside = null, WorldRun? initialRun = null,
        GoalList? list = null, WorldLevelChoiceDto? levelChoice = null)
    {
        var tracker = CreateTracker(rates, shop, key, goal, policy, opts, reviewHours);
        var first = tracker.Adopt(Observation.Of(save, world, rates, Keys), steps, tree, forecast, initialRun);
        rates.Retain(world);
        var t = new Tracked(tracker, rates, key, target, save.Header.Uuid, world.Time, first.PlanHours)
        {
            PairGoals = pairGoals, Production = production, Product = goal as ProductGoal, SetAside = setAside, List = list, LevelChoice = levelChoice,
            Reserve = Reserved(world),
            ReferenceLevel = double.IsFinite(reviewHours) && goal is WorldGoal.Xp xp ? Math.Round(EffectiveLevel.Of(xp.Total), 1) : null,
        };
        t.Status = StatusOf(t, first, 0, list is not null && setAside is not null ? Now(save, keep: t.Reserve) : world, cancel);
        return t.Status.Tracking && InstallTracking(t, save, cancel);
    }

    private bool InstallTracking(TrackedPlan t, SaveFile save, CancellationToken cancel, TrackedPlan? expected = null)
    {
        if (watcher is null) return false;
        t.PreviousSave = calc.Snapshot(save);
        lock (_gate)
        {
            cancel.ThrowIfCancellationRequested();
            if (watcher?.Current?.Header.Uuid != t.Character || expected is not null && _tracked != expected) return false;
            t.Status = t.Status with { TrackingId = expected?.Status.TrackingId ?? Guid.NewGuid(), Recap = expected?.Status.Recap };
            _tracked = t;
        }
        // A loadout search can take longer than the interval between saves.
        if (!ReferenceEquals(watcher.Current, save)) RequestObservation();
        return true;
    }

    private WorldPlanResultDto Advance(SaveFile save, WorldSnapshot world, WorldPlanRates rates, IUpgradeSource shop, WorldPlanRequestDto req,
        CancellationToken cancel)
    {
        double hours = req.Hours!.Value;
        var keys = Keys.Where(k => k != "agility").ToList();
        var generated = AdvanceSearch.Goals(world, rates, keys);
        IReadOnlyList<ReferenceGoal> goals = req.Goals is { } given
            ? [.. given.Select(g => new ReferenceGoal(g.Skill, LevelEntity(g.Skill)!, EffectiveLevel.Xp(g.Level)))]
            : generated;
        // The default comparison stays quick. Only run the expensive training searches
        // for combat skills the player selected, once each even in old saved lists.
        if (goals.All(g => WorldCombat.IsTraining(g.SkillKey) || Value(world.Xp, g.Entity) >= g.Xp)) keys.Clear();
        keys.AddRange(goals.Select(g => g.SkillKey).Where(WorldCombat.IsTraining).Distinct(StringComparer.Ordinal));
        var opts = Options(rates, req, TimeSpan.FromSeconds(0.7)) with { Fork = new ForkOptions { Cancellation = cancel } };
        if (opts.Loop.CombatSuppliers) opts = opts with { Odds = new SimOdds(lk.Data) };
        var policy = new RunnablePolicy(opts.Loop.IsFree, opts.MinGainHours);
        var r = AdvanceSearch.Solve(world, rates, shop, keys, hours, policy, opts, goals);
        cancel.ThrowIfCancellationRequested();
        var skills = r.Skills.OrderByDescending(p => p.Saved).Select(p =>
        {
            string e = EntityOf(p.SkillKey)!;
            return new WorldSkillPlanDto(p.SkillKey, Skills.Name(e), Skills.Icon(e), p.Saved, p.BaselineSaved, NextOf(p.Search.Timeline, p.SkillKey)?.What, Why(p.Search.Choices));
        }).ToList();
        var best = r.Best is { Saved: > 1e-9 } winner ? winner : null;
        var end = best?.Search.Timeline.End ?? world;
        var refs = r.Goals.Select(g =>
        {
            double h = AdvanceSearch.Estimate(world, rates, g);
            bool gen = generated.Any(x => x.SkillKey == g.SkillKey && Math.Abs(x.Xp - g.Xp) < 1e-6);
            return new WorldRefGoalResultDto(g.SkillKey, Skills.Name(g.Entity), Skills.Icon(g.Entity), Math.Round(EffectiveLevel.Of(g.Xp), 1),
                double.IsFinite(h) ? h : null, gen, AdvanceSearch.SavedOn(world, end, rates, g), g.CombatXpPerHour,
                g.CombatXpPerHour is > 0 ? AdvanceSearch.CreditedXp(world, end, g) : null);
        }).ToList();
        string? bestEntity = best is null ? null : EntityOf(best.SkillKey);
        // The chosen skill's plan is followed toward its reference goal (the goal its hours were measured on).
        bool StartReference()
        {
            if (best is null || bestEntity is null || r.Goals.FirstOrDefault(g => g.SkillKey == best.SkillKey) is not { } refGoal
                || refGoal.Xp <= Value(world.Xp, bestEntity)) return false;
            int level = Math.Clamp((int)Math.Ceiling(EffectiveLevel.Of(refGoal.Xp)), 1, Planner.LevelCap);
            // Keep the window's supply rules. Prayer training uses average drops,
            // and other combat training never starts a supply fight.
            if (WorldCombat.IsTraining(best.SkillKey)) opts = opts with { Odds = null };
            return Follow(save, world, rates, shop, best.SkillKey, new WorldGoal.Xp(bestEntity, refGoal.Xp), level, policy, opts,
                best.Search.Steps, cancel, reviewHours: hours);
        }
        string? blocked = best is not null ? null
            : r.Goals.Count == 0 || r.Goals.All(g => Value(world.Xp, g.Entity) >= g.Xp) ? "All reference levels are already reached."
            : r.Goals.Where(g => Value(world.Xp, g.Entity) < g.Xp).All(g => g.SkillKey == "slayer") && OutOfAssignments(world)
                ? "No current Slayer assignment. Get a task before comparing Slayer training."
            : "No available activity makes progress on these goals in the chosen time.";
        var result = new WorldPlanResultDto("advance", best?.SkillKey, bestEntity is null ? null : Skills.Name(bestEntity), bestEntity is null ? null : Skills.Icon(bestEntity),
            null, null, hours, best?.BaselineSaved ?? 0, best?.Saved ?? 0, best is null ? 0 : best.Saved - best.BaselineSaved, best is not null,
            best is null ? null : NextOf(best.Search.Timeline, best.SkillKey, window: hours), best is null ? [] : Stretches(best.Search.Timeline, best.SkillKey), best is null ? [] : Why(best.Search.Choices),
            [], [], blocked, null, refs, skills, world.Time.ToString("o"), 0,
            r.Skills.Sum(p => p.Search.Evaluated), false,
            LootForecast: best is not null && LootOutlook(best.Search) is { } loot ? loot with { ReachedChance = null } : null,
            Shopping: Shopping(best?.Search.Timeline, rates), Passive: Passive(best?.Search.Timeline, rates),
            Gold: rates.Gold(best?.Search.Timeline)) { Ledger = best is null ? null : Ledger(best.Search.Timeline) };
        return CheckRoute(result, world, opts.Luck, cancel, StartReference);
    }

    /// <summary>Skills a goal can name: the skilling skills (farming and ranching aside), then the combat skills; levels from the save.</summary>
    public IReadOnlyList<WorldGoalSkillDto> GoalSkills()
    {
        var world = Now();
        return [.. Keys.Select(k => (Key: k, Entity: EntityOf(k)!, Combat: false)).Concat(WorldCombat.Skills.Select(s => (s.Key, s.Entity, Combat: true)))
            .Select(s => new WorldGoalSkillDto(s.Key, Skills.Name(s.Entity), Skills.Icon(s.Entity),
                ExperienceTable.LevelFromXp(Value(world.Xp, s.Entity), Planner.LevelCap), s.Combat))];
    }

    /// <summary>The generated reference goals for the current save (advance mode's default set).</summary>
    public IReadOnlyList<WorldRefGoalResultDto> Goals()
    {
        var world = Now();
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]));
        return [.. AdvanceSearch.Goals(world, rates, Keys.Where(k => k != "agility")).Select(g => new WorldRefGoalResultDto(g.SkillKey, Skills.Name(g.Entity),
            Skills.Icon(g.Entity), Math.Round(EffectiveLevel.Of(g.Xp), 1), null, true))];
    }

    // ---- tracking ----

    // A long combat search can span several saves. Keep one worker per
    // tracked plan and let it pick up the newest snapshot on its way out.
    // As with planning jobs, never wait on a saturated pool of simulators.
    private void RequestObservation()
    {
        lock (_gate)
        {
            if (_tracked is not { Observing: false, Status.Tracking: true } t || t.Status.Status == "complete") return;
            t.Observing = true;
            _ = Task.Factory.StartNew(() => ObserveLatest(t), CancellationToken.None,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }
    }

    private void ObserveLatest(TrackedPlan t)
    {
        while (true)
        {
            SaveFile? save;
            lock (_gate)
            {
                if (t != _tracked) return;
                save = watcher?.Current;
                if (save is not null && save.Header.Uuid != t.Character)
                {
                    _tracked = null;
                    return;
                }
            }

            // The UI can keep reading the last complete report while the
            // worker updates its private tracker or plans the following goal.
            TrackedPlan? next = null;
            WorldTrackDto? status = null;
            WorldSnapshot? latest = null;
            var recap = t.Status.Recap;
            if (save is not null)
            {
                try
                {
                    var full = Now(save, keep: t.Reserve);
                    var world = Available(full, t.SetAside);
                    if (world.Time > t.Seen)
                    {
                        latest = calc.Snapshot(save);
                        recap = SaveRecap(t.PreviousSave, latest) ?? recap;
                        int saves = t.Status.Saves + 1;
                        if (t is Tracked current && DiedInCombat(current, world))
                            status = Stopped(t.Status.Skill, t.Status.SkillName, full, saves, t.Status.DriftEntries,
                                "The save recorded a combat death. Check your gear and supplies, then plan again.");
                        else if (t is Paused { Pending: null } note)
                            status = PausedStatus(note, full, saves, complete: false);
                        else if (t is Selling { List: { } list })
                        {
                            if (list.Sold(full, list.Index) >= list.Parts[list.Index].Production!.Target)
                                next = NextGoal(t, save, full, saves, [], null);
                            if (next is null) status = SaleStatus(list, full, saves);
                        }
                        else if (t.List?.SkipSupplies(full) is { } resume)
                        {
                            next = NextGoal(t, save, full, saves, [], resume);
                            if (next is null)
                                status = new WorldTrackDto(true, t.Status.Skill, t.Status.SkillName, null, "done", "complete", null, 0,
                                    null, world.Time.ToString("o"), [], false, false, "All goals reached on this save.",
                                    saves, t.Status.DriftEntries, driftLog)
                                {
                                    ReservedBank = Reserved(full), Sequence = resume.Progress(full, true, null),
                                };
                        }
                        else if (t is Tracked active)
                        {
                            active.Rates.OnSave(world, t.SetAside is null ? null : full);
                            var r = active.Tracker.Observe(Observation.Of(save, world, active.Rates, Keys));
                            active.Rates.Retain(world);
                            next = NextGoal(t, save, full, saves, r.Interrupts, null);
                            if (next is null) status = StatusOf(active, r, saves, full);
                        }
                        else if (t is Paused waiting)
                        {
                            next = NextGoal(t, save, full, saves, [], null);
                            if (next is null) status = PausedStatus(waiting, full, saves, complete: true);
                        }
                    }
                }
                catch (Exception)
                {
                    // A save the tracker cannot read (mid-write): try the next one.
                }
            }

            lock (_gate)
            {
                // Starting or stopping a plan wins over this worker. A save
                // arriving during a handoff belongs to the new goal.
                if (t != _tracked) return;
                if (status is not null)
                {
                    t.Status = status with { TrackingId = t.Status.TrackingId, Recap = recap };
                    t.PreviousSave = latest;
                    t.Seen = save!.Header.UtcTimestamp;
                }
                if (next is not null)
                {
                    next.Status = next.Status with { TrackingId = t.Status.TrackingId, Recap = recap };
                    next.PreviousSave = latest;
                    _tracked = t = next;
                }
                t.Observing = t.Status.Tracking && t.Status.Status != "complete" && !ReferenceEquals(watcher?.Current, save);
                if (!t.Observing) return;
            }
        }
    }

    // A named answer or a failed proposal can coexist with another plan in
    // Following. Never attach that plan's progress to the displayed result.
    private WorldPlanResultDto Identify(WorldPlanResultDto result, CancellationToken cancel)
    {
        if (!result.Tracking) return result;
        lock (_gate)
        {
            cancel.ThrowIfCancellationRequested();
            return result with { TrackingId = _tracked?.Status.TrackingId };
        }
    }

    public WorldTrackDto Track()
    {
        lock (_gate) return _tracked?.Status ??
            new WorldTrackDto(false, null, null, null, null, "none", null, null, null, null, [], false, false, null, 0, 0, driftLog);
    }

    public WorldTrackDto TrackWithRoute()
    {
        var current = Track();
        return current.CurrentRoute is { } route ? current with { Remaining = route.Value } : current;
    }

    private WorldTrackDto StatusOf(Tracked t, SyncReport r, int saves, WorldSnapshot world, CancellationToken cancel = default)
    {
        double? expected = null, ahead = null;
        string status = "on plan";
        if (t.Tracker.Complete) status = "complete";
        else if (t.Production?.Guild?.HerdSize is not null)
            status = double.IsFinite(r.PlanHours) ? "ready to set up" : "check the herd";
        else if (t.Tracker.ReadyToEquip) status = "ready to equip";
        else if (t.Tracker.ReadyToUnlock) status = "ready to unlock";
        else if (t.Production?.Pet is not null)
            status = double.IsFinite(r.PlanHours) ? "waiting for pet" : "off track";
        else if (t.Production?.Guild?.ObservationTask == true)
            status = double.IsFinite(r.PlanHours) ? "waiting for sightings" : "off track";
        else if (t.Production?.Guild?.JournalTask == true)
            status = double.IsFinite(r.PlanHours) ? "following journal" : "off track";
        else if (saves > 0)
        {
            expected = Math.Max(0, t.StartHours - (r.At - t.Start).TotalHours);
            if (double.IsFinite(r.PlanHours) && double.IsFinite(expected.Value))
            {
                ahead = expected - r.PlanHours;
                // A tenth of an hour or 2% either way is on plan.
                double band = Math.Max(0.1, 0.02 * t.StartHours);
                status = ahead > band ? "ahead" : ahead < -band ? "behind" : "on plan";
            }
            else if (!double.IsFinite(r.PlanHours)) status = "off track";
        }
        // A useful Slayer window can end before the level is attainable. A future
        // assignment will supply the missing information on the next save.
        if (!t.Tracker.Complete && t.Tracker.Run is { Reached: false } known && OutOfAssignments(known.End) &&
            (t.LevelChoice?.Group is null ? t.Skill == "slayer" : t.LevelChoice.At(known.End).Group!.Any(g => g.Key == "slayer" && g.Level < t.Target)))
            status = "needs assignments";
        var slayer = t.Tracker.AssignmentGoal is { } g && t.Tracker.Run is { } run
            ? SlayerStatus(run.Start, g, t.Target, SimView.AssignmentPools(lk.Data, run.Start)) : null;
        string name = t.Production?.Guild is { } taskInfo
            ? taskInfo.Label.StartsWith(taskInfo.Skill.Name + " ", StringComparison.Ordinal) ? taskInfo.Label : taskInfo.Skill.Name + " · " + taskInfo.Label
            : t.Production is { RankId: not null } rank ? rank.Name
            : t.Production is { Item: not null } product ? product.Name
            : t.LevelChoice?.GroupName is { } groupName ? groupName
            : slayer is not null ? SlayerName(slayer)
            : t.PairGoals is { } goals ? CombatPair.Name(goals)
            : t.Tracker.CombatGoal?.GuildTask is { } task ? tasks.Name(task.TaskId)
            : t.Tracker.CombatGoal is { Target.Enemies.Count: > 1 } group ? Describe(lk, group).EnemyNames!
            : WorldCombat.EnemyOf(t.Skill) is { } enemy ? EnemyRef(enemy).Name
            : WorldCombat.DropOf(t.Skill) is { } item ? ItemName(item) : Skills.Name(EntityOf(t.Skill)!);
        bool combat = t.PairGoals is not null || t.Tracker.CombatGoal is not null || slayer is not null || WorldCombat.IsTraining(t.Skill);
        var combatRun = t.Tracker.Complete ? null : t.Tracker.Run;
        // A risky loot step needs the same warning even if there was no gear search.
        var merged = combatRun is not null && (combat || t.Rates.SearchLoot || combatRun.Stretches.Any(s => s.EnemyId is not null || s.HuntMethod is not null))
            ? combatRun.Merged() : null;
        var first = merged?.FirstOrDefault(s => s.Running);
        var risk = first?.EnemyId is not null ? CombatRisk.Measure(world.CurrentHitpoints, [first], cancel) : null;
        if (risk?.PenaltyAt(0) is { } penalty && first is { DeathPenalty: null }) first = first with { DeathPenalty = penalty };
        var drops = first?.EnemyId is not null && first.Skill == t.Skill && t.Production is null &&
            t.Tracker.TargetDrops is { } target && t.Tracker.DropsDone is { } got && target > got &&
            combatRun!.Reached && merged!.Count(s => s.EnemyId is not null) == 1
            ? CombatTiming.MeasureLoot(world.CurrentHitpoints, first, (int)Math.Ceiling(target - got), t.Tracker.SelectedLuck, cancel) : null;
        var stock = first?.EnemyId is not null ? StockForFight(world, first, t.Tracker.SelectedLuck, cancel, drops) : null;
        bool showLoot = first is not null && (t.Rates.SearchLoot || first.DeathsPerHour > 0 || risk is not null || stock is not null || drops is not null)
            && WorldCombat.DropOf(first.Skill) is not null;
        var step = combatRun is not null && (showLoot || combat)
            ? NextOf(combatRun, t.Skill, t.PairGoals, production: t.Product, pet: t.Production?.Guild?.Pet?.Name) : null;
        var timing = step?.Kind == "run" && first?.EnemyId is not null
            ? drops?.Timing ?? CombatTiming.Measure(world.CurrentHitpoints, first, t.Tracker.SelectedLuck, cancel) : null;
        if (step?.Kind == "run" && NoSurvivors(risk, timing))
            return Stopped(t.Skill, name, world, saves, (t.List?.Drift ?? 0) + t.Tracker.Drift.Count, NoSurvivorsMessage(risk!), risk);
        var nextFight = step?.Kind == "run" && first is not null ? Fight(first) : null;
        var current = t.PairGoals is { } pair && t.Tracker.PairDone is { } counters
            ? pair.Select(g => g.At(counters[g.Id])).ToList() : null;
        var guild = CombatPair.GuildOnly(current);
        return new WorldTrackDto(true, t.Skill, name, t.Target, r.Next, status, ahead, double.IsFinite(r.PlanHours) ? r.PlanHours : null,
            expected is { } x && double.IsFinite(x) ? x : null, saves == 0 ? null : r.At.ToString("o"),
            [.. r.Interrupts.Where(i => i.Kind != InterruptKind.Resync).Select(i => new WorldInterruptDto(i.Kind.ToString(), i.Hours, i.What, i.Predicted, i.Observed))],
            r.Replanned, r.Switched, r.Why, saves, (t.List?.Drift ?? 0) + t.Tracker.Drift.Count, driftLog, t.Tracker.TargetKills, t.Tracker.KillsDone,
            t.Tracker.TargetDrops, t.Tracker.DropsDone)
        {
            CurrentRoute = combatRun is not null && (saves > 0 || r.Switched || t.List?.Index > 0)
                ? SnapshotRoute(combatRun, t.Skill, t.Tracker.Goal, t.SetAside) : null,
            ReferenceLevel = t.ReferenceLevel, LevelChoice = t.LevelChoice?.At(world),
            LevelList = t.List is { Legacy: true } levels ? levels.Progress(world, t.Tracker.Complete, null) : null,
            Sequence = t.List is { Legacy: false } queue ? queue.Progress(world, t.Tracker.Complete, Progress(t, world),
                t.Tracker.CombatDone ?? t.Tracker.DropsDone) : null,
            ReservedBank = Reserved(world),
            Shopping = t.Tracker.Complete ? null : Shopping(t.Tracker.Run, t.Rates),
            Gold = t.Tracker.Complete ? null : t.Rates.Gold(t.Tracker.Run),
            Passive = t.Tracker.Complete ? null : Passive(t.Tracker.Run, t.Rates, t.Production?.Guild?.RanchTask == true,
                t.Production?.Guild?.PassiveTraining == true),
            WaitHours = !t.Tracker.Complete && double.IsFinite(r.PlanHours) && t.Tracker.Run?.FirstSupply() is { Hours: > 0 } wait ? wait.Hours : null,
            Production = Progress(t, world),
            Responses = !t.Tracker.Complete && t.Tracker.Tree is { } tree ? Responses(tree) : [],
            ReachedChance = t.Tracker.Forecast is { Incomplete: true } || t.Tracker.Tree is { LootIncomplete: true }
                ? null : t.Tracker.Forecast?.ReachedChance ?? t.Tracker.Tree?.ReachedChance,
            Slayer = slayer,
            Combat = t.Tracker.CombatGoal is { } fight && t.Tracker.CombatDone is { } done
                ? new WorldCombatProgressDto(fight.Target.Measure, fight.Total, done) : null,
            GuildTasks = guild,
            GuildStep = guild is not null ? step : null,
            GuildFight = guild is not null ? nextFight : null,
            CombatGoals = guild is null ? current : null,
            CombatStep = guild is null ? step : null,
            CombatFight = guild is null ? nextFight : null,
            CombatLoot = showLoot && step?.Kind == "run" ? Loot(first!) : null,
            CombatRisk = step?.Kind == "run" ? risk : null,
            CombatStock = step?.Kind == "run" ? stock : null,
            HuntingStock = first?.HuntMethod is not null && combatRun!.InitialAction() is null && combatRun.FirstSupply() is null
                ? StockForHunt(world, first, t.Tracker.SelectedLuck, cancel) : null,
            CombatTiming = timing,
        };
    }

    public void StopTracking()
    {
        lock (_gate) _tracked = null;
    }

    // ---- DTO helpers ----

    private static double Value(IReadOnlyDictionary<string, Flow> map, string key) => map.TryGetValue(key, out var f) ? f.Value : 0;

    private static string Fmt(double h) => h < 1 ? $"{h * 60:0} min" : $"{h:0.#} h";

    // A rate change can switch activities without a Decision event. A later
    // unlock cannot explain why the current step ended.
    internal static WorldEvent? StepEnd(IReadOnlyList<TimedEvent> events, double to)
    {
        WorldEvent? decision = null, rate = null;
        foreach (var e in events)
        {
            if (e.Hours > to + 1e-9) break;
            if (e.Hours < to - 1e-9) continue;
            if (e.Event is GoalReached) return e.Event;
            if (e.Event.Kind == EventKind.Decision) decision ??= e.Event;
            if (e.Event is TechniqueLevelUp or JournalLevelUp || rate is null && e.Event is LevelUp) rate = e.Event;
        }
        return decision ?? rate;
    }

    internal static WorldNextDto UpgradeStep(Lookups lk, WorldSnapshot start, ActionTaken action)
    {
        string verb = Upgrades.Verb(action.Id);
        // "Have" includes protected copies. Ask for the amount the upgrade
        // will spend plus the reserve, so the shortcut still covers the gap.
        var needed = action.ItemCosts?.Where(p => p.Value > start.Bank.GetValueOrDefault(p.Key).Value + 1e-9)
            .Select(p => new PlanQuantityDto(lk.Ref("Item", p.Key), Math.Ceiling(p.Value) + start.ReservedBank.GetValueOrDefault(p.Key))).ToList();
        bool acquire = verb == "equip" && action.Hours > 0;
        string until = action.Hours > 0 ? $"About {Fmt(action.Hours)} for the detour" : verb switch
        {
            "equip" => "already in the bank",
            "unlock" or "earn" => "requirements met",
            _ => "you can afford it now",
        };
        return new WorldNextDto(acquire ? "get" : verb, acquire ? action.Instruction : action.Label, action.Hours, until,
            needed is { Count: > 0 } ? needed : null);
    }

    private WorldNextDto? NextOf(WorldRun run, string key, IReadOnlyList<WorldPairGoalDto>? goals = null, double? window = null,
        WorldGoal? production = null, string? pet = null)
    {
        if (run.FirstSupply() is { } supply)
            return supply.Hours > 0
                ? new WorldNextDto("wait", supply.Label, supply.Hours, "You can do other work during this wait.")
                : new WorldNextDto("manual", supply.Label, 0, "Following checks the next save.");
        var initial = run.InitialAction();
        if (initial is Converted recipe)
            return new WorldNextDto("get", recipe.Description(), 0,
                run is { Reached: true, Hours: <= 1e-9 } ? "no training time needed" : "before starting the next activity");
        if (initial is ActionTaken a) return UpgradeStep(lk, run.Start, a);
        var merged = run.Merged();
        // Keep short combat stretches so Following and the answer stop at the same supply or counter.
        int i0 = merged.ToList().FindIndex(s => s.Running && (production is not null || WorldCombat.IsTarget(key) || s.Training is not null || s.FightLoadout is not null || s.To - s.From >= 1.0 / 3600));
        if (i0 < 0) i0 = merged.ToList().FindIndex(s => s.Running);
        if (i0 < 0) return run.Reached ? new WorldNextDto("done", "Nothing: the goal is reached", 0, "") : null;
        var first = merged[i0];
        // The same activity through going away and coming back is one step, up to the next manual action.
        double to = first.To;
        for (int i = i0 + 1; first.Hunt is null && i < merged.Count && merged[i].RowId == first.RowId && merged[i].Variant == first.Variant
            && merged[i].FightLoadout == first.FightLoadout && merged[i].HuntMethod == first.HuntMethod; i++) to = merged[i].To;
        var stop = run.Events.FirstOrDefault(e => e.Hours > first.From + 1e-9 && e.Hours <= to + 1e-9 &&
            (e.Event is Converted or ActionTaken or TargetComplete or SlayerCompleted or GuildWorkDone || e.Hours < to - 1e-9 && e.Supply?.Manual == true));
        if (stop is not null) to = stop.Hours;
        var end = stop?.Event ?? StepEnd(run.Events, to);
        bool guild = key.StartsWith(WorldCombat.TaskPrefix, StringComparison.Ordinal);
        string until = end switch
        {
            _ when stop?.Supply?.Manual == true => "the next manual Farming step",
            _ when first.Hunt is { Training: true } => $"Hunting reaches level {first.ToLevel}",
            _ when first.Hunt is not null && production is HuntingGoal hunt => hunt.Target.Measure switch
            {
                GuildMeasure.JournalLevels => $"this animal reaches journal level {hunt.JournalLevel}",
                GuildMeasure.RareSpecies => "you trap a new rare species",
                GuildMeasure.Collectables => "you find a new journal collectable",
                _ => $"you trap {lk.NameOf("HuntingAnimalSpecies", hunt.Target.Subject!)}",
            },
            GoalReached when production is ProductGoal { Equip: { } gear } => $"you have {gear.Name} to equip",
            GoalReached when pet is not null => $"you unlock {pet} or finish the planned XP",
            GoalReached when production is WorldGoal.Technique t =>
                $"{lk.Ref("AgilityTechnique", t.Id).Name} reaches level {MoreProgressReader.TechniqueLevel(t.Total, TechniqueCap(t.Id))}",
            GoalReached when production is ObservationGoal => "the saved sighting count reaches the target",
            GoalReached => "the goal is reached",
            SlayerCompleted t => $"you finish {lk.Ref("SlayerMaster", t.Master).Name}’s assignment",
            TargetComplete when run.Reached && to >= run.Hours - 1e-9 => guild ? "both Guild tasks are complete" : "both goals are complete",
            TargetComplete t when goals is not null => $"you finish {(guild ? "Task" : "Goal")} {(goals[0].Id == t.GoalId ? 1 : 2)}",
            TargetComplete t => $"you finish {tasks.Name(t.GoalId)}",
            TechniqueLevelUp t => $"{lk.Ref("AgilityTechnique", t.Technique).Name} reaches level {t.Level}",
            JournalLevelUp j => $"{lk.Ref("HuntingAnimal", j.Animal).Name} reaches journal level {j.Level}",
            LevelUp l => $"{Skills.Name(l.Skill)} reaches level {l.Level}",
            TrainingTargetReached t => $"{Skills.Name(t.Skill)} reaches the XP target",
            InputRunsOut i => $"{ItemName(i.Item)} runs out",
            Converted c when production is ProductGoal p && c.Item == p.Item => $"you can get {ItemName(c.Item)}",
            Converted c => $"you need more {ItemName(c.Item)}",
            ActionTaken when production is NodeGoal => "you have a point to spend",
            ActionTaken action when action.Id.StartsWith("guild:", StringComparison.Ordinal) => $"you earn {action.Label}",
            ActionTaken { CurrencyCosts: not null } purchase => $"you can buy {purchase.Label}",
            RecipeThreshold r => $"your total {ItemName(r.Item)} production reaches {r.Target:N0}",
            GuildWorkDone when first.CompletedTasks is { Count: > 0 } credits =>
                "you complete " + string.Join(" and ", credits.Select(id => skillTasks.Credit(id).Label)),
            GuildWorkDone work => $"you finish this batch for {work.Rank}",
            ActionTaken => "the next upgrade",
            DetourEnds => "an upgrade's detour ends",
            StockReached sr when first.StockTarget is { } target && (first.EnemyId is not null || first.RolledItem is not null) =>
                $"you have {Math.Ceiling(target - 1e-9) + run.Start.ReservedBank.GetValueOrDefault(sr.Item):N0} × {ItemName(sr.Item)} in the bank",
            StockReached sr => $"there is enough {ItemName(sr.Item)} for the plan",
            Stuck st => st.Why,
            AwayStarts => "you go away",
            _ when window is { } h && to >= h - 1e-9 => "the planning window ends",
            _ => "the plan changes activity",
        };
        string what = Label(first, key, production);
        if (planner.FightLoadout(first.FightLoadout, first.Training) is { } loadout)
            what += " · " + FightSetup(loadout);
        // Keep the item shortcut while showing the first supplier. A goal
        // reached before buying the upgrade needs no additional stock.
        var order = first.ForUpgrade is { } id
            ? run.Events.Select(e => e.Event).OfType<ActionTaken>().FirstOrDefault(a => a.Id == id)
            : null;
        return new WorldNextDto("run", what, to - first.From, until,
            order is null ? null : UpgradeStep(lk, run.Start, order).NeededItems);
    }

    private IReadOnlyList<Alternative> WithGear(IReadOnlyList<Alternative> alternatives, IReadOnlyList<PlanRow> rows) =>
        alternatives.Select(a =>
        {
            if (a.Step is SearchStep.Run r && rows.FirstOrDefault(x => x.RowId == r.RowId && x.Variant == r.Variant) is { } row
                && planner.FightLoadout(row.FightLoadout, row.Training) is { } gear)
                return a with { Name = $"{a.Name} · {FightSetup(gear)}" };
            return a;
        }).DistinctBy(a => (a.Name, a.Hours, a.Reason)).ToList();

    private static string FightSetup(OptimizeCandidateDto gear)
    {
        string? Item(string slot) => gear.Items.FirstOrDefault(i => i.Id == gear.Equipment.GetValueOrDefault(slot))?.Name;
        return string.Join(" · ", new[] { gear.Stance.Name, gear.Spell?.Name, Item("MelvorBase:Weapon") ?? "Unarmed", Item("MelvorBase:Ammo") }
            .OfType<string>().Concat(gear.Prayers.Select(p => p.Name).DefaultIfEmpty("prayers off")));
    }

    /// <summary>A row's name, with its skill when the plan gathers with another skill.</summary>
    private static string Label(WorldStretch s, string key, WorldGoal? production = null) =>
        (s.Name ?? s.RowId ?? "") + ((s.Skill != key || production is ProductGoal) && EntityOf(s.Skill) is { } e ? $" ({(s.EnemyId is null ? Skills.Name(e) : "Combat")})" : "");

    private WorldDeathPenaltyDto? DeathPenalty(CombatDeathPenalty? penalty) => penalty is { } p
        ? new(p.Slots, p.Protected, [.. p.Items.Select(i => new WorldLossSlotDto(i.Slot, lk.Ref("Item", i.Item), i.Stack))]) : null;

    private IReadOnlyList<PlanQuantityDto>? FirstAttack(WorldStretch s) =>
        CombatStock.FirstAttack(s) is { } inputs ? planner.Quantities(inputs) : null;

    private WorldLootDto? Loot(WorldStretch s)
    {
        if (s.FightXp is not { } xp || WorldCombat.DropOf(s.Skill) is not { } item) return null;
        return new WorldLootDto(new PlanQuantityDto(lk.Ref("Item", item), s.Gives.GetValueOrDefault(item)), s.Actions, planner.Quantities(s.Costs),
            FightXp(xp),
            [.. planner.Quantities(s.Gives).Where(q => q.Item.Id != item)], s.Slayer is { } gain ? SlayerGain(gain) : null,
            s.Loot?.Chance, s.Loot?.Min, s.Loot?.Max, s.DeathsPerHour)
        {
            DirectGp = s.FightGold, FirstAttack = FirstAttack(s),
            Loadout = planner.FightLoadout(s.FightLoadout, s.Training),
            DeathPenalty = DeathPenalty(s.DeathPenalty),
            PrayerBaseCost = s.Prayer.BaseCost,
            PrayerActivation = s.Prayer.ActivationCost,
        };
    }

    private List<PlanSkillXpDto> FightXp(IReadOnlyDictionary<string, double> xp, string? training = null) =>
        [.. xp.OrderByDescending(p => p.Key == training).ThenByDescending(p => p.Value)
            .Select(p => new PlanSkillXpDto(planner.SkillRef(p.Key), p.Value))];

    private WorldFightDto? Fight(WorldStretch s)
    {
        if (s.FightProgress is null && s.CombatAdvances is null && s.Training is null || s.FightXp is not { } xp) return null;
        bool guild = s.Skill.StartsWith(WorldCombat.TaskPrefix, StringComparison.Ordinal);
        // Plan and Following both lead with the skill being trained, even
        // when a short fight earns more side XP than the goal itself.
        string? training = s.Training is null ? null : WorldCombat.Entity(s.Skill);
        return new WorldFightDto(s.FightProgress ?? 0, s.Actions, planner.Quantities(s.Costs), FightXp(xp, training),
            planner.Quantities(s.Gives), planner.FightLoadout(s.FightLoadout, s.Training), guild ? s.CombatAdvances : null,
            guild ? null : s.CombatAdvances, s.Slayer is { } gain ? SlayerGain(gain) : null)
        {
            DirectGp = s.FightGold, FirstAttack = FirstAttack(s),
            PrayerBaseCost = s.Prayer.BaseCost, PrayerActivation = s.Prayer.ActivationCost,
            DeathsPerHour = s.DeathsPerHour, DeathPenalty = DeathPenalty(s.DeathPenalty),
            Dungeon = s.Dungeon is { } d ? new(lk.Ref("Dungeon", d.Id), lk.Ref("Enemy", d.Boss), d.Samples, d.Deadlines) : null,
        };
    }

    private static List<WorldTrainingRateDto>? GroupRates(WorldStretch step)
    {
        if (step.GroupStartXp is null || step.FightXp is null || step.Hours <= 0) return null;
        var rates = new List<WorldTrainingRateDto>();
        foreach (var (skill, from) in step.GroupStartXp)
        {
            double gained = step.FightXp.GetValueOrDefault(skill);
            if (!(gained > 0)) continue;
            // Undo floating point drift when summing stretches that landed exactly on a level.
            int end = ExperienceTable.LevelFromXp(Math.Round(from + gained, 6), Planner.LevelCap);
            rates.Add(new WorldTrainingRateDto(Skills.Name(skill), ExperienceTable.LevelFromXp(from, Planner.LevelCap),
                end, gained / step.Hours));
        }
        return rates;
    }

    // Row IDs overlap across skills and items. Resolve the same object as the calculator.
    // Combat already carries the enemy sprite on Work.Enemy.
    private string? ActivityIcon(WorldStretch s)
    {
        if (s.EnemyId is not null || s.RowId is null || calc.SourceType(s.Skill) is not { } type) return null;
        var source = s.Skill == "agility"
            ? lk.Data.Get("AgilityCourse", s.RowId.Split('/', 2)[0])
            : lk.Data.Get(type, s.RowId);
        if (source?.Icon is { } icon && icon != ToolHost.MissingArtwork) return icon;
        if (s.SupplyItem is { } item && lk.Data.Get("Item", item)?.Icon is { } product) return product;
        return EntityOf(s.Skill) is { } entity ? Skills.Icon(entity) : null;
    }

    private List<WorldStretchDto> Stretches(WorldRun run, string key, int limit = int.MaxValue, WorldGoal? production = null)
    {
        // Idle time spent on a purchase's detour says what it gets.
        var detours = run.Events.Where(e => e.Event is ActionTaken { Hours: > 0 }).Select(e => (e.Hours, (ActionTaken)e.Event)).ToList();
        // Inputs got by a recipe (no time): a line at the moment, before what runs then.
        var gets = run.Events.Where(e => e.Event is Converted or ActionTaken { Hours: <= 0 } || e.Supply?.Manual == true).Take(limit).Select(e => e.Event switch
        {
            LaneEvent => ManualSupply(e),
            Converted x => new WorldStretchDto(e.Hours, e.Hours, "get", x.Id, x.Description(), 0, 0, 0, true,
                Production: production is null || x.Costs is null ? null : ConversionStep(x, production),
                Outside: x.Id == Planner.BuySource ? new(lk.Ref("Item", x.Item), x.Uses) : null)
                { Work = Work(x, production is not null && x.Costs is not null), ActionIcon = lk.Data.Get("Item", x.Item)?.Icon },
            ActionTaken x => new WorldStretchDto(e.Hours, e.Hours, "get", x.Id,
                x.Id.StartsWith("guild:", StringComparison.Ordinal) ? $"Rank earned · {x.Label}" : $"{Upgrades.Verb(x.Id)} {x.Label}", 0, 0, 0, true)
            {
                ActionIcon = lk.Data.Get("ShopPurchase", x.Id)?.Icon,
                Payment = x is { CurrencyCosts: { } money, ItemCosts: { } items } && (money.Count > 0 || items.Count > 0)
                    ? [.. planner.Quantities(items), .. planner.Quantities(money)] : null,
                EquipItems = x.ItemCosts is { Count: > 0 } gear && Upgrades.Verb(x.Id) == "equip"
                    ? planner.Quantities(gear) : null,
            },
            _ => throw new InvalidOperationException(),
        }).ToList();
        var stretches = Runs();
        if (gets.Count == 0) return stretches;
        var all = new List<WorldStretchDto>(stretches.Count + gets.Count);
        int gi = 0;
        foreach (var s in stretches)
        {
            while (gi < gets.Count && gets[gi].From <= s.From + 1e-9) all.Add(gets[gi++]);
            all.Add(s);
        }
        all.AddRange(gets.Skip(gi));
        return all.Count > limit ? all.GetRange(0, limit) : all;

        List<WorldStretchDto> Runs() => [.. run.Merged().Take(limit).Select(s =>
        {
            if (s.Running)
            {
                var loot = Loot(s);
                var fight = Fight(s);
                var product = production is null || s.EnemyId is not null ? null : ProductionStep(s, key, production);
                return new WorldStretchDto(s.From, s.To, "run", s.RowId, Label(s, key, production), s.FromLevel, s.ToLevel, s.XpPerHour, s.Online,
                    loot, fight, product,
                    s.Meal is { } meal ? new WorldMealDto(s.Skill, meal.Item is { } food ? lk.Ref("Item", food) : null,
                        meal.Item is { } id ? s.Costs.GetValueOrDefault(id) : 0, meal.Risk, meal.KeepOne) : null)
                {
                    Encounter = s.EnemyId is null && s.HuntMethod is null ? null : s, GroupRates = GroupRates(s),
                    RankCredits = s.CompletedTasks?.Select(skillTasks.Credit).ToArray(),
                    ActionIcon = ActivityIcon(s), Work = Work(s, product is not null || fight is not null || loot is not null),
                };
            }
            if (s.SupplyItem is not null) return new WorldStretchDto(s.From, s.To, "wait", s.SupplyItem, s.Name, 0, 0, 0, s.Online);
            var got = detours.Where(d => d.Hours < s.To - 1e-9 && d.Hours + d.Item2.Hours > s.From + 1e-9)
                .Select(d => d.Item2).ToList();
            return got.Count > 0
                ? new WorldStretchDto(s.From, s.To, "detour", got.Count == 1 ? got[0].Id : null,
                    string.Join(", ", got.Select(d => d.Instruction)), s.FromLevel, s.ToLevel, 0, s.Online)
                    { ActionIcon = got.Count == 1 ? lk.Data.Get("ShopPurchase", got[0].Id)?.Icon : null }
                : new WorldStretchDto(s.From, s.To, "idle", s.RowId, s.Name, s.FromLevel, s.ToLevel, s.XpPerHour, s.Online);
        })];
    }

    /// <summary>An item's display name (its id when the data has none).</summary>
    private string ItemName(string id) => lk.Data.Get(id == PrayerRules.Points ? "Currency" : "Item", id)?.DisplayName ?? id[(id.IndexOf(':') + 1)..];

    /// <summary>The plan's choices that save something (half a minute or more), with what each saves.</summary>
    private static List<WorldChoiceDto> Why(IReadOnlyList<PlannedChoice> choices) =>
        [.. choices.Where(c => !double.IsFinite(c.SavesHours) || c.SavesHours >= 1.0 / 120).Select(c => new WorldChoiceDto(double.IsFinite(c.Hours) ? c.Hours : 0, c.What, double.IsFinite(c.SavesHours) ? c.SavesHours : 0))];

    private List<WorldAltDto> Alts(IReadOnlyList<Alternative> alts, double plan, string kind,
        IReadOnlyList<PlannedChoice>? choices = null) =>
        [.. alts.Where(a => kind == "row" ? a.Step is SearchStep.Run : a.Step is SearchStep.Buy)
            .Select(a => new WorldAltDto(kind, a.Step switch { SearchStep.Run r => r.RowId, SearchStep.Buy b => b.Upgrade.Id, _ => "" }, a.Name,
                a.Reached ? a.Hours : null, a.Reached && double.IsFinite(plan) ? a.Hours - plan : null,
                a.Step is SearchStep.Buy { Gather: false, DetourHours: var d } && double.IsFinite(d) ? d : null, a.Reason, a.EquipChance)
            {
                Variant = (a.Step as SearchStep.Run)?.Variant,
                Effect = a.Step is SearchStep.Buy { Upgrade.Id: var id } && id.StartsWith("astrology:", StringComparison.Ordinal)
                    && lk.Data.Get("AstrologyNode", id["astrology:".Length..]) is { } node
                    && node.Json.TryGetProperty("Bonuses", out var bonuses)
                    ? string.Join(", ", lk.Lines(bonuses).Select(line => line.Text)) : null,
                Requirements = a.Step is SearchStep.Buy { Upgrade: var u } && (u.Items.Count > 0 || u.Currencies.Count > 0)
                    ? [.. planner.Quantities(u.Items), .. planner.Quantities(u.Currencies)] : null,
                SavesHours = a.Step is SearchStep.Buy buy &&
                    choices?.FirstOrDefault(c => c.Step is SearchStep.Buy b && b.Upgrade.Id == buy.Upgrade.Id) is { } choice &&
                    double.IsFinite(choice.SavesHours) && choice.SavesHours > 0 ? choice.SavesHours : null,
            })
            .OrderBy(a => a.Hours ?? double.MaxValue)];
}

/// <summary>Item → hours to obtain one, each worked out on first use (the search asks for few of the game's items).</summary>
internal sealed class LazyHours(Func<string, double?> of) : IReadOnlyDictionary<string, double?>
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double?> _done = new(StringComparer.Ordinal);

    public bool TryGetValue(string key, out double? value)
    {
        if (!_done.TryGetValue(key, out value))
            lock (_done) value = _done.GetOrAdd(key, of); // the planner's rates are not safe to use from two threads at once
        return true;
    }

    public double? this[string key] => TryGetValue(key, out var v) ? v : null;
    public bool ContainsKey(string key) => true;
    public IEnumerable<string> Keys => _done.Keys;
    public IEnumerable<double?> Values => _done.Values;
    public int Count => _done.Count;
    public IEnumerator<KeyValuePair<string, double?>> GetEnumerator() => _done.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
