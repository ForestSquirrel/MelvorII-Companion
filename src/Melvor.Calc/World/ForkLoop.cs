using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// Settings of a forked run (EVENT_WORLD_MODEL §4.6–4.7). <see cref="Watch"/>: items whose drops matter to a decision (the
/// goal's item always does); their expected flows are taken out of the rows and they arrive as forks instead. A branch
/// whose probability falls below <see cref="Epsilon"/>, or that is <see cref="MaxDepth"/> forks deep, or any branch once
/// <see cref="MaxNodes"/> nodes are made, stops forking: it is <em>folded</em> and runs on with the drops back in its
/// expected flows.
/// </summary>
public sealed record ForkOptions
{
    public IReadOnlySet<string> Watch { get; init; } = ImmutableHashSet<string>.Empty;
    /// <summary>Fork deaths in offline gaps (the activity stops until the player is back; online it restarts at once, no fork).</summary>
    public bool Deaths { get; init; } = true;
    public double Epsilon { get; init; } = 1e-3;
    public int MaxDepth { get; init; } = 12;
    public int MaxNodes { get; init; } = 5_000;
}

/// <summary>A stochastic event a branch took: when (run hours), what, and the fork probability of that edge.</summary>
public sealed record StochasticFire(double Hours, WorldEvent Event, double Probability);

/// <summary>
/// A leaf of the branch tree: its probability, its run (stretches and events from the start), its completion time as a
/// distribution (the run's hours; the variance of the stochastic arrival times along the way), the forks it took, and
/// whether it was folded.
/// </summary>
public sealed record BranchLeaf(double Probability, WorldRun Run, TimeDist Time, IReadOnlyList<StochasticFire> Path, bool Folded);

/// <summary>
/// The branch tree of a forked run, as its leaves. <see cref="Time"/>: the completion time over the leaves that reach the
/// goal (law of total variance), read at the luck level from a fitted gamma (§4.8) by <see cref="HoursAt(double)"/>.
/// </summary>
public sealed record BranchTree(IReadOnlyList<BranchLeaf> Leaves, int Nodes, int Forks, int Merges)
{
    public double TotalProbability => Leaves.Sum(l => l.Probability);
    public double ReachedChance => Leaves.Where(l => l.Run.Reached).Sum(l => l.Probability);
    public double FoldedChance => Leaves.Where(l => l.Folded).Sum(l => l.Probability);
    public int MaxDepth => Leaves.Count == 0 ? 0 : Leaves.Max(l => l.Path.Count);

    /// <summary>The completion time given the goal is reached.</summary>
    public TimeDist Time => Leaves.Any(l => l.Run.Reached)
        ? TimeDist.Mix(Leaves.Where(l => l.Run.Reached).Select(l => (l.Probability, l.Time)))
        : TimeDist.Never;

    /// <summary>
    /// Hours by which the goal is reached with chance <paramref name="p"/>: infinite when the branches that reach it are
    /// less likely than that; else the conditional time's quantile at <c>p ÷ reached chance</c>.
    /// </summary>
    public double HoursAt(double p)
    {
        double reached = ReachedChance;
        if (reached < p - 1e-12) return double.PositiveInfinity;
        return Time.Quantile(Math.Min(p / reached, 1 - 1e-12));
    }

    public double HoursAt(LuckLevel level) => HoursAt(level.Quantile());

    /// <summary>The expected value of <paramref name="f"/> over the leaves.</summary>
    public double Expected(Func<BranchLeaf, double> f) => Leaves.Sum(l => l.Probability * f(l));
}

/// <summary>
/// The event loop with stochastic forks (EVENT_WORLD_MODEL Phase 5c, §4.6): at every step, the forkable stochastic events
/// of the running activity (watched drops, the goal's item, deaths) compete with the next deterministic event; one branch
/// per stochastic event that comes first (at its expected arrival time given it beats the deterministic one), one where
/// none does. Branches are expanded in time order; branches in the same state at the same time merge (transposition).
/// Every other stochastic outcome stays an expected flow.
/// </summary>
public static class ForkLoop
{
    private sealed class Node(EventLoop.Runner runner, double probability, double variance, ImmutableList<StochasticFire> path, bool folded)
    {
        public EventLoop.Runner R { get; } = runner;
        public double P { get; set; } = probability;
        public double Var { get; } = variance;
        public ImmutableList<StochasticFire> Path { get; } = path;
        public bool Folded { get; set; } = folded;
        public string Key { get; set; } = "";
        /// <summary>A death drawn from the death-time distribution, due at this run hour (null: none scheduled).</summary>
        public double? DeathAt { get; set; }
        /// <summary>The gap whose death was already forked (<see cref="EventLoop.Runner.GapIndex"/>), -1: none.</summary>
        public int DeathGap { get; set; } = -1;
    }

    /// <summary>Equal-probability slices a gap's death time is forked into.</summary>
    private const int DeathSlices = 4;

    public static BranchTree Run(WorldSnapshot start, IWorldRates rates, IWorldOdds odds, string skillKey, WorldGoal goal, IActivityPolicy policy,
        LoopOptions? options = null, ForkOptions? fork = null)
    {
        var fo = fork ?? new ForkOptions();
        var forked = new HashSet<string>(fo.Watch, StringComparer.Ordinal);
        if (goal is WorldGoal.Made m) forked.Add(m.Item);
        var split = new ForkedRates(rates, forked);
        var root = new EventLoop.Runner(start, split, skillKey, goal, policy, options ?? new LoopOptions());

        var leaves = new List<BranchLeaf>();
        var queue = new PriorityQueue<Node, (double, long)>();
        var pending = new Dictionary<string, Node>(StringComparer.Ordinal);
        long seq = 0;
        int nodes = 0, forks = 0, merges = 0;

        void Push(Node n)
        {
            // Folded branches never meet unfolded ones: their rates differ.
            n.Key = (n.Folded ? "F|" : "U|") + n.DeathAt?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + n.DeathGap + "|" + n.R.StateKey();
            if (pending.TryGetValue(n.Key, out var same))
            {
                same.P += n.P;
                merges++;
                return;
            }
            pending[n.Key] = n;
            queue.Enqueue(n, (n.R.T, seq++));
        }

        void Fold(Node n)
        {
            if (n.Folded) return;
            n.Folded = true;
            n.R.StochasticPending = null;
            n.R.Rates = rates;
            n.R.Refresh();
        }

        // The stochastic events that can come now, with their rates per hour.
        List<(WorldEvent Event, double Rate, double Quantity)> Forkable(EventLoop.Runner r)
        {
            var list = new List<(WorldEvent, double, double)>();
            if (r.Row is not { } row) return list;
            var o = odds.Odds(r.S, skillKey, row);
            foreach (var (item, perHour) in (split.Removed(row) ?? new Dictionary<string, double>()).OrderBy(kv => kv.Key, StringComparer.Ordinal))
                if (o.DropRate(item, perHour) is var lambda and > 0)
                    list.Add((new RareDrop(item, o.Quantity(item)), lambda, o.Quantity(item)));
            // Online a death only restarts the activity at once (no decision changes); in a gap it stops it until the return.
            if (fo.Deaths && !r.Online && o.DeathTime is null && o.DeathsPerHour > 0 && r.Entity is { } e)
                list.Add((new Died(e), o.DeathsPerHour, 0));
            return list;
        }

        root.StochasticPending = r => Forkable(r).Count > 0;
        Push(new Node(root, 1, 0, [], false));

        while (queue.TryDequeue(out var n, out _))
        {
            pending.Remove(n.Key);
            nodes++;
            var r = n.R;
            if (!n.Folded && (n.P < fo.Epsilon || n.Path.Count >= fo.MaxDepth || nodes + queue.Count >= fo.MaxNodes)) Fold(n);
            while (true)
            {
                var step = r.Prepare();
                if (step is null)
                {
                    leaves.Add(Leaf(n, rates, odds, skillKey, goal, forked));
                    break;
                }
                // A scheduled death is moot once the activity stops or the player is back.
                if (n.DeathAt is not null && (!step.Running || r.Online)) n.DeathAt = null;
                // Going into a gap with an activity whose deaths wear health down: fork once on when the death comes.
                if (!n.Folded && fo.Deaths && step.Running && !r.Online && n.DeathGap != r.GapIndex && n.DeathAt is null && r.Row is { } running
                    && odds.Odds(r.S, skillKey, running).DeathTime is { } deathTime)
                {
                    n.DeathGap = r.GapIndex;
                    double died = deathTime.Cdf(r.GapRunsUntil - r.T);
                    if (died > 0)
                    {
                        forks++;
                        for (int j = 0; j < DeathSlices; j++)
                        {
                            double lo = Q(deathTime, died * j / DeathSlices), hi = Q(deathTime, died * (j + 1) / DeathSlices);
                            double at = r.T + Q(deathTime, died * (j + 0.5) / DeathSlices);
                            var child = new Node(r.Clone(), n.P * died / DeathSlices, n.Var + (hi - lo) * (hi - lo) / 12,
                                n.Path.Add(new StochasticFire(at, new Died(r.Entity!), died / DeathSlices)), false) { DeathAt = at, DeathGap = n.DeathGap };
                            Push(child);
                        }
                        n.P *= 1 - died;
                        if (!(n.P > 0)) break;
                    }
                }
                bool deathFirst = n.DeathAt is { } due && due <= r.T + step.Dt;
                double window = deathFirst ? Math.Max(0, n.DeathAt!.Value - r.T) : step.Dt;
                var can = n.Folded || !step.Running ? [] : Forkable(r);
                if (can.Count == 0)
                {
                    if (deathFirst)
                    {
                        r.AdvanceBy(window, true);
                        Fire(r, new Died(r.Entity!), 0, goal);
                        n.DeathAt = null;
                        continue;
                    }
                    if (double.IsPositiveInfinity(step.Dt))
                    {
                        // Nothing can come any more: the run is stuck where it is.
                        Fold(n);
                        continue;
                    }
                    r.Apply(step);
                    continue;
                }

                forks++;
                var f = Competing.Before(can.Select(c => c.Rate).ToList(), window);
                for (int i = 0; i < can.Count; i++)
                {
                    if (!(f.Each[i] > 0)) continue;
                    var child = r.Clone();
                    child.AdvanceBy(f.ArrivalHours, true);
                    var (ev, _, qty) = can[i];
                    Fire(child, ev, qty, goal);
                    Push(new Node(child, n.P * f.Each[i], n.Var + f.ArrivalVariance,
                        n.Path.Add(new StochasticFire(child.T, ev, f.Each[i])), false) { DeathAt = n.DeathAt, DeathGap = n.DeathGap });
                }
                if (f.None > 0)
                {
                    if (deathFirst)
                    {
                        r.AdvanceBy(window, true);
                        Fire(r, new Died(r.Entity!), 0, goal);
                        n.DeathAt = null;
                    }
                    else r.Apply(step);
                    n.P *= f.None;
                    Push(n);
                }
                break;
            }
        }
        return new BranchTree(leaves, nodes, forks, merges);
    }

    /// <summary>The death time's quantile, clamped inside (0, 1).</summary>
    private static double Q(TimeDist d, double p) => p <= 0 ? 0 : d.Quantile(Math.Min(p, 1 - 1e-12));

    /// <summary>A stochastic event's handler: a drop goes into the bank (and the goal's count); a death stops the activity.</summary>
    private static void Fire(EventLoop.Runner r, WorldEvent ev, double qty, WorldGoal goal)
    {
        switch (ev)
        {
            case RareDrop d:
            {
                var had = r.S.Bank.TryGetValue(d.Item, out var fl) ? fl : Flow.Zero;
                var after = r.S with { Bank = r.S.Bank.SetItem(d.Item, had with { Value = had.Value + qty }) };
                double progress = goal is WorldGoal.Made m && m.Item == d.Item ? qty : 0;
                r.Inject(ev, after, progress, false, ImmutableHashSet.Create(WorldInput.Bank));
                break;
            }
            case Died:
                r.Inject(ev, r.S, 0, true, ImmutableHashSet<WorldInput>.Empty);
                break;
        }
    }

    /// <summary>
    /// A finished branch as a leaf. A folded branch that made the goal's item from expected flows gets the Erlang variance of
    /// the drops it still needed when it folded (its mean is already the expected time).
    /// </summary>
    private static BranchLeaf Leaf(Node n, IWorldRates rates, IWorldOdds odds, string skillKey, WorldGoal goal, HashSet<string> forked)
    {
        var run = n.R.Result();
        double var = n.Var;
        if (n.Folded && goal is WorldGoal.Made m && forked.Contains(m.Item) && run.Reached)
        {
            double atFold = n.Path.Count > 0 ? n.Path[^1].Hours : 0;
            // Drops of the goal's item the leaf counted after folding, at the rate it ran at.
            foreach (var s in run.Stretches.Where(s => s.To > atFold && s.Running && s.Gives.TryGetValue(m.Item, out var q) && q > 0))
            {
                double q = s.Gives[m.Item];
                double hours = s.Hours;
                if (hours <= 0) continue;
                var row = rates.Rows(run.End, skillKey).FirstOrDefault(x => x.RowId == s.RowId && x.Variant == s.Variant);
                double qty = row is null ? 1 : odds.Odds(run.End, skillKey, row).Quantity(m.Item);
                double lambda = q / qty / hours;
                if (lambda > 0) var += (q / qty) / (lambda * lambda);
            }
        }
        return new BranchLeaf(n.P, run, new TimeDist(run.Hours, var), n.Path, n.Folded);
    }

    /// <summary>
    /// The rates with forked items taken out of each row's flows (they arrive as forks); <see cref="Removed"/> gives what a
    /// row had of them per hour.
    /// </summary>
    private sealed class ForkedRates(IWorldRates inner, IReadOnlySet<string> forked) : IWorldRates
    {
        private readonly ConditionalWeakTable<PlanRow, IReadOnlyDictionary<string, double>> _removed = new();

        public string? SkillEntity(string skillKey) => inner.SkillEntity(skillKey);
        public int TechniqueCap(string techniqueId) => inner.TechniqueCap(techniqueId);
        public string? SkillKey(string entity) => inner.SkillKey(entity);
        public IReadOnlyList<PlanFood> Foods() => inner.Foods();
        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot world) => inner.Recipes(itemId, world);

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey) => inner.Rows(world, skillKey).Select(Strip).ToList();

        private PlanRow Strip(PlanRow row)
        {
            if (forked.Count == 0 || !row.Gives.Keys.Any(forked.Contains)) return row;
            var removed = row.Gives.Where(kv => forked.Contains(kv.Key) && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            var stripped = row with { Gives = row.Gives.Where(kv => !forked.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal) };
            _removed.AddOrUpdate(stripped, removed);
            return stripped;
        }

        public IReadOnlyDictionary<string, double>? Removed(PlanRow row) => _removed.TryGetValue(row, out var r) ? r : null;
    }
}
