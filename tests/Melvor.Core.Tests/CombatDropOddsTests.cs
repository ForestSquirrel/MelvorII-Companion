// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    private sealed class Rolls(CombatDrop? table, double deaths = 0, TimeDist? when = null) : IWorldOdds
    {
        public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) =>
            row.EnemyId is null ? ActivityOdds.None : new ActivityOdds(D(), deaths, DeathTime: when) { Loot = table };
    }

    private static BranchTree Collect(CombatDrop table, double target, LoopOptions? options = null, WorldSnapshot? start = null,
        PlanCombatSource? fight = null, double deaths = 0, ForkOptions? fork = null, TimeDist? when = null)
    {
        var row = (fight ?? Bare) with { Gives = D(("hide", table.Mean * 10), ("bones", 10)) };
        return ForkLoop.Run(start ?? Start(), new PlanRatesWorld(new Rates(row)), new Rolls(table, deaths, when),
            Key, new WorldGoal.Made("hide", target), new RunnablePolicy(), options, fork);
    }

    [Fact]
    public void One_shared_item_double_but_independent_burial_rolls_and_exclusive_table_entries()
    {
        using var j = JsonDocument.Parse("""
            {"FixedItems":[{"Item":"hide","MinQuantity":1,"MaxQuantity":1}],
             "ItemTables":[{"Chance":0.5,"Table":[
                {"Item":"hide","Weight":1,"MinQuantity":2,"MaxQuantity":3},
                {"Item":"hide","Weight":2,"MinQuantity":4,"MaxQuantity":4},
                {"Item":"other","Weight":1,"MinQuantity":1,"MaxQuantity":1}]}]}
            """);
        var d = CombatDrop.Read(j.RootElement, "hide", 0.5, 0)!;
        Assert.Equal(1, d.Chance);
        Assert.Equal((1 + 0.125 * 2.5 + 0.25 * 4) * 1.5, d.Mean, 10);
        var stacks = Enumerable.Range(0, 64).Select(i => d.Stack((i + 0.5) / 64)).ToList();
        Assert.Equal(20, stacks.Count(q => q == 1));
        Assert.Equal(20, stacks.Count(q => q == 2));
        Assert.Equal(2, stacks.Count(q => q == 3));
        Assert.Equal(8, stacks.Count(q => q == 10));
        Assert.DoesNotContain(7, stacks);
        var b = CombatDrop.Read(j.RootElement, "hide", 0, 0.5)!;
        Assert.Equal(d.Mean, b.Mean, 10);
        Assert.Contains(7, Enumerable.Range(0, 128).Select(i => b.Stack((i + 0.5) / 128)));
        Assert.Null(CombatDrop.Read(j.RootElement, "missing", 0, 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Guaranteed_stacks_pay_on_the_last_whole_kill_and_keep_the_excess(bool whole)
    {
        var tree = Collect(new CombatDrop("hide", [(3, 1)]), 10, new LoopOptions { WholeActions = whole }, Start(("hide", 55)));
        var run = Assert.Single(tree.Leaves).Run;
        Assert.True(run.Reached);
        Assert.Equal(0.4, tree.HoursAt(0.99), 9);
        Assert.Equal(0, tree.ChanceBy(0.3999));
        Assert.Equal(1, tree.ChanceBy(0.4001));
        Assert.Equal(67, run.End.Bank["hide"].Value, 8);
        Assert.Equal(4, run.End.Bank["bones"].Value, 8);
        Assert.Equal(120, run.End.Xp[Hp].Value, 8);
        Assert.Equal(12, run.Stretches.Sum(s => s.Gives.GetValueOrDefault("hide")));
    }

    [Fact]
    public void Rare_wait_matches_the_geometric_distribution_including_its_tail_and_partial_kills()
    {
        var d = new CombatDrop("hide", [(5, 0.025)]);
        var tree = Collect(d, 1);
        Assert.Equal(1, tree.TotalProbability, 9);
        Assert.Equal(1, tree.ReachedChance, 9);
        Assert.Equal(256, tree.LootSamples);
        Assert.Equal(0, tree.ChanceBy(0.0999));
        foreach (int k in new[] { 1, 2, 5, 16, 25, 50, 64, 101, 151, 190 })
            Assert.InRange(Math.Abs(1 - Math.Pow(0.975, k) - tree.ChanceBy((k + 0.00001) / 10)), 0, 0.002);
        foreach (double p in new[] { 0.5, 0.84, 0.9, 0.95, 0.99 })
        {
            double at = tree.HoursAt(p);
            Assert.True(tree.ChanceBy(at) >= p);
            Assert.InRange(Math.Abs(Math.Ceiling(Math.Log(1 - p) / Math.Log(0.975)) / 10 - at), 0, 0.2);
        }
        foreach (var leaf in tree.Leaves)
        {
            Assert.Equal(5, leaf.Run.End.Bank["hide"].Value);
            double kills = leaf.Run.Stretches.Sum(s => s.Actions);
            Assert.Equal(Math.Round(kills), kills, 7);
            Assert.Equal(kills, leaf.Run.End.Bank["bones"].Value, 7);
        }
    }

    [Fact]
    public void A_horizon_or_a_supply_shortage_can_cut_a_fight_short_without_early_credit()
    {
        var table = new CombatDrop("hide", [(3, 0.5)]);
        var tree = Collect(table, 1, new LoopOptions { HorizonHours = 0.15 });
        Assert.Equal(0.5, tree.ReachedChance, 8);
        Assert.Equal(0.1, tree.HoursAt(0.5), 8);
        Assert.True(double.IsPositiveInfinity(tree.HoursAt(0.84)));
        var limited = Collect(table, 1, start: Start(("rune", 4.5)), fight: Bare with { Costs = D(("rune", 30)) });
        Assert.Equal(tree.ReachedChance, limited.ReachedChance, 8);
        Assert.All(limited.Leaves, leaf =>
        {
            Assert.Equal(leaf.Run.Reached ? 3 : 0, leaf.Run.End.Bank.GetValueOrDefault("hide").Value);
            Assert.Equal(leaf.Run.Reached ? 0.1 : 0.15, leaf.Run.Hours, 8);
        });
    }

    [Fact]
    public void A_fight_spending_its_target_counts_gross_loot_and_rolls_only_once()
    {
        var tree = Collect(new CombatDrop("hide", [(2, 1)]), 5, start: Start(("hide", 2)), fight: Bare with { Costs = D(("hide", 10)) });
        var run = Assert.Single(tree.Leaves).Run;
        Assert.True(run.Reached);
        Assert.Equal(0.3, run.Hours, 8);
        Assert.Equal(5, run.End.Bank["hide"].Value, 8);
        Assert.Equal(6, run.Stretches.Sum(s => s.Gives.GetValueOrDefault("hide")));
    }

    [Fact]
    public void A_watched_ingredient_pays_the_whole_loot_stack_once_and_crafting_uses_what_arrived()
    {
        var row = Bare with { Gives = D(("hide", 50)) };
        var tree = ForkLoop.Run(Start(), new PlanRatesWorld(new Rates(row)), new Rolls(new CombatDrop("hide", [(10, 0.5)])),
            "craft", new WorldGoal.Xp(Craft, 100), new RunnablePolicy(), new LoopOptions { CombatSuppliers = true },
            new ForkOptions { Watch = ImmutableHashSet.Create("hide") });
        Assert.Equal(1, tree.ReachedChance, 9);
        Assert.True(tree.ChanceBy(1.21) is > 0.16 and < 0.35);
        Assert.All(tree.Leaves, l =>
        {
            Assert.Equal(20, l.Run.Stretches.Sum(s => s.Gives.GetValueOrDefault("hide")));
            Assert.Equal(0, l.Run.End.Bank["hide"].Value, 7);
            Assert.Equal(10, l.Run.End.Bank["gloves"].Value, 7);
        });
    }

    [Fact]
    public void Death_in_a_gap_stops_the_fight_until_return_without_paying_for_an_unfinished_kill()
    {
        var tree = Collect(new CombatDrop("hide", [(1, 1)]), 20,
            new LoopOptions { Away = [new AwayPeriod(0, 1)] }, deaths: 1.5);
        var deaths = tree.Leaves.Where(l => l.Path.Any(f => f.Event is Died)).ToList();
        Assert.InRange(Math.Abs(deaths.Sum(l => l.Probability) - (1 - Math.Exp(-1.5))), 0, 0.0001);
        Assert.All(deaths, l =>
        {
            Assert.True(l.Run.Reached);
            Assert.Contains(l.Run.Stretches, s => !s.Running && !s.Online && s.To == 1);
            Assert.Equal(20, l.Run.End.Bank["hide"].Value);
            Assert.True(l.Run.Hours > 2);
        });
        var online = Collect(new CombatDrop("hide", [(1, 1)]), 20, deaths: 1.5);
        Assert.Empty(Assert.Single(online.Leaves).Path);
        Assert.Equal(2, online.HoursAt(0.9), 8);
    }

    [Theory]
    [InlineData(5, 1, 41, 1, 1, 192, 292, 326, 373, 472)]
    [InlineData(25, 3, 106, 1, 80, 34, 87, 108, 138, 207)]
    [InlineData(100, 6, 106, 1, 80, 48, 88, 102, 122, 166)]
    [InlineData(10, 600, 3001, 12, 18, 4, 9, 11, 14, 21)]
    public void Repeated_and_variable_stacks_match_an_independent_kill_by_kill_distribution(int need, int numerator,
        int denominator, int min, int max, int median, int practical, int cautious, int safe, int paranoid)
    {
        double p = (double)numerator / denominator;
        int range = max - min + 1;
        var d = new CombatDrop("hide", Enumerable.Range(min, range).Select(i => (i, p / range)));
        var wait = Assert.IsType<LootWait>(d.Wait(need));
        var tree = Collect(d, need);
        // Direct convolution including a miss at each kill. Independent of the waiting time calculation.
        var left = new double[need];
        left[0] = 1;
        for (int k = 1; k <= paranoid; k++)
        {
            var next = new double[need];
            for (int i = 0; i < need; i++)
            {
                next[i] += left[i] * (1 - p);
                for (int q = min; q <= max && i + q < need; q++)
                    next[i + q] += left[i] * p / range;
            }
            left = next;
            Assert.Equal(1 - left.Sum(), wait.ChanceBy(k), 9);
        }
        foreach (var (luck, kills) in Enum.GetValues<LuckLevel>().Zip(new[] { median, practical, cautious, safe, paranoid }))
        {
            Assert.Equal(kills, wait.Quantile(luck.Quantile()));
            Assert.Equal(kills / 10.0, tree.HoursAt(luck), 8);
            Assert.Equal(kills / 10.0, tree.ExampleAt(luck)!.Hours, 8);
        }
        Assert.All(tree.Leaves, leaf =>
        {
            double q = leaf.Run.End.Bank["hide"].Value;
            Assert.InRange(q, need, need + max - 1);
            Assert.Equal(0, q % 1);
            double kills = leaf.Run.Stretches.Sum(s => s.Actions);
            Assert.Equal(kills, Math.Round(kills), 7);
        });
    }

    [Fact]
    public void A_late_drop_does_not_spend_earlier_stacks_twice_when_the_route_is_cut_short()
    {
        var d = new CombatDrop("hide", [(1, 0.125), (2, 0.25), (3, 0.125)]);
        var full = Collect(d, 9);
        var capped = Collect(d, 9, new LoopOptions { HorizonHours = 0.51 });
        Assert.Equal(1, capped.TotalProbability, 8);
        Assert.Equal(full.ChanceBy(0.51), capped.ReachedChance, 8);
        Assert.Contains(capped.Leaves, l => !l.Run.Reached && l.Run.End.Bank.GetValueOrDefault("hide").Value > 0);
        Assert.All(capped.Leaves, l =>
        {
            double q = l.Run.End.Bank.GetValueOrDefault("hide").Value;
            Assert.Equal(l.Run.Reached, q >= 9);
            Assert.Equal(q, l.Run.Stretches.Sum(s => s.Gives.GetValueOrDefault("hide")));
            Assert.InRange(q, 0, 11);
        });
    }

    [GameDataFact]
    public void Every_enemy_item_matches_the_unmodified_mean_yield_and_drop_chance()
    {
        var data = TestEnv.Data;
        int checkedItems = 0;
        foreach (var enemy in data.OfType("Enemy"))
            foreach (var rate in CombatFight.Drops(enemy, 1))
            {
                if (data.Get("Item", rate.ItemId) is null || rate.PerHour <= 0) continue;
                var d = Assert.IsType<CombatDrop>(CombatDrop.For(data, enemy.Id, rate.ItemId, new CombatChances(0, 0, 0)));
                Assert.Equal(rate.PerHour, d.Mean, 9);
                Assert.Equal(rate.Chance, d.Chance, 9);
                checkedItems++;
            }
        Assert.True(checkedItems > 100);
    }

    [GameDataFact]
    public void Simulation_and_world_rows_agree_on_burial_doubling_and_areas_without_loot()
    {
        const string id = "MelvorBase:Golbin", item = "MelvorBase:Bone", key = WorldCombat.DropPrefix + item;
        var data = TestEnv.Data;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:OakBow", ["MelvorBase:Ammo"] = "MelvorBase:IronArrows" };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        var source = new ModifierSource("synthetic", "loot");
        mods.AddRange([
            new ModifierEntry(source, "MelvorBase:CombatLoot", "ItemDoublingChance", new HashSet<string>(), 0.35, false, null, null),
            new ModifierEntry(source, "MelvorBase:CombatLoot", "BuriableDoublingChance", new HashSet<string>(), 0.2, false, null, null),
        ]);
        var l = new CombatLoadout(gear, "MelvorBase:Accurate", null, [], null, false);
        var enemy = data.Get("Enemy", id)!;
        var input = new CombatSetupInput(data, levels, l, mods, enemy, null, null);
        var summary = CombatFight.Summarize(input, 40, 1, 7);
        var analytic = CombatFight.Fight(data, enemy, levels, l, mods, null, 99);
        var measured = CombatFight.Simulate(analytic, input, 40, 1, 7);
        Assert.True(measured.KillsPerHour > 0);
        Assert.Equal(summary.Chances, measured.Measures!.Chances);
        Assert.Equal(new CombatChances(measured.DeathsPerHour, 0.35, 0.2), summary.Chances);
        var fight = Bare with { EnemyId = id, Chances = summary.Chances, Gives = summary.DropsPerHour };
        var row = Assert.Single(WorldCombat.DropRows(new Rates(fight), item));
        var odds = new SimOdds(data).Odds(Start(), key, row);
        var d = Assert.IsType<CombatDrop>(odds.Loot);
        Assert.Equal(summary.DeathsPerHour, odds.DeathsPerHour);
        Assert.Equal(1.35 * 1.2, d.Mean, 9);
        Assert.Equal(4, d.Max);
        Assert.Equal(d.Mean, measured.Drops.Single(r => r.ItemId == item).PerHour / measured.KillsPerHour, 8);
        Assert.Equal(d.Mean, summary.DropsPerHour[item] / summary.KillsPerHour, 8);
        using var j = JsonDocument.Parse("""{"EnemiesDropLoot":false}""");
        var area = new GameObject("test", "CombatArea", j.RootElement);
        var blocked = CombatFight.Simulate(analytic, input with { Area = area }, 5, 1);
        Assert.True(blocked.KillsPerHour > 0);
        Assert.Empty(blocked.Drops);
        Assert.Null(CombatDrop.For(data, id, item, blocked.Measures!.Chances!.Value));
    }

    private sealed class EitherEnemy : IWorldOdds
    {
        private readonly CombatDrop _rare = new("hide", [(100, 0.02)]);
        private readonly CombatDrop _steady = new("hide", [(1, 1)]);
        public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) =>
            ActivityOdds.None with { Loot = row.EnemyId == "cow" ? _rare : _steady };
    }

    [Fact]
    public void A_higher_mean_yield_can_lose_to_a_reliable_source_at_the_selected_chance()
    {
        var start = Start();
        var steady = Bare with { EnemyId = "calf", Name = "Calf", Gives = D(("hide", 10)) };
        var rates = new PlanRatesWorld(new Rates(Bare, steady));
        var shop = new AnyUpgrades();
        var policy = new RunnablePolicy();
        var goal = new WorldGoal.Made("hide", 3);
        var options = new SearchOptions { MaxDepth = 0, Odds = new EitherEnemy(), Luck = LuckLevel.Practical };
        var root = HorizonSearch.Solve(start, rates, shop, Key, goal, policy, options);
        var alts = HorizonSearch.Alternatives(start, rates, shop, Key, goal, policy, options);
        Assert.Equal("cow", root.Baseline.Stretches.First().EnemyId);
        Assert.Equal(0.15, root.Baseline.Hours, 8);
        var (search, compared) = HorizonSearch.CompareLoot(root, alts, start, rates, shop, Key, goal, policy, options);
        Assert.Equal(0.3, search.BestScore, 8);
        Assert.Equal(0.3, search.Timeline.Hours, 8);
        Assert.Equal("calf", search.Timeline.Stretches.First().EnemyId);
        Assert.Equal(3, search.Timeline.End.Bank["hide"].Value);
        Assert.Equal(1, search.Tree!.LootSamples);
        Assert.Equal(9.1, compared.Single(r => r.Name == "Cow").Hours, 8);
        Assert.Equal(0.3, compared.Single(r => r.Name == "Calf").Hours, 8);
        Assert.Equal(8.8, search.SavedHours, 8);
    }

    [Fact]
    public void Tracking_recomputes_the_remaining_loot_wait_after_misses_and_sold_drops()
    {
        var d = new CombatDrop("hide", [(1, 1.0 / 41)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", d.Mean * 10)) }));
        var fight = Assert.Single(rates.Rows(Start(), Key));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), Key, new WorldGoal.Made("hide", 5), new RunnablePolicy(),
            new TrackerOptions
            {
                Fight = (_, _) => new ObservedFight(fight, null, 0, 0),
                Search = new SearchOptions { MaxDepth = 0, Odds = new Rolls(d), Luck = LuckLevel.Practical },
            });
        static Observation Sold(double h, int found)
        {
            var obs = Gathering(h, found);
            return obs with { World = obs.World with { Bank = WorldSnapshot.Empty<Flow>() } };
        }
        Assert.Equal(29.2, tracker.Start(Sold(0, 100)).PlanHours, 8);
        Assert.Equal(29.2, tracker.Observe(Sold(0.5, 100)).PlanHours, 8);
        var partial = tracker.Observe(Sold(1, 102));
        Assert.Equal(2, tracker.DropsDone);
        Assert.Equal(d.Wait(3)!.Quantile(0.84) / 10.0, partial.PlanHours, 8);
        Assert.Equal(0, tracker.Observe(Sold(2, 106)).PlanHours);
        Assert.True(tracker.Complete);
        Assert.Equal(5, tracker.DropsDone);
    }

    [Fact]
    public void A_Prayer_task_reprices_from_the_absolute_counter_even_when_the_save_moves_back()
    {
        var d = new CombatDrop("hide", [(2, 1.0 / 41)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", d.Mean * 10)) }));
        var fight = Assert.Single(rates.Rows(Start(), Key));
        var work = new GuildWork("guild", "prayer", GuildMeasure.CombatLoot, 105)
            { Subject = "hide", Statistic = "MelvorBase:CombatItemGained|hide" };
        var tracker = new PlanTracker(rates, new AnyUpgrades(), Key, new WorldGoal.Made("hide", 5) { Work = work },
            new RunnablePolicy(), new TrackerOptions
            {
                Fight = (_, _) => new ObservedFight(fight, null, 0, 0),
                Search = new SearchOptions { MaxDepth = 0, Odds = new Rolls(d), Luck = LuckLevel.Practical },
            });
        static Observation At(int h, int found, int bank)
        {
            var obs = Gathering(h, found);
            return obs with { World = obs.World with { Bank = obs.World.Bank.SetItem("hide", new Flow(bank)) } };
        }
        double Wait(int left) => d.Wait(left)!.Quantile(0.84) / 10.0;
        Assert.Equal(Wait(5), tracker.Start(At(0, 100, 0)).PlanHours, 8);
        Assert.Equal(Wait(5), tracker.Observe(At(1, 100, 200)).PlanHours, 8);
        Assert.Equal(Wait(3), tracker.Observe(At(2, 102, 0)).PlanHours, 8);
        Assert.Equal(102, tracker.GuildDone);
        Assert.Equal(Wait(7), tracker.Observe(At(3, 98, 0)).PlanHours, 8);
        Assert.Equal(98, tracker.GuildDone);
        Assert.Equal(0, tracker.Observe(At(4, 106, 0)).PlanHours);
        Assert.Equal(105, tracker.GuildDone);
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void A_full_fork_budget_still_pays_whole_stacks_instead_of_mean_loot()
    {
        var d = new CombatDrop("hide", [(10, 0.125)]);
        var tree = Collect(d, 1, fork: new ForkOptions { MaxNodes = 1 });
        Assert.True(tree.ApproximateLoot);
        var run = Assert.Single(tree.Leaves).Run;
        Assert.True(run.Reached);
        Assert.Equal(10, run.End.Bank["hide"].Value);
        Assert.True(run.Hours >= 0.1);
        Assert.Equal(Math.Round(run.Hours * 10), run.Hours * 10, 8);
    }

    [Fact]
    public void Dates_beyond_the_forecast_range_suppress_the_entire_percentile_and_never_award_future_loot()
    {
        var d = new CombatDrop("hide", [(1, 0.5)]);
        var tree = Collect(d, 1, start: Start() with { Time = DateTime.MaxValue.AddMinutes(-14) });
        Assert.True(tree.LootIncomplete);
        Assert.Equal(0.75, tree.ReachedChance, 8);
        Assert.True(double.IsPositiveInfinity(tree.HoursAt(LuckLevel.Optimistic)));
        Assert.All(tree.Leaves.Where(l => !l.Run.Reached), l =>
        {
            Assert.Equal(Stuck.DateLimit, Assert.IsType<Stuck>(l.Run.Events.Last().Event).Why);
            Assert.False(l.Run.End.Bank.ContainsKey("hide"));
        });
    }

    [Fact]
    public void A_caller_requiring_all_samples_can_stop_at_the_first_limit_without_reporting_partial_odds()
    {
        var d = new CombatDrop("hide", [(1, 0.5)]);
        var at = Start() with { Time = DateTime.MaxValue.AddMinutes(-14) };
        var all = Collect(d, 1, start: at);
        var stopped = Collect(d, 1, start: at, fork: new ForkOptions { StopOnLootLimit = true });
        Assert.True(stopped.LootIncomplete);
        Assert.True(stopped.Nodes < all.Nodes);
        Assert.Empty(stopped.Leaves);
        Assert.Equal(0, stopped.LootSamples);
        Assert.Null(stopped.ExampleAt(LuckLevel.Optimistic));
        Assert.True(double.IsPositiveInfinity(stopped.HoursAt(LuckLevel.Optimistic)));
        var complete = Collect(d, 1, fork: new ForkOptions { StopOnLootLimit = true });
        Assert.False(complete.LootIncomplete);
        Assert.Equal(Collect(d, 1).HoursAt(.84), complete.HoursAt(.84));
    }

    [Fact]
    public void A_large_request_keeps_whole_stacks_and_is_repeatable_with_bounded_work()
    {
        var d = new CombatDrop("hide", [(7, 0.0001)]);
        var rolls = new LootRolls(31, 256);
        var batch = rolls.Roll("cow", d, 50, double.PositiveInfinity, int.MaxValue, 0, false, 0);
        Assert.True(batch.Reached);
        Assert.True(batch.Next.Approximate);
        Assert.InRange(batch.Quantity, int.MaxValue, int.MaxValue + 6.0);
        Assert.Equal(0, batch.Quantity % 7);
        Assert.Equal(batch, rolls.Roll("cow", d, 50, double.PositiveInfinity, int.MaxValue, 0, false, 0));
        Assert.InRange(batch.Next.Cursor, 1, 16_384);
    }

    [Fact]
    public void A_cancelled_forecast_stops_before_sampling_the_combat_alternatives()
    {
        var d = new CombatDrop("hide", [(2, 0.25)]);
        var fork = new ForkOptions { Cancellation = new CancellationToken(canceled: true) };
        Assert.Throws<OperationCanceledException>(() => Collect(d, 5, fork: fork));
    }

    [Fact]
    public void A_scheduled_death_is_discarded_when_the_goal_or_a_supply_stop_comes_first()
    {
        var table = new CombatDrop("hide", [(1, 1)]);
        var loop = new LoopOptions { Away = [new AwayPeriod(0, 1)] };
        var done = Collect(table, 4, loop, deaths: 2, when: TimeDist.Fixed(0.5));
        Assert.All(done.Leaves, l =>
        {
            // The first Hitpoints level comes before the goal. The fight ends before the pending death.
            Assert.Empty(l.Path);
            Assert.DoesNotContain(l.Run.Events, e => e.Event is Died);
            Assert.Equal(0.4, l.Run.Hours, 8);
        });
        var shortRun = Collect(table, 10, loop, Start(("rune", 1.5)), Bare with { Costs = D(("rune", 10)) },
            deaths: 2, when: TimeDist.Fixed(0.5));
        Assert.All(shortRun.Leaves, l =>
        {
            Assert.Empty(l.Path);
            Assert.False(l.Run.Reached);
            Assert.Equal(1, l.Run.End.Bank["hide"].Value);
        });
    }

    [Fact]
    public void Death_discards_the_partial_kill_and_the_next_attempt_starts_after_return()
    {
        var table = new CombatDrop("hide", [(1, 1)]);
        var tree = Collect(table, 1, new LoopOptions { Away = [new AwayPeriod(0, 1)] }, deaths: 20, when: TimeDist.Fixed(0.05));
        var leaf = Assert.Single(tree.Leaves);
        Assert.Equal(CombatFight.Entity, Assert.IsType<Died>(Assert.Single(leaf.Path).Event).Skill);
        Assert.Equal(1, leaf.Run.End.Bank["hide"].Value);
        Assert.Equal(0, leaf.Run.Stretches.Where(s => !s.Online).Sum(s => s.Gives.GetValueOrDefault("hide")));
        Assert.Equal(1.1, tree.HoursAt(LuckLevel.Practical), 8);
        Assert.Equal(1, leaf.Run.LootDeathChance());
    }

    [Fact]
    public void A_level_up_does_not_restore_health_for_the_death_warning()
    {
        var d = new TimeDist(0.5, 0.01);
        var run = Assert.Single(Collect(new CombatDrop("hide", [(1, 1)]), 5, deaths: 2, when: d).Leaves).Run;
        Assert.True(run.Stretches.Count > 1);
        Assert.Equal(d.Cdf(0.5), run.LootDeathChance()!.Value, 8);
        var unmeasured = Assert.Single(Collect(new CombatDrop("hide", [(1, 1)]), 5, deaths: 2).Leaves).Run;
        Assert.Equal(1 - Math.Exp(-1), unmeasured.LootDeathChance()!.Value, 8);
    }

    [GameDataFact]
    public void Full_health_risk_and_rune_wait_match_seeded_combat_runs()
    {
        const string enemy = "MelvorBase:RainbowSlime", rune = "MelvorBase:FireRune";
        var data = TestEnv.Data;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:OakBow", ["MelvorBase:Ammo"] = "MelvorBase:IronArrows" };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        var l = new CombatLoadout(gear, "MelvorBase:Accurate", null, [], null, false);
        var input = new CombatSetupInput(data, levels, l, mods, data.Get("Enemy", enemy)!, null, null);
        var analytic = CombatFight.Fight(data, input.Enemy, levels, l, mods, null, 99);
        var sim = CombatFight.Simulate(analytic, input, 300, 10);
        var fight = Bare with { EnemyId = enemy, Chances = sim.Measures!.Chances, Gives = D((rune, sim.Drops.Single(r => r.ItemId == rune).PerHour)) };
        var row = Assert.Single(WorldCombat.DropRows(new Rates(fight), rune));
        var odds = new SimOdds(data).Odds(Start(), WorldCombat.DropPrefix + rune, row);
        var life = Assert.IsType<TimeDist>(odds.DeathTime);
        Assert.True(odds.Deaths >= 20);
        var drop = Assert.IsType<CombatDrop>(odds.Loot);
        var wait = Assert.IsType<LootWait>(drop.Wait(25));
        long kills = wait.Quantile(LuckLevel.Practical.Quantile());
        const int trials = 512;
        int collected = 0, early = 0, died = 0;
        for (int i = 0; i < trials; i++)
        {
            var engine = new CombatEngine(input, 8191 * i + 19);
            engine.Run(e => e.Tally.Kills >= kills, (long)(10 * CombatEngine.TicksPerHour));
            Assert.Equal(kills, engine.Tally.Kills);
            if (engine.Tally.Drops.GetValueOrDefault(rune) >= 25) collected++;
            if (engine.Log.FirstOrDefault(e => e.Kind == "death") is not { } death) continue;
            if (death.Hours <= life.Mean / 2) early++;
            if (death.Hours <= life.Mean) died++;
        }
        Assert.InRange(Math.Abs(wait.ChanceBy(kills) - (double)collected / trials), 0, 0.075);
        Assert.InRange(Math.Abs(odds.DiedBy(life.Mean / 2) - (double)early / trials), 0, 0.04);
        Assert.InRange(Math.Abs(odds.DiedBy(life.Mean) - (double)died / trials), 0, 0.11);
    }

    [Fact]
    public void Tracking_reprices_the_wait_when_fewer_supplies_remain_than_expected()
    {
        var d = new CombatDrop("hide", [(1, 0.5)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", 5)), Costs = D(("rune", 10)) }));
        var fight = Assert.Single(rates.Rows(Start(), Key));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), Key, new WorldGoal.Made("hide", 1), new RunnablePolicy(),
            new TrackerOptions
            {
                Fight = (_, _) => new ObservedFight(fight, null, 0, 0),
                Search = new SearchOptions { MaxDepth = 0, Odds = new Rolls(d), Luck = LuckLevel.Practical },
            });
        static Observation Stock(double hours, int runes)
        {
            var obs = Gathering(hours, 0);
            return obs with { World = obs.World with { Bank = obs.World.Bank.Add("rune", new Flow(runes)) } };
        }
        Assert.Equal(0.3, tracker.Start(Stock(0, 20)).PlanHours, 8);
        Assert.True(double.IsPositiveInfinity(tracker.Observe(Stock(0.1, 1)).PlanHours));
        Assert.Equal(0.5, tracker.Tree!.ReachedChance, 8);
        Assert.Equal(0.3, tracker.Observe(Stock(0.2, 5)).PlanHours, 8);
        Assert.Equal(1 - Math.Pow(0.5, 5), tracker.Tree!.ReachedChance, 8);
        Assert.False(tracker.Complete);
    }

    [Fact]
    public void Following_a_banked_plan_can_start_a_loot_forecast_when_the_inputs_disappear()
    {
        var table = new CombatDrop("hide", [(10, 0.5)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", 50)) }));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "craft", new WorldGoal.Xp(Craft, 100), new RunnablePolicy(),
            new TrackerOptions
            {
                Search = new SearchOptions { MaxDepth = 0, Loop = new LoopOptions { CombatSuppliers = true }, Odds = new Rolls(table) },
            });
        Assert.Equal(1, tracker.Adopt(Gathering(0, 20, crafting: true), []).PlanHours, 8);
        var rechecked = tracker.Observe(Gathering(0.1, 0, crafting: true));
        Assert.Equal("Cow (Combat)", rechecked.Next);
        Assert.Equal(256, tracker.Tree!.LootSamples);
        Assert.Equal(1 + table.Wait(20)!.Quantile(Luck.Default.Quantile()) / 10.0, rechecked.PlanHours, 8);
    }

    [Fact]
    public void Large_blocks_respect_the_minimum_and_spacing_of_the_possible_stack_totals()
    {
        var guaranteed = new CombatDrop("hide", [(3, 0.75), (9, 0.25)]);
        Assert.Equal(15, guaranteed.Block(5, 5));
        Assert.Equal(21, guaranteed.Block(5, 20));
        Assert.Equal(45, guaranteed.Block(5, 60));
        var mayMiss = new CombatDrop("hide", [(4, 0.2), (6, 0.2)]);
        Assert.Equal(0, mayMiss.Block(5, -4));
        Assert.Equal(8, mayMiss.Block(5, 8.7));
        Assert.Equal(30, mayMiss.Block(5, 50));
    }

    [Theory]
    [InlineData(LuckLevel.Optimistic, 0.5, "craft")]
    [InlineData(LuckLevel.Practical, 0.3, "cook")]
    public void A_fixed_window_compares_the_progress_left_after_the_drop_at_the_requested_chance(
        LuckLevel luck, double hours, string best)
    {
        var table = new CombatDrop("hide", [(10, 0.5)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", 50)) }));
        var options = new SearchOptions
        {
            MaxDepth = 0, Loop = new LoopOptions { CombatSuppliers = true }, Odds = new Rolls(table), Luck = luck,
            Fork = new ForkOptions { SupplyExample = luck },
        };
        // One stack can cover the remaining time. It arrives on kill one half the time
        // and by kill three at Practical. Cooking can save at most 0.4 h on its own goal.
        var start = Start();
        var result = AdvanceSearch.Solve(start, rates, new AnyUpgrades(), ["craft", "cook"], 0.6, new RunnablePolicy(), options,
            [new ReferenceGoal("craft", Craft, 1000), new ReferenceGoal("cook", "T:Cooking", 20)]);
        var craft = result.Skills.Single(p => p.SkillKey == "craft");
        var tree = Assert.IsType<BranchTree>(craft.Search.Tree);
        Assert.Equal(0, tree.ReachedChance);
        Assert.Equal(256, tree.LootSamples);
        Assert.All(tree.Leaves, leaf => Assert.NotEmpty(leaf.Run.Stretches));
        Assert.Equal(hours, craft.Saved, 8);
        Assert.Equal(hours, craft.BaselineSaved, 8);
        Assert.Equal(hours, AdvanceSearch.Saved(start, craft.Search.Timeline.End, rates, result.Goals), 8);
        Assert.Equal(best, result.Best!.SkillKey);
    }

    [Fact]
    public void Following_a_window_plan_forecasts_the_reference_level_on_the_first_save()
    {
        var table = new CombatDrop("hide", [(10, 0.5)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", 50)) }));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "craft", new WorldGoal.Xp(Craft, 100), new RunnablePolicy(),
            new TrackerOptions
            {
                ReviewHours = 0.8,
                Search = new SearchOptions { MaxDepth = 0, Loop = new LoopOptions { CombatSuppliers = true }, Odds = new Rolls(table) },
            });
        var report = tracker.Adopt(Gathering(0, 0, crafting: true), []);
        Assert.Equal("Cow (Combat)", report.Next);
        Assert.Equal(256, tracker.Tree!.LootSamples);
        Assert.Equal(1 + table.Wait(20)!.Quantile(Luck.Default.Quantile()) / 10.0, report.PlanHours, 8);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Even_one_partial_delivery_can_cover_the_rest_of_the_window(bool whole)
    {
        var table = new CombatDrop("hide", [(10, 0.5)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", 50)) }));
        var options = new SearchOptions { MaxDepth = 0, Loop = new LoopOptions { CombatSuppliers = true, WholeActions = whole },
            Odds = new Rolls(table), Luck = LuckLevel.Practical };
        // The mean-rate batch calls for more than ten hides. A single payment at
        // or before kill three is enough to spend the last half-hour crafting.
        var result = AdvanceSearch.Solve(Start(), rates, new AnyUpgrades(), ["craft"], 0.8, new RunnablePolicy(), options,
            [new ReferenceGoal("craft", Craft, 1000)]);
        Assert.Equal(0.5, result.Best!.Saved, 8);
        var leaves = result.Best.Search.Tree!.Leaves;
        Assert.Contains(leaves, l => l.Run.Stretches.Sum(s => s.Gives.GetValueOrDefault("hide")) == 10 &&
            Math.Abs(l.Run.End.Xp.GetValueOrDefault(Craft).Value - 50) < 1e-8);
        Assert.InRange(leaves.Where(l => l.Run.End.Xp.GetValueOrDefault(Craft).Value >= 50 - 1e-8).Sum(l => l.Probability), 0.84, 0.92);
    }

    [Fact]
    public void A_scheduled_death_still_interrupts_the_last_incomplete_step_at_a_horizon()
    {
        var tree = Collect(new CombatDrop("hide", [(1, 1)]), 10,
            new LoopOptions { Away = [new AwayPeriod(0, 1)], HorizonHours = 0.21 }, deaths: 20, when: TimeDist.Fixed(0.05));
        var leaf = Assert.Single(tree.Leaves);
        Assert.IsType<Died>(Assert.Single(leaf.Path).Event);
        Assert.False(leaf.Run.Reached);
        Assert.Equal(0.21, leaf.Run.Hours, 8);
        Assert.Equal(0, leaf.Run.End.Bank.GetValueOrDefault("hide").Value);
    }

    private sealed class CraftingChoice : IWorldRates
    {
        private readonly PlanRatesWorld _inner = new(new Rates(Bare with { Gives = D(("hide", 100)) }));
        public string? SkillEntity(string key) => _inner.SkillEntity(key);
        public int TechniqueCap(string techniqueId) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == "craft"
            ? [.. _inner.Rows(w, key), new("plain", "Plain", true, 1, 50, 20, D(), D())]
            : _inner.Rows(w, key);
    }

    [Fact]
    public void A_skill_route_without_fights_keeps_the_sampled_baseline_for_the_savings_comparison()
    {
        var rates = new CraftingChoice();
        var options = new SearchOptions { MaxDepth = 0, Loop = new LoopOptions { CombatSuppliers = true },
            Odds = new Rolls(new CombatDrop("hide", [(100, 0.1)])), Luck = LuckLevel.Practical };
        var start = Start();
        var shop = new AnyUpgrades();
        var policy = new RunnablePolicy();
        var goal = new WorldGoal.Xp(Craft, 40);
        var root = HorizonSearch.Solve(start, rates, shop, "craft", goal, policy, options);
        var alts = HorizonSearch.Alternatives(start, rates, shop, "craft", goal, policy, options);
        var (result, _) = HorizonSearch.CompareLoot(root, alts, start, rates, shop, "craft", goal, policy, options);
        Assert.Equal(0.48, result.Baseline.Hours, 8);
        Assert.Equal(2.2, result.BaselineScore, 8);
        Assert.Null(result.Tree);
        Assert.Equal(0.8, result.BestScore, 8);
        Assert.Equal(1.4, result.SavedHours, 8);
        Assert.Equal(1.4, Assert.Single(result.Choices).SavesHours, 8);
    }

    [Fact]
    public void Window_search_can_prefer_a_steady_recipe_over_the_mean_rate_winner()
    {
        var rates = new CraftingChoice();
        var options = new SearchOptions { MaxDepth = 1, Loop = new LoopOptions { CombatSuppliers = true },
            Odds = new Rolls(new CombatDrop("hide", [(100, 0.1)])), Luck = LuckLevel.Practical };
        var result = AdvanceSearch.Solve(Start(), rates, new AnyUpgrades(), ["craft"], 0.8, new RunnablePolicy(), options,
            [new ReferenceGoal("craft", Craft, 1000)]);
        Assert.Equal(0, result.Best!.BaselineSaved, 8);
        Assert.Equal(0.4, result.Best.Saved, 8);
        Assert.Equal("plain", Assert.Single(result.Best.Search.Timeline.Stretches).RowId);
        Assert.Equal(0.4, Assert.Single(result.Best.Search.Choices).SavesHours, 8);
    }

    [Theory]
    [InlineData(false, false, 4, 6)]
    [InlineData(true, false, 3, 5)]
    [InlineData(false, true, 2, 6)]
    public void A_product_from_fighting_can_target_bank_stock_or_new_drops(bool gain, bool free, int kills, int end)
    {
        // Spend a hide every kill to earn a stack of two. Bank targets advance
        // by one per kill, gross targets by two. Free inputs stay in the bank.
        var rates = new PlanRatesWorld(new Rates(Bare with { Costs = D(("hide", 10)) }));
        var odds = new Rolls(new CombatDrop("hide", [(2, 1)]));
        var goal = new ProductGoal("hide", 6, Gain: gain);
        var options = new LoopOptions { IsFree = free ? _ => true : null, WholeActions = true };
        var tree = ForkLoop.Run(Start(("hide", 2)), rates, odds, Key, goal, new ProductionPolicy(options.IsFree, goal), options);
        var run = Assert.Single(tree.Leaves).Run;
        Assert.True(run.Reached);
        Assert.Equal(kills * 0.1, run.Hours, 8);
        Assert.Equal(end, run.End.Bank["hide"].Value, 8);
        Assert.Equal(kills * 2, run.Stretches.Sum(s => s.Gives.GetValueOrDefault("hide")), 8);
        Assert.Equal(kills * 30, run.End.Xp[Hp].Value, 8);
    }

    [GameDataFact]
    public void The_death_roll_uses_configured_slots_and_skips_empty_and_occupied_slots()
    {
        const string bow = "MelvorBase:OakBow", ammo = "MelvorBase:IronArrows", javelin = "MelvorBase:IronJavelin";
        var data = TestEnv.Data;
        var gear = new Dictionary<string, string>
        {
            ["MelvorBase:Weapon"] = bow, ["MelvorBase:Offhand"] = bow, ["MelvorBase:Ammo"] = ammo,
            ["MelvorBase:RingSlot2"] = "MelvorBase:GoldTopazRing", // A catalogue slot outside Combat.EquipmentSlots.
        };
        var l = new CombatLoadout(gear, null, null, [], null);
        var risk = Assert.IsType<CombatDeathPenalty>(CombatFight.DeathPenalty(data, l, new ModifierSet()));
        Assert.False(risk.Protected);
        Assert.Equal(11, risk.Slots);
        Assert.Collection(risk.Items,
            x => Assert.Equal(new EquipmentAtRisk("MelvorBase:Ammo", ammo, true), x),
            x => Assert.Equal(new EquipmentAtRisk("MelvorBase:Weapon", bow, false), x));

        gear.Clear();
        gear["MelvorBase:Weapon"] = javelin;
        Assert.Equal(new EquipmentAtRisk("MelvorBase:Weapon", javelin, true),
            Assert.Single(CombatFight.DeathPenalty(data, l, new ModifierSet())!.Items));
        gear["MelvorBase:Weapon"] = CombatFight.DefaultWeapon;
        Assert.Empty(CombatFight.DeathPenalty(data, l, new ModifierSet())!.Items);
        gear.Clear();
        Assert.Empty(CombatFight.DeathPenalty(data, l, new ModifierSet())!.Items);
    }

    private static CombatSetupInput BowFight(int level = 99)
    {
        const string bow = "MelvorBase:OakBow", ammo = "MelvorBase:IronArrows";
        var data = TestEnv.Data;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => level);
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = bow, ["MelvorBase:Ammo"] = ammo };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        var l = new CombatLoadout(gear, "MelvorBase:Accurate", null, [], null);
        return new CombatSetupInput(data, levels, l, mods, data.Get("Enemy", "MelvorBase:RainbowSlime")!, null, null);
    }

    [GameDataFact]
    public void Protect_item_stops_equipment_loss_but_combat_still_stops_and_the_restart_uses_the_same_rolls()
    {
        var input = BowFight();
        var plain = new CombatEngine(input, 19);
        var protectedFight = new CombatEngine(input with { Loadout = input.Loadout with { Prayers = ["MelvorBase:ProtectItem"] } }, 19);

        foreach (var engine in new[] { plain, protectedFight })
        {
            Assert.Null(engine.Chances.Penalty);
            engine.Run(e => e.Tally.Deaths >= 3, (long)(10 * CombatEngine.TicksPerHour));
            Assert.Equal(3, engine.Tally.Deaths);
            var risk = Assert.IsType<CombatDeathPenalty>(engine.Chances.Penalty);
            var tree = Collect(new CombatDrop("hide", [(1, 1)]), 1,
                fight: Bare with { Chances = engine.Chances }, deaths: engine.Chances.DeathsPerHour);
            var step = Assert.Single(Assert.Single(tree.Leaves).Run.Merged());
            Assert.Equal(engine.Chances.DeathsPerHour, step.DeathsPerHour);
            Assert.Equal(risk, step.DeathPenalty);
        }
        Assert.Equal(plain.Tick, protectedFight.Tick);
        Assert.Equal(plain.Tally.Kills, protectedFight.Tally.Kills);
        Assert.Equal(2, plain.Chances.Penalty!.Items.Count);
        Assert.True(protectedFight.Chances.Penalty!.Protected);
        Assert.Empty(protectedFight.Chances.Penalty.Items);
    }

    [Fact]
    public void The_last_kill_before_a_level_can_cover_the_training_window()
    {
        var table = new CombatDrop("hide", [(10, 0.5)]);
        var stream = new LootRolls(Cursor: 1, Source: "cow", Drop: table, UntilHit: 3);
        var window = new LootRolls.Window(0.8, 0, 20, 0);
        // Planned batch 12, actual cost 10 after three kills. The next level is
        // just after the third kill and before the unneeded fourth.
        var split = stream.Roll("cow", table, 10, 0.31, 12, 0, false, 0, window);
        var straight = stream.Roll("cow", table, 10, 0.8, 12, 0, false, 0, window);
        Assert.True(split.Reached);
        Assert.Equal(0.3, split.Hours, 9);
        Assert.Equal(10, split.Quantity);
        Assert.Equal(straight, split);
    }

    [Theory]
    [InlineData(LuckLevel.Optimistic, 0)]
    [InlineData(LuckLevel.Practical, 3.8)]
    [InlineData(LuckLevel.Paranoid, 0.6)]
    public void One_level_timeline_preserves_every_draw_including_incomplete_fights(LuckLevel luck, double horizon)
    {
        var table = new CombatDrop("hide", [(4, .25), (11, .3)]);
        var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", table.Mean * 10)) }));
        var loop = new LoopOptions
        {
            CombatSuppliers = true, HorizonHours = horizon > 0 ? horizon : double.PositiveInfinity,
        };
        BranchTree Run(LuckLevel? example) => ForkLoop.Run(Start(), rates, new Rolls(table), "craft",
            new WorldGoal.Xp(Craft, 249), new RunnablePolicy(), loop,
            new ForkOptions { SupplyExample = example, CombatSamples = 64 });
        var full = Run(null);
        var compact = Run(luck);
        Assert.Equal(64, compact.LootSamples);
        Assert.Equal(full.HoursAt(luck), compact.HoursAt(luck));
        Assert.Equal(full.ReachedChance, compact.ReachedChance);
        Assert.Equal(full.LootIncomplete, compact.LootIncomplete);
        Assert.Equal(full.Leaves.Select(l => (l.Run.End.Hash, l.Run.Reached, l.Time, l.Probability)),
            compact.Leaves.Select(l => (l.Run.End.Hash, l.Run.Reached, l.Time, l.Probability)));
        Assert.Single(compact.Leaves, l => l.Run.Stretches.Count > 0);
        var expected = full.ExampleAt(luck)!;
        var actual = compact.ExampleAt(luck)!;
        Assert.Equal(expected.End.Hash, actual.End.Hash);
        Assert.Equal(JsonSerializer.Serialize(expected.Stretches), JsonSerializer.Serialize(actual.Stretches));
        Assert.Equal(JsonSerializer.Serialize(expected.Events), JsonSerializer.Serialize(actual.Events));
    }

    [Fact]
    public void Following_replays_the_same_draw_after_supplies_run_short_or_arrive()
    {
        PlanTracker Tracker(bool compact)
        {
            var drops = new CombatDrop("hide", [(10, .5)]);
            var rates = new PlanRatesWorld(new Rates(Bare with { Gives = D(("hide", 50)) }));
            var fight = Assert.Single(rates.Rows(Start(), Key));
            return new PlanTracker(rates, new AnyUpgrades(), "craft", new WorldGoal.Xp(Craft, 100), new RunnablePolicy(),
                new TrackerOptions
                {
                    Fight = (_, _) => new ObservedFight(fight, null, 0, 0),
                    Search = new SearchOptions
                    {
                        MaxDepth = 0, Loop = new LoopOptions { CombatSuppliers = true }, Odds = new Rolls(drops),
                        Fork = new ForkOptions { SupplyExample = compact ? Luck.Default : null, SupplyWorkers = compact ? 3 : 1 },
                    },
                });
        }

        var full = Tracker(false);
        var single = Tracker(true);
        var start = Gathering(0, 20, crafting: true);
        Assert.Equal(full.Adopt(start, []).PlanHours, single.Adopt(start, []).PlanHours);
        foreach (var save in new[] { Gathering(.1, 0, crafting: true), Gathering(.4, 10), Gathering(.8, 20) })
        {
            var expected = full.Observe(save);
            var actual = single.Observe(save);
            Assert.Equal(expected.Next, actual.Next);
            Assert.Equal(expected.PlanHours, actual.PlanHours);
            Assert.Equal(full.Run!.End.Hash, single.Run!.End.Hash);
            Assert.Equal(JsonSerializer.Serialize(full.Run.Stretches), JsonSerializer.Serialize(single.Run.Stretches));
            if (save.World.Stock("hide") < 20)
            {
                Assert.Equal(256, single.Tree!.LootSamples);
                Assert.Single(single.Tree.Leaves, l => l.Run.Stretches.Count > 0);
            }
        }
        Assert.Equal("gloves", single.Run!.Stretches.First().RowId);
    }

    private sealed class HidesAndBuckles : IWorldRates
    {
        // Inputs are gathered in ID order, so hide comes before ironBuckle.
        private readonly IReadOnlyList<PlanRow> _cows = new PlanRatesWorld(new Rates(Bare with
        {
            Gives = D(("hide", 50)), GoldPerHour = 100, FoodHp = new PlanFoodNeed(100, "pie", 20),
        })).Rows(Start(), Key);

        public string? SkillEntity(string k) => k == "craft" ? Craft : k == "mine" ? "T:Mining" : WorldCombat.Entity(k);
        public int TechniqueCap(string id) => 1;
        public (object Setup, string Levels)? SupplyKey(WorldSnapshot world) => (this, "constant");
        public IReadOnlyList<PlanFood> Foods() => [new("pie", 20), new("fish", 10)];
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k) => k switch
        {
            "craft" => [new("belt", "Belt", true, 1, 100, 10, D(("belt", 10)), D(("hide", 20), ("ironBuckle", 2)))],
            "mine" => [new("mine", "Mine", true, 1, 10, 10, D(("ironBuckle", 10)), D())],
            _ => k == Key ? _cows : [],
        };
        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) => id == "ironBuckle"
            ? [new("shop:ironBuckle", PlanRecipe.Shop, "Buy buckle", D(("ironBuckle", 1)), D(), D((UnitCosts.Gold, 20)), true, null, null, D())]
            : [];
    }

    [Fact]
    public void Shared_sources_still_choose_food_and_pay_for_a_buckle_from_each_draws_own_bank()
    {
        // Each kill costs 10 HP of food and pays 10 GP. The first kill
        // can't buy a buckle. After two kills we can buy one. After the
        // third there's no food left for another attempt.
        var start = Start(("pie", 1), ("fish", 1));
        var loop = new LoopOptions { CombatSuppliers = true, WholeActions = true, Suppliers = ["mine"] };
        BranchTree Run(bool shared) => ForkLoop.Run(start, new HidesAndBuckles(),
            new Rolls(new CombatDrop("hide", [(10, .5)])), "craft", new WorldGoal.Xp(Craft, 50),
            new RunnablePolicy(), loop, new ForkOptions { SupplyExample = shared ? Luck.Default : null, SupplyWorkers = 4 });
        var serial = Run(false);
        var compact = Run(true);
        Assert.Equal(256, compact.LootSamples);
        Assert.Equal(serial.Leaves.Select(l => (l.Run.End.Hash, l.Run.Reached, l.Time)),
            compact.Leaves.Select(l => (l.Run.End.Hash, l.Run.Reached, l.Time)));
        Assert.Contains(serial.Leaves, l => l.Run.Reached && l.Run.Stretches.Any(s => s.RowId == "mine"));
        Assert.Contains(serial.Leaves, l => l.Run.Reached && l.Run.Events.Any(e => e.Event is Converted { GoldSpent: 20 }));
        Assert.Contains(compact.Leaves, l => l.Run.Reached && l.Run.End.Stock("fish") == 0);
        Assert.Contains(compact.Leaves, l => !l.Run.Reached && l.Run.End.Stock("pie") == 0 && l.Run.End.Stock("fish") == 0);
    }
}
