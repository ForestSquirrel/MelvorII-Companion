// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Direct_combat_gold_can_pay_a_later_shop_order_but_never_an_earlier_one()
    {
        using var watch = SyntheticPlanner(out _, GoldSave(0, 95));
        var (w, _) = Setup(out var planner, source: watch);
        var fight = new WorldSequenceGoalDto("kills", Enemy: GroupGolbin, Count: 10);
        var water = new WorldSequenceGoalDto("item", Item: WaterBucket, Quantity: 50, Sources: WaterShop);
        var req = new WorldPlanRequestDto("sequence", Sequence: [fight, water],
            Loadout: new("none", "none", true), FightSupplies: false);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        var first = plan.Parts![0].Gold!;
        Assert.Equal(0, first.Start);
        Assert.Equal(250, first.Earned, 7);
        Assert.Equal(0, first.Spent);
        Assert.Equal(250, plan.Parts[1].Gold!.Start, 7);
        Assert.Equal(250, plan.Gold!.Spent);
        Assert.Equal(0, plan.Gold.End, 7);
        Assert.Equal(first.Method, plan.Gold.Method);
        Assert.Equal(planner.Money.Get().Rows.Max(x => x.ChainGp), first.GpPerHour);
        Assert.Equal(plan.Parts[1].Gold!.GpPerHour, first.GpPerHour);
        Assert.Equal(first, w.Track().Gold);
        Assert.Equal(250, plan.Stretches.Sum(s => s.Fight?.DirectGp ?? 0), 7);
        Assert.DoesNotContain(plan.Stretches.SelectMany(s => s.Fight?.Drops ?? []), d => d.Item.Id == UnitCosts.Gold);
        var reverse = Wait(w, w.Start(req with { Sequence = [water, fight] }));
        Assert.False(reverse.Reached || reverse.Tracking);
        Assert.Contains("earlier goal", reverse.Parts![1].OutOfReach);
        Assert.Equal(first, w.Track().Gold);
    }

    [GameDataFact]
    public void Following_recomputes_gold_for_remaining_kills_and_a_batch_earns_once_for_two_counters()
    {
        using var saves = new SequenceSaves();
        GroupSave(saves, 1, 13, 150, 100);
        var w = saves.View;
        var req = new WorldPlanRequestDto("kills", Enemy: GroupGolbin, Count: 10, FreeInputs: true, Loadout: new("none", "none", true));
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.Equal(250, plan.Gold!.Earned, 7);
        Assert.Null(plan.Gold.GpPerHour);
        Assert.Equal(plan.Gold, w.Track().Gold);
        GroupSave(saves, 2, 13, 153, 100);
        var partial = GroupReport(w, 1);
        Assert.Equal(175, partial.Gold!.Earned, 7);
        Assert.Equal(3, partial.KillsDone);
        GroupSave(saves, 3, 13, 160, 100);
        var done = GroupReport(w, 2);
        Assert.Equal("complete", done.Status);
        Assert.Null(done.Gold);

        var pair = Wait(w, w.Start(req with { SecondFight = new(Enemy: GroupGolbin, Count: 15) }));
        Assert.True(pair.Reached, pair.OutOfReach);
        Assert.True(pair.CombatPair!.SharedHours > 0);
        Assert.Equal(375, pair.Gold!.Earned, 7);
        Assert.Equal(15, pair.Stretches.Sum(s => s.Fight?.Kills ?? 0), 7);
        Assert.Equal(375, pair.Stretches.Sum(s => s.Fight?.DirectGp ?? 0), 7);
    }

    [GameDataFact]
    public void Combat_drop_plans_credit_currency_separately_from_selling_the_item()
    {
        using var saves = new SequenceSaves();
        GroupSave(saves, 1, 25, 100, 25);
        var w = saves.View;
        foreach (bool search in new[] { false, true })
        {
            var plan = Wait(w, w.Start(new("sequence", Sequence: [FindHides(2), Sell(2, ListHide)],
                FreeInputs: true, AlwaysBestLoadout: search, Loadout: search ? new("none", "none", true) : null)));
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            var loot = plan.Stretches.Select(s => s.Loot).OfType<WorldLootDto>().ToList();
            Assert.NotEmpty(loot);
            Assert.All(loot, l => Assert.Equal(37.5 * l.Kills, l.DirectGp, 7));
            Assert.DoesNotContain(loot.SelectMany(x => x.OtherDrops), d => d.Item.Id == UnitCosts.Gold);
            var earnings = plan.Parts![0].Gold!;
            var sale = plan.Parts[1].Gold!;
            Assert.Equal(loot.Sum(l => l.DirectGp), earnings.Earned, 7);
            Assert.Equal(earnings.End, sale.Start, 7);
            Assert.Equal(2 * WorldGold.SellGp(TestEnv.Data, ListHide), sale.Earned, 7);
            Assert.Equal(earnings.Earned + sale.Earned, plan.Gold!.Earned, 7);
        }
    }
}
