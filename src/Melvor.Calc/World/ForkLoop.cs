// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using System.Diagnostics;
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
    /// <summary>For one-off unlocks, put later copies back in the expected flows after the first drop.</summary>
    public bool WatchOnce { get; init; }
    /// <summary>Fork deaths in offline gaps (the activity stops until the player is back; online it restarts at once, no fork).</summary>
    public bool Deaths { get; init; } = true;
    public double Epsilon { get; init; } = 1e-3;
    public int MaxDepth { get; init; } = 12;
    public int MaxNodes { get; init; } = 5_000;
    /// <summary>Maximum samples for a loot wait. The same sample follows subsequent supply fights.</summary>
    public int CombatSamples { get; init; } = 256;
    /// <summary>Discard the forecast at the first capped sample when the caller can use only a complete distribution.</summary>
    public bool StopOnLootLimit { get; init; }
    /// <summary>For independent supply draws, keep all outcomes but only the requested percentile's timeline.</summary>
    public LuckLevel? SupplyExample { get; init; }
    /// <summary>Raise only for thread-safe supply rates and lanes. Sample indices always determine draw order.</summary>
    public int SupplyWorkers { get; init; } = 1;
    /// <summary>Whole journal routes. Each includes its own supply waits.</summary>
    public int HuntingSamples { get; init; } = 128;
    // The parent forecast has already drawn one sample per route. Reuse
    // its sample index for supply waits instead of multiplying the paths.
    internal LootRolls? SupplyRolls { get; init; }
    public CancellationToken Cancellation { get; init; }

    /// <summary>Items an unlocked activity can drop that would pay the last outstanding unit of an upgrade.</summary>
    public static IReadOnlySet<string> UpgradeDrops(WorldSnapshot world, IReadOnlyList<PlanRow> rows, IReadOnlyList<Upgrade> upgrades)
    {
        var produced = rows.Where(r => r.Unlocked).SelectMany(r => r.Gives)
            .Where(p => p.Value > 0).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var watch = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in upgrades)
        {
            if (u.Currencies.Any(p => p.Value > world.Currencies.GetValueOrDefault(p.Key).Value + 1e-9)) continue;
            var missing = u.Items.Where(p => p.Value > world.Bank.GetValueOrDefault(p.Key).Value + 1e-9).Take(2).ToList();
            if (missing is [var cost] && cost.Value - world.Bank.GetValueOrDefault(cost.Key).Value <= 1 + 1e-9 && produced.Contains(cost.Key))
                watch.Add(cost.Key);
        }
        return watch;
    }
}

/// <summary>A stochastic event a branch took: when (run hours), what, and the fork probability of that edge.</summary>
public sealed record StochasticFire(double Hours, WorldEvent Event, double Probability)
{
    /// <summary>This event's contribution to the uncertainty in completion time, in hours squared.</summary>
    internal double TimeVariance { get; init; }
}

/// <summary>
/// A leaf of the branch tree: its probability, its run (stretches and events from the start), its completion time as a
/// distribution (the run's hours; the variance of the stochastic arrival times along the way), the forks it took, and
/// whether it was folded.
/// </summary>
public sealed record BranchLeaf(double Probability, WorldRun Run, TimeDist Time, IReadOnlyList<StochasticFire> Path, bool Folded)
{
    public IReadOnlyList<ForkDecision> Decisions { get; init; } = [];
    internal int LootSamples { get; init; }
    internal bool ApproximateLoot { get; init; }
}

/// <summary>
/// The branch tree of a forked run, as its leaves. <see cref="Time"/>: the completion time over the leaves that reach the
/// goal (law of total variance), read at the luck level from a fitted gamma (§4.8) by <see cref="HoursAt(double)"/>.
/// </summary>
public sealed record BranchTree(IReadOnlyList<BranchLeaf> Leaves, int Nodes, int Forks, int Merges)
{
    internal bool OutOfTime { get; init; }
    public double TotalProbability => Leaves.Sum(l => l.Probability);
    public double ReachedChance => Leaves.Where(l => l.Run.Reached).Sum(l => l.Probability);
    public double FoldedChance => Leaves.Where(l => l.Folded).Sum(l => l.Probability);
    public int MaxDepth => Leaves.Count == 0 ? 0 : Leaves.Max(l => l.Path.Count);
    public int LootSamples => Leaves.Count == 0 ? 0 : Leaves.Max(l => l.LootSamples);
    public bool ApproximateLoot => Leaves.Any(l => l.ApproximateLoot);
    internal bool SamplingStopped { get; init; }
    public bool LootIncomplete => SamplingStopped || Leaves.Any(l => l.LootSamples > 0 && RouteForecast.AtLimit(l.Run));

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
        // A gamma fit across all sample paths would smear discrete rewards, even moving a
        // percentile before the first kill. Keep these atoms and any within-path variance.
        if (LootSamples > 0)
        {
            if (LootIncomplete) return double.PositiveInfinity;
            double cumulative = 0;
            var successful = Leaves.Where(l => l.Run.Reached).OrderBy(l => l.Time.Mean).ToList();
            if (successful.All(l => l.Time.IsFixed))
            {
                foreach (var leaf in successful)
                    if ((cumulative += leaf.Probability) >= p - 1e-12) return leaf.Time.Mean;
                return double.PositiveInfinity;
            }
            double lo = 0, hi = successful.Max(l => l.Time.Quantile(1 - 1e-12));
            for (int i = 0; i < 50; i++)
            {
                double mid = (lo + hi) / 2;
                if (ChanceBy(mid) >= p - 1e-12) hi = mid;
                else lo = mid;
            }
            return hi;
        }
        return Time.Quantile(Math.Min(p / reached, 1 - 1e-12));
    }

    public double HoursAt(LuckLevel level) => HoursAt(level.Quantile());

    public double ChanceBy(double hours) => LootSamples > 0
        ? Math.Clamp(Leaves.Where(l => l.Run.Reached).Sum(l => l.Probability * l.Time.Cdf(hours)), 0, 1)
        : ReachedChance > 0 ? ReachedChance * Time.Cdf(hours) : 0;

    /// <summary>A combat timeline at the requested percentile, or a typical success when too few paths finish.</summary>
    public WorldRun? ExampleAt(LuckLevel luck)
    {
        if (LootSamples == 0) return Example;
        double at = HoursAt(luck);
        if (!double.IsFinite(at) && ReachedChance > 0) at = HoursAt(ReachedChance * 0.5);
        return Leaves.Where(l => l.Run.Reached).MinBy(l => Math.Abs(l.Run.Hours - at))?.Run
            ?? Leaves.MaxBy(l => l.Probability)?.Run;
    }

    /// <summary>A real timeline to show next to the distribution. Prefer the route until a drop or death changes it.</summary>
    public WorldRun? Example => Leaves.Where(l => l.Run.Reached).OrderBy(l => l.Path.Count).ThenByDescending(l => l.Probability)
        .FirstOrDefault()?.Run;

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
    // Two equal snapshots from competing actions must be scored separately. A pending observation
    // also belongs to its own history until the player gets to act on it.
    private readonly record struct Key(string State, List<BranchLeaf> Output, ImmutableList<DropWindow> Windows, IWorldRates Rates,
        LootRolls? Rolls, StochasticFire? PendingDeath, int DeathGap, bool Folded);

    private sealed class Node(EventLoop.Runner runner, double probability, ImmutableList<StochasticFire> path,
        List<BranchLeaf> output)
    {
        public EventLoop.Runner R { get; } = runner;
        public double P { get; set; } = probability;
        public ImmutableList<StochasticFire> Path { get; private set; } = path;
        public bool Folded { get; set; }
        public Key Key { get; set; }
        public List<BranchLeaf> Output { get; set; } = output;
        public ImmutableList<DropWindow> Windows { get; set; } = [];
        public ForkPlan? Plan { get; set; }
        public int ChoiceDepth { get; set; }
        /// <summary>A possible death. It joins the history only if the fight lasts that long.</summary>
        public StochasticFire? PendingDeath { get; set; }
        /// <summary>The gap whose death was already forked (<see cref="EventLoop.Runner.GapIndex"/>), -1: none.</summary>
        public int DeathGap { get; set; } = -1;

        public Node Branch(StochasticFire? fire = null) =>
            new(R.Clone(), P * (fire?.Probability ?? 1), fire is null ? Path : Path.Add(fire), Output)
            {
                Windows = Windows, Plan = Plan, ChoiceDepth = ChoiceDepth, DeathGap = DeathGap, PendingDeath = PendingDeath,
            };

        public void Die(double hours, WorldGoal goal)
        {
            var death = PendingDeath!;
            PendingDeath = null;
            R.AdvanceBy(hours, true);
            Path = Path.Add(death);
            Fire(R, death.Event, 0, goal);
        }
    }

    /// <summary>Equal-probability slices a gap's death time is forked into.</summary>
    private const int DeathSlices = 4;

    public static BranchTree Run(WorldSnapshot start, IWorldRates rates, IWorldOdds odds, string skillKey, WorldGoal goal, IActivityPolicy policy,
        LoopOptions? options = null, ForkOptions? fork = null) =>
        RunCore(start, rates, odds, skillKey, goal, policy, options ?? new LoopOptions(), fork ?? new ForkOptions(), null);

    /// <summary>Follow a plan, comparing continuations on each observed outcome at the next playable decision.</summary>
    public static BranchTree Optimize(WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades, string skillKey, WorldGoal goal,
        IActivityPolicy fallback, IReadOnlyList<SearchStep> steps, SearchOptions options, Func<bool>? expired = null)
    {
        string entity = rates.SkillEntity(skillKey) ?? throw new ArgumentException($"unknown skill {skillKey}", nameof(skillKey));
        var clock = Stopwatch.StartNew();
        var policy = HorizonSearch.Follow(steps, fallback.Branch(), upgrades, entity);
        var choices = options.Fork.Watch.Count == 0 ? null
            : new ForkChoices(rates, upgrades, options, expired ?? (() => clock.Elapsed >= options.Budget));
        return RunCore(start, rates, options.Odds ?? NoOdds.Instance, skillKey, goal, policy, options.Loop, options.Fork, choices);
    }

    /// <summary>
    /// Play only the responses still possible after a save. Starting the matching subtree at
    /// probability one conditions on the observed prefix. Each surviving split uses its new
    /// rates and remaining exposure, including the probability of failing to reach the goal.
    /// </summary>
    internal static BranchTree Replay(WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades, string skillKey, WorldGoal goal,
        IActivityPolicy policy, SearchOptions options, ForkObservation observed, double elapsed)
    {
        var choices = new ForkChoices(rates, upgrades, options, () => false);
        return RunCore(start, rates, options.Odds ?? NoOdds.Instance, skillKey, goal, policy, options.Loop, options.Fork,
            choices, observed, elapsed);
    }

    private static BranchTree RunCore(WorldSnapshot start, IWorldRates rates, IWorldOdds odds, string skillKey, WorldGoal goal,
        IActivityPolicy policy, LoopOptions options, ForkOptions fo, ForkChoices? choices, ForkObservation? observed = null, double elapsed = 0)
    {
        var forked = new HashSet<string>(fo.Watch, StringComparer.Ordinal);
        // An opening upgrade order rolls its supplier directly and stops as soon as
        // the item is available. A second watch would roll the same upgrade again.
        if (forked.Count > 0 && fo.WatchOnce && options.GatherUpgrades && goal is WorldGoal.Xp
            && HorizonSearch.PendingSteps(policy) is [SearchStep.Buy { IfFound: false } first, ..] steps
            && first.Upgrade.CollectItems)
        {
            forked.ExceptWith(first.Upgrade.Items.Keys);
            // Once the only scripted action is paid, the default XP policy has no
            // further equipment decisions. Other gear stays in the ordinary flows.
            // Retain every other watch when comparing choices or replaying a script.
            if (choices is null && steps.Skip(1).All(s => s is SearchStep.Default)
                && HorizonSearch.Fallback(policy) is RunnablePolicy)
                forked.Clear();
        }
        var target = goal switch { WorldGoal.Made m => m.Item, ProductGoal p => p.Item, _ => null };
        var stacks = target is null ? null : odds.StacksFor(skillKey, target);
        var equipment = stacks is null ? [] : HorizonSearch.PendingSteps(policy).OfType<SearchStep.Buy>()
            .Where(s => s.IfFound).SelectMany(s => s.Upgrade.Items.Keys).Where(id => id != target)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(id => odds.StacksFor(skillKey, id) is { } table ? new LootRolls.Gear(id, table) : null)
            .OfType<LootRolls.Gear>().ToArray();
        if (stacks is not null) forked.Remove(target!);
        else if (goal is WorldGoal.Made && WorldCombat.DropOf(skillKey) is null) forked.Add(target!);
        // For pure combat loot the underlying rows are unchanged. Reuse the same supplier
        // tables across the search and the percentile comparisons of each opening action.
        var split = forked.Count > 0 ? new ForkedRates(rates, forked) : rates;
        var root = new EventLoop.Runner(start, split, skillKey, goal, policy, options) { SharedStats = new(), Rolls = fo.SupplyRolls };

        var leaves = new List<BranchLeaf>();
        var queue = new PriorityQueue<Node, (double, long)>();
        var pending = new Dictionary<Key, Node>();
        long seq = 0;
        int nodes = 0, forks = 0, merges = 0;
        bool outOfTime = false;

        void Push(Node n)
        {
            // Equal inventories can still have different sampled stacks waiting to arrive.
            n.Key = new Key(n.R.StateKey(), n.Output, n.Windows, n.R.Rates, n.R.Rolls, n.PendingDeath, n.DeathGap, n.Folded);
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
            if (n.R.Rates != rates)
            {
                n.R.Rates = rates;
                n.R.Refresh();
            }
        }

        // The stochastic events that can come now, with their rates per hour.
        List<(WorldEvent Event, double Rate, double Quantity)> Forkable(EventLoop.Runner r)
        {
            var list = new List<(WorldEvent, double, double)>();
            if (r.Row is not { } row) return list;
            var removed = (r.Rates as ForkedRates)?.Removed(row);
            if (removed is null && (!fo.Deaths || r.Online)) return list;
            string key = row.Skill ?? skillKey;
            // A one-off upgrade needs the first paying action. Use the same
            // per-completion table as a Thieving item goal when available.
            // Offline death risk still needs the survival simulation.
            ActivityOdds? measured = null;
            ActivityOdds Measure() => measured ??= odds.Odds(r.S, key, row);
            if (removed is not null)
                foreach (var (item, perHour) in removed.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    if (fo.WatchOnce && fo.Watch.Contains(item) && row.ActionsPerHour > 0
                        && odds.StacksFor(key, item)?.Invoke(row) is { } table)
                    {
                        double quantity = table.Mean / table.Chance;
                        list.Add((new RareDrop(item, quantity), row.ActionsPerHour * table.Chance, quantity));
                    }
                    else
                    {
                        var o = Measure();
                        if (o.DropRate(item, perHour) is var lambda and > 0)
                            list.Add((new RareDrop(item, o.Quantity(item)), lambda, o.Quantity(item)));
                    }
                }
            // Online a death only restarts the activity at once (no decision changes); in a gap it stops it until the return.
            if (fo.Deaths && !r.Online && Measure() is { DeathTime: null, DeathsPerHour: > 0 } risk && r.Entity is { } e)
                list.Add((new Died(row.EnemyId is null ? e : CombatFight.Entity), risk.DeathsPerHour, 0));
            return list;
        }

        root.StochasticPending = r => Forkable(r).Count > 0;
        root.AwaitDecision = observed is { Pending.Count: > 0 };
        Push(new Node(root, 1, [], leaves) { Plan = observed?.Remaining, Windows = observed?.Pending ?? [] });

        int Room() => fo.MaxNodes - nodes - queue.Count;

        // Keep expected yields visible for pricing. Only the chosen action
        // gets a discrete reward sequence. One split per path bounds the cost.
        StackDistribution? PrepareLoot(EventLoop.Runner r)
        {
            r.CombatOdds = null;
            r.SkillingLoot = null;
            if (r.Finished || r.Row is not { } row || fo.CombatSamples < 1) return null;
            StackDistribution? drop;
            if (row.EnemyId is not null && WorldCombat.DropOf(row.Skill ?? skillKey) is { } item)
            {
                if (!(row.Gives.GetValueOrDefault(item) > 0)) return null;
                var measured = odds.Odds(r.S, row.Skill ?? skillKey, row);
                if (measured.Loot is not { } loot || loot.Item != item) return null;
                r.CombatOdds = measured;
                drop = loot;
            }
            else
            {
                var supply = r.ThievingSupply;
                var table = supply is not null ? odds.StacksFor(WorldSims.Thieving, supply) : row.Skill is null ? stacks : null;
                if (table is null || !(row.Gives.GetValueOrDefault(supply ?? target!) > 0)) return null;
                drop = table(row);
                if (drop is null) return null;
                r.SkillingLoot = drop;
                if (equipment.Length > 0 && r.Rolls?.Equipment is null)
                    r.Rolls = (r.Rolls ?? new LootRolls()) with { Equipment = equipment };
            }
            return drop;
        }

        // The only random event left in a straight supply order is this
        // sequence of stack rolls. Keep each final snapshot and time, then
        // replay the selected index with its full history for Following.
        BranchTree SupplySamples(Node seed, int count, LuckLevel luck)
        {
            seed.R.ShareSuppliers();
            var results = new BranchLeaf[count];
            BranchLeaf Draw(int index, bool report)
            {
                var sample = seed.Branch();
                sample.P = 1.0 / count;
                sample.R.Rolls = (seed.R.Rolls ?? new LootRolls()) with { Sample = index, Count = count };
                sample.R.RunSample(report, runner => PrepareLoot(runner), fo.Cancellation);
                return Leaf(sample, rates, odds, skillKey, goal, forked);
            }

            bool Evaluate(int i)
            {
                results[i] = Draw(i, false);
                return !fo.StopOnLootLimit || !RouteForecast.AtLimit(results[i].Run);
            }
            // Check one draw before scheduling more. If even the first one
            // hits the guard, there is no percentile to report.
            if (!Evaluate(0)) return new BranchTree([], nodes + 1, forks, merges) { SamplingStopped = true };
            if (fo.SupplyWorkers > 1)
            {
                var parallel = new ParallelOptions { CancellationToken = fo.Cancellation, MaxDegreeOfParallelism = fo.SupplyWorkers };
                var finished = Parallel.For(1, count, parallel, (i, state) =>
                {
                    if (!Evaluate(i)) state.Stop();
                });
                if (!finished.IsCompleted)
                    return new BranchTree([], nodes + results.Count(x => x is not null), forks, merges) { SamplingStopped = true };
            }
            else
                for (int i = 1; i < count; i++)
                    if (!Evaluate(i)) return new BranchTree([], nodes + i + 1, forks, merges) { SamplingStopped = true };
            var tree = new BranchTree(results, nodes + count, forks, merges);
            var example = tree.ExampleAt(luck);
            int selected = Array.FindIndex(results, l => ReferenceEquals(l.Run, example));
            results[selected] = Draw(selected, true);
            return tree;
        }

        BranchTree? samples = null;
        bool StartLoot(Node n)
        {
            var r = n.R;
            if (PrepareLoot(r) is not { } drop) return false;
            if ((drop.Certain && equipment.Length == 0) || r.Rolls is { Sample: >= 0 })
            {
                r.Rolls ??= new LootRolls();
                return false;
            }
            int count = Math.Min(Room(), (int)Math.Ceiling(fo.CombatSamples * n.P));
            if (n.Folded || count < 2)
            {
                // No room to split this path. One actual roll sequence still pays only whole
                // stacks, even on a low-probability skilling branch with no other forks left.
                r.Rolls = (r.Rolls ?? new LootRolls()) with { Sample = 0, Approximate = true };
                return false;
            }
            forks++;
            if (fo.SupplyExample is { } luck && choices is null && forked.Count == 0 && options.Away.Count == 0 &&
                n.P == 1 && n.Path.Count == 0 && Room() > count && 1.0 / count >= fo.Epsilon &&
                // A fixed-time search selects by progress, not completion time.
                !options.FitSuppliesToHorizon && stacks is null && goal is ProductGoal or WorldGoal.Actions or WorldGoal.Xp)
            {
                samples = SupplySamples(n, count, luck);
                return true;
            }
            for (int i = 0; i < count; ++i)
            {
                var sample = n.Branch();
                sample.P = n.P / count;
                sample.R.Rolls = (r.Rolls ?? new LootRolls()) with { Sample = i, Count = count };
                Push(sample);
            }
            return true;
        }

        bool Watching(Node n) => n.Plan is { } plan ? plan.Choices.Count > 0 : choices?.CanChoose(n.ChoiceDepth) == true;

        void Decide(Node n, Choice c)
        {
            var r = n.R;
            IActivityPolicy? continuation = null;
            if (choices is not null && n.Plan is { } plan)
            {
                var match = plan.Match(n.Windows, c.Cause.Any(e => e is SessionStarts), elapsed);
                n.Plan = plan.After(match);
                if (match is not null)
                {
                    var trial = choices.Replay(r, c, n.Output, n.Windows, match);
                    n.Output = trial.Leaves;
                    continuation = choices.Follow(trial, r);
                }
            }
            else if (choices is not null && !n.Folded && n.P >= fo.Epsilon && Room() > 0 && choices.CanChoose(n.ChoiceDepth))
            {
                var trials = choices.Expand(r, c, n.Output, n.Windows, Room());
                n.Output = trials[0].Leaves;
                n.ChoiceDepth++;
                n.Windows = [];
                foreach (var trial in trials.Skip(1))
                {
                    var alternative = n.Branch();
                    alternative.Output = trial.Leaves;
                    alternative.R.Resume(choices.Follow(trial, r));
                    Push(alternative);
                }
            }
            n.Windows = [];
            r.Resume(continuation);
        }

        while (queue.TryDequeue(out var n, out _))
        {
            pending.Remove(n.Key);
            nodes++;
            var r = n.R;
            while (true)
            {
                fo.Cancellation.ThrowIfCancellationRequested();
                if (r.Decision is { } choice) Decide(n, choice);
                // Finish already admitted branches with expected flows when the budget expires.
                // Their probability is preserved, but this partial estimate cannot win the search.
                outOfTime |= choices?.Expired == true;
                if (!n.Folded && (outOfTime || n.P < fo.Epsilon || n.Path.Count >= fo.MaxDepth || Room() <= 0)) Fold(n);
                if (StartLoot(n))
                {
                    if (samples is not null) return samples;
                    break;
                }
                var step = r.Prepare();
                if (step is null)
                {
                    var leaf = Leaf(n, rates, odds, skillKey, goal, forked);
                    // A capped draw cannot count as a miss, or be dropped from the
                    // denominator. With no choices to compare, report no distribution.
                    if (fo.StopOnLootLimit && choices is null && leaf.LootSamples > 0 && RouteForecast.AtLimit(leaf.Run))
                        return new BranchTree([], nodes, forks, merges) { SamplingStopped = true };
                    n.Output.Add(leaf);
                    break;
                }
                // A scheduled death is moot once the activity stops or the player is back.
                if (!step.Running || r.Online) n.PendingDeath = null;
                // Going into a gap with an activity whose deaths wear health down: fork once on when the death comes.
                if (!n.Folded && fo.Deaths && step.Running && !r.Online && n.DeathGap != r.GapIndex && n.PendingDeath is null && r.Row is { } running
                    && odds.Odds(r.S, running.Skill ?? skillKey, running).DeathTime is { } deathTime)
                {
                    n.DeathGap = r.GapIndex;
                    double exposure = r.GapRunsUntil - r.T;
                    if (step.Batch.Count == 0 || step.Batch.Any(e => e is GoalReached))
                        exposure = Math.Min(exposure, step.Dt);
                    double died = deathTime.Cdf(exposure);
                    if (died > 0)
                    {
                        int slices = deathTime.IsFixed ? 1 : DeathSlices;
                        if (Room() < slices) { Fold(n); continue; }
                        forks++;
                        for (int j = 0; j < slices; j++)
                        {
                            double lo = Q(deathTime, died * j / slices), hi = Q(deathTime, died * (j + 1) / slices);
                            double at = r.T + Q(deathTime, died * (j + 0.5) / slices);
                            var child = n.Branch();
                            child.P *= died / slices;
                            var ev = new Died(running.EnemyId is null ? r.Entity! : CombatFight.Entity);
                            child.PendingDeath = new StochasticFire(at, ev, died / slices)
                                { TimeVariance = deathTime.IsFixed ? 0 : (hi - lo) * (hi - lo) / 12 };
                            Push(child);
                        }
                        n.P *= 1 - died;
                        if (!(n.P > 0)) break;
                    }
                }
                bool deathFirst = n.PendingDeath is { } due && due.Hours <= r.T + step.Dt;
                double window = deathFirst ? Math.Max(0, n.PendingDeath!.Hours - r.T) : step.Dt;
                var can = n.Folded || !step.Running || window <= 0 ? [] : Forkable(r);
                if (can.Count == 0)
                {
                    if (deathFirst)
                    {
                        n.Die(window, goal);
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

                var f = Competing.Before(can.Select(c => c.Rate).ToList(), window);
                // Reserve all siblings before splitting. A partial split loses probability.
                if (Room() < f.Each.Count(p => p > 0) + (f.None > 0 ? 1 : 0)) { Fold(n); continue; }
                forks++;
                DropWindow? observation = null;
                if (r.Row is { } row && Watching(n))
                {
                    var items = can.Select(x => x.Event).OfType<RareDrop>().Select(d => d.Item).Where(fo.Watch.Contains).ToList();
                    if (items.Count > 0) observation = new DropWindow(r.T, r.T + window, row.RowId, row.Name, row.Variant, items, null);
                }
                for (int i = 0; i < can.Count; i++)
                {
                    if (!(f.Each[i] > 0)) continue;
                    var (ev, _, qty) = can[i];
                    var child = n.Branch(new StochasticFire(r.T + f.ArrivalHours, ev, f.Each[i]) { TimeVariance = f.ArrivalVariance });
                    child.R.AdvanceBy(f.ArrivalHours, true);
                    if (ev is RareDrop d && fo.Watch.Contains(d.Item))
                    {
                        if (fo.WatchOnce && !(goal is WorldGoal.Made made && made.Item == d.Item))
                            child.R.Rates = ((ForkedRates)child.R.Rates).Without(d.Item);
                        if (observation is not null)
                        {
                            child.Windows = child.Windows.Add(observation with { Dropped = d.Item });
                            child.R.AwaitDecision = true;
                        }
                    }
                    Fire(child.R, ev, qty, goal);
                    Push(child);
                }
                if (f.None > 0)
                {
                    if (observation is not null)
                    {
                        n.Windows = n.Windows.Add(observation);
                        r.AwaitDecision = true;
                    }
                    if (deathFirst) n.Die(window, goal);
                    else r.Apply(step);
                    n.P *= f.None;
                    Push(n);
                }
                break;
            }
        }
        choices?.Resolve();
        return new BranchTree(leaves, nodes, forks, merges) { OutOfTime = outOfTime };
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
        var path = goal is WorldGoal.Xp ? n.Path.ConvertAll(f => XpTiming(f, run)) : n.Path;
        double var = path.Sum(f => f.TimeVariance);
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
        return new BranchLeaf(n.P, run, new TimeDist(run.Hours, var), path, n.Folded)
        {
            LootSamples = n.R.Rolls?.Count ?? 0,
            ApproximateLoot = n.R.Rolls?.Approximate == true,
        };
    }

    // At XP rates a before the drop and b afterwards, finishing takes t + (xp - a*t)/b.
    // Thus a later drop moves the finish by (1 - a/b) times the delay. This is exact for
    // constant rates, a local estimate across level changes. A fixed return absorbs the delay.
    private static StochasticFire XpTiming(StochasticFire fire, WorldRun run)
    {
        if (fire.Event is not RareDrop) return fire;
        var before = run.Stretches.FirstOrDefault(s => s.To == fire.Hours && s.Running);
        if (before is null) return fire;
        if (!before.Online) return fire with { TimeVariance = 0 };
        var after = run.Stretches.FirstOrDefault(s => s.From >= fire.Hours && s.Running);
        if (after is null || after.Skill != before.Skill || after.XpPerHour <= 0) return fire;
        double change = 1 - before.XpPerHour / after.XpPerHour;
        return fire with { TimeVariance = change * change * fire.TimeVariance };
    }

    /// <summary>
    /// The rates with forked items taken out of each row's flows (they arrive as forks); <see cref="Removed"/> gives what a
    /// row had of them per hour.
    /// </summary>
    internal sealed class ForkedRates(IWorldRates inner, IReadOnlySet<string> forked) : IWorldRates
    {
        // Tag the flows so a copy of the row (for example one with food attached) keeps its drop rates.
        private readonly ConditionalWeakTable<IReadOnlyDictionary<string, double>, IReadOnlyDictionary<string, double>> _removed = new();

        private readonly ConditionalWeakTable<IReadOnlyList<PlanRow>, List<PlanRow>> _stripped = new();

        public ForkedRates Without(string item) => new(inner, forked.Where(id => id != item).ToHashSet(StringComparer.Ordinal));

        public IWorldRates EquipmentSources => inner;
        public IReadOnlyDictionary<string, string>? Sources => inner.Sources;
        public string? SkillEntity(string skillKey) => inner.SkillEntity(skillKey);
        public int TechniqueCap(string techniqueId) => inner.TechniqueCap(techniqueId);
        public string? SkillKey(string entity) => inner.SkillKey(entity);
        public IReadOnlyList<PlanFood> Foods() => inner.Foods();
        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot world, CombatTarget target) => inner.TaskRows(world, target);
        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot world) => inner.Recipes(itemId, world);

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
        {
            var rows = inner.Rows(world, skillKey);
            // Loot rolls are applied per kill. Keep the yield visible when pricing a supplier,
            // even if the same item is also watched on a separate skilling activity.
            return forked.Count == 0 || WorldCombat.DropOf(skillKey) is not null ? rows :
                _stripped.GetValue(rows, table => table.Select(Strip).ToList());
        }

        private PlanRow Strip(PlanRow row)
        {
            if (forked.Count == 0 || !row.Gives.Keys.Any(forked.Contains)) return row;
            var removed = row.Gives.Where(kv => forked.Contains(kv.Key) && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            var stripped = row with { Gives = row.Gives.Where(kv => !forked.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal) };
            _removed.AddOrUpdate(stripped.Gives, removed);
            return stripped;
        }

        public IReadOnlyDictionary<string, double>? Removed(PlanRow row) => _removed.TryGetValue(row.Gives, out var r) ? r : null;
    }
}
