// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Calc.World;

/// <summary>
/// What an event means for the plan (EVENT_WORLD_MODEL §4.4): a rate change only changes numbers (never a branch
/// point), a decision may change what the player should do, a gap event starts or caps offline time.
/// </summary>
public enum EventKind { RateChange, Decision, Gap }

/// <summary>
/// A deterministic event. Events due at the same time fire in a fixed order (<see cref="Order"/>, then
/// <see cref="Key"/>, ordinal), so every run gives the same result:
/// <list type="number">
/// <item>level-ups (<see cref="LevelUp"/>), then technique level-ups: what the last action earned;</item>
/// <item>an input running out (<see cref="InputRunsOut"/>);</item>
/// <item>lane events (<see cref="LaneEvent"/>: a crop grown, a harvest, a ranching tick), by lane id, then
/// <see cref="InputAvailable"/> (what a lane brought lets a stalled activity run again);</item>
/// <item>Slayer completions in master order and joint combat targets reaching their counts (<see cref="TargetComplete"/>), then the goal being reached
/// (<see cref="GoalReached"/>), so it sees the new level and the harvest;</item>
/// <item>the offline cap (<see cref="OfflineCapReached"/>), an away period starting (<see cref="AwayStarts"/>),
/// the player coming back (<see cref="SessionStarts"/>);</item>
/// <item>nothing can run (<see cref="Stuck"/>).</item>
/// </list>
/// </summary>
public abstract record WorldEvent
{
    public abstract EventKind Kind { get; }
    /// <summary>Fires before events with a higher order due at the same time.</summary>
    public abstract int Order { get; }
    /// <summary>Second tie key (ordinal).</summary>
    public abstract string Key { get; }

    /// <summary>The documented tie order: <see cref="Order"/>, then <see cref="Key"/>.</summary>
    public static int Compare(WorldEvent a, WorldEvent b) =>
        a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Key, b.Key);
}

/// <summary>
/// <paramref name="Skill"/> (an entity) reaches <paramref name="Level"/>. A rate change, unless actions unlock at that
/// level (<paramref name="Unlocks"/>, row ids): then a decision.
/// </summary>
public sealed record LevelUp(string Skill, int Level, IReadOnlyList<string> Unlocks) : WorldEvent
{
    /// <summary>A combat skill can change the best enemy or equipment even without unlocking a skilling row.</summary>
    public bool ReviewTraining { get; init; }
    public override EventKind Kind => ReviewTraining || Unlocks.Count > 0 ? EventKind.Decision : EventKind.RateChange;
    public override int Order => 0;
    public override string Key => Skill;
}

/// <summary>An Agility technique reaches <paramref name="Level"/> (obstacle difficulty changes the course's rates).</summary>
public sealed record TechniqueLevelUp(string Technique, int Level) : WorldEvent
{
    public override EventKind Kind => EventKind.RateChange;
    public override int Order => 1;
    public override string Key => Technique;
}

/// <summary>One animal gains a Hunting journal level. Its bonuses can change from the next catch.</summary>
public sealed record JournalLevelUp(string Animal, int Level) : WorldEvent
{
    public override EventKind Kind => EventKind.RateChange;
    public override int Order => 1;
    public override string Key => Animal;
}

/// <summary>The bank or wallet can no longer pay for another action.</summary>
public sealed record InputRunsOut(string Item) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 2;
    public override string Key => Item;
}

/// <summary>
/// A stochastic drop that matters to a decision (a watched item, the goal's item) arrived: <paramref name="Quantity"/>
/// (the drop's mean quantity) goes into the bank. Forked, never in a deterministic batch.
/// </summary>
public sealed record RareDrop(string Item, double Quantity) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 2;
    public override string Key => "drop|" + Item;
}

/// <summary>
/// The player died doing <paramref name="Skill"/>'s activity (Thieving): the activity stops. Online the player starts
/// again at once; in an offline gap nothing runs until they are back. Forked.
/// </summary>
public sealed record Died(string Skill) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 2;
    public override string Key => "died|" + Skill;
}

/// <summary>
/// An event of a lane (a farming plot, the ranching timers) running on its own clock beside the active action. Lane
/// events due together fire in lane id order, then by <see cref="Step"/>.
/// </summary>
public abstract record LaneEvent(string Lane) : WorldEvent
{
    public override int Order => 3;
    public override string Key => Lane + "|" + Step.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Order among one lane's events due together.</summary>
    protected virtual int Step => 0;
}

/// <summary>
/// The stalled activity can run again: what a lane brought (a harvest, a ranching tick) covers another action's
/// inputs. A decision: the activity resumes unless the policy picks another.
/// </summary>
/// <summary>
/// A gathering stretch (an input of the chosen activity made by another row, EVENT_WORLD_MODEL multi-skill plans) has
/// supplied enough of <paramref name="Item"/> in the bank or wallet for the chosen activity to resume.
/// </summary>
public sealed record StockReached(string Item) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 4;
    public override string Key => "stock|" + Item;
}

/// <summary>A recipe's lifetime output requirement is checked after the entire batch lands.</summary>
public sealed record RecipeThreshold(string Statistic, string Item, double Target) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 4;
    public override string Key => "recipe|" + Statistic;
    internal bool Met(WorldSnapshot w) => w.Statistics.GetValueOrDefault(Statistic) >= Target;
}

/// <summary>Last whole action for this group of Guild tasks.</summary>
public sealed record GuildWorkDone(string RowId, string Rank) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 4;
    public override string Key => "guild|" + RowId;
}

public sealed record InputAvailable(string Item) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 4;
    public override string Key => Item;
}

/// <summary>
/// The player took an action at a choice (<paramref name="Id"/>: an upgrade bought, <paramref name="Label"/> for people);
/// any detour it needs (getting what it costs) runs until <see cref="DetourEnds"/>.
/// </summary>
public sealed record ActionTaken(string Id, string Label, double Hours) : WorldEvent
{
    /// <summary>Set only when an activity actually earns the advertised Guild rank.</summary>
    internal string? GuildSkill { get; init; }
    public IReadOnlyDictionary<string, double>? ItemCosts { get; init; }
    public IReadOnlyDictionary<string, double>? CurrencyCosts { get; init; }
    public string Instruction => Upgrades.Instruction(Id, Label, Hours);
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 4;
    public override string Key => "action|" + Id;
}

/// <summary>
/// An input got from a recipe at a choice, at no time (an item upgrade, an openable, a shop purchase): <paramref name="Uses"/>
/// of recipe <paramref name="Id"/> for <paramref name="Item"/>, paid from the bank and currencies. Recorded, never due.
/// </summary>
public sealed record Converted(string Id, string Label, string Item, double Uses) : WorldEvent
{
    // Keep the recipe for reporting bills on combat examples without
    // allocating scaled dictionaries in every combat trial.
    [System.Text.Json.Serialization.JsonIgnore]
    public PlanRecipe? Recipe { get; init; }
    internal double GoldSpent { get; init; }
    internal bool FightSupply { get; init; }
    public override EventKind Kind => EventKind.RateChange;
    public override int Order => 4;
    public override string Key => "convert|" + Id;
    public IReadOnlyDictionary<string, double>? Costs { get; init; }
    public IReadOnlyDictionary<string, double>? Gives { get; init; }
    public IReadOnlyDictionary<string, double>? Currencies { get; init; }

    public string Description()
    {
        string text = Label.StartsWith("Shop: ", StringComparison.Ordinal) ? "Buy " + Label["Shop: ".Length..] : Label;
        return $"{text} ({Uses:N0}×)";
    }
}

/// <summary>The detour an action needed is over (<paramref name="Id"/>: the action's): the player chooses again.</summary>
public sealed record DetourEnds(string Id) : WorldEvent
{
    internal double GoldSpent { get; init; }
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 4;
    public override string Key => "detour|" + Id;
}

/// <summary>The run's goal is reached.</summary>
public sealed record GoalReached(string Goal) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 6;
    public override string Key => Goal;
}

/// <summary>
/// One of several joint combat targets (kill goals) reached its count: the fight that was best for the remaining ones
/// may change, so a decision.
/// </summary>
public sealed record TargetComplete(string GoalId) : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 5;
    public override string Key => GoalId;
}

/// <summary>Offline progress stops: the gap has lasted the offline cap (24 h plus <c>FlatOfflineTime</c>).</summary>
public sealed record OfflineCapReached : WorldEvent
{
    public override EventKind Kind => EventKind.Gap;
    public override int Order => 7;
    public override string Key => "";
}

/// <summary>The player goes away for <paramref name="Hours"/>: the activity chosen now runs through the gap.</summary>
public sealed record AwayStarts(double Hours) : WorldEvent
{
    public override EventKind Kind => EventKind.Gap;
    public override int Order => 8;
    public override string Key => "";
}

/// <summary>The player is back after an away period: choices deferred during the gap can be made now.</summary>
public sealed record SessionStarts : WorldEvent
{
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 9;
    public override string Key => "";
}

/// <summary>Nothing can run and nothing is scheduled: the run ends short of its goal.</summary>
public sealed record Stuck(string Why) : WorldEvent
{
    /// <summary>Absolute item goals to cover missing supplies and any protected stock.</summary>
    public IReadOnlyDictionary<string, double>? StockTargets { get; init; }
    /// <summary>Recipe ingredients without a usable supplier at the last decision.</summary>
    public IReadOnlyList<string>? UnavailableIngredients { get; init; }
    internal const string Limit = "too many events";
    internal const string DateLimit = "forecast exceeds the supported date range";
    public override EventKind Kind => EventKind.Decision;
    public override int Order => 10;
    public override string Key => Why;
}

/// <summary>What a run of one skill stops on (the planner's <c>Stop</c>).</summary>
public abstract record WorldGoal
{
    /// <summary>A named skilling task whose absolute progress comes from each save.</summary>
    public GuildWork? Work { get; init; }

    internal bool TrainsCombat => this is CombatLevelSet || this is Xp x && WorldCombat.Skills.Any(s => s.Entity == x.Skill);

    /// <summary>A skill (entity) reaches an XP total.</summary>
    public sealed record Xp(string Skill, double Total) : WorldGoal
    {
        /// <summary>Limit training to these activities. XP from supplies and saved progress still counts.</summary>
        public IReadOnlySet<string>? RowIds { get; init; }

        /// <summary>Pick the activity by training XP/h alone. The run still pays for its inputs.</summary>
        public bool FastestXp { get; init; }
    }
    /// <summary>An Agility technique reaches an XP total.</summary>
    public sealed record Technique(string Id, double Total) : WorldGoal
    {
        internal double Rate(PlanRow row) => row.Progress?.GetValueOrDefault(Id) ?? 0;
    }
    /// <summary>This many actions done in the run. When rows are specified, any listed row or its variants count.</summary>
    public sealed record Actions(double Count) : WorldGoal
    {
        public IReadOnlySet<string>? RowIds { get; init; }

        internal double Rate(PlanRow row) => Work?.Rate(row) ?? row.ActionsPerHour;
    }
    /// <summary>Additional kills, HP damage, qualifying hits or evades in the requested fights.</summary>
    public sealed record Combat(CombatTarget Target, GuildTaskCounter? GuildTask = null) : WorldGoal
    {
        /// <summary>The saved task has an absolute goal. A manual goal counts from the first observed save.</summary>
        public double Total => GuildTask?.Max ?? Target.Need;

        public Combat Remaining(double done) => this with { Target = Target with { Need = Math.Max(0, Total - done) } };
    }
    /// <summary>This many of an item made in the run.</summary>
    public sealed record Made(string Item, double Quantity) : WorldGoal;

    // A simulator can request a whole batch of supplies before applying its
    // own measured catches and costs. No fake production or extra action.
    internal sealed record Stock(IReadOnlyDictionary<string, double> Items) : WorldGoal
    {
        public bool Ready(WorldSnapshot w) => Items.All(i => w.Stock(i.Key) + 1e-9 >= i.Value);
    }

    /// <summary>Only the main activity uses the target's search constraints. Suppliers use ordinary rows.</summary>
    public IReadOnlyList<PlanRow> Rows(IWorldRates rates, WorldSnapshot world, string key) => this switch
    {
        CombatLevelSet set => set.Fights(rates, world),
        Combat c => WorldSlayer.TaskRows(rates, world, c.Target),
        SlayerGoal s => s.Fights(rates, world),
        PairedFights g => g.Fights(rates, world),
        ProductGoal { Recipe: not null } or Stock => [],
        ProductGoal g => [.. rates.Rows(world, key).Where(r => r.Gives.GetValueOrDefault(g.Item) > 0 && rates.AllowsSource(g.Item, key, r))],
        Xp { RowIds: { } allowed } => [.. rates.Rows(world, key).Where(r => allowed.Contains(r.RowId))],
        Actions { RowIds: { } ids } => [.. rates.Rows(world, key).Where(r => ids.Contains(r.RowId))],
        Technique t => [.. rates.Rows(world, key).Where(r => t.Rate(r) > 0)],
        TechniqueSet set => set.Paths(world, rates.Rows(world, key)),
        _ => rates.Rows(world, key),
    };

    // Keep locked rows for unlock events, and the previous activity for offline replay.
    // Only narrow the rows when the player can actually choose or compare activities.
    public IReadOnlyList<PlanRow> Choices(IReadOnlyList<PlanRow> rows) =>
        this is not Xp { FastestXp: true } ? rows : Planner.PickFastest(rows) is { } fastest ? [fastest] : [];

    /// <summary>A short name for <see cref="GoalReached"/>.</summary>
    public string Name => this switch
    {
        { Work: { } task } => $"guild:{task.Id}",
        Xp x => $"xp:{x.Skill}",
        Technique t => $"technique:{t.Id}",
        GuildRankGoal rank => $"rank:{rank.RankId}",
        TechniqueSet => "techniques",
        CombatLevelSet => "combat levels",
        Stock => "supplies",
        Actions => "actions",
        Combat c => c.Target.Measure,
        SlayerGoal s => s.Key,
        PairedFights => CombatLoop.GoalName,
        ProductGoal p => $"{(p.Gain ? "gain" : "stock")}:{p.Item}",
        Made m => $"made:{m.Item}",
        _ => "goal",
    };
}

/// <summary>A declared away period: from <paramref name="Start"/> hours into the run, for <paramref name="Hours"/>.</summary>
public readonly record struct AwayPeriod(double Start, double Hours)
{
    // A save partway through this gap already fixed the activity and used some of the cap.
    internal (HoldPolicy Activity, double Elapsed)? InProgress { get; init; }
}

/// <summary>The offline-progress cap (FINDINGS §21): <c>max(base, base + FlatOfflineTime)</c>, base 24 h, the stat in ms.</summary>
public static class OfflineCap
{
    public const double BaseHours = 24;
    public const string Stat = "FlatOfflineTime";

    /// <summary>The cap in hours from the counted <c>FlatOfflineTime</c> modifiers.</summary>
    public static double Hours(ModifierSet modifiers)
    {
        double flatMs = modifiers.Entries.Where(e => e.Name == Stat && e.Unevaluated is null).Sum(e => e.Value);
        return Math.Max(BaseHours, BaseHours + flatMs / 3_600_000d);
    }
}

/// <summary>Which technique level-ups fire events.</summary>
public enum TechniqueEvents
{
    /// <summary>Every technique the running course trains (its rates change at each).</summary>
    All,
    /// <summary>Only the goal's technique: what today's planner re-picks at (used by the equivalence gate).</summary>
    GoalOnly,
}

/// <summary>Settings of one event-loop run.</summary>
public sealed record LoopOptions
{
    /// <summary>
    /// Count whole actions, as the game grants XP: the time to a threshold is <c>⌈gap / gain per action⌉</c> actions,
    /// and an input lasts <c>⌊stock / cost per action⌋</c>. False: fractional actions, as today's planner.
    /// </summary>
    public bool WholeActions { get; init; }
    /// <summary>Use small banked stacks first when they beat pricing the whole level.</summary>
    internal bool StockFirst { get; init; }
    /// <summary>Stock the full craft order before switching back, including intermediate recipes.</summary>
    internal bool GroupRefills { get; init; }
    /// <summary>XP ranges of the selected recipes when replaying a grouped training plan.</summary>
    internal IReadOnlyList<SupplyBatches.CraftOrder>? CraftOrders { get; init; }
    /// <summary>Gather through an incidental promotion. Its bonuses still begin at the earning action.</summary>
    internal bool GatherPastRank { get; init; }
    /// <summary>Credit activities and combat toward the player's Guild tasks.</summary>
    public GuildProgress? GuildProgress { get; init; }
    /// <summary>One sample of future assignments. Absent for plans that only credit known tasks.</summary>
    public SlayerDraws? Slayer { get; init; }
    /// <summary>Declared away periods, in run hours (sorted by start, not overlapping).</summary>
    public IReadOnlyList<AwayPeriod> Away { get; init; } = [];
    /// <summary>Offline progress stops after this long in a gap (see <see cref="OfflineCap.Hours"/>).</summary>
    public double OfflineCapHours { get; init; } = OfflineCap.BaseHours;
    /// <summary>Items that are free and unlimited (the plan's whitelist): never taken from the bank, never run out.</summary>
    public Func<string, bool>? IsFree { get; init; }
    public TechniqueEvents Techniques { get; init; } = TechniqueEvents.All;
    /// <summary>The run stops here even if the goal is not reached.</summary>
    public double HorizonHours { get; init; } = double.PositiveInfinity;
    /// <summary>In advance mode, only gather what can be used before the window closes.</summary>
    internal bool FitSuppliesToHorizon { get; init; }
    /// <summary>Following plays to the level but preserves the window's supply budget for the opening fights.</summary>
    internal double TrainingWindowHours { get; init; }
    public int MaxEvents { get; init; } = 20_000;
    /// <summary>Lanes running beside the active action (farming plots, ranching), on their own clocks.</summary>
    public IReadOnlyList<ILane> Lanes { get; init; } = [];
    /// <summary>Explicit item sources that can run during other activities.</summary>
    public SavedSupplies? Passive { get; init; }

    /// <summary>
    /// Skills (keys) whose rows may make what the chosen activity lacks: an input running short is gathered first, by the
    /// row that gets it in the fewest hours (its own inputs gathered the same way), up to what the activity needs until
    /// its skill's next decision.
    /// </summary>
    public IReadOnlyList<string> Suppliers { get; init; } = [];
    /// <summary>Time from scratch per ingredient, used only to compare payments that can be made now.</summary>
    public IReadOnlyDictionary<string, double?>? ReplacementHours { get; init; }

    /// <summary>Also consider fights for skilling inputs. Supplies for a fight must come from outside combat.</summary>
    public bool CombatSuppliers { get; init; }
    /// <summary>When set, put combat consumables missing from the bank on the shopping list.</summary>
    public FightShopping? FightShopping { get; init; }
    /// <summary>Check joint stock before starting a fixed kill goal. Absent for replay and unmeasured plans.</summary>
    public KillSupplies? KillSupplies { get; init; }
    /// <summary>When selected, plan enough paid traps and bait for missed attempts on each ordinary hunt.</summary>
    public HuntingOrders? HuntingOrders { get; init; }
    /// <summary>Skills for gear and shop orders, including when ordinary action inputs are free.</summary>
    public IReadOnlyList<string>? EquipmentSuppliers { get; init; }
    internal bool GatherUpgrades => EquipmentSuppliers is not null;
    internal bool HasSuppliers => Suppliers.Count > 0 || CombatSuppliers || FightShopping is not null;
    /// <summary>A fight already gathering materials at the observed save.</summary>
    internal WorldStretch? SupplyFight { get; init; }
    /// <summary>A recommended setup confirmed by the save. Recheck it before deciding to change equipment.</summary>
    internal WorldStretch? TrainingFight { get; init; }
}
