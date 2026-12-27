// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string WaterBucket = "MelvorBase:BucketofWater";
    private static readonly Dictionary<string, string> WaterShop = new() { [WaterBucket] = "shop:" + WaterBucket };

    private static byte[] GoldSave(long gp, int level, Guid? character = null, DateTime? time = null) =>
        FormatTests.SyntheticSave(version: 34, character: character, timestamp: time,
            wallet: new Dictionary<string, long> { [UnitCosts.Gold] = gp },
            extra: CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
                .ToDictionary(s => s, _ => ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(level)))));

    [GameDataFact]
    public void Next_steps_uses_the_Money_screen_rate_and_spends_only_the_GP_in_the_wallet()
    {
        using var watch = SyntheticPlanner(out _, GoldSave(45, 50));
        var (w, _) = Setup(out var planner, source: watch);
        var order = new WorldPlanRequestDto("item", Item: WaterBucket, Quantity: 9, Sources: WaterShop);
        var enough = Wait(w, w.Start(order));
        Assert.True(enough.Reached && enough.Tracking, enough.OutOfReach);
        Assert.Equal(0, enough.BestHours);
        var bill = Assert.IsType<WorldGoldDto>(enough.Gold);
        Assert.Equal(45, bill.Start);
        Assert.Equal(0, bill.Earned);
        Assert.Equal(45, bill.Spent);
        Assert.Equal(0, bill.End);
        var best = planner.Money.Get().Rows.MaxBy(row => row.ChainGp)!;
        Assert.Equal(best.Name, bill.Method);
        Assert.Equal(best.ChainGp, bill.GpPerHour);
        Assert.Equal(45 / best.ChainGp!.Value, bill.ReplacementHours!.Value, 12);
        Assert.Equal(bill, w.Track().Gold);

        var shortfall = Wait(w, w.Start(order with { Quantity = 10 }));
        Assert.False(shortfall.Reached || shortfall.Tracking);
        Assert.Null(shortfall.BestHours);
        Assert.Equal(0, shortfall.Gold!.End);
        Assert.Equal(45, shortfall.Gold.Spent);
        Assert.Equal(bill, w.Track().Gold);
    }

    [GameDataFact]
    public void Ordered_goals_keep_one_gold_price_separate_earnings_from_purchases_and_follow_the_current_goal()
    {
        using var watch = SyntheticPlanner(out _, GoldSave(100, 40));
        var (w, _) = Setup(out var planner, source: watch);
        var first = new WorldSequenceGoalDto("item", Item: WaterBucket, Quantity: 10, Sources: WaterShop);
        var second = new WorldSequenceGoalDto("actions", "thieving", Count: 100, Rows: ["MelvorBase:Citizen"]);
        var plan = Wait(w, w.Start(new("sequence", Sequence: [first, second, first with { Quantity = 30 }])));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        var total = Assert.IsType<WorldGoldDto>(plan.Gold);
        var parts = plan.Parts!.Select(p => Assert.IsType<WorldGoldDto>(p.Gold)).ToList();
        Assert.Equal(planner.Money.Get().Rows.Max(x => x.ChainGp), total.GpPerHour);
        Assert.All(parts, p =>
        {
            Assert.Equal(total.GpPerHour, p.GpPerHour);
            Assert.Equal(total.Method, p.Method);
            Assert.Equal(p.Start + p.Earned - p.Spent, p.End, 7);
        });
        Assert.Equal(50, parts[0].Spent);
        Assert.True(parts[1].Earned >= 50);
        Assert.Equal(100, parts[2].Spent);
        Assert.Equal(150, total.Spent);
        Assert.Equal(parts[1].Earned, total.Earned);
        Assert.Equal(parts[0].End, parts[1].Start);
        Assert.Equal(parts[1].End, parts[2].Start);
        Assert.Equal(parts[2].End, total.End);
        Assert.Equal(parts[0], w.Track().Gold);
    }

    [GameDataFact]
    public void Following_keeps_the_original_quote_across_a_checklist_and_a_new_solve_reprices_the_save()
    {
        var character = Guid.NewGuid();
        var path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int level, int balance)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            File.WriteAllBytes(path, GoldSave(balance, level, character, time));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 10, 100);
            var (w, _) = Setup(out var planner, source: watch);
            var order = new WorldSequenceGoalDto("item", Item: WaterBucket, Quantity: 10, Sources: WaterShop);
            var list = new WorldPlanRequestDto("sequence", Sequence: [Note("Check supplies"), order]);
            var preview = Wait(w, w.Start(list));
            Assert.True(preview.Tracking && preview.Reached, preview.OutOfReach);
            var old = Assert.IsType<WorldGoldDto>(preview.Gold);
            Assert.Equal(100, old.Start);
            Assert.Equal(50, old.Spent);
            Assert.Equal(planner.Money.Get().Rows.Max(x => x.ChainGp), old.GpPerHour);

            Load(1, 90, 135);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(20)));
            var next = w.CompleteNote(w.Track().NoteId!.Value);
            var active = Assert.IsType<WorldGoldDto>(next.Gold);
            Assert.Equal(135, active.Start);
            Assert.Equal(85, active.End);
            Assert.Equal(old.GpPerHour, active.GpPerHour);
            Assert.Equal(old.Method, active.Method);

            var again = Wait(w, w.Start(list));
            var current = Assert.IsType<WorldGoldDto>(again.Gold);
            Assert.Equal(135, current.Start);
            Assert.Equal(85, current.End);
            Assert.NotEqual(old.GpPerHour, current.GpPerHour);
            Assert.Equal(planner.Money.Get().Rows.Max(x => x.ChainGp), current.GpPerHour);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Outside_shopping_prices_a_GP_only_item_but_does_not_spend_the_wallet_or_delay_the_goal()
    {
        using var watch = SyntheticPlanner(out _, GoldSave(1, 50));
        var (w, _) = Setup(out _, source: watch);
        var order = new WorldPlanRequestDto("item", Item: WaterBucket, Quantity: 12,
            Sources: Via(WaterBucket, Melvor.Calc.Planning.Planner.BuySource));
        var result = Wait(w, w.Start(order));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(0, result.BestHours);
        var bill = Assert.IsType<WorldGoldDto>(result.Gold);
        Assert.Equal(1, bill.Start);
        Assert.Equal(1, bill.End);
        Assert.Equal(0, bill.Spent);
        Assert.Null(bill.ReplacementHours);
        var line = Assert.Single(result.Shopping!);
        Assert.Equal(60 / bill.GpPerHour!.Value, line.Hours!.Value, 10);
        Assert.Equal(line, Assert.Single(w.Track().Shopping!));
    }
}
