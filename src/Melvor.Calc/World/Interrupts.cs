// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>What a new save means for the plan (EVENT_WORLD_MODEL §4.9).</summary>
public enum InterruptKind
{
    /// <summary>Within tolerance of the prediction: the plan re-syncs silently.</summary>
    Resync,
    /// <summary>The save came after a silence (the game was closed or paused): the gap was played forward.</summary>
    Gap,
    /// <summary>A stochastic event happened (a rare drop, a pet): the tree re-roots there, no re-plan.</summary>
    Resolution,
    /// <summary>A decision event really fired (a level, an input ran out, the goal): the next step is shown.</summary>
    Milestone,
    /// <summary>The player went off-plan (another activity, bought, sold, equipped): rebase and re-plan.</summary>
    Deviation,
    /// <summary>Progress differs from the prediction over the same time beyond tolerance: logged, a formula bug or a gap in the model.</summary>
    Drift,
}

/// <summary>
/// One finding of a save, at run hour <see cref="Hours"/> after the previous save. For flows: the change since the previous
/// save the prediction gave, the change observed, and the tolerance between them.
/// </summary>
public sealed record Interrupt(InterruptKind Kind, double Hours, string What)
{
    public string? Key { get; init; }
    public double? Predicted { get; init; }
    public double? Observed { get; init; }
    public double? Tolerance { get; init; }

    public override string ToString() => $"{Kind} at {Hours:0.###} h: {What}" +
        (Predicted is { } p && Observed is { } o ? $" (predicted {p:0.##}, observed {o:0.##}, ±{Tolerance:0.##})" : "");
}

/// <summary>Hours an entity (a skill, or combat) was trained online and offline.</summary>
public readonly record struct TimeSpent(double Online, double Offline)
{
    public double Total => Online + Offline;
}

/// <summary>
/// The game's own clock between two saves: per entity, the online and offline training time its statistics
/// (<c>{entity}OnlineTimeSpent</c>, <c>{entity}OfflineTimeSpent</c>, in ms) gained. What was trained, for how long and
/// whether offline, without guessing from the wall clock.
/// </summary>
public static class SaveClock
{
    private const string Online = "OnlineTimeSpent", Offline = "OfflineTimeSpent";

    public static bool Has(WorldSnapshot w, string entity) => w.Statistics.ContainsKey(entity + Online);

    public static TimeSpent Spent(WorldSnapshot from, WorldSnapshot to, string entity)
    {
        double D(string suffix) => Math.Max(0, (to.Statistics.GetValueOrDefault(entity + suffix) - from.Statistics.GetValueOrDefault(entity + suffix)) / 3.6e6);
        return new TimeSpent(D(Online), D(Offline));
    }

    /// <summary>Every entity that was trained between the saves.</summary>
    public static IReadOnlyDictionary<string, TimeSpent> Spent(WorldSnapshot from, WorldSnapshot to)
    {
        var map = new Dictionary<string, TimeSpent>(StringComparer.Ordinal);
        foreach (var key in to.Statistics.Keys)
        {
            if (key.Contains(WorldSnapshot.StatisticKeySeparator) || !key.EndsWith(Online, StringComparison.Ordinal)) continue;
            string entity = key[..^Online.Length];
            var t = Spent(from, to, entity);
            if (t.Total > 0) map[entity] = t;
        }
        return map;
    }
}

/// <summary>What the player was doing at a save: the entity and the calculator row (null: none, or not a known row).</summary>
public sealed record Observation(WorldSnapshot World, string? Entity, string? RowId, string? Variant = null)
{
    public CombatActivity? Combat { get; init; }
    public HuntingActivity? Hunt { get; init; }

    /// <summary>
    /// The save's active action as a row: the entity by the header's skill name, the row by name (Agility: the course and
    /// path the save reads).
    /// </summary>
    public static Observation Of(SaveFile save, WorldSnapshot world, IWorldRates rates, IEnumerable<string> skillKeys)
    {
        if (save.ReadCombatActivity() is { } fight)
            return new Observation(world, CombatFight.Entity, fight.Enemy is { } id ? WorldCombat.EnemyPrefix + id : null)
                { Combat = fight };
        string name = save.Header.ActiveEntityName?.Trim() ?? "";
        string action = save.Header.ActiveActionName?.Trim() ?? "";
        foreach (var key in skillKeys)
        {
            if (rates.SkillEntity(key) is not { } e || !string.Equals(e[(e.IndexOf(':') + 1)..], name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                continue;
            if (key == "hunting" && save.ReadHuntingActivity() is { } hunt)
                return new Observation(world, e, hunt.Animal) { Hunt = hunt };
            var rows = rates.SavedRates.Rows(world.WithAllStock(), key);
            PlanRow? row;
            if (key == "agility" && save.ReadAgilityCurrentPath() is ({ } course, var path))
                row = rows.FirstOrDefault(r => r.RowId == $"{course}/{path}") ?? rows.FirstOrDefault(r => r.RowId.StartsWith(course + "/", StringComparison.Ordinal));
            else
                row = rows.FirstOrDefault(r => r.Variant is null && (string.Equals(r.Name.Trim(), action, StringComparison.OrdinalIgnoreCase)
                    || r.RowId.EndsWith(":" + action.Replace(" ", ""), StringComparison.Ordinal)));
            return new Observation(world, e, row?.RowId, row?.Variant);
        }
        return new Observation(world, name.Length == 0 ? null : "MelvorBase:" + name.Replace(" ", ""), null);
    }
}

/// <summary>One flow compared: its value at the previous save, the change predicted and observed since, and the tolerance.</summary>
public sealed record FlowCheck(string Section, string Key, double Base, double Predicted, double Observed, double Tolerance)
{
    public bool Within => Math.Abs(Observed - Predicted) <= Tolerance;
}

/// <summary>
/// An activity played forward over the time the game says it ran (offline first: the gap since the save, then online),
/// and its flows compared with the next save.
/// </summary>
public sealed record ProgressCheck(string Entity, string RowId, TimeSpent Spent, WorldRun Run, IReadOnlyList<FlowCheck> Flows)
{
    public LaneCheck? Passive { get; init; }

    /// <summary>The gap ended with the activity stalled or the offline cap reached.</summary>
    public IEnumerable<TimedEvent> Stops => Run.Events.Where(e => e.Event is OfflineCapReached or Stuck
        // The last bait, food or trap can change rates without stopping the activity.
        || e.Event is InputRunsOut && !Run.Stretches.Any(s => s.Running && s.From == e.Hours && s.RowId == RowId));

    /// <summary>
    /// Plays <paramref name="rowId"/> (held, as the game does) from <paramref name="from"/> over the skill's time spent until
    /// <paramref name="to"/> (the wall clock, online, when the save has no statistics), and compares XP, the items the
    /// activity moved and the currencies it earned. Tolerance: max(<paramref name="share"/> of the predicted change, one
    /// action's worth, one item).
    /// </summary>
    public static ProgressCheck? Of(WorldSnapshot from, WorldSnapshot to, IWorldRates rates, string skillKey, string rowId, string? variant,
        double share = 0.02, LoopOptions? loop = null, SaveLanes? lanes = null, bool stocked = false, HuntingActivity? hunt = null)
    {
        if (rates.SkillEntity(skillKey) is not { } entity) return null;
        var spent = SaveClock.Has(to, entity) ? SaveClock.Spent(from, to, entity) : new TimeSpent(Math.Max(0, (to.Time - from.Time).TotalHours), 0);
        from = from.WithAllStock();
        to = to.WithAllStock();
        rates = rates.SavedRates;
        var aurora = ObservedAurora.From(from, entity);
        // Food and bait depend on stock even without an Aurora. Never replay a planned restock.
        if (aurora is not null || skillKey is "agility" or "thieving" or "hunting") rates = rates.ForObservation(entity, hunt);
        var row = rates.Rows(from, skillKey).FirstOrDefault(r => r.RowId == rowId && r.Variant == variant)
            ?? rates.Rows(from, skillKey).FirstOrDefault(r => r.RowId == rowId);
        if (row is null) return null;
        var o = (loop ?? new LoopOptions()) with
        {
            HorizonHours = spent.Total,
            Passive = null, // Replay actual harvests, never the plan's manual instructions.
            Away = spent.Offline > 0 ? [new AwayPeriod(0, spent.Offline)] : [],
        };
        // Consumables on the skill's toolbelt (potions, Blackstone) are spent before the bank's: stock is both.
        var used = rates.Rows(from, skillKey).Where(r => r.RowId == rowId).SelectMany(r => r.Costs.Keys).ToHashSet(StringComparer.Ordinal);
        if (!stocked)
        {
            from = Stocked(from, entity, used);
            to = Stocked(to, entity, used);
        }
        var passive = lanes?.Begin(from, to);
        if (passive is not null) o = o with { Lanes = passive.Lanes };
        if (aurora is not null) o = o with { Lanes = [.. o.Lanes, aurora] };
        var run = EventLoop.Run(from, rates, skillKey, new WorldGoal.Xp(entity, 1e18), new HoldPolicy(rowId, variant), o);
        passive?.Finish(run, share, o.OfflineCapHours);

        double perAction(double perHour) => row.ActionsPerHour > 0 ? Math.Abs(perHour) / row.ActionsPerHour : 0;
        var flows = new List<FlowCheck>();
        // Items and currencies are counts of chance events too: 3σ of a Poisson count (a known-unknown, §4.9) is also allowed.
        void Add(string section, string key, IReadOnlyDictionary<string, Flow> a, IReadOnlyDictionary<string, Flow> p, IReadOnlyDictionary<string, Flow> x, double unit)
        {
            double b = a.TryGetValue(key, out var fa) ? fa.Value : 0;
            double dp = (p.TryGetValue(key, out var fp) ? fp.Value : 0) - b;
            double dx = (x.TryGetValue(key, out var fx) ? fx.Value : 0) - b;
            if (section == "bank" && passive is not null)
            {
                dp += passive.Correction(key);
                unit = Math.Max(unit, passive.Tolerance(key));
            }
            if (section == "currency" && passive is not null) dp += passive.CurrencyCorrection(key);
            double noise = section == "xp" ? 0 : 3 * Math.Sqrt(Math.Abs(dp));
            flows.Add(new FlowCheck(section, key, b, dp, dx, Math.Max(Math.Max(share * Math.Abs(dp), unit), noise)));
        }
        Add("xp", entity, from.Xp, run.End.Xp, to.Xp, Math.Max(perAction(row.XpPerHour), 1e-9));
        var items = run.Stretches.SelectMany(s => s.Gives.Keys.Concat(s.Costs.Keys)).Concat(row.Gives.Keys).Concat(row.Costs.Keys)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (var item in items)
            Add("bank", item, from.Bank, run.End.Bank, to.Bank,
                Math.Max(1, perAction(Math.Max(row.Gives.GetValueOrDefault(item), row.Costs.GetValueOrDefault(item)))));
        foreach (var (cur, perHour) in row.Earns ?? new Dictionary<string, double>())
            Add("currency", cur, from.Currencies, run.End.Currencies, to.Currencies, Math.Max(1, perAction(perHour)));
        return new ProgressCheck(entity, rowId, spent, run, flows) { Passive = passive };
    }

    /// <summary>The snapshot with the skill's toolbelt quantities of <paramref name="items"/> joined to the bank.</summary>
    public static WorldSnapshot Stocked(WorldSnapshot w, string entity, IReadOnlySet<string> items)
    {
        if (!w.Toolbelts.TryGetValue(entity, out var belt)) return w;
        var bank = w.Bank;
        foreach (var (_, slot) in belt)
            if (slot.Quantity > 0 && items.Contains(slot.Item))
                bank = bank.SetItem(slot.Item, new Flow((bank.TryGetValue(slot.Item, out var f) ? f.Value : 0) + slot.Quantity));
        return ReferenceEquals(bank, w.Bank) ? w : w with { Bank = bank };
    }
}

/// <summary>A drift log line: an activity's flow predicted and observed over the same time (EVENT_WORLD_MODEL §4.9).</summary>
public sealed record DriftEntry(DateTime From, DateTime To, string Skill, string RowId, string Section, string Key, double OnlineHours,
    double OfflineHours, double Predicted, double Observed, double Tolerance)
{
    public double Error => Observed - Predicted;
    public double Relative => Predicted == 0 ? double.NaN : Error / Predicted;
}

/// <summary>
/// Settings of a tracked plan: the search; the switch rule's trust time <see cref="TauHours"/> and threshold
/// <see cref="Delta"/>; the tolerance share; the silence that makes a gap (saves come every ≤ 10 s while the game runs);
/// an optional drift log file (JSON lines, appended).
/// </summary>
public sealed record TrackerOptions
{
    public SearchOptions Search { get; init; } = new();
    /// <summary>Advance mode's review interval. The chosen reference goal can take longer than this.</summary>
    public double ReviewHours { get; init; } = double.PositiveInfinity;
    public double TauHours { get; init; } = 2;
    internal const double DefaultDelta = 0.05;
    public double Delta { get; init; } = DefaultDelta;
    public double Tolerance { get; init; } = 0.02;
    public double GapSeconds { get; init; } = 60;
    public string? DriftLogPath { get; init; }
    /// <summary>Passive lanes run while checking the observed activity, independently of planning assumptions.</summary>
    public Func<SaveLanes>? Lanes { get; init; }
    /// <summary>A fight with the observed loadout. Never runs a training spot or equipment search.</summary>
    public Func<WorldSnapshot, CombatActivity, ObservedFight?>? Fight { get; init; }
    /// <summary>Check a dungeon's current style without treating an entire run as one observed enemy.</summary>
    public Func<WorldSnapshot, string?>? DungeonStyle { get; init; }
    /// <summary>Re-read blocks, access and the available masters when a new save arrives.</summary>
    public Func<WorldSnapshot, IReadOnlyDictionary<string, SlayerPool>>? SlayerPools { get; init; }
    /// <summary>True when the host already counted equipped consumables in observed bank quantities.</summary>
    public bool Stocked { get; init; }

    /// <summary>
    /// The hours a challenger must save to replace the incumbent: δ·T/(1 − e^(−T/τ)) for horizon T (about δ·τ for short
    /// horizons, δ·T for long ones).
    /// </summary>
    public double SwitchHours(double horizon) =>
        horizon > 0 && double.IsFinite(horizon) ? Delta * horizon / -double.ExpM1(-horizon / TauHours) : Delta * TauHours;
}

/// <summary>
/// The answer to one save: its findings in time order, the next step, whether a re-plan ran and replaced the plan (and
/// why or why not, in hours), and the plan's hours to the goal from this save.
/// </summary>
public sealed record SyncReport(DateTime At, double Hours, IReadOnlyList<Interrupt> Interrupts, string? Next, bool Replanned, bool Switched,
    string? Why, double PlanHours)
{
    /// <summary>Nothing to show beyond a gap played forward: every flow within tolerance.</summary>
    public bool Silent => Interrupts.All(i => i.Kind is InterruptKind.Resync or InterruptKind.Gap);
    public bool Has(InterruptKind k) => Interrupts.Any(i => i.Kind == k);
}

/// <summary>
/// A plan kept in step with the saves (EVENT_WORLD_MODEL §4.9, Phase 7). Each save is checked against what the game
/// would have done since the previous one (the activity held over the time the save's statistics say it ran), and against
/// the plan: flows within tolerance re-sync, beyond it drift (logged); the plan's decision events that really fired are
/// milestones; rare drops and pets are resolutions (re-root, no re-plan); another activity or a change the plan did not
/// make is a deviation (rebase and re-plan, the challenger replacing the plan only by the switch margin). Every save
/// rebases the plan on the observed state: the steps still ahead are replayed from it.
/// </summary>
public sealed class PlanTracker(IWorldRates rates, IUpgradeSource upgrades, string skillKey, WorldGoal goal, IActivityPolicy policy,
    TrackerOptions? options = null)
{
    private readonly TrackerOptions _o = options ?? new TrackerOptions();
    private readonly string _entity = rates.SkillEntity(skillKey) ?? throw new ArgumentException($"unknown skill {skillKey}", nameof(skillKey));
    private readonly string? _enemy = WorldCombat.EnemyOf(skillKey);
    private readonly string? _drop = WorldCombat.DropOf(skillKey);
    private double _initialCount;
    private IReadOnlyDictionary<string, double>? _pairStart;
    private DateTime _reviewedAt;
    private readonly List<DriftEntry> _drift = [];
    private Observation? _base;
    private IReadOnlyList<SearchStep> _steps = [];
    private IReadOnlyList<double> _points = [];
    private WorldRun? _run;
    private string? _deviation;
    private SearchOptions _search = options?.Search ?? new SearchOptions();
    private BranchTree? _tree;

    /// <summary>The plan's steps from the last save, its run from there, and every drift logged.</summary>
    public IReadOnlyList<SearchStep> Steps => _steps;
    public WorldRun? Run => _run;
    public WorldGoal Goal => goal;
    public LuckLevel SelectedLuck => _search.Luck;
    public BranchTree? Tree => _tree;
    public IReadOnlyList<DriftEntry> Drift => _drift;
    public int Searches { get; private set; }
    public bool Complete => _base is { } current && Met(current.World);
    public ActionProgress? Actions { get; private set; }
    private GuildEquipment? Equip => (goal as ProductGoal)?.Equip;
    public bool ReadyToEquip => _base is { } current && Equip is { } task && !task.Complete(current.World) && task.Ready(current.World);
    public bool ReadyToUnlock => goal is NodeGoal && !Complete && _run?.InitialAction() is ActionTaken;
    public double? GuildDone => _base is not { } current ? null : Equip is { } task
        ? task.Complete(current.World) ? 1 : 0 : goal.Work?.Read(current.World);
    public double? ProductDone => goal is ProductGoal p && _base is { } current
        ? Math.Min(p.Quantity, p.Current(current.World, Count(current.World))) : null;
    public WorldGoal.Combat? CombatGoal => goal as WorldGoal.Combat;
    public SlayerGoal? AssignmentGoal => goal is SlayerGoal && _base is { } current
        ? (SlayerGoal)Remaining(current.World) : goal as SlayerGoal;
    public RouteForecast? Forecast { get; private set; }
    public IReadOnlyDictionary<string, double>? PairDone => goal is PairedFights tasks && _base is { } current
        ? tasks.Tasks.ToDictionary(t => t.Target.GoalId, t => PairCount(t, current.World), StringComparer.Ordinal) : null;
    public CombatTarget? CombatTarget => CombatGoal?.Target;
    public double? CombatDone => CombatGoal is { } c && _base is { } current ? Math.Min(c.Total, Count(current.World)) : null;
    public double? TargetKills => CombatGoal is { GuildTask: null, Target.Measure: "kills" } fight ? fight.Total
        : _enemy is not null && goal is WorldGoal.Actions a ? a.Count : null;
    public double? KillsDone => TargetKills is { } target && _base is { } current ? Math.Min(target, Count(current.World)) : null;
    public double? TargetDrops => goal is WorldGoal.Made m && m.Item == _drop ? m.Quantity : null;
    public double? DropsDone => TargetDrops is { } target && _base is { } current ? Math.Min(target, Count(current.World)) : null;

    private static double Lifetime(CombatTarget target, WorldSnapshot w)
    {
        if (WorldCombat.Counter(target) is not { } stat)
            throw new InvalidOperationException("This combat goal has no matching save counter.");
        return target.Enemies.Sum(id => w.Statistics.GetValueOrDefault(stat + WorldSnapshot.StatisticKeySeparator + id));
    }
    private double Lifetime(WorldSnapshot w) => goal is ProductGoal p ? p.Found(w)
        : CombatTarget is { } t ? Lifetime(t, w)
        : _enemy is not null ? WorldCombat.Kills(w, _enemy) : _drop is not null ? WorldCombat.Gained(w, _drop) : 0;
    private double Count(WorldSnapshot w) => CombatGoal?.GuildTask?.Read(w.GuildTasks) ?? Math.Max(0, Lifetime(w) - _initialCount);
    private double PairCount(WorldGoal.Combat t, WorldSnapshot w) => t.GuildTask?.Read(w.GuildTasks)
        ?? Math.Clamp(Lifetime(t.Target, w) - _pairStart![t.Target.GoalId], 0, t.Total);

    // Counters are relative to the beginning of each simulated run. The user's target is relative
    // to the very first observed save, even across a deviation or a long offline interval.
    private WorldGoal Remaining(WorldSnapshot w) => goal switch
    {
        // Each miss leaves the same odds. A forecast never grants the pet.
        WorldGoal.Xp { Work: { Pet: not null } task } x => x with { Total = task.PetTarget(w, _search.Luck) },
        SlayerGoal { Work: { Pet: not null } task } s => s with { Target = task.PetTarget(w, _search.Luck) },
        WorldGoal.Actions { Work: { } task } a => a with { Count = task.Left(w) },
        ProductGoal { Work: { } task } p => p with { Quantity = task.Left(w) },
        WorldGoal.Made { Work: { } task } m => m with { Quantity = task.Left(w) },
        WorldGoal.Actions a when TargetKills is { } n => a with { Count = Math.Max(0, n - Count(w)) },
        WorldGoal.Actions a when Actions is { } progress => a with { Count = Math.Max(0, a.Count - progress.Done) },
        WorldGoal.Combat c => c.Remaining(Count(w)),
        PairedFights tasks => tasks.Remaining(t => PairCount(t, w)),
        ProductGoal { Gain: true } p => p with { Quantity = Math.Max(0, p.Quantity - Count(w)) },
        WorldGoal.Made m when TargetDrops is { } n => m with { Quantity = Math.Max(0, n - Count(w)) },
        _ => goal,
    };

    private void Begin(Observation first)
    {
        if (goal is PairedFights pair)
            _pairStart = pair.Tasks.Where(t => t.GuildTask is null).ToDictionary(t => t.Target.GoalId,
                t => Lifetime(t.Target, first.World), StringComparer.Ordinal);
        _base = first;
        _reviewedAt = first.World.Time;
        _search = _o.Search;
        if (WorldCombat.IsTraining(skillKey) && double.IsFinite(_o.ReviewHours))
            _search = _search with { Loop = _search.Loop with { TrainingWindowHours = _o.ReviewHours } };
        _initialCount = CombatGoal?.GuildTask is null ? Lifetime(first.World) : 0;
        Actions = goal is WorldGoal.Actions { RowIds: not null, Work: null } ? new ActionProgress() : null;
    }

    private void Keep(IReadOnlyList<SearchStep> steps, BranchTree? tree)
    {
        _steps = steps;
        _tree = tree;
        Replay();
        if (tree is { LootSamples: > 0 }) _run = tree.ExampleAt(_search.Luck) ?? _run;
        // A fixed-window choice is followed to its reference goal. Its sampled progress
        // in that window cannot be reused as a time-to-goal distribution.
        else if (tree is null && _search.Odds is not null &&
            (_run!.Stretches.Any(s => WorldCombat.DropOf(s.Skill) is not null) || HasUpgradeRolls))
            Reforecast(null, 0);
    }

    private double PlanHours => Complete ? 0 : Forecast?.Hours ?? _tree?.HoursAt(_search.Luck) ?? Hours(_run!);

    /// <summary>The first plan, searched from the first save.</summary>
    public SyncReport Start(Observation first)
    {
        Begin(first);
        if (goal is SlayerGoal or StudyGoal or HuntingGoal or RanchGoal or PassiveTraining) Replay();
        else
        {
            var (s, selected) = Solve(first.World);
            _search = selected;
            Keep(s.Steps, s.Tree);
        }
        return new SyncReport(first.World.Time, 0, [], Next(), true, true, null, PlanHours);
    }

    /// <summary>Starts from a plan already searched from <paramref name="first"/> (no second search).</summary>
    public SyncReport Adopt(Observation first, IReadOnlyList<SearchStep> steps, BranchTree? tree = null, RouteForecast? forecast = null,
        WorldRun? initialRun = null)
    {
        Begin(first);
        if (goal is StudyGoal or RanchGoal or PassiveTraining && initialRun is not null) _run = initialRun;
        else if (goal is SlayerGoal or HuntingGoal && forecast is not null)
        {
            Forecast = forecast;
            _run = forecast.Example;
        }
        else Keep(steps, tree);
        return new SyncReport(first.World.Time, 0, [], Next(), false, false, null, PlanHours);
    }

    public SyncReport Observe(Observation obs)
    {
        if (_base is null) return Start(obs);
        var b = _base.World;
        var w = obs.World;
        double dt = (w.Time - b.Time).TotalHours;
        if (dt <= 0) return new SyncReport(w.Time, 0, [], Next(), false, false, "not newer than the last save", PlanHours);
        var list = new List<Interrupt>();
        var planned = _run!;
        var observed = _tree is not null && _tree.Leaves.Any(l => l.Decisions.Count > 0)
            ? ForkObservation.Read(_tree, _base, obs, _entity, dt, _search.Loop) : null;
        var responses = observed?.Taken ?? [];
        var response = responses.LastOrDefault();
        var drops = responses.SelectMany(d => d.Windows).Concat(observed?.Pending ?? [])
            .Select(v => v.Dropped).OfType<string>().ToHashSet(StringComparer.Ordinal);

        var checkedKeys = new HashSet<string>(StringComparer.Ordinal);
        void Compare(FlowCheck f, string key, string rowId, TimeSpent spent, bool clean)
        {
            if (f.Section == "bank")
            {
                checkedKeys.Add(f.Key);
                if (key == skillKey && drops.Contains(f.Key)) return;
            }
            var kind = InterruptKind.Resync;
            string what = $"{f.Section} {f.Key}";
            if (!f.Within)
            {
                if (f.Section == "xp" || clean)
                {
                    var e = new DriftEntry(b.Time, w.Time, key, rowId, f.Section, f.Key, spent.Online, spent.Offline, f.Predicted, f.Observed, f.Tolerance);
                    _drift.Add(e);
                    WriteDrift(e);
                    kind = InterruptKind.Drift;
                    what += double.IsFinite(e.Relative) ? $" off the prediction by {e.Relative:+0.#%;-0.#%}" : $" changed by {e.Error:+0.##;-0.##}";
                }
                else
                {
                    kind = InterruptKind.Deviation;
                    what = $"{f.Key} changed outside the activity";
                }
            }
            list.Add(new Interrupt(kind, spent.Total, what)
                { Key = f.Key, Predicted = f.Predicted, Observed = f.Observed, Tolerance = f.Tolerance });
        }

        // The silence before the save: the game was closed or paused, and played the activity forward on load.
        if (dt * 3600 > _o.GapSeconds)
        {
            double offline = SaveClock.Spent(b, w).Values.Sum(t => t.Offline);
            list.Add(new Interrupt(InterruptKind.Gap, 0, $"{dt:0.##} h since the last save" + (offline > 0 ? $", {offline:0.##} h of it offline" : "")));
        }

        bool same = obs.Entity == _base.Entity && obs.RowId == _base.RowId && obs.Variant == _base.Variant && obs.Combat == _base.Combat;
        bool stalled = false;
        var lanes = _o.Lanes?.Invoke();
        LaneCheck? passive = null;
        // What the game did: the activity of the last save, held over the time it ran.
        // The last save's activity, of the plan's skill or of a skill the plan gathers with.
        string? baseKey = _base.Entity == _entity ? skillKey : _base.Entity is { } be ? rates.SkillKey(be) : null;
        ObservedFight? actual = null;
        CombatCheck? combat = null;
        if (_base.Combat is { Enemy: not null, Paused: false } activity && same)
        {
            var observedStock = b.WithAllStock();
            actual = _o.Fight?.Invoke(observedStock, activity);
            if (actual is not null && ObservedAurora.From(b, CombatFight.Entity) is { } bonus
                && SaveClock.Spent(b, w, CombatFight.Entity).Total is var duration && duration > bonus.Hours
                && _o.Fight?.Invoke(observedStock with { Auroras = b.Auroras.Remove(CombatFight.Entity) }, activity) is { } after)
                actual = actual.UntilExpiry(bonus.Hours / duration, after);
            if (actual is not null && CombatCheck.Of(_base, obs, actual, _o.Tolerance) is { } check)
            {
                combat = check;
                foreach (var f in check.Flows) Compare(f, "combat", actual.Row.RowId, check.Spent, true);
            }
        }
        else if (baseKey is not null && _base.Entity is { } baseEntity && _base.RowId is { } row)
        {
            var spent = SaveClock.Has(w, baseEntity) ? SaveClock.Spent(b, w, baseEntity) : new TimeSpent(dt, 0);
            // With another activity now, the time after the gap may have gone to it: only a short online stretch is still the old one's.
            bool attributable = same || spent.Online <= 0.05 * Math.Max(spent.Total, 1e-9);
            if (attributable && ProgressCheck.Of(b, w, rates, baseKey, row, _base.Variant, _o.Tolerance,
                _search.Loop with { Away = [], IsFree = null, HorizonHours = double.PositiveInfinity, Suppliers = [], CombatSuppliers = false, FightShopping = null }, lanes, _o.Stocked, _base.Hunt) is { } check)
            {
                passive = check.Passive;
                bool clean = SaveClock.Spent(b, w).Where(kv => kv.Key != baseEntity).Sum(kv => kv.Value.Total) <= 0.01 * Math.Max(spent.Total, 1e-9);
                foreach (var f in check.Flows) Compare(f, baseKey, row, spent, clean);
                stalled = check.Stops.Any();
                foreach (var stop in check.Stops)
                    list.Add(new Interrupt(InterruptKind.Milestone, stop.Hours, stop.Event switch
                    {
                        InputRunsOut r => $"{r.Item} ran out: the activity stopped",
                        OfflineCapReached => "the offline cap was reached",
                        Stuck s => s.Why,
                        _ => stop.Event.ToString(),
                    }));
            }
        }

        // Even when the foreground activity is unknown, the passive clocks kept running.
        passive ??= lanes?.Check(b.WithAllStock(), w.WithAllStock(), _o.Tolerance, _search.Loop.OfflineCapHours);
        double passiveOffline = Math.Min(dt, SaveClock.Spent(b, w).Values.Sum(t => t.Offline));
        if (passive is not null)
            foreach (var f in passive.Flows)
            {
                bool ranch = f.Section is "ranch" or "xp";
                Compare(f, ranch ? "ranching" : "farming", ranch ? RanchLane.LaneId : "plots", new TimeSpent(dt - passiveOffline, passiveOffline), true);
            }

        bool assignmentChanged = false;
        bool walletSpent = false;
        if (goal is SlayerGoal slayer)
        {
            var old = b.SlayerTasks.GetValueOrDefault(slayer.Master);
            var current = w.SlayerTasks.GetValueOrDefault(slayer.Master);
            double finished = slayer.Completed(w) - slayer.Completed(b);
            string rerolled = "MelvorBase:SlayerMasterTasksRerolled|" + slayer.Master;
            bool reroll = w.Statistics.GetValueOrDefault(rerolled) > b.Statistics.GetValueOrDefault(rerolled);
            assignmentChanged = finished > 0 || reroll || old?.EnemyId != current?.EnemyId || old?.Length != current?.Length
                || old?.Progress > current?.Progress || old?.AutoSlayer != current?.AutoSlayer || old?.Extended != current?.Extended
                || !(old?.BlockedEnemies ?? []).SequenceEqual(current?.BlockedEnemies ?? []);
            if (finished > 0)
                list.Add(new Interrupt(InterruptKind.Milestone, dt, $"completed {finished:N0} assignment{(finished == 1 ? "" : "s")} for {Local(slayer.Master)}"));
            if (assignmentChanged)
            {
                string assignment = current?.EnemyId is { } id ? $"{Local(id)} ({current.Progress}/{current.Length})" : "no active task";
                list.Add(new Interrupt(InterruptKind.Resolution, dt, $"{Local(slayer.Master)}{(reroll ? " rerolled" : "")} · {assignment}"));
            }
            walletSpent = SlayerGoal.Balance(w) < SlayerGoal.Balance(b);
            if (walletSpent)
                list.Add(new Interrupt(InterruptKind.Resolution, dt, $"Slayer coin balance is now {SlayerGoal.Balance(w):N0}"));
        }
        bool pairDecision = false;
        // Check the known fights and supply steps. Never diagnose a deviation by comparing the live
        // enemy with a sampled future draw, even if a save spans multiple expected completions.
        double planTime = dt;
        // A projected level is a switch point only once the player actually
        // reaches it. The save can fall on either side of the forecast time.
        if (WorldCombat.IsTraining(skillKey))
            foreach (var e in planned.Events)
            {
                if (e.Event is not (LevelUp { ReviewTraining: true } or TrainingTargetReached)) continue;
                if (e.Event is LevelUp up && ExperienceTable.SkillLevel(Value(w.Xp, up.Skill)) < up.Level ||
                    e.Event is TrainingTargetReached target && goal is CombatLevelSet group && group.Left(w, target.Skill) > 0)
                {
                    planTime = Math.Min(planTime, Math.Max(0, e.Hours - 1e-8));
                    break;
                }
                planTime = Math.Max(planTime, e.Hours);
            }
        // Use the lifetime count even if the player already spent the
        // products. A doubled batch can open a recipe before the estimate.
        // On the save that earns it, the previous activity is still correct.
        WorldStretch? completedBatch = null;
        if (goal is WorldGoal.Xp && _search.Loop.GuildProgress is not null)
            foreach (var e in planned.Events)
            {
                if (e.Event is not RecipeThreshold recipe) continue;
                if (!recipe.Met(w))
                {
                    planTime = Math.Min(planTime, Math.Max(0, e.Hours - 1e-8));
                    break;
                }
                planTime = Math.Max(planTime, e.Hours);
                completedBatch = planned.Stretches.LastOrDefault(s => s.Running && Math.Abs(s.To - e.Hours) <= 1e-9);
                list.Add(new Interrupt(InterruptKind.Milestone, Math.Min(dt, e.Hours),
                    $"{completedBatch?.Name ?? Local(recipe.Item)} reached {recipe.Target:N0} items made"));
            }
        if (goal is SlayerGoal && planned.Events.FirstOrDefault(e => e.Event is SlayerCompleted) is { } draw)
            planTime = Math.Min(dt, Math.Max(0, draw.Hours - 1e-8));
        // A real completion can come on either side of the estimate. The same save may settle both tasks.
        if (goal is PairedFights pair)
        {
            foreach (var task in pair.Tasks)
            {
                if (PairCount(task, b) >= task.Total) continue;
                if (PairCount(task, w) >= task.Total)
                {
                    pairDecision = true;
                    string name = task.GuildTask is { } counter ? $"Guild task {Local(counter.TaskId)}"
                        : $"{string.Join(" or ", task.Target.Enemies.Select(Local))} · {task.Total:N0} {task.Target.Measure}";
                    list.Add(new Interrupt(InterruptKind.Milestone, dt, $"completed {name}"));
                }
                else if (planned.Events.FirstOrDefault(e => e.Event is TargetComplete t && t.GoalId == task.Target.GoalId) is { } forecast)
                    planTime = Math.Min(planTime, Math.Max(0, forecast.Hours - 1e-8));
            }
            if (StretchAt(planned, 0) is { CombatAdvances: not null } opening)
                foreach (string item in opening.Costs.Keys.Where(id => b.Stock(id) > 1e-9 &&
                    w.Stock(id) <= 1e-9 && !(_search.Loop.IsFree?.Invoke(id) ?? false)))
                {
                    pairDecision = true;
                    list.Add(new Interrupt(InterruptKind.Milestone, dt, $"{SupplyName(item)} ran out"));
                }
        }

        // Only a new saved rank can confirm an expected promotion.
        // Include ranks earned by a supplier or on the final action.
        bool ConfirmRank(string skill)
        {
            if (w.Guild.GetValueOrDefault(skill)?.RankMin is not { } rank ||
                rank == b.Guild.GetValueOrDefault(skill)?.RankMin ||
                planned.Events.FirstOrDefault(e => e.Event is ActionTaken a && a.GuildSkill == skill && a.Id == "guild:" + rank)
                    is not { Event: ActionTaken earned } promotion) return false;
            list.Add(new Interrupt(InterruptKind.Milestone, Math.Min(dt, promotion.Hours), $"earned {earned.Label}"));
            return true;
        }

        void ConfirmRanks()
        {
            if (b.Guild == w.Guild) return;
            foreach (string skill in w.Guild.Keys) ConfirmRank(skill);
        }

        // A player can stop or change activities immediately after finishing.
        // Keep the original tally for Project() until we rebase onto this save.
        var actions = goal is WorldGoal.Actions work ? Actions?.Observe(work, skillKey, rates, _base, obs) : null;
        bool ready = Equip is { } equip && !equip.Complete(w) && equip.Ready(w);
        if (ready || (goal.Work is not null || goal is ProductGoal or GuildRankGoal || WorldCombat.Entity(skillKey) is not null) && Met(w)
            || goal is WorldGoal.Actions targetActions && actions?.Done >= targetActions.Count)
        {
            ConfirmRanks();
            if (ready)
            {
                if (!ReadyToEquip) list.Add(new Interrupt(InterruptKind.Milestone, dt, $"{Equip!.Name} is ready to equip"));
            }
            else if (!Complete) list.Add(new Interrupt(InterruptKind.Milestone, dt, "the goal is reached"));
            Actions = actions;
            _base = obs;
            _steps = [];
            _points = [];
            if (Equip is not null || goal.Work?.Pet is not null) _tree = null;
            _run = new WorldRun(w, w, [], [], true, 0);
            Forecast = null;
            return new SyncReport(w.Time, dt, list.OrderBy(i => i.Hours).ThenBy(i => i.Kind).ToList(), Next(), false, false, null, 0);
        }

        // The player can progress beyond a predicted wait. Only saved
        // unlocks, journal entries and counters decide credit, including offline.
        if (goal is StudyGoal or HuntingGoal or RanchGoal or PassiveTraining)
        {
            ConfirmRanks();
            string? previousNext = Next();
            double gained = goal.Work!.Read(w) - goal.Work.Read(b);
            if (gained > 0) list.Add(new(InterruptKind.Milestone, dt, goal switch
            {
                HuntingGoal => $"Hunting journal progress reached {goal.Work.Read(w):N0}/{goal.Work.Max:N0}",
                PassiveTraining training => $"{Local(training.Entity)} reached level {goal.Work.Read(w):N0}",
                RanchGoal => $"Ranching progress reached {goal.Work.Read(w):#,##0.###}/{goal.Work.Max:N0}",
                ObservationGoal => $"{gained:N0} more Astrology sighting{(gained == 1 ? "" : "s")}",
                _ => $"{gained:N0} more Astrology node{(gained == 1 ? "" : "s")} unlocked",
            }));
            _base = obs;
            if (goal is not HuntingGoal || !w.SameState(b)) Replay();
            string? after = Next();
            bool change = previousNext != after || gained != 0;
            string reason = goal switch
            {
                HuntingGoal => "Updated the route from the saved Hunting journal, discoveries and supplies.",
                RanchGoal { Order: not null } => "Checked pasture capacity, purchases and the saved Guild flag.",
                RanchGoal => "Updated the wait from the saved herd, enclosure timers and Guild progress.",
                PassiveTraining training => $"Updated {Local(training.Entity)} from the saved XP, timers and supplies.",
                ObservationGoal => "Updated the wait from the saved event count and current study rates.",
                _ => "Updated the remaining studies from saved knowledge and unlocked nodes.",
            };
            return new SyncReport(w.Time, dt, list.OrderBy(i => i.Hours).ThenBy(i => i.Kind).ToList(), after, change, previousNext != after,
                change ? reason : null, PlanHours);
        }

        // The activity against the plan's.
        var plannedRow = StretchAt(planned, planTime);
        if (same && completedBatch is not null && completedBatch.RowId == obs.RowId &&
            completedBatch.Skill == skillKey && obs.Entity == _entity) plannedRow = completedBatch;
        // The example can finish gathering well before or after a real drop.
        // Keep matching the source while the player is still working toward the upgrade.
        if (_steps.FirstOrDefault() is SearchStep.Buy { Gather: true } order
            && obs.Entity is not null && obs.RowId is not null
            && planned.Stretches.TakeWhile(s => s.ForUpgrade == order.Upgrade.Id)
                .FirstOrDefault(s => s.RowId == obs.RowId && rates.SkillEntity(s.Skill) == obs.Entity) is { } collecting
            && upgrades.Ids(w, _entity).Contains(order.Upgrade.Id))
            plannedRow = collecting;
        // A supply fight ends at the required stock, which can arrive on either side of the
        // mean time. A save partway through the batch must not spend the first drop immediately.
        WorldStretch? supply = null;
        if (StretchAt(planned, 0) is { StockTarget: { } targetStock, EnemyId: { } supplier } first
            && WorldCombat.DropOf(first.Skill) is { } ingredient)
        {
            if (obs.Combat?.Enemy == supplier)
                plannedRow = supply = first;
            else if (_base.Combat?.Enemy == supplier
                && Value(b.Bank, ingredient) + WorldCombat.Gained(w, ingredient) - WorldCombat.Gained(b, ingredient) >= targetStock - 1e-9
                && planned.Stretches.FirstOrDefault(s => s.Running && s.Skill != first.Skill) is { } afterSupply
                && obs.RowId == afterSupply.RowId && obs.Entity == rates.SkillEntity(afterSupply.Skill))
            {
                plannedRow = afterSupply;
                checkedKeys.Add(ingredient);
            }
        }
        else if (plannedRow is { StockTarget: not null, EnemyId: { } id } && obs.Combat?.Enemy == id)
            supply = plannedRow;
        // The skill the plan has running now: its own, or one it gathers an input with.
        string plannedEntity = plannedRow?.Skill is { } pk && pk != skillKey ? rates.SkillEntity(pk) ?? _entity : _entity;
        string? targetEnemy = plannedRow?.EnemyId ?? (plannedRow?.RowId is { } rid ? WorldCombat.EnemyOf(rid) : null);
        bool trainingSetup = false;
        // A gap the activity stalled in is a milestone (above): the game could not follow the plan while closed.
        if (obs.Entity == _entity && !same && responses.Select(d => d.Next)
            .LastOrDefault(s => s is not null && obs.RowId == s.RowId && (obs.Variant is null || obs.Variant == s.Variant)) is { } next)
            list.Add(new Interrupt(InterruptKind.Milestone, dt, $"switched to {next.Name} as planned"));
        else if (pairDecision || assignmentChanged) { } // The route after this decision is computed below from the new counters and inventory.
        else if (obs.Entity is null && (stalled || response?.OnReturn == true)) { }
        else if (same && (stalled || response is not null || (obs.Entity == _entity &&
            observed?.Remaining.Miss?.Windows.Any(v => v.RowId == obs.RowId && v.From <= dt) == true))) { }
        else if (targetEnemy is not null)
        {
            // CombatAreasComponent saves the selected dungeon instead of
            // an enemy. Progress comes only from the Guild goal counters.
            if (obs.Combat is not { } active || (plannedRow?.Dungeon is { } dungeon
                ? active.Dungeon != dungeon.Id : active.Enemy != targetEnemy || active.Dungeon is not null))
            {
                string doing = Local(obs.Combat?.Enemy ?? obs.Combat?.Dungeon ?? obs.Entity) ?? "nothing";
                list.Add(new Interrupt(InterruptKind.Deviation, dt, $"doing {doing}; the plan says fight {plannedRow!.Name}"));
            }
            else if (obs.Combat.Paused)
                list.Add(new Interrupt(InterruptKind.Deviation, dt, $"combat paused at {plannedRow!.Name}"));
            else
            {
                if (active.Dungeon is null && (!same || combat is null || CombatObservations.Setup(b) != CombatObservations.Setup(w)))
                    actual = _o.Fight?.Invoke(w, active);
                var styleNow = active.Dungeon is not null ? _o.DungeonStyle?.Invoke(w) : actual?.Style;
                trainingSetup = plannedRow?.Training is { } training && actual?.Matches(w, training) == true;
                // The current setup can tell the player what to change now. Only the Guild counter
                // can establish which hits or kills qualified during the interval between saves.
                var requirements = GuildRequirements(plannedRow).ToList();
                int prayer = requirements.Select(t => t.MinPrayerCost).DefaultIfEmpty().Max();
                if (actual is not null && actual.Row.Prayer.BaseCost < prayer)
                    list.Add(new Interrupt(InterruptKind.Deviation, dt,
                        $"active prayers cost {actual.Row.Prayer.BaseCost} base points and the Guild task requires at least {prayer}"));
                else if (supply is not null && (WorldCombat.IsTarget(skillKey) || _entity == TrainingObjective.Prayer || goal is CombatLevelSet set && set.Skills.Contains(TrainingObjective.Prayer)) && actual?.Row.Prayer.BaseCost > 0)
                    list.Add(new Interrupt(InterruptKind.Deviation, dt, "turn off prayers while fighting for Prayer supplies"));
                else if (actual?.Stance is { } currentStance && requirements.Select(t => t.Stance).FirstOrDefault(s => s is not null && s != currentStance) is { } stance)
                    list.Add(new Interrupt(InterruptKind.Deviation, dt, $"using {Local(currentStance)} while the Guild task requires {Local(stance)} stance"));
                else if (styleNow is { } currentStyle && requirements.Select(t => t.Style).FirstOrDefault(s => s is not null && s != currentStyle) is { } style)
                    list.Add(new Interrupt(InterruptKind.Deviation, dt, $"using {Local(currentStyle)} while the Guild task requires {Local(style)} style"));
                else if (plannedEntity == _entity && goal is CombatLevelSet group && plannedRow is not null &&
                    group.Pending(b).FirstOrDefault(s => plannedRow.FightXp?.GetValueOrDefault(s) > 0 && actual?.Xp(s) is 0) is { } missed)
                    list.Add(new Interrupt(InterruptKind.Deviation, dt, $"this loadout earns no {Local(missed)} XP against {plannedRow.Name}"));
                else if (plannedEntity == _entity && goal is WorldGoal.Xp target && actual?.Xp(target.Skill) is 0)
                    list.Add(new Interrupt(InterruptKind.Deviation, dt, $"this loadout earns no {Local(target.Skill)} XP against {plannedRow!.Name}"));
                else if (!same)
                    list.Add(new Interrupt(InterruptKind.Milestone, dt, $"switched to {plannedRow!.Name} as planned"));
                else if (trainingSetup && CombatObservations.Setup(b) != CombatObservations.Setup(w))
                    list.Add(new Interrupt(InterruptKind.Milestone, dt, $"using the planned loadout for {plannedRow!.Name}"));
                else if (CombatObservations.Setup(b) != CombatObservations.Setup(w))
                    list.Add(new Interrupt(InterruptKind.Deviation, dt, "the combat setup changed"));
            }
        }
        else if (obs.Entity != plannedEntity)
            list.Add(new Interrupt(InterruptKind.Deviation, dt, plannedEntity == _entity
                ? $"doing {Local(obs.Entity) ?? "nothing"}; the plan trains {Local(_entity)}"
                : $"doing {Local(obs.Entity) ?? "nothing"}; the plan gathers with {Local(plannedEntity)}"));
        else if (plannedRow is not null && (obs.RowId != plannedRow.RowId))
            list.Add(new Interrupt(InterruptKind.Deviation, dt, $"doing {obs.RowId ?? "an unknown action"}; the plan says {plannedRow.Name}"));
        else if (!same)
            list.Add(new Interrupt(InterruptKind.Milestone, dt, $"switched to {plannedRow?.Name ?? obs.RowId} as planned"));

        // The plan's decision events since the last save that really fired.
        int level = ExperienceTable.SkillLevel(Value(w.Xp, _entity));
        double through = goal is SlayerGoal || WorldCombat.IsTraining(skillKey) ? planTime : dt;
        foreach (var e in planned.Events.Where(e => e.Hours > 1e-9 && e.Hours <= through + 1e-9 && e.Event.Kind == EventKind.Decision))
        {
            string? what = e.Event switch
            {
                TrainingTargetReached t when goal is CombatLevelSet group && group.Left(w, t.Skill) == 0 => $"{Local(t.Skill)} XP target",
                LevelUp l when l.Skill == _entity && level >= l.Level => $"level {l.Level}",
                LevelUp { ReviewTraining: true } l when ExperienceTable.SkillLevel(Value(w.Xp, l.Skill)) >= l.Level =>
                    $"{Local(l.Skill)} level {l.Level}",
                GoalReached when Met(w) => "the goal is reached",
                ActionTaken a when w.ShopPurchases.GetValueOrDefault(a.Id) > b.ShopPurchases.GetValueOrDefault(a.Id) => $"bought {a.Label}",
                InputRunsOut r when !pairDecision && w.Stock(r.Item) < 1 => $"{SupplyName(r.Item)} ran out",
                _ => null,
            };
            if (what is not null) list.Add(new Interrupt(InterruptKind.Milestone, e.Hours, what));
        }
        if (Met(w) && !list.Any(i => i.What == "the goal is reached"))
            list.Add(new Interrupt(InterruptKind.Milestone, dt, "the goal is reached"));

        // Changes the plan did not make, to what the plan's rates read: a discrete change counts only if, made alone, it moves
        // the skill's rows (a purchase for another skill, or bank space, does not).
        var plannedBuys = planned.Events.Select(e => e.Event).OfType<ActionTaken>().Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        // A drop can be equipped before the save arrives. Match the exact shop or equipment
        // change, so another purchase or an unrelated change of gear still counts as a deviation.
        HashSet<WorldChange> Purchases(WorldSnapshot after) => ReferenceEquals(b, after) ? [] : WorldDiff.Changes(b, after)
            .Where(c => c.Section is "shop" or "worn" or "toolbelt" or "astrology" or "guild").ToHashSet();
        // A delayed save can span several purchases. Only the last one can discharge
        // the step now due, even if an earlier one affected the same equipment slot.
        var prior = responses.SkipLast(1).Select(d => d.Step).OfType<SearchStep.Buy>()
            .Aggregate(b, (state, buy) => Upgrades.Buy(state, buy.Upgrade));
        var previous = Purchases(prior);
        var immediate = (response?.Step ?? _steps.FirstOrDefault()) as SearchStep.Buy;
        var expected = immediate is null ? [] : Purchases(Upgrades.Buy(prior, immediate.Upgrade));
        bool applied = false;
        string before = Signature(b);
        var moves = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Moves(string section) => moves.TryGetValue(section, out var m) ? m : moves[section] = Signature(Take(b, w, section)) != before;
        foreach (var c in WorldDiff.Changes(b, w))
        {
            if (c.Section == "guild" && ConfirmRank(c.Key))
            {
                if (expected.Contains(c)) applied = true;
                continue;
            }
            if (previous.Contains(c)) continue;
            if (expected.Contains(c)) { applied = true; continue; }
            if (trainingSetup && (c.Section == "worn" || c is { Section: "toolbelt", Key: CombatFight.Entity }
                || (c is { Section: "food", Key: CombatFight.Entity } && actual?.Food is { } food && plannedRow!.Costs.ContainsKey(food))))
                continue;
            if (c.Section == "pets" && c.Kind == ChangeKind.Added)
            {
                list.Add(new Interrupt(InterruptKind.Resolution, dt, $"pet {c.Key} found") { Key = c.Key });
                continue;
            }
            string? what = c.Section switch
            {
                "shop" when !plannedBuys.Contains(c.Key) => $"bought {c.Key}",
                "worn" => $"equipped {c.After ?? "nothing"} in {c.Key}",
                "toolbelt" => $"changed the {Local(c.Key)} toolbelt",
                "food" => $"changed the {Local(c.Key)} food",
                "astrology" => $"astrology {c.Key} changed",
                "bonfire" => "the bonfire changed",
                "fishpriority" => "changed a fishing priority",
                "guild" => $"guild standing {c.Key} changed",
                _ => null,
            };
            if (what is not null && Moves(c.Section)) list.Add(new Interrupt(InterruptKind.Deviation, dt, what) { Key = c.Key });
        }
        // Items the plan reads (its activities' inputs, the goal's item) against the plan's own prediction: a change it does
        // not explain is the player's (bought, sold, made elsewhere).
        // A combat loot goal reads the lifetime gain counter. Selling the loot matters only
        // if the item is itself a supply the plan needs.
        string? owned = goal is ProductGoal { Gain: false } p ? p.Item : goal is WorldGoal.Made m && _drop is null ? m.Item : null;
        // Prayer Points are checked against the combat consumption statistic, independently of wallet income.
        var reads = goal.Rows(rates, b, skillKey).SelectMany(r => r.Costs.Keys.Append(r.Meal?.Item)).Append(owned)
            .OfType<string>().Where(k => k != PrayerRules.Points && !checkedKeys.Contains(k) && !drops.Contains(k) && !(_search.Loop.IsFree?.Invoke(k) ?? false))
            .ToHashSet(StringComparer.Ordinal);
        // Only while on the plan's activity: off it, the activity deviation already says why its items moved differently.
        bool onPlan = !list.Any(i => i.Kind == InterruptKind.Deviation && i.What.StartsWith("doing ", StringComparison.Ordinal));
        if (!assignmentChanged && reads.Count > 0 && onPlan && (targetEnemy is null || combat is not null))
        {
            var atNow = combat is null ? Project(dt, responses) : null;
            foreach (var item in reads.Order(StringComparer.Ordinal))
            {
                // A fight may be using a different weapon from the optimizer's. Account for the
                // actual supply and loot counters before attributing an unexplained sale or purchase.
                double dp = combat is null ? Value(atNow!.Bank, item) - Value(b.Bank, item)
                    : combat.Flows.Where(f => f.Key == item).Sum(f => f.Section == "drop" ? f.Observed : -f.Observed);
                dp += passive?.Bank(item) ?? 0;
                double dx = Value(w.Bank, item) - Value(b.Bank, item);
                double tol = Math.Max(Math.Max(_o.Tolerance * Math.Abs(dp), 1), 3 * Math.Sqrt(Math.Abs(dp)));
                tol = Math.Max(tol, passive?.Tolerance(item) ?? 0);
                if (Math.Abs(dx - dp) > tol)
                    list.Add(new Interrupt(InterruptKind.Deviation, dt, $"{item} {(dx > dp ? "+" : "")}{dx - dp:0.##} against the plan")
                        { Key = item, Predicted = dp, Observed = dx, Tolerance = tol });
            }
        }

        foreach (var decision in responses)
        {
            var hits = decision.Windows.Where(v => v.Dropped is not null).ToList();
            double at = DecisionTime(decision, responses[^1], dt);
            if (hits.Count == 0)
            {
                string item = decision.Windows[^1].Items[0];
                list.Add(new Interrupt(InterruptKind.Resolution, at, $"no {Local(item)} before the decision") { Key = item, Observed = 0 });
            }
            foreach (var hit in hits)
                list.Add(new Interrupt(InterruptKind.Resolution, at, $"{Local(hit.Dropped)} dropped") { Key = hit.Dropped, Observed = 1 });
        }
        if (observed is null && _search.Odds is null)
        {
            // Observation-only watches have no forecast windows.
            foreach (var item in _search.Fork.Watch)
            {
                double got = Value(w.Bank, item) - Value(b.Bank, item);
                if (got >= 1)
                    list.Add(new Interrupt(InterruptKind.Resolution, dt, $"{item} dropped ×{got:0}") { Key = item, Observed = got });
            }
        }

        bool returned = SaveClock.Spent(b, w, _entity).Offline > 0
            || (WorldCombat.IsTarget(skillKey) || WorldCombat.IsTraining(skillKey) || _drop is not null || supply is not null)
                && SaveClock.Spent(b, w, CombatFight.Entity).Offline > 0;
        // Use the previous forecast before rebasing it. A long gap can pass the expected finish
        // without changing activity, for instance when the game stopped at the offline cap.
        bool pastFinish = (returned || dt * 3600 > _o.GapSeconds) && dt >= PlanHours;
        bool pastWindow = (w.Time - _reviewedAt).TotalHours >= _o.ReviewHours || dt >= _search.Loop.HorizonHours;
        bool due = (pastWindow || pastFinish) && !Met(w);
        if (due) list.Add(new Interrupt(InterruptKind.Milestone, dt, pastWindow
            ? "the planning window ended with work remaining" : "the estimated finish passed with work remaining"));

        // Rebase on the save: the steps still ahead from the observed state.
        Actions = actions;
        _base = obs;
        AdvanceClock(dt, returned, drops, supply, trainingSetup ? plannedRow : null);
        if (pairDecision) _steps = [];
        else if (response is not null) _steps = applied ? [.. response.Steps.Skip(1)] : response.Steps;
        else
        {
            var offered = _steps.Any(s => s is SearchStep.Buy) ? upgrades.Ids(obs.World, _entity).ToHashSet(StringComparer.Ordinal) : null;
            // Do not advance the script past a forecast decision that has yet to fire.
            var points = observed?.Remaining.Miss is { } miss && miss.Hours <= dt + 1e-9
                ? _points.TakeWhile(t => t < miss.Hours - 1e-9).ToList() : _points;
            _steps = HorizonSearch.Remaining(_steps, points, planTime, u => offered?.Contains(u.Id) == true,
                carryActivity: _search.Loop.Away is not [{ InProgress: not null }, ..]);
        }
        Replay();
        Reforecast(observed, dt);
        bool replanned = false, switched = false;
        string? why = null;
        var devs = list.Where(i => i.Kind == InterruptKind.Deviation).Select(i => i.What).Order(StringComparer.Ordinal).ToList();
        string devKey = string.Join("|", devs);
        // One search is enough when a deviation and the end of the forecast coincide.
        if (goal is SlayerGoal)
        {
            var oldStep = planned.Stretches.FirstOrDefault(s => s.Running);
            var after = _run?.Stretches.FirstOrDefault(s => s.Running);
            switched = (oldStep?.RowId, oldStep?.Variant, oldStep?.FightLoadout) != (after?.RowId, after?.Variant, after?.FightLoadout);
            replanned = assignmentChanged || walletSpent || switched || due || devs.Count > 0;
            if (due) _reviewedAt = w.Time;
            if (replanned) why = "Updated the forecast from the saved assignments, inventory and Slayer coin balance.";
        }
        else if (!Complete && (pairDecision || due || (devs.Count > 0 && devKey != _deviation)))
        {
            replanned = true;
            if (due) _reviewedAt = w.Time;
            var incumbent = PlanHours;
            var (s, selected) = Solve(w);
            double challenger = s.BestScore;
            double horizon = double.IsFinite(_search.Loop.HorizonHours) ? _search.Loop.HorizonHours
                : double.IsFinite(incumbent) ? Math.Max(incumbent, challenger) : challenger;
            // The switch margin prevents churn between similar activities.
            // A pending detour can now take longer than finishing the goal.
            bool skipDetour = _run?.InitialAction() is ActionTaken { Hours: > 0 } detour &&
                challenger + 1e-9 < detour.Hours && s.Timeline.Reached && s.Timeline.InitialAction() is null;
            // After a goal or supply runs out we must choose the next fight anyway.
            double need = pairDecision || skipDetour ? 0 : _o.SwitchHours(horizon);
            double gain = incumbent - challenger;
            if (gain > need || (!double.IsFinite(incumbent) && double.IsFinite(challenger)))
            {
                switched = true;
                _search = selected;
                Keep(s.Steps, s.Tree);
                why = skipDetour ? "the goal can finish before the planned detour ends"
                    : double.IsFinite(gain) ? $"the new plan saves {H(gain)} and switching needs {H(need)}" : "the plan no longer reaches the goal";
            }
            else if (!double.IsFinite(challenger)) why = "the other plan falls short of the goal at the selected luck level";
            else why = $"the other plan saves only {H(Math.Max(0, gain))}; switching needs {H(need)}";
        }
        _deviation = devs.Count > 0 ? devKey : null;
        var ordered = list.OrderBy(i => i.Hours).ThenBy(i => i.Kind).ToList();
        return new SyncReport(w.Time, dt, ordered, Next(), replanned, switched, why, PlanHours);
    }

    private IEnumerable<CombatTarget> GuildRequirements(WorldStretch? step)
    {
        if (step?.Skill != skillKey) yield break;
        if (CombatGoal is { GuildTask: not null } task) yield return task.Target;
        if (goal is PairedFights tasks && step.CombatAdvances is { } credit)
            foreach (var t in tasks.Tasks)
                if (t.GuildTask is not null && credit.ContainsKey(t.Target.GoalId)) yield return t.Target;
    }

    private (SearchResult Search, SearchOptions Options) Solve(WorldSnapshot w)
    {
        Searches++;
        // Compare from today's bank. An old order can be wrong after a
        // supply change. Only adopt the new policy if its plan wins.
        var original = _search.Loop.GroupRefills || _search.Loop.CraftOrders is not null
            ? _search with { Loop = _search.Loop with { GroupRefills = false, CraftOrders = null } } : _search;
        var target = Remaining(w);
        var plan = HorizonSearch.Solve(w, rates, upgrades, skillKey, target, policy, original);
        return SupplyBatches.Compare(plan, w, rates, upgrades, skillKey, target, policy, original);
    }

    private void Replay()
    {
        var w = _base!.World;
        if (goal is PassiveTraining training)
        {
            _run = training.Forecast(w, _search.Loop.Passive!, _search.Luck, progress: _search.Loop.GuildProgress);
            return;
        }
        if (goal is RanchGoal ranch)
        {
            _run = ranch.Forecast(w, _search.Loop.Passive!);
            return;
        }
        if (goal is HuntingGoal hunt)
        {
            Searches++;
            Forecast = HuntingForecast.Solve(w, rates, hunt, _search);
            _run = Forecast.Example;
            return;
        }
        if (goal is StudyGoal study)
        {
            _run = study.Forecast(w, _search.Luck).Run;
            return;
        }
        var remaining = Remaining(w);
        if (remaining is SlayerGoal slayer)
        {
            if (_o.SlayerPools is { } pools)
                _search = _search with { Loop = _search.Loop with { Slayer = new SlayerDraws(pools(w)) } };
            Searches++;
            Forecast = SlayerForecast.Solve(w, rates, slayer, _search);
            _run = Forecast.Example;
            return;
        }
        (_run, _points) = HorizonSearch.Evaluate(w, rates, upgrades, skillKey, remaining, policy, _steps, _search.Loop);
    }

    // The final online hit is known at the save, possibly well before or after its
    // conditional mean. For intermediate responses only the model's timing is available.
    private static double DecisionTime(ForkDecision d, ForkDecision last, double dt) =>
        d == last && !d.OnReturn && d.Windows.Any(v => v.Dropped is not null) ? dt : Math.Min(d.Hours, dt);

    /// <summary>Expected inventory at the save, including supplies spent on a confirmed change of activity.</summary>
    private WorldSnapshot Project(double dt, IReadOnlyList<ForkDecision> responses)
    {
        var state = _base!.World;
        var steps = _steps;
        var loop = _search.Loop;
        var watched = responses.Count > 0 ? new ForkLoop.ForkedRates(rates, _search.Fork.Watch) : null;
        double from = 0;
        void Until(double to)
        {
            if (to <= from) return;
            var segment = loop with { HorizonHours = to - from };
            if (from > 0 && loop.Away.Count > 0)
                segment = segment with { Away = loop.Away.Where(a => a.Start >= from).Select(a => a with { Start = a.Start - from }).ToList() };
            state = HorizonSearch.Evaluate(state, watched ?? rates, upgrades, skillKey, Remaining(state), policy.Branch(), steps, segment).Run.End;
            from = to;
        }
        foreach (var d in responses)
        {
            double at = DecisionTime(d, responses[^1], dt);
            if (at >= dt) break;
            Until(at);
            // A confirmed drop paid for the next move. Its expected fraction would
            // leave a one-item purchase unaffordable and project the wrong activity.
            foreach (var window in d.Windows)
            {
                if (window.Observed || window.Dropped is not { } item) continue;
                state = state with { Bank = state.Bank.SetItem(item, new Flow(Value(state.Bank, item) + 1)) };
                if (_search.Fork.WatchOnce) watched = watched!.Without(item);
            }
            steps = d.Steps;
        }
        Until(dt);
        return state;
    }

    private void AdvanceClock(double dt, bool returned, IReadOnlySet<string> drops, WorldStretch? supply, WorldStretch? training)
    {
        var loop = _search.Loop;
        var away = new List<AwayPeriod>();
        foreach (var a in loop.Away)
        {
            double end = a.Start + a.Hours;
            if (end <= dt || (returned && a.Start < dt)) continue;
            var period = new AwayPeriod(Math.Max(0, a.Start - dt), a.Hours - Math.Max(0, dt - a.Start));
            if (a.Start < dt && training?.RowId is { } fight)
                period = period with { InProgress = (new HoldPolicy(fight, training.Variant), (a.InProgress?.Elapsed ?? 0) + dt - a.Start) };
            else if (a.Start < dt && _base!.RowId is { } row && (_base.Entity == _entity || supply is not null
                || ((WorldCombat.IsTarget(skillKey) || _drop is not null) && _base.Combat is not null)))
                period = period with { InProgress = (new HoldPolicy(row, _base.Variant), (a.InProgress?.Elapsed ?? 0) + dt - a.Start) };
            away.Add(period);
        }
        var fork = _search.Fork;
        if (fork.WatchOnce && drops.Count > 0)
            fork = fork with { Watch = fork.Watch.Except(drops).ToHashSet(StringComparer.Ordinal) };
        double horizon = dt >= loop.HorizonHours ? _o.Search.Loop.HorizonHours : loop.HorizonHours - dt;
        _search = _search with
        {
            Loop = loop with
            {
                Away = away, HorizonHours = horizon, SupplyFight = supply, TrainingFight = training,
                TrainingWindowHours = Math.Max(0, loop.TrainingWindowHours - dt),
            },
            Fork = fork,
        };
    }

    private bool HasUpgradeRolls => _search.Loop.GatherUpgrades
        && _run!.Stretches.Any(s => s.ForUpgrade is not null && s.Skill == WorldSims.Thieving && s.StockTarget.HasValue);

    private void Reforecast(ForkObservation? observed, double dt)
    {
        bool loot = _search.Odds is not null && (_drop is not null || _search.Loop.CombatSuppliers
            || HasUpgradeRolls
            || (goal is ProductGoal or WorldGoal.Actions { RowIds: not null } or WorldGoal.Technique or TechniqueSet)
                && _search.Loop.Suppliers.Contains(WorldSims.Thieving)
            || goal is ProductGoal p && _search.Odds.StacksFor(skillKey, p.Item) is not null);
        // A bank-funded plan can need a supply fight or a Thieving drop after the next save.
        if (_tree is null && !loot) return;
        if (Complete || (!loot && !(observed?.Remaining.HasFutureEvents ?? _tree?.Forks > 0)))
        {
            _tree = new BranchTree([new BranchLeaf(1, _run!, TimeDist.Fixed(_run!.Hours), [], false)], 1, 0, 0);
            return;
        }
        var w = _base!.World;
        var follow = HorizonSearch.Follow(_steps, policy.Branch(), upgrades, _entity);
        _tree = observed is null
            ? ForkLoop.Run(w, rates, _search.Odds ?? NoOdds.Instance, skillKey, Remaining(w), follow, _search.Loop, _search.Fork)
            : ForkLoop.Replay(w, rates, upgrades, skillKey, Remaining(w), follow, _search, observed, dt);
        if (_tree.LootSamples > 0) _run = _tree.ExampleAt(_search.Luck) ?? _run;
    }

    private static double Hours(WorldRun r) => r.Reached ? r.Hours : double.PositiveInfinity;

    /// <summary>The skill's rows in a state, as text: what its rate functions make of it.</summary>
    private string Signature(WorldSnapshot w) => string.Join(";", goal.Rows(rates, w, skillKey).Select(r =>
        $"{r.RowId}/{r.Variant}/{r.Unlocked}/{r.XpPerHour:R}/{r.ActionsPerHour:R}/{r.FightProgressPerHour:R}/" +
        string.Join(",", r.Costs.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value:R}")) + "/" +
        string.Join(",", r.Gives.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value:R}"))));

    /// <summary><paramref name="w"/> with one section taken from <paramref name="other"/>.</summary>
    private static WorldSnapshot Take(WorldSnapshot w, WorldSnapshot other, string section) => section switch
    {
        "shop" => w with { ShopPurchases = other.ShopPurchases },
        "worn" => w with { Worn = other.Worn },
        "toolbelt" => w with { Toolbelts = other.Toolbelts },
        "food" => w with { Food = other.Food },
        "astrology" => w with { Astrology = other.Astrology },
        "bonfire" => w with { Bonfire = other.Bonfire },
        "fishpriority" => w with { FishingPriorities = other.FishingPriorities },
        "guild" => w with { Guild = other.Guild },
        _ => w,
    };

    /// <summary>An immediate supply or upgrade step, else the first activity of the plan.</summary>
    private string? Next()
    {
        if (_run is null) return null;
        if (Complete) return "done";
        if (!_run.Reached && _search.Loop.Passive is { } passive && goal is ProductGoal product && passive.Supplies(product.Item))
            return passive.Shortfall(product.Item, _run.End);
        if (goal is StudyGoal or HuntingGoal or RanchGoal or PassiveTraining && !_run.Reached && _run.Events.LastOrDefault()?.Event is Stuck blocked) return blocked.Why;
        if (_run.FirstSupply() is { } supply) return supply.Label;
        if (ReadyToEquip) return Equip!.Instruction(_base!.World);
        if (goal is HuntingGoal && !double.IsFinite(PlanHours)) return "Too few Hunting routes finish with these supplies.";
        switch (_run.InitialAction())
        {
            case Converted c: return c.Description();
            case ActionTaken a: return a.Instruction;
        }
        if (_run.Reached && _run.Hours <= 1e-9) return "done";
        return _run.Stretches.FirstOrDefault(s => s.Running) is { } s
            ? (s.Name ?? s.RowId) + ((s.Skill != skillKey || goal is ProductGoal) && rates.SkillEntity(s.Skill) is { } e ? $" ({(s.EnemyId is null ? Local(e) : "Combat")})" : "")
            : null;
    }

    private static WorldStretch? StretchAt(WorldRun run, double hours) =>
        run.Stretches.LastOrDefault(x => x.Running && x.From <= hours + 1e-9) ?? run.Stretches.FirstOrDefault(x => x.Running);

    private bool Met(WorldSnapshot w) => goal switch
    {
        { Work: { } task } => task.Left(w) <= 0,
        GuildRankGoal rank => rank.Points(w) >= rank.Target,
        WorldGoal.Xp x => Value(w.Xp, x.Skill) >= x.Total,
        WorldGoal.Technique t => Value(w.Techniques, t.Id) >= t.Total,
        TechniqueSet set => set.RemainingXp(w) <= 0,
        CombatLevelSet group => group.RemainingXp(w) <= 0,
        WorldGoal.Actions a when _enemy is not null => Count(w) >= a.Count,
        WorldGoal.Actions a => Actions?.Done >= a.Count,
        WorldGoal.Combat c => Count(w) >= c.Total,
        SlayerGoal s => s.Met(w),
        PairedFights tasks => tasks.Tasks.All(t => PairCount(t, w) >= t.Total),
        ProductGoal { Equip: { } e } => e.Complete(w),
        ProductGoal p => p.Current(w, Count(w)) >= p.Quantity,
        WorldGoal.Made when TargetDrops is { } quantity => Count(w) >= quantity,
        _ => false,
    };

    private static double Value(IReadOnlyDictionary<string, Flow> map, string key) => map.TryGetValue(key, out var f) ? f.Value : 0;

    private static string ToolItems(WorldSnapshot w, string entity) =>
        w.Toolbelts.TryGetValue(entity, out var belt) ? string.Join(",", belt.Select(kv => kv.Key + "=" + kv.Value.Item)) : "";

    private static string? SupplyName(string id) => id == PrayerRules.Points ? "Prayer Points" : Local(id);

    private static string? Local(string? entity) => entity is null ? null : entity[(entity.IndexOf(':') + 1)..];

    private static string H(double hours) => hours < 1 ? $"{hours * 60:0} min" : $"{hours:0.#} h";

    private static readonly JsonSerializerOptions s_json = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    private void WriteDrift(DriftEntry e)
    {
        if (_o.DriftLogPath is not { } path) return;
        File.AppendAllText(path, JsonSerializer.Serialize(e, s_json) + Environment.NewLine);
    }
}
