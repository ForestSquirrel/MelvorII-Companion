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
    public void The_switch_margin_is_a_fixed_time_for_short_horizons_and_a_share_for_long_ones()
    {
        var o = new TrackerOptions();
        Assert.Equal(0.1, o.SwitchHours(0.01), 3);
        Assert.Equal(1.2, o.SwitchHours(24), 3);
        Assert.True(o.SwitchHours(2) > 0.1 && o.SwitchHours(2) < 0.2);
    }
}
