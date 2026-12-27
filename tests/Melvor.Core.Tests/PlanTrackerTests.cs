// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>Interrupts (EVENT_WORLD_MODEL §4.9, Phase 7) on hand-made rates and saves.</summary>
public class PlanTrackerTests
{
    private const string Skill = "S:Skill";

    /// <summary>"chop" 100 XP/h (1 XP an action), a log an action, an ore an hour; "slow" 60 XP/h; "fast" 300 XP/h from level 10.</summary>
    private sealed class Rates : IWorldRates
    {
        public string? SkillEntity(string k) => k == "skill" ? Skill : null;
        public int TechniqueCap(string t) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var none = new Dictionary<string, double>();
            int level = ExperienceTable.LevelFromXp(w.Xp.TryGetValue(Skill, out var f) ? f.Value : 0);
            return
            [
                new("chop", "Chop", true, 1, 100, 100, new Dictionary<string, double> { ["log"] = 100 }, new Dictionary<string, double> { ["ore"] = 1 }),
                new("slow", "Slow", true, 1, 60, 60, none, none),
                new("fast", "Fast", level >= 10, 10, 300, 100, none, none),
            ];
        }
    }

    private sealed class NoShop : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity) => [];
    }

    private static readonly DateTime T0 = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

    private static WorldSnapshot At(double hours, double xp, double ore, double log = 0, double gem = 0) => new()
    {
        Time = T0.AddHours(hours),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, new Flow(xp)),
        Bank = WorldSnapshot.Empty<Flow>().Add("ore", new Flow(ore)).Add("log", new Flow(log)).Add("gem", new Flow(gem)),
    };

    private static Observation Doing(WorldSnapshot w, string row) => new(w, Skill, row);

    private static readonly WorldGoal Goal = new WorldGoal.Xp(Skill, 2_000);

    private static PlanTracker Tracker(TrackerOptions? o = null) => new(new Rates(), new NoShop(), "skill", Goal, new FastestPolicy(), o);

    [Fact]
    public void On_plan_within_tolerance_resyncs_silently()
    {
        var t = Tracker();
        var start = t.Start(Doing(At(0, 0, 1000), "chop"));
        Assert.Equal("Chop", start.Next);
        var r = t.Observe(Doing(At(1, 100.5, 999, 100), "chop"));
        Assert.True(r.Silent, string.Join("; ", r.Interrupts));
        Assert.Contains(r.Interrupts, i => i.Key == Skill && i.Predicted is 100);
        Assert.False(r.Replanned);
        Assert.Equal("Chop", r.Next);
        Assert.Equal(1, t.Searches);
        // The plan rebased on the save: 1,899.5 XP left at 100 XP/h to level 10, then 300.
        Assert.Equal((ExperienceTable.XpForLevel(10) - 100.5) / 100 + (2_000 - ExperienceTable.XpForLevel(10)) / 300.0, r.PlanHours, 6);
    }

    [Fact]
    public void Progress_off_the_prediction_is_drift_and_is_logged()
    {
        string log = Path.Combine(Path.GetTempPath(), $"drift-{Guid.NewGuid():N}.jsonl");
        try
        {
            var t = Tracker(new TrackerOptions { DriftLogPath = log });
            t.Start(Doing(At(0, 0, 1000), "chop"));
            var r = t.Observe(Doing(At(1, 120, 999, 100), "chop"));
            var d = Assert.Single(r.Interrupts, i => i.Kind == InterruptKind.Drift);
            Assert.Equal(100, d.Predicted);
            Assert.Equal(120, d.Observed);
            Assert.False(r.Replanned);
            var e = Assert.Single(t.Drift);
            Assert.Equal(0.2, e.Relative, 9);
            Assert.Single(File.ReadAllLines(log));
        }
        finally { File.Delete(log); }
    }

    [Fact]
    public void A_decision_that_fired_is_a_milestone_and_the_plan_goes_on()
    {
        var t = Tracker();
        t.Start(Doing(At(0, 0, 1000), "chop"));
        double l10 = ExperienceTable.XpForLevel(10);
        var r = t.Observe(Doing(At(12, l10 + 0.46 * 300, 1000 - l10 / 100, l10), "fast"));
        Assert.Contains(r.Interrupts, i => i is { Kind: InterruptKind.Milestone, What: "level 10" });
        Assert.Contains(r.Interrupts, i => i is { Kind: InterruptKind.Milestone } && i.What.StartsWith("switched to Fast", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Interrupts, i => i.Kind == InterruptKind.Deviation);
        Assert.False(r.Replanned);
        Assert.Equal("Fast", r.Next);
    }

    [Fact]
    public void Another_activity_replans_once_and_the_plan_stays_when_it_is_no_better()
    {
        var t = Tracker();
        t.Start(Doing(At(0, 0, 1000), "chop"));
        var r = t.Observe(Doing(At(1, 60, 1000), "slow"));
        Assert.Contains(r.Interrupts, i => i.Kind == InterruptKind.Deviation && i.What.Contains("the plan says Chop", StringComparison.Ordinal));
        Assert.True(r.Replanned);
        Assert.False(r.Switched);
        Assert.Contains("switching needs", r.Why, StringComparison.Ordinal);
        Assert.Equal("Chop", r.Next);
        Assert.Equal(2, t.Searches);
        // Still on the other activity: the same deviation, no new search.
        var again = t.Observe(Doing(At(1 + 10 / 3600.0, 60 + 1 / 6.0, 1000), "slow"));
        Assert.Contains(again.Interrupts, i => i.Kind == InterruptKind.Deviation);
        Assert.False(again.Replanned);
        Assert.Equal(2, t.Searches);
        Assert.Equal("Chop", again.Next);
    }

    [Fact]
    public void A_deviation_that_makes_another_plan_clearly_faster_switches()
    {
        // 5 ore: chop for 5 h, then slow (the search's step at the stall).
        var t = Tracker();
        var s = t.Start(Doing(At(0, 0, 5), "chop"));
        Assert.Contains(t.Steps, x => x is SearchStep.Run { RowId: "slow" });
        var r6 = t.Observe(Doing(At(6, 560, 0, 500), "slow"));
        Assert.DoesNotContain(r6.Interrupts, i => i.Kind == InterruptKind.Deviation);
        Assert.Equal("Slow", r6.Next);
        // The player buys 1,000 ore: chop is back, and saves hours over slow.
        var r7 = t.Observe(Doing(At(7, 620, 1000, 500), "slow"));
        Assert.Contains(r7.Interrupts, i => i.Kind == InterruptKind.Deviation && i.Key == "ore");
        Assert.True(r7.Replanned);
        Assert.True(r7.Switched, r7.Why);
        Assert.Equal("Chop", r7.Next);
        Assert.Contains("the new plan saves", r7.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_watched_rare_drop_is_a_resolution_without_a_replan()
    {
        var t = Tracker(new TrackerOptions { Search = new SearchOptions { Fork = new ForkOptions { Watch = new HashSet<string> { "gem" } } } });
        t.Start(Doing(At(0, 0, 1000), "chop"));
        var r = t.Observe(Doing(At(1, 100, 999, 100, gem: 1), "chop"));
        Assert.Contains(r.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: "gem" });
        Assert.False(r.Replanned);
        Assert.Equal(1, t.Searches);
    }

    private const string Gem = "S:Gem";
    private static readonly BranchChoiceTests.SecondChance Gamble = new();

    private static Observation Playing(double hours, double xp, string row, double tickets = 1, bool hit = false, bool bought = false)
    {
        var start = Gamble.Initial;
        return Doing(start with
        {
            Time = start.Time.AddHours(hours),
            Xp = start.Xp.SetItem(Skill, new Flow(xp)),
            Bank = start.Bank.SetItem("fuel", new Flow(Math.Max(0, 1 - hours))).SetItem("ticket", new Flow(tickets))
                .SetItem(Gem, new Flow(hit && !bought ? 1 : 0)),
            Statistics = start.Statistics.SetItem(Skill + "ItemGained|" + Gem, hit ? 1 : 0),
            ShopPurchases = bought ? start.ShopPurchases.Add("tool", 1) : start.ShopPurchases,
        }, row);
    }

    private static PlanTracker FollowGamble(SearchOptions? options = null)
    {
        var o = options ?? Gamble.Settings;
        var tracker = Gamble.Tracker(o);
        tracker.Adopt(Playing(0, 0, "dig"), [], Gamble.Plan(o));
        return tracker;
    }

    [Fact]
    public void A_miss_keeps_both_outcomes_of_the_next_drop_and_scores_only_the_time_still_ahead()
    {
        var tracker = FollowGamble();
        var original = tracker.Tree!;
        var first = Playing(1, 10.1, "risk");
        var miss = tracker.Observe(first);
        Assert.Equal("Risk", miss.Next);
        Assert.False(miss.Has(InterruptKind.Deviation));
        Assert.Contains(miss.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: "first", Observed: 0 });
        var tree = Assert.IsType<BranchTree>(tracker.Tree);
        Assert.Equal(2, tree.Leaves.Count);
        Assert.Equal(1, tree.TotalProbability, 10);
        Assert.Equal(1 - Math.Exp(-1), tree.ReachedChance, 10);
        Assert.Equal(tree.HoursAt(Gamble.Settings.Luck), miss.PlanHours, 10);
        Assert.All(tree.Leaves, leaf =>
        {
            Assert.Same(first.World, leaf.Run.Start);
            var decision = Assert.Single(leaf.Decisions);
            Assert.Equal("risk", Assert.Single(decision.Windows).RowId);
            Assert.Equal(0, decision.Windows[0].From);
            Assert.Equal(1, decision.Windows[0].Until, 10);
        });
        var win = Assert.Single(tree.Leaves, l => l.Run.Reached);
        double at = Competing.ArrivalGivenBefore(1, 1);
        Assert.Equal(at, Assert.Single(win.Path).Hours, 10);
        Assert.Equal((50 - 10.1 - at * 3) / 40, win.Decisions[0].RemainingHours, 9);
        Assert.Equal(5.05, Assert.Single(tree.Leaves, l => !l.Run.Reached).Run.Hours, 9);
        Assert.Equal(3, original.Leaves.Count);
        Assert.False(tracker.Observe(first).Has(InterruptKind.Resolution));
        Assert.Same(tree, tracker.Tree);

        // Half the ticket is left. Fewer than half the paths can now make the original deadline.
        var later = tracker.Observe(Playing(1.5, 11.6, "risk", 0.5));
        Assert.False(later.Has(InterruptKind.Resolution));
        Assert.Equal(1 - Math.Exp(-0.5), tracker.Tree!.ReachedChance, 10);
        Assert.True(double.IsPositiveInfinity(later.PlanHours));
        Assert.Equal("Risk", later.Next);
        var hit = tracker.Observe(Playing(1.7, 12.2, "risk", 0.3, hit: true));
        Assert.Contains(hit.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: Gem, Observed: 1 });
        Assert.Equal("buy Tool", hit.Next);
        Assert.Equal((50 - 12.2) / 40, hit.PlanHours, 9);
        var equipped = tracker.Observe(Playing(1.8, 16.2, "train", 0.3, hit: true, bought: true));
        Assert.False(equipped.Has(InterruptKind.Resolution));
        Assert.Equal("Train", equipped.Next);
        Assert.Equal((50 - 16.2) / 40, equipped.PlanHours, 9);
        Assert.Equal(0, tracker.Searches);

        var deviation = tracker.Observe(Playing(1.9, 17, "work", 0.3, hit: true, bought: true));
        Assert.True(deviation.Replanned);
        Assert.Equal(1, tracker.Searches);
    }

    [Theory]
    [InlineData(true, false, "risk", "buy Tool")]
    [InlineData(true, true, "train", "Train")]
    [InlineData(false, false, "work", "Work")]
    public void One_delayed_save_can_confirm_a_miss_and_the_next_outcome_in_order(bool hit, bool bought, string row, string next)
    {
        var tracker = FollowGamble();
        var save = hit ? Playing(1.4, 11.2, row, 0.6, true, bought) : Playing(2.1, 13.8, row, 0);
        var report = tracker.Observe(save);
        var resolutions = report.Interrupts.Where(i => i.Kind == InterruptKind.Resolution).ToArray();
        Assert.Equal(2, resolutions.Length);
        Assert.Equal("first", resolutions[0].Key);
        Assert.Equal(1, resolutions[0].Hours, 9);
        Assert.Equal(Gem, resolutions[1].Key);
        Assert.Equal(hit ? 1 : 0, resolutions[1].Observed);
        Assert.True(resolutions[0].Hours <= resolutions[1].Hours);
        Assert.False(report.Has(InterruptKind.Deviation));
        Assert.Equal(next, report.Next);
        if (hit) Assert.Equal((50 - 11.2) / 40, report.PlanHours, 9);
        else Assert.True(double.IsPositiveInfinity(report.PlanHours));
        Assert.False(tracker.Observe(save).Has(InterruptKind.Resolution));
        Assert.Equal(0, tracker.Searches);
    }

    private sealed class OccasionalDouble : IWorldOdds
    {
        public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) =>
            new(new Dictionary<string, double> { [Gem] = 1.01 }, 0);
    }

    [Fact]
    public void One_item_already_equipped_counts_even_when_the_estimated_stack_exceeds_one()
    {
        var tracker = FollowGamble(Gamble.Settings with { Odds = new OccasionalDouble() });
        tracker.Observe(Playing(1, 10, "risk"));
        var result = tracker.Observe(Playing(1.25, 10.75, "train", 0.75, hit: true, bought: true));
        Assert.Equal("Train", result.Next);
        Assert.Contains(result.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: Gem, Observed: 1 });
        Assert.False(result.Replanned);
        Assert.Equal(0, tracker.Searches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_offline_stall_holds_until_return_and_the_next_chance_is_still_live(bool intermediateSave)
    {
        var o = Gamble.Settings with { Loop = new LoopOptions { Away = [new AwayPeriod(0, 2)], HorizonHours = 7.05 } };
        var tracker = FollowGamble(o);
        if (intermediateSave)
        {
            var gap = tracker.Observe(Playing(1.5, 10, "dig"));
            Assert.False(gap.Has(InterruptKind.Resolution));
            Assert.False(gap.Replanned);
            Assert.All(tracker.Tree!.Leaves, leaf =>
            {
                Assert.DoesNotContain(leaf.Run.Stretches, s => !s.Online && s.Running);
                Assert.True(leaf.Decisions[0].OnReturn);
                Assert.Equal(0.5, leaf.Decisions[0].Hours, 9);
            });
        }
        var back = Playing(2, 10, "dig");
        var returned = tracker.Observe(intermediateSave ? back : new Observation(back.World, null, null));
        Assert.Equal("Risk", returned.Next);
        Assert.Contains(returned.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: "first", Observed: 0 });
        Assert.Equal(1, tracker.Tree!.TotalProbability, 10);
        Assert.Equal(1 - Math.Exp(-1), tracker.Tree.ReachedChance, 10);
        var hit = tracker.Observe(Playing(2.2, 10.6, "risk", 0.8, hit: true));
        Assert.Equal("buy Tool", hit.Next);
        Assert.Contains(hit.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: Gem, Observed: 1 });
        Assert.Equal(0, tracker.Searches);
    }

    [Fact]
    public void The_remaining_stock_controls_the_opportunity_even_if_the_wall_clock_passed_its_end()
    {
        var tracker = FollowGamble();
        var later = Playing(1.1, 9, "dig");
        var slower = later.World with
        {
            Bank = later.World.Bank.SetItem("fuel", new Flow(0.1)),
            Statistics = later.World.Statistics.SetItem(Skill + "OnlineTimeSpent", 0.9 * 3.6e6),
        };
        var wait = tracker.Observe(Doing(slower, "dig"));
        Assert.Equal("Dig", wait.Next);
        Assert.False(wait.Has(InterruptKind.Resolution));
        var firstHit = Assert.Single(tracker.Tree!.Leaves, l => l.Decisions[0].Windows.Any(v => v.Dropped == "first"));
        Assert.Equal(1 - Math.Exp(-0.1), firstHit.Probability, 10);
        var end = Playing(1.18, 10, "risk", 0.8);
        var miss = tracker.Observe(end with { World = end.World with
        {
            Statistics = end.World.Statistics.SetItem(Skill + "OnlineTimeSpent", 0.98 * 3.6e6),
        } });
        Assert.Equal("Risk", miss.Next);
        Assert.Contains(miss.Interrupts, i => i is { Kind: InterruptKind.Resolution, Key: "first", Observed: 0 });
        Assert.Equal(1 - Math.Exp(-0.8), tracker.Tree.ReachedChance, 10);
        Assert.Equal(0, tracker.Searches);
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(350, true)]
    public void Delayed_saves_account_for_supplies_spent_after_switching_on_a_miss(double left, bool deviation)
    {
        var many = new BranchChoiceTests.SecondChance(ticketsPerHour: 100);
        var tracker = many.Tracker(many.Settings);
        tracker.Adopt(Doing(many.Initial, "dig"), [], many.Plan(many.Settings));
        var report = tracker.Observe(Playing(1.8, 12.4, "risk", left, hit: true));
        Assert.Equal(2, report.Interrupts.Count(i => i.Kind == InterruptKind.Resolution));
        Assert.Equal(deviation, report.Interrupts.Any(i => i.Kind == InterruptKind.Deviation && i.Key == "ticket"));
        Assert.Equal(deviation, report.Replanned);
    }

    private sealed class Tools : IWorldRates, IUpgradeSource
    {
        public string? SkillEntity(string key) => Skill;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var empty = new Dictionary<string, double>();
            return
            [
                new("dig", "Dig", true, 1, 10, 10, new Dictionary<string, double> { ["a"] = 1 }, empty),
                new("cut", "Cut", w.ShopPurchases.ContainsKey("first"), 1, 20, 10, new Dictionary<string, double> { ["b"] = 1 }, empty),
                new("train", "Train", w.ShopPurchases.ContainsKey("second"), 1, 40, 10, empty, empty),
            ];
        }
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string entity) => !w.ShopPurchases.ContainsKey("first")
            ? [new Upgrade("first", "First", new Dictionary<string, double> { ["a"] = 1 }, new Dictionary<string, double>())]
            : !w.ShopPurchases.ContainsKey("second")
                ? [new Upgrade("second", "Second", new Dictionary<string, double> { ["b"] = 1 }, new Dictionary<string, double>())] : [];
    }

    [Theory]
    [InlineData(0.4, false)]
    [InlineData(2, true)]
    public void Two_drops_can_fund_successive_upgrades_between_saves(double hours, bool spentSecond)
    {
        var tools = new Tools();
        var o = new SearchOptions { Odds = NoOdds.Instance, Fork = new ForkOptions { Watch = new HashSet<string> { "a", "b" }, WatchOnce = true } };
        var tracker = new PlanTracker(tools, tools, "skill", new WorldGoal.Xp(Skill, 50), new FastestPolicy(), new TrackerOptions { Search = o });
        var start = At(0, 0, 0);
        tracker.Start(Doing(start, "dig"));
        var purchases = start.ShopPurchases.Add("first", 1);
        var save = At(hours, hours * 15, 0) with
        {
            Statistics = start.Statistics.Add(Skill + "ItemGained|a", 1).Add(Skill + "ItemGained|b", 1),
            ShopPurchases = spentSecond ? purchases.Add("second", 1) : purchases,
            Bank = start.Bank.Add("b", new Flow(spentSecond ? 0 : 1)),
        };
        var result = tracker.Observe(Doing(save, spentSecond ? "train" : "cut"));
        Assert.Equal(["a", "b"], result.Interrupts.Where(i => i.Kind == InterruptKind.Resolution).Select(i => i.Key));
        Assert.False(result.Replanned);
        Assert.Equal(spentSecond ? "Train" : "buy Second", result.Next);
        Assert.Equal((50 - hours * 15) / 40, result.PlanHours, 9);
        Assert.Equal(1, tracker.Searches);
    }

    [Fact]
    public void An_offline_gap_is_played_forward_and_a_stall_in_it_is_a_milestone()
    {
        var t = Tracker();
        var b = At(0, 0, 3) with { Statistics = WorldSnapshot.Empty<double>().Add(Skill + "OnlineTimeSpent", 0).Add(Skill + "OfflineTimeSpent", 0) };
        t.Start(Doing(b, "chop"));
        // Five hours away; the game ran chop offline until the ore ran out at 3 h.
        var w = At(5, 300, 0, 300) with { Statistics = WorldSnapshot.Empty<double>().Add(Skill + "OnlineTimeSpent", 0).Add(Skill + "OfflineTimeSpent", 5 * 3.6e6) };
        var r = t.Observe(Doing(w, "chop"));
        Assert.Contains(r.Interrupts, i => i.Kind == InterruptKind.Gap);
        Assert.Contains(r.Interrupts, i => i is { Kind: InterruptKind.Milestone } && i.What.StartsWith("ore ran out", StringComparison.Ordinal) && Math.Abs(i.Hours - 3) < 1e-6);
        Assert.Contains(r.Interrupts, i => i is { Kind: InterruptKind.Resync, Key: Skill });
        Assert.DoesNotContain(r.Interrupts, i => i.Kind is InterruptKind.Deviation or InterruptKind.Drift);
        Assert.Equal("Slow", r.Next);
    }

    [Fact]
    public void Return_past_the_forecast_replans_from_the_save_even_on_the_same_activity()
    {
        var goal = new WorldGoal.Xp(Skill, 130);
        var tracker = new PlanTracker(new Rates(), new NoShop(), "skill", goal, new FastestPolicy());
        static Observation AtSave(double hour, double earned) => Doing(At(hour, earned, 1000 - earned / 100, earned) with
        {
            Statistics = WorldSnapshot.Empty<double>().Add(Skill + "OnlineTimeSpent", 0).Add(Skill + "OfflineTimeSpent", earned / 100 * 3.6e6),
        }, "chop");
        Assert.Equal(1.3, tracker.Adopt(AtSave(0, 0), []).PlanHours, 6);
        var back = AtSave(40, 100);
        var remaining = tracker.Observe(back);
        Assert.True(remaining.Replanned);
        Assert.False(remaining.Has(InterruptKind.Deviation));
        Assert.Contains(remaining.Interrupts, i => i.Kind == InterruptKind.Milestone && i.What.Contains("estimated finish", StringComparison.Ordinal));
        Assert.Equal(0.3, remaining.PlanHours, 6);
        Assert.Equal("Chop", remaining.Next);
        Assert.False(tracker.Observe(back).Replanned);
        Assert.False(tracker.Observe(AtSave(40.1, 110)).Replanned);
        Assert.False(tracker.Observe(AtSave(50, 180)).Replanned);
        Assert.True(tracker.Complete);
        Assert.Equal(1, tracker.Searches);
    }

    [Fact]
    public void Advance_window_is_measured_across_saves_and_refreshed_once_per_window()
    {
        var tracker = Tracker(new TrackerOptions { ReviewHours = 2 });
        tracker.Adopt(Doing(At(0, 0, 1000), "chop"), []);
        Assert.False(tracker.Observe(Doing(At(1, 100, 999, 100), "chop")).Replanned);
        var review = tracker.Observe(Doing(At(2.1, 210, 997.9, 210), "chop"));
        Assert.True(review.Replanned);
        Assert.Contains(review.Interrupts, i => i.Kind == InterruptKind.Milestone && i.What.Contains("window", StringComparison.Ordinal));
        Assert.False(tracker.Observe(Doing(At(2.2, 220, 997.8, 220), "chop")).Replanned);
        Assert.Equal(1, tracker.Searches);
        // A change of activity and another expired window still require just one search.
        Assert.True(tracker.Observe(Doing(At(5, 500, 995, 500), "slow")).Replanned);
        Assert.Equal(2, tracker.Searches);
    }

    [Fact]
    public void An_expired_finite_horizon_does_not_leave_the_replay_with_zero_time()
    {
        var tracker = new PlanTracker(new Rates(), new NoShop(), "skill", new WorldGoal.Xp(Skill, 120), new FastestPolicy(),
            new TrackerOptions { Search = new SearchOptions { Loop = new LoopOptions { HorizonHours = 1 } } });
        tracker.Adopt(Doing(At(0, 0, 1000), "chop"), []);
        var back = tracker.Observe(Doing(At(1.5, 100, 999, 100), "chop"));
        Assert.True(back.Replanned);
        Assert.Equal(0.2, back.PlanHours, 6);
        Assert.Equal("Chop", back.Next);
    }

    [Fact]
    public void The_switch_margin_is_a_fixed_time_for_short_horizons_and_a_share_for_long_ones()
    {
        var o = new TrackerOptions();
        Assert.Equal(0.1, o.SwitchHours(0.01), 3);
        Assert.Equal(1.2, o.SwitchHours(24), 3);
        Assert.True(o.SwitchHours(2) > 0.1 && o.SwitchHours(2) < 0.2);
    }

    private sealed class Study(Upgrade lesson) : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string skillEntity) =>
            w.ShopPurchases.ContainsKey(lesson.Id) ? [] : [lesson];
    }

    [Theory]
    [InlineData(0.5, true)]
    [InlineData(3, false)]
    [InlineData(30, false)]
    public void Following_skips_a_detour_only_when_the_goal_can_finish_before_it(double left, bool skip)
    {
        var study = new Upgrade("study", "Lesson", new Dictionary<string, double>(), new Dictionary<string, double>())
            { WorkHours = 0.01 };
        var tracker = new PlanTracker(new Rates(), new Study(study), "skill", Goal, new FastestPolicy(),
            new TrackerOptions { ReviewHours = 1, Search = new SearchOptions { MaxDepth = 0 } });
        tracker.Adopt(Doing(At(0, 0, 100), "chop"), [new SearchStep.Buy(study, study.WorkHours)]);
        Assert.IsType<ActionTaken>(tracker.Run!.InitialAction());
        var report = tracker.Observe(Doing(At(1, 2000 - left, 100), "fast"));
        Assert.True(report.Replanned);
        Assert.Equal(skip, report.Switched);
        Assert.Equal(left / 300 + (skip ? 0 : study.WorkHours), report.PlanHours, 8);
        if (skip) Assert.Equal("Fast", report.Next);
        else Assert.IsType<ActionTaken>(tracker.Run!.InitialAction());
    }
}
