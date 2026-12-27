// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>
/// What a policy is asked at a choice: the state, the run hour, the skill's rows there, the activity running (null:
/// none yet, or it stalled), the events that caused the choice (empty at the start) and whether an away period starts
/// now (the choice is what runs through it).
/// </summary>
public sealed record Choice(WorldSnapshot World, double Hours, string Skill, IReadOnlyList<PlanRow> Rows, PlanRow? Current,
    IReadOnlyList<WorldEvent> Cause, bool LeavingNow)
{
    /// <summary>
    /// Hours to gather one more of an item the bank lacks (rows of the supplier skills, their own inputs included); null
    /// when nothing can, or the run has no suppliers.
    /// </summary>
    public Func<string, double?>? Gather { get; init; }

    internal FightShopping? FightShopping { get; init; }
    internal double? SupplyHours(PlanRow row, string item) =>
        FightShopping?.Covers(row, item) == true ? 0 : Gather?.Invoke(item);

    /// <summary>The row the last gathering step was supplying, refreshed at the new levels.</summary>
    public PlanRow? Supplying { get; init; }

    /// <summary>Units still needed from a production run, to price only the missing supplies.</summary>
    internal double AmountLeft { get; init; }
    internal delegate HuntingBatch? HuntPrice(Choice context, PlanRow row, double amount, double limit);
    internal HuntPrice? HuntOrder { get; init; }

    // The opening stock already covered the following journal levels.
    // Reordering on a fractional expected balance splits a continuous hunt.
    internal bool ContinuesHunt(PlanRow? row) => row?.Hunt is { } method && Current?.Hunt == method &&
        Current.RowId == row.RowId && Current.Variant == row.Variant && Cause.Count > 0 && Cause.All(e => e is JournalLevelUp);
    internal bool WholeActions { get; init; }
    /// <summary>For a row being supplied we only need feasibility. Other rows must beat the current unit price limit.</summary>
    internal delegate double? BatchPrice(string item, double quantity, double limit, bool firstAvailable);
    internal BatchPrice? BatchUnitHours { get; init; }

    /// <summary>XP needed from a choice of recipes until the next level or goal.</summary>
    internal double CraftXp { get; init; }

    /// <summary>XP left to the next combat level or the goal, whichever comes first.</summary>
    public double? TrainingXp { get; init; }
    internal string? TrainingSkill { get; init; }
    internal double FightPhase { get; init; }
    /// <summary>Time left in the initial comparison window. After it ends, price the full level again.</summary>
    internal double TrainingWindowHours { get; init; }

    /// <summary>The planner segment level, including virtual XP targets, for replaying a script.</summary>
    public int Level(string entity) => ExperienceTable.LevelFromXp(World.Xp.TryGetValue(entity, out var f) ? f.Value : 0, Planner.LevelCap);
}

/// <summary>
/// Chooses the activity. Called at the start, after every event batch while the player is online, and when they come
/// back. Rate-change events let a policy re-rank (no branch); only decision events will be branch points for the search.
/// </summary>
public interface IActivityPolicy
{
    /// <summary>Switch off prayers at the wallet limit instead of acquiring more points.</summary>
    bool UseOnlyAvailablePrayer => false;

    /// <summary>The row to run, or null for none.</summary>
    PlanRow? Choose(Choice choice);

    /// <summary>
    /// An action to take at this choice before picking the activity (buy an upgrade), or null. The loop applies it, runs its
    /// detour (no activity) and asks again when the detour ends.
    /// </summary>
    WorldAction? Act(Choice choice) => null;

    /// <summary>Whether a pending observation can be acted on now. Testing this must not consume a scripted choice.</summary>
    bool IsDecision(Choice choice) => choice.Cause.Any(e => e.Kind == EventKind.Decision);

    /// <summary>A copy for a branch of a forked run (a policy that keeps state copies it; a stateless one is itself).</summary>
    IActivityPolicy Branch() => this;
}

/// <summary>Today's planner's Fastest (or Chosen) level pick: the most XP per hour among unlocked rows.</summary>
public sealed class FastestPolicy(IReadOnlySet<string>? chosen = null) : IActivityPolicy
{
    public PlanRow? Choose(Choice choice) => Planner.PickFastest(choice.Rows, chosen);
}

/// <summary>
/// Replays a plan's choices: the stretches of a step (row, variant and the level it ran to), in order. A stretch is
/// left once the skill reaches its end level; the last one runs on. Rolls today's planner's choices out on the event
/// loop (the equivalence gate).
/// </summary>
public sealed class ScriptPolicy(string entity, IReadOnlyList<PlanSegment> segments) : IActivityPolicy
{
    private int _at;

    public PlanRow? Choose(Choice choice)
    {
        if (segments.Count == 0) return null;
        int level = choice.Level(entity);
        while (_at < segments.Count - 1 && level >= segments[_at].ToLevel) _at++;
        var seg = segments[_at];
        return choice.Rows.FirstOrDefault(r => r.RowId == seg.RowId && r.Variant == seg.Variant);
    }

    public IActivityPolicy Branch() => new ScriptPolicy(entity, segments) { _at = _at };
}

/// <summary>
/// Something the player does at a choice besides picking an activity (EVENT_WORLD_MODEL §4.8 candidates): a snapshot
/// rewrite (an upgrade bought, its costs paid) and the <see cref="Hours"/> of detour it needs first (getting what the bank
/// lacks), during which the activity does not run.
/// </summary>
public sealed record WorldAction(string Id, string Label, double Hours, Func<WorldSnapshot, WorldSnapshot> Apply,
    IReadOnlyDictionary<string, double>? ItemCosts = null)
{
    internal Upgrade? Upgrade { get; init; }
}

/// <summary>
/// What the game does without the player (EVENT_WORLD_MODEL §4.9): keeps the activity it was given, and stops when that
/// cannot run. The prediction an observed save is checked against.
/// </summary>
/// <remarks>A consumable (potion) running out does not stop the game: it goes on without it (the bare variant).</remarks>
public sealed class HoldPolicy(string rowId, string? variant) : IActivityPolicy
{
    public PlanRow? Choose(Choice c)
    {
        var held = c.Rows.FirstOrDefault(r => r.RowId == rowId && r.Variant == variant) ?? c.Rows.FirstOrDefault(r => r.RowId == rowId);
        if (held is null || held.Variant == PlanRow.NoPotion) return held;
        bool Short(PlanRow r) => EventLoop.MissingPrayer(r, c.World, null) || r.Costs.Any(kv => kv.Value > 0 && c.World.Stock(kv.Key) <= 1e-9);
        return Short(held) && c.Rows.FirstOrDefault(r => r.RowId == rowId && r.Variant == PlanRow.NoPotion) is { } bare && !Short(bare) ? bare : held;
    }
}

/// <summary>
/// The most XP (or requested combat progress or loot) per hour among rows that can run now. Null when none can (the run
/// stops). The default for a plan on what the player owns, where today's Fastest pick may name a row with no inputs.
/// </summary>
public sealed class RunnablePolicy(Func<string, bool>? isFree = null, double minTrainingGain = 0) : IActivityPolicy
{
    public PlanRow? Choose(Choice c)
    {
        string? item = WorldCombat.DropOf(c.Skill);
        bool enemy = WorldCombat.IsTarget(c.Skill);
        var gather = c.Gather;
        if (!enemy && item is null && gather is null && c.TrainingXp is null)
            return Planner.PickFastest(c.Rows.Where(r => CanRun(r, c.World, isFree, c.WholeActions)).ToList());
        // Finish the chosen supply chain. Gathering coal for bolts can also make arrows look cheaper
        // for one step. Re-ranking here can spend the coal on arrows and repeat the same switch forever.
        if (gather is not null && c.Supplying is { Unlocked: true } want && want.Costs.All(kv => (isFree?.Invoke(kv.Key) ?? false)
            || EventLoop.HasInput(c.World, want, kv.Key, kv.Value, c.WholeActions) || c.SupplyHours(want, kv.Key) is not null)) return want;
        if (c.TrainingXp is > 0 and { } xp && Training(c, xp) is { } fight) return fight;
        if (c.CraftXp > 0 && c.BatchUnitHours is { } quote && Craft(c, c.CraftXp, quote) is { } craft) return craft;
        // With suppliers, a row whose inputs can be gathered counts too, at its rate over the gathering time it needs:
        // Yield per hour ÷ (1 + Σ input per hour × hours to gather one).
        PlanRow? best = null;
        double bestRate = 0;
        foreach (var r in c.Rows)
        {
            double output = enemy ? r.FightProgressPerHour ?? r.ActionsPerHour : item is null ? r.TrainingRate ?? r.XpPerHour : r.Gives.GetValueOrDefault(item);
            // Gathering can only lower this rate. Don't expand a supply
            // tree that cannot improve on the best payable row so far.
            if (!r.Unlocked || !(output > bestRate)) continue;
            if (EventLoop.MissingPrayer(r, c.World, isFree) && gather?.Invoke(PrayerRules.Points) is null) continue;
            double extra = 0;
            if (EventLoop.MissingMeal(r, c.World, isFree) is { } meal)
            {
                if (c.SupplyHours(r, meal) is not { } price) continue;
                extra += price;
            }
            bool ok = true;
            foreach (var (id, perHour) in r.Costs)
            {
                if ((isFree?.Invoke(id) ?? false) || EventLoop.HasInput(c.World, r, id, perHour, c.WholeActions)) continue;
                if (c.SupplyHours(r, id) is { } h) extra += Math.Max(perHour, r.Required(id)) * h;
                else { ok = false; break; }
            }
            if (!ok) continue;
            double rate = output / (1 + extra);
            if (rate > bestRate + 1e-12 || (best is null && rate > 0)) { best = r; bestRate = rate; }
        }
        // Nothing needs gathering: today's pick among the ready rows (its tie rules).
        return !enemy && item is null && best is { TrainingRate: null } && CanRun(best, c.World, isFree, c.WholeActions)
            ? Planner.PickFastest(c.Rows.Where(r => CanRun(r, c.World, isFree, c.WholeActions)).ToList()) : best;
    }

    // A few leftover ingredients can cover one craft without making the
    // recipe a good way to reach the next level. Price the whole order at
    // this setup and use only the missing quantity of each input. A partial
    // order can still help if there is no way to fund a complete one.
    private PlanRow? Craft(Choice c, double xp, Choice.BatchPrice price)
    {
        PlanRow? best = null;
        double fastest = double.PositiveInfinity;
        foreach (var row in c.Rows)
        {
            if (!row.Unlocked || !(row.XpPerHour > 0) || !(row.ActionsPerHour > 0)) continue;
            double count = Math.Max(1, Math.Ceiling(xp * row.ActionsPerHour / row.XpPerHour - 1e-9));
            var hunt = c.HuntOrder?.Invoke(c, row, xp, fastest);
            double hours = hunt?.Hours ?? count / row.ActionsPerHour;
            double total = hours;
            if (c.Current is { } current && (current.RowId != row.RowId || current.Variant != row.Variant))
                total += minTrainingGain;
            if (total >= fastest) continue;
            foreach (var (id, use) in row.Costs)
            {
                if (isFree?.Invoke(id) == true) continue;
                double missing = (hunt?.Need(id) ?? row.InputBill(id, use, hours)) - Math.Max(0, c.World.Stock(id));
                if (missing <= 1e-9) continue;
                if (price(id, missing, (fastest - total) / missing, false) is not { } unit)
                {
                    total = double.PositiveInfinity;
                    break;
                }
                total += missing * unit;
                if (total >= fastest) break;
            }
            if (total < fastest) { best = row; fastest = total; }
        }
        return best;
    }

    // A few arrows in the bank can make a very short switch look attractive.
    // Compare the time to the next level including shortages, then let the loop
    // pay the actual costs. If no setup lasts, still use the stock that can run.
    private PlanRow? Training(Choice c, double xp)
    {
        PlanRow? best = null, current = null;
        double fastest = double.PositiveInfinity, keep = double.PositiveInfinity;
        double window = c.TrainingWindowHours;
        double rate = window > 1e-9 ? c.Rows.Where(r => r.Unlocked).Max(r => r.TrainingRate ?? (double?)r.XpPerHour) ?? 0 : 0;
        foreach (var r in c.Rows)
        {
            double speed = r.TrainingRate ?? r.XpPerHour;
            if (!r.Unlocked || !(speed > 0) || r.Training is not { } setup) continue;
            if (EventLoop.MissingPrayer(r, c.World, isFree) && c.Gather?.Invoke(PrayerRules.Points) is null) continue;
            // A high average can depend on a kill that comes after the
            // target. A nearly defeated enemy can pay sooner than average.
            var gain = c.TrainingSkill is { } skill && !c.WholeActions
                ? CombatXp.For(r, skill, speed) : new CombatXp(speed, r.ActionsPerHour, 0);
            double phase = CombatXp.Carry(c.Current, r, c.FightPhase);
            double hours = gain.Until(xp, phase), total = hours;
            if (rate > 0)
            {
                // Charge supplies only for the time available. If the level is still
                // ahead, price the remaining XP at one common rate for every setup.
                double funded = EventLoop.WindowBatch(c.World, r, window, isFree, c.Gather, c.FightShopping);
                // Gathering just the opening bill can exhaust the window.
                // Zero time attacking cannot beat a setup that can start.
                if (funded <= 0) continue;
                if (funded < hours)
                {
                    hours = funded;
                    double kills = Math.Floor(phase + hours * r.ActionsPerHour + 1e-9);
                    total = hours + Math.Max(0, xp - gain.Earned(hours, kills)) / rate;
                }
            }
            foreach (var (item, use) in r.Costs)
            {
                if (isFree?.Invoke(item) == true) continue;
                double have = Math.Max(0, c.World.Stock(item));
                // Food can be replaced without changing gear when a stack runs out.
                if (have > 1e-9 && item == r.FightFood && !setup.Run.UsedPerHour.ContainsKey(item)) continue;
                double missing = Math.Max(r.InputBill(item, use, hours), item == PrayerRules.Points ? r.PrayerActivation : 0) - have;
                if (missing <= 1e-9) continue;
                // One burial can be free but leave thousands of points
                // still to earn. Compare the full order with prayers off.
                double? price = item == PrayerRules.Points && c.BatchUnitHours is { } quote
                    ? quote(item, missing, double.PositiveInfinity, false) : c.SupplyHours(r, item);
                if (price is null) { total = double.PositiveInfinity; break; }
                total += price.Value * missing;
            }
            if (!double.IsFinite(total)) continue;
            if (r.Variant == c.Current?.Variant) { current = r; keep = total; }
            if (total < fastest) { best = r; fastest = total; }
        }
        return current is not null && keep - fastest <= minTrainingGain && CanRun(current, c.World, isFree, c.WholeActions) ? current : best;
    }

    public static bool CanRun(PlanRow r, WorldSnapshot w, Func<string, bool>? isFree, bool wholeActions = false) =>
        r.Unlocked && !EventLoop.MissingPrayer(r, w, isFree) && EventLoop.MissingMeal(r, w, isFree) is null
            && r.Costs.All(kv => (isFree?.Invoke(kv.Key) ?? false)
                || EventLoop.HasInput(w, r, kv.Key, kv.Value, wholeActions));
}
