// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    private static WorldStretch Encounter(CombatSetupInput input, double seconds, double kills = 0) =>
        new(Key, "fight", "Slime", null, 0, seconds / 3600, 99, 99, 0, kills, D(), D(), true)
        {
            EnemyId = input.Enemy.Id, Replay = new(input, 0), CountKills = kills > 0,
        };

    [GameDataFact]
    public void Timed_risk_never_uses_an_attack_past_the_last_tick()
    {
        var input = BowFight();
        var reference = new CombatEngine(input, 123, 80);
        reference.Run(e => e.Tally.Deaths > 0, (long)CombatEngine.TicksPerHour);
        Assert.Equal(1, reference.Tally.Deaths);
        var engine = new CombatEngine(input, 123, 80);
        engine.RunUntilDeath(reference.Tick - 1, 1000, default);
        Assert.Equal(reference.Tick - 1, engine.Tick);
        Assert.Equal(0, engine.Tally.Deaths);
        engine.RunUntilDeath(reference.Tick, 1000, default);
        Assert.Equal(reference.Tick, engine.Tick);
        Assert.Equal(1, engine.Tally.Deaths);
        Assert.Equal(reference.Tally.Kills, engine.Tally.Kills);
        Assert.Equal(engine.MaxHitpoints, engine.CurrentHitpoints);
    }

    [GameDataFact]
    public void Combat_risk_caps_saved_HP_and_rechecks_after_damage_or_a_new_target()
    {
        var fight = Encounter(BowFight(), 77, 5);
        var capped = Assert.IsType<CombatRisk>(CombatRisk.Measure(1200, [fight]));
        Assert.Equal(1200, capped.SavedHp);
        Assert.Equal(990, capped.StartHp);
        Assert.Equal(5, capped.Kills);
        Assert.Same(capped, CombatRisk.Measure(1200, [fight]));
        var injured = Assert.IsType<CombatRisk>(CombatRisk.Measure(695, [fight]));
        Assert.Equal(695, injured.StartHp);
        Assert.True(injured.Deaths > capped.Deaths);
        Assert.Equal(injured.DeathChance * 2 / 11, injured.LossChance!.Value, 10);
        var one = Assert.IsType<CombatRisk>(CombatRisk.Measure(695, [fight with { Actions = 1 }]));
        Assert.Equal(1, one.Kills);
        Assert.True(one.Deaths < injured.Deaths);

        // Independent seeds and the regular, unconstrained engine stop exactly on a kill or death.
        int deaths = 0;
        const int trials = 384;
        for (int i = 0; i < trials; i++)
        {
            var engine = new CombatEngine(fight.CombatSetup!, 90331 + i * 13097, 695);
            engine.Run(e => e.Tally.Kills >= 5 || e.Tally.Deaths > 0, (long)CombatEngine.TicksPerHour);
            if (engine.Tally.Deaths > 0) deaths++;
        }
        Assert.InRange(Math.Abs(injured.DeathChance - (double)deaths / trials), 0, 0.075);
    }

    [GameDataFact]
    public void Combat_risk_carries_damage_over_a_supply_break_and_charges_only_the_first_fatal_setup()
    {
        var input = BowFight();
        var first = Encounter(input, 46, 3);
        var gap = new WorldStretch("fletching", "arrows", "Arrows", null, first.To, 1, 40, 42, 0, 0, D(), D(), true);
        var second = Encounter(input with { Loadout = input.Loadout with { Prayers = ["MelvorBase:ProtectItem"] } }, 46, 3)
            with { From = 1, To = 1 + first.Hours };
        var firstOnly = Assert.IsType<CombatRisk>(CombatRisk.Measure(695, [first]));
        var both = Assert.IsType<CombatRisk>(CombatRisk.Measure(695, [first, gap, second]));
        Assert.Equal(2, both.Steps);
        Assert.Equal(6, both.Kills);
        Assert.True(both.Deaths > firstOnly.Deaths * 2);
        Assert.False(both.PenaltyAt(0)!.Protected);
        Assert.True(both.PenaltyAt(1)!.Protected);
        Assert.Equal(firstOnly.LossChance!.Value, both.LossChance!.Value, 10);
        // A nonintegral step needs a timed replay for the entire route.
        var partial = Assert.IsType<CombatRisk>(CombatRisk.Measure(695, [first, second with { Actions = 2.5 }]));
        Assert.Null(partial.Kills);
        Assert.True(partial.Deaths > firstOnly.Deaths);
    }

    [GameDataFact]
    public void Combat_risk_requires_an_entire_route_and_disposes_of_incomplete_trials()
    {
        var s = Encounter(BowFight(), 1);
        Assert.Null(CombatRisk.Measure(null, [s]));
        Assert.Null(CombatRisk.Measure(20, []));
        Assert.Null(CombatRisk.Measure(20, [s, s with { Replay = null }]));
        Assert.Null(CombatRisk.Measure(20, Enumerable.Repeat(s, 1025)));
        Assert.Throws<OperationCanceledException>(() => CombatRisk.Measure(20, [s], new CancellationToken(true)));
        var empty = Assert.IsType<CombatRisk>(CombatRisk.Measure(20, [s]));
        Assert.Equal(0, empty.Deaths);
        Assert.Throws<OperationCanceledException>(() => CombatRisk.Measure(20, [s], new CancellationToken(true)));
    }

    [GameDataFact]
    public void An_incomplete_route_can_still_block_a_fatal_opening_fight()
    {
        var first = Encounter(BowFight(), 46, 3);
        var route = CombatRisk.Measure(1, [first, first with { Replay = null }]);
        Assert.Null(route);
        var blocked = Assert.IsType<CombatRisk>(WorldView.BlockingRisk(route, null, first, 1, LuckLevel.Practical, default));
        Assert.Equal(1, blocked.Steps);
        Assert.Equal(blocked.Samples, blocked.Deaths);
        Assert.Null(WorldView.BlockingRisk(route, null, first, 990, LuckLevel.Practical, default));
        Assert.Null(WorldView.BlockingRisk(route, null, first, null, LuckLevel.Practical, default));
        Assert.Null(WorldView.BlockingRisk(route, null, null, 1, LuckLevel.Practical, default));
    }

    [GameDataFact]
    public void Combat_risk_replays_the_planned_food_and_removes_the_previous_bonus()
    {
        const string old = "MelvorBase:Lasagna", next = "MelvorBase:MangoPancake";
        var plain = BowFight();
        var original = SkillFood.With(plain.PlayerMods, plain.Data.Get("Item", old), CombatFight.Entity);
        var input = plain with { Food = new(old, null, original), PlayerMods = original, Loadout = plain.Loadout with { FoodId = old } };
        var first = Encounter(input, 77, 5);
        var second = first with { From = first.To, To = 2 * first.To, FightFood = next };
        var setup = Assert.IsType<CombatSetupInput>(second.CombatSetup);
        Assert.Same(setup, second.CombatSetup);
        Assert.Same(input, first.CombatSetup);
        Assert.Equal(next, setup.Loadout.FoodId);
        Assert.Equal(next, setup.Food!.ItemId);
        Assert.Equal(plain.PlayerMods.Entries, setup.Food.ModsWithout.Entries);
        Assert.Equal("PercentDamageTaken", Assert.Single(setup.PlayerMods.Entries, e => e.Source.Kind == "Food").Name);
        var direct = plain with
        {
            Food = new(next, null, plain.PlayerMods), Loadout = plain.Loadout with { FoodId = next },
            PlayerMods = SkillFood.With(plain.PlayerMods, plain.Data.Get("Item", next), CombatFight.Entity),
        };
        var expected = Assert.IsType<CombatRisk>(CombatRisk.Measure(695, [Encounter(direct, 77, 5)]));
        var actual = Assert.IsType<CombatRisk>(CombatRisk.Measure(695, [second]));
        Assert.Equal(expected.Deaths, actual.Deaths);
        Assert.Equal(expected.LossChance, actual.LossChance);
        Assert.Null(CombatRisk.Measure(695, [first with { FightFood = "missing" }]));

        var route = new WorldRun(new(), new(), [first, second], [], true, second.To);
        Assert.Equal(2, route.Merged().Count);
        Assert.Single((route with { Stretches = [first, second with { FightFood = null }] }).Merged());
    }

    [GameDataFact]
    public void Delayed_eating_checks_the_duration_remaining_HP_and_stock_before_ordering()
    {
        // Ten kills an hour, ten HP lost per kill. Eat a pie at 20 HP.
        var replay = new CombatReplay(BowFight(), 0) { FirstMeal = new("pie", 100, 100, 20, 20, 20) };
        var rates = new Rates(Bare with { Replay = replay, XpPerHour = D() });
        var full = Start(("pie", 3)) with { CurrentHitpoints = 100 };
        var options = new LoopOptions { WholeActions = true };
        var shortRun = Drops(rates, full, 14, options);
        Assert.True(shortRun.Reached);
        Assert.Equal(3, shortRun.End.Stock("pie"), 8);
        var hurt = Drops(rates, full with { CurrentHitpoints = 90 }, 14, options);
        Assert.True(hurt.Reached);
        Assert.Equal(2, hurt.End.Stock("pie"), 8);
        var longRun = Drops(rates, full, 24, options);
        Assert.True(longRun.Reached);
        Assert.Equal(0, longRun.End.Stock("pie"), 8);
        var scarce = Start(("pie", 1)) with { CurrentHitpoints = 100 };
        var shop = Drops(rates, scarce, 24, options with { FightShopping = ShopForFight });
        Assert.True(shop.Reached);
        Assert.Equal(3, shop.Stretches.Sum(s => s.Costs.GetValueOrDefault("pie")), 8);
        Assert.Equal(0, shop.End.Stock("pie"), 8);
        var cook = Drops(rates, scarce, 24, options with { Suppliers = ["cook"] });
        Assert.True(cook.Reached);
        Assert.Equal(2, cook.Stretches.Where(s => s.RowId == "pie").Sum(s => s.Actions), 8);
        Assert.Equal(3, cook.Stretches.Sum(s => s.Costs.GetValueOrDefault("pie")), 8);
    }
}
