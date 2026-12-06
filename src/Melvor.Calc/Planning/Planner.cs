using Melvor.Core.Saves;

namespace Melvor.Calc.Planning;

/// <summary>
/// Works out an ordered plan of goals against the calculators, deterministically and piecewise: rates are recomputed
/// at every level boundary (and every unlock that comes with it), so a goal that levels a skill speeds itself up, and
/// later goals start from the XP and bank the earlier ones left.
/// </summary>
public sealed class Planner
{
    /// <summary>Highest level the planner aims for (the XP table's cap).</summary>
    public const int LevelCap = 120;
    private const int MaxSegments = 20_000;
    private const int MaxItemDepth = 6;
    /// <summary>Combat rates without a snapshot are re-searched every this many levels.</summary>
    private const int CombatRefreshLevels = 5;

    private readonly IPlanRates _rates;
    private readonly Dictionary<string, double> _xp;
    private readonly Dictionary<string, double> _bank;
    private readonly Dictionary<string, double> _startBank;
    private readonly Dictionary<string, double> _startXp;
    private readonly CancellationToken _cancel;
    private readonly PlanLists _lists;

    public Planner(IPlanRates rates, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, double> bank, CancellationToken cancel = default,
        PlanLists? lists = null)
    {
        _rates = rates;
        _lists = lists ?? PlanLists.None;
        _xp = new(xp, StringComparer.Ordinal);
        _bank = new(bank, StringComparer.Ordinal);
        _startXp = new(xp, StringComparer.Ordinal);
        _startBank = new(bank, StringComparer.Ordinal);
        _cancel = cancel;
    }

    private Action<string, int, int>? _inner;

    /// <summary>Runs every goal in order; <paramref name="progress"/> follows the goals and any long search inside one.</summary>
    public PlanResult Run(IReadOnlyList<PlanGoal> goals, Action<PlanProgress>? progress = null)
    {
        var steps = new List<PlanStep>();
        for (int i = 0; i < goals.Count; i++)
        {
            _cancel.ThrowIfCancellationRequested();
            int at = i;
            _inner = progress is null ? null : (phase, done, total) => progress(new PlanProgress(at, goals.Count, phase, done, total));
            steps.Add(Solve(goals[i]));
            progress?.Invoke(new PlanProgress(i + 1, goals.Count, "planning", 0, 0));
        }
        _inner = null;

        var skills = _xp.Where(kv => kv.Value != _startXp.GetValueOrDefault(kv.Key))
            .Select(kv => new PlanSkillChange(kv.Key, Level(_startXp.GetValueOrDefault(kv.Key)), Level(kv.Value), kv.Value - _startXp.GetValueOrDefault(kv.Key),
                _startXp.GetValueOrDefault(kv.Key)))
            .OrderBy(s => s.Skill, StringComparer.Ordinal).ToList();
        var missing = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in steps) Collect(s, missing);
        var shopping = missing.Where(kv => kv.Value > 1e-9).OrderByDescending(kv => kv.Value)
            .Select(kv => new PlanShoppingLine(kv.Key, kv.Value, _rates.UnitHours(kv.Key))).ToList();
        var change = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var id in _bank.Keys.Union(_startBank.Keys))
        {
            double d = Math.Max(0, _bank.GetValueOrDefault(id)) - _startBank.GetValueOrDefault(id);
            if (Math.Abs(d) > 1e-9) change[id] = d;
        }
        var notes = new List<string>
        {
            "Expected values: rates are recomputed at every level up; modifiers that come from levels (if any) stay as in the save.",
            "Toolbelt consumables (potions…) are used as equipped and not counted as inputs.",
        };
        var free = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in steps) CollectFree(s, free);
        return new PlanResult(steps, steps.Sum(s => s.TotalHours), skills, shopping, change, notes, free);

        static void Collect(PlanStep s, Dictionary<string, double> into)
        {
            foreach (var (k, v) in s.Missing) into[k] = into.GetValueOrDefault(k) + v;
            foreach (var c in s.Children) Collect(c, into);
        }

        static void CollectFree(PlanStep s, Dictionary<string, double> into)
        {
            foreach (var (k, v) in s.Free) into[k] = into.GetValueOrDefault(k) + v;
            foreach (var c in s.Children) CollectFree(c, into);
        }
    }

    private static int Level(double xp) => ExperienceTable.LevelFromXp(xp, LevelCap);

    private PlanStep Solve(PlanGoal goal) => WithSources(goal, () => goal switch
    {
        SkillLevelGoal g => ExpandMissing(SolveLevel(g)),
        ActionGoal g => ExpandMissing(SolveAction(g)),
        ItemGoal g => g.UseBank ? SolveItem(g.Id, g.ItemId, g.Quantity, true, 0, []) : FromScratch(() => SolveItem(g.Id, g.ItemId, g.Quantity, false, 0, [])),
        CombatLevelGoal g => SolveCombat(g),
        NoteGoal g => new PlanStep { GoalId = g.Id, Title = g.Text },
        _ => throw new ArgumentException($"Unknown goal {goal.GetType().Name}"),
    });

    /// <summary>
    /// A level or action step's missing inputs as sub-steps (made, fought for, or got outside the plan, as an item
    /// goal's are). The step has already spent them, so what a sub-step gets goes to it, not to the bank.
    /// </summary>
    private PlanStep ExpandMissing(PlanStep step)
    {
        foreach (var (input, q) in step.Missing.OrderByDescending(kv => kv.Value).ToList())
        {
            if (q <= 1e-9) continue;
            step.Children.Add(SolveItem(step.GoalId, input, q, false, 1, []));
            step.Missing.Remove(input);
            _bank[input] = Math.Max(0, _bank.GetValueOrDefault(input) - q);
        }
        if (step.Children.Count > 0)
            step.Notes.Add("Inputs the bank lacked are planned as sub-steps (from the step's own rates).");
        return step;
    }

    /// <summary>
    /// Solves with the bank hidden (an item goal without "count bank": the whole chain from scratch); what it makes
    /// and leaves over joins the bank afterwards.
    /// </summary>
    private PlanStep FromScratch(Func<PlanStep> solve)
    {
        var kept = new Dictionary<string, double>(_bank, StringComparer.Ordinal);
        _bank.Clear();
        try { return solve(); }
        finally
        {
            foreach (var (id, q) in kept) _bank[id] = _bank.GetValueOrDefault(id) + q;
        }
    }

    /// <summary>Source key: get the item outside the plan (bought, or by hand), so it goes on the shopping list.</summary>
    public const string BuySource = "buy";

    private IReadOnlyDictionary<string, string>? _sources;
    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? _options;

    private PlanStep WithSources(PlanGoal goal, Func<PlanStep> solve)
    {
        _sources = goal.Sources;
        _options = goal.Options;
        try { return solve(); }
        finally { _sources = null; _options = null; }
    }

    /// <summary>
    /// A skill's rows at the plan's levels, with the current goal's options for that calculator; rows the blacklist
    /// rules out (<see cref="PlanLists.Bans"/>) are left out.
    /// </summary>
    private IReadOnlyList<PlanRow> Rows(string skillKey)
    {
        var rows = AllRows(skillKey);
        return _lists.Banned.Count == 0 ? rows : rows.Where(r => !_lists.Bans(r)).ToList();
    }

    /// <summary>Every row of the skill, the blacklisted ones too.</summary>
    private IReadOnlyList<PlanRow> AllRows(string skillKey) => _rates.Rows(skillKey, _xp, _options?.GetValueOrDefault(skillKey));

    // ---- the piecewise loop -------------------------------------------------------------------------------------

    /// <summary>What a run of one skill stops on: an XP total, an action count, or a quantity of an item made.</summary>
    private abstract record Stop
    {
        public sealed record Xp(double Total) : Stop;
        public sealed record Actions(double Count) : Stop;
        public sealed record Made(string ItemId, double Quantity) : Stop;
    }

    /// <summary>
    /// Runs a skill from the planner's XP until <paramref name="stop"/>, picking a row at each level with
    /// <paramref name="pick"/> (null: stuck). Items gained go to the bank, items spent come out of it (what it lacks is Missing).
    /// </summary>
    private void RunSkill(PlanStep step, string skillKey, Stop stop, Func<IReadOnlyList<PlanRow>, PlanRow?> pick)
    {
        string? entity = _rates.SkillEntity(skillKey);
        if (entity is null)
        {
            step.Reached = false;
            step.Notes.Add($"Unknown skill \"{skillKey}\".");
            return;
        }
        double startXp = _xp.GetValueOrDefault(entity);
        double done = 0;
        double target = stop switch
        {
            Stop.Xp x => x.Total - startXp,
            Stop.Actions a => a.Count,
            Stop.Made m => m.Quantity,
            _ => 0,
        };
        for (int guard = 0; done < target - 1e-9; guard++)
        {
            _cancel.ThrowIfCancellationRequested();
            if (guard > MaxSegments)
            {
                step.Reached = false;
                step.Notes.Add("Stopped: too many steps.");
                break;
            }
            double xp = _xp.GetValueOrDefault(entity);
            int level = Level(xp);
            var row = pick(Rows(skillKey));
            if (row is null)
            {
                step.Reached = false;
                step.Notes.Add($"No usable {skillKey} action at level {level}.");
                break;
            }
            double rate = stop switch
            {
                Stop.Xp => row.XpPerHour,
                Stop.Actions => row.ActionsPerHour,
                Stop.Made m => row.Gives.GetValueOrDefault(m.ItemId),
                _ => 0,
            };
            if (!(rate > 0) || !double.IsFinite(rate))
            {
                step.Reached = false;
                step.Notes.Add($"{row.Name} makes no progress at level {level}.");
                break;
            }
            double hours = (target - done) / rate;
            bool levelUp = false;
            if (level < LevelCap && row.XpPerHour > 0)
            {
                double toNext = (ExperienceTable.XpForLevel(level + 1) - xp) / row.XpPerHour;
                if (toNext < hours)
                {
                    hours = Math.Max(0, toNext);
                    levelUp = true;
                }
            }
            done += rate * hours;
            double newXp = xp + row.XpPerHour * hours;
            if (levelUp) newXp = Math.Max(newXp, ExperienceTable.XpForLevel(level + 1));
            _xp[entity] = newXp;
            Apply(step, row, hours);
            AddSegment(step, new PlanSegment(skillKey, row.RowId, row.Name, level, Level(newXp), row.XpPerHour, hours, row.ActionsPerHour * hours));
        }
        double endXp = _xp.GetValueOrDefault(entity);
        if (endXp != startXp) AddSkill(step, entity, startXp, endXp);
    }

    /// <summary>Items gained and spent over <paramref name="hours"/> of a row, through the bank.</summary>
    private void Apply(PlanStep step, PlanRow row, double hours)
    {
        step.Hours += hours;
        foreach (var (id, perHour) in row.Gives)
        {
            double q = perHour * hours;
            if (q <= 0) continue;
            step.Produced[id] = step.Produced.GetValueOrDefault(id) + q;
            _bank[id] = _bank.GetValueOrDefault(id) + q;
        }
        foreach (var (id, perHour) in row.Costs)
        {
            double q = perHour * hours;
            if (q <= 0) continue;
            if (_lists.Free.Contains(id))
            {
                step.Free[id] = step.Free.GetValueOrDefault(id) + q;
                continue;
            }
            step.Consumed[id] = step.Consumed.GetValueOrDefault(id) + q;
            double have = Math.Max(0, _bank.GetValueOrDefault(id));
            double take = Math.Min(have, q);
            _bank[id] = have - take;
            if (take > 0) step.FromBank[id] = step.FromBank.GetValueOrDefault(id) + take;
            if (q - take > 1e-9) step.Missing[id] = step.Missing.GetValueOrDefault(id) + (q - take);
        }
    }

    /// <summary>Adds a segment, merged into the previous one when it is the same row (levels just extend).</summary>
    private static void AddSegment(PlanStep step, PlanSegment seg)
    {
        if (step.Segments.Count > 0 && step.Segments[^1] is var last && last.Skill == seg.Skill && last.RowId == seg.RowId)
        {
            double hours = last.Hours + seg.Hours;
            double xpRate = hours > 0 ? (last.XpPerHour * last.Hours + seg.XpPerHour * seg.Hours) / hours : seg.XpPerHour;
            step.Segments[^1] = last with { ToLevel = seg.ToLevel, Hours = hours, XpPerHour = xpRate, Actions = last.Actions + seg.Actions };
        }
        else step.Segments.Add(seg);
    }

    private static void AddSkill(PlanStep step, string entity, double from, double to)
    {
        int i = step.Skills.FindIndex(s => s.Skill == entity);
        if (i < 0) step.Skills.Add(new PlanSkillChange(entity, Level(from), Level(to), to - from, from));
        else step.Skills[i] = step.Skills[i] with { ToLevel = Level(to), XpGained = step.Skills[i].XpGained + (to - from) };
    }

    // ---- goals --------------------------------------------------------------------------------------------------

    private PlanStep SolveLevel(SkillLevelGoal g)
    {
        int target = Math.Clamp(g.Target, 1, LevelCap);
        var step = new PlanStep { GoalId = g.Id, Title = $"{_rates.SkillName(g.Skill)} → level {target}", Skill = g.Skill };
        string? entity = _rates.SkillEntity(g.Skill);
        if (entity is not null && Level(_xp.GetValueOrDefault(entity)) >= target)
        {
            step.Notes.Add("Already at or above this level.");
            return step;
        }
        var chosen = g.Rows.ToHashSet(StringComparer.Ordinal);
        if (g.Method == LevelMethod.Chosen && chosen.Count == 0)
        {
            step.Reached = false;
            step.Notes.Add("No action chosen.");
            return step;
        }
        Func<PlanRow, double> score = g.Method == LevelMethod.SelfSufficient ? SelfSufficientScore : r => r.XpPerHour;
        RunSkill(step, g.Skill, new Stop.Xp(ExperienceTable.XpForLevel(target)), rows =>
            rows.Where(r => r.Unlocked && r.XpPerHour > 0 && (g.Method != LevelMethod.Chosen || chosen.Contains(r.RowId)))
                .Select(r => (Row: r, Score: score(r))).Where(x => x.Score > 0).MaxBy(x => x.Score).Row);
        return step;
    }

    /// <summary>XP per hour of total time: the row's time plus, per hour of it, the hours to get its inputs from scratch.</summary>
    /// <remarks>An input no skilling action makes rules the row out, unless the bank holds an hour of it.</remarks>
    private double SelfSufficientScore(PlanRow r)
    {
        double extra = 0;
        foreach (var (id, perHour) in r.Costs)
        {
            if (_lists.Free.Contains(id)) continue;
            if (_rates.UnitHours(id) is { } h && double.IsFinite(h)) extra += perHour * h;
            else if (_bank.GetValueOrDefault(id) < perHour) return 0;
        }
        return r.XpPerHour / (1 + extra);
    }

    private PlanStep SolveAction(ActionGoal g)
    {
        var ids = g.Rows.ToHashSet(StringComparer.Ordinal);
        var step = new PlanStep { GoalId = g.Id, Title = $"{string.Join(" / ", g.Rows)} × {g.Count:N0}", Skill = g.Skill, RowId = g.Rows.Count == 1 ? g.Rows[0] : null };
        var names = new List<string>();
        RunSkill(step, g.Skill, new Stop.Actions(Math.Max(0, g.Count)), rows =>
        {
            var mine = rows.Where(r => ids.Contains(r.RowId)).ToList();
            if (names.Count == 0) names.AddRange(mine.Select(r => r.Name));
            return mine.Where(r => r.Unlocked && r.ActionsPerHour > 0).MaxBy(r => r.ActionsPerHour);
        });
        if (names.Count == 0)
        {
            var banned = AllRows(g.Skill).Where(r => ids.Contains(r.RowId)).ToList();
            if (banned.Count > 0)
            {
                step.Reached = false;
                step.Notes.Add($"{Names(banned.Select(r => r.Name))}: uses or makes a blacklisted item — remove it from the blacklist to plan it.");
                return Retitle(step, $"{Names(banned.Select(r => r.Name))} × {g.Count:N0}");
            }
            step.Notes.Add($"Action not found in {_rates.SkillName(g.Skill)}.");
            return step;
        }
        if (!step.Reached) step.Notes.Add(names.Count == 1 ? $"{names[0]} isn't unlocked yet — add a level goal before it." : "None of these is unlocked yet — add a level goal before it.");
        string what = names.Count == 1 ? names[0] : names.Count <= 3 ? string.Join(" / ", names) : $"any of {names.Count} {_rates.SkillName(g.Skill)} actions";
        return Retitle(step, $"{what} × {g.Count:N0}");
    }

    private static PlanStep Retitle(PlanStep s, string title)
    {
        var copy = new PlanStep { GoalId = s.GoalId, Title = title, Hours = s.Hours, Reached = s.Reached, ItemId = s.ItemId, Skill = s.Skill, RowId = s.RowId, CombatSpot = s.CombatSpot, Enemy = s.Enemy, Kills = s.Kills, FightLoadout = s.FightLoadout, Source = s.Source };
        copy.Segments.AddRange(s.Segments);
        copy.Skills.AddRange(s.Skills);
        foreach (var (k, v) in s.Consumed) copy.Consumed[k] = v;
        foreach (var (k, v) in s.Produced) copy.Produced[k] = v;
        foreach (var (k, v) in s.Missing) copy.Missing[k] = v;
        foreach (var (k, v) in s.FromBank) copy.FromBank[k] = v;
        copy.Notes.AddRange(s.Notes);
        copy.Children.AddRange(s.Children);
        copy.DroppedBy.AddRange(s.DroppedBy);
        copy.Sources.AddRange(s.Sources);
        foreach (var (k, v) in s.Free) copy.Free[k] = v;
        return copy;
    }

    /// <summary>
    /// Gets an item: from the bank (when allowed), then by the calculator row that makes it fastest at the current
    /// levels, after first getting that row's inputs the same way (up to <see cref="MaxItemDepth"/> deep). Items no
    /// calculator makes (drops, shop…) go to the shopping list.
    /// </summary>
    private PlanStep SolveItem(string goalId, string itemId, double quantity, bool useBank, int depth, HashSet<string> visiting)
    {
        var step = new PlanStep { GoalId = goalId, Title = $"{_rates.ItemName(itemId)} × {Math.Ceiling(quantity - 1e-9):N0}", ItemId = itemId };
        double need = Math.Max(0, quantity);
        if (_lists.Free.Contains(itemId))
        {
            // Whitelisted: always there, as many as wanted; the bank keeps what it has.
            if (need > 1e-9) step.Free[itemId] = need;
            step.Notes.Add("Whitelisted: taken as free.");
            return step;
        }
        if (_lists.Banned.Contains(itemId))
        {
            if (useBank && Math.Min(Math.Max(0, _bank.GetValueOrDefault(itemId)), need) is var owned and > 0)
            {
                step.FromBank[itemId] = owned;
                need -= owned;
            }
            if (need <= 1e-9) return step;
            GetOutside(step, itemId, need);
            step.Reached = false;
            step.Notes.Add("Blacklisted: the planner doesn't get it — remove it from the blacklist to plan it.");
            return step;
        }
        if (useBank)
        {
            // What is owned already counts (and stays in the bank: an item goal is "have N").
            double have = Math.Max(0, _bank.GetValueOrDefault(itemId));
            double covered = Math.Min(have, need);
            if (covered > 0)
            {
                step.FromBank[itemId] = covered;
                need -= covered;
            }
        }
        if (need <= 1e-9) return step;

        bool blocked = depth >= MaxItemDepth || visiting.Contains(itemId);
        // Every way to get it: calculator rows (unlocked or not at the current levels) and enemies that drop it.
        var rows = new List<(PlanSourceOption Option, string Skill, PlanRow Row)>();
        var fights = new List<(PlanSourceOption Option, PlanCombatSource Fight)>();
        if (!blocked)
        {
            foreach (var p in _rates.Producers(itemId))
            {
                var r0 = Rows(p.Skill).FirstOrDefault(r => r.RowId == p.RowId);
                if (r0 is null) continue;
                double rate = r0.Gives.GetValueOrDefault(itemId);
                rows.Add((new PlanSourceOption($"row:{p.Skill}/{p.RowId}", r0.Name, p.Skill, rate, r0.Unlocked && rate > 0), p.Skill, r0));
            }
            foreach (var f in _rates.CombatSources(itemId, _inner, _cancel).Where(f => f.Gives.ContainsKey(itemId)))
                fights.Add((new PlanSourceOption($"enemy:{f.EnemyId}", f.Name, null, f.Gives[itemId], f.Gives[itemId] > 0), f));
            step.DroppedBy.AddRange(fights.Select(f => f.Fight.EnemyId));
            step.Sources.AddRange(rows.Select(r => r.Option).Concat(fights.Select(f => f.Option))
                .OrderByDescending(o => o.Available).ThenByDescending(o => o.PerHour));
        }

        // Your choice of source for this item (any goal step that needs it), else the fastest available.
        string? want = _sources?.GetValueOrDefault(itemId);
        if (want == BuySource && !blocked)
        {
            step.Source = BuySource;
            GetOutside(step, itemId, need);
            step.Notes.Add("Got outside the plan (your choice): on the shopping list.");
            return step;
        }
        PlanSourceOption? pick = null;
        if (want is not null && !blocked)
        {
            pick = step.Sources.FirstOrDefault(o => o.Key == want);
            if (pick is not { Available: true })
            {
                step.Notes.Add(pick is null ? "The source you chose doesn't give this any more: using the fastest."
                    : $"{pick.Name} (your choice) isn't available at your levels or gear: using the fastest.");
                pick = null;
            }
        }
        pick ??= step.Sources.Where(o => o.Available).MaxBy(o => o.PerHour);
        if (pick is not null && fights.FirstOrDefault(f => f.Option.Key == pick.Key).Fight is { } fight)
        {
            step.Source = pick.Key;
            Fight(step, fight, itemId, need);
            return step;
        }
        (string Skill, PlanRow Row)? best = pick is null ? null : rows.Where(r => r.Option.Key == pick.Key).Select(r => (r.Skill, r.Row)).FirstOrDefault();
        if (best is null)
        {
            GetOutside(step, itemId, need);
            step.Reached = false;
            step.Notes.Add(depth >= MaxItemDepth ? "Too deep: bought or gathered outside the plan."
                : visiting.Contains(itemId) ? "Made from itself: get it outside the plan."
                : fights.Count > 0
                    ? fights.All(f => f.Fight.Loadout is not null)
                        ? $"Dropped by {Names(fights.Select(f => f.Fight.Name))}, but even the best loadout you own kills none there."
                        : $"Dropped by {Names(fights.Select(f => f.Fight.Name))}, but your current combat gear "
                          + "kills none there (no ammo or runes?): find the best loadout, or fix it in the Combat sim."
                    : "No skilling action or enemy you can fight gives this: see the acquisition tree.");
            return step;
        }
        step.Source = pick!.Key;
        var (skill, row) = best.Value;
        visiting.Add(itemId);
        try
        {
            // Inputs first, for the amount the current rates need (more preservation later only leaves some over). Each
            // is set aside once planned (bank or made), so a later input's chain can't spend it (a Net's String taking
            // the String made for the Trap); they go back to the bank just before the step uses them.
            double perUnitHours = 1 / row.Gives[itemId];
            var reserved = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (input, perHour) in row.Costs)
            {
                if (_lists.Free.Contains(input)) continue;
                double q = perHour * perUnitHours * need;
                double inBank = Math.Max(0, _bank.GetValueOrDefault(input));
                if (q - inBank > 1e-9)
                {
                    step.Children.Add(SolveItem(goalId, input, q - inBank, false, depth + 1, visiting));
                    inBank = Math.Max(0, _bank.GetValueOrDefault(input));
                }
                double take = Math.Min(q, inBank);
                reserved[input] = reserved.GetValueOrDefault(input) + take;
                _bank[input] = inBank - take;
            }
            foreach (var (input, q) in reserved) _bank[input] = _bank.GetValueOrDefault(input) + q;
            // The made items go to the bank (RunSkill), for the step that needed them or for later goals.
            RunSkill(step, skill, new Stop.Made(itemId, need), rows =>
                rows.FirstOrDefault(r => r.RowId == row.RowId && r.Unlocked) is { } r && r.Gives.GetValueOrDefault(itemId) > 0 ? r : null);
        }
        finally { visiting.Remove(itemId); }
        return step;
    }

    /// <summary>Fights the enemy until it has dropped <paramref name="need"/> of the item: its drops, uses and XP through the plan.</summary>
    private void Fight(PlanStep step, PlanCombatSource f, string itemId, double need)
    {
        double hours = need / f.Gives[itemId];
        step.Enemy = f.EnemyId;
        step.FightLoadout = f.Loadout;
        step.Kills += f.KillsPerHour * hours;
        Apply(step, new PlanRow("enemy:" + f.EnemyId, f.Name, true, 0, f.XpPerHour.Values.Sum(), f.KillsPerHour, f.Gives, f.Costs), hours);
        foreach (var (skill, perHour) in f.XpPerHour)
        {
            if (perHour <= 0) continue;
            double from = _xp.GetValueOrDefault(skill);
            _xp[skill] = from + perHour * hours;
            AddSkill(step, skill, from, _xp[skill]);
        }
        step.Notes.Add(f.Loadout is null ? "Fight rates with your current gear and levels (they don't change as levels rise)."
            : "Fight rates with the best loadout you own for this enemy, at your current levels (they don't change as levels rise).");
    }

    /// <summary>
    /// An item got outside the plan (shopping list): it is in the bank afterwards, so the step that needed it takes it
    /// from there instead of counting it missing a second time.
    /// </summary>
    private void GetOutside(PlanStep step, string itemId, double q)
    {
        step.Missing[itemId] = step.Missing.GetValueOrDefault(itemId) + q;
        _bank[itemId] = Math.Max(0, _bank.GetValueOrDefault(itemId)) + q;
    }

    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return string.Join(", ", list.Take(3)) + (list.Count > 3 ? "…" : "");
    }

    private PlanStep SolveCombat(CombatLevelGoal g)
    {
        int target = Math.Clamp(g.Target, 1, LevelCap);
        var step = new PlanStep { GoalId = g.Id, Title = g.Label ?? $"Combat → level {target}" };
        if (g.Skills.Count == 0)
        {
            step.Reached = false;
            step.Notes.Add("No combat skill chosen.");
            return step;
        }
        var start = _xp.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var rates = g.XpPerHour;
        int refreshAt = -1;
        double goalXp = ExperienceTable.XpForLevel(target);
        for (int guard = 0; guard < MaxSegments; guard++)
        {
            _cancel.ThrowIfCancellationRequested();
            var behind = g.Skills.Where(s => _xp.GetValueOrDefault(s) < goalXp).ToList();
            if (behind.Count == 0) break;
            int lowest = behind.Min(s => Level(_xp.GetValueOrDefault(s)));
            if (g.XpPerHour is null && (rates is null || lowest >= refreshAt))
            {
                var spot = _rates.CombatXpPerHour(g.Skills, _xp, _inner, _cancel);
                rates = spot?.XpPerHour;
                step.CombatSpot = spot?.Key ?? step.CombatSpot;
                refreshAt = lowest + CombatRefreshLevels;
                if (rates is null)
                {
                    step.Reached = false;
                    step.Notes.Add("No training spot found for these skills.");
                    break;
                }
            }
            // Next stop: the first level boundary among the skills still training (or their goal).
            double hours = double.PositiveInfinity;
            foreach (var s in behind)
            {
                double r = rates!.GetValueOrDefault(s);
                if (r <= 0) continue;
                double xp = _xp.GetValueOrDefault(s);
                double next = Math.Min(goalXp, ExperienceTable.XpForLevel(Math.Min(LevelCap, Level(xp) + 1)));
                if (next <= xp) next = goalXp;
                hours = Math.Min(hours, (next - xp) / r);
            }
            if (double.IsInfinity(hours))
            {
                step.Reached = false;
                step.Notes.Add($"The training spot gives no XP to {string.Join(", ", behind)}.");
                break;
            }
            foreach (var (s, r) in rates!)
            {
                double xp = _xp.GetValueOrDefault(s) + r * hours;
                // Land exactly on boundaries so rounding never leaves a sliver to the next one.
                if (behind.Contains(s))
                {
                    double next = ExperienceTable.XpForLevel(Math.Min(LevelCap, Level(_xp.GetValueOrDefault(s)) + 1));
                    if (Math.Abs(xp - next) < 1e-6 * Math.Max(1, next)) xp = Math.Max(xp, next);
                    if (Math.Abs(xp - goalXp) < 1e-6 * Math.Max(1, goalXp)) xp = Math.Max(xp, goalXp);
                }
                _xp[s] = xp;
            }
            step.Hours += hours;
        }
        foreach (var (s, xp) in _xp)
            if (xp != start.GetValueOrDefault(s)) AddSkill(step, s, start.GetValueOrDefault(s), xp);
        if (g.XpPerHour is not null) step.Notes.Add("Rates from the training spot as computed (they don't change as levels rise).");
        return step;
    }
}
