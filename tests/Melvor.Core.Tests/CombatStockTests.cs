// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Xunit;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    [Fact]
    public void The_full_cost_must_be_present_before_preservation_and_only_previous_drops_can_pay()
    {
        var trace = new CombatSupplyTrace();
        var tally = new CombatTally();
        trace.Check(tally, "arrow", 1);
        tally.Used["arrow"] = 1;
        trace.Check(tally, "arrow", 1); // Preserved. Still needed the second one ready.
        tally.Drops["arrow"] = 11;
        for (int i = 0; i < 10; i++)
        {
            trace.Check(tally, "arrow", 1);
            tally.Used["arrow"]++;
        }
        Assert.Equal(11, trace.For("arrow").Gross);
        Assert.Equal(2, trace.For("arrow").Net);

        tally.Used["rune"] = 3;
        trace.Runes(tally, [new("rune", 4)]);
        tally.Drops["rune"] = 100;
        trace.Runes(tally, [new("rune", 4)]);
        Assert.Equal(7, trace.For("rune").Net);
        tally.FoodEaten = 2;
        trace.Check(tally, "meal", 3, food: true);
        Assert.Equal(5, trace.For("meal").Net);
        trace.Keep("meal", tally.FoodEaten, 1);
        Assert.Equal(5, trace.For("meal").Gross);

        var stock = new Dictionary<string, long> { ["arrow"] = 2, ["rune"] = 7, ["meal"] = 5 };
        var s = CombatStock.Estimate([trace], 1, 0.84, stock, "arrow", null)!;
        Assert.Equal(0, s.Covered);
        Assert.Equal(1, s.CoveredWithRefills);
        Assert.Equal(2, s.Items.Single(x => x.Item == "arrow").WithRefills);
        var target = CombatStock.Estimate([trace], 1, 0.84, stock, "arrow", "arrow")!;
        Assert.Equal(0, target.CoveredWithRefills);
        Assert.Null(target.Items.Single(x => x.Item == "arrow").WithRefills);
    }

    [Fact]
    public void The_stock_target_covers_all_supplies_in_the_same_trials_and_only_real_drops_can_help()
    {
        var trials = new CombatSupplyTrace[100];
        for (int i = 0; i < trials.Length; i++)
        {
            // Each item alone lasts 85% of the time. Together they last only 70%.
            var t = trials[i] = new();
            t.Check(new(), "ammo", i < 15 ? 10 : 1);
            t.Check(new(), "meal", i >= 85 ? 4 : 1);
        }
        var have = new Dictionary<string, long> { ["ammo"] = 1, ["meal"] = 1 };
        var q = Assert.IsType<CombatStock>(CombatStock.Estimate(trials, null, 0.84, have, "ammo", null));
        Assert.Equal(70, q.Covered);
        Assert.Equal(70, q.CoveredWithRefills);
        Assert.Equal(85, q.Prepared);
        Assert.All(q.Items, x => Assert.Null(x.WithRefills));
        var ready = q.Items.ToDictionary(x => x.Item, x => x.Ready);
        Assert.Equal(q.Prepared, CombatStock.Estimate(trials, null, 0.84, ready, "ammo", null)!.Covered);
        Assert.Equal(100, CombatStock.Estimate(trials, null, 0.95, have, "ammo", null)!.Prepared);
    }

    [GameDataFact]
    public void Red_slime_arrows_need_reloading_and_the_legacy_allowance_falls_short()
    {
        const string arrow = "MelvorBase:IronArrows", enemy = "MelvorBase:RedSlime";
        var bow = BowFight();
        var input = bow with { Enemy = bow.Data.Get("Enemy", enemy)! };
        var run = CombatFight.Summarize(input, 500, 20);
        const int kills = 50;
        double hours = kills / run.KillsPerHour;
        var source = new PlanCombatSource(enemy, "Red Slime", run.KillsPerHour, run.XpBySkill, run.DropsPerHour, run.UsedPerHour);
        long old = (long)Math.Ceiling(Planner.FightSupplies(source, hours).Single(x => x.Id == arrow).Need);
        var step = Encounter(input, 3600 * hours, kills) with
        {
            Replay = run.Replay, OpeningSupplies = new Dictionary<string, long> { [arrow] = old },
        };
        var s = Assert.IsType<CombatStock>(CombatStock.Measure(990, step, LuckLevel.Practical));
        var arrows = Assert.Single(s.Items);
        Assert.True(arrows.Equip);
        Assert.Equal(old, arrows.Available);
        Assert.InRange(arrows.WithRefills!.Value, old + 1, arrows.Ready - 1);
        Assert.True(s.Covered < s.CoveredWithRefills);
        Assert.True(s.CoveredWithRefills < s.Prepared && s.Prepared >= s.Chance * s.Samples);

        // Independent, unlimited simulations. Count shots before adding each kill's loot.
        int loaded = 0, refill = 0, legacy = 0;
        const int n = 384;
        for (int i = 0; i < n; i++)
        {
            var e = new CombatEngine(input, 85271 + i * 19603);
            double bank = 0, need = 0;
            e.Run(f =>
            {
                need = Math.Max(need, f.Tally.Used.GetValueOrDefault(arrow) - bank);
                bank = f.Tally.Drops.GetValueOrDefault(arrow);
                return f.Tally.Kills >= kills;
            }, (long)CombatEngine.TicksPerHour);
            Assert.Equal(kills, e.Tally.Kills);
            if (e.Tally.Used[arrow] <= arrows.Ready) loaded++;
            if (need <= arrows.WithRefills.Value) refill++;
            if (need <= old) legacy++;
        }
        Assert.InRange((double)loaded / n, 0.76, 0.92);
        Assert.InRange((double)refill / n, 0.76, 0.92);
        Assert.True(legacy < n * 0.6);

        var stocked = step with { OpeningSupplies = new Dictionary<string, long> { [arrow] = arrows.Ready } };
        Assert.Equal(s.Prepared, CombatStock.Measure(990, stocked, LuckLevel.Practical)!.Covered);
        Assert.True(CombatStock.Measure(990, stocked, LuckLevel.VerySafe)!.Items.Single().Ready > arrows.Ready);
        Assert.Null(CombatStock.Measure(990, step with { OpeningSupplies = null }, Luck.Default));
        Assert.Null(CombatStock.Measure(null, step, Luck.Default));
        Assert.Throws<OperationCanceledException>(() => CombatStock.Measure(990, step, Luck.Default, new CancellationToken(true)));
    }

    [GameDataFact]
    public void A_cast_uses_the_bank_and_a_drop_on_a_kill_cannot_fund_that_kill()
    {
        const string rune = "MelvorBase:AirRune", mind = "MelvorBase:MindRune";
        var data = TestEnv.Data;
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:AirStaff" };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        var setup = BowFight() with
        {
            PlayerMods = mods, Loadout = new(gear, "MelvorBase:Offensive", "MelvorBase:AirStrike", [], null),
            Enemy = data.Get("Enemy", "MelvorBase:MindGolbin")!,
        };
        var run = CombatFight.Summarize(setup, 500, 20);
        var world = new WorldSnapshot { Bank = WorldSnapshot.Empty<Flow>().Add(rune, new(197)).Add(mind, new(900)) };
        var fight = Encounter(setup, 3600 * 100 / run.KillsPerHour, 100) with
        {
            Replay = run.Replay, OpeningSupplies = CombatStock.Opening(world, run.Replay!, null, id => id == mind),
        };
        var result = Assert.IsType<CombatStock>(CombatStock.Measure(990, fight, LuckLevel.Practical));
        var line = Assert.Single(result.Items);
        Assert.False(line.Equip);
        Assert.Null(line.WithRefills);
        Assert.Equal(result.Covered, result.CoveredWithRefills);
        Assert.Equal(197, line.Available);
        Assert.InRange(line.Ready, 210, 242);
        Assert.True(line.Ready < fight.Hours * run.UsedPerHour[rune]);
        Assert.Null(CombatStock.Opening(world, run.Replay!, null, _ => true));

        // Two Air Runes and one Mind Rune are due on every non-preserved cast.
        var engine = new CombatEngine(setup, 113);
        var spent = engine.RunForSupplies(0, 10000, default, 100);
        Assert.Equal(100, engine.Tally.Kills);
        Assert.Equal(2 * engine.Tally.Used[mind], engine.Tally.Used[rune]);
        Assert.Equal((long)engine.Tally.Used[rune], spent.For(rune).Gross);
        Assert.True(spent.For(rune).Net < spent.For(rune).Gross);
        Assert.True(spent.For(rune).Net >= engine.Tally.Used[rune] - engine.Tally.Drops[rune]);

        // Count every rune looted, even those used to cast again before the final drop.
        var goal = LootFight(Measured(setup), rune, 100, 197);
        var check = CombatTiming.MeasureLoot(990, goal, 100, Luck.Default)!.Value;
        var costs = new List<(double Full, double Need)>();
        var seeds = new Random(2389);
        for (int i = 0; i < check.Timing.Samples; i++)
        {
            double bank = 0, need = 0;
            var actual = new CombatEngine(setup, seeds.Next(), 990);
            actual.Run(f =>
            {
                need = Math.Max(need, f.Tally.Used.GetValueOrDefault(rune) - bank);
                bank = f.Tally.Drops.GetValueOrDefault(rune);
                return bank >= 100;
            }, (long)CombatEngine.TicksPerHour * 5);
            Assert.True(bank >= 100);
            costs.Add((actual.Tally.Used[rune], need));
        }
        int rank = (int)Math.Ceiling((costs.Count + 1) * check.Timing.Chance) - 1;
        var required = Assert.Single(check.Stock!.Items);
        Assert.Equal((long)costs.Select(c => c.Need).Order().ElementAt(rank), required.Ready);
        Assert.True(required.Ready < costs.Select(c => c.Full).Order().ElementAt(rank));
    }

    [GameDataFact]
    public void The_final_feather_is_spent_at_fight_start_and_bonus_stock_includes_one_more()
    {
        const string feather = "MelvorBase:SeaGriffinFeather", food = "MelvorBase:Lasagna", ammo = "MelvorBase:IronArrows";
        var bow = BowFight();
        var tools = new Dictionary<string, string> { ["MelvorBase:CombatUtility1"] = feather };
        var without = CombatOptimizer.LoadoutModifiers(bow.Data, new(), bow.Loadout.Equipment, tools);
        var input = bow with
        {
            Enemy = bow.Data.Get("Enemy", "MelvorBase:RedSlime")!, Toolbelt = tools,
            Loadout = bow.Loadout with { StanceId = "MelvorBase:Powerful", FoodId = food, Prayers = ["MelvorBase:ProtectItem"] },
            Food = new(food, null, without), PlayerMods = SkillFood.With(without, bow.Data.Get("Item", food), CombatFight.Entity),
        };
        var engine = new CombatEngine(input, 5678);
        var trace = engine.RunForSupplies(0, 10000, default, 18);
        var t = engine.Tally;
        Assert.Equal(18, t.Kills);
        Assert.Equal(18, t.Used[feather]);
        Assert.Equal(new CombatSupplyTrace.Need(19, 19, 1, true), trace.For(feather));
        Assert.Equal(t.FoodEaten + 1, trace.For(food).Gross);
        Assert.Equal(1, trace.For(food).Reserve);
        int activation = engine.PrayerRates(t.Hours).ActivationCost;
        Assert.True(activation > 0);
        Assert.Equal(t.PrayerPoints + activation, trace.For(PrayerRules.Points).Gross);
        Assert.Equal(activation, trace.For(PrayerRules.Points).Reserve);
        var atStart = new CombatEngine(input with { Supplies = new Dictionary<string, long> { [feather] = 18, [ammo] = 2000 } }, 5678);
        atStart.Run(e => e.SuppliesLeft![feather] == 0, (long)CombatEngine.TicksPerHour);
        Assert.Equal(17, atStart.Tally.Kills);
        Assert.Equal(0, atStart.SuppliesLeft![feather]);
        var ample = new CombatEngine(input with { Supplies = new Dictionary<string, long> { [feather] = 19, [ammo] = 2000 } }, 5678);
        ample.Run(e => e.Tally.Kills == 18, (long)CombatEngine.TicksPerHour);
        Assert.Equal(1, ample.SuppliesLeft![feather]);
        Assert.Equal(t.Ticks, ample.Tally.Ticks);
        Assert.Equal(t.Used[ammo], ample.Tally.Used[ammo]);
    }

    [GameDataFact]
    public void Stock_replays_stop_at_the_last_allowed_tick_and_include_restarts_for_kill_goals()
    {
        var input = BowFight();
        var first = new CombatEngine(input, 183, 15);
        first.Run(e => e.Tally.PlayerAttacks > 0, (long)CombatEngine.TicksPerHour);
        Assert.True(first.Tick > 1);
        var early = new CombatEngine(input, 183, 15);
        var before = early.RunForSupplies(first.Tick - 1, 10000, default, null);
        const string arrow = "MelvorBase:IronArrows";
        Assert.Equal(0, before.For(arrow).Gross);
        var full = new CombatEngine(input, 183, 15);
        var supply = full.RunForSupplies(0, 10000, default, 12);
        Assert.True(full.Tally.Deaths > 0);
        Assert.True(supply.Died);
        Assert.Equal(12, full.Tally.Kills);
        Assert.Equal(full.Tally.Used[arrow], supply.For(arrow).Gross);
        Assert.Equal(full.Tally.PlayerAttacks, supply.For(arrow).Gross);
        Assert.Equal(full.Tick, full.Tally.Ticks);
        Assert.Equal(full.Tick, supply.Ticks);
    }

    [Fact]
    public void Kill_times_count_finishing_on_time_and_paying_for_that_same_path_including_ties()
    {
        var trials = new CombatSupplyTrace[100];
        for (int i = 0; i < trials.Length; i++)
        {
            // 85 finish within 85 ticks and 85 have enough arrows,
            // but 15 of the fastest paths require a manual reload.
            var t = trials[i] = new() { Ticks = i + 1 };
            t.Check(new CombatTally { Drops = { ["ammo"] = 20, ["rune"] = 20 } }, "ammo", i < 15 ? 2 : 1);
            t.Check(new CombatTally { Drops = { ["rune"] = 20 } }, "rune", 4);
        }
        var have = new Dictionary<string, long> { ["ammo"] = 1, ["rune"] = 1 };
        var times = CombatTiming.Summarize("Enemy", 10, 50, trials, .84, have, "ammo");
        Assert.Equal(100, times.Samples);
        Assert.Equal(51 / CombatEngine.TicksPerHour, times.MedianHours);
        Assert.Equal(85 / CombatEngine.TicksPerHour, times.AtLuckHours);
        Assert.Equal(50, times.ByEstimate);
        Assert.Equal(35, times.SuppliedByEstimate);
        Assert.Equal(85, times.ByLuck);
        Assert.Equal(70, times.SuppliedByLuck);
        Assert.Equal(new CombatFinish(85, 35, 70, 100 / CombatEngine.TicksPerHour, 85), times.Uninterrupted);
        foreach (var t in trials) t.Ticks = Math.Min(85, t.Ticks);
        var tied = CombatTiming.Summarize("Enemy", 10, 85, trials, .84, have, "ammo");
        Assert.Equal(times.AtLuckHours, tied.AtLuckHours);
        Assert.Equal(100, tied.ByLuck);
        Assert.Equal(85, tied.SuppliedByLuck);
        Assert.Equal(tied.ByEstimate, tied.ByLuck);
        Assert.Equal(tied.SuppliedByEstimate, tied.SuppliedByLuck);
        Assert.Equal(new CombatFinish(85, 85, 85, tied.AtLuckHours, 85), tied.Uninterrupted);
    }

    [Fact]
    public void Kill_times_keep_deaths_and_shortages_in_the_denominator_without_counting_them_twice()
    {
        var trials = new CombatSupplyTrace[100];
        for (int i = 0; i < trials.Length; i++)
        {
            // Ten runs need a reload. Five of them also died. The last
            // ten runs tie, so count them all when that time is needed.
            var t = trials[i] = new() { Ticks = Math.Min(91, i + 1), Died = i is >= 5 and < 20 };
            t.Check(new CombatTally(), "ammo", i < 10 ? 2 : 1);
        }
        var have = new Dictionary<string, long> { ["ammo"] = 1 };
        var time = CombatTiming.Summarize("Enemy", 10, 50, trials, .84, have, "ammo");
        Assert.Equal(40, time.SuppliedByEstimate);
        Assert.Equal(75, time.SuppliedByLuck);
        Assert.Equal(new CombatFinish(80, 30, 65, null, null), time.Uninterrupted);

        var free = CombatTiming.Summarize("Enemy", 10, 50, trials, .84, null, "ammo");
        Assert.Null(free.SuppliedByLuck);
        Assert.Equal(new CombatFinish(85, 35, 70, 91 / CombatEngine.TicksPerHour, 85), free.Uninterrupted);
        var lower = CombatTiming.Summarize("Enemy", 10, 50, trials, .74, have, "ammo");
        Assert.Equal(new CombatFinish(80, 30, 55, 91 / CombatEngine.TicksPerHour, 80), lower.Uninterrupted);

        foreach (var t in trials) t.Died = true;
        var stopped = CombatTiming.Summarize("Enemy", 10, 50, trials, .50, null, null);
        Assert.Equal(new CombatFinish(0, 0, 0, null, null), stopped.Uninterrupted);
    }

    [GameDataFact]
    public void Kill_times_match_independent_engine_runs_and_share_the_stock_trials()
    {
        var rates = new KillRates(SlimeBow());
        var world = Start((IronAmmo, 95)) with { CurrentHitpoints = 990 };
        var run = EventLoop.Run(world, rates, ShotKey, KillGoal(Red, 50), new RunnablePolicy());
        var fight = Assert.Single(run.Merged());
        var time = Assert.IsType<CombatTiming>(CombatTiming.Measure(990, fight, Luck.Default));
        var stock = Assert.IsType<CombatStock>(CombatStock.Measure(990, fight, Luck.Default));
        Assert.Equal(stock.Samples, time.Samples);
        Assert.Equal(stock.Kills, time.Kills);
        Assert.Equal(stock.Chance, time.Chance);
        Assert.Equal(50, time.Kills);
        Assert.InRange(fight.Hours - time.EstimateHours, 0, 1 / CombatEngine.TicksPerHour);
        var seeds = new Random(2389);
        var raw = Enumerable.Range(0, time.Samples).Select(_ =>
        {
            var engine = new CombatEngine(fight.CombatSetup!, seeds.Next(), 990);
            engine.Run(e => e.Tally.Kills == 50, (long)(CombatEngine.TicksPerHour * 2));
            Assert.Equal(50, engine.Tally.Kills);
            Assert.Equal(0, engine.Tally.Deaths);
            return (engine.Tally.Hours, Paid: engine.Tally.Used[IronAmmo] <= 95);
        }).ToList();
        Assert.Equal(stock.Covered, raw.Count(r => r.Paid));
        Assert.Equal(raw.Count(r => r.Hours <= fight.Hours), time.ByEstimate);
        Assert.Equal(raw.Count(r => r.Paid && r.Hours <= fight.Hours), time.SuppliedByEstimate);
        Assert.Equal(raw.Count(r => r.Hours <= time.AtLuckHours), time.ByLuck);
        Assert.Equal(raw.Count(r => r.Paid && r.Hours <= time.AtLuckHours), time.SuppliedByLuck);
        Assert.True(time.ByLuck >= time.Chance * time.Samples);
        Assert.True(time.SuppliedByLuck < time.ByLuck);
        Assert.Equal(stock.Covered, time.Uninterrupted.Completed);
        Assert.Equal(time.SuppliedByEstimate, time.Uninterrupted.ByEstimate);
        Assert.Equal(time.SuppliedByLuck, time.Uninterrupted.ByLuck);
        var free = Assert.IsType<CombatTiming>(CombatTiming.Measure(990, fight with { OpeningSupplies = null }, LuckLevel.VerySafe));
        Assert.Null(free.SuppliedByLuck);
        Assert.Null(free.SuppliedByEstimate);
        Assert.Equal(new CombatFinish(free.Samples, free.ByEstimate, free.ByLuck, free.AtLuckHours, free.ByLuck), free.Uninterrupted);
        Assert.Equal(time.MedianHours, free.MedianHours);
        Assert.True(time.AtLuckHours < free.AtLuckHours);
        Assert.Null(CombatTiming.Measure(0, fight, Luck.Default));
        Assert.Null(CombatTiming.Measure(990, fight with { CountKills = false }, Luck.Default));
        Assert.Null(CombatTiming.Measure(990, fight with { Actions = 3.5 }, Luck.Default));
        Assert.Null(CombatTiming.Measure(990, fight with { FightProgress = null }, Luck.Default));
        Assert.Throws<OperationCanceledException>(() => CombatTiming.Measure(990, fight, Luck.Default, new(true)));
    }
}
