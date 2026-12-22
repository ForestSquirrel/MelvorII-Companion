using System.Diagnostics;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>
/// The Phase 5 exit gate (EVENT_WORLD_MODEL §6): the closed-form fork probabilities agree with Monte Carlo runs of the tick
/// simulators within tolerance, and the branch tree stays within its caps on realistic goals.
/// </summary>
public class StochasticGateTests(ITestOutputHelper output)
{
    private const int Runs = 400;

    private static WorldSnapshot World(int hitpoints, string? food) => new()
    {
        Xp = WorldSnapshot.Empty<Flow>().Add(Thieving.Entity, new Flow(ExperienceTable.XpForLevel(99)))
            .Add("MelvorBase:Hitpoints", new Flow(ExperienceTable.XpForLevel(hitpoints))),
        Food = food is null ? WorldSnapshot.Empty<string>() : WorldSnapshot.Empty<string>().Add(Thieving.Entity, food),
    };

    private static PlanRow Row(string id) => new(id, id, true, 1, 1, 1, new Dictionary<string, double>(), new Dictionary<string, double>());

    /// <summary>Runs <see cref="Runs"/> seeded simulations of <paramref name="hours"/> each; the results.</summary>
    private static List<SimResult> Sample(WorldSnapshot world, string recipe, double hours, bool unlimited) =>
        Enumerable.Range(0, Runs).AsParallel().AsOrdered().Select(i =>
            WorldSims.Build(TestEnv.Data, world, "thieving", new SimLoadout(recipe, Unlimited: unlimited), new SimStop(StopKind.Hours, hours), 10_000 + i)!.Sim.Run())
        .ToList();

    /// <summary>Within 4 binomial standard errors (plus a small model allowance).</summary>
    private static void Near(double expected, double sampled, string what, double allowance = 0.01)
    {
        double se = Math.Sqrt(Math.Max(expected * (1 - expected), 1e-4) / Runs);
        Assert.True(Math.Abs(expected - sampled) <= 4 * se + allowance, $"{what}: closed form {expected:F3}, sampled {sampled:F3} (SE {se:F3})");
    }

    [GameDataFact]
    public void Drop_forks_match_the_thieving_simulator()
    {
        var world = World(99, "MelvorBase:Shark");
        var odds = new SimOdds(TestEnv.Data);
        var mods = world.Modifiers(TestEnv.Data);
        var state = world.State(TestEnv.Data);
        foreach (var (recipe, item) in new[]
                 {
                     ("MelvorBase:Craftsman", "MelvorBase:CraftmansMonocle"), ("MelvorBase:Herbalist", "MelvorBase:MortarandPestle"),
                     ("MelvorBase:ThugChief", "MelvorBase:ThugChestKeyHalfA"), ("MelvorBase:WizardScholar", "MelvorBase:AdeptWizardBottoms"),
                 })
        {
            var (expected, _) = WorldSims.Expected(TestEnv.Data, world, "thieving", recipe, mods, state, 99, HuntingSetup.Default);
            var o = odds.Odds(world, "thieving", Row(recipe));
            double lambda = o.DropRate(item, expected[item]);
            Assert.True(lambda > 0, $"{recipe}: no {item}");

            // One mean wait: at least one drop with chance 1 − e^−1, at least two with 1 − 2/e.
            double h = 1 / lambda;
            var runs = Sample(world, recipe, h, unlimited: true);
            Assert.All(runs, r => Assert.Equal(0, r.Occurrences.GetValueOrDefault("death")));
            for (int n = 1; n <= 2; n++)
            {
                double sampled = runs.Count(r => r.Occurrences.GetValueOrDefault(item) >= n) / (double)Runs;
                output.WriteLine($"{recipe} {item}: λ {lambda:G4}/h, P(≥{n} by {h:G3} h) closed {Poisson.AtLeastChance(n, 1):F3}, sampled {sampled:F3}");
                Near(Poisson.AtLeastChance(n, lambda * h), sampled, $"{recipe} ≥{n}");
            }

            // Need 3: by the Erlang quantile at Practical luck, 84% of runs have them.
            double t = Erlang.Quantile(3, lambda, LuckLevel.Practical.Quantile());
            var longer = Sample(world, recipe, t, unlimited: true);
            double got = longer.Count(r => r.Occurrences.GetValueOrDefault(item) >= 3) / (double)Runs;
            output.WriteLine($"{recipe} need 3 by {t:G3} h: sampled {got:F3} (0.840)");
            Near(0.84, got, $"{recipe} need 3");
        }
    }

    /// <summary>
    /// Deaths from damage wearing health down are not memoryless: the time from full health is close to fixed (an
    /// exponential at the same rate says 39% by half the mean wait; the simulator, a few percent). The measured death time
    /// (gamma fit) is what a gap forks on.
    /// </summary>
    [GameDataFact]
    public void Death_time_matches_the_thieving_simulator()
    {
        foreach (var (hp, recipe) in new[] { (30, "MelvorBase:Craftsman"), (30, "MelvorBase:LockedThugChest"), (99, "MelvorBase:Bandit") })
        {
            var world = World(hp, null);
            var o = new SimOdds(TestEnv.Data, hours: 2000, deaths: 1000).Odds(world, "thieving", Row(recipe));
            var d = Assert.IsType<TimeDist>(o.DeathTime);
            foreach (double k in new[] { 0.5, 0.8, 1, 1.25, 2 })
            {
                double h = k * d.Mean;
                var runs = Sample(world, recipe, h, unlimited: true);
                double died = runs.Count(r => r.Occurrences.GetValueOrDefault("death") > 0) / (double)Runs;
                output.WriteLine($"hp {hp} {recipe}: death at {d.Mean:G4} h (SD {Math.Sqrt(d.Variance):G3}); P(died by {k}×mean) fork {o.DiedBy(h):F3}, sampled {died:F3}, exponential {-double.ExpM1(-o.DeathsPerHour * h):F3}");
                Near(o.DiedBy(h), died, $"{recipe} died by {k}×mean", allowance: 0.03);
            }
        }
    }

    private sealed class Fixed(string rowId) : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => c.Rows.FirstOrDefault(r => r.RowId == rowId);
    }

    private sealed class ThievingRows : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Thieving.Entity;
        public int TechniqueCap(string techniqueId) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string skillKey)
        {
            var data = TestEnv.Data;
            var mods = w.Modifiers(data);
            int level = ExperienceTable.LevelFromXp(w.Xp[Thieving.Entity].Value);
            return new[] { "MelvorBase:StoneMason", "MelvorBase:Runecrafter" }.Select(id =>
            {
                var r = Thieving.Calculate(data, data.Get("ThievingRecipe", id)!, mods, level);
                var items = r.Items.GroupBy(i => i.ItemId).ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour));
                return new PlanRow(id, r.Name, r.Unlocked, r.LevelRequired, r.XpPerHour, r.CompletionsPerHour, items,
                    new Dictionary<string, double>());
            }).ToList();
        }
    }

    [GameDataFact]
    public void A_Keltesta_Top_from_Stone_Mason_is_equipped_only_on_the_drop()
    {
        const string item = "MelvorBase:KeltestaTop";
        var plain = World(99, "MelvorBase:Shark");
        var rates = new ThievingRows();
        var tools = new ToolbeltUpgrades(TestEnv.Data);
        // The direct source is Carpenter. Ko Major 2 adds same-area pickpockets to Stone Mason.
        Assert.DoesNotContain(item, rates.Rows(plain, "thieving")[0].Gives.Keys);
        var w = plain with { Astrology = plain.Astrology.Add("MelvorBase:Ko", new([], ["MelvorBase:KoMajor2"], 0)) };
        var rows = rates.Rows(w, "thieving");
        var stone = rows[0];
        var watch = ForkOptions.UpgradeDrops(w, rows, tools.Available(w, Thieving.Entity));
        Assert.Contains(item, watch);
        var odds = new SimOdds(TestEnv.Data);
        var o = new SearchOptions { Odds = odds, Fork = new ForkOptions { Watch = watch, WatchOnce = true } };
        var goal = new WorldGoal.Xp(Thieving.Entity, w.Xp[Thieving.Entity].Value + 3 * stone.XpPerHour);
        SearchStep[] steps = [new SearchStep.Run(stone.RowId, null, stone.Name)];
        var tree = ForkLoop.Optimize(w, rates, tools, "thieving", goal, new FastestPolicy(), steps, o);
        Assert.Equal(1, tree.TotalProbability, 9);
        var hit = Assert.Single(tree.Leaves, l => l.Path.Any(p => p.Event is RareDrop { Item: item }));
        double rate = odds.Odds(w, "thieving", stone).DropRate(item, stone.Gives[item]);
        Assert.Equal(Poisson.AtLeastChance(1, 3 * rate), hit.Probability, 8);
        var buy = Assert.IsType<SearchStep.Buy>(Assert.Single(hit.Decisions).Step);
        Assert.Contains(item, buy.Upgrade.Items.Keys);
        Assert.Equal(0, buy.DetourHours);
        Assert.Contains(hit.Run.End.Toolbelts[Thieving.Entity].Values, t => t.Item == item);
        Assert.True(hit.Run.Stretches[^1].XpPerHour > rows.Max(r => r.XpPerHour));
        var miss = Assert.Single(tree.Leaves, l => l.Path.Count == 0);
        Assert.Empty(miss.Run.End.Toolbelts);
        Assert.Equal(3, miss.Run.Hours, 8);

        var tracker = new PlanTracker(rates, tools, "thieving", goal, new FastestPolicy(), new TrackerOptions { Search = o });
        tracker.Adopt(new Observation(w, Thieving.Entity, stone.RowId), steps, tree);
        WorldSnapshot At(double hours, double progress) => w with
        {
            Time = w.Time.AddHours(hours),
            Xp = w.Xp.SetItem(Thieving.Entity, new Flow(w.Xp[Thieving.Entity].Value + progress * stone.XpPerHour)),
        };
        // A little more XP than predicted shortens the remaining opportunity.
        var check = tracker.Observe(new Observation(At(1, 1.01), Thieving.Entity, stone.RowId));
        var updated = Assert.Single(tracker.Tree!.Leaves, l => l.Path.Any(p => p.Event is RareDrop { Item: item }));
        Assert.Equal(Poisson.AtLeastChance(1, 1.99 * rate), updated.Probability, 8);
        Assert.Equal(tracker.Tree.HoursAt(o.Luck), check.PlanHours, 8);
        var found = At(1.5, 1.51) with
        {
            Bank = w.Bank.SetItem(item, new Flow(1)),
            Statistics = w.Statistics.SetItem(Thieving.Entity + "ItemGained|" + item, 1),
        };
        var equipped = Upgrades.Buy(found, buy.Upgrade);
        var fastest = rates.Rows(equipped, "thieving").MaxBy(r => r.XpPerHour)!;
        var result = tracker.Observe(new Observation(equipped, Thieving.Entity, fastest.RowId));
        Assert.Contains(result.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: item, Observed: 1 });
        Assert.Equal(fastest.Name, result.Next);
        Assert.Equal(1.49 * stone.XpPerHour / fastest.XpPerHour, result.PlanHours, 8);
        Assert.Equal(0, tracker.Searches);
        Assert.Empty(tracker.Steps);
    }

    /// <summary>
    /// Realistic goals on the live save: "get 3 of a rare Thieving drop" and "+3 Thieving levels watching every rare drop",
    /// with an 8 h away period. The tree stays within its caps, keeps all its probability, and runs in seconds; the
    /// rare-drop goal's time at Practical luck is close to Erlang's.
    /// </summary>
    [SaveFact]
    public void Trees_stay_within_their_caps_on_the_live_save()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = TestEnv.Watch();
        try
        {
            var view = new ItemView(lk, watch);
            var enemies = new EnemyView(lk, view);
            var calc = new CalcView(lk, watch);
            view.Calc = calc;
            var combat = new CombatView(lk, enemies, watch);
            var sim = new SimView(lk, watch, combat, enemies) { Calc = calc };
            var planner = new PlannerView(lk, watch, calc, view, sim, new MasteryView(lk, watch, enemies), combat);
            var ctx = planner.Context(new PlanRequestDto([]));
            var world = calc.Live!;
            var rates = new PlanRatesWorld(ctx.Rates);
            var odds = new SimOdds(TestEnv.Data, hours: 200);
            var options = new ForkOptions();
            var rows = rates.Rows(world, "thieving").Where(r => r.Unlocked && r.ActionsPerHour > 0).ToList();
            // The row with a rare drop (0.05–3 an hour) and the most XP.
            var (row, item) = rows.OrderByDescending(r => r.XpPerHour)
                .SelectMany(r => r.Gives.Where(kv => kv.Value is > 0.05 and < 3 && TestEnv.Data.Get("Item", kv.Key) is not null).Select(kv => (r, kv.Key)))
                .First();
            double lambda = odds.Odds(world, "thieving", row).DropRate(item, row.Gives[item]);
            var away = new LoopOptions { Away = [new AwayPeriod(1, 8)], IsFree = _ => true };

            var clock = Stopwatch.StartNew();
            var made = ForkLoop.Run(world, rates, odds, "thieving", new WorldGoal.Made(item, 3), new Fixed(row.RowId), away, options);
            double tMade = clock.Elapsed.TotalSeconds;
            output.WriteLine($"{row.Name}: 3 × {item} at {lambda:G3}/h: {made.Nodes} nodes, {made.Forks} forks, {made.Leaves.Count} leaves, depth {made.MaxDepth}, " +
                $"folded {made.FoldedChance:P1}, {tMade:F2} s; Practical {made.HoursAt(LuckLevel.Practical):F2} h vs Erlang {Erlang.Quantile(3, lambda, 0.84):F2} h");
            Assert.Equal(1, made.TotalProbability, 6);
            Assert.InRange(made.Nodes, 1, options.MaxNodes);
            // Deaths in the gap may cost time, never save it.
            Assert.True(made.HoursAt(LuckLevel.Practical) >= Erlang.Quantile(3, lambda, 0.84) * 0.9);

            int entityLevel = ExperienceTable.LevelFromXp(world.Xp[Thieving.Entity].Value);
            var rare = rows.SelectMany(r => r.Gives).Where(kv => kv.Value < 1 && TestEnv.Data.Get("Item", kv.Key) is not null).Select(kv => kv.Key).ToHashSet();
            clock.Restart();
            var levels = ForkLoop.Run(world, rates, odds, "thieving", new WorldGoal.Xp(Thieving.Entity, ExperienceTable.XpForLevel(Math.Min(120, entityLevel + 3))),
                new FastestPolicy(), away, options with { Watch = rare });
            double tLevels = clock.Elapsed.TotalSeconds;
            output.WriteLine($"+3 levels watching {rare.Count} drops: {levels.Nodes} nodes, {levels.Forks} forks, {levels.Leaves.Count} leaves, depth {levels.MaxDepth}, " +
                $"folded {levels.FoldedChance:P1}, merges {levels.Merges}, {tLevels:F2} s; mean {levels.Time.Mean:F2} h, Practical {levels.HoursAt(LuckLevel.Practical):F2} h");
            Assert.Equal(1, levels.TotalProbability, 6);
            Assert.InRange(levels.Nodes, 1, options.MaxNodes);
            Assert.True(tMade + tLevels < 60, $"too slow: {tMade + tLevels:F1} s");
        }
        finally { watch.Dispose(); }
    }

}
