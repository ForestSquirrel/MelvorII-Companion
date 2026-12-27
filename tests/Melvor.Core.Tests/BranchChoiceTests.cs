// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>A one-hour opportunity. A gem pays for a tool. Without one, work beats the fallback.</summary>
public class BranchChoiceTests
{
    private const string Skill = "S:Skill", Gem = "S:Gem";
    private static readonly WorldSnapshot Start = new()
    {
        Time = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, Flow.Zero),
        Bank = WorldSnapshot.Empty<Flow>().Add("fuel", new Flow(1)),
    };

    private static readonly WorldGoal Target = new WorldGoal.Xp(Skill, 50);
    private static readonly SearchOptions Options = new()
    {
        Odds = NoOdds.Instance,
        Fork = new ForkOptions { Watch = new HashSet<string> { Gem }, WatchOnce = true },
    };

    private sealed class Rates : IWorldRates
    {
        public string? SkillEntity(string key) => key == "skill" ? Skill : null;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var empty = new Dictionary<string, double>();
            return
            [
                new("dig", "Dig", true, 1, 10, 10, new Dictionary<string, double> { [Gem] = 1 }, new Dictionary<string, double> { ["fuel"] = 1 }),
                new("walk", "Walk", true, 1, 5, 10, empty, empty),
                new("work", "Work", true, 1, 8, 10, empty, empty),
                new("train", "Train", w.ShopPurchases.ContainsKey("tool"), 1, 40, 10, empty, empty),
                new("blocked", "Blocked", true, 1, 200, 10, empty, new Dictionary<string, double> { ["missing"] = 100 }),
            ];
        }
    }

    private sealed class Shop : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string skill) => w.ShopPurchases.ContainsKey("tool") ? [] :
            [new Upgrade("tool", "Tool", new Dictionary<string, double> { [Gem] = 1 }, new Dictionary<string, double>())];
    }

    private sealed class Fallback : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => c.Rows.First(r => r.RowId ==
            (c.World.ShopPurchases.ContainsKey("tool") ? "train" : c.World.Bank["fuel"].Value > 1e-9 ? "dig" : "walk"));
    }

    private static BranchTree Choose(SearchOptions o) =>
        ForkLoop.Optimize(Start, new Rates(), new Shop(), "skill", Target, new Fallback(), [], o);

    [Fact]
    public void The_drop_and_the_miss_choose_different_continuations_from_their_own_inventory()
    {
        var tree = Choose(Options);
        Assert.Equal(1, tree.TotalProbability, 10);
        Assert.Equal(1, tree.ReachedChance, 10);
        Assert.Equal(2, tree.Leaves.Count);
        var hit = Assert.Single(tree.Leaves, l => l.Path.Any(f => f.Event is RareDrop));
        var miss = Assert.Single(tree.Leaves, l => l.Path.Count == 0);
        Assert.Equal(1 - Math.Exp(-1), hit.Probability, 10);
        Assert.Equal(Math.Exp(-1), miss.Probability, 10);
        double at = Competing.ArrivalGivenBefore(1, 1);
        Assert.Equal(at, Assert.Single(hit.Run.Events, e => e.Event is ActionTaken { Id: "tool" }).Hours, 10);
        Assert.Equal(0, hit.Run.End.Bank[Gem].Value, 10);
        Assert.Equal("train", hit.Run.Stretches[^1].RowId);
        Assert.Equal(at + (50 - 10 * at) / 40, hit.Run.Hours, 9);
        Assert.Equal(Math.Pow(1 - 10.0 / 40, 2) * Competing.ArrivalVarianceGivenBefore(1, 1), hit.Time.Variance, 10);
        Assert.Empty(miss.Run.End.ShopPurchases);
        Assert.False(miss.Run.End.Bank.ContainsKey(Gem));
        Assert.Equal("work", miss.Run.Stretches[^1].RowId);
        Assert.Equal(6, miss.Run.Hours, 9);
        Assert.IsType<SearchStep.Buy>(Assert.Single(hit.Decisions).Step);
        Assert.IsType<SearchStep.Run>(Assert.Single(miss.Decisions).Step);
        Assert.Empty(Start.ShopPurchases);
        Assert.Equal(1, Start.Bank["fuel"].Value);
    }

    [Fact]
    public void The_recorded_script_prices_a_pending_purchase_again_after_the_drop()
    {
        var shop = new Shop();
        var o = Options with { UnitHours = new Dictionary<string, double?> { [Gem] = 5 } };
        var buy = new SearchStep.Buy(Assert.Single(shop.Available(Start, Skill)), 5) { Price = o.Price };
        var tree = ForkLoop.Optimize(Start, new Rates(), shop, "skill", Target, new Fallback(), [SearchStep.Same, buy], o);
        var hit = Assert.Single(tree.Leaves, l => l.Path.Count > 0);
        var choice = Assert.Single(hit.Decisions);
        Assert.False(choice.Changed);
        Assert.Equal(0, Assert.IsType<SearchStep.Buy>(choice.Step).DetourHours);
        var miss = Assert.Single(tree.Leaves, l => l.Path.Count == 0);
        Assert.Equal("work", Assert.IsType<SearchStep.Run>(Assert.Single(miss.Decisions).Step).RowId);
        Assert.Equal(5, buy.DetourHours);
    }

    [Fact]
    public void Offline_rewards_wait_for_the_return_and_no_action_is_taken_mid_gap()
    {
        var tree = Choose(Options with { Loop = new LoopOptions { Away = [new AwayPeriod(0, 2)] } });
        Assert.Equal(1, tree.TotalProbability, 10);
        var hit = Assert.Single(tree.Leaves, l => l.Path.Count > 0);
        Assert.Equal(2, Assert.Single(hit.Run.Events, e => e.Event is ActionTaken).Hours);
        Assert.Equal(2, Assert.Single(hit.Decisions).Hours);
        Assert.Equal(0, hit.Time.Variance, 10);
        var miss = Assert.Single(tree.Leaves, l => l.Path.Count == 0);
        Assert.Equal("work", miss.Run.Stretches[^1].RowId);
        Assert.Equal(2, Assert.Single(miss.Decisions).Hours);
        Assert.All(tree.Leaves, l =>
        {
            Assert.All(l.Run.Stretches.Where(s => !s.Online && s.Running), s => Assert.Equal("dig", s.RowId));
            Assert.Equal(1, l.Run.Stretches.Where(s => !s.Online && s.Running).Sum(s => s.Hours), 9);
        });
    }

    [Fact]
    public void Search_returns_the_same_distribution_that_won_at_the_selected_luck_level()
    {
        var search = HorizonSearch.Solve(Start, new Rates(), new Shop(), "skill", Target, new Fallback(), Options);
        var tree = Assert.IsType<BranchTree>(search.Tree);
        Assert.Equal(tree.HoursAt(Options.Luck), search.BestScore, 10);
        Assert.True(search.BestScore < search.BaselineScore);
        // The fallback does not use the drop. The one hour of digging and eight hours of walking are fixed.
        Assert.Equal(9, search.BaselineScore, 9);
        Assert.Contains(tree.Leaves, l => l.Decisions.Any(d => d.Step is SearchStep.Buy));
    }

    private static Observation Dig(double hours, double gems) => new(Start with
    {
        Time = Start.Time.AddHours(hours),
        Xp = Start.Xp.SetItem(Skill, new Flow(Math.Min(hours, 1) * 10)),
        Bank = Start.Bank.SetItem("fuel", new Flow(Math.Max(0, 1 - hours))).SetItem(Gem, new Flow(gems)),
    }, Skill, "dig");

    [Theory]
    [InlineData(0.25, 1, "buy Tool")]
    [InlineData(0.92, 1, "buy Tool")]
    [InlineData(1, 0, "Work")]
    public void Following_uses_the_observed_outcome_once_without_a_second_search(double hours, double gems, string next)
    {
        var tracker = new PlanTracker(new Rates(), new Shop(), "skill", Target, new Fallback(), new TrackerOptions { Search = Options });
        var tree = Choose(Options);
        var first = tracker.Adopt(Dig(0, 0), [], tree);
        Assert.Equal(tree.HoursAt(Options.Luck), first.PlanHours, 9);
        Assert.Equal("Dig", first.Next);
        var before = tracker.Observe(Dig(0.1, 0));
        Assert.False(before.Has(InterruptKind.Resolution));
        Assert.Equal("Dig", before.Next);
        var result = tracker.Observe(Dig(hours, gems));
        Assert.True(result.Has(InterruptKind.Resolution));
        Assert.False(result.Has(InterruptKind.Deviation));
        Assert.False(result.Replanned);
        Assert.Equal(next, result.Next);
        Assert.False(tracker.Observe(Dig(hours, gems)).Has(InterruptKind.Resolution));
        Assert.Equal(0, tracker.Searches);
    }

    [Fact]
    public void A_bank_increase_without_a_drop_in_the_skill_counters_does_not_choose_the_hit()
    {
        var tracker = new PlanTracker(new Rates(), new Shop(), "skill", Target, new Fallback(), new TrackerOptions { Search = Options });
        tracker.Adopt(Dig(0, 0), [], Choose(Options));
        var save = Dig(0.2, 1);
        var result = tracker.Observe(save with { World = save.World with
        {
            Statistics = save.World.Statistics.SetItem(Skill + "ItemGained|" + Gem, 0),
        } });
        Assert.False(result.Has(InterruptKind.Resolution));
        Assert.Equal("Dig", result.Next);
    }

    [Fact]
    public void A_drop_already_spent_on_the_recommended_upgrade_is_not_a_deviation()
    {
        var tracker = new PlanTracker(new Rates(), new Shop(), "skill", Target, new Fallback(), new TrackerOptions { Search = Options });
        tracker.Adopt(Dig(0, 0), [], Choose(Options));
        var used = Dig(0.2, 0).World;
        var result = tracker.Observe(new Observation(used with
        {
            Statistics = used.Statistics.SetItem(Skill + "ItemGained|" + Gem, 1),
            ShopPurchases = used.ShopPurchases.Add("tool", 1),
        }, Skill, "train"));
        Assert.True(result.Has(InterruptKind.Resolution));
        Assert.False(result.Has(InterruptKind.Deviation));
        Assert.False(result.Replanned);
        Assert.Equal("Train", result.Next);
        Assert.Empty(tracker.Steps);
    }

    [Fact]
    public void The_tracked_offline_decision_is_made_on_return_even_if_the_activity_stalled()
    {
        var o = Options with { Loop = new LoopOptions { Away = [new AwayPeriod(0, 2)] } };
        var tracker = new PlanTracker(new Rates(), new Shop(), "skill", Target, new Fallback(), new TrackerOptions { Search = o });
        tracker.Adopt(Dig(0, 0), [], Choose(o));
        var during = tracker.Observe(Dig(0.5, 1));
        Assert.False(during.Has(InterruptKind.Resolution));
        var waiting = Assert.Single(tracker.Tree!.Leaves);
        Assert.Equal(1, waiting.Probability);
        Assert.Equal(1.5, Assert.Single(waiting.Run.Events, e => e.Event is ActionTaken).Hours, 9);
        Assert.Equal(2.5, during.PlanHours, 9);
        Assert.False(tracker.Observe(Dig(1.25, 1)).Has(InterruptKind.Resolution));
        var result = tracker.Observe(Dig(2, 1));
        Assert.True(result.Has(InterruptKind.Resolution));
        Assert.Equal("buy Tool", result.Next);
        Assert.False(result.Replanned);
        Assert.Equal(1, result.PlanHours, 9);
    }

    private sealed class DeathRisk : IWorldOdds
    {
        public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) => ActivityOdds.None with { DeathsPerHour = 0.5 };
    }

    [Fact]
    public void A_later_offline_death_still_affects_the_forecast_after_the_last_watched_drop()
    {
        var o = Options with { Odds = new DeathRisk(), Loop = new LoopOptions { Away = [new AwayPeriod(0.5, 2)] } };
        var tracker = new PlanTracker(new Rates(), new Shop(), "skill", Target, new Fallback(), new TrackerOptions { Search = o });
        tracker.Adopt(Dig(0, 0), [], Choose(o));
        var hit = tracker.Observe(Dig(0.25, 1));
        Assert.Equal("buy Tool", hit.Next);
        Assert.False(hit.Replanned);
        var tree = Assert.IsType<BranchTree>(tracker.Tree);
        Assert.Equal(1, tree.TotalProbability, 9);
        Assert.All(tree.Leaves, leaf =>
        {
            Assert.Empty(leaf.Decisions);
            Assert.DoesNotContain(leaf.Path, f => f.Event is RareDrop);
        });
        Assert.Contains(tree.Leaves, l => l.Path.Any(f => f.Event is Died));
        Assert.Equal(tree.HoursAt(o.Luck), hit.PlanHours, 9);
        Assert.True(hit.PlanHours > tracker.Run!.Hours);
    }

    [Fact]
    public void Partial_offline_saves_do_not_restart_the_cap_or_forget_an_early_return()
    {
        var o = Options with { Loop = new LoopOptions { Away = [new AwayPeriod(0, 2)], OfflineCapHours = 0.75 } };
        var tracker = new PlanTracker(new Rates(), new Shop(), "skill", Target, new Fallback(), new TrackerOptions { Search = o });
        tracker.Adopt(Dig(0, 0), [], Choose(o));
        tracker.Observe(Dig(0.5, 0));
        Assert.Equal(1 - Math.Exp(-0.25), tracker.Tree!.Leaves.Where(l => l.Path.Count > 0).Sum(l => l.Probability), 9);
        var cap = tracker.Observe(Dig(0.75, 1));
        Assert.False(cap.Has(InterruptKind.Resolution));
        Assert.DoesNotContain(Assert.Single(tracker.Tree.Leaves).Run.Stretches, s => s.Running && !s.Online);
        var back = Dig(0.75, 1);
        var early = tracker.Observe(back with { World = back.World with
        {
            Time = Start.Time.AddHours(1.2),
            Statistics = back.World.Statistics.SetItem(Skill + "OfflineTimeSpent", 0.75 * 3.6e6),
        } });
        Assert.True(early.Has(InterruptKind.Resolution));
        Assert.Equal("buy Tool", early.Next);
        Assert.Equal((50 - 7.5) / 40, early.PlanHours, 9);
        Assert.DoesNotContain(tracker.Run!.Stretches, s => !s.Online);
        Assert.Equal(0, tracker.Searches);
    }

    [Fact]
    public void Only_an_obtainable_last_unit_can_trigger_a_one_off_upgrade_watch()
    {
        var rows = new Rates().Rows(Start, "skill");
        var tool = Assert.Single(new Shop().Available(Start, Skill));
        Assert.Equal(Gem, Assert.Single(ForkOptions.UpgradeDrops(Start, rows, [tool])));
        Assert.Empty(ForkOptions.UpgradeDrops(Dig(0, 1).World, rows, [tool]));
        Assert.Empty(ForkOptions.UpgradeDrops(Start, rows.Where(r => r.RowId != "dig").ToList(), [tool]));
        Assert.Empty(ForkOptions.UpgradeDrops(Start, rows,
        [
            tool with { Items = new Dictionary<string, double> { [Gem] = 2 } },
            tool with { Items = new Dictionary<string, double> { [Gem] = 1, ["missing"] = 1 } },
            tool with { Currencies = new Dictionary<string, double> { ["gold"] = 1 } },
        ]));
    }

    [Fact]
    public void No_budget_keeps_the_fixed_baseline_and_its_forks()
    {
        var o = Options with { Budget = TimeSpan.Zero };
        var result = HorizonSearch.Solve(Start, new Rates(), new Shop(), "skill", Target, new Fallback(), o);
        Assert.True(result.OutOfTime);
        Assert.Equal(result.BaselineScore, result.BestScore);
        var tree = Assert.IsType<BranchTree>(result.Tree);
        Assert.Equal(1, tree.TotalProbability, 10);
        Assert.Equal(2, tree.Leaves.Count);
        Assert.All(tree.Leaves, l => Assert.Empty(l.Decisions));
        var partial = Choose(o);
        Assert.True(partial.OutOfTime);
        Assert.Equal(1, partial.TotalProbability, 10);
        Assert.Equal(1, partial.FoldedChance, 10);
    }

    private sealed class SlowerSource : IWorldRates
    {
        public string? SkillEntity(string key) => Skill;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
            [.. new Rates().Rows(w, key).Where(r => r.RowId != "blocked").Select(r => r.RowId == "dig" ? r with { XpPerHour = 4 } : r)];
    }

    [Fact]
    public void The_opening_can_trade_XP_for_a_drop_only_when_it_beats_the_baseline_at_the_selected_luck()
    {
        SearchResult Plan(LuckLevel luck) => HorizonSearch.Solve(Start, new SlowerSource(), new Shop(), "skill",
            Target, new RunnablePolicy(), Options with { TopRows = 1, Beam = 2, Luck = luck });
        var gamble = Plan(LuckLevel.Optimistic);
        var safe = Plan(LuckLevel.Paranoid);
        Assert.Equal("dig", gamble.Timeline.Stretches[0].RowId);
        Assert.True(gamble.Best.Hours > gamble.Baseline.Hours);
        Assert.True(gamble.SavedHours > 0);
        Assert.Equal(gamble.BaselineScore - gamble.Tree!.HoursAt(LuckLevel.Optimistic), gamble.SavedHours, 10);
        Assert.Equal("work", safe.Timeline.Stretches[0].RowId);
        Assert.Equal(safe.BaselineScore, safe.BestScore);
        Assert.Empty(safe.Steps);
    }

    [Fact]
    public void An_early_horizon_still_allows_the_drop_to_finish_the_goal()
    {
        var tree = Choose(Options with { Loop = new LoopOptions { HorizonHours = 2 } });
        Assert.Equal(1 - Math.Exp(-1), tree.ReachedChance, 9);
        Assert.Equal(tree.ReachedChance, tree.ChanceBy(100), 9);
        Assert.True(double.IsFinite(tree.HoursAt(LuckLevel.Optimistic)));
        Assert.True(double.IsPositiveInfinity(tree.HoursAt(LuckLevel.Practical)));
        Assert.All(tree.Leaves, l => Assert.InRange(l.Run.Hours, 0, 2));
    }

    private sealed class LevelShop : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string skill) =>
            w.Xp[Skill].Value >= ExperienceTable.XpForLevel(2) && !w.ShopPurchases.ContainsKey("tool")
                ? [new Upgrade("tool", "Tool", new Dictionary<string, double>(), new Dictionary<string, double>())] : [];
    }

    [Fact]
    public void A_new_offer_can_close_a_miss_window_even_when_a_level_unlocks_no_rows()
    {
        double level = ExperienceTable.XpForLevel(2);
        var w = Start with { Xp = Start.Xp.SetItem(Skill, new Flow(level - 5)) };
        var tree = ForkLoop.Optimize(w, new Rates(), new LevelShop(), "skill", new WorldGoal.Xp(Skill, level + 30),
            new Fallback(), [], Options);
        var miss = Assert.Single(tree.Leaves, l => l.Path.Count == 0);
        var choice = Assert.Single(miss.Decisions);
        Assert.Equal(0.5, choice.Hours, 10);
        Assert.IsType<SearchStep.Buy>(choice.Step);
        Assert.Equal("train", miss.Run.Stretches[^1].RowId);
        Assert.Equal(1.25, miss.Run.Hours, 9);

        var tracker = new PlanTracker(new Rates(), new LevelShop(), "skill", new WorldGoal.Xp(Skill, level + 30),
            new Fallback(), new TrackerOptions { Search = Options });
        tracker.Adopt(new Observation(w, Skill, "dig"), [], tree);
        Observation At(double hour, double xp) => new(w with
        {
            Time = w.Time.AddHours(hour), Xp = w.Xp.SetItem(Skill, new Flow(xp)),
            Bank = w.Bank.SetItem("fuel", new Flow(1 - hour)),
        }, Skill, "dig");
        var delayed = tracker.Observe(At(0.55, level - 1));
        Assert.False(delayed.Has(InterruptKind.Resolution));
        Assert.Equal("Dig", delayed.Next);
        Assert.Equal(0.1, Assert.Single(tracker.Tree!.Leaves, l => l.Path.Count == 0).Decisions[0].Hours, 9);
        var early = tracker.Observe(At(0.63, level));
        Assert.True(early.Has(InterruptKind.Resolution));
        Assert.Equal("buy Tool", early.Next);
        Assert.Equal(0.75, early.PlanHours, 9);
        Assert.Equal(0, tracker.Searches);
    }

    // On missing the first drop, a second gamble pays off 63% of the time. Safe work
    // always finishes by hour six. Missing the second drop leaves too little time.
    internal sealed class SecondChance(double ticketsPerHour = 1) : IWorldRates, IActivityPolicy
    {
        public WorldSnapshot Initial { get; } = Start with { Bank = Start.Bank.Add("ticket", new Flow(ticketsPerHour)) };
        public SearchOptions Settings { get; } = Options with
        {
            Fork = Options.Fork with { Watch = new HashSet<string> { "first", Gem } },
            Loop = new LoopOptions { HorizonHours = 6.05 }, Luck = LuckLevel.Optimistic,
        };
        public BranchTree Plan(SearchOptions o) => ForkLoop.Optimize(Initial, this, new Shop(), "skill", Target, this, [], o);
        public PlanTracker Tracker(SearchOptions o) => new(this, new Shop(), "skill", Target, this, new TrackerOptions { Search = o });

        public string? SkillEntity(string key) => Skill;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var rows = new Rates().Rows(w, key).Where(r => r.RowId is "dig" or "work" or "train").ToList();
            rows[0] = rows[0] with { Gives = new Dictionary<string, double> { ["first"] = 1 } };
            rows.Add(new("risk", "Risk", w.Bank["fuel"].Value < 1e-9, 1, 3, 10,
                new Dictionary<string, double> { [Gem] = 1 }, new Dictionary<string, double> { ["ticket"] = ticketsPerHour }));
            return rows;
        }
        public PlanRow? Choose(Choice c) => c.Rows.First(r => r.RowId ==
            (c.World.ShopPurchases.ContainsKey("tool") ? "train" : c.World.Bank["fuel"].Value > 1e-9 ? "dig" : "work"));
    }

    [Fact]
    public void A_later_gamble_is_scored_at_the_chosen_luck_within_its_parent()
    {
        var rates = new SecondChance();
        var gamble = rates.Plan(rates.Settings);
        var safe = rates.Plan(rates.Settings with { Luck = LuckLevel.Practical });
        Assert.Equal(1, gamble.TotalProbability, 10);
        Assert.Equal(1, safe.TotalProbability, 10);
        var winners = gamble.Leaves.Where(l => l.Decisions.Count > 1).ToList();
        Assert.Equal(2, winners.Count);
        Assert.All(winners, l => Assert.Equal("risk", Assert.IsType<SearchStep.Run>(l.Decisions[0].Step).RowId));
        Assert.IsType<SearchStep.Buy>(Assert.Single(winners, l => l.Run.Reached).Decisions[1].Step);
        Assert.Equal(1 - Math.Exp(-2), gamble.ReachedChance, 9);
        Assert.Equal(1, safe.ReachedChance, 9);
        Assert.DoesNotContain(safe.Leaves, l => l.Run.Stretches.Any(s => s.RowId == "risk"));
    }

    [Theory]
    [InlineData(1, 5, 0)]
    [InlineData(2, 5, 0)]
    [InlineData(3, 5, 0)]
    [InlineData(5, 1, 0)]
    [InlineData(100, 0, 0)]
    [InlineData(100, 5, 0.5)]
    public void Limited_search_keeps_the_probability_of_all_outcomes(int nodes, int depth, double epsilon)
    {
        var tree = Choose(Options with { Fork = Options.Fork with { MaxNodes = nodes, MaxDepth = depth, Epsilon = epsilon } });
        Assert.InRange(tree.Nodes, 1, nodes);
        Assert.InRange(tree.MaxDepth, 0, depth);
        Assert.Equal(1, tree.TotalProbability, 10);
        Assert.Equal(1, tree.ReachedChance, 10);
    }

    [Fact]
    public void A_fixed_upgrade_that_beats_a_timed_out_search_with_a_watch_is_followed()
    {
        var o = Options with { Budget = TimeSpan.Zero, UnitHours = new Dictionary<string, double?> { [Gem] = 1 } };
        var rates = new Rates();
        var shop = new Shop();
        var fallback = new Fallback();
        var search = HorizonSearch.Solve(Start, rates, shop, "skill", Target, fallback, o);
        Assert.True(search.OutOfTime);
        Assert.Equal(9, search.BestScore, 9);
        var alts = HorizonSearch.Alternatives(Start, rates, shop, "skill", Target, fallback, o);
        var (result, compared) = HorizonSearch.CompareLoot(search, alts, Start, rates, shop, "skill", Target, fallback, o);
        var buy = Assert.IsType<SearchStep.Buy>(Assert.Single(result.Steps));
        Assert.Equal("tool", buy.Upgrade.Id);
        Assert.Equal(2.25, result.BestScore, 9);
        Assert.Equal(6.75, Assert.Single(result.Choices).SavesHours, 9);
        Assert.All(compared.Where(a => a.Reached), a => Assert.True(a.Hours >= result.BestScore - 1e-9));
        Assert.Equal(result.BestScore, result.Tree!.HoursAt(o.Luck), 9);
        Assert.Equal("train", result.Timeline.Stretches.First(s => s.Running).RowId);
        var action = Assert.IsType<ActionTaken>(result.Timeline.InitialAction());
        Assert.Equal(1, action.ItemCosts![Gem]);
        var tracker = new PlanTracker(rates, shop, "skill", Target, fallback, new TrackerOptions { Search = o });
        var report = tracker.Adopt(Dig(0, 0), result.Steps, result.Tree);
        Assert.Contains("Tool", report.Next);
        Assert.Equal(result.BestScore, report.PlanHours, 9);
    }

    private sealed class FindToUnlock : IWorldRates
    {
        public string? SkillEntity(string key) => Skill;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
            [.. new SlowerSource().Rows(w, key).Select(r => r.RowId == "train"
                ? r with { Unlocked = w.Bank.GetValueOrDefault(Gem).Value >= 1 } : r)];
    }

    [Theory]
    [InlineData(LuckLevel.Optimistic, "dig")]
    [InlineData(LuckLevel.Paranoid, "work")]
    public void An_opening_that_only_sometimes_unlocks_training_has_to_win_at_the_requested_chance(LuckLevel luck, string best)
    {
        var o = Options with { Budget = TimeSpan.Zero, Luck = luck };
        var rates = new FindToUnlock();
        var shop = new AnyUpgrades();
        var fallback = new RunnablePolicy();
        var search = HorizonSearch.Solve(Start, rates, shop, "skill", Target, fallback, o);
        var alts = HorizonSearch.Alternatives(Start, rates, shop, "skill", Target, fallback, o);
        var dig = Assert.Single(alts, a => a.Step is SearchStep.Run { RowId: "dig" });
        Assert.Equal(2.15, dig.Hours, 9); // The mean gives one gem just as the fuel runs out.
        var (result, compared) = HorizonSearch.CompareLoot(search, alts, Start, rates, shop, "skill", Target, fallback, o);
        var tree = ForkLoop.Run(Start, rates, o.Odds!, "skill", Target,
            HorizonSearch.Follow([dig.Step], fallback, shop, Skill), o.Loop, o.Fork);
        Assert.Equal(2, tree.Leaves.Count);
        Assert.Equal(Math.Exp(-1), Assert.Single(tree.Leaves, l => l.Path.Count == 0).Probability, 10);
        Assert.Equal(tree.HoursAt(luck), Assert.Single(compared, a => a.Step == dig.Step).Hours, 9);
        Assert.Equal(best, result.Timeline.Stretches[0].RowId);
        Assert.Equal(result.BestScore, result.Tree!.HoursAt(luck), 9);
    }
}
