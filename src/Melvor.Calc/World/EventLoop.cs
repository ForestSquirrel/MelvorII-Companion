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
}

/// <summary>
/// An event that fired, at run hour <see cref="Hours"/>, with the snapshot inputs its handler touched (what drives rate
/// re-calculation and the explanation of the step). <see cref="Deferred"/>: a decision that fell in an offline gap,
/// so its choice waited for the player's return.
/// </summary>
public sealed record TimedEvent(double Hours, WorldEvent Event, IReadOnlySet<WorldInput> Touched, bool Deferred = false);

/// <summary>The outcome of a run: start and end snapshots, stretches, the events in order, and whether the goal was reached.</summary>
public sealed record WorldRun(WorldSnapshot Start, WorldSnapshot End, IReadOnlyList<WorldStretch> Stretches, IReadOnlyList<TimedEvent> Events,
    bool Reached, double Hours)
{
    /// <summary>Consecutive stretches of the same row, setup and online state joined (levels extend), as the planner shows segments.</summary>
    public IReadOnlyList<WorldStretch> Merged()
    {
        var list = new List<WorldStretch>();
        foreach (var s in Stretches)
        {
            if (s.Hours <= 0 && s.Actions <= 0) continue;
            if (list.Count > 0 && list[^1] is var a && a.Skill == s.Skill && a.RowId == s.RowId && a.Variant == s.Variant && a.Online == s.Online)
            {
                double hours = a.Hours + s.Hours;
                list[^1] = a with
                {
                    To = s.To, ToLevel = s.ToLevel, Actions = a.Actions + s.Actions,
                    XpPerHour = hours > 0 ? (a.XpPerHour * a.Hours + s.XpPerHour * s.Hours) / hours : s.XpPerHour,
                    Gives = Plus(a.Gives, s.Gives), Costs = Plus(a.Costs, s.Costs),
                };
            }
            else list.Add(s);
        }
        return list;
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
        var o = options ?? new LoopOptions();
        var isFree = o.IsFree ?? (_ => false);
        var stretches = new List<WorldStretch>();
        var events = new List<TimedEvent>();
        var none = ImmutableHashSet<WorldInput>.Empty;
        string? entity = rates.SkillEntity(skillKey);
        if (entity is null)
        {
            events.Add(new TimedEvent(0, new Stuck($"unknown skill {skillKey}"), none));
            return new WorldRun(start, start, stretches, events, false, 0);
        }
        var lanes = o.Lanes.ToDictionary(l => l.Id, StringComparer.Ordinal);

        var s = start;
        double t = 0, counter = 0;
        // Whole actions: the share of the current action already done (XP comes at its end).
        double phase = 0;
        var session = new Session(true, false, double.NaN, double.NaN, 0);
        var rows = rates.Rows(s, skillKey);
        var row = policy.Choose(new Choice(s, 0, skillKey, rows, null, [], LeavingAt(o, session, 0)));
        bool reached = false;

        for (int guard = 0; ; guard++)
        {
            if (guard > o.MaxEvents)
            {
                events.Add(new TimedEvent(t, new Stuck("too many events"), none));
                break;
            }
            // A rounding sliver under the next level is that level (the planner's rule).
            double xp = Value(s.Xp, entity);
            int level = Level(xp);
            if (level < Planner.LevelCap && ExperienceTable.XpForLevel(level + 1) is var edge && edge - xp <= 1e-9 * edge)
            {
                s = s with { Xp = s.Xp.SetItem(entity, new Flow(edge, 0)) };
                rows = rates.Rows(s, skillKey);
                row = Resolve(rows, row);
                continue;
            }
            if (Progress(goal, s, counter) is var (gv, target) && target - gv <= 1e-9 * Math.Max(1, Math.Abs(target)))
            {
                events.Add(new TimedEvent(t, new GoalReached(goal.Name), none));
                reached = true;
                break;
            }
            if (t >= o.HorizonHours) break;

            string? short0 = row is null ? null : ShortOf(row, s, o, isFree, phase);
            bool running = row is not null && !(session is { Online: false, Capped: true }) && short0 is null;
            if (!running) phase = 0;
            var due = new List<(double Dt, WorldEvent Event)>();
            if (running)
            {
                var r = row!;
                double aph = r.ActionsPerHour;
                if (level < Planner.LevelCap && r.XpPerHour > 0)
                    due.Add((Until(ExperienceTable.XpForLevel(level + 1) - xp, r.XpPerHour, aph, o, phase), new LevelUp(entity, level + 1, [])));
                foreach (var (tid, perHour) in r.Progress ?? new Dictionary<string, double>())
                {
                    if (!(perHour > 0) || (o.Techniques == TechniqueEvents.GoalOnly && !(goal is WorldGoal.Technique g && g.Id == tid))) continue;
                    int cap = rates.TechniqueCap(tid);
                    double tx = Value(s.Techniques, tid);
                    int tl = MoreProgressReader.TechniqueLevel(tx, cap);
                    if (tl < cap) due.Add((Until(MoreProgressReader.TechniqueXpFor(tl + 1) - tx, perHour, aph, o, phase), new TechniqueLevelUp(tid, tl + 1)));
                }
                double goalRate = GoalRate(goal, r, entity);
                if (goalRate > 0 && Progress(goal, s, counter) is var (v, want))
                    due.Add((Until(want - v, goalRate, aph, o, phase), new GoalReached(goal.Name)));
                foreach (var (id, perHour) in r.Costs)
                    if (perHour > 0 && !isFree(id))
                        due.Add((Lasts(Math.Max(0, Value(s.Bank, id)), perHour, aph, o, phase), new InputRunsOut(id)));
            }
            var view = new LaneView(s, t, start.Time, session.Online);
            // Past the offline cap no game ticks run: lanes stand still until the player is back.
            foreach (var lane in session is { Online: false, Capped: true } ? [] : o.Lanes)
                if (lane.Next(view) is { } next)
                    due.Add((Math.Max(0, next.At - t), next.Event));
            if (session.Online && session.NextAway < o.Away.Count)
                due.Add((Math.Max(0, o.Away[session.NextAway].Start - t), new AwayStarts(o.Away[session.NextAway].Hours)));
            if (!session.Online)
            {
                due.Add((Math.Max(0, session.GapEnd - t), new SessionStarts()));
                if (!session.Capped && session.GapStart + o.OfflineCapHours < session.GapEnd)
                    due.Add((Math.Max(0, session.GapStart + o.OfflineCapHours - t), new OfflineCapReached()));
            }
            if (double.IsFinite(o.HorizonHours) && due.Count > 0 && due.Min(d => d.Dt) > o.HorizonHours - t)
            {
                // The horizon comes first: write the flows out to it and stop there.
                double h = o.HorizonHours - t;
                (s, counter) = Advance(s, start, t + h, running ? row : null, h, Done(running ? row : null, h, phase, o), goal, counter, entity, isFree, stretches, skillKey, session.Online, t);
                t += h;
                break;
            }
            if (due.Count == 0)
            {
                events.Add(new TimedEvent(t, new Stuck(row is null ? "no usable action" : $"{row.Name} cannot run"), none));
                break;
            }

            double dt = due.Min(d => d.Dt);
            var batch = due.Where(d => d.Dt - dt <= TieTolerance * Math.Max(1, dt)).Select(d => d.Event).ToList();
            batch.Sort(WorldEvent.Compare);
            (s, counter) = Advance(s, start, t + dt, running ? row : null, dt, Done(running ? row : null, dt, phase, o), goal, counter, entity, isFree, stretches, skillKey, session.Online, t);
            if (running) phase = NextPhase(phase, dt * row!.ActionsPerHour);
            t += dt;

            bool wasOnline = session.Online;
            var fired = new List<WorldEvent>();
            var levelsBefore = s.Xp.ToDictionary(kv => kv.Key, kv => Level(kv.Value.Value), StringComparer.Ordinal);
            var laneSkills = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in batch)
            {
                IReadOnlySet<WorldInput> touched;
                bool done = false;
                if (e is LaneEvent le && lanes.TryGetValue(le.Lane, out var lane))
                {
                    var before = s.Xp;
                    var outcome = lane.Fire(le, new LaneView(s, t, start.Time, session.Online));
                    s = outcome.World;
                    touched = outcome.Touched;
                    foreach (var (k, f) in s.Xp)
                        if (!before.TryGetValue(k, out var b0) || b0.Value != f.Value) laneSkills.Add(k);
                }
                else
                {
                    // Back after a capped gap: the lanes' timers stood still from the cap to now.
                    if (e is SessionStarts && session is { Online: false, Capped: true })
                    {
                        var by = TimeSpan.FromTicks((long)Math.Round((t - (session.GapStart + o.OfflineCapHours)) * TimeSpan.TicksPerHour));
                        if (by > TimeSpan.Zero)
                            foreach (var l in o.Lanes) s = l.Delay(s, by);
                    }
                    (s, session, counter, touched, done) = Handle(e, s, session, counter, goal, entity, o, t);
                }
                var ev = e is LevelUp lu ? lu with { Unlocks = Unlocks(rates, s, skillKey, lu.Level) } : e;
                fired.Add(ev);
                Record(ev, touched);
                reached |= done;
            }
            // XP a lane gave (a harvest, a ranching tick): a level-up event for every level it crossed.
            foreach (var k in laneSkills.Order(StringComparer.Ordinal))
            {
                int from = levelsBefore.GetValueOrDefault(k, 1), to = Level(Value(s.Xp, k));
                string? key = k == entity ? skillKey : rates.SkillKey(k);
                for (int l = from + 1; l <= to; l++)
                {
                    var up = new LevelUp(k, l, key is null ? [] : Unlocks(rates, s, key, l));
                    fired.Add(up);
                    Record(up, ImmutableHashSet.Create(WorldInput.Levels));
                }
            }
            // A stalled activity whose inputs a lane just brought can run again.
            if (row is not null && short0 is not null && Value(s.Bank, short0) > Value(view.World.Bank, short0)
                && ShortOf(row, s, o, isFree, 0) is null)
            {
                var back = new InputAvailable(short0);
                fired.Add(back);
                Record(back, ImmutableHashSet.Create(WorldInput.Bank));
            }
            if (reached) break;

            var prev = row;
            rows = rates.Rows(s, skillKey);
            row = Resolve(rows, row);
            // Online (this includes the moment an away period starts), or just back: choose. In a gap the activity runs on.
            if (wasOnline || fired.Any(e => e is SessionStarts))
                row = policy.Choose(new Choice(s, t, skillKey, rows, row, fired, fired.Any(e => e is AwayStarts)));
            if (row is null || prev is null || row.RowId != prev.RowId || row.Variant != prev.Variant) phase = 0;

            void Record(WorldEvent ev, IReadOnlySet<WorldInput> touched)
            {
                bool deferred = !wasOnline && ev.Kind == EventKind.Decision && !batch.Any(b => b is SessionStarts);
                events.Add(new TimedEvent(t, ev, touched, deferred));
            }
        }

        return new WorldRun(start, s, stretches, events, reached, t);
    }

    /// <summary>Row ids that unlock at <paramref name="level"/> of a skill (a level-up that unlocks something is a decision).</summary>
    private static List<string> Unlocks(IWorldRates rates, WorldSnapshot s, string skillKey, int level) =>
        rates.Rows(s, skillKey).Where(x => x.Unlocked && x.LevelRequired == level).Select(x => x.RowId).Distinct(StringComparer.Ordinal).ToList();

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

    /// <summary>
    /// The first input (ordinal) the bank lacks for the rest of the current action (continuous: any of it), or null when
    /// the row can run.
    /// </summary>
    private static string? ShortOf(PlanRow row, WorldSnapshot s, LoopOptions o, Func<string, bool> isFree, double phase)
    {
        foreach (var (id, perHour) in row.Costs.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!(perHour > 0) || isFree(id)) continue;
            double have = Math.Max(0, Value(s.Bank, id));
            if (o.WholeActions && row.ActionsPerHour > 0 ? have + 1e-9 < perHour / row.ActionsPerHour : have <= 1e-12) return id;
        }
        return null;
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
    internal static double Lasts(double stock, double perHour, double actionsPerHour, LoopOptions o, double phase = 0)
    {
        if (!(perHour > 0)) return double.PositiveInfinity;
        if (!o.WholeActions || !(actionsPerHour > 0)) return stock / perHour;
        double perAction = perHour / actionsPerHour;
        return Math.Max(0, Math.Floor(stock / perAction + 1e-9) - phase) / actionsPerHour;
    }

    /// <summary>The goal's measure now and its target.</summary>
    private static (double Value, double Target) Progress(WorldGoal goal, WorldSnapshot s, double counter) => goal switch
    {
        WorldGoal.Xp x => (Value(s.Xp, x.Skill), x.Total),
        WorldGoal.Technique t => (Value(s.Techniques, t.Id), t.Total),
        WorldGoal.Actions a => (counter, a.Count),
        WorldGoal.Made m => (counter, m.Quantity),
        _ => (0, 0),
    };

    /// <summary>How fast a row moves the goal's measure.</summary>
    private static double GoalRate(WorldGoal goal, PlanRow r, string entity) => goal switch
    {
        WorldGoal.Xp x => x.Skill == entity ? r.XpPerHour : 0,
        WorldGoal.Technique t => r.Progress?.GetValueOrDefault(t.Id) ?? 0,
        WorldGoal.Actions => r.ActionsPerHour,
        WorldGoal.Made m => r.Gives.GetValueOrDefault(m.Item),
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
    /// </remarks>
    private static (WorldSnapshot, double) Advance(WorldSnapshot s, WorldSnapshot start, double at, PlanRow? row, double hours, double actions, WorldGoal goal,
        double counter, string entity, Func<string, bool> isFree, List<WorldStretch> stretches, string skillKey, bool online, double from)
    {
        var time = start.Time + TimeSpan.FromTicks((long)Math.Round(at * TimeSpan.TicksPerHour));
        if (row is null || hours <= 0)
        {
            if (hours > 0)
            {
                int lv = Level(Value(s.Xp, entity));
                stretches.Add(new WorldStretch(skillKey, null, null, null, from, at, lv, lv, 0, 0, Empty, Empty, online));
            }
            return (s with { Time = time }, counter);
        }
        if (row.ActionsPerHour > 0) hours = actions / row.ActionsPerHour;
        double xp0 = Value(s.Xp, entity);
        double xp1 = xp0 + row.XpPerHour * hours;
        var xpMap = s.Xp.SetItem(entity, new Flow(xp1, row.XpPerHour));
        var bank = s.Bank.ToBuilder();
        var gives = new Dictionary<string, double>(StringComparer.Ordinal);
        var costs = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, perHour) in row.Gives)
            if (perHour * hours is var q and > 0)
            {
                gives[id] = q;
                bank[id] = new Flow(Value(s.Bank, id) + q, perHour);
            }
        foreach (var (id, perHour) in row.Costs)
            if (perHour * hours is var q and > 0)
            {
                costs[id] = q;
                if (isFree(id)) continue;
                double left = (bank.TryGetValue(id, out var had) ? had.Value : 0) - q;
                bank[id] = new Flow(Math.Max(0, left), -perHour);
            }
        var techs = s.Techniques;
        foreach (var (tid, perHour) in row.Progress ?? new Dictionary<string, double>())
            if (perHour * hours is var q and > 0) techs = techs.SetItem(tid, new Flow(Value(techs, tid) + q, perHour));
        var currencies = s.Currencies;
        foreach (var (id, perHour) in row.Earns ?? new Dictionary<string, double>())
            if (perHour * hours is var q and > 0) currencies = currencies.SetItem(id, new Flow(Value(currencies, id) + q, perHour));
        counter += GoalRate(goal, row, entity) * hours * (goal is WorldGoal.Actions or WorldGoal.Made ? 1 : 0);
        stretches.Add(new WorldStretch(skillKey, row.RowId, row.Name, row.Variant, from, at, Level(xp0), Level(xp1), row.XpPerHour,
            row.ActionsPerHour > 0 ? actions : 0, gives, costs, online));
        return (s with { Time = time, Xp = xpMap, Bank = bank.ToImmutable(), Techniques = techs, Currencies = currencies }, counter);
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
            case TechniqueLevelUp tu:
            {
                double edge = MoreProgressReader.TechniqueXpFor(tu.Level);
                var f = s.Techniques.GetValueOrDefault(tu.Technique);
                var snapped = s with { Techniques = s.Techniques.SetItem(tu.Technique, f with { Value = Math.Max(f.Value, edge) }) };
                return (snapped, session, counter, ImmutableHashSet.Create(WorldInput.TechniqueLevels), false);
            }
            case InputRunsOut:
                return (s, session, counter, ImmutableHashSet.Create(WorldInput.Bank), false);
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

    private static int Level(double xp) => ExperienceTable.LevelFromXp(xp, Planner.LevelCap);

    private static double Value(ImmutableSortedDictionary<string, Flow> map, string key) => map.TryGetValue(key, out var f) ? f.Value : 0;
}
