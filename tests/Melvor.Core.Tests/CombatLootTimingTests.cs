// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Xunit;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    private static WorldStretch LootFight(PlanCombatSource summary, string item, int kills, long have)
    {
        var input = summary.Replay!.Input;
        var drop = Assert.IsType<CombatDrop>(CombatDrop.For(input.Data, input.Enemy.Id, item, new CombatChances(0, 0, 0)));
        return Encounter(input, 3600 * kills / summary.KillsPerHour, kills) with
        {
            Skill = WorldCombat.DropPrefix + item, Replay = summary.Replay,
            CombatOdds = ActivityOdds.None with { Loot = drop },
            OpeningSupplies = new Dictionary<string, long> { [item] = have },
        };
    }

    [GameDataFact]
    public void Loot_replays_end_on_the_actual_stack_and_price_the_shots_that_got_it()
    {
        const int quantity = 10, kills = 39, arrows = 51;
        var fight = LootFight(SlimeBow(), IronAmmo, kills, arrows);
        var replay = CombatTiming.MeasureLoot(990, fight, quantity, Luck.Default);
        Assert.True(replay.HasValue);
        var (time, stock) = replay.Value;
        var drop = Assert.IsType<CombatDropTiming>(time.Drop);
        Assert.NotNull(stock);
        Assert.Null(stock.Kills);
        Assert.Equal(quantity, drop.Quantity);
        Assert.Equal(kills, time.Kills);
        Assert.Equal(time.Samples, stock.Samples);
        Assert.Equal(Luck.Default.Quantile(), stock.Chance);

        var seeds = new Random(2389);
        var raw = Enumerable.Range(0, time.Samples).Select(_ =>
        {
            var engine = new CombatEngine(fight.CombatSetup!, seeds.Next(), 990);
            double bank = 0, reload = 0;
            engine.Run(e =>
            {
                // A drop cannot pay for the shot that obtained it.
                reload = Math.Max(reload, e.Tally.Used.GetValueOrDefault(IronAmmo) - bank);
                bank = e.Tally.Drops.GetValueOrDefault(IronAmmo);
                return bank >= quantity;
            }, (long)CombatEngine.TicksPerHour * 2);
            var t = engine.Tally;
            Assert.True(t.Drops[IronAmmo] >= quantity);
            return (t.Kills, t.Hours, t.Deaths, Got: bank, Used: t.Used[IronAmmo], Reload: reload);
        }).ToArray();
        Assert.Contains(raw, x => x.Got > quantity && x.Used > x.Got);
        Assert.Contains(raw, x => x.Kills > kills);
        Assert.Contains(raw, x => x.Kills < kills);
        Assert.Equal(raw.Count(x => x.Kills <= kills), drop.ByKills);
        Assert.Equal(raw.Count(x => x.Hours <= time.EstimateHours), time.ByEstimate);
        Assert.Equal(raw.Count(x => x.Hours <= time.AtLuckHours && x.Used <= arrows), time.SuppliedByLuck);
        Assert.Equal(raw.Count(x => x.Used <= arrows && x.Deaths == 0), time.Uninterrupted.Completed);
        Assert.Equal(raw.Count(x => x.Used <= arrows), stock.Covered);
        Assert.Equal(raw.Count(x => x.Reload <= arrows), stock.CoveredWithRefills);
        int rank = (int)Math.Ceiling((time.Samples + 1) * time.Chance) - 1;
        Assert.Equal(raw.Select(x => x.Hours).Order().ElementAt(rank), time.AtLuckHours);
        var line = Assert.Single(stock.Items);
        Assert.Equal((long)raw.Select(x => x.Used).Order().ElementAt(rank), line.Ready);
        Assert.Equal((long)raw.Select(x => x.Reload).Order().ElementAt(rank), line.WithRefills ?? line.Ready);
    }

    [GameDataFact]
    public void Loot_replays_key_the_wait_by_quantity_and_keep_fixed_kills_separate()
    {
        var step = LootFight(SlimeBow(), IronAmmo, 39, 51);
        var first = CombatTiming.MeasureLoot(990, step, 1, Luck.Default)!.Value.Timing;
        var more = CombatTiming.MeasureLoot(990, step, 95, Luck.Default)!.Value.Timing;
        Assert.True(first.MedianHours < more.MedianHours);
        Assert.True(first.Drop!.ByKills > more.Drop!.ByKills);
        var fixedCount = CombatStock.Measure(990, step, Luck.Default)!;
        Assert.Equal(39, fixedCount.Kills);
        var free = CombatTiming.MeasureLoot(990, step with { OpeningSupplies = null }, 1, Luck.Default)!.Value;
        Assert.Null(free.Stock);
        Assert.Null(free.Timing.SuppliedByEstimate);
        Assert.Equal(first.AtLuckHours, free.Timing.AtLuckHours);
        Assert.Equal(first, CombatTiming.MeasureLoot(990, step, 1, Luck.Default)!.Value.Timing);
        Assert.Null(CombatTiming.MeasureLoot(990, step, int.MaxValue, Luck.Default));
        Assert.Null(CombatTiming.MeasureLoot(0, step, 1, Luck.Default));
        Assert.Null(CombatTiming.MeasureLoot(990, step, 0, Luck.Default));
        Assert.Null(CombatTiming.MeasureLoot(990, step with { Actions = 2.5 }, 1, Luck.Default));
        Assert.Null(CombatTiming.MeasureLoot(990, step with { Skill = "other" }, 1, Luck.Default));
        Assert.Null(CombatTiming.MeasureLoot(990, step with { CombatOdds = null }, 1, Luck.Default));
        Assert.Throws<OperationCanceledException>(() => CombatTiming.MeasureLoot(990, step, 1, Luck.Default, new(true)));
    }
}
