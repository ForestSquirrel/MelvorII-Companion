// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Diagnostics;
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>A choice at one decision point of a searched plan: the default pick, another activity, or an upgrade bought.</summary>
public abstract record SearchStep
{
    /// <summary>What the default policy would pick.</summary>
    public sealed record Default : SearchStep;
    public sealed record Run(string RowId, string? Variant, string Name) : SearchStep;
    public sealed record Buy(Upgrade Upgrade, double DetourHours) : SearchStep
    {
        // A replay from a later save may already have some of the supplies, knowledge or task progress.
        internal Func<WorldSnapshot, Upgrade, double?>? Price { get; init; }

        // An optional equipment change paid for by a projected Thieving drop.
        // A miss must never silently turn into a detour to obtain the gear.
        internal bool IfFound { get; init; }
        // When gathering supplies or working toward a Guild rank, the
        // actual time and XP come from the activities in each rollout.
        public bool Gather { get; init; }
        internal string Label => IfFound ? Upgrade.Name + " if found" : Upgrade.Name;

        internal Buy? At(WorldSnapshot w, IUpgradeSource upgrades, string entity)
        {
            var u = upgrades.Available(w, entity).FirstOrDefault(x => x.Id == Upgrade.Id);
            if (u is null) return null;
            if (IfFound && !u.HasItems(w)) return null;
            double? hours = Price is null ? DetourHours : Price(w, u);
            return hours is { } h ? this with { Upgrade = u, DetourHours = h, Gather = u.Guild is not null || Gather && !u.HasItems(w) } : null;
        }
    }

    public static readonly SearchStep Same = new Default();
}

/// <summary>
/// Settings of a search (EVENT_WORLD_MODEL §4.8, goal mode). <see cref="Beam"/> plans are kept per decision point, up to
/// <see cref="MaxDepth"/> points deep, within <see cref="Budget"/>; <see cref="TopRows"/> activities besides the default are
/// tried. An upgrade is expanded only if its bound — the rate gain now applied to the time left, less its detour — beats
/// <see cref="MinGainHours"/>. Detours are priced with <see cref="UnitHours"/> (cached hours to obtain, computed once) and
/// <see cref="Money"/> (no rate: only gold the player has can be spent).
/// </summary>
public sealed record SearchOptions
{
    public int Beam { get; init; } = 4;
    public int MaxDepth { get; init; } = 6;
    public int TopRows { get; init; } = 2;
    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(10);
    public double MinGainHours { get; init; } = 1.0 / 60;
    /// <summary>Upgrades tried at a decision point: those with the best bounds (several sources can offer dozens).</summary>
    public int TopUpgrades { get; init; } = 3;
    public IReadOnlyDictionary<string, double?> UnitHours { get; init; } = new Dictionary<string, double?>();
    /// <summary>Do not use a time price to bypass an item that the plan must obtain explicitly.</summary>
    public bool StockedUpgradesOnly { get; init; }
    public CurrencyHours Money { get; init; } = CurrencyHours.Free;
    public LoopOptions Loop { get; init; } = new();
    /// <summary>
    /// With odds given, re-score the baseline and the finalists at <see cref="Luck"/> (§4.8).
    /// Goal mode compares times to finish. Advance mode compares progress by the end of the window
    /// when a fight supplies an ingredient.
    /// </summary>
    public IWorldOdds? Odds { get; init; }
    public LuckLevel Luck { get; init; } = World.Luck.Default;
    public ForkOptions Fork { get; init; } = new();

    private bool CanGather(Upgrade u) => Loop.GatherUpgrades && !StockedUpgradesOnly && u.CollectItems;

    // A missing root price should not hide a feasible recipe from the comparison
    // or invalidate a saved order. The rollout must still obtain every item.
    internal double? OpeningPrice(WorldSnapshot w, Upgrade u) => Price(w, u) ?? (CanGather(u) && u.HasCurrencies(w) ? 0 : null);

    internal SearchStep.Buy Buy(WorldSnapshot w, Upgrade u, double hours) => new(u, hours)
    {
        Price = OpeningPrice,
        Gather = u.Guild is not null || CanGather(u) && !u.HasItems(w),
    };

    internal double? Price(WorldSnapshot w, Upgrade u) =>
        (StockedUpgradesOnly && !u.HasItems(w)) || (Loop.GatherUpgrades && u.PayInFull && !u.HasCurrencies(w))
            ? null : Upgrades.DetourHours(w, u, UnitHours, Money) ?? (u.Guild is not null ? u.WorkHours : null);
}

/// <summary>Another first move: its time to the goal played out (NaN when it cannot be tried) and, if it does not get there, why.</summary>
public sealed record Alternative(SearchStep Step, string Name, double Hours, bool Reached, string? Reason)
{
    internal WorldRun? Run { get; init; }
    /// <summary>Probability of actually equipping the item before training ends, when gathering it.</summary>
    public double? EquipChance { get; init; }
}

/// <summary>A step of the searched plan that differs from the default: when, what, the hours it saves against not taking it.</summary>
public sealed record PlannedChoice(double Hours, SearchStep Step, string What, double SavesHours);

/// <summary>
/// The baseline uses the default policy. The chosen plan includes any accepted supply grouping,
/// along with the choices that differ from the default and the search statistics.
/// </summary>
public sealed record SearchResult(WorldRun Baseline, WorldRun Best, IReadOnlyList<SearchStep> Steps, IReadOnlyList<PlannedChoice> Choices,
    int Evaluated, int Pruned, int Transpositions, int Depth, TimeSpan Elapsed, bool OutOfTime)
{
    // A deterministic alternative can displace a sampled baseline. Both scores already
    // use the requested objective, even when only the baseline needed a forecast.
    public double SavedHours => BaselineScore == BestScore ? 0 : Math.Max(0, BaselineScore - BestScore);
    public SupplyBatchComparison? Batching { get; init; }
    /// <summary>The objective of the baseline and of the best plan (lower is better: hours in goal mode, at the luck level when re-ranked; minus hours saved in advance mode).</summary>
    public double BaselineScore { get; init; }
    public double BestScore { get; init; }
    /// <summary>The selected distribution and the decisions behind it. Best is the deterministic rollout of the opening script.</summary>
    public BranchTree? Tree { get; init; }
    internal LuckLevel SelectedLuck { get; init; } = Luck.Default;
    internal WorldRun? WindowExample { get; init; }
    public WorldRun Timeline => WindowExample ?? Tree?.ExampleAt(SelectedLuck) ?? Best;
}

/// <summary>
/// The horizon search in goal mode (EVENT_WORLD_MODEL Phase 6): a beam over decision points. Every partial plan is
/// scored by rolling it out with the default policy after its last choice (exact for a deterministic goal; cheap, since
/// rows are cached per snapshot shape and level). The root rollout is the baseline; children add one choice at the next
/// decision point: another activity, or an upgrade whose bound clears the minimum gain. Upgrades bought back to back are
/// tried in one canonical order; plans reaching the same snapshot at the same time are merged (transposition).
/// </summary>
public static class HorizonSearch
{
    // A rollout's score is fixed. Keep it with the node so comparisons and beam
    // sorting do not reprice every reference skill at the same end state.
    private sealed record Node(IReadOnlyList<SearchStep> Steps, WorldRun Run, Choice? Next, double Score,
        IReadOnlyList<double> Points, IReadOnlySet<string>? ParentOffer);

    // A small order can save wasted ingredients at a promotion. A large
    // order can keep a faster activity supplied after its rates change.
    // Compare complete routes, then keep one supply policy throughout
    // the search, sampling and Following.
    public static SearchOptions CompareSupplyOrders(WorldSnapshot start, IWorldRates rates, string skillKey,
        WorldGoal.Xp goal, IActivityPolicy policy, SearchOptions options)
    {
        var loop = options.Loop;
        if (!loop.HasSuppliers || goal.Work is not null || loop.FitSuppliesToHorizon || goal.TrainsCombat) return options;
        bool crafts = loop.WholeActions && !goal.FastestXp;
        if (!crafts && (loop.GuildProgress is null ||
            !goal.Rows(rates, start, skillKey).Any(r => r.Costs.Keys.Any(id => loop.IsFree?.Invoke(id) != true)))) return options;
        var cancel = options.Fork.Cancellation;
        cancel.ThrowIfCancellationRequested();
        var best = EventLoop.Run(start, rates, skillKey, goal, policy.Branch(), loop);
        // Even an empty bank can accumulate spare materials while training.
        if (crafts) Try(loop with { StockFirst = true });
        if (best.SupplyToRank) Try(loop with { GatherPastRank = true });
        return options with { Loop = loop };

        void Try(LoopOptions other)
        {
            cancel.ThrowIfCancellationRequested();
            var run = EventLoop.Run(start, rates, skillKey, goal, policy.Branch(),
                best.Reached ? other with { HorizonHours = best.Hours } : other);
            if (!run.Reached) return;
            if (best.Reached)
            {
                if (run.Hours >= best.Hours) return;
                int extra = run.Merged().Count - best.Merged().Count;
                if (best.Hours - run.Hours <= options.MinGainHours * Math.Max(1, extra)) return;
            }
            loop = other;
            best = run;
        }
    }

    public static SearchResult Solve(WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades, string skillKey, WorldGoal goal,
        IActivityPolicy policy, SearchOptions? options = null) =>
        Search(start, rates, upgrades, skillKey, goal, policy, options ?? new SearchOptions(), r => r.Reached ? r.Hours : double.PositiveInfinity, true);

    /// <summary>
    /// The beam search for an objective <paramref name="score"/> of a rolled-out run (lower is better). <paramref name="lucky"/>:
    /// re-rank the finalists at the luck level when odds are given (goal mode).
    /// </summary>
    internal static SearchResult Search(WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades, string skillKey, WorldGoal goal,
        IActivityPolicy policy, SearchOptions o, Func<WorldRun, double> score, bool lucky)
    {
        var clock = Stopwatch.StartNew();
        string entity = rates.SkillEntity(skillKey) ?? throw new ArgumentException($"unknown skill {skillKey}", nameof(skillKey));
        int evaluated = 0, pruned = 0, transpositions = 0, depth = 0;
        bool outOfTime = false;
        bool training = WorldCombat.IsTraining(skillKey);
        bool adaptive = lucky && o.Odds is not null && o.Fork.Watch.Count > 0 && o.MaxDepth > 0 && o.Beam > 1;
        // Reserve time to try the observed outcomes, even when pricing upgrades fills the deterministic beam.
        var beamBudget = adaptive ? o.Budget * 0.6 : o.Budget;
        bool Expired() => clock.Elapsed >= o.Budget;

        Node Eval(IReadOnlyList<SearchStep> steps, IReadOnlySet<string>? parentOffer = null)
        {
            o.Fork.Cancellation.ThrowIfCancellationRequested();
            evaluated++;
            var p = new SearchPolicy(steps, policy.Branch(), upgrades, entity, steps.Count);
            var run = EventLoop.Run(start, rates, skillKey, goal, p, o.Loop);
            return new Node(steps, run, p.Captured, score(run), p.Points, parentOffer);
        }

        var speedUp = new Dictionary<string, double>(StringComparer.Ordinal);
        static string Gear(WorldSnapshot w) => DeclaredInputs.Key(w,
            [WorldInput.ShopPurchases, WorldInput.Toolbelts, WorldInput.Worn, WorldInput.Guild, WorldInput.Astrology]);

        var root = Eval([]);
        var best = root;
        var frontier = new List<Node> { root };
        var finalists = new List<Node> { best };
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int d = 0; d < o.MaxDepth && frontier.Count > 0; d++)
        {
            var next = new List<Node>();
            foreach (var node in frontier)
            {
                if (node.Next is not { } c) continue;
                if (clock.Elapsed >= beamBudget) { outOfTime = true; break; }
                var offer = OfferOf(upgrades, c.World, entity);
                foreach (var step in Candidates(node, c, offer))
                {
                    if (clock.Elapsed >= beamBudget) { outOfTime = true; break; }
                    var child = Eval([.. node.Steps, step], offer);
                    // The same snapshot at the same time, reached another way: one is enough.
                    if (child.Next is { } cn && !seen.Add(cn.World.Hash + "|" + cn.Hours.ToString("R", System.Globalization.CultureInfo.InvariantCulture)))
                    {
                        transpositions++;
                        continue;
                    }
                    double gain = best.Score - child.Score;
                    if (gain > 1e-9 && (!training || WorthChanging(best.Run, child.Run, gain, o.MinGainHours)))
                        best = child;
                    next.Add(child);
                }
                if (outOfTime) break;
            }
            if (next.Count > 0) depth = Math.Max(depth, d + 1);
            frontier = next.OrderBy(n => n.Score).ThenBy(n => n.Steps.Count(s => s is not SearchStep.Default)).Take(o.Beam).ToList();
            finalists.AddRange(frontier);
            if (outOfTime) break;
        }

        double baselineScore = root.Score, bestScore = best.Score;
        BranchTree? tree = null;
        WorldRun? windowExample = null;
        static string Script(Node n) => string.Join("|", n.Steps.Reverse().SkipWhile(s => s is SearchStep.Default));

        // Advance mode stops at the clock, usually long before the level cap. Even a route
        // still waiting for its first drop is an outcome with a valid amount of progress.
        bool window = !lucky && !training && o.Loop.CombatSuppliers && o.Odds is not null;
        (double Score, BranchTree? Tree, WorldRun Example) ScoreWindow(Node n)
        {
            if (!n.Run.Stretches.Any(s => WorldCombat.DropOf(s.Skill) is not null)) return (n.Score, null, n.Run);
            var trials = ForkLoop.Run(start, rates, o.Odds!, skillKey, goal, Follow(n.Steps, policy.Branch(), upgrades, entity), o.Loop, o.Fork);
            if (trials.LootIncomplete)
                throw new InvalidOperationException("The combat loot forecast hit its time or event limit. Try a shorter planning window.");
            double cumulative = 0;
            foreach (var (leaf, value) in trials.Leaves.Select(l => (Leaf: l, Value: score(l.Run))).OrderBy(x => x.Value))
                if ((cumulative += leaf.Probability) >= o.Luck.Quantile() - 1e-12)
                    return (value, trials, leaf.Run);
            throw new InvalidOperationException("The combat loot forecast did not cover the requested chance.");
        }

        // Supplying an upgrade can introduce a loot roll in any skill. If the
        // finalists are deterministic, keep the beam's result even when
        // pricing candidates consumed the remaining search budget.
        bool deterministicOrders = o.Loop.GatherUpgrades && goal is WorldGoal.Xp
            && o.Fork.Watch.Count == 0 && o.Loop.Away.Count == 0 && !o.Loop.CombatSuppliers
            && !finalists.Append(best).Any(n => n.Run.Stretches.Any(s =>
                s.ForUpgrade is not null && s.Skill == WorldSims.Thieving && s.StockTarget.HasValue));
        if (lucky && !deterministicOrders && o.Odds is { } odds)
        {
            // The unmodified default policy always competes, including when the search runs out of time.
            var deterministic = best;
            tree = ForkLoop.Run(start, rates, odds, skillKey, goal, Follow([], policy.Branch(), upgrades, entity), o.Loop, o.Fork);
            baselineScore = tree.HoursAt(o.Luck);
            bestScore = baselineScore;
            best = root;
            bool revisitDefault = adaptive && tree.Forks > 0;

            IEnumerable<Node> Contenders()
            {
                if (revisitDefault) yield return root;
                yield return deterministic;
                // A drop source can be slower on expected XP alone and fall out of the beam.
                // Include the fastest productive option and the source with the highest item yield.
                if (adaptive && root.Next is { } c && o.TopRows > 0)
                {
                    double Drops(PlanRow r) => o.Fork.Watch.Sum(item => r.Gives.GetValueOrDefault(item));
                    var sources = c.Rows.Where(r => r.Unlocked && Drops(r) > 0 && GoalRate(goal, r, entity, o.Loop.IsFree) > 0
                        && (RunnablePolicy.CanRun(r, start, o.Loop.IsFree, o.Loop.WholeActions) || o.Loop.HasSuppliers)).ToList();
                    var pick = policy.Branch().Choose(c);
                    var seeds = new[] { sources.MaxBy(r => GoalRate(goal, r, entity, o.Loop.IsFree)), sources.MaxBy(Drops) };
                    foreach (var r in seeds.OfType<PlanRow>().Distinct().Take(o.TopRows))
                    {
                        if (Expired()) yield break;
                        if (r.RowId == pick?.RowId && r.Variant == pick.Variant) continue;
                        yield return Eval([new SearchStep.Run(r.RowId, r.Variant, r.Name)]);
                    }
                }
                foreach (var n in finalists.OrderBy(n => n.Score)) yield return n;
            }

            foreach (var n in Contenders().DistinctBy(Script).Where(n => revisitDefault || Script(n).Length > 0).Take(o.Beam))
            {
                if (Expired()) { outOfTime = true; break; }
                var contender = ForkLoop.Optimize(start, rates, upgrades, skillKey, goal, policy, n.Steps, o, Expired);
                if (contender.OutOfTime) { outOfTime = true; break; }
                double l = contender.HoursAt(o.Luck);
                if (l < bestScore - 1e-9) { bestScore = l; best = n; tree = contender; }
            }
            outOfTime |= Expired();
        }
        else if (window)
        {
            var deterministic = best;
            best = root;
            (baselineScore, tree, windowExample) = ScoreWindow(root);
            bestScore = baselineScore;
            // Keep the deterministic winner in contention even when the beam spent the budget.
            var candidates = finalists.OrderBy(n => n.Score).Prepend(deterministic)
                .DistinctBy(Script).Where(n => Script(n).Length > 0).Take(o.Beam);
            foreach (var n in candidates)
            {
                if (n != deterministic && Expired()) break;
                var trial = ScoreWindow(n);
                if (trial.Score >= bestScore - 1e-9) continue;
                best = n;
                (bestScore, tree, windowExample) = trial;
            }
            outOfTime |= Expired();
        }

        // Explanations: each non-default choice of the best plan (the same activity kept over consecutive decision points is
        // one), with what it saved against the plan without it.
        var choices = new List<PlannedChoice>();
        for (int i = 0; i < best.Steps.Count; i++)
        {
            var s = best.Steps[i];
            if (s is SearchStep.Default) continue;
            int end = i;
            while (s is SearchStep.Run && end + 1 < best.Steps.Count && best.Steps[end + 1] == s) end++;
            // A purchase's own decision point (its detour ending) goes with it: the steps after it move up one point.
            var without = s is SearchStep.Buy
                ? best.Steps.Where((_, j) => j != i).ToList()
                : best.Steps.Select((x, j) => j >= i && j <= end ? SearchStep.Same : x).ToList();
            var alt = Eval(without);
            string what = Describe(s) + (end > i ? $" (kept over {end - i + 1} decision points)" : "");
            double saving = alt.Score - best.Score;
            if (window)
                saving = (without.All(x => x is SearchStep.Default) ? baselineScore : ScoreWindow(alt).Score) - bestScore;
            else if (tree is { LootSamples: > 0 } && o.Odds is not null && double.IsFinite(bestScore))
            {
                double other = without.All(x => x is SearchStep.Default) ? baselineScore :
                    ForkLoop.Run(start, rates, o.Odds, skillKey, goal, Follow(without, policy.Branch(), upgrades, entity), o.Loop, o.Fork)
                        .HoursAt(o.Luck);
                saving = other - bestScore;
            }
            choices.Add(new PlannedChoice(i < best.Points.Count ? best.Points[i] : double.NaN, s, what, saving));
            i = end;
        }

        return new SearchResult(root.Run, best.Run, best.Steps, choices, evaluated, pruned, transpositions, depth, clock.Elapsed, outOfTime)
        {
            BaselineScore = baselineScore,
            BestScore = bestScore,
            Tree = tree,
            SelectedLuck = o.Luck,
            WindowExample = windowExample,
        };

        IEnumerable<SearchStep> Candidates(Node node, Choice c, IReadOnlySet<string> offer)
        {
            yield return SearchStep.Same;
            var pick = policy.Branch().Choose(c);
            double Rate(PlanRow r) => GoalRate(goal, r, entity, o.Loop.IsFree);
            foreach (var r in c.Rows.Where(r => r.Unlocked && Rate(r) > 0 && !(r.RowId == pick?.RowId && r.Variant == pick?.Variant))
                         .OrderByDescending(Rate).Take(o.TopRows))
                yield return new SearchStep.Run(r.RowId, r.Variant, r.Name);

            // Upgrades bought back to back: one canonical (id) order among those that were already on offer before the last
            // purchase (one it opened comes next whatever its id).
            string? after = c.Cause.OfType<DetourEnds>().Select(x => x.Id).LastOrDefault();
            // Time left to gain on: the rest of the plan, or of the horizon.
            double left = (double.IsFinite(o.Loop.HorizonHours) ? o.Loop.HorizonHours : node.Run.Hours) - c.Hours;
            double now = c.Rows.Where(r => r.Unlocked).Select(Rate).DefaultIfEmpty(0).Max();
            string before = Gear(c.World);
            var buys = new List<(SearchStep.Buy Step, double Bound)>();
            (SearchStep.Buy First, SearchStep.Buy Second, double Bound)? seed = null;
            bool tryPair = node == root && o.MaxDepth >= 2 && o.TopUpgrades > 0;
            foreach (var u in upgrades.Available(c.World, entity).OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                if (clock.Elapsed >= beamBudget) { outOfTime = true; break; }
                if (after is not null && string.CompareOrdinal(u.Id, after) <= 0 && node.ParentOffer?.Contains(u.Id) == true) continue;
                if (o.Price(c.World, u) is not { } detour || detour >= left) { pruned++; continue; }
                // Bound: the best rate after the upgrade, now, over all the time left, less the detour.
                var bought = Upgrades.Buy(c.World, u);
                // The speed-up an upgrade gives is worked out once per combination of modifiers and reused at later
                // decision points: levels change it little, and the rates of a new gear are the search's costliest call.
                double Bound(WorldSnapshot w, double hours)
                {
                    string key = before + " -> " + Gear(w);
                    if (!speedUp.TryGetValue(key, out double then))
                        speedUp[key] = then = goal.Choices(goal.Rows(rates, w, skillKey)).Where(r => r.Unlocked).Select(Rate).DefaultIfEmpty(0).Max() / Math.Max(now, 1e-300);
                    double xpHours = goal is WorldGoal.Xp x && now > 0
                        ? Math.Max(0, w.Xp.GetValueOrDefault(x.Skill).Value - c.World.Xp.GetValueOrDefault(x.Skill).Value) / now : 0;
                    return then > 0 && now > 0 ? left - Math.Max(0, left - xpHours) / then - hours : 0;
                }
                double alone = Bound(bought, detour);
                bool ifFound = c.Hours > 0 && detour == 0 && skillKey == WorldSims.Thieving && goal is ProductGoal product
                    && Upgrades.Verb(u.Id) == "equip" && u.Items.Any(p => p.Key != product.Item
                        && start.Bank.GetValueOrDefault(p.Key).Value < p.Value
                        && node.Run.Stretches.Any(s => s.From < c.Hours && s.Skill == skillKey && s.Gives.ContainsKey(p.Key)));
                var step = o.Buy(c.World, u, detour) with { IfFound = ifFound };
                // A purchase may pay for itself only with what it opens. At the root also price the
                // pair when both pieces help, so a short search can start with the whole chain.
                double pair = double.NegativeInfinity;
                if ((tryPair || alone <= o.MinGainHours) && upgrades.Ids(bought, entity).Any(id => !offer.Contains(id)))
                {
                    foreach (var v in upgrades.Available(bought, entity))
                    {
                        if (clock.Elapsed >= beamBudget) { outOfTime = true; break; }
                        if (offer.Contains(v.Id) || v.Id == u.Id) continue;
                        if (o.Price(bought, v) is not { } d2 || detour + d2 >= left) continue;
                        double gain = Bound(Upgrades.Buy(bought, v), detour + d2);
                        pair = Math.Max(pair, gain);
                        if (tryPair && gain > Math.Max(alone, seed?.Bound ?? o.MinGainHours))
                            seed = (step, o.Buy(bought, v, d2), gain);
                    }
                }
                if (Math.Max(alone, pair) > o.MinGainHours) buys.Add((step, Math.Max(alone, pair)));
                else pruned++;
            }
            // Evaluate the most promising linked pair before the breadth-first beam spends its
            // budget on unrelated siblings. Retain the single-step candidates for the normal search.
            if (seed is { } s && clock.Elapsed < beamBudget)
            {
                var linked = Eval([s.First, s.Second]);
                depth = 2;
                if (linked.Score < best.Score - 1e-9) best = linked;
            }
            pruned += Math.Max(0, buys.Count - o.TopUpgrades);
            foreach (var b in buys.OrderByDescending(b => b.Bound).Take(o.TopUpgrades)) yield return b.Step;
        }
    }

    public static string Describe(SearchStep step) => step switch
    {
        SearchStep.Buy { Upgrade.Guild: not null } b => $"work toward {b.Label}",
        SearchStep.Buy { Gather: true, Upgrade.IsShop: true } b => $"gather supplies and buy {b.Label} if you still need XP",
        SearchStep.Buy { Gather: true } b => $"work toward {b.Label} and equip it if you still need XP",
        SearchStep.Buy b => Upgrades.Instruction(b.Upgrade.Id, b.Label, b.DetourHours) + (b.DetourHours > 0 ? $" ({Upgrades.Duration(b.DetourHours)} detour)" : ""),
        SearchStep.Run r => $"run {r.Name}",
        _ => "default",
    };

    /// <summary>
    /// Compare fixed first moves at the same percentile as the selected route. A lucky source can
    /// have a lower mean yield but deliver the last stack sooner. Never substitute mean hours for
    /// an unreachable percentile or discard the winning tree when promoting an alternative.
    /// </summary>
    public static (SearchResult Search, IReadOnlyList<Alternative> Alternatives) CompareLoot(SearchResult search,
        IReadOnlyList<Alternative> alternatives, WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades,
        string key, WorldGoal goal, IActivityPolicy policy, SearchOptions options, string? openingRow = null)
    {
        if (options.Odds is null && openingRow is null) return (IncludeAlternatives(search, alternatives), alternatives);
        var entity = rates.SkillEntity(key)!;
        bool selected = false;
        var compared = new List<Alternative>(alternatives.Count);
        bool itemRolls = goal is ProductGoal p && options.Odds?.StacksFor(key, p.Item) is not null;
        foreach (var alt in alternatives)
        {
            options.Fork.Cancellation.ThrowIfCancellationRequested();
            if (alt.Run is not { } run) { compared.Add(alt); continue; }
            // A fixed opening still gets the selected luck level. A watch
            // can affect which action runs next even with no combat supplies.
            bool roll = itemRolls || options.Fork.Watch.Count > 0 || run.Stretches.Any(s => WorldCombat.DropOf(s.Skill) is not null
                || s.Skill == WorldSims.Thieving && s.StockTarget.HasValue);
            // A plain skilling alternative without a watch already has its exact time.
            var tree = roll && options.Odds is not null ? ForkLoop.Run(start, rates, options.Odds, key, goal,
                Follow([alt.Step], policy.Branch(), upgrades, entity), options.Loop, options.Fork) : null;
            double hours = tree?.HoursAt(options.Luck) ?? (run.Reached ? run.Hours : double.PositiveInfinity);
            bool reached = double.IsFinite(hours);
            string? why = reached ? null : tree is { LootIncomplete: true } ? "Loot forecast reached its time or event limit."
                : tree is { ReachedChance: > 0 } ? $"Only {tree.ReachedChance:P1} of paths finish."
                : alt.Reason ?? "This route cannot supply enough loot.";
            double? chance = null;
            if (alt.Step is SearchStep.Buy { Gather: true, Upgrade.Guild: null, Upgrade.IsShop: false } buy && tree is not { LootIncomplete: true })
            {
                bool Equipped(WorldRun r) => r.Events.Any(e => e.Event is ActionTaken a && a.Id == buy.Upgrade.Id);
                chance = tree is null ? Equipped(run) ? 1 : 0
                    : Math.Clamp(tree.Leaves.Where(l => Equipped(l.Run)).Sum(l => l.Probability), 0, 1);
            }
            compared.Add(alt with { Hours = hours, Reached = reached, Reason = why, EquipChance = chance });
            // Keep the exact rollout and forecast shown in the comparison. The script ends
            // at the next decision, so later choices still use the goal's normal policy.
            if (!reached) continue;
            if (openingRow is null ? hours >= search.BestScore - 1e-9
                : alt.Step is not SearchStep.Run { Variant: null } row || row.RowId != openingRow) continue;
            selected = true;
            double saved = Math.Max(0, search.BaselineScore - hours);
            search = search with
            {
                Best = run, BestScore = hours, Tree = tree, Steps = [alt.Step],
                Choices = [new PlannedChoice(0, alt.Step, Describe(alt.Step), saved)],
            };
        }
        if (openingRow is not null && !selected)
            throw new InvalidOperationException("The selected starting activity is unavailable. Clear it in Goal settings and calculate again.");
        return (search, compared);
    }

    // Keep elapsed times comparable. At near ties avoid an extra manual setup for a few
    // seconds of progress. Gathering to refill the same weapon doesn't change the setup.
    // Gain is time to goal in level mode and time saved on the references in a window.
    private static bool WorthChanging(WorldRun current, WorldRun other, double gain, double margin)
    {
        if (gain >= margin) return true;
        static int Setups(WorldRun r)
        {
            int count = 0;
            string? last = null;
            foreach (var s in r.Stretches)
                if (s.Training is not null && s.Variant != last) { last = s.Variant; count++; }
            return count;
        }
        return Setups(other) <= Setups(current);
    }

    /// <summary>The comparison table tries more first moves than the beam has time for.</summary>
    public static SearchResult IncludeAlternatives(SearchResult search, IReadOnlyList<Alternative> alternatives, double minTrainingGain = 0)
    {
        var best = alternatives.Where(a => a.Run is { Reached: true } run &&
            (minTrainingGain <= 0 || !search.Best.Reached || WorthChanging(search.Best, run, search.Best.Hours - run.Hours, minTrainingGain))).MinBy(a => a.Hours);
        if (best?.Run is not { } run || (search.Best.Reached && run.Hours >= search.Best.Hours - 1e-9)) return search;
        double saved = search.Baseline.Reached ? search.Baseline.Hours - run.Hours : double.PositiveInfinity;
        return search with
        {
            Best = run, BestScore = run.Hours, Steps = [best.Step],
            Choices = [new PlannedChoice(0, best.Step, Describe(best.Step), saved)],
        };
    }

    /// <summary>
    /// A plan's steps played from <paramref name="start"/> (a decision point at the start, then as the search counts them),
    /// the default policy after them: the run, and the run hours of each decision point met.
    /// </summary>
    public static (WorldRun Run, IReadOnlyList<double> Points) Evaluate(WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades,
        string skillKey, WorldGoal goal, IActivityPolicy policy, IReadOnlyList<SearchStep> steps, LoopOptions? loop = null)
    {
        string entity = rates.SkillEntity(skillKey) ?? throw new ArgumentException($"unknown skill {skillKey}", nameof(skillKey));
        var p = new SearchPolicy(steps, policy, upgrades, entity, -1);
        var run = EventLoop.Run(start, rates, skillKey, goal, p, loop ?? new LoopOptions());
        return (run, p.Points);
    }

    /// <summary>The policy that plays <paramref name="steps"/> at a plan's decision points, then <paramref name="policy"/>.</summary>
    public static IActivityPolicy Follow(IReadOnlyList<SearchStep> steps, IActivityPolicy policy, IUpgradeSource upgrades, string entity) =>
        new SearchPolicy(steps, policy, upgrades, entity, -1);

    internal static IReadOnlyList<SearchStep> PendingSteps(IActivityPolicy policy) => policy is SearchPolicy p ? p.PendingSteps : [];
    internal static IActivityPolicy Fallback(IActivityPolicy policy) => policy is SearchPolicy p ? p.Fallback.Branch() : policy.Branch();

    /// <summary>
    /// The steps still ahead at run hour <paramref name="hours"/> of a plan whose decision points fell at
    /// <paramref name="points"/>: the activity chosen at the last point passed (it holds), then the steps after it. A passed
    /// purchase not made yet (<paramref name="pending"/>: still on offer in the save) is still to do: it comes first.
    /// During an ongoing gap the loop holds the row itself, so the script resumes on return without carrying the activity.
    /// </summary>
    public static IReadOnlyList<SearchStep> Remaining(IReadOnlyList<SearchStep> steps, IReadOnlyList<double> points, double hours,
        Func<Upgrade, bool>? pending = null, bool carryActivity = true)
    {
        int passed = points.Count(p => p <= hours + 1e-9);
        if (passed == 0) return steps;
        int last = passed - 1;
        var carried = last < steps.Count && steps[last] is SearchStep.Run r ? r : SearchStep.Same;
        var owed = new List<SearchStep>();
        if (pending is not null)
            for (int i = 0; i < passed && i < steps.Count; i++)
            {
                if (steps[i] is not SearchStep.Buy buy) continue;
                if (pending(buy.Upgrade))
                {
                    // Gathering spans as many saves as needed. Its projected finish
                    // cannot consume later instructions or insert a default action.
                    if (buy.Gather) return [.. owed, .. steps.Skip(i)];
                    owed.Add(buy);
                }
                else if (buy.Gather && i == last) carryActivity = false;
            }
        return carryActivity ? [.. owed, carried, .. steps.Skip(passed)] : [.. owed, .. steps.Skip(passed)];
    }

    /// <summary>
    /// The other first moves (the best-ways and next-upgrade questions; the why-not of the plan): each unlocked activity
    /// that moves the goal (the <paramref name="topRows"/> fastest), started now and held to the next decision point, and
    /// each upgrade on offer, bought now; each played out with the default policy after it. Activities still locked and
    /// upgrades with no price for what they lack come with the reason and no time.
    /// </summary>
    public static IReadOnlyList<Alternative> Alternatives(WorldSnapshot start, IWorldRates rates, IUpgradeSource upgrades, string skillKey,
        WorldGoal goal, IActivityPolicy policy, SearchOptions? options = null, int topRows = 12, string? openingRow = null)
    {
        var o = options ?? new SearchOptions();
        string entity = rates.SkillEntity(skillKey) ?? throw new ArgumentException($"unknown skill {skillKey}", nameof(skillKey));
        var list = new List<Alternative>();
        Alternative Play(SearchStep step, string name)
        {
            o.Fork.Cancellation.ThrowIfCancellationRequested();
            var run = Evaluate(start, rates, upgrades, skillKey, goal, policy, [step], o.Loop).Run;
            string? why = run.Reached ? null : run.Events.Select(e => e.Event).OfType<Stuck>().LastOrDefault()?.Why ?? "does not reach the goal";
            return new Alternative(step, name, run.Hours, run.Reached, why) { Run = run };
        }
        var rows = goal.Choices(goal.Rows(rates, start, skillKey));
        double Rate(PlanRow r) => GoalRate(goal, r, entity, o.Loop.IsFree);
        // A saved choice can fall below the shortlist when new activities unlock.
        foreach (var r in rows.Where(r => r.Unlocked && Rate(r) > 0).OrderByDescending(Rate)
            .Where((r, index) => index < topRows || r.RowId == openingRow))
            // With suppliers a row short of an input is tried too: its run gathers the input first.
            list.Add(RunnablePolicy.CanRun(r, start, o.Loop.IsFree, o.Loop.WholeActions) || o.Loop.HasSuppliers
                ? Play(new SearchStep.Run(r.RowId, r.Variant, r.Name), r.Name)
                : new Alternative(new SearchStep.Run(r.RowId, r.Variant, r.Name), r.Name, double.NaN, false,
                    EventLoop.MissingPrayer(r, start, o.Loop.IsFree) ? $"needs {r.PrayerActivation} Prayer Points to start" :
                    "no " + string.Join(", ", r.Costs.Where(kv => !(o.Loop.IsFree?.Invoke(kv.Key) ?? false)
                        && !EventLoop.HasInput(start, r, kv.Key, kv.Value, o.Loop.WholeActions)).Select(kv => kv.Key)) + " in the bank"));
        foreach (var r in rows.Where(r => !r.Unlocked && r.LevelRequired > 0).OrderBy(r => r.LevelRequired).Take(3))
            list.Add(new Alternative(new SearchStep.Run(r.RowId, r.Variant, r.Name), r.Name, double.NaN, false,
                r.Requirement is { } requirement ? $"requires {requirement}" : $"needs level {r.LevelRequired}"));
        foreach (var u in upgrades.Available(start, entity))
        {
            if (o.OpeningPrice(start, u) is { } detour)
                list.Add(Play(o.Buy(start, u, detour), u.Name));
            else
                list.Add(new Alternative(new SearchStep.Buy(u, double.NaN), u.Name, double.NaN, false,
                    o.StockedUpgradesOnly && !u.HasItems(start)
                        ? "needs more items than the plan has on hand" : "no known way to get what it costs"));
        }
        return list;
    }

    private static HashSet<string> OfferOf(IUpgradeSource upgrades, WorldSnapshot w, string entity) =>
        upgrades.Ids(w, entity).ToHashSet(StringComparer.Ordinal);

    /// <summary>How fast a row moves the goal (XP, actions, items made).</summary>
    internal static double GoalRate(WorldGoal goal, PlanRow r, string entity, Func<string, bool>? free = null) => goal switch
    {
        WorldGoal.Xp x => x.Skill == entity ? r.XpPerHour : 0,
        CombatLevelSet => r.TrainingRate ?? 0,
        WorldGoal.Technique t => t.Rate(r),
        TechniqueSet => r.Guild?.TechniqueXp ?? 0,
        WorldGoal.Actions a => a.Rate(r),
        WorldGoal.Combat or PairedFights => r.FightProgressPerHour ?? 0,
        ProductGoal p => p.Rate(r, free),
        WorldGoal.Made m => r.Gives.GetValueOrDefault(m.Item),
        _ => 0,
    };

    /// <summary>
    /// Plays a plan's steps at its decision points (the start, a decision event, a new upgrade on offer), then the default
    /// policy. <see cref="Captured"/>: the choice at point <c>captureAt</c>, where the search expands next.
    /// </summary>
    private sealed class SearchPolicy(IReadOnlyList<SearchStep> steps, IActivityPolicy fallback, IUpgradeSource upgrades, string entity, int captureAt)
        : IActivityPolicy
    {
        private int _point = -1;
        private SearchStep.Run? _run;
        private string _offer = "";
        public IActivityPolicy Fallback => fallback;
        public bool UseOnlyAvailablePrayer => fallback.UseOnlyAvailablePrayer;
        public IReadOnlyList<SearchStep> PendingSteps => [.. steps.Skip(_point + 1)];
        public Choice? Captured { get; private set; }
        /// <summary>Run hours of each decision point met, in order.</summary>
        public List<double> Points { get; } = [];

        public WorldAction? Act(Choice c)
        {
            if (_point >= steps.Count && _point >= captureAt) return null;
            if (Preparing(c)) return null;
            // A chosen activity holds until the next decision point.
            // After the final scripted step a decision already hands control back to the
            // fallback. No later step can depend on the set of upgrades offered here.
            if (!(captureAt < 0 && _point + 1 >= steps.Count && DecisionEvent(c)) && !IsPoint(c, consume: true)) return null;
            _run = null;
            _point++;
            Points.Add(c.Hours);
            if (_point == captureAt) Captured = c;
            if (_point >= steps.Count) return null;
            switch (steps[_point])
            {
                case SearchStep.Buy b:
                    // Not on offer here (a plan replayed without what opened it, or from another save): the point passes.
                    if (b.At(c.World, upgrades, entity) is not { } buy) return null;
                    return new WorldAction(buy.Upgrade.Id, buy.Label, buy.DetourHours, w => Upgrades.Buy(w, buy.Upgrade),
                        buy.Upgrade.Items) { Upgrade = buy.Upgrade };
                case SearchStep.Run r:
                    _run = r;
                    break;
            }
            return null;
        }

        public PlanRow? Choose(Choice c)
        {
            if (_run is { } r && c.Rows.FirstOrDefault(x => x.Unlocked && x.RowId == r.RowId && x.Variant == r.Variant) is { } row)
                return row;
            return fallback.Choose(c);
        }

        public IActivityPolicy Branch()
        {
            var b = new SearchPolicy(steps, fallback.Branch(), upgrades, entity, captureAt) { _point = _point, _run = _run, _offer = _offer, Captured = Captured };
            b.Points.AddRange(Points);
            return b;
        }

        // A named first move includes gathering its inputs. Switching at a
        // supplier's stock event can otherwise finish a plan without ever
        // doing the activity shown in the explanation or comparison.
        private bool Preparing(Choice c) => fallback is ProductionPolicy && _run is { } r &&
            c.Supplying is { Unlocked: true } held && r.RowId == held.RowId && r.Variant == held.Variant;

        public bool IsDecision(Choice c) => !Preparing(c) && IsPoint(c, consume: false);

        private static bool DecisionEvent(Choice c) => c.Cause.Any(e => e.Kind == EventKind.Decision && e is not GoalReached);

        private bool IsPoint(Choice c, bool consume)
        {
            string offer = string.Join(",", upgrades.Ids(c.World, entity).Order(StringComparer.Ordinal));
            bool changed = offer != _offer;
            if (consume) _offer = offer;
            return c.Cause.Count == 0 || changed || DecisionEvent(c);
        }
    }
}
