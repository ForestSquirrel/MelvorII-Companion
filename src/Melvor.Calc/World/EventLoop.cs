// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Concurrent;
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// A stretch of the run between two event times: the activity (null row: nothing ran — stalled, or capped offline),
/// run hours <see cref="From"/>–<see cref="To"/>, the skill's levels, XP per hour, actions, items made and spent, and
/// whether the player was online.
/// </summary>
public sealed record WorldStretch(string Skill, string? RowId, string? Name, string? Variant, double From, double To, int FromLevel, int ToLevel,
    double XpPerHour, double Actions, IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs, bool Online)
{
    public double Hours => To - From;
    public bool Running => RowId is not null;
    public SkillMeal? Meal { get; init; }
    /// <summary>Stock needed to begin this stretch. Expected consumption stays in Costs.</summary>
    public IReadOnlyDictionary<string, double>? Ingredients { get; init; }
    /// <summary>A Thieving item paid in whole stacks, including a zero on a miss.</summary>
    public string? RolledItem { get; init; }
    public string? EnemyId { get; init; }
    public DungeonStep? Dungeon { get; init; }
    /// <summary>XP gained in a fight for loot or a combat target, including every skill the fight trains.</summary>
    public IReadOnlyDictionary<string, double>? FightXp { get; init; }
    /// <summary>Expected GP credited directly by a fight, without selling any loot.</summary>
    public double FightGold { get; init; }
    /// <summary>XP at the start of a shared training fight. Merged fights retain the first start.</summary>
    public IReadOnlyDictionary<string, double>? GroupStartXp { get; init; }
    public double? FightProgress { get; init; }
    public PrayerUsage Prayer { get; init; }
    /// <summary>Expected credit earned towards the named skilling task during this stretch.</summary>
    public IReadOnlyList<string>? CompletedTasks { get; init; }
    public double? TaskProgress { get; init; }
    public StudyKnowledge? Knowledge { get; init; }
    public HuntStep? Hunt { get; init; }
    public HuntingMethod? HuntMethod { get; init; }
    internal HuntSupplies? HuntSupplies { get; init; }
    public double? ObservationChance { get; init; }
    public IReadOnlyDictionary<string, double>? TechniqueCredit { get; init; }
    public SlayerGain? Slayer { get; init; }
    public double DeathsPerHour { get; init; }
    public CombatDeathPenalty? DeathPenalty { get; init; }
    internal CombatReplay? Replay { get; init; }
    internal string? FightFood { get; init; }
    internal CombatSetupInput? CombatSetup => Replay?.WithFood(FightFood);
    internal IReadOnlyDictionary<string, long>? OpeningSupplies { get; init; }
    internal bool CountKills { get; init; }
    internal ActivityOdds? CombatOdds { get; init; }
    public CombatDrop? Loot => CombatOdds?.Loot;
    public string? FightLoadout { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public OptimizerCandidate? Training { get; init; }
    public IReadOnlyDictionary<string, double>? CombatAdvances { get; init; }
    /// <summary>Stock the gathering row was asked to reach, including any already in the bank.</summary>
    public double? StockTarget { get; init; }
    /// <summary>Ingredient this row was gathering. Other outputs are incidental.</summary>
    public string? SupplyItem { get; init; }
    /// <summary>The upgrade this activity is supplying, if any.</summary>
    public string? ForUpgrade { get; init; }
}

/// <summary>
/// An event that fired, at run hour <see cref="Hours"/>, with the snapshot inputs its handler touched (what drives rate
/// re-calculation and the explanation of the step). <see cref="Deferred"/>: a decision that fell in an offline gap,
/// so its choice waited for the player's return.
/// </summary>
public sealed record TimedEvent(double Hours, WorldEvent Event, IReadOnlySet<WorldInput> Touched, bool Deferred = false)
{
    public SupplyChange? Supply { get; init; }
}

/// <summary>The outcome of a run: start and end snapshots, stretches, the events in order, and whether the goal was reached.</summary>
public sealed record WorldRun(WorldSnapshot Start, WorldSnapshot End, IReadOnlyList<WorldStretch> Stretches, IReadOnlyList<TimedEvent> Events,
    bool Reached, double Hours)
{
    /// <summary>A planned promotion shortened a supply order in this run.</summary>
    internal bool SupplyToRank { get; init; }

    /// <summary>A purchase, upgrade or supply recipe that must happen before the first activity.</summary>
    public WorldEvent? InitialAction() =>
        Events.FirstOrDefault(e => e.Hours <= 1e-9 && e.Event is ActionTaken or Converted)?.Event;

    /// <summary>A manual harvest or planting due now, or an initial wait for a real production event.</summary>
    public (string Label, double Hours)? FirstSupply()
    {
        foreach (var e in Events)
        {
            if (e.Hours > 1e-9) break;
            if (e.Supply is { Manual: true } action) return (action.Label, 0);
            if (e.Event is ActionTaken or Converted) return null;
        }
        if (Stretches.FirstOrDefault() is not { Running: false, SupplyItem: not null, Name: { } label }) return null;
        return (label, Merged()[0].Hours);
    }

    /// <summary>
    /// Exposure to at least one death over this route's loot fights. Start each setup at
    /// full health. A level boundary or a stop to gather ammunition does not refill health.
    /// </summary>
    public double? LootDeathChance()
    {
        double? logSurvival = null;
        foreach (var group in Stretches.Where(s => s.CombatOdds is { DeathsPerHour: > 0 })
            .GroupBy(s => (s.EnemyId, s.CombatOdds!.DeathsPerHour, s.CombatOdds.DeathTime)))
        {
            double died = group.First().CombatOdds!.DiedBy(group.Sum(s => s.Hours));
            logSurvival = (logSurvival ?? 0) + double.LogP1(-died);
        }
        return logSurvival is { } log ? -double.ExpM1(log) : null;
    }

    private static bool SameSetup(WorldStretch a, WorldStretch s) =>
        a.Skill == s.Skill && a.RowId == s.RowId && a.Variant == s.Variant
        && a.EnemyId == s.EnemyId && a.FightLoadout == s.FightLoadout && a.FightFood == s.FightFood && a.Online == s.Online && a.Meal == s.Meal
        && a.Prayer.BaseCost == s.Prayer.BaseCost && a.Prayer.ActivationCost == s.Prayer.ActivationCost
        && a.HuntMethod == s.HuntMethod && a.Hunt is null && s.Hunt is null && a.ObservationChance == s.ObservationChance
        && a.ForUpgrade == s.ForUpgrade && a.SupplyItem == s.SupplyItem && a.Loot == s.Loot && a.RolledItem == s.RolledItem
        && a.DeathsPerHour == s.DeathsPerHour && a.CombatOdds?.DeathTime == s.CombatOdds?.DeathTime;

    // A level-up can split a single fight into several calculations.
    // Ask for each missing item once at its first shortage until the
    // setup changes or the player has to take another action.
    internal WorldRun CombineRefills()
    {
        if (Stretches.Count < 2 || !Events.Any(e => e.Event is Converted { FightSupply: true })) return this;
        var events = new List<TimedEvent>(Events.Count);
        var orders = new Dictionary<string, int>(StringComparer.Ordinal);
        int i = 0;
        foreach (var e in Events)
        {
            if (e.Event is Converted { FightSupply: true } refill)
            {
                while (i + 1 < Stretches.Count && Stretches[i + 1].From <= e.Hours)
                {
                    if (!SameSetup(Stretches[i], Stretches[i + 1])) orders.Clear();
                    i++;
                }
                if (orders.TryGetValue(refill.Item, out int index))
                {
                    var first = events[index];
                    var previous = (Converted)first.Event;
                    double total = previous.Uses + refill.Uses;
                    events[index] = first with { Event = previous with
                    {
                        Uses = total,
                        Gives = previous.Gives is null ? null : new Dictionary<string, double> { [refill.Item] = total },
                    } };
                    continue;
                }
                orders.Add(refill.Item, events.Count);
            }
            else if (e.Supply?.Manual == true || e.Event is not (LevelUp or TechniqueLevelUp or JournalLevelUp or InputRunsOut))
                orders.Clear();
            events.Add(e);
        }
        return events.Count == Events.Count ? this : this with { Events = events };
    }

    /// <summary>Consecutive stretches of the same setup, separated by any actions the player needs to take.</summary>
    public IReadOnlyList<WorldStretch> Merged()
    {
        var list = new List<WorldStretch>();
        // A zero-time recipe can replenish ammo in the middle of the same fight. Joining across
        // it puts the instruction after the entire fight, including the kills that needed it.
        var stops = Events.Where(e => e.Event is ActionTaken or Converted or TargetComplete or SlayerCompleted || e.Supply?.Manual == true)
            .Select(e => e.Hours).ToHashSet();
        foreach (var s in Stretches)
        {
            if (s.Hours <= 0 && s.Actions <= 0) continue;
            if (list.Count > 0 && list[^1].CompletedTasks is null && !stops.Contains(s.From) && list[^1] is var a && SameSetup(a, s))
            {
                double hours = a.Hours + s.Hours;
                list[^1] = a with
                {
                    To = s.To, ToLevel = s.ToLevel, Actions = a.Actions + s.Actions,
                    XpPerHour = hours > 0 ? (a.XpPerHour * a.Hours + s.XpPerHour * s.Hours) / hours : s.XpPerHour,
                    Gives = Plus(a.Gives, s.Gives), Costs = Plus(a.Costs, s.Costs),
                    Ingredients = MergeIngredients(a, s),
                    HuntSupplies = HuntSupplies.Merge(a, s),
                    FightXp = a.FightXp is { } xp && s.FightXp is { } more ? Plus(xp, more) : a.FightXp,
                    FightGold = a.FightGold + s.FightGold,
                    FightProgress = a.FightProgress + s.FightProgress,
                    CountKills = a.CountKills && s.CountKills,
                    CompletedTasks = s.CompletedTasks,
                    TaskProgress = a.TaskProgress + s.TaskProgress,
                    Knowledge = a.Knowledge is { } before && s.Knowledge is { } after ? new(before.From, after.To) : null,
                    TechniqueCredit = a.TechniqueCredit is { } credit && s.TechniqueCredit is { } other ? Plus(credit, other) : a.TechniqueCredit,
                    Slayer = a.Slayer is { } x && s.Slayer is { } y
                        ? new SlayerGain(x.PaidKills + y.PaidKills, x.Xp + y.Xp, x.Coins + y.Coins, Plus(x.Progress, y.Progress)) : a.Slayer ?? s.Slayer,
                    CombatAdvances = a.CombatAdvances is { } advanced && s.CombatAdvances is { } next ? Plus(advanced, next) : a.CombatAdvances,
                };
            }
            else list.Add(s);
        }
        return list;
    }

    // Each segment checks a full first payment. Across a level boundary,
    // the same surplus can still cover the next payment. Add earlier
    // consumption once and keep the largest requirement seen so far.
    private static IReadOnlyDictionary<string, double>? MergeIngredients(WorldStretch first, WorldStretch next)
    {
        if (next.Ingredients is not { } bill) return first.Ingredients;
        var ready = first.Ingredients is { } prior ? new Dictionary<string, double>(prior, StringComparer.Ordinal)
            : new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, need) in bill)
        {
            double spent = first.Costs.GetValueOrDefault(id) - first.Gives.GetValueOrDefault(id);
            ready[id] = Math.Max(ready.GetValueOrDefault(id), spent + need);
        }
        return ready;
    }

    private static Dictionary<string, double> Plus(IReadOnlyDictionary<string, double> a, IReadOnlyDictionary<string, double> b)
    {
        var sum = new Dictionary<string, double>(a, StringComparer.Ordinal);
        foreach (var (k, v) in b) sum[k] = sum.GetValueOrDefault(k) + v;
        return sum;
    }
}

/// <summary>
/// The deterministic event core (EVENT_WORLD_MODEL §4.4–4.6), one activity at a time: from a snapshot, find the next
/// event of the running activity and of the away schedule in closed form, write the flows out to it, run the handlers
/// of every event due then (in the tie order of <see cref="WorldEvent"/>), let the policy choose, repeat until the goal,
/// the horizon, or nothing can run.
/// </summary>
public static class EventLoop
{
    /// <summary>Events due within this relative distance of the earliest fire together.</summary>
    private const double TieTolerance = 1e-9;

    /// <summary>The loop's session state beside the snapshot: online or in a gap, and the gap's bounds.</summary>
    private sealed record Session(bool Online, bool Capped, double GapStart, double GapEnd, int NextAway);

    public static WorldRun Run(WorldSnapshot start, IWorldRates rates, string skillKey, WorldGoal goal, IActivityPolicy policy, LoopOptions? options = null)
    {
        var r = new Runner(start, rates, skillKey, goal, policy, options ?? new LoopOptions());
        while (r.Prepare() is { } next) r.Apply(next);
        return r.Result();
    }

    // Reserve time for the activity and each input shortfall. In order of depletion,
    // solve budget = hours + sum(price * (hours * use - stock)) for the active costs.
    // Both setup selection and actual gathering need the same estimate.
    internal static double WindowBatch(WorldSnapshot world, PlanRow row, double budget,
        Func<string, bool>? free, Func<string, double?>? priceOf, FightShopping? shopping = null)
    {
        if (priceOf is null || row.Costs.Count == 0) return budget;
        // Buy enough to start the first craft or attack, even at 100%
        // preservation. Count that purchase only once in the budget.
        if ((row.RecipeInputs ?? row.Replay?.FirstAttack) is { } bill)
            foreach (var (id, required) in bill)
            {
                double missing = required - Math.Max(0, world.Stock(id));
                if (missing > 1e-9 && free?.Invoke(id) != true && shopping?.Covers(row, id) != true
                    && priceOf(id) is { } price) budget -= missing * price;
            }
        if (budget <= 0) return 0;
        double Available(string id, double use)
        {
            double stock = Math.Max(0, world.Stock(id));
            double first = row.Required(id);
            if (first <= 0) return stock;
            if (row.RecipeInputs is null) return Math.Max(first, stock);
            if (row.ActionsPerHour <= 0) return stock;
            return Math.Max(0, stock - first) + Math.Min(first, use / row.ActionsPerHour);
        }
        double perHour = 1;
        foreach (var (item, use) in row.Costs.Where(k => k.Value > 0 && free?.Invoke(k.Key) != true)
            .OrderBy(k => Available(k.Key, k.Value) / k.Value))
        {
            double have = Available(item, use);
            if (have >= budget * use / perHour) break;
            if (shopping?.Covers(row, item) == true || priceOf(item) is not { } price) continue;
            budget += have * price;
            perHour += use * price;
        }
        double hours = budget / perHour;
        return row.RecipeInputs is { Count: > 0 } && row.ActionsPerHour > 0
            ? Math.Floor(hours * row.ActionsPerHour + 1e-9) / row.ActionsPerHour : hours;
    }

    /// <summary>
    /// The next step of a run: <see cref="Dt"/> hours to the earliest deterministic events (<see cref="Batch"/>, in tie
    /// order), whether the activity runs until then, and the input it lacked at the start (null: none).
    /// </summary>
    internal sealed record Step(double Dt, IReadOnlyList<WorldEvent> Batch, bool Running, string? Short, LaneView View);

    /// <summary>
    /// One run of the loop as a resumable state: <see cref="Prepare"/> finds the next step, <see cref="Apply"/> takes it.
    /// Between the two, a forked run (<see cref="ForkLoop"/>) may copy the state (<see cref="Clone"/>), write the flows
    /// out part of the way (<see cref="AdvanceBy"/>) and fire a stochastic event there (<see cref="Inject"/>).
    /// </summary>
    internal sealed class Runner
    {
        public WorldSnapshot Start { get; }
        public IWorldRates Rates { get; set; }
        public string SkillKey { get; }
        public WorldGoal Goal { get; }
        public IActivityPolicy Policy { get; private set; }
        private readonly LoopOptions _options;
        private readonly bool _training;
        public LoopOptions O => _order?.Whole ?? (_guild is null ? _options : WholeTiming);
        public string? Entity { get; }
        private readonly Func<string, bool> _isFree;
        private readonly Dictionary<string, ILane> _lanes;
        private readonly IReadOnlyList<ILane> _passive;
        private SavedSupplies.Order? _waiting;
        private Dictionary<string, double>? _crops;
        private List<WorldStretch> _stretches = [];
        private List<TimedEvent> _events = [];
        private bool _timingOnly;
        private bool _supplyToRank;
        public WorldSnapshot S { get; private set; }
        public double T { get; private set; }
        public double Counter { get; private set; }
        private double? _mealHp;
        private double _phase;
        private Session _session;
        private IReadOnlyList<PlanRow> _rows = [];
        public PlanRow? Row { get; private set; }
        public bool Reached { get; private set; }
        public bool Finished { get; private set; }
        private int _guard;
        /// <summary>A detour runs until this run hour (NaN: none); <see cref="_pending"/> is its action.</summary>
        private double _busyUntil = double.NaN;
        private WorldAction? _pending;
        private sealed record UpgradeOrder(WorldAction Action, PlanRow Materials, LoopOptions Whole)
        {
            public Upgrade Upgrade => Action.Upgrade!;
        }
        private UpgradeOrder? _order;
        private GuildRoute? _guild;
        private IWorldRates SupplyRates => _order is null ? Rates : Rates.EquipmentSources;

        // Free action inputs do not grant an outfit, the pieces of a key or shop
        // tokens. Pay upgrade orders and their recipes from actual stock.
        private Func<string, bool> RecipeFree => _order is null ? _isFree : static _ => false;
        /// <summary>
        /// Gathering: <see cref="Row"/> is a supplier row (of <see cref="Gathering.Skill"/>) making <see cref="Gathering.Item"/>
        /// for the chosen activity, until the bank holds <see cref="Gathering.Target"/>. Null: the chosen activity runs.
        /// </summary>
        private Gathering? _gather;
        private PlanRow? _supplying;
        private IReadOnlyList<string>? _unavailableIngredients;

        private sealed record Gathering(string Skill, string Item, double Target);

        // A table belongs to a projected setup and may be reused across runs by the rate provider.
        // Tag the table itself so an upgrade or a different skill's level can change a supplier.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<PlanRow>,
            System.Collections.Concurrent.ConcurrentDictionary<string, List<PlanRow>>> s_tagged = new();

        // Only sibling draws of this policy share unpriced offers. A new
        // assignment, equipment change or level gets a different key. Agility
        // can also change technique level without changing the skill level.
        private sealed class Offers
        {
            public ConcurrentDictionary<string, Producer[]> Activities { get; } = new(StringComparer.Ordinal);
            public ConcurrentDictionary<string, IReadOnlyList<PlanRow>> Fights { get; } = new(StringComparer.Ordinal);
            public ConcurrentDictionary<string, IReadOnlyList<PlanRecipe>> Recipes { get; } = new(StringComparer.Ordinal);
        }
        private ConcurrentDictionary<(object Setup, string Levels), Offers>? _offers;

        internal void ShareSuppliers()
        {
            if (Goal is WorldGoal.Xp && !_training && !_options.Suppliers.Contains("agility"))
                _offers = new();
        }

        // Different batch sizes consult the same eligible rows and recipes many
        // times. They depend on the exact inventory, so discard this table on
        // every state/rates change (including a zero-duration conversion).
        private sealed class Sources(WorldSnapshot world, IWorldRates rates, Offers? offers)
        {
            // Reserve the shop price for supplier comparisons. The simulated
            // wallet changes only on a payment, even if a goal ends mid-order.
            private WorldSnapshot? _available;
            public WorldSnapshot Available(IReadOnlyDictionary<string, double> reserved)
            {
                if (_available is not null) return _available;
                var wallet = world.Currencies;
                foreach (var (id, amount) in reserved)
                {
                    var held = wallet.GetValueOrDefault(id);
                    wallet = wallet.SetItem(id, held with { Value = Math.Max(0, held.Value - amount) });
                }
                return _available = world with { Currencies = wallet };
            }

            public bool Current(WorldSnapshot w, IWorldRates r) => ReferenceEquals(w, world) && ReferenceEquals(r, rates);
            public Offers? Shared { get; } = offers;
            public ILookup<string, Producer>[]? BySkill { get; set; }
            public Dictionary<(string Item, bool Fights), Producer[]> Activities { get; } = new();
            public Dictionary<string, PlanRecipe[]> Recipes { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, ReadyRecipe[]> Ready { get; } = new(StringComparer.Ordinal);
        }

        private WorldSnapshot SupplyStock => _order?.Upgrade.Currencies is { Count: > 0 } bill
            ? CurrentSources.Available(bill) : S;

        private Sources? _sources;
        private Sources CurrentSources
        {
            get
            {
                if (_sources is { } s && s.Current(S, Rates)) return s;
                var shared = _offers is not null && _order is null && Rates.SupplyKey(S) is { } key
                    ? _offers.GetOrAdd(key, static _ => new Offers()) : null;
                return _sources = new Sources(S, Rates, shared);
            }
        }

        /// <summary>The skill (key) of the running row: a gathering row's own, else the plan's.</summary>
        private string RowKey => Row?.Skill ?? SkillKey;

        /// <summary>The skill entity of the running row.</summary>
        private string RowEntity => Row?.Skill is { } k ? Rates.SkillEntity(k) ?? Entity! : Entity!;

        public bool Online => _session.Online;

        /// <summary>Which away period the run is in or last left (counts away periods started).</summary>
        public int GapIndex => _session.NextAway;

        /// <summary>In an offline gap: the run hour the activity stops running (the return or the offline cap); NaN online.</summary>
        public double GapRunsUntil => _session.Online ? double.NaN
            : _session.Capped ? T : Math.Min(_session.GapEnd, _session.GapStart + O.OfflineCapHours);

        /// <summary>
        /// For a forked run: whether a stochastic event can still come for the running activity, so a step with no
        /// deterministic event is open-ended instead of stuck.
        /// </summary>
        public Func<Runner, bool>? StochasticPending { get; set; }

        // Only ForkLoop supplies a roll sequence. Keep the table's mean in the chooser and
        // supplier pricing, and replace the target's flow at the point where it actually pays.
        internal LootRolls? Rolls { get; set; }
        internal ActivityOdds? CombatOdds { get; set; }
        internal StackDistribution? SkillingLoot { get; set; }
        internal string? ThievingSupply => Production && _gather is { Skill: WorldSims.Thieving } g ? g.Item : null;
        private bool SupplyingTheft => Row?.Skill is not null && SkillKey == WorldSims.Thieving && Goal is ProductGoal;
        private StackDistribution? Loot => SkillingLoot ?? CombatOdds?.Loot;
        internal WorldSlayer.SharedStats? SharedStats { get; init; }
        private LootRolls.Batch? _batch;

        private LootRolls.Batch? Roll(double window)
        {
            if (Loot is not { } drop || Rolls is null || Row is not { ActionsPerHour: > 0 } row) return null;
            if (SkillingLoot is null && (row.EnemyId is null || WorldCombat.DropOf(RowKey) != drop.Item)) return null;
            bool own = row.Skill is null && Goal is WorldGoal.Made or ProductGoal;
            double gap = own && Goal is ProductGoal p ? p.Quantity - p.Current(S, Counter)
                : own ? ((WorldGoal.Made)Goal).Quantity - Counter
                : _gather is { } gathering ? gathering.Target - Value(S.Bank, drop.Item) : double.PositiveInfinity;
            if (!double.IsFinite(gap) && !double.IsFinite(window)) return null;
            bool gross = own && Goal is WorldGoal.Made or ProductGoal { Gain: true };
            double cost = gross || _isFree(drop.Item) ? 0 : row.Costs.GetValueOrDefault(drop.Item) / row.ActionsPerHour;
            LootRolls.Window? training = null;
            if (O.FitSuppliesToHorizon && !own && cost == 0 && _supplying is { } consumer
                && consumer.Costs.GetValueOrDefault(drop.Item) is var use and > 0)
            {
                double spend = consumer.ActionsPerHour > 0 ? use / consumer.ActionsPerHour : 0;
                double minimum = Math.Max(consumer.Required(drop.Item), O.WholeActions ? spend : 0);
                double surplus = Math.Max(0, minimum - spend);
                training = new(O.HorizonHours - T, Value(S.Bank, drop.Item) - surplus, use, minimum - surplus);
            }
            var stream = SupplyingTheft ? Rolls.SupplyStream() : Rolls;
            var promotion = SkillingLoot is null ? O.GuildProgress?.CombatItemRank(S, drop.Item) : null;
            return stream.Roll(row.EnemyId ?? row.RowId, drop, row.ActionsPerHour, window, gap, cost, O.WholeActions, _phase, training, promotion);
        }

        // A fork can ask to branch just before the next decision. Keep the opportunity open
        // through rate changes and offline ticks. Only Decide knows when the player can act.
        internal bool AwaitDecision { get; set; }
        private Choice? _decision;
        internal Choice? Decision => _decision is null ? null : WithGather(_decision);

        internal void Resume(IActivityPolicy? continuation = null)
        {
            var choice = _decision ?? throw new InvalidOperationException("No decision is pending.");
            _decision = null;
            if (continuation is not null) Policy = continuation;
            var prev = Row;
            Decide(choice);
            ResetPhaseIfChanged(prev);
        }

        // Changing equipment can interrupt an attack but leaves the current
        // enemy alive. Leaving combat or changing targets clears that enemy.
        private double PhaseFor(PlanRow? other)
        {
            if (Row is null || other is null || Row.Skill != other.Skill) return 0;
            if (_training && Row.Skill is null && Row.EnemyId is not null)
                return CombatXp.Carry(Row, other, _phase);
            return Row.RowId == other.RowId && Row.Variant == other.Variant ? _phase : 0;
        }

        private void ResetPhaseIfChanged(PlanRow? previous) => _phase = PhaseFor(previous);

        /// <summary>Recomputes the rows (after <see cref="Rates"/> changed) and keeps the current activity.</summary>
        public void Refresh()
        {
            _rows = OwnRows();
            Row = ResolveAny(Row);
        }

        private IReadOnlyList<PlanFood>? _foods;
        // A named recipe may depend on several other crafts. Give these goals
        // the Planner's eight tiers without widening every training rollout.
        private bool GatherKills => O.KillSupplies is not null && O.FightShopping is null && O.HasSuppliers;
        private bool Production => _order is not null || _guild is not null || GatherKills ||
            Goal is GuildRankGoal or WorldGoal.Stock or ProductGoal or WorldGoal.Actions { RowIds: not null } or WorldGoal.Technique or TechniqueSet;
        // Comparing traps can require the spikes, bars and ores for a
        // replacement even when the player chose no particular animal.
        private bool DeepSupplies => Production || Goal is WorldGoal.Xp { RowIds: not null } or WorldGoal.Xp { FastestXp: true }
            || SkillKey == WorldSims.Hunting && RecipeTraining;
        private int SupplyDepth => DeepSupplies ? 8 : 4;
        private bool RecipeTraining => O.WholeActions && !O.StockFirst && O.HasSuppliers && !O.FitSuppliesToHorizon &&
            Goal is WorldGoal.Xp { Work: null, FastestXp: false } && _rows.Count > 0 && _rows[0].RecipeInputs is not null;
        // A training fight earns XP on hits. Its suppliers still need a
        // completed action. A fraction of a craft cannot refill the quiver.
        private LoopOptions? _wholeTiming;
        private LoopOptions WholeTiming => _wholeTiming ??= _options with { WholeActions = true };
        private LoopOptions Timing(PlanRow? row) =>
            !O.WholeActions && row?.Skill is not null && (_training || GatherKills || O.HuntingOrders is not null && row.Hunt is not null)
                ? WholeTiming : O;

        private bool CanFightForInputs => O.CombatSuppliers && WorldCombat.Entity(SkillKey) is null;
        // A fight with prayers off cannot advance any of these counters. Only its
        // drops for burial or Firemaking can pay for the main fight. A supply fight
        // must obtain its own inputs without starting a second supply fight.
        private bool CanFundPrayers => O.CombatSuppliers && Goal switch
        {
            WorldGoal.Combat { Target.MinPrayerCost: > 0 } => true,
            WorldGoal.Xp { Skill: TrainingObjective.Prayer } => true,
            CombatLevelSet group => group.Skills.Contains(TrainingObjective.Prayer) && group.Left(S, TrainingObjective.Prayer) > 0,
            PairedFights pair => pair.Tasks.All(t => t.Target.MinPrayerCost > 0),
            _ => false,
        };

        /// <summary>The plan's skill's rows now, a fight's food picked from the bank (or one the plan can make).</summary>
        private IReadOnlyList<PlanRow> OwnRows(WorldStretch? continuing = null, bool alreadyOffline = false)
        {
            var setup = Row?.Training ?? continuing?.Training;
            var enemy = Row?.EnemyId ?? continuing?.EnemyId;
            var rows = Goal is CombatLevelSet group ? group.Fights(Rates, S, enemy, setup)
                : setup is not null && enemy is not null ? Rates.TrainingRows(S, SkillKey, enemy, setup)
                : Goal.Rows(Rates, S, SkillKey);
            bool choosing = Online && !alreadyOffline;
            if (choosing && Goal is CombatLevelSet) rows = [.. rows.Where(r => r.TrainingRate > 0)];
            // A held setup may still be needed to replay an offline fight. When
            // a choice is possible, prefer a surviving setup as the Trainer does.
            if (choosing && rows.Count > 0 && rows[0].Training is not null && rows.Any(r => r.Training is { Run.DeathsPerHour: 0 }) &&
                rows.Any(r => r.Training is { Run.DeathsPerHour: > 0 }))
                rows = [.. rows.Where(r => r.Training is not { Run.DeathsPerHour: > 0 })];
            return rows.Any(r => r.Eats is not null) ? rows.Select(Fed).ToList() : rows;
        }

        /// <summary>
        /// Keep the current food while it can pay for another action. Otherwise use the largest stocked
        /// HP total, followed by the cheapest food to make. Free food takes priority over both.
        /// </summary>
        private PlanRow Fed(PlanRow r)
        {
            // Auto Eat credit is actual healing with the simulated food. A different food can
            // change the timing and size of each heal, including for a shared fight.
            if (r.FightConfig is { Guild.AutoEat: > 0 } config && (Goal is WorldGoal.Combat { Target.Measure: "autoEat" } ||
                Goal is PairedFights pair && pair.Tasks.Any(t => t.Target.Measure == "autoEat" &&
                    PairedFights.Left(S, t) > 0 && CombatSchedule.Admits(config, t.Target))))
            {
                if (r.Eats is not { Food: { } item, FoodItemHp: > 0 } required) return r with { Unlocked = false };
                if (required.PerHour == 0) return r with { Meal = new(item, null, KeepOne: true) };
                var paid = new Dictionary<string, double>(r.Costs, StringComparer.Ordinal);
                paid[item] = paid.GetValueOrDefault(item) + required.PerHour / required.FoodItemHp;
                return r with { Costs = paid };
            }
            if (r.Eats is not { PerHour: > 0 } need) return r;
            var foods = _foods ??= Rates.Foods().Where(f => f.Hp > 0 && double.IsFinite(f.Hp)).ToList();
            PlanFood? pick = foods.Where(f => _isFree(f.ItemId)).MaxBy(f => f.Hp);
            // A whole kill can require several servings.
            bool whole = Timing(r).WholeActions;
            if (pick is null && Row is { Eats: not null } cur && cur.RowId == r.RowId)
                pick = foods.FirstOrDefault(f => cur.Costs.ContainsKey(f.ItemId) && !r.Costs.ContainsKey(f.ItemId)
                    && HasInput(S, f.ItemId, need.PerHour / f.Hp, r.ActionsPerHour, whole));
            pick ??= Meal(foods, need.PerHour, r.ActionsPerHour, whole);
            if (pick is null && need.Food is { } own && need.FoodItemHp > 0) pick = new PlanFood(own, need.FoodItemHp);
            if (pick is null) return r with { Unlocked = false };
            var costs = new Dictionary<string, double>(r.Costs, StringComparer.Ordinal);
            costs[pick.ItemId] = costs.GetValueOrDefault(pick.ItemId) + need.PerHour / pick.Hp;
            return r with { Costs = costs, FightFood = pick.ItemId };
        }

        // A short rate sample can lose HP without eating. Price only
        // the meals due before this drop, rank or other interruption.
        // Keep the original rate row intact for a shorter outcome.
        private PlanRow MealFor(PlanRow row, double hours)
        {
            if (row.Eats is not null || row.Replay?.FirstMeal is not { } meal ||
                !(hours > 0) || !double.IsFinite(hours)) return row;
            double healing = meal.After(_mealHp ?? S.CurrentHitpoints, hours).FoodHp;
            return healing > 0 ? Fed(row with { Eats = new PlanFoodNeed(healing / hours, meal.Item, meal.HpPerItem) }) : row;
        }

        private bool PrepareMeal(PlanRow row, double hours)
        {
            if (!double.IsFinite(hours)) return false;
            if (row.ActionsPerHour > 0) hours = Done(row, hours, _phase, Timing(row)) / row.ActionsPerHour;
            var fed = MealFor(row, hours);
            if (ReferenceEquals(fed, row) || fed.FightFood is not { } item || _isFree(item) ||
                _session.Online && O.FightShopping?.Covers(row, item) == true) return false;
            double quantity = fed.Costs[item] * hours;
            if (quantity <= S.Stock(item) + 1e-9) return false;
            // A partial stack cannot pay a fraction of every meal before
            // the first one. Order the missing servings as a single bill.
            if (_session.Online && O.HasSuppliers)
            {
                var order = new PlanRow(row.RowId, row.Name, true, 0, 0, 0, Empty,
                    new Dictionary<string, double> { [item] = quantity }) { EnemyId = row.EnemyId };
                // A fight supplying a different activity must pause for its
                // own meal. Resume that order immediately after a conversion.
                var gathering = _gather;
                _gather = null;
                var next = Supply(order, 1);
                if (!ReferenceEquals(next, order))
                {
                    Row = next;
                    return true;
                }
                _gather = gathering;
                if (quantity <= S.Stock(item) + 1e-9) return true;
            }
            _events.Add(new TimedEvent(T, new Stuck($"Missing food for {row.Name}")
                { UnavailableIngredients = [item] }, ImmutableHashSet<WorldInput>.Empty));
            Finished = true;
            return true;
        }

        // Fights at the same decision share a bank and a menu. How many
        // servings they need for the next kill depends on the enemy.
        private (WorldSnapshot? World, IWorldRates? Rates, PlanFood? Stack, PlanFood? Cook, bool Priced) _meal;

        private PlanFood? Meal(IReadOnlyList<PlanFood> foods, double hpPerHour, double actionsPerHour, bool whole)
        {
            if (!ReferenceEquals(_meal.World, S) || !ReferenceEquals(_meal.Rates, Rates))
            {
                _meal = (S, Rates, null, null, false);
                double largest = 0;
                foreach (var f in foods)
                {
                    double hp = Value(S.Bank, f.ItemId) * f.Hp;
                    if (hp < f.Hp || hp <= largest) continue;
                    largest = hp;
                    _meal.Stack = f;
                }
            }
            if (!O.HasSuppliers || _meal.Stack is { } held &&
                HasInput(S, held.ItemId, hpPerHour / held.Hp, actionsPerHour, whole)) return _meal.Stack;
            if (!_meal.Priced) (_meal.Cook, _meal.Priced) = (FoodToMake(foods), true);
            if (!whole || !(actionsPerHour > 0) || _meal.Cook is not { } cook)
                return _meal.Cook ?? _meal.Stack;

            // The fastest food per HP can use an ingredient that runs out
            // before a single kill. Check the actual order before committing.
            var prices = new Prices();
            double? Price(PlanFood f)
            {
                double gap = hpPerHour / actionsPerHour / f.Hp - S.Stock(f.ItemId);
                return gap <= 1e-9 ? 0 : UnitHours(f.ItemId, prices, false, quantity: gap) * gap;
            }
            if (Price(cook) is not null) return cook;
            double best = double.PositiveInfinity;
            foreach (var food in foods)
                if (Price(food) is { } hours && hours < best) (cook, best) = (food, hours);
            return cook;
        }

        private readonly record struct FoodCheck(string Item, double Need, bool Currency = false, bool Whole = false)
        {
            public bool Have(WorldSnapshot w)
            {
                double amount = Value(Currency ? w.Currencies : w.Bank, Item);
                return Whole ? amount + 1e-9 >= Need : Need == 0 ? amount > 1e-9 : amount >= Need;
            }
        }

        private sealed record FoodPrice(IWorldRates Rates, bool Upgrade, string Levels, PlanFood? Pick,
            (FoodCheck Input, bool Have)[] Checks);
        // Alternating between buying a raw ingredient and spending it revisits the same two prices.
        // Forks share the same starting setup and price checks. A shop limit or
        // upgrade starts a fresh list on that branch without affecting its siblings.
        private List<FoodPrice> _foodPrices = [];

        private PlanFood? FoodToMake(IReadOnlyList<PlanFood> foods)
        {
            // A long route can cook between many supply fights or Slayer assignments. With the setup fixed,
            // UnitHours only tests stock against an input threshold. Reprice as soon as one changes
            // or a level changes. The actual supplier, recipe counts and costs are still solved each time.
            string? levels = (Goal is SlayerGoal || _training || DeepSupplies) && O.Lanes.Count == 0 && O.Passive is null ? SupplyRates.SupplyLevels(S) : null;
            if (levels is not null)
            {
                lock (_foodPrices)
                {
                    for (int i = 0; i < _foodPrices.Count; i++)
                    {
                        var known = _foodPrices[i];
                        if (!ReferenceEquals(known.Rates, Rates) || known.Upgrade != (_order is not null) ||
                            known.Levels != levels || !known.Checks.All(c => c.Input.Have(SupplyStock) == c.Have)) continue;
                        if (i > 0) (_foodPrices[0], _foodPrices[i]) = (known, _foodPrices[0]);
                        return known.Pick;
                    }
                }
            }

            var memo = new Prices { Checks = levels is null ? null : [] };
            var pick = foods.Select(f => (Food: f, H: UnitHours(f.ItemId, memo, false))).Where(t => t.H is > 0)
                .OrderBy(t => t.H!.Value / t.Food.Hp).Select(t => t.Food).FirstOrDefault();
            if (levels is null) return pick;
            var price = new FoodPrice(Rates, _order is not null, levels, pick, [.. memo.Checks!.Select(c => (c, c.Have(SupplyStock)))]);
            lock (_foodPrices)
            {
                if (_foodPrices.Count >= 8) _foodPrices.RemoveAt(_foodPrices.Count - 1);
                _foodPrices.Insert(0, price);
            }
            return pick;
        }

        /// <summary>The same row at the new levels: among the plan's rows, or a gathering row among its skill's.</summary>
        private PlanRow? ResolveAny(PlanRow? row)
        {
            if (row?.Skill is not { } k) return Resolve(_rows, row);
            var supplier = Resolve(Tagged(k), row);
            return supplier?.Eats is not null && k != SkillKey ? Fed(supplier) : supplier;
        }

        /// <summary>Source inputs at the current levels, equipment and active assignments.</summary>
        private List<PlanRow> Tagged(string key)
        {
            var source = SupplyRates;
            IReadOnlyList<PlanRow> rows;
            if (key == SkillKey)
            {
                // A selected recipe may use another recipe of its own skill. Only the main action
                // is restricted, except when training to obtain an optional upgrade.
                rows = Goal is WorldGoal.Xp { RowIds: not null } or WorldGoal.Xp { FastestXp: true }
                    ? _order is null ? source.Rows(S, key) : Goal.Choices(Goal.Rows(source, S, key))
                    : Production ? source.Rows(S, key) : _rows;
            }
            else
                rows = CanFundPrayers && WorldCombat.DropOf(key) is { } item
                    ? source.PrayerSupplies(S, item) : source.Rows(S, key);
            return s_tagged.GetValue(rows, static _ => new(StringComparer.Ordinal))
                .GetOrAdd(key, static (k, table) => table.Select(r => r with { Skill = k }).ToList(), rows);
        }

        // When keeping the activity already being supplied we need only a
        // viable path. Prices from that check must not enter the ranking.
        private sealed class Prices : Dictionary<(string Item, bool Fights, double Quantity), double?>
        {
            public bool FirstAvailable { get; init; }
            // Nested prices are specific to their chain, but a change in those
            // ingredients or shop costs still invalidates the chosen meal.
            public HashSet<FoodCheck>? Checks { get; init; }
            private HashSet<string>? _checked;
            public bool CheckRecipes(string item) => (_checked ??= new(StringComparer.Ordinal)).Add(item);
            public Prices() { }
            public Prices(Prices pending) : base(pending) { }
        }

        /// <summary>
        /// Hours to gather one of <paramref name="item"/>: the supplier row that makes it fastest, its own missing inputs
        /// gathered too (at most a few steps deep); null when no supplier row makes it.
        /// </summary>
        private double? UnitHours(string item, Prices memo, bool fights, int depth = 0, double quantity = 0,
            double limit = double.PositiveInfinity)
        {
            // A dependency cycle is independent of the quantity, but different
            // batches can exhaust different inputs. Keep their prices separate.
            if (memo.ContainsKey((item, fights, -1))) return null;
            if (O.Passive?.Supplies(item) == true)
            {
                var passive = O.Passive.UnitHours(S, item, quantity);
                if (passive is null && depth < SupplyDepth &&
                    O.Passive.Materials(S, item, quantity > 0 ? quantity : 1) is { Blocked: false } order)
                {
                    memo[(item, fights, -1)] = default;
                    passive = ProvisionHours(order, memo, fights, depth + 1, quantity);
                    memo.Remove((item, fights, -1));
                }
                return passive < limit ? passive : null;
            }
            var key = (item, fights, quantity);
            // Both unit and batch prices depend on the pending inputs and
            // remaining depth. Only root requests have the same constraints.
            bool cache = depth == 0;
            if (cache && memo.TryGetValue(key, out var known)) return known;
            // Even a shop order we cannot afford yet may become available.
            if (memo.Checks is { } checks && memo.CheckRecipes(item))
                foreach (var recipe in Rates.SelectedRecipes(item, S))
                {
                    foreach (var (id, q) in recipe.Costs) if (q > 0) checks.Add(new(id, q));
                    foreach (var (id, q) in recipe.Currencies) if (q > 0) checks.Add(new(id, q, Currency: true));
                }
            // A recipe the bank and currencies pay for now: no time.
            if (ReadyYield(item) is > 0 and var paid && paid >= quantity)
            {
                if (cache) memo[key] = 1e-9;
                return 1e-9;
            }
            memo[(item, fights, -1)] = default;
            double best = limit;
            if (depth < SupplyDepth)
            {
                foreach (var source in Producers(item, fights))
                {
                    if (RowHours(source, item, memo, fights, depth + 1, quantity, best) is not { } h || !(h < best)) continue;
                    best = h;
                    if (memo.FirstAvailable) break;
                }
                if (!memo.FirstAvailable || best >= limit)
                    foreach (var recipe in Recipes(item))
                    {
                        if (RecipeHours(recipe, item, memo, fights, depth + 1, quantity, best) is not { } h || !(h < best)) continue;
                        best = h;
                        if (memo.FirstAvailable) break;
                    }
            }
            memo.Remove((item, fights, -1));
            // A cutoff only rules out this particular price. A later caller
            // with more time to spend may still be able to obtain the item.
            if (cache)
            {
                if (best < limit) memo[key] = best;
                else if (double.IsPositiveInfinity(limit)) memo[key] = null;
            }
            return best < limit ? best : null;
        }

        // Price the first missing payment before discarding an activity.
        // The lane runs the actual cycles, timers and overlapping work.
        private double? ProvisionHours(SavedSupplies.Provision order, Prices memo, bool fights, int depth, double quantity)
        {
            if (order.Batch <= 0) return null;
            double need = quantity > 0 ? quantity : 1;
            double hours = Math.Ceiling(need / order.Batch) * order.Hours;
            foreach (var (id, amount) in order.Required)
            {
                double missing = amount - Math.Max(0, S.Stock(id));
                if (missing <= 1e-9) continue;
                if (UnitHours(id, memo, fights, depth, missing) is not { } price) return null;
                hours += missing * price;
            }
            return Math.Max(1e-9, hours / need);
        }

        // Use the same price when ranking a consumer and choosing its actual supplier. Once a
        // fight enters the chain, only non-combat sources can provide its ammo, food and their inputs.
        private double? RowHours(Producer source, string item, Prices memo, bool fights, int depth, double quantity, double best)
        {
            var (r, net) = source;
            // When choosing a supplier for a known batch, charge for the actual
            // shortage. One leftover meal cannot fund hours of pickpocketing.
            double work = quantity > 0 ? quantity / net : 1;
            bool whole = Timing(r).WholeActions;
            if (quantity > 0 && whole && r.ActionsPerHour > 0)
                work = Math.Max(1, Math.Ceiling(work * r.ActionsPerHour - 1e-9)) / r.ActionsPerHour;
            // The comparison is per unit. For a known batch we need
            // quantity items, otherwise we price one hour of net output.
            // Even free ingredients cannot beat a faster known source.
            double budget = best * (quantity > 0 ? quantity : net);
            // Reprice direct ingredient choices through their journal changes.
            // Nested comparisons use today's rates to bound the search. An
            // actual order at any depth gets the full estimate in Supply.
            var hunt = depth == 1 && whole && quantity > 0 && r.Hunt is not null
                ? PriceHunt(SupplyRates, S, r, quantity, h => NetOutput(h, item), fights, budget, memo, depth) : null;
            if (hunt is not null) work = hunt.Hours;
            if (work >= budget) return null;
            double hours = work;
            if (r.Meal is { KeepOne: true, Item: { } kept }) memo.Checks?.Add(new(kept, 1, Whole: true));
            if (MissingMeal(r, S, _isFree) is { } meal && O.FightShopping?.Covers(r, meal) != true)
            {
                if (meal == item || UnitHours(meal, memo, fights, depth, quantity > 0 ? 1 : 0, budget - hours) is not { } price) return null;
                hours += price;
                if (hours >= budget) return null;
            }
            foreach (var (id, perHour) in r.Costs)
            {
                if (_isFree(id) || O.FightShopping?.Covers(r, id) == true) continue;
                if (memo.Checks is { } checks)
                {
                    double minimum = Math.Max(r.Required(id), whole && r.ActionsPerHour > 0 ? perHour / r.ActionsPerHour : 0);
                    checks.Add(new(id, minimum, id == PrayerRules.Points, Whole: minimum > 0));
                }
                double missing = quantity > 0
                    ? (hunt?.Need(id) ?? r.InputBill(id, perHour, work)) - Math.Max(0, S.Stock(id))
                    : HasInput(S, r, id, perHour, whole) ? 0 : Math.Max(perHour, r.Required(id));
                if (missing <= 1e-9) continue;
                // A self-supplying producer still needs enough for the first action.
                // Choose another producer for that first batch before considering this one.
                if (id == item && r.EnemyId is null)
                {
                    if (!HasInput(S, r, id, perHour, whole)) return null;
                    continue;
                }
                if (UnitHours(id, memo, fights && r.EnemyId is null, depth, quantity > 0 ? missing : 0,
                    (budget - hours) / missing) is not { } h) return null;
                hours += missing * h;
                if (hours >= budget) return null;
            }
            return hours / (quantity > 0 ? quantity : net);
        }

        /// <summary>Net yield is fixed for this supplier row, even when the size of the batch changes.</summary>
        private readonly record struct Producer(PlanRow Row, double Net);

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<PlanRow>, ILookup<string, Producer>> s_producers = new();

        private Producer[] Producers(string item, bool fights)
        {
            var sources = CurrentSources;
            if (sources.Activities.TryGetValue((item, fights), out var known)) return known;
            var rows = sources.Shared?.Activities.GetOrAdd(item, static (id, r) => [.. r.ProducerRows(id)], this)
                ?? [.. ProducerRows(item)];
            if (fights && item != PrayerRules.Points &&
                (Rates.Sources?.GetValueOrDefault(item) is not { } choice || WorldCombat.EnemyOf(choice) is not null))
            {
                var enemies = sources.Shared?.Fights.GetOrAdd(item, static (id, r) => r.FightRows(id), this)
                    ?? FightRows(item);
                if (enemies.Count != 0) rows = [.. rows, .. PaidFights(item, enemies)];
            }
            return sources.Activities[(item, fights)] = rows;
        }

        private static IEnumerable<KeyValuePair<string, double>> Outputs(PlanRow row) =>
            row.Earns?.GetValueOrDefault(PrayerRules.Points) is > 0 and var points
                ? row.Gives.Append(KeyValuePair.Create(PrayerRules.Points, points)) : row.Gives;

        private static double NetOutput(PlanRow row, string id) =>
            (id == PrayerRules.Points ? row.Earns?.GetValueOrDefault(id) ?? 0 : row.Gives.GetValueOrDefault(id))
            - row.Costs.GetValueOrDefault(id);

        private ILookup<string, Producer> ProducerIndex(string key) =>
            s_producers.GetValue(Tagged(key), static rows => rows.Where(r => r.Unlocked)
                .SelectMany(r => Outputs(r).Select(g => (g.Key, Source: new Producer(r, g.Value - r.Costs.GetValueOrDefault(g.Key)))))
                .Where(x => x.Source.Net > 1e-12)
                .ToLookup(x => x.Key, x => x.Source, StringComparer.Ordinal));

        private IEnumerable<Producer> ProducerRows(string item)
        {
            // Resolve the skill levels once per decision, even if a long
            // chain visits dozens of different items.
            var skills = CurrentSources.BySkill ??= [.. O.Suppliers.Select(ProducerIndex)];
            foreach (var lookup in skills)
                foreach (var r in lookup[item])
                    if (Rates.AllowsSource(item, r.Row.Skill!, r.Row)) yield return r;
        }

        private IReadOnlyList<PlanRow> FightRows(string item) => Tagged(WorldCombat.DropPrefix + item);

        // Choose food against this draw's own bank, including when a
        // previous fight ran down to its last serving.
        private IEnumerable<Producer> PaidFights(string item, IReadOnlyList<PlanRow> enemies)
        {
            foreach (var raw in enemies)
            {
                if (!Rates.AllowsSource(item, raw.Skill!, raw)) continue;
                if (CanFundPrayers && (raw.PrayerActivation > 0 || raw.Costs.ContainsKey(PrayerRules.Points))) continue;
                var r = Fed(raw);
                double net = r.Gives.GetValueOrDefault(item) - r.Costs.GetValueOrDefault(item);
                if (r.Unlocked && net > 1e-12) yield return new Producer(r, net);
            }
        }

        /// <summary>Recipes for the item that the currencies and buy limit allow a use of (their items may still be missing).</summary>
        private IEnumerable<PlanRecipe> Recipes(string item)
        {
            if (!O.HasSuppliers) return [];
            var cache = CurrentSources.Recipes;
            if (cache.TryGetValue(item, out var found)) return found;
            // Don't open or trade away the requested item to supply its own
            // production. This matters even for a gain goal, where the find
            // would otherwise count after being consumed by the conversion.
            var recipes = CurrentSources.Shared?.Recipes.GetOrAdd(item, static (id, r) => r.Rates.SelectedRecipes(id, r.S), this)
                ?? Rates.SelectedRecipes(item, S);
            if (recipes.Count == 0) return cache[item] = [];
            var candidates = recipes.Where(r => r.Available && r.Gives.GetValueOrDefault(item) > 0 && !(r.MaxUses < 1)
                && (Goal is not ProductGoal p || p.Item == item || !(r.Costs.GetValueOrDefault(p.Item) > 0) || _isFree(p.Item))
                && r.Currencies.All(kv => kv.Value <= 0 || Value(SupplyStock.Currencies, kv.Key) >= kv.Value));
            return cache[item] = [.. candidates];
        }

        /// <summary>Hours per item by a recipe: its missing inputs gathered (what the bank has counts as no time); null when one can't be.</summary>
        private double? RecipeHours(PlanRecipe r, string item, Prices memo, bool fights, int depth, double quantity, double best)
        {
            double per = r.Gives[item], hours = 0;
            // A unit quote pays for one use, including the whole stack it gives.
            double budget = best * (quantity > 0 ? quantity : per);
            double uses = quantity > 0 ? Math.Max(1, Math.Ceiling(quantity / per - 1e-10)) : 1;
            if (r.MaxUses < uses) return null;
            foreach (var (id, cost) in r.Currencies)
                if (cost > 0 && cost * uses > Value(SupplyStock.Currencies, id)) return null;
            foreach (var (id, q) in r.Costs)
            {
                if (q <= 0 || id == item || RecipeFree(id) || Value(S.Bank, id) >= q * uses) continue;
                double missing = quantity > 0 ? q * uses - Math.Max(0, Value(S.Bank, id)) : q;
                if (UnitHours(id, memo, fights, depth, quantity > 0 ? missing : 0, (budget - hours) / missing) is not { } h)
                    return null;
                hours += missing * h;
                if (hours >= budget) return null;
            }
            return Math.Max(hours / (quantity > 0 ? quantity : per), 1e-9);
        }

        /// <summary>Uses of a recipe the snapshot pays for now: its items (free ones aside), currencies and buy limit.</summary>
        private double Affordable(PlanRecipe r)
        {
            if (!r.Available) return 0;
            double uses = r.MaxUses ?? double.PositiveInfinity;
            foreach (var (id, q) in r.Costs)
                if (q > 0 && !RecipeFree(id)) uses = Math.Min(uses, Math.Max(0, Value(S.Bank, id)) / q);
            foreach (var (id, q) in r.Currencies)
                if (q > 0) uses = Math.Min(uses, Math.Max(0, Value(SupplyStock.Currencies, id)) / q);
            return uses;
        }

        // Eligibility depends on the bank, unlike the best payment which
        // can also depend on the batch size and the other ingredients.
        private ReadyRecipe[] Ready(string item)
        {
            if (!O.HasSuppliers) return [];
            var cache = CurrentSources.Ready;
            if (cache.TryGetValue(item, out var found)) return found;
            List<ReadyRecipe>? ready = null;
            foreach (var recipe in Recipes(item))
                if (Math.Floor(Affordable(recipe)) is >= 1 and var uses)
                    (ready ??= []).Add(new(recipe, uses));
            var result = ready?.ToArray() ?? [];
            return cache[item] = result;
        }

        private double ReadyYield(string item) => ReadyRecipe.Coverage(Ready(item), item, SupplyStock, RecipeFree);

        /// <summary>
        /// Gets <paramref name="qty"/> of <paramref name="item"/> (or what the bank and currencies pay for) by a recipe, now:
        /// whole uses, the costs out of the bank and currencies, everything it gives in. False when no recipe is paid for.
        /// </summary>
        private bool Convert(string item, double qty, PlanRow? consumer = null, double hours = 0)
        {
            if (qty <= 0 || Ready(item) is not { Length: > 0 } choices) return false;
            var paid = ReadyRecipe.Choose(choices, item, qty, SupplyStock, O.ReplacementHours, RecipeFree, consumer, hours,
                (Goal as ProductGoal)?.LaterStock);
            return Convert(paid.Recipe, item, paid.Uses);
        }

        private bool Convert(PlanRecipe r, string item, double wanted, bool fightSupply = false)
        {
            double uses = Math.Floor(Math.Min(Affordable(r), wanted));
            if (uses < 1) return false;
            var bank = S.Bank.ToBuilder();
            foreach (var (id, q) in r.Costs)
                if (q > 0 && !RecipeFree(id))
                    bank[id] = new Flow(Math.Max(0, Value(S.Bank, id) - q * uses), bank.TryGetValue(id, out var f) ? f.Rate : 0);
            var currencies = S.Currencies;
            foreach (var (id, q) in r.Gives)
                if (q > 0)
                {
                    if (id == PrayerRules.Points) currencies = currencies.SetItem(id, new Flow(S.Stock(id) + q * uses));
                    else bank[id] = new Flow((bank.TryGetValue(id, out var f) ? f.Value : 0) + q * uses, f.Rate);
                }
            foreach (var (id, q) in r.Currencies)
                if (q > 0) currencies = currencies.SetItem(id, new Flow(Math.Max(0, Value(currencies, id) - q * uses), currencies.TryGetValue(id, out var f) ? f.Rate : 0));
            S = S with { Bank = bank.ToImmutable(), Currencies = currencies };
            var touched = ImmutableHashSet.Create(WorldInput.Bank, WorldInput.Currencies);
            if (r is { Kind: PlanRecipe.Shop, MaxUses: not null })
            {
                string id = r.Key[(r.Key.IndexOf(':') + 1)..];
                int count = S.ShopPurchases.GetValueOrDefault(id);
                S = S with { ShopPurchases = S.ShopPurchases.SetItem(id, (int)Math.Min(int.MaxValue, count + uses)) };
                touched = touched.Add(WorldInput.ShopPurchases);
                _foodPrices = [];
            }
            // Opening, upgrading or buying an item never fires a skill's ItemGained statistic.
            // A refill of ammunition must never satisfy a goal to find those arrows.
            if (!fightSupply && Goal is ProductGoal { Gain: true, Work: null } p) Counter += r.Gives.GetValueOrDefault(p.Item) * uses;
            var conversion = new Converted(r.Key, r.Name, item, uses)
            {
                Recipe = r,
                FightSupply = fightSupply, GoldSpent = r.Currencies.GetValueOrDefault(UnitCosts.Gold) * uses,
            };
            // Training can share converted supplies across goals. Keep the
            // material quantities on the chosen run, including level goals.
            if (Production || Goal.Work is not null || r.Kind == PlanRecipe.Bury || Goal is WorldGoal.Xp && !_timingOnly)
            {
                Dictionary<string, double> Total(IReadOnlyDictionary<string, double> amounts) =>
                    amounts.ToDictionary(kv => kv.Key, kv => kv.Value * uses, StringComparer.Ordinal);
                conversion = conversion with { Costs = Total(r.Costs), Gives = Total(r.Gives), Currencies = Total(r.Currencies) };
            }
            _events.Add(new TimedEvent(T, conversion, touched));
            return true;
        }

        // If every missing ingredient comes from the shopping list we
        // can assemble the whole order in one step. Otherwise a supplier
        // could give a missing item as a side product, so wait for it.
        private void ShopForBatch(PlanRecipe recipe, double uses)
        {
            if (uses <= 1 || !O.HasSuppliers || Rates.Sources is not { } sources || recipe.Costs.Count == 0) return;
            bool Missing(string id, double cost) => cost > 0 && !RecipeFree(id) && S.Stock(id) < cost * uses;
            foreach (var (id, cost) in recipe.Costs)
                if (Missing(id, cost) && sources.GetValueOrDefault(id) != Planner.BuySource) return;
            foreach (var (id, cost) in recipe.Costs.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (Missing(id, cost)) Convert(id, cost * uses - S.Stock(id));
        }

        // A shop purchase, upgrade or openable takes no game time. Pay in
        // whole uses, gathering missing ingredients with the usual supplier
        // loop. The recipe itself must never run as a timed activity.
        private PlanRow? Produce(ProductGoal goal)
        {
            for (int i = 0; i < SupplyDepth; i++)
            {
                double left = goal.Quantity - goal.Current(S, Counter);
                if (left <= 1e-9) break;
                if (goal.Recipe == ProductGoal.CombinedRecipes)
                {
                    if (!Convert(goal.Item, left)) break;
                    continue;
                }
                var r = Rates.SelectedRecipes(goal.Item, S).FirstOrDefault(rec => rec.Key == goal.Recipe);
                if (r is not { Available: true }) break;
                double per = r.Gives.GetValueOrDefault(goal.Item)
                    - (goal.Gain || _isFree(goal.Item) ? 0 : r.Costs.GetValueOrDefault(goal.Item));
                if (!(per > 0)) break;
                double uses = Math.Min(Math.Ceiling(left / per - 1e-10), r.MaxUses ?? double.PositiveInfinity);
                foreach (var (id, price) in r.Currencies)
                    if (price > 0) uses = Math.Min(uses, Math.Floor(Value(SupplyStock.Currencies, id) / price));
                if (uses < 1) break;
                ShopForBatch(r, uses);
                if (Convert(r, goal.Item, uses)) continue;
                if (!O.HasSuppliers) break;
                var recipe = new PlanRow(r.Key, r.Name, true, 0, 0, 0, r.Gives, r.Costs);
                var next = Supply(recipe, uses);
                if (!ReferenceEquals(recipe, next)) return next;
                // All missing inputs may themselves have come from instant conversions.
                if (Affordable(r) < 1) break;
            }
            _gather = null;
            return null;
        }

        private static PlanRow SupplyRow(SavedSupplies.Provision order) =>
            new(order.Id, order.Label, true, 0, 0, 0, Empty, order.Required);

        // Some ingredients may be in stock for only part of the batch.
        // E.g. don't smith arrowtips for the full XP gap when making the
        // remaining headless arrows will also earn Fletching XP. Price the
        // same alternatives as a normal supply decision. The next order is
        // still based on actual progress and stock after this one.
        private (double Units, double XpPerUnit) OtherInputXp(string item, double shortage, bool fights, int tier, Prices pending)
        {
            if (!O.Suppliers.Contains(SkillKey) || !ProducerIndex(SkillKey).Contains(item) ||
                O.Passive?.Supplies(item) == true) return default;
            var sources = Producers(item, fights);
            if (sources.Length == 1 && !Recipes(item).Any())
                return sources[0].Row.Skill == SkillKey ? (shortage, sources[0].Row.XpPerHour / sources[0].Net) : default;
            var memo = new Prices(pending) { [(item, false, -1)] = default, [(item, true, -1)] = default };
            double best = double.PositiveInfinity, xp = 0;
            foreach (var source in sources)
            {
                if (RowHours(source, item, memo, fights, tier, 0, best) is not { } h || !(h < best)) continue;
                best = h;
                xp = source.Row.Skill == SkillKey ? source.Row.XpPerHour / source.Net : 0;
            }
            if (xp <= 0) return default;

            // A chest in the bank can replace some crafting. A chest in the
            // catalogue matters only if we can actually get it more quickly.
            double units = shortage - ReadyYield(item);
            if (units <= 1e-9) return default;
            foreach (var recipe in Recipes(item))
            {
                // A single paid use says nothing about the rest of the batch.
                double order = Affordable(recipe) >= 1 ? shortage : 0;
                if (RecipeHours(recipe, item, memo, fights, tier, order, best) is { } h && h < best) return default;
            }
            return (units, xp);
        }

        // A supply action can advance the consumer's own level. Find the
        // smallest whole order whose XP plus the crafts it funds reaches
        // the next decision. Rounding a fractional XP share afterwards can
        // overorder bars, or leave the last sword one bar short.
        private static double TrainingOrder(double targetXp, double xpPerCraft, double stock, double spend, double required,
            double fullOrder, double unitsPerAction, double xpPerAction)
        {
            double low = 0, high = Math.Max(1, Math.Ceiling(fullOrder / unitsPerAction - 1e-9));
            if (!double.IsFinite(high)) return fullOrder;
            while (high - low > 1)
            {
                double actions = Math.Floor(low + (high - low) / 2);
                if (actions == low || actions == high) break;
                double crafts = IngredientRate.PayableActions(stock + unitsPerAction * actions, spend, required);
                if (xpPerAction * actions + xpPerCraft * crafts + 1e-9 >= targetXp) high = actions;
                else low = actions;
            }
            return high * unitsPerAction;
        }

        private SupplyBatches.CraftOrder? CraftOrder()
        {
            if (O.CraftOrders is not { } orders) return null;
            double xp = Value(S.Xp, Entity!);
            foreach (var order in orders)
                if (xp >= order.FromXp - 1e-6 && xp < order.ToXp - 1e-6) return order;
            return null;
        }

        private SupplyBatches.CraftOrder? OrderFor(PlanRow row) =>
            row.Skill is null && CraftOrder() is { } order && order.Repeated && order.Row == row.RowId && order.Variant == row.Variant ? order : null;

        private bool CanRefill(PlanRow row)
        {
            // A Crafting level during trap production should not send the
            // player hunting with only part of the order ready.
            if (row.Trapping is not null && Row?.RecipeInputs is not null && CraftOrder() is { Repeated: true } &&
                row.Costs.Keys.Any(Row.Gives.ContainsKey)) return true;
            return row.RecipeInputs is { Count: > 0 } &&
                (RecipeTraining || (O.GroupRefills || OrderFor(row) is not null) && Timing(row).WholeActions);
        }

        // If only a few seconds of work fit, gather for the batch now
        // instead of returning to the same activity to use those scraps.
        // Never delay an affordable start for a passive or unpriced input.
        private string? Refill(PlanRow row, double hours, bool fights, Prices pending, bool combat)
        {
            var bill = combat || row.Trapping is not null ? row.Costs : row.RecipeInputs;
            if (!(hours > 0) || bill is not { Count: > 0 }) return null;
            // While gathering, finish stocking the other supplies needed up
            // to this decision. Otherwise only bring forward a short refill.
            double kill = combat && row.ActionsPerHour > 0 ? 1 / row.ActionsPerHour : 0;
            double window = O.GroupRefills || OrderFor(row) is not null || combat && Row?.Skill is not null
                ? hours : Math.Min(hours, Math.Max(1d / 60, kill));
            // A level can interrupt the estimate partway through an enemy.
            // If stock covers the rest, keep fighting and collect the kill.
            if (kill > 0 && PhaseFor(row) is var phase and > 0) window = Math.Min(window, (1 - phase) * kill);
            foreach (var (id, _) in bill.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (_isFree(id) || O.Passive?.Supplies(id) == true || combat && O.FightShopping?.Covers(row, id) == true) continue;
                // Auto Eat can switch to a different food already in the bank.
                // A short stack is no reason to make more of this recipe.
                if (combat && id == row.FightFood && row.Training?.Run.UsedPerHour.ContainsKey(id) != true) continue;
                double stock = S.Stock(id);
                if (stock + 1e-9 >= row.InputBill(id, window)) continue;
                double missing = row.InputBill(id, hours) - Math.Max(0, stock);
                // The supplier (including a nested conversion) might spend
                // another ingredient for this craft. Use the ready batch
                // first in that case, even if the supplier looks affordable.
                var prices = new Prices(pending) { Checks = bill.Count > 1 ? [] : null, FirstAvailable = combat };
                bool suppliers = combat && id == PrayerRules.Points ? CanFundPrayers : fights;
                if (UnitHours(id, prices, suppliers, quantity: missing) is null) continue;
                if (prices.Checks?.Any(c => (combat || !c.Currency) && id != c.Item && bill.ContainsKey(c.Item)) != true) return id;
            }
            return null;
        }

        /// <summary>
        /// The row to run for the chosen one: itself when it can run (or nothing can make what it lacks), else the row that
        /// gathers its first missing input (that row's own missing inputs first), with the stock to reach. A missing input a
        /// recipe gets now (paid from the bank and currencies) is got that way first.
        /// </summary>
        private PlanRow? Supply(PlanRow? want, double? recipeUses = null, SavedSupplies.Order? supplying = null, bool continuingHunt = false)
        {
            // A Hitpoints level, food change or intermediate save can arrive with a few
            // materials already in the bank. Finish this batch before going back to skilling.
            if (want is not null && _gather is { } gathering && Row is { EnemyId: not null, Unlocked: true } fight
                && (_supplying is null || (_supplying.RowId == want.RowId && _supplying.Variant == want.Variant))
                && S.Stock(gathering.Item) < gathering.Target - 1e-9 && ShortOf(fight, S, Timing(fight), _isFree) is null)
                return fight;
            _gather = null;
            if (want is null || !O.HasSuppliers) return want;
            var row = want;
            bool fights = CanFightForInputs && want.EnemyId is null;
            double needed = double.NaN;
            double trainingXp = 0;
            // A supplier cannot use its own missing product, or an unfinished
            // parent's, to bootstrap the chain. For example, Sushi Base can
            // come from the Cooking Stall without first eating Cod Sushi.
            var pending = new Prices();
            // The last row that runs (a recipe on the way is not one).
            var real = want;
            bool fitChain = false;
            for (int depth = 0, converted = 0; depth <= SupplyDepth; depth++)
            {
                if (depth == 0 && supplying is not null)
                {
                    _waiting = supplying;
                    pending[(supplying.Item, false, -1)] = default;
                    if (fights) pending[(supplying.Item, true, -1)] = default;
                    // Check dependencies before gathering supplies or spending tokens.
                    foreach (var (id, cost) in want.Costs)
                        if (S.Stock(id) + 1e-9 < cost && O.Passive!.Supplies(id) &&
                            UnitHours(id, pending, fights, 1, cost - S.Stock(id)) is null) return want;
                }
                // A recipe is paid in whole uses even when activities run at fractional rates.
                // A fraction of its ingredient left by an earlier activity cannot fund a use.
                bool recipe = !ReferenceEquals(row, real) || (depth == 0 && recipeUses is not null);
                var timing = Timing(row);
                string? shortage = ShortOf(row, S, timing, recipe ? RecipeFree : _isFree, recipe);
                var plots = O.Passive is { HasPlots: true } farm && (row.EnemyId is null || O.FightShopping is null) ? farm : null;
                bool topUp = depth == 0 && _training && row.EnemyId is not null && !O.WholeActions &&
                    !O.FitSuppliesToHorizon && !O.StockFirst && row.Costs.Count > 0;
                if (depth == 0 && continuingHunt && shortage is null) return real;
                bool stockHunt = O.HuntingOrders is not null && row.Trapping is not null && (depth > 0 || HuntProduction);
                bool refill = shortage is null && !recipe && depth < SupplyDepth &&
                    (stockHunt || topUp || CanRefill(row));
                if (shortage is null && !refill && (plots is null || !row.Costs.Keys.Any(plots.Grows))) return real;
                bool toRank = false;
                double hours = depth == 0 ? recipeUses ?? HoursToDecision(want, out toRank) : needed;
                if (refill && !stockHunt && double.IsFinite(hours)) shortage = Refill(row, hours, fights, pending, topUp);
                if (depth == 0)
                    trainingXp = _guild is null && !recipe && (!O.WholeActions || want.RecipeInputs is not null) && !_training && Goal is WorldGoal.Xp xp &&
                        xp.Skill == Entity && double.IsFinite(hours) ? want.XpPerHour : 0;
                double beforeRounding = hours;
                // Round the consumer's batch before subtracting its existing stock.
                // Two logs already held toward a three-log craft leave one to gather.
                if (timing.WholeActions && row.ActionsPerHour > 0 && double.IsFinite(hours))
                    hours = Math.Ceiling(hours * row.ActionsPerHour - 1e-9) / row.ActionsPerHour;
                // Start planting while gathering other ingredients or working
                // through existing stock. Waiting until the last serving is
                // spent can delay the next harvest by an entire craft batch.
                if (plots is not null)
                    foreach (var (crop, consumption) in row.Costs)
                    {
                        if (!plots.Grows(crop) || RecipeFree(crop)) continue;
                        double minimum = Math.Max(row.Required(crop), row.ActionsPerHour > 0 ? consumption / row.ActionsPerHour : consumption);
                        double target = Math.Max(minimum, row.InputBill(crop, consumption, double.IsFinite(hours) ? hours : 1));
                        double cropShortfall = target - S.Stock(crop);
                        if (cropShortfall <= 1e-9) continue;
                        (_crops ??= [])[crop] = target;
                        // Pay for a planting before doing other work that
                        // can overlap its growth. A plot that can start now
                        // needs no supplier and is handled by the lane.
                        if (plots.GatherPlanting && crop != shortage && !pending.ContainsKey((crop, fights, -1)) &&
                            plots.Materials(S, crop, cropShortfall) is { Blocked: false })
                            shortage = crop;
                    }
                HuntingBatch? hunt = null;
                if (timing.WholeActions && !recipe && row.Hunt is not null)
                {
                    if (depth > 0 && _gather is { } huntFor)
                        hunt = PriceHunt(SupplyRates, S, row, beforeRounding * NetOutput(row, huntFor.Item),
                            h => NetOutput(h, huntFor.Item), fights, pending: pending, depth: depth);
                    else if (depth == 0 && HuntProduction)
                        hunt = PriceHunt(Rates, S, row, beforeRounding * GoalRate(Goal, row, Entity!, SkillKey, _isFree),
                            r => GoalRate(Goal, r, Entity!, SkillKey, _isFree), fights);
                    shortage ??= hunt?.Refill;
                }
                if (shortage is not { } item) return real;
                _supplyToRank |= toRank;
                if (depth == 0 && item == PrayerRules.Points && CanFundPrayers) fights = true;
                double use = row.Costs.GetValueOrDefault(item);
                double perAction = item == PrayerRules.Points ? row.PrayerActivation :
                    !timing.WholeActions && row.Replay?.FirstAttack?.ContainsKey(item) == true ? row.Required(item) :
                    row.Meal is { KeepOne: true } held && held.Item == item ? 1 :
                    row.ActionsPerHour > 0 ? use / row.ActionsPerHour : use;
                double duration = double.IsFinite(hours) ? hours : 1;
                double qty = Math.Max(Math.Max(perAction, row.Required(item)), hunt?.Need(item) ?? row.InputBill(item, use, duration));
                double have = Math.Max(0, S.Stock(item));
                if (O.Passive?.Supplies(item) == true)
                {
                    _waiting = new(item, qty - have);
                    // A second plot can itself produce a required input,
                    // e.g. Super Compost for a herb. Never let a crop fund
                    // the very same planting that would produce it.
                    if (pending.ContainsKey((item, fights, -1)) ||
                        O.Passive.Materials(S, item, qty - have) is not { Blocked: false } order) return real;
                    pending[(item, false, -1)] = default;
                    if (fights) pending[(item, true, -1)] = default;
                    row = SupplyRow(order);
                    needed = 1;
                    continue;
                }
                // Avoid stopping a supplier to open each handful of drops.
                // Keep openings that can finish the order in one go.
                bool deferDrops = OrderFor(row) is not null && Ready(item) is { Length: > 0 } ready &&
                    ready.All(r => r.Recipe.Kind == PlanRecipe.Open) && ReadyYield(item) < qty - have - 1e-9;
                bool paid = !deferDrops && converted < 8 && Convert(item, qty - have, row, use > 0 ? Math.Max(duration, perAction / use) : duration);
                if (paid || depth == SupplyDepth)
                {
                    if (paid) converted++;
                    else if (fitChain) break;
                    else fitChain = true;
                    // A nested conversion may now pay for its parent. Revisit the chain
                    // from the consumer so each recipe is actually used before running.
                    row = real = want;
                    _gather = null;
                    pending.Clear();
                    fights = CanFightForInputs && want.EnemyId is null;
                    depth = -1;
                    continue;
                }
                // The bank can start a supplier even when funding its full
                // batch would take more tiers. If no first action fit, retry
                // once pricing each input within the remaining depth.
                int tier = fitChain ? depth + 1 : 1;
                pending[(item, false, -1)] = default;
                if (fights) pending[(item, true, -1)] = default;
                var memo = new Prices(pending);
                double batch = Production || RecipeTraining ? qty - have : 0;
                bool meal = batch > 0 && depth == 0 && want.Eats is not null && _foods?.Any(f => f.ItemId == item) == true;
                double amount = batch;
                PlanRow? by = null;
                PlanRecipe? viaRecipe = null;
                // Full batch prices keep a few leftover supplies from
                // distorting an entire order. If stock can fund only a
                // partial batch, use it and re-evaluate at the next event.
                while (true)
                {
                    double byHours = double.PositiveInfinity;
                    foreach (var source in Producers(item, fights))
                    {
                        var r = source.Row;
                        if (r.RowId == row.RowId && r.Skill == row.Skill) continue;
                        double order = meal ? MealBatch(source, batch, perAction - have) : batch;
                        double? cost = RowHours(source, item, memo, fights, tier, order, byHours);
                        // A nested ingredient can have a smaller budget than the meal.
                        if (meal && cost is null && order > perAction - have && by is null)
                        {
                            order = perAction - have;
                            cost = RowHours(source, item, memo, fights, tier, order, byHours);
                        }
                        if (cost is { } h && h < byHours) (by, byHours, amount) = (r, h, order);
                    }
                    // A recipe whose missing inputs are quicker to gather: gather those (the recipe is used at the next choice).
                    foreach (var rec in Recipes(item))
                    {
                        if (deferDrops && rec.Kind == PlanRecipe.Open) continue;
                        if (RecipeHours(rec, item, memo, fights, tier, batch, byHours) is { } u && u < byHours) { viaRecipe = rec; byHours = u; }
                    }
                    if (by is not null || viaRecipe is not null || batch <= 0 || Production) break;
                    batch = 0;
                }
                if (viaRecipe is not null)
                {
                    double perR = viaRecipe.Gives[item];
                    double uses = Math.Ceiling(Math.Max(qty - have, perR) / perR);
                    if (viaRecipe.MaxUses is { } maxUses) uses = Math.Min(uses, Math.Floor(maxUses));
                    foreach (var (cid, cq) in viaRecipe.Currencies)
                        if (cq > 0) uses = Math.Min(uses, Math.Floor(Value(SupplyStock.Currencies, cid) / cq));
                    // The recipe as a row of one use an "hour": its inputs are needed for that many "hours".
                    row = new PlanRow(viaRecipe.Key, viaRecipe.Name, true, 0, 0, 0, viaRecipe.Gives, viaRecipe.Costs);
                    needed = Math.Max(1, uses);
                    continue;
                }
                if (meal) qty = have + amount;
                if (by is null) return real;
                // How much: what the row needs up to its plan's next decision (the chosen row), or what the next row up the
                // chain needs to make that; at least one action's worth.
                double missing = qty - have;
                double net = NetOutput(by, item);
                if (!recipe && trainingXp > 0 && use > 0)
                {
                    // Express the XP from the whole chain so far per hour of
                    // this supplier. Smelting bars earns some of the Smithing
                    // XP we would otherwise plan to earn by making swords.
                    // Only the unfunded part of the batch needs that work.
                    double rate = trainingXp;
                    trainingXp *= net / use;
                    if (by.Skill == SkillKey && by.XpPerHour > 0)
                    {
                        missing = O.WholeActions && by.ActionsPerHour > 0 && row.ActionsPerHour > 0
                            ? TrainingOrder(rate * beforeRounding, rate / row.ActionsPerHour, have, perAction, row.Required(item),
                                missing, net / by.ActionsPerHour, by.XpPerHour / by.ActionsPerHour)
                            : missing * trainingXp / (trainingXp + by.XpPerHour);
                        trainingXp += by.XpPerHour;
                    }
                    if (row.Costs.Count > 1)
                        foreach (var (other, cost) in row.Costs)
                        {
                            if (other == item || cost <= 0 || _isFree(other)) continue;
                            double first = row.Required(item);
                            double hoursNeeded = (have + missing - Math.Max(0, first - perAction)) / use;
                            double extra = row.InputBill(other, cost, hoursNeeded) - Math.Max(0, S.Stock(other));
                            if (extra <= 1e-9) continue;
                            var (units, credit) = OtherInputXp(other, extra, fights, tier, pending);
                            if (credit <= 0) continue;
                            trainingXp += credit * cost * net / use;
                            missing -= units * credit * net / trainingXp;
                        }
                }
                else trainingXp = 0;
                if (!recipe && row.Required(item) is > 0 and var bill) missing = Math.Max(bill - have, missing);
                // The activation cost was already included in qty. Only the unpaid
                // part of it needs to be burned or buried.
                else if (!recipe && !timing.WholeActions && item != PrayerRules.Points) missing = Math.Max(perAction, missing);
                _gather = new Gathering(by.Skill!, item, have + missing);
                // The supplier runs (qty ÷ net) hours: its own inputs are needed for that long.
                needed = missing / net;
                row = real = by;
                if (row.EnemyId is not null) fights = false;
                if (ShortOf(row, S, Timing(row), _isFree) is null && !CanRefill(row)
                    && !(O.HuntingOrders is not null && row.Trapping is not null)) return row;
            }
            return real;
        }

        /// <summary>
        /// Reprice a meal when an ingredient runs out. Only order supplies for
        /// that many whole cooking actions, with enough to finish the next kill.
        /// </summary>
        private double MealBatch(Producer source, double batch, double minimum)
        {
            var (row, net) = source;
            if (!(row.ActionsPerHour > 0)) return batch;
            double count = Math.Ceiling(batch * row.ActionsPerHour / net - 1e-9);
            foreach (var (id, use) in row.Costs)
            {
                if (!(use > 0) || _isFree(id)) continue;
                double stock = S.Stock(id);
                double spend = use / row.ActionsPerHour;
                double available = IngredientRate.PayableActions(stock, spend, row.Required(id));
                if (available < 1 && ReadyYield(id) is > 0 and var paid)
                    available = IngredientRate.PayableActions(stock + paid, spend, row.Required(id));
                if (available >= 1) count = Math.Min(count, available);
            }
            return Math.Min(batch, Math.Max(minimum, count * net / row.ActionsPerHour));
        }

        // Technique levels can make a path safe. Price and gather for the
        // next level so reaching it can drop a food cost before the next order.
        private (double Value, double Target) BatchProgress()
        {
            var (value, target) = Progress(Goal, S, Counter);
            if (Goal is WorldGoal.Technique t)
            {
                int cap = Rates.TechniqueCap(t.Id);
                int level = MoreProgressReader.TechniqueLevel(value, cap);
                if (level < cap) target = Math.Min(target, MoreProgressReader.TechniqueXpFor(level + 1));
            }
            return (value, target);
        }

        private double XpHours(PlanRow row, string skill, double gap, double rate) =>
            _training && !O.WholeActions && row.Training is not null
                ? CombatXp.For(row, skill, rate).Until(gap, PhaseFor(row))
                : gap <= 0 ? 0 : gap / rate;

        // Item and rank requirements are checked on complete actions. The
        // continuous model already credited the current partial action.
        private double AfterAction(PlanRow row, double hours)
        {
            double phase = PhaseFor(row), aph = row.ActionsPerHour;
            if (!Timing(row).WholeActions && aph > 0) hours += phase / aph;
            return Until(hours, 1, aph, WholeTiming, phase);
        }

        private (double Hours, RecipeThreshold Event)? NextRecipe(PlanRow row)
        {
            if (_guild is not null || row.Skill is not null || row.EnemyId is not null || Loot is not null ||
                O.GuildProgress?.NextRecipe(S, Entity!, row, _rows) is not { } recipe) return null;
            return (AfterAction(row, recipe.Hours), recipe.Event);
        }

        // A selected order and an incidental rank can fall on the same
        // action. Use one boundary for the supplier and the activity.
        private (double Hours, string Name)? NextGuild(string entity, PlanRow row)
        {
            (double Hours, string Name)? next = null;
            if (row.EnemyId is not null)
                return O.GuildProgress?.NextFight(S, row, Goal, new(PhaseFor(row), Timing(row), WholeTiming,
                    _training && Loot is null, Rolls is null ? null : Loot?.Item));
            if (_guild is not null && row.Skill is null && _guild.Hours(S, row) is var work and > 0)
                next = (Until(work, 1, row.ActionsPerHour, Timing(row), PhaseFor(row)), _guild.Name);
            if (Goal is GuildRankGoal target && target.Entity == entity && O.GuildProgress is { } progress
                && progress.Thresholds(S, entity, row) is [var first, ..])
                next = (AfterAction(row, first.Hours), progress.Name(target.RankId));
            if (O.GuildProgress?.Next(S, entity, row, Loot is not null) is { } rank)
            {
                double promotion = AfterAction(row, rank.Hours);
                if (next is null || promotion < next.Value.Hours) next = (promotion, rank.Rank);
            }
            return next;
        }

        /// <summary>Hours until the next supply decision or the goal.</summary>
        private double HoursToDecision(PlanRow want, out bool toRank)
        {
            toRank = false;
            string entity = Entity!;
            double xp = Value(S.Xp, entity);
            int level = Level(xp);
            int next = _rows.Where(r => !r.Unlocked && r.LevelRequired > level).Select(r => r.LevelRequired).DefaultIfEmpty(int.MaxValue).Min();
            // The chosen recipe already survived these unlocks. Extend the
            // supply estimate only as far as that recipe lasted.
            var order = OrderFor(want);
            // Explicit orders stop at their own task boundary in either mode.
            double hours = _guild is not null ? NextGuild(entity, want)?.Hours ?? 0 : double.PositiveInfinity;
            if (NextRecipe(want) is { } recipe) hours = Math.Min(hours, recipe.Hours);
            if (want.Training is not null)
            {
                next = level + 1;
                foreach (var (skill, rate) in want.XpTo ?? Empty)
                {
                    if (!(rate > 0) || skill == CombatEngine.SlayerEntity) continue;
                    double side = Value(S.Xp, skill);
                    int up = Level(side) + 1;
                    if (up <= ExperienceTable.SkillCap) hours = Math.Min(hours, XpHours(want, skill, ExperienceTable.XpForLevel(up) - side, rate));
                }
            }
            if (order is not null && want.XpPerHour > 0)
                hours = Math.Min(hours, (order.ToXp - xp) / want.XpPerHour);
            else if (next <= ExperienceTable.SkillCap && want.XpPerHour > 0)
                hours = Math.Min(hours, XpHours(want, entity, ExperienceTable.XpForLevel(next) - xp, want.XpPerHour));
            if (Goal is PairedFights tasks)
                foreach (var (_, left, rate) in tasks.Rates(S, want)) hours = Math.Min(hours, left / rate);
            if (Goal is CombatLevelSet group)
                foreach (var (skill, left, rate) in group.Thresholds(S, want)) hours = Math.Min(hours, XpHours(want, skill, left, rate));
            if (Goal is TechniqueSet set && want.Progress is { } progress)
                foreach (var (id, rate) in progress)
                    if (rate > 0 && set.Targets.GetValueOrDefault(id) - Value(S.Techniques, id) is var left and > 0)
                        hours = Math.Min(hours, left / rate);
            if (BatchProgress() is var (v, target) && GoalRate(Goal, want, entity, SkillKey, _isFree) is var g and > 0)
                hours = Math.Min(hours, Goal is WorldGoal.Xp ? XpHours(want, entity, target - v, g) : (target - v) / g);
            double window = O.FitSuppliesToHorizon || want.Training is not null ? SupplyWindow : 0;
            if (window > 1e-9)
            {
                var memo = new Prices();
                hours = Math.Min(hours, WindowBatch(S, want, window, _isFree,
                    item => UnitHours(item, memo, CanFightForInputs && want.EnemyId is null), O.FightShopping));
            }
            hours = Math.Max(0, Math.Min(hours, WorldSlayer.Next(S, want, Goal, O, PhaseFor(want))));
            if (_guild is null && !O.GatherPastRank && NextGuild(entity, want) is { } rank && rank.Hours < hours - 1e-9)
            {
                toRank = true;
                return rank.Hours;
            }
            return hours;
        }

        // A reserve for unlucky attempts must be obtainable. Otherwise
        // keep the playable hunt and report its remaining risk. Do not drain
        // one of the hunt's own inputs to build up a second one.
        private HuntingBatch? PriceHunt(IWorldRates rates, WorldSnapshot snapshot, PlanRow row, double amount,
            Func<PlanRow, double> rate, bool fights, double budget = double.PositiveInfinity, Prices? pending = null, int depth = 0)
        {
            if (O.HuntingOrders is null || !Online || row.Trapping is null)
                return HuntingBatch.Price(rates, snapshot, row, amount, rate, budget);
            return HuntingBatch.Price(rates, snapshot, row, amount, rate, budget, O.HuntingOrders, _isFree, CanSupply);

            bool CanSupply(string id, double missing)
            {
                if (O.Passive?.Supplies(id) == true) return false;
                var prices = new Prices(pending ?? new()) { FirstAvailable = true, Checks = row.Costs.Count > 1 ? [] : null };
                return UnitHours(id, prices, fights, depth, missing) is not null &&
                    prices.Checks?.Any(c => !c.Currency && id != c.Item && row.Costs.ContainsKey(c.Item)) != true;
            }
        }

        // Keep the selected method while quoting this order. The actual
        // run can still choose again when the next journal level arrives.
        private HuntingBatch? HuntOrder(Choice c, PlanRow row, double amount, double budget)
        {
            double Rate(PlanRow r) => GoalRate(Goal, r, Entity!, SkillKey, _isFree);
            // Level searches compare all animals at their current rates.
            // Re-evaluate the choice on the next journal level. Production
            // and actual orders always price through the journal changes.
            // The chooser prices each item itself. Checking suppliers here
            // as well repeats the whole search without its time cutoff.
            var orders = O.HuntingOrders is not null && Online && !c.ContinuesHunt(row) ? O.HuntingOrders : null;
            return HuntingBatch.Price(Rates, c.World, row, amount, Rate, budget, orders, _isFree, projectJournal: c.CraftXp <= 0);
        }

        private bool HuntProduction => SkillKey == WorldSims.Hunting && O.WholeActions &&
            Goal.Work is null && (Goal is WorldGoal.Actions or WorldGoal.Xp or ProductGoal);

        private double SupplyWindow => (O.FitSuppliesToHorizon ? O.HorizonHours : O.TrainingWindowHours) - T;

        /// <summary>A choice with the gathering hours, when the run has suppliers.</summary>
        private Choice WithGather(Choice c)
        {
            if (Production)
            {
                var (progress, targetAmount) = BatchProgress();
                c = c with
                {
                    AmountLeft = Math.Max(0, targetAmount - progress), WholeActions = O.WholeActions,
                    HuntOrder = HuntProduction ? HuntOrder : null,
                };
            }
            else if (O.WholeActions) c = c with
            {
                WholeActions = true,
                HuntOrder = O.HuntingOrders is not null && HuntProduction ? HuntOrder : null,
            };
            bool crafts = RecipeTraining && c.Rows.Count > 1;
            var (skill, target) = Goal switch
            {
                CombatLevelSet group => (group.Skills.FirstOrDefault(s => group.Left(c.World, s) > 0), group.Total),
                WorldGoal.Xp x when c.Rows.Count > 0 && (crafts || c.Rows[0].Training is not null) => (x.Skill, x.Total),
                _ => (null, 0d),
            };
            if (skill is not null)
            {
                double xp = Value(c.World.Xp, skill);
                int next = Level(xp) + 1;
                double until = next <= ExperienceTable.SkillCap ? Math.Min(target, ExperienceTable.XpForLevel(next)) : target;
                c = crafts ? c with { CraftXp = until - xp }
                    : c with { TrainingXp = until - xp, TrainingSkill = skill, FightPhase = _phase, TrainingWindowHours = SupplyWindow };
            }
            if (!O.HasSuppliers) return c;
            bool optionalPrayers = c.TrainingXp > 0 && c.Rows.Any(r => r.Training is not null && r.PrayerActivation == 0);
            var memo = new Prices();
            Prices? check = null;
            return c with
            {
                FightShopping = O.FightShopping,
                Gather = item => UnitHours(item, memo, CanFightForInputs || item == PrayerRules.Points && CanFundPrayers),
                BatchUnitHours = Production || crafts || optionalPrayers ? (item, quantity, limit, firstAvailable) =>
                {
                    var prices = firstAvailable ? check ??= new Prices { FirstAvailable = true } : memo;
                    return UnitHours(item, prices, CanFightForInputs, quantity: quantity, limit: limit);
                } : null,
            };
        }
        public IReadOnlyList<TimedEvent> Events => _events;

        public Runner(WorldSnapshot start, IWorldRates rates, string skillKey, WorldGoal goal, IActivityPolicy policy, LoopOptions o)
        {
            Start = start;
            S = goal is PairedFights tasks ? tasks.Begin(start) : start;
            Rates = rates;
            SkillKey = skillKey;
            Goal = goal;
            Policy = policy;
            _options = o;
            _training = goal is CombatLevelSet || goal is WorldGoal.Xp && WorldCombat.IsTraining(skillKey);
            _isFree = o.IsFree ?? (_ => false);
            _lanes = o.Lanes.ToDictionary(l => l.Id, StringComparer.Ordinal);
            _passive = o.Passive?.Lanes(start) ?? [];
            foreach (var lane in _passive) _lanes.Add(lane.Id, lane);
            _session = new Session(true, false, double.NaN, double.NaN, 0);
            Entity = rates.SkillEntity(skillKey);
            if (Entity is null)
            {
                _events.Add(new TimedEvent(0, new Stuck($"unknown skill {skillKey}"), ImmutableHashSet<WorldInput>.Empty));
                Finished = true;
                return;
            }
            _rows = OwnRows(o.TrainingFight, o.Away is [{ InProgress: not null }, ..]);
            var incumbent = o.TrainingFight is { } training
                ? _rows.FirstOrDefault(r => r.RowId == training.RowId && r.Variant == training.Variant) : null;
            var first = new Choice(S, 0, skillKey, _rows, incumbent, [], LeavingAt(o, _session, 0));
            if (CanFightForInputs && o.SupplyFight is { StockTarget: { } target } held && WorldCombat.DropOf(held.Skill) is { } item
                && Tagged(held.Skill).FirstOrDefault(r => r.RowId == held.RowId && r.Variant == held.Variant) is { } raw)
            {
                Row = Fed(raw);
                _gather = new Gathering(held.Skill, item, target);
            }
            if (o.Away is [{ InProgress: { } gap } away, ..])
            {
                // Already offline. No buying, switching or gathering new supplies until
                // SessionStarts, even if the held activity can no longer run.
                double elapsed = Math.Min(gap.Elapsed, o.OfflineCapHours);
                _session = new Session(false, elapsed >= o.OfflineCapHours, -elapsed, away.Hours, 1);
                Row ??= gap.Activity.Choose(first);
            }
            else Decide(first);
        }

        /// <summary>
        /// The policy's turn: an action first (applied when its detour ends), else the
        /// activity.
        /// </summary>
        private void Decide(Choice c)
        {
            _unavailableIngredients = null;
            _waiting = null;
            _crops = null;
            // Prepare will record completion. A funded goal must not spend any more of its inputs.
            if (Goal is ProductGoal p && p.Quantity - p.Current(S, Counter) <= 1e-9) return;
            if (Goal is ProductGoal item && O.Passive?.Supplies(item.Item) == true)
            {
                string? harvest = item.Work is { Measure: GuildMeasure.Harvest } task ? task.Subject : null;
                _waiting = new(item.Item, item.Quantity - item.Current(S, Counter), harvest);
                if (O.HasSuppliers && O.Passive.Materials(S, item.Item, _waiting.Missing, harvest) is { Blocked: false } order)
                {
                    if (order.Future) _crops = new() { [item.Item] = S.Stock(item.Item) + _waiting.Missing };
                    var need = SupplyRow(order);
                    var next = Supply(need, 1, _waiting);
                    Row = ReferenceEquals(next, need) ? null : next;
                }
                else
                {
                    _gather = null;
                    Row = null;
                }
                return;
            }
            if (Goal is WorldGoal.Stock batch)
            {
                var need = new PlanRow(batch.Name, batch.Name, true, 0, 0, 0, Empty, batch.Items);
                var next = Supply(need, 1);
                Row = ReferenceEquals(next, need) ? null : next;
                return;
            }
            if (_order is not null)
            {
                SupplyUpgrade();
                return;
            }
            if (_guild is not null)
            {
                ContinueGuild();
                return;
            }
            if (Goal is WorldGoal.Xp { FastestXp: true }) c = c with { Rows = Goal.Choices(c.Rows) };
            if (_supplying is not null) c = c with { Supplying = Resolve(c.Rows, _supplying) };
            if (AwaitDecision && Policy.IsDecision(c))
            {
                _decision = c;
                AwaitDecision = false;
                return;
            }
            c = WithGather(c);
            if (Policy.Act(c) is { } act)
            {
                _gather = null;
                _supplying = null;
                if (act.Upgrade?.Guild is { } guild && Goal is WorldGoal.Xp)
                {
                    _guild = guild;
                    ContinueGuild();
                }
                else if (O.EquipmentSuppliers is { } sources && Goal is WorldGoal.Xp && act.Upgrade is { PayInFull: true } upgrade)
                {
                    act = act with { Hours = 0 };
                    if (upgrade.HasItems(S) && upgrade.HasCurrencies(S))
                    {
                        BeginAction(act);
                        return;
                    }
                    // Prices rank candidates. Actual activities supply missing
                    // items and can finish the level before the upgrade arrives.
                    var materials = new PlanRow(act.Id, act.Label, true, 0, 0, 0, Empty, upgrade.Items);
                    _order = new UpgradeOrder(act, materials, O with
                    {
                        WholeActions = true, Suppliers = sources, Techniques = TechniqueEvents.All,
                    });
                    _sources = null;
                    SupplyUpgrade();
                }
                else BeginAction(act);
                return;
            }
            // A large stock of a shared ingredient can make a different
            // recipe look temporarily cheap. Replay the selected recipe
            // while it is available, with today's costs and rates.
            if (CraftOrder() is { } craft && c.Rows.FirstOrDefault(r =>
                    r.Unlocked && r.RowId == craft.Row && r.Variant == craft.Variant) is { } ordered)
                c = c with { Rows = [ordered] };
            var want = Policy.Choose(c);
            if (want is null && !_timingOnly && c.WholeActions && c.Gather is not null && Goal is WorldGoal.Xp { Work: null })
                _unavailableIngredients = UnavailableIngredients(c);
            Row = Goal is ProductGoal { Recipe: not null } product ? Produce(product)
                : GatherKills && want is { EnemyId: not null } ? SupplyKills(want)
                : Supply(want, continuingHunt: O.HuntingOrders is not null && c.ContinuesHunt(want));
            _supplying = _gather is null ? null : want;
            if (O.FightShopping is { } shopping && Row is { EnemyId: not null } row && KillStock(row) is { } check &&
                check.Covered < check.Samples * check.Chance)
                foreach (var line in check.Items) BuyFightSupply(shopping, row, line.Item, line.Ready);
        }

        // Reuse the chooser's supply quotes. Each eligible recipe needs
        // only one blocker to explain why it could not start. Do not list
        // missing stock that a supplier can actually replace.
        private IReadOnlyList<string>? UnavailableIngredients(Choice c)
        {
            var items = new List<string>();
            foreach (var row in c.Rows)
            {
                if (!row.Unlocked || row.XpPerHour <= 0 || row.RecipeInputs is null) continue;
                foreach (var (id, cost) in row.Costs)
                {
                    if (_isFree(id) || HasInput(c.World, row, id, cost, c.WholeActions) || c.SupplyHours(row, id) is not null) continue;
                    if (!items.Contains(id)) items.Add(id);
                    break;
                }
            }
            return items.Count > 0 ? items : null;
        }

        private void BeginAction(WorldAction act)
        {
            var taken = new ActionTaken(act.Id, act.Label, act.Hours)
            {
                ItemCosts = act.ItemCosts,
                CurrencyCosts = act.Upgrade is { IsShop: true } purchase ? purchase.Currencies : null,
            };
            _events.Add(new TimedEvent(T, taken, ImmutableHashSet<WorldInput>.Empty));
            Row = null;
            _busyUntil = T + Math.Max(0, act.Hours);
            _pending = act;
        }

        private void ContinueGuild()
        {
            var guild = _guild!;
            var activity = guild.Next(S, Goal.Choices(_rows));
            Row = Supply(activity);
            _supplying = _gather is null ? null : activity;
        }

        private void SupplyUpgrade()
        {
            var order = _order!;
            var upgrade = order.Upgrade;
            if (!upgrade.HasCurrencies(S))
            {
                _gather = null;
                Row = null;
                return;
            }
            var next = Supply(order.Materials, 1);
            if (!ReferenceEquals(next, order.Materials))
            {
                Row = next;
                return;
            }
            _gather = null;
            Row = null;
            if (!upgrade.HasItems(S) || !upgrade.HasCurrencies(S)) return;
            _order = null;
            _sources = null;
            BeginAction(order.Action);
        }

        private Runner(Runner r)
        {
            Start = r.Start; Rates = r.Rates; SkillKey = r.SkillKey; Goal = r.Goal; Policy = r.Policy.Branch(); Entity = r.Entity;
            _options = r._options; _order = r._order; _guild = r._guild; _training = r._training;
            _isFree = r._isFree; _lanes = r._lanes; _stretches = [.. r._stretches]; _events = [.. r._events];
            _passive = r._passive; _waiting = r._waiting; _crops = r._crops;
            S = r.S; T = r.T; Counter = r.Counter; _phase = r._phase; _session = r._session; _rows = r._rows; Row = r.Row;
            _mealHp = r._mealHp;
            Reached = r.Reached; Finished = r.Finished; _guard = r._guard; StochasticPending = r.StochasticPending; _busyUntil = r._busyUntil; _pending = r._pending;
            _gather = r._gather; _supplying = r._supplying; _supplyToRank = r._supplyToRank;
            _unavailableIngredients = r._unavailableIngredients;
            _foodPrices = r._foodPrices;
            _offers = r._offers;
            AwaitDecision = r.AwaitDecision; _decision = r._decision;
            Rolls = r.Rolls; CombatOdds = r.CombatOdds; SkillingLoot = r.SkillingLoot; _batch = r._batch; SharedStats = r.SharedStats;
        }

        /// <summary>A skill entity's key: the plan's, else the rates'.</summary>
        private string? KeyOf(string entity) => entity == RowEntity ? RowKey : entity == Entity ? SkillKey : Rates.SkillKey(entity);

        /// <summary>An independent copy (a branch of a fork).</summary>
        public Runner Clone() => new(this);

        public WorldRun Result()
        {
            var run = new WorldRun(Start, S, _stretches, _events, Reached, T) { SupplyToRank = _supplyToRank };
            return O.FightShopping is null ? run : run.CombineRefills();
        }

        // A sampled route only needs its time. Discard each handled batch before
        // preparing the next one. A guard stop in Prepare remains visible.
        internal (double Hours, bool Limited) TimeToGoal()
        {
            RunSample(false, null, default);
            return (Reached ? T : double.PositiveInfinity, RouteForecast.AtLimit(Result()));
        }

        // A supply sample starts with the current row's odds already set.
        // Refresh them after every step, including an automatic event.
        internal void RunSample(bool report, Action<Runner>? prepare, CancellationToken cancel)
        {
            _timingOnly = !report;
            // Level alternatives count the paths where an equipment order
            // succeeded. That action can fall before the first roll or later.
            void Trim()
            {
                if (Goal is WorldGoal.Xp) _events.RemoveAll(e => e.Event is not ActionTaken);
                else _events.Clear();
            }
            if (_timingOnly) { Trim(); _stretches.Clear(); }
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (Prepare() is not { } next) return;
                Apply(next);
                if (_timingOnly) Trim();
                prepare?.Invoke(this);
            }
        }

        /// <summary>A key equal for runners in the same state (snapshot, time, activity, session, goal count, action phase).</summary>
        public string StateKey() => string.Join("|", S.Hash, T.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            Row?.RowId, Row?.Variant, _session, Counter.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            _phase.ToString("R", System.Globalization.CultureInfo.InvariantCulture), Reached, Finished, _pending?.Id,
            _busyUntil.ToString("R", System.Globalization.CultureInfo.InvariantCulture), Row?.Skill, _gather, _supplying?.RowId, _supplying?.Variant,
            _order?.Action.Id ?? _guild?.Id);

        /// <summary>A detour is running (an action's costs being got): no activity runs until it ends.</summary>
        public bool Busy => !double.IsNaN(_busyUntil);

        /// <summary>
        /// The next step, or null when the run is over (goal reached, horizon, nothing can run, too many events). The horizon
        /// coming before the next event writes the flows out to it here.
        /// </summary>
        public Step? Prepare()
        {
            var none = ImmutableHashSet<WorldInput>.Empty;
            while (!Finished)
            {
                string entity = RowEntity;
                if (_guard++ > O.MaxEvents)
                {
                    _events.Add(new TimedEvent(T, new Stuck(Stuck.Limit), none));
                    Finished = true;
                    break;
                }
                // A rounding sliver under the next level is that level (the planner's rule).
                double xp = Value(S.Xp, entity);
                int level = Level(xp);
                if (level < ExperienceTable.SkillCap && ExperienceTable.XpForLevel(level + 1) is var edge && edge - xp <= 1e-9 * edge)
                {
                    var before = S;
                    S = S with { Xp = S.Xp.SetItem(entity, new Flow(edge, 0)) };
                    if (Row?.EnemyId is not null && O.GuildProgress is { } combat)
                    {
                        S = combat.CombatLevels(before, S);
                        RecordCombatRanks(before, T, combat);
                    }
                    _rows = OwnRows();
                    Row = ResolveAny(Row);
                    continue;
                }
                if (Goal is SlayerGoal slayer ? slayer.Met(S)
                    : Goal is WorldGoal.Made made && Rolls is not null ? Counter >= made.Quantity
                    : Goal is ProductGoal p ? p.Quantity - p.Current(S, Counter) <= 1e-9
                    : Progress(Goal, S, Counter) is var (gv, target) && target - gv <= 1e-9 * Math.Max(1, Math.Abs(target)))
                {
                    _events.Add(new TimedEvent(T, new GoalReached(Goal.Name), none));
                    Reached = true;
                    Finished = true;
                    break;
                }
                if (T >= O.HorizonHours) { Finished = true; break; }

                if (Busy) Row = null;
                var timing = Timing(Row);
                string? short0 = Row is null ? null : ShortOf(Row, S, timing, _isFree, online: _session.Online);
                // The game unequips a depleted toolbelt consumable even while the player is away.
                // Keep the same activity and recheck its remaining inputs at the unboosted rates.
                if (_session is { Online: false, Capped: false } && short0 is not null &&
                    Row is { Variant: null, EnemyId: null } held && held.Costs.ContainsKey(short0))
                {
                    var rows = held.Skill is { } key ? Tagged(key) : _rows;
                    var bare = rows.FirstOrDefault(r => r.RowId == held.RowId && r.Variant == PlanRow.NoPotion);
                    if (bare is { Unlocked: true } && !bare.Costs.ContainsKey(short0))
                    {
                        Row = bare;
                        _phase = 0;
                        continue;
                    }
                }
                bool running = Row is not null && !(_session is { Online: false, Capped: true }) && short0 is null;
                if (!running) _phase = 0;
                var due = new List<(double Dt, WorldEvent Event)>();
                if (running)
                {
                    var r = Row!;
                    double aph = r.ActionsPerHour;
                    double UntilXp(string skill, double gap, double rate) => timing.WholeActions
                        ? Until(gap, rate, aph, timing, _phase) : XpHours(r, skill, gap, rate);
                    if (level < ExperienceTable.SkillCap && r.XpPerHour > 0 && !(entity == CombatEngine.SlayerEntity && r.Slayer.Count > 0))
                        due.Add((UntilXp(entity, ExperienceTable.XpForLevel(level + 1) - xp, r.XpPerHour), new LevelUp(entity, level + 1, [])));
                    bool sideLevels = r.Training is not null || WorldCombat.DropOf(RowKey) is not null;
                    if ((sideLevels || r.EnemyId is not null && O.GuildProgress is not null) && r.XpTo is { } others)
                        foreach (var (skill, rate) in others)
                        {
                            if (!(rate > 0) || skill == entity || (skill == CombatEngine.SlayerEntity && r.Slayer.Count > 0)) continue;
                            double other = Value(S.Xp, skill);
                            int next = sideLevels ? Level(other) + 1 : O.GuildProgress!.NextCombatLevel(S, skill, r) ?? int.MaxValue;
                            if (next <= ExperienceTable.SkillCap)
                                due.Add((UntilXp(skill, ExperienceTable.XpForLevel(next) - other, rate), new LevelUp(skill, next, [])));
                        }
                    foreach (var (tid, perHour) in r.Progress ?? new Dictionary<string, double>())
                    {
                        if (!(perHour > 0) || (O.Techniques == TechniqueEvents.GoalOnly && Goal is not TechniqueSet &&
                            !(Goal is WorldGoal.Technique g && g.Id == tid))) continue;
                        int cap = Rates.TechniqueCap(tid);
                        double tx = Value(S.Techniques, tid);
                        int tl = MoreProgressReader.TechniqueLevel(tx, cap);
                        if (tl < cap) due.Add((Until(MoreProgressReader.TechniqueXpFor(tl + 1) - tx, perHour, aph, timing, _phase), new TechniqueLevelUp(tid, tl + 1)));
                    }
                    if (r.JournalXpPerCatch > 0 && aph > 0)
                    {
                        double current = S.Journal.GetValueOrDefault(r.RowId).Xp.Value;
                        int next = MoreProgressReader.JournalLevel(current) + 1;
                        if (next <= MoreProgressReader.JournalLevelCap)
                        {
                            double gap = MoreProgressReader.JournalXpFor(next) - current;
                            double time = Until(gap, r.JournalXpPerCatch * aph, aph, timing, _phase);
                            // A single catch can cross several of the early levels.
                            if (timing.WholeActions)
                            {
                                double after = current + Math.Round(time * aph + _phase) * r.JournalXpPerCatch;
                                next = Math.Max(next, MoreProgressReader.JournalLevel(after));
                            }
                            due.Add((time, new JournalLevelUp(r.RowId, next)));
                        }
                    }
                    WorldSlayer.Next(S, r, Goal, O, _phase, due);
                    if (Goal is CombatLevelSet group && r.Skill is null)
                        foreach (var (skill, left, rate) in group.Thresholds(S, r))
                        {
                            int next = Level(Value(S.Xp, skill)) + 1;
                            if (next <= ExperienceTable.SkillCap && ExperienceTable.XpForLevel(next) <= group.Total) continue;
                            due.Add((UntilXp(skill, left, rate), new TrainingTargetReached(skill)));
                        }
                    double goalRate = GoalRate(Goal, r, entity, SkillKey, _isFree);
                    if (Goal is PairedFights tasks)
                        foreach (var (task, left, rate) in tasks.Rates(S, r))
                            due.Add((Until(left, rate, aph, timing, _phase), new TargetComplete(task.Target.GoalId)));
                    // A shared course may overshoot one technique while another
                    // still needs XP. Test each threshold after TechniqueLevelUp.
                    if (goalRate > 0 && Goal is not TechniqueSet && !(Goal is WorldGoal.Made m && m.Item == Loot?.Item)
                        && !(Goal is ProductGoal product && product.Item == Loot?.Item)
                        && Progress(Goal, S, Counter) is var (v, want))
                        due.Add((Goal is WorldGoal.Xp ? UntilXp(entity, want - v, goalRate)
                            : Until(want - v, goalRate, aph, timing, _phase), new GoalReached(Goal.Name)));
                    foreach (var (id, perHour) in r.Costs)
                    {
                        if (perHour <= 0 || _isFree(id)) continue;
                        // Spend existing stock first. Once it runs out, the
                        // next actual stretch determines the size of the order.
                        // If this enemy also drops the consumable, a partial kill's expected
                        // return cannot prepay the next kill. Pricing each shrinking fraction
                        // separately would produce an infinite series of refill boundaries.
                        if (_session.Online && O.FightShopping?.Covers(r, id) == true &&
                            !HasInput(S, r, id, perHour, timing.WholeActions || r.Gives.GetValueOrDefault(id) > 0)) continue;
                        double bill = r.RecipeInputs?.GetValueOrDefault(id) ?? 0;
                        due.Add((Lasts(Math.Max(0, S.Stock(id)), perHour, aph, timing, _phase, bill), new InputRunsOut(id)));
                    }
                    if (_gather is { } gat && gat.Item != Loot?.Item && gat.Target > S.Stock(gat.Item)
                        && NetOutput(r, gat.Item) is var net and > 0)
                        due.Add((Until(gat.Target - S.Stock(gat.Item), net, aph, timing, _phase), new StockReached(gat.Item)));
                    if (NextRecipe(r) is { } recipe) due.Add((recipe.Hours, recipe.Event));
                    if (NextGuild(entity, r) is { } guild)
                        due.Add((guild.Hours, new GuildWorkDone(r.RowId, guild.Name)));
                }
                var view = new LaneView(S, T, Start.Time, _session.Online);
                // Past the offline cap no game ticks run: lanes stand still until the player is back.
                foreach (var lane in _session is { Online: false, Capped: true } ? [] : O.Lanes)
                    if (lane.Next(view) is { } next)
                        due.Add((Math.Max(0, next.At - T), next.Event));
                if (!_session.Capped && O.Passive?.Next(_passive, view, _waiting, _crops, running || Busy || !_session.Online) is { } supply)
                    due.Add((Math.Max(0, supply.At - T), supply.Event));
                if (Busy) due.Add((Math.Max(0, _busyUntil - T), new DetourEnds(_pending!.Id)));
                if (_session.Online && _session.NextAway < O.Away.Count)
                    due.Add((Math.Max(0, O.Away[_session.NextAway].Start - T), new AwayStarts(O.Away[_session.NextAway].Hours)));
                if (!_session.Online)
                {
                    due.Add((Math.Max(0, _session.GapEnd - T), new SessionStarts()));
                    if (!_session.Capped && _session.GapStart + O.OfflineCapHours < _session.GapEnd)
                        due.Add((Math.Max(0, _session.GapStart + O.OfflineCapHours - T), new OfflineCapReached()));
                }
                _batch = null;
                if (running && Loot is not null)
                {
                    double window = O.HorizonHours - T;
                    foreach (var d in due) window = Math.Min(window, d.Dt);
                    _batch = Roll(window);
                    if (_batch is { Reached: true } paid)
                        due.Add((paid.Hours, _gather is not null ? new StockReached(Loot.Item) : new GoalReached(Goal.Name)));
                    else if (_batch is { Rank: { } rank } ranked)
                        due.Add((ranked.Hours, new GuildWorkDone(Row!.RowId, rank)));
                }
                if (running && Row is { Replay.FirstMeal: not null } fight &&
                    PrepareMeal(fight, due.Count == 0 ? O.HorizonHours - T : Math.Min(O.HorizonHours - T, due.Min(d => d.Dt)))) continue;
                if (running && Loot is not null && due.Count == 0 && double.IsFinite(O.HorizonHours))
                    return new Step(O.HorizonHours - T, [], true, short0, view);
                if (double.IsFinite(O.HorizonHours) && due.Count > 0 && due.Min(d => d.Dt) > O.HorizonHours - T)
                    // Let the caller interrupt this last step for a watched drop or a scheduled
                    // death. Apply closes the window if neither arrives before the horizon.
                    return new Step(O.HorizonHours - T, [], running, short0, view);
                if (due.Count == 0 && running && StochasticPending?.Invoke(this) == true)
                    // Only stochastic events can come (a forked drop the goal waits for): a step to the horizon, or open-ended.
                    return new Step(double.IsFinite(O.HorizonHours) ? O.HorizonHours - T : double.PositiveInfinity, [], running, short0, view);
                if (due.Count == 0)
                {
                    string why = _waiting is { } wait ? O.Passive!.Shortfall(wait.Item, S)
                        : Row is not null ? $"{Row.Name} cannot run" : _order is { } order
                        ? $"cannot obtain {order.Action.Label} with these supplies"
                        : _guild is { } guild ? $"cannot finish {guild.Name} with the chosen activities" : "no usable action";
                    _events.Add(new TimedEvent(T, new Stuck(why) { UnavailableIngredients = _unavailableIngredients }, none));
                    Finished = true;
                    break;
                }

                double dt = due.Min(d => d.Dt);
                // Large quantities of a very rare drop can put the next kill that pays the
                // goal thousands of years away, even if the opening estimate fits the clock.
                if (Math.Round((T + dt) * TimeSpan.TicksPerHour) >= DateTime.MaxValue.Ticks - Start.Time.Ticks)
                {
                    _events.Add(new TimedEvent(T, new Stuck(Stuck.DateLimit), none));
                    Finished = true;
                    break;
                }
                var batch = due.Where(d => d.Dt - dt <= TieTolerance * Math.Max(1, dt)).Select(d => d.Event).ToList();
                batch.Sort(WorldEvent.Compare);
                return new Step(dt, batch, running, short0, view);
            }
            return null;
        }

        /// <summary>
        /// Writes the flows out over <paramref name="hours"/> (no event fires): the activity runs if <paramref name="running"/>.
        /// A fork uses it to move to a stochastic arrival inside a step; the step's own events are then found again.
        /// </summary>
        public void AdvanceBy(double hours, bool running)
        {
            var row = running ? Row : null;
            // A competing death can cut a preview short. Commit only rolls through this instant.
            var paid = row is null || Loot is null ? null : _batch?.Hours == hours ? _batch : Roll(hours);
            if (paid is not null && SkillingLoot is not null) paid = paid.WithGear(row!, _phase, O.WholeActions);
            if (paid is not null) Rolls = SupplyingTheft ? Rolls!.AfterSupply(paid.Next) : paid.Next;
            _batch = null;
            double actions = Done(row, hours, _phase, Timing(row));
            if (row?.EnemyId is not null)
            {
                double working = row.ActionsPerHour > 0 ? actions / row.ActionsPerHour : hours;
                if (row.Replay?.FirstMeal is not null) row = MealFor(row, working);
                _mealHp = row.Replay?.FirstMeal?.After(_mealHp ?? S.CurrentHitpoints, working).Hp;
            }
            // Hit XP accrues in combat. Armour and ward XP and loot arrive on death.
            // Keep the fight in progress across a level or an instant burial.
            double? kills = _training && row is { EnemyId: not null, ActionsPerHour: > 0 } &&
                paid is null ? Done(row, hours, _phase, WholeTiming) : null;
            if (hours > 0 && _session.Online && row?.EnemyId is not null && O.FightShopping is { } shopping)
                OrderForFight(shopping, row, row.ActionsPerHour > 0 ? actions / row.ActionsPerHour : hours);
            var before = S;
            (S, Counter) = EventLoop.Advance(S, Start, T + hours, row, hours, actions, Goal, Counter,
                row is null ? Entity! : RowEntity, _isFree, _timingOnly ? null : _stretches, SkillKey, _session.Online, T, _gather?.Target, O.Slayer?.Sample ?? 0,
                paid, SharedStats, CombatOdds, _order?.Action.Id ?? _guild?.Id, _gather?.Item, kills);
            if (row?.EnemyId is not null && O.GuildProgress is { } combat)
            {
                double working = row.ActionsPerHour > 0 ? actions / row.ActionsPerHour : hours;
                double lootHours = kills is { } n ? n / row.ActionsPerHour : working;
                double killHours = row.ActionsPerHour > 0
                    ? (kills ?? Done(row, hours, _phase, WholeTiming)) / row.ActionsPerHour : 0;
                S = combat.CombatItems(combat.CombatLevels(before, S), row, lootHours, paid);
                S = combat.CombatEvents(before, S, row, Goal, working, killHours);
                RecordCombatRanks(before, T + hours, combat);
            }
            else if (row is not null && actions > 0)
            {
                double working = row.ActionsPerHour > 0 ? actions / row.ActionsPerHour : hours;
                string entity = RowEntity;
                var order = RowKey == SkillKey ? _guild : null;
                if (O.GuildProgress is { } progress && progress.Tracks(S, entity))
                {
                    List<string>? completed = !_timingOnly && Goal is GuildRankGoal rankGoal && rankGoal.Entity == entity ? [] : null;
                    S = progress.Credit(before, S, entity, row, working, paid, completed);
                    if (completed is { Count: > 0 })
                        _stretches[^1] = _stretches[^1] with { CompletedTasks = completed };
                    if (S.Guild[entity].RankMin is { } rank && rank != before.Guild[entity].RankMin)
                        EarnRank(entity, "guild:" + rank, progress.Name(rank), T + hours);
                }
                else if (order is not null)
                {
                    S = order.Refresh(order.Credit(S, row, working));
                    if (order.Earned(S)) EarnRank(entity, order.Id, order.Name, T + hours);
                }
                if (order?.Earned(S) == true)
                {
                    _guild = null;
                    _gather = null;
                    _supplying = null;
                }
            }

            if (row is null && hours > 0 && !_timingOnly && !_session.Capped && _waiting is { } wait)
                _stretches[^1] = _stretches[^1] with { Name = O.Passive!.WaitFor(wait.Item), SupplyItem = wait.Item };
            if (row is not null) _phase = NextPhase(_phase, hours * row.ActionsPerHour);
            T += hours;
        }

        // A qualifying action earns the rank even if the XP goal ends
        // the plan before the next decision.
        private void EarnRank(string skill, string id, string name, double at)
        {
            _events.Add(GuildProgress.Promotion(skill, id, name, at));
            _foodPrices = [];
        }

        private void RecordCombatRanks(WorldSnapshot before, double at, GuildProgress progress)
        {
            if (S.Guild == before.Guild) return;
            foreach (var (_, skill) in WorldCombat.Skills)
                if (S.Guild.GetValueOrDefault(skill)?.RankMin is { } rank && rank != before.Guild.GetValueOrDefault(skill)?.RankMin)
                    EarnRank(skill, "guild:" + rank, progress.Name(rank), at);
        }

        // A fixed kill count can include supplies that the first attack
        // alone would never request. Run the same whole-batch work as a
        // stock goal. Keep the fight as the consumer for the next choice.
        private PlanRow? SupplyKills(PlanRow fight)
        {
            if (KillStock(fight) is { } check && check.Covered < check.Samples * check.Chance)
                foreach (var line in check.Items)
                {
                    string item = line.Item;
                    if (item == PrayerRules.Points && Policy.UseOnlyAvailablePrayer) continue;
                    double missing = line.Ready - Math.Max(0, S.Stock(item));
                    if (missing <= 1e-9) continue;

                    // An optional margin must not block a playable fight or
                    // spend one of its other supplies to make the first.
                    var prices = new Prices { Checks = check.Items.Count > 1 ? [] : null, FirstAvailable = true };
                    if (UnitHours(item, prices, item == PrayerRules.Points && CanFundPrayers, quantity: missing) is null ||
                        prices.Checks?.Any(c => c.Item != item && check.Items.Any(s => s.Item == c.Item)) == true) continue;

                    var order = new PlanRow(fight.RowId, fight.Name, true, 0, 0, 0, Empty,
                        new Dictionary<string, double> { [item] = line.Ready });
                    var next = Supply(order, 1);
                    if (!ReferenceEquals(next, order)) return next;
                }
            return Supply(fight);
        }

        // A kill goal has a known end. Prepare only up to the next
        // assignment or horizon. Do not spend or draw from protected
        // stock, or turn a fractional replay into another full fight.
        private CombatStock? KillStock(PlanRow row)
        {
            if (O.KillSupplies is not { } order || !_session.Online || row.Skill is not null ||
                Goal is not WorldGoal.Combat { Target: { Measure: "kills", Dungeon: null } } goal ||
                row.FightProgressPerHour != row.ActionsPerHour || !(row.ActionsPerHour > 0)) return null;
            double hours = Math.Min(O.HorizonHours - T, WorldSlayer.Next(S, row, Goal, O, PhaseFor(row)));
            if (Policy.UseOnlyAvailablePrayer && row.Prayer.SpentPerHour > 0)
                hours = Math.Min(hours, S.Stock(PrayerRules.Points) / row.Prayer.SpentPerHour);
            double kills = Math.Min(goal.Target.Need - Counter, hours * row.ActionsPerHour);
            return CombatStock.ForKills(S, row, kills, _isFree, order);
        }

        private void BuyFightSupply(FightShopping shopping, PlanRow row, string item, double required)
        {
            double missing = required - Math.Max(0, S.Stock(item));
            if (missing > 1e-9 && !_isFree(item) && shopping.Covers(row, item))
                Convert(shopping.Order(item), item, Math.Ceiling(missing - 1e-9), fightSupply: true);
        }

        // Record the order at the start of this stretch, after the loot
        // rolls, horizon and other interruptions have fixed its duration.
        // Pricing a mean wait here would buy past the end of lucky routes
        // and make their unused supplies available to later goals.
        private void OrderForFight(FightShopping shopping, PlanRow row, double hours)
        {
            if (MissingMeal(row, S, _isFree) is { } food) BuyFightSupply(shopping, row, food, 1);
            foreach (var (id, perHour) in row.Costs)
                BuyFightSupply(shopping, row, id, row.InputBill(id, perHour, hours));
        }

        // A shorter crop can be ready before the ingredient that is holding
        // up the next planting. End the wait at the first manual harvest,
        // including any intervening automatic ticks in that same wait.
        private void WaitUntilHarvest(SavedSupplies passive, string item)
        {
            if (_stretches.Count == 0 || _stretches[^1].SupplyItem is not { } previous || previous == item) return;
            double since = _events.LastOrDefault(e => e.Supply?.Manual == true || e.Event is Converted or ActionTaken)?.Hours ?? 0;
            string label = passive.WaitFor(item);
            for (int i = _stretches.Count - 1; i >= 0; i--)
            {
                var s = _stretches[i];
                if (s.SupplyItem != previous || s.From < since - 1e-9) break;
                _stretches[i] = s with { Name = label, SupplyItem = item };
            }
        }

        /// <summary>Takes a step: writes the flows out to its events, runs their handlers in tie order, lets the policy choose.</summary>
        public void Apply(Step step)
        {
            var none = ImmutableHashSet<WorldInput>.Empty;
            string entity = Entity!;
            double dt = step.Dt;
            var batch = step.Batch;
            bool running = step.Running;
            string? short0 = step.Short;
            var view = step.View;
            AdvanceBy(dt, running);
            if (batch.Count == 0) { Finished = true; return; } // The horizon closed without a stochastic arrival.

            bool wasOnline = _session.Online;
            string? fightArea = Row?.FightArea;
            var fired = new List<WorldEvent>();
            // XP maps are immutable. Only price a level when the batch actually changes it.
            var xpBefore = S.Xp;
            var laneSkills = new HashSet<string>(StringComparer.Ordinal);
            LaneEvent? automatic = null;
            for (int i = 0; i < batch.Count || automatic is not null;)
            {
                var e = automatic ?? batch[i++];
                var prior = S;
                automatic = null;
                IReadOnlySet<WorldInput> touched;
                SupplyChange? change = null;
                bool done = false;
                if (e is LaneEvent le && _lanes.TryGetValue(le.Lane, out var lane))
                {
                    var before = S.Xp;
                    var now = new LaneView(S, T, Start.Time, _session.Online) { GuildProgress = O.GuildProgress };
                    var passive = _passive.Contains(lane) ? O.Passive : null;
                    var outcome = passive?.Fire(lane, le, now, out change) ?? lane.Fire(le, now);
                    S = outcome.World;
                    if (!_timingOnly && passive is not null && le is PlotHarvested { Auto: false, Item: { } harvested })
                        WaitUntilHarvest(passive, harvested);
                    automatic = outcome.Automatic;
                    if (Goal is ProductGoal { Gain: true } product && change is not null)
                    {
                        double? credit = product.Work?.PassiveCredit(le);
                        if (credit > 0) change = change with { TaskProgress = credit };
                        Counter += credit ?? change.Gives.GetValueOrDefault(product.Item);
                    }
                    touched = outcome.Touched;
                    if (before != S.Xp)
                        foreach (var (k, f) in S.Xp)
                            if (!before.TryGetValue(k, out var b0) || b0.Value != f.Value) laneSkills.Add(k);
                }
                else
                {
                    // Back after a capped gap: the lanes' timers stood still from the cap to now.
                    if (e is SessionStarts && _session is { Online: false, Capped: true })
                    {
                        var by = TimeSpan.FromTicks((long)Math.Round((T - (_session.GapStart + O.OfflineCapHours)) * TimeSpan.TicksPerHour));
                        if (by > TimeSpan.Zero)
                            foreach (var l in _lanes.Values) S = l.Delay(S, by);
                    }
                    double counter = Counter;
                    var before = S;
                    WorldSnapshot s2;
                    (s2, _session, counter, touched, done) = Handle(e, S, _session, counter, Goal, entity, O, T);
                    S = s2;
                    if (running && Row?.EnemyId is not null && before.Xp != S.Xp && O.GuildProgress is { } combat)
                    {
                        // Level and goal events can snap XP up by a rounding sliver.
                        S = combat.CombatLevels(before, S);
                        RecordCombatRanks(before, T, combat);
                    }
                    Counter = counter;
                }
                if (e is StockReached stock && _gather is { } batchGoal)
                {
                    // Snap the rounding sliver just as for XP thresholds. A recipe needs its
                    // full input. In a gap this event fires once and the activity keeps running.
                    bool wallet = stock.Item == PrayerRules.Points;
                    var inventory = wallet ? S.Currencies : S.Bank;
                    var held = inventory.GetValueOrDefault(stock.Item);
                    if (held.Value < batchGoal.Target && batchGoal.Target - held.Value <= 1e-9 * Math.Max(1, batchGoal.Target))
                    {
                        inventory = inventory.SetItem(stock.Item, held with { Value = batchGoal.Target });
                        S = wallet ? S with { Currencies = inventory } : S with { Bank = inventory };
                    }
                    _gather = null;
                }
                double paid = 0;
                if (e is DetourEnds)
                {
                    // A study or Guild task can itself give XP. Never credit it at the start of a detour
                    // (a shorter horizon or an already reached goal would make the work free).
                    var before = S;
                    S = _pending!.Apply(S);
                    // The purchase is applied here. An unfinished detour hasn't spent its price yet.
                    paid = Value(before.Currencies, UnitCosts.Gold) - Value(S.Currencies, UnitCosts.Gold);
                    _foodPrices = [];
                    _pending = null;
                    _busyUntil = double.NaN;
                    var changes = ImmutableHashSet.CreateBuilder<WorldInput>();
                    if (before.Bank != S.Bank) changes.Add(WorldInput.Bank);
                    if (before.Currencies != S.Currencies) changes.Add(WorldInput.Currencies);
                    if (before.ShopPurchases != S.ShopPurchases) changes.Add(WorldInput.ShopPurchases);
                    if (before.Worn != S.Worn) changes.Add(WorldInput.Worn);
                    if (before.Toolbelts != S.Toolbelts) changes.Add(WorldInput.Toolbelts);
                    if (before.Astrology != S.Astrology) changes.Add(WorldInput.Astrology);
                    if (before.Guild != S.Guild) changes.Add(WorldInput.Guild);
                    if (before.GuildTasks != S.GuildTasks) changes.Add(WorldInput.GuildTasks);
                    if (before.Statistics != S.Statistics) changes.Add(WorldInput.Statistics);
                    if (before.Xp != S.Xp)
                    {
                        changes.Add(WorldInput.Xp);
                        changes.Add(WorldInput.Levels);
                        foreach (var k in S.Xp.Keys.Where(k => Level(Value(S.Xp, k)) > Level(Value(xpBefore, k)))) laneSkills.Add(k);
                    }
                    touched = changes.ToImmutable();
                }
                var ev = e is LevelUp lu ? lu with
                {
                    ReviewTraining = Row?.Training is not null,
                    Unlocks = KeyOf(lu.Skill) is { } lk ? UnlocksFor(lk, lu.Level) : [],
                } : e is DetourEnds buy && paid > 0 ? buy with { GoldSpent = paid } : e;
                if (e is SlayerCompleted finished)
                {
                    var before = S;
                    (S, ev) = WorldSlayer.Complete(S, Start, finished, O.Slayer, fightArea, (Goal as SlayerGoal)?.Master, SharedStats);
                    if (O.GuildProgress is { } progress)
                    {
                        S = progress.Assignment(before, S, finished.Master);
                        RecordCombatRanks(before, T, progress);
                    }
                    if (ev is SlayerCompleted { AutoSelected: true, Next.EnemyId: { } selected })
                        fightArea = O.Slayer!.Pools[finished.Master].First(selected)?.Area;
                    touched = ImmutableHashSet.Create(WorldInput.SlayerTasks, WorldInput.Statistics, WorldInput.Xp, WorldInput.Currencies);
                }
                fired.Add(ev);
                // A fight may only be checking whether a pending drop can
                // now earn the rank. RecordCombatRanks logs actual promotions.
                if (ev is not GuildWorkDone || Row?.EnemyId is null) Record(ev, touched, change);
                if (ev is LaneEvent && O.GuildProgress?.PassiveRank(prior, S, T) is { } promotion)
                {
                    _events.Add(promotion);
                    _foodPrices = [];
                }
                Reached |= done;
            }
            // XP a lane gave (a harvest, a ranching tick): a level-up event for every level it crossed.
            foreach (var k in laneSkills.Order(StringComparer.Ordinal))
            {
                int from = Level(Value(xpBefore, k)), to = Level(Value(S.Xp, k));
                string? key = k == entity ? SkillKey : Rates.SkillKey(k);
                for (int l = from + 1; l <= to; l++)
                {
                    var up = new LevelUp(k, l, key is null ? [] : UnlocksFor(key, l));
                    fired.Add(up);
                    Record(up, ImmutableHashSet.Create(WorldInput.Levels));
                }
            }
            // A stalled activity whose inputs a lane just brought can run again.
            if (Row is not null && short0 is not null && S.Stock(short0) > view.World.Stock(short0)
                && ShortOf(Row, S, Timing(Row), _isFree) is null)
            {
                var back = new InputAvailable(short0);
                fired.Add(back);
                Record(back, ImmutableHashSet.Create(short0 == PrayerRules.Points ? WorldInput.Currencies : WorldInput.Bank));
            }
            if (Reached) { Finished = true; return; }
            if (Progress(Goal, S, Counter) is var (value, target) && value >= target) return; // Prepare records the goal.

            // A timer firing halfway through gathering another input
            // must not discard the unfinished action or split its order.
            if (running && O.Passive is not null && _gather is { } gathering &&
                S.Stock(gathering.Item) < gathering.Target - 1e-9 &&
                // A meal can consume part of an in-progress feed order.
                // Reprice the remaining meals against the new bank.
                !(O.Passive.GatherUpkeep && fired.Any(e => e is RanchFed or EnclosureRepair)) &&
                batch.All(e => e is LaneEvent le && _passive.Contains(_lanes[le.Lane])) &&
                ShortOf(Row!, S, Timing(Row), _isFree) is null) return;

            var prev = Row;
            _rows = OwnRows();
            Row = ResolveAny(Row);
            // The new journal level changes the yield per catch. Keep
            // gathering to the same stock target if the method still works.
            if (running && Row is { Hunt: not null } hunt && hunt.Hunt == prev?.Hunt &&
                _gather is { } order && S.Stock(order.Item) < order.Target - 1e-9 &&
                fired.All(e => e is JournalLevelUp) && NetOutput(hunt, order.Item) > 0 &&
                ShortOf(hunt, S, Timing(hunt), _isFree) is null) return;
            // Online (this includes the moment an away period starts), or just back: choose. In a gap the activity runs on.
            if (Busy) Row = null;
            else if (wasOnline || fired.Any(e => e is SessionStarts))
                Decide(new Choice(S, T, SkillKey, _rows, Row, fired, fired.Any(e => e is AwayStarts)));
            ResetPhaseIfChanged(prev);

            void Record(WorldEvent ev, IReadOnlySet<WorldInput> touched, SupplyChange? supply = null)
            {
                bool deferred = !wasOnline && ev.Kind == EventKind.Decision && !batch.Any(b => b is SessionStarts);
                _events.Add(new TimedEvent(T, ev, touched, deferred) { Supply = supply });
            }
        }

        /// <summary>
        /// Fires a stochastic event now (EVENT_WORLD_MODEL §4.4): the handler's snapshot and goal progress, then, for a
        /// decision while online, the policy chooses again. <paramref name="stops"/>: the activity ends (a death); offline it
        /// stays stopped until the player is back.
        /// </summary>
        public void Inject(WorldEvent e, WorldSnapshot after, double goalProgress, bool stops, IReadOnlySet<WorldInput> touched)
        {
            S = after;
            if (e is Died && Row?.EnemyId is { } enemy)
            {
                if (Rolls is not null) Rolls = Rolls with { Phase = 0 };
                S = S with { CombatProgress = S.CombatProgress.Remove(WorldCombat.SlayerPrefix + enemy) };
            }
            Counter += goalProgress;
            _events.Add(new TimedEvent(T, e, touched, !_session.Online && e.Kind == EventKind.Decision));
            if (goalProgress > 0 && Progress(Goal, S, Counter) is var (value, target) && value >= target) return;
            var prev = Row;
            _rows = OwnRows();
            Row = stops ? null : ResolveAny(Row);
            if (Busy) Row = null;
            else if (_session.Online && e.Kind == EventKind.Decision)
                Decide(new Choice(S, T, SkillKey, _rows, Row, [e], false));
            ResetPhaseIfChanged(prev);
        }

        private List<string> UnlocksFor(string key, int level)
        {
            if (WorldCombat.IsTarget(key) || WorldCombat.IsTraining(key)) return [];
            // A supply order uses the same current skill tables for unlocks as for gathering.
            var rows = Goal is WorldGoal.Stock ? Tagged(key) : Rates.Rows(S, key);
            return rows.Where(x => x.Unlocked && x.LevelRequired == level).Select(x => x.RowId).Distinct(StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// Actions completed over <paramref name="hours"/> of a row: fractional (<c>hours × actions per hour</c>), or with whole
    /// actions those that finish in the stretch (counting the one in progress).
    /// </summary>
    private static double Done(PlanRow? row, double hours, double phase, LoopOptions o)
    {
        if (row is null || !(row.ActionsPerHour > 0)) return 0;
        double a = hours * row.ActionsPerHour;
        return o.WholeActions ? Math.Floor(phase + a + 1e-9) : a;
    }

    /// <summary>The share of an action done after <paramref name="actions"/> more (whole numbers land on 0).</summary>
    private static double NextPhase(double phase, double actions)
    {
        double p = phase + actions;
        double f = p - Math.Floor(p);
        return f < 1e-9 || 1 - f < 1e-9 ? 0 : f;
    }

    /// <summary>Whether an away period starts right at <paramref name="t"/> (so the first choice is what runs through it).</summary>
    private static bool LeavingAt(LoopOptions o, Session session, double t) =>
        session.NextAway < o.Away.Count && o.Away[session.NextAway].Start <= t;

    /// <summary>The same row (id and setup) among freshly computed rows, at the new levels; null when it is gone.</summary>
    private static PlanRow? Resolve(IReadOnlyList<PlanRow> rows, PlanRow? row) =>
        row is null ? null : rows.FirstOrDefault(r => r.RowId == row.RowId && r.Variant == row.Variant);

    /// <summary>Does the bank cover this input for the next action at the current rate?</summary>
    public static bool HasInput(WorldSnapshot s, string id, double perHour, double actionsPerHour, bool whole) =>
        whole && actionsPerHour > 0 ? s.Stock(id) + 1e-9 >= perHour / actionsPerHour : s.Stock(id) > 1e-9;

    public static bool HasInput(WorldSnapshot w, PlanRow row, string item, double perHour, bool whole) =>
        w.Stock(item) + 1e-9 >= row.Required(item) &&
        (perHour <= 0 || HasInput(w, item, perHour, row.ActionsPerHour, whole));

    public static bool MissingPrayer(PlanRow row, WorldSnapshot w, Func<string, bool>? free) =>
        row.PrayerActivation > 0 && w.Stock(PrayerRules.Points) + 1e-9 < row.PrayerActivation && free?.Invoke(PrayerRules.Points) != true;

    /// <summary>One unspent item is needed to keep a damage-free food bonus active.</summary>
    public static string? MissingMeal(PlanRow row, WorldSnapshot w, Func<string, bool>? free) =>
        row.Meal is { KeepOne: true, Item: { } item } && Value(w.Bank, item) + 1e-9 < 1 && free?.Invoke(item) != true ? item : null;

    /// <summary>
    /// The first input (ordinal) the bank lacks for the rest of the current action (continuous: any of it), or null when
    /// the row can run.
    /// </summary>
    private static string? ShortOf(PlanRow row, WorldSnapshot s, LoopOptions o, Func<string, bool> isFree, bool recipe = false, bool online = true)
    {
        var shopping = online && !recipe ? o.FightShopping : null;
        if (MissingMeal(row, s, isFree) is { } meal && shopping?.Covers(row, meal) != true) return meal;
        if (MissingPrayer(row, s, isFree)) return PrayerRules.Points;
        string? passive = null;
        foreach (var (id, perHour) in row.Costs.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (isFree(id) || shopping?.Covers(row, id) == true) continue;
            if (recipe ? s.Stock(id) >= perHour : HasInput(s, row, id, perHour, o.WholeActions)) continue;
            // Gather other ingredients while crops grow and pastures produce.
            if (o.Passive?.Supplies(id) != true) return id;
            passive ??= id;
        }
        return passive;
    }

    /// <summary>
    /// Hours until a quantity growing at <paramref name="rate"/> per hour gains <paramref name="gap"/>: closed form, or
    /// whole actions rounded up (<c>⌈gap / gain per action⌉ / actions per hour</c>).
    /// </summary>
    /// <remarks>
    /// <paramref name="phase"/>: the share of the current action already done. With whole actions, XP, items and inputs
    /// move when an action completes, so the gap counts from the last completed action.
    /// </remarks>
    internal static double Until(double gap, double rate, double actionsPerHour, LoopOptions o, double phase = 0)
    {
        if (gap <= 0) return 0;
        if (!(rate > 0)) return double.PositiveInfinity;
        if (!o.WholeActions || !(actionsPerHour > 0)) return gap / rate;
        double perAction = rate / actionsPerHour;
        return Math.Max(0, Math.Ceiling(gap / perAction - 1e-9) - phase) / actionsPerHour;
    }

    /// <summary>Hours a stock lasts at <paramref name="perHour"/>: closed form, or whole actions it pays for (rounded down).</summary>
    internal static double Lasts(double stock, double perHour, double actionsPerHour, LoopOptions o, double phase = 0, double required = 0)
    {
        if (stock + 1e-9 < required) return 0;
        if (!(perHour > 0)) return double.PositiveInfinity;
        if (!(actionsPerHour > 0) || (!o.WholeActions && required <= 0)) return stock / perHour;
        double perAction = perHour / actionsPerHour;
        double actions = required > 0 ? IngredientRate.PayableActions(stock, perAction, required)
            : Math.Floor(stock / perAction + 1e-9);
        return Math.Max(0, actions - phase) / actionsPerHour;
    }

    /// <summary>The goal's measure now and its target.</summary>
    private static (double Value, double Target) Progress(WorldGoal goal, WorldSnapshot s, double counter) => goal switch
    {
        GuildRankGoal rank => (rank.Points(s), rank.Target),
        WorldGoal.Xp x => (Value(s.Xp, x.Skill), x.Total),
        WorldGoal.Technique t => (Value(s.Techniques, t.Id), t.Total),
        TechniqueSet set => (0, set.RemainingXp(s)),
        CombatLevelSet group => (0, group.RemainingXp(s)),
        WorldGoal.Stock batch => (batch.Ready(s) ? 1 : 0, 1),
        WorldGoal.Actions a => (counter, a.Count),
        WorldGoal.Combat c => (counter, c.Target.Need),
        PairedFights g => (g.Reached(s) ? 1 : 0, 1),
        SlayerGoal g => (g.Value(s), g.Target),
        ProductGoal p => (p.Current(s, counter), p.Quantity),
        WorldGoal.Made m => (counter, m.Quantity),
        _ => (0, 0),
    };

    /// <summary>How fast a row moves the goal's measure.</summary>
    private static double GoalRate(WorldGoal goal, PlanRow r, string entity, string skillKey, Func<string, bool>? free = null) => goal switch
    {
        WorldGoal.Xp { Skill: CombatEngine.SlayerEntity } when r.Slayer.Count > 0 => 0,
        WorldGoal.Xp x => x.Skill == entity ? r.XpPerHour : 0,
        WorldGoal.Technique t => t.Rate(r),
        TechniqueSet => r.Guild?.TechniqueXp ?? 0,
        // A recipe that also supplies another selected row still counts once.
        WorldGoal.Actions { RowIds: { } ids } a => (r.Skill is null || r.Skill == skillKey) && ids.Contains(r.RowId) ? a.Rate(r) : 0,
        WorldGoal.Actions => r.Skill is null ? r.ActionsPerHour : 0,
        WorldGoal.Combat => r.Skill is null ? r.FightProgressPerHour ?? 0 : 0,
        ProductGoal p => p.Rate(r, free),
        // A combat loot goal counts only combat gains, even if making its ammo yields the same item.
        WorldGoal.Made m when r.EnemyId is not null || WorldCombat.DropOf(skillKey) is null => r.Gives.GetValueOrDefault(m.Item),
        _ => 0,
    };

    /// <summary>
    /// Writes the flows out over <paramref name="hours"/> of <paramref name="row"/> (null: only time passes) and records
    /// the stretch: XP, items made into the bank, inputs out of it (free ones aside), technique XP, currencies earned.
    /// </summary>
    /// <remarks>
    /// <paramref name="actions"/>: actions completed in the stretch. Quantities move by them (<c>actions ÷ actions per
    /// hour</c> hours' worth): the same as <paramref name="hours"/> with fractional actions; with whole actions, only what
    /// completed actions gave. Rows without an action rate flow by the hour.
    /// <paramref name="completedKills"/> limits enemy drops, gold and Slayer credit to kills
    /// while XP and consumables still follow the time spent attacking.
    /// </remarks>
    internal static (WorldSnapshot, double) Advance(WorldSnapshot s, WorldSnapshot start, double at, PlanRow? row, double hours, double actions, WorldGoal goal,
        double counter, string entity, Func<string, bool> isFree, List<WorldStretch>? stretches, string skillKey, bool online, double from,
        double? stockTarget = null, int slayerSample = 0, LootRolls.Batch? paid = null, WorldSlayer.SharedStats? shared = null,
        ActivityOdds? combatOdds = null, string? forUpgrade = null, string? supplyItem = null, double? completedKills = null)
    {
        var time = start.Time + TimeSpan.FromTicks((long)Math.Round(at * TimeSpan.TicksPerHour));
        if (row is null || hours <= 0)
        {
            if (hours > 0 && stretches is not null)
            {
                int lv = Level(Value(s.Xp, entity));
                stretches.Add(new WorldStretch(skillKey, null, null, null, from, at, lv, lv, 0, 0, Empty, Empty, online));
            }
            return (s with { Time = time }, counter);
        }
        if (row.ActionsPerHour > 0) hours = actions / row.ActionsPerHour;
        double lootHours = completedKills is { } kills ? kills / row.ActionsPerHour : hours;
        double xp0 = Value(s.Xp, entity);
        var groupStart = stretches is not null && goal is CombatLevelSet group && row.Training is not null
            ? group.Skills.ToDictionary(id => id, id => Value(s.Xp, id), StringComparer.Ordinal) : null;
        bool discreteSlayer = row.Slayer.Count > 0;
        double Gain(string skill, double rate) => completedKills is null ? rate * hours
            : CombatXp.For(row, skill, rate).Earned(hours, completedKills);
        double primary = discreteSlayer && entity == CombatEngine.SlayerEntity ? 0 : Gain(entity, row.XpPerHour);
        double xp1 = xp0 + primary;
        var xpMap = s.Xp.SetItem(entity, new Flow(xp1, row.XpPerHour));
        foreach (var (other, perHour) in row.XpTo ?? Empty)
            if (!(discreteSlayer && other == CombatEngine.SlayerEntity) && Gain(other, perHour) is var q and > 0) xpMap = xpMap.SetItem(other, new Flow(Value(xpMap, other) + q, perHour));
        var bank = s.Bank.ToBuilder();
        var currencies = s.Currencies;
        var gives = stretches is not null || goal is ProductGoal { Gain: true } ? new Dictionary<string, double>(StringComparer.Ordinal) : null;
        var costs = stretches is not null ? new Dictionary<string, double>(StringComparer.Ordinal) : null;
        string? rolled = paid?.Next.Drop?.Item;
        foreach (var (id, perHour) in row.Gives)
            if ((paid?.Amount(id, perHour * lootHours) ?? perHour * lootHours) is var q and > 0)
            {
                gives?[id] = q;
                bank[id] = new Flow(Value(s.Bank, id) + q, perHour);
            }
        foreach (var (id, perHour) in row.Costs)
            if (perHour * hours is var q and > 0)
            {
                costs?[id] = q;
                if (isFree(id)) continue;
                if (id == PrayerRules.Points)
                {
                    currencies = currencies.SetItem(id, new Flow(Math.Max(0, s.Stock(id) - q), -perHour));
                    continue;
                }
                double left = (bank.TryGetValue(id, out var had) ? had.Value : 0) - q;
                bank[id] = new Flow(Math.Max(0, left), -perHour);
            }
        var journal = s.Journal;
        if (row.JournalXpPerCatch > 0 && actions > 0)
        {
            var entry = journal.GetValueOrDefault(row.RowId, new JournalEntry(true, default));
            double rate = row.JournalXpPerCatch * row.ActionsPerHour;
            var gained = new Flow(entry.Xp.Value + row.JournalXpPerCatch * actions, rate);
            journal = journal.SetItem(row.RowId, entry with { Xp = gained });
        }
        var techs = s.Techniques;
        foreach (var (tid, perHour) in row.Progress ?? new Dictionary<string, double>())
            if (perHour * hours is var q and > 0) techs = techs.SetItem(tid, new Flow(Value(techs, tid) + q, perHour));
        foreach (var (id, perHour) in row.Earns ?? new Dictionary<string, double>())
            if (perHour * lootHours is var q and > 0) currencies = currencies.SetItem(id, new Flow(Value(currencies, id) + q, perHour));
        // The last hit of an assignment still qualifies for Guild credit. Test the assignments
        // at the start of the stretch, before awarding progress can finish one or more of them.
        IReadOnlyDictionary<string, double>? combatAdvances = null;
        if (goal is PairedFights tasks && row.FightConfig is not null && row.Skill is null)
            (s, combatAdvances) = tasks.Advance(s, row, hours);
        SlayerGain? slayer = null;
        if (discreteSlayer)
        {
            (s, slayer) = WorldSlayer.Advance(s with { Xp = xpMap, Currencies = currencies }, row, actions,
                slayerSample, shared, completedKills);
            xpMap = s.Xp;
            xp1 = Value(xpMap, entity);
            currencies = s.Currencies;
        }
        double before = counter;
        if (goal is ProductGoal { Gain: true } p)
        {
            if (p.Work?.Accepts(row) != false) counter += gives!.GetValueOrDefault(p.Item);
        }
        else if (goal is WorldGoal.Made m && m.Item == rolled) counter += paid!.Quantity;
        else if (goal is WorldGoal.Actions or WorldGoal.Made or WorldGoal.Combat) counter += GoalRate(goal, row, entity, skillKey) * hours;
        var astrology = s.Astrology;
        if (row.KnowledgePerHour > 0)
        {
            var nodes = astrology.GetValueOrDefault(row.RowId) ?? new ConstellationNodes([], []);
            astrology = astrology.SetItem(row.RowId, nodes with { Knowledge = nodes.Knowledge + row.KnowledgePerHour * hours });
        }
        var end = s with { Time = time, Xp = xpMap, Bank = bank.ToImmutable(), Techniques = techs, Journal = journal, Currencies = currencies, Astrology = astrology };
        if (stretches is null) return (end, counter);

        string rowKey = row.Skill ?? skillKey;
        Dictionary<string, double>? fightXp = null;
        if (row.EnemyId is not null && (row.Training is not null || WorldCombat.DropOf(rowKey) is not null || row.FightProgressPerHour is not null))
        {
            fightXp = (row.XpTo ?? Empty).ToDictionary(kv => kv.Key, kv => Gain(kv.Key, kv.Value), StringComparer.Ordinal);
            if (row.XpPerHour > 0) fightXp[entity] = primary;
            if (discreteSlayer)
            {
                fightXp.Remove(CombatEngine.SlayerEntity);
                if (slayer is not null) fightXp[CombatEngine.SlayerEntity] = slayer.Xp;
            }
        }
        double? fightProgress = combatAdvances is null ? row.FightProgressPerHour * hours : null;
        // A whole clear can pass the requested confidence. There is still just one Guild goal to complete.
        if (goal is WorldGoal.Combat { Target.Dungeon.TimeMs: not null } timed && fightProgress is { } gain)
            fightProgress = Math.Min(gain, Math.Max(0, timed.Target.Need - before));
        if (goal is SlayerGoal g && rowKey == g.Key && row.EnemyId is not null)
            fightProgress = g.Measure switch
            {
                SlayerMeasure.Coins => slayer?.Coins ?? 0,
                SlayerMeasure.Level => slayer?.Xp ?? 0,
                _ => slayer?.Progress.GetValueOrDefault(g.Master) ?? 0,
            };
        // A manual goal shows all XP the course awards, including progress toward
        // later goals. A Guild task credits only its outstanding requirements.
        var techniqueCredit = goal is WorldGoal.Technique { Work: null } or GuildRankGoal
            ? row.Progress?.Where(p => p.Value > 0).ToDictionary(p => p.Key, p => p.Value * hours, StringComparer.Ordinal)
            : (goal as TechniqueSet)?.Credit(s, row, hours);
        Dictionary<string, double>? ingredients = null;
        if (row.RecipeInputs is { Count: > 0 } recipe && hours > 0)
            foreach (string id in recipe.Keys)
                if (!isFree(id)) (ingredients ??= new(StringComparer.Ordinal))[id] = row.InputBill(id, hours);
        double shownRate = hours > 0 && completedKills is not null && row.Training?.Run.XpOnKill?.ContainsKey(entity) == true
            ? primary / hours : row.XpPerHour;
        stretches.Add(new WorldStretch(rowKey, row.RowId, row.Name, row.Variant, from, at, Level(xp0), Level(xp1), shownRate,
            row.ActionsPerHour > 0 ? completedKills ?? actions : 0, gives!, costs!, online)
        {
            Ingredients = ingredients,
            EnemyId = row.EnemyId, FightXp = fightXp, GroupStartXp = groupStart, Slayer = slayer, StockTarget = stockTarget, Meal = row.Meal,
            FightGold = row.EnemyId is not null ? (row.Earns?.GetValueOrDefault(UnitCosts.Gold) ?? 0) * lootHours : 0,
            Dungeon = DungeonStep.For(row, goal, combatAdvances), HuntMethod = row.Hunt,
            HuntSupplies = row.Trapping is null ? null : HuntSupplies.Opening(s, row, actions, isFree),
            ForUpgrade = forUpgrade, SupplyItem = supplyItem,
            RolledItem = rowKey == WorldSims.Thieving ? rolled : null,
            DeathsPerHour = combatOdds?.DeathsPerHour ?? row.Chances?.DeathsPerHour ?? 0, CombatOdds = paid is null ? null : combatOdds,
            DeathPenalty = row.Chances?.Penalty, Replay = row.Replay, FightFood = row.FightFood,
            OpeningSupplies = row.Replay is { } replay ? CombatStock.Opening(s, replay, row.FightFood, isFree) : null,
            CountKills = row.EnemyId is not null && (paid?.Next.Drop is not null ||
                goal.TrainsCombat && row.Skill is not null || row.Skill is null &&
                (goal is WorldGoal.Combat { Target: { Measure: "kills", Dungeon: null } } ||
                goal is PairedFights pair && pair.Tasks.All(t => t.Target is { Measure: "kills", Dungeon: null }))),
            FightProgress = fightProgress, FightLoadout = row.FightLoadout, Training = row.Training,
            Prayer = row.Prayer,
            TechniqueCredit = techniqueCredit,
            TaskProgress = goal is TechniqueSet ? techniqueCredit!.Values.Sum() : goal.Work is null ? null : goal is WorldGoal.Technique or WorldGoal.Xp
                ? GoalRate(goal, row, entity, skillKey) * hours : counter - before,
            CombatAdvances = combatAdvances,
        });
        return (end, counter);
    }

    /// <summary>
    /// An event's handler (a rewrite rule): the new snapshot and session, the goal counter, the inputs it touched, and
    /// whether it completes the goal. Level and goal handlers land exactly on their threshold, so rounding never leaves
    /// a sliver (whole actions already land on or past it).
    /// </summary>
    private static (WorldSnapshot, Session, double, IReadOnlySet<WorldInput>, bool) Handle(WorldEvent e, WorldSnapshot s, Session session, double counter,
        WorldGoal goal, string entity, LoopOptions o, double t)
    {
        var none = ImmutableHashSet<WorldInput>.Empty;
        switch (e)
        {
            case LevelUp lu:
            {
                double edge = ExperienceTable.XpForLevel(lu.Level);
                var f = s.Xp.GetValueOrDefault(lu.Skill);
                var snapped = s with { Xp = s.Xp.SetItem(lu.Skill, f with { Value = Math.Max(f.Value, edge) }) };
                return (snapped, session, counter, ImmutableHashSet.Create(WorldInput.Levels), false);
            }
            case TrainingTargetReached up when goal is CombatLevelSet group:
            {
                var xp = s.Xp.GetValueOrDefault(up.Skill);
                var actual = xp with { Value = Math.Max(xp.Value, group.Total) };
                return (s with { Xp = s.Xp.SetItem(up.Skill, actual) }, session, counter, ImmutableHashSet.Create(WorldInput.Xp), false);
            }
            case JournalLevelUp ju:
            {
                double edge = MoreProgressReader.JournalXpFor(ju.Level);
                var entry = s.Journal.GetValueOrDefault(ju.Animal, new JournalEntry(true, default));
                if (entry.Xp.Value < edge)
                    s = s with { Journal = s.Journal.SetItem(ju.Animal, entry with { Xp = entry.Xp with { Value = edge } }) };
                return (s, session, counter, ImmutableHashSet.Create(WorldInput.JournalLevels), false);
            }
            case TechniqueLevelUp tu:
            {
                double edge = MoreProgressReader.TechniqueXpFor(tu.Level);
                var f = s.Techniques.GetValueOrDefault(tu.Technique);
                var snapped = s with { Techniques = s.Techniques.SetItem(tu.Technique, f with { Value = Math.Max(f.Value, edge) }) };
                return (snapped, session, counter, ImmutableHashSet.Create(WorldInput.TechniqueLevels), false);
            }
            case InputRunsOut { Item: PrayerRules.Points } or StockReached { Item: PrayerRules.Points }:
                return (s, session, counter, ImmutableHashSet.Create(WorldInput.Currencies), false);
            case InputRunsOut:
                return (s, session, counter, ImmutableHashSet.Create(WorldInput.Bank), false);
            case RecipeThreshold:
                return (s, session, counter, ImmutableHashSet.Create(WorldInput.Statistics), false);
            case TargetComplete completed when goal is PairedFights pair && pair.Tasks.Any(g => g.Target.GoalId == completed.GoalId && g.GuildTask is null):
                return (s, session, counter, ImmutableHashSet.Create(WorldInput.CombatProgress), false);
            case TargetComplete:
                return (s, session, counter, ImmutableHashSet.Create(WorldInput.GuildTasks), false);
            case GoalReached:
                switch (goal)
                {
                    case WorldGoal.Xp x:
                    {
                        var f = s.Xp.GetValueOrDefault(x.Skill);
                        s = s with { Xp = s.Xp.SetItem(x.Skill, f with { Value = Math.Max(f.Value, x.Total) }) };
                        break;
                    }
                    case WorldGoal.Technique tg:
                    {
                        var f = s.Techniques.GetValueOrDefault(tg.Id);
                        s = s with { Techniques = s.Techniques.SetItem(tg.Id, f with { Value = Math.Max(f.Value, tg.Total) }) };
                        break;
                    }
                    case WorldGoal.Actions a: counter = Math.Max(counter, a.Count); break;
                    case WorldGoal.Combat c: counter = Math.Max(counter, c.Target.Need); break;
                    case WorldGoal.Made m: counter = Math.Max(counter, m.Quantity); break;
                }
                return (s, session, counter, none, true);
            case OfflineCapReached:
                return (s, session with { Capped = true }, counter, none, false);
            case AwayStarts away:
                return (s, session with { Online = false, Capped = false, GapStart = t, GapEnd = t + away.Hours, NextAway = session.NextAway + 1 },
                    counter, none, false);
            case SessionStarts:
                return (s, session with { Online = true, Capped = false }, counter, none, false);
            default:
                return (s, session, counter, none, false);
        }
    }

    private static readonly IReadOnlyDictionary<string, double> Empty = new Dictionary<string, double>();

    // XP goals have their own end event. Virtual levels grant no new
    // activity, equipment, combat stats or rate change along the way.
    private static int Level(double xp) => ExperienceTable.SkillLevel(xp);

    private static double Value(ImmutableSortedDictionary<string, Flow> map, string key) => map.TryGetValue(key, out var f) ? f.Value : 0;
}
