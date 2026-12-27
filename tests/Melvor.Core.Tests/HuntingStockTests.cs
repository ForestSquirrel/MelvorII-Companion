// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

public class HuntingStockTests
{
    private static readonly HuntGroup Retry = new(new TrapChances(0.5, 0.5, 0.5), 1);

    [Theory]
    [InlineData(0, 5, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 1, 0.5)]
    [InlineData(1, 2, 0.75)]
    [InlineData(2, 1, 0.5)]
    [InlineData(2, 2, 1)]
    public void The_final_eligible_attempt_can_succeed_even_when_it_spends_the_last_trap(int traps, int bait, double expected)
    {
        // Half succeed immediately. The other half need one retry.
        // One trap lasts to that retry only when the first roll preserved it.
        var answer = HuntingStock.Estimate(new("trap", traps, "bait", bait, [Retry]), 0.84)!;
        Assert.Equal(expected, answer.Covered, 12);
        Assert.Equal(1, answer.Prepared, 12);
        Assert.All(answer.Items, item => Assert.Equal(2, item.Ready));
    }

    [Fact]
    public void The_miss_bonus_resets_between_catches_and_journal_levels_change_the_next_chance()
    {
        var noMiss = new HuntGroup(new TrapChances(1, 0, 0.5), 1);
        var both = HuntingStock.Estimate(new("trap", 1, "bait", 3, [Retry, noMiss]), 0.84)!;
        Assert.Equal(0.5 * 0.5 + 0.5 * 0.25, both.Covered, 12);
        var same = HuntingStock.Estimate(new(null, 0, "bait", 3, [Retry, Retry]), 0.84)!;
        Assert.Equal(0.75, same.Covered, 12);
        Assert.Equal(new HuntingStockLine("bait", 3, 4), Assert.Single(same.Items));
    }

    [Fact]
    public void Preservation_keeps_a_trap_available_but_never_skips_the_first_check()
    {
        HuntGroup always = new(new TrapChances(0.5, 0.5, 1), 5);
        var empty = HuntingStock.Estimate(new("trap", 0, null, 0, [always]), 0.99)!;
        Assert.Equal(0, empty.Covered);
        Assert.Equal(1, empty.Prepared);
        Assert.Equal(1, Assert.Single(empty.Items).Ready);
        var full = HuntingStock.Estimate(new("trap", 1, null, 0, [always]), 0.99)!;
        Assert.Equal(1, full.Covered);
        Assert.Null(HuntingStock.Estimate(new(null, 0, null, 0, [always]), 0.99));
    }

    [Fact]
    public void Joint_stock_matches_independent_enumeration_of_attempts_and_consumption()
    {
        // First 100 Wild Chickens with a Dragonrune Snare, including
        // changes to the success chance as journal XP accumulates.
        HuntGroup[] groups = [.. new[] { 2, 4, 5, 21, 19, 29, 20 }
            .Select((n, i) => new HuntGroup(new TrapChances(0.53 + 0.01 * i, 0.08, 0.42), n))];
        var stock = new HuntSupplies("trap", 103, "bait", 171, groups);
        var both = HuntingStock.Estimate(stock, 0.84)!;
        var traps = HuntingStock.Estimate(stock with { Bait = null }, 0.84)!;
        var bait = HuntingStock.Estimate(stock with { Trap = null }, 0.84)!;
        Assert.Equal(100, both.Catches);
        Assert.Equal(103, Assert.Single(traps.Items).Ready);
        Assert.Equal(171, Assert.Single(bait.Items).Ready);
        Assert.Equal(0.861984, traps.Covered, 6);
        Assert.Equal(0.778156, both.Covered, 6);
        Assert.True(bait.Covered >= 0.84 && both.Prepared >= 0.84);
        Assert.All(both.Items, item => Assert.True(item.Ready > item.Available));
        var ready = stock with { Traps = both.Items[0].Ready, Baits = both.Items[1].Ready };
        Assert.Equal(both.Prepared, HuntingStock.Estimate(ready, 0.84)!.Covered, 12);
        Assert.True(HuntingStock.Estimate(ready with { Traps = ready.Traps - 1 }, 0.84)!.Covered < 0.84);
        Assert.True(HuntingStock.Estimate(ready with { Baits = ready.Baits - 1 }, 0.84)!.Covered < 0.84);
        Assert.Equal(103, HuntingStock.Estimate(stock with { Baits = 500 }, 0.84)!.Items[0].Ready);
        Assert.Equal(171, HuntingStock.Estimate(stock with { Traps = 500 }, 0.84)!.Items[1].Ready);
    }

    [Fact]
    public void A_thousand_catches_can_use_a_trap_on_every_attempt_without_numerical_underflow()
    {
        // With a guaranteed catch, the first 999 attempts have a 50%
        // chance of consuming at most 499 traps. One more must be ready.
        HuntGroup each = new(new TrapChances(1, 0, 0.5), 1000);
        var supplies = new HuntSupplies("trap", 500, "bait", 1000, [each]);
        var result = HuntingStock.Estimate(supplies, 0.5)!;
        Assert.Equal(0.5, result.Covered, 10);
        Assert.Equal(500, result.Items[0].Ready);
        Assert.Equal(1000, result.Items[1].Ready);
        Assert.Throws<OperationCanceledException>(() => HuntingStock.Estimate(supplies, 0.95, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(4096, 10240, 0.5037553685844389, 10363)]
    [InlineData(4097, 10242, 0.5021457246913128, 10366)]
    [InlineData(100001, 250002, 0.5004343113284012, 250611)]
    [InlineData(1000000, 2500000, 0.500240348372721, 2501926)]
    public void Without_miss_bonuses_attempts_follow_the_negative_binomial(int catches, int stock, double covered, int ready)
    {
        // Independent reference by summing P(n+1) / P(n) =
        // 0.6 n / (n - catches + 1) on both sides of the mode.
        var group = new HuntGroup(new TrapChances(0.4, 0, 0), catches);
        var estimate = HuntingStock.Estimate(new(null, 0, "bait", stock, [group]), 0.84)!;
        Assert.Equal(covered, estimate.Covered, 9);
        Assert.Equal(ready, Assert.Single(estimate.Items).Ready);
    }

    [Fact]
    public void A_long_hunt_combines_journal_tiers_before_measuring_the_joint_chance()
    {
        // 99,999 fair first attempts, each miss needing exactly one retry.
        // Another 10,000 guaranteed catches add a constant 10,000 attempts.
        HuntGroup[] groups = [Retry with { Count = 99999 }, new(new TrapChances(1, 0, 0.5), 10000)];
        var supplies = new HuntSupplies("trap", 200000, "bait", 159998, groups);
        var result = HuntingStock.Estimate(supplies, 0.5)!;
        Assert.Equal(109999, result.Catches);
        Assert.Equal(0.5, result.Covered, 10);
        Assert.Equal(159998, result.Items[1].Ready);
        Assert.True(result.Prepared >= 0.5);
    }
}
