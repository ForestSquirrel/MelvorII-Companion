using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// Empirical completion times, counting blocked or unfinished paths as infinite. The timeline is one real path
/// near the requested percentile. Only the opening assignment is known when the plan is made.
/// </summary>
public sealed record SlayerForecast(WorldRun Example, IReadOnlyList<double> Times, LuckLevel Luck, int ExampleIndex)
{
    public double ReachedChance => (double)Times.Count(double.IsFinite) / Times.Count;
    public double HoursAt(double p) => Times[Math.Clamp((int)Math.Ceiling(p * Times.Count) - 1, 0, Times.Count - 1)];
    public double Hours => HoursAt(Luck.Quantile());
    public bool Reached => double.IsFinite(Hours);
    public bool Incomplete => AtLimit(Example);
    private static bool AtLimit(WorldRun run) => run.Events.LastOrDefault()?.Event is Stuck { Why: Stuck.Limit };

    public static SlayerForecast Solve(WorldSnapshot start, IWorldRates rates, SlayerGoal goal, SearchOptions options,
        Action<string, int, int>? progress = null, CancellationToken cancel = default)
    {
        // Even when there is no replacement pool the current assignment may have a chance to double.
        var draws = options.Loop.Slayer ?? new SlayerDraws(new Dictionary<string, SlayerPool>());
        int n = Math.Max(1, draws.Pools.GetValueOrDefault(goal.Master)?.Entries.Count ?? 1);
        // Equal numbers of first draws per list entry. Avoid sampling if the known assignments suffice.
        int samples = n * (int)Math.Ceiling(128.0 / n);
        var shared = new SampleRates(start, rates, draws, goal, progress, cancel);
        WorldRun Run(int sample, IWorldRates? worker = null)
        {
            cancel.ThrowIfCancellationRequested();
            var loop = options.Loop with { Slayer = draws with { Sample = sample, Samples = samples } };
            return EventLoop.Run(start, worker ?? shared, goal.Key, goal, new RunnablePolicy(loop.IsFree), loop);
        }

        static double Time(WorldRun run) => run.Reached ? run.Hours : double.PositiveInfinity;
        var first = Run(0);
        if (AtLimit(first) || !shared.RandomProgress && !first.Events.Any(e =>
            e.Event is SlayerCompleted { Next: not null } && (!first.Reached || e.Hours < first.Hours - 1e-9)))
            return new SlayerForecast(first, [Time(first)], options.Luck, 0);

        // Keep only times. The chosen seed is replayed with the ordinary loop to recover all of its costs.
        var results = new (double Hours, int Sample)[samples];
        results[0] = (Time(first), 0);
        var pending = new List<int>();
        var stocked = first.Events.Count > 8 && first.Reached && !shared.RandomProgress && first.Stretches.All(s => s.Skill == goal.Key)
            ? new SlayerStock(start, shared, goal, options.Loop) : null;
        int done = 1;
        progress?.Invoke("confidence", done, samples);
        for (int i = 1; i < samples; i++)
        {
            if (stocked?.Hours(draws with { Sample = i, Samples = samples }, cancel) is not { } hours)
                pending.Add(i);
            else
                Finish(i, hours);
        }

        // Cooking or making ammo on thousands of assignments can dominate a long solve. Workers own
        // their local tables and event loops. Cache misses go to the same serialized gear and recipe
        // searches. The sample index fixes each outcome, regardless of completion order.
        var gate = new Lock();
        SlayerForecast? incomplete = null;
        if (pending.Count > 1 && first.Events.Count > 128 && options.Loop.Away.Count == 0 &&
            options.Loop.Lanes.Count == 0 && rates.SupplyLevels(start) is not null && Environment.ProcessorCount > 1)
        {
            var parallel = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount - 1) };
            Parallel.For(0, pending.Count, parallel, () => new SampleRates(start, shared, draws, goal, null, cancel, gate),
                (i, state, worker) =>
                {
                    if (!Evaluate(pending[i], worker)) state.Break();
                    return worker;
                }, _ => { });
        }
        else
            foreach (int i in pending)
                if (!Evaluate(i, shared)) break;

        if (incomplete is not null) return incomplete;

        bool Evaluate(int i, IWorldRates worker)
        {
            var run = Run(i, worker);
            lock (gate)
            {
                // A guard stop says nothing about the player's odds. Never count it as a failed draw.
                if (AtLimit(run))
                {
                    if (incomplete is null || i < incomplete.ExampleIndex)
                        incomplete = new SlayerForecast(run, [double.PositiveInfinity], options.Luck, i);
                    return false;
                }
                Finish(i, Time(run));
                return true;
            }
        }

        void Finish(int i, double hours)
        {
            results[i] = (hours, i);
            if (++done % 4 == 1) progress?.Invoke("confidence", done, samples);
        }

        Array.Sort(results);
        int selected = (int)Math.Ceiling(options.Luck.Quantile() * samples) - 1;
        // When the chosen percentile is out of reach, show the median successful route, if there is one.
        int index = double.IsFinite(results[selected].Hours) ? selected : results.Count(p => double.IsFinite(p.Hours)) / 2;
        int seed = results[index].Sample;
        return new SlayerForecast(seed == 0 ? first : Run(seed), results.Select(p => p.Hours).ToArray(), options.Luck, seed);
    }

    /// <summary>
    /// Gear is searched once per enemy and set of paying masters, as in the other combat goals. A draw must
    /// not re-run the optimizer for every task length or partial kill. Each run still pays for its own supplies.
    /// </summary>
    private sealed class SampleRates(WorldSnapshot start, IWorldRates rates, SlayerDraws draws, SlayerGoal goal,
        Action<string, int, int>? progress, CancellationToken cancel, Lock? gate = null) : IWorldRates
    {
        private readonly Lock _gate = gate ?? new Lock();
        private readonly Dictionary<(string Enemy, string Masters), IReadOnlyList<PlanRow>> _rows = [];
        public bool RandomProgress { get; private set; }

        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot w, CombatTarget target)
        {
            cancel.ThrowIfCancellationRequested();
            string enemy = target.Enemies.Single();
            if (draws.Pools.GetValueOrDefault(goal.Master)?.First(enemy)?.Locked == true) return [];
            string masters = string.Join("|", w.SlayerTasks.Values.Where(t => t.EnemyId == enemy && t.Progress < t.Length).Select(t => t.MasterId));
            if (_rows.TryGetValue((enemy, masters), out var cached)) return cached;
            var setup = ReferenceEquals(w, start) ? start : start with { SlayerTasks = w.SlayerTasks };
            IReadOnlyList<PlanRow> rows;
            lock (_gate) rows = rates.TaskRows(setup, target, progress, cancel);
            RandomProgress |= rows.Any(r => r.Slayer.Any(s => s.DoubleChance is > 0 and < 1));
            return _rows[(enemy, masters)] = rows;
        }

        // Supplier rows still follow XP changes. Projected combat statistics and redraws do not change a recipe.
        private readonly Dictionary<(string Item, string Levels), IReadOnlyList<PlanRecipe>> _recipes = [];
        private WorldSnapshot? _current, _supply;
        private string? _levels;
        private WorldSnapshot Supply(WorldSnapshot w)
        {
            if (!ReferenceEquals(w, _current))
            {
                _current = w;
                _supply = w with { Statistics = start.Statistics, SlayerTasks = start.SlayerTasks };
                lock (_gate) _levels = rates.SupplyLevels(w);
            }
            return _supply!;
        }

        public string? SupplyLevels(WorldSnapshot w)
        {
            Supply(w);
            return _levels;
        }

        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w)
        {
            var supply = Supply(w);
            if (_levels is null)
            {
                lock (_gate) return rates.Recipes(id, supply);
            }
            var key = (id, _levels);
            if (_recipes.TryGetValue(key, out var cached)) return cached;
            lock (_gate) return _recipes[key] = rates.Recipes(id, supply);
        }

        public string? SkillEntity(string key) { lock (_gate) return rates.SkillEntity(key); }
        public string? SkillKey(string entity) { lock (_gate) return rates.SkillKey(entity); }
        public int TechniqueCap(string id) { lock (_gate) return rates.TechniqueCap(id); }
        public IReadOnlyList<PlanFood> Foods() { lock (_gate) return rates.Foods(); }
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) { lock (_gate) return rates.Rows(Supply(w), key); }
    }
}
