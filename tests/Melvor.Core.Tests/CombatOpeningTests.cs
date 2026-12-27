// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    // One cast needs two runes. Keeping the imbuement active on the
    // same turn takes a third. The expected spend per kill is only 0.7.
    private static PlanCombatSource Casting() => Bare with
    {
        Costs = D(("rune", 7)),
        Replay = new CombatReplay(BowFight(), 100)
        {
            Runes = [new("rune", 2)], ImbuementRunes = [new("rune", 1)],
        },
    };

    [GameDataFact]
    public void The_first_cast_needs_both_payments_even_with_preservation()
    {
        var rates = new Rates(Casting());
        var whole = new LoopOptions { WholeActions = true };
        foreach (var missing in new[] { 0, 0.4, 1, 2, 2.99 })
        {
            var blocked = Drops(rates, Start(("rune", missing)), 2, whole);
            Assert.False(blocked.Reached);
            Assert.Equal(0, blocked.Hours);
            Assert.Equal(missing, blocked.End.Stock("rune"));
        }
        var ok = Drops(rates, Start(("rune", 3)), 2, whole);
        Assert.True(ok.Reached);
        Assert.Equal(0.1, ok.Hours, 9);
        Assert.Equal(2.3, ok.End.Stock("rune"), 9);
        var step = Assert.Single(ok.Merged());
        Assert.Equal(3, step.OpeningSupplies!["rune"]);
        Assert.Equal(0.7, step.Costs["rune"], 9);
    }

    [GameDataFact]
    public void A_full_first_cast_can_change_the_enemy_or_require_a_real_refill()
    {
        var fast = Casting();
        var slow = Bare with { EnemyId = "calf", Gives = D(("hide", 10)) };
        var world = Start(("rune", 1));
        var opts = new LoopOptions { WholeActions = true };
        var alternative = Drops(new Rates(fast, slow), world, 2, opts);
        Assert.True(alternative.Reached);
        Assert.Equal("calf", Assert.Single(alternative.Merged()).EnemyId);

        var refill = Drops(new Rates(fast), world, 2, opts with { Suppliers = ["runecraft"] });
        Assert.True(refill.Reached);
        var plan = refill.Merged();
        Assert.Equal(2, plan.Count);
        Assert.Equal("rune", plan[0].RowId);
        Assert.Equal(2, plan[0].Actions);
        Assert.Equal(3, plan[1].OpeningSupplies!["rune"]);
        Assert.Equal(2.3, refill.End.Stock("rune"), 9);
        Assert.Equal(0.1 + 2d / 30, refill.Hours, 9);
    }

    [GameDataFact]
    public void Fight_shopping_orders_the_unprotected_shortfall_before_the_cast()
    {
        var world = Start(("rune", 9));
        world = (world with { LockedBank = world.LockedBank.Add("rune", 8) }).ReserveStock(true, null);
        var rates = new Rates(Casting());
        var opts = new LoopOptions { WholeActions = true, FightShopping = ShopForFight };
        var bought = Drops(rates, world, 2, opts);
        Assert.True(bought.Reached);
        Assert.Equal(2, Receipts(bought)["rune"]);
        Assert.Equal(0, Assert.Single(bought.Events, e => e.Event is Converted).Hours);
        Assert.Equal(3, Assert.Single(bought.Merged()).OpeningSupplies!["rune"]);
        Assert.Equal(2.3, bought.End.Stock("rune"), 9);
        Assert.Equal(8, bought.End.ReservedBank["rune"]);

        var free = Drops(rates, world, 2, opts with { IsFree = id => id == "rune" });
        Assert.True(free.Reached);
        Assert.Empty(Receipts(free));
        Assert.Equal(1, free.End.Stock("rune"));
        var offline = Drops(rates, world, 2, opts with { Away = [new(0, 0.25)] });
        Assert.True(offline.Reached);
        Assert.Equal(0.25, Assert.Single(offline.Events, e => e.Event is Converted).Hours, 9);
        Assert.Equal(0.35, offline.Hours, 9);
    }

    [GameDataFact]
    public void A_completely_preserved_arrow_still_has_to_be_equipped()
    {
        const string arrow = "MelvorBase:IronArrows";
        var rates = new Rates(Bare with { Replay = new CombatReplay(BowFight(), 100) { Ammo = arrow } });
        var opts = new LoopOptions { WholeActions = true };
        var world = Start((arrow, 0.8));
        Assert.False(Drops(rates, world, 2, opts).Reached);
        var bought = Drops(rates, world, 2, opts with { FightShopping = ShopForFight });
        Assert.True(bought.Reached);
        Assert.Equal(1, Receipts(bought)[arrow]);
        Assert.Equal(1.8, bought.End.Stock(arrow), 9);
        Assert.Empty(Assert.Single(bought.Merged()).Costs);
        Assert.True(Drops(rates, Start((arrow, 1)), 2, opts).Reached);
    }

    [GameDataFact]
    public void The_simulator_cannot_fire_with_an_empty_quiver()
    {
        const string arrow = "MelvorBase:IronArrows";
        var setup = BowFight();
        foreach (int count in new[] { 0, 1, 3 })
        {
            var engine = new CombatEngine(setup with { Supplies = new Dictionary<string, long> { [arrow] = count } }, 770);
            engine.Run(e => e.OutOfSupplies, (long)CombatEngine.TicksPerHour);
            Assert.True(engine.OutOfSupplies);
            Assert.Equal(count, engine.Tally.PlayerAttacks);
            Assert.Equal(count, engine.Tally.Used.GetValueOrDefault(arrow));
            Assert.Equal(0, engine.SuppliesLeft![arrow]);
        }
    }

    [GameDataFact]
    public void A_water_strike_can_start_before_there_is_enough_for_drench()
    {
        const string water = "MelvorBase:WaterRune", mind = "MelvorBase:MindRune", body = "MelvorBase:BodyRune";
        var data = TestEnv.Data;
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:WaterStaff" };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        var setup = BowFight() with
        {
            PlayerMods = mods, Loadout = new(gear, "MelvorBase:Offensive", "MelvorBase:WaterStrike", [], null),
            ImbuementId = "MelvorBase:DrenchI",
        };
        CombatEngine Try(int amount)
        {
            var supply = new Dictionary<string, long> { [water] = amount, [mind] = 1, [body] = 1 };
            var engine = new CombatEngine(setup with { Supplies = supply }, 113);
            engine.Run(e => e.OutOfSupplies || e.Tally.PlayerAttacks > 0, (long)CombatEngine.TicksPerHour);
            return engine;
        }

        var shortSpell = Try(1);
        Assert.True(shortSpell.OutOfSupplies);
        Assert.Equal(0, shortSpell.Tally.PlayerAttacks);
        Assert.Empty(shortSpell.Tally.Used);
        var shortBonus = Try(2);
        Assert.Equal(1, shortBonus.Tally.PlayerAttacks);
        Assert.Equal(2, shortBonus.Tally.Used[water]);
        Assert.DoesNotContain(body, shortBonus.Tally.Used.Keys);
        Assert.Contains(shortBonus.Log, entry => entry.Id == "imbuement");
        var ready = Try(3);
        Assert.Equal(1, ready.Tally.PlayerAttacks);
        Assert.DoesNotContain(ready.Log, entry => entry.Id == "imbuement");
        var bill = ready.Replay(1).FirstAttack!;
        Assert.Equal(3, bill.Count);
        Assert.Equal(3, bill[water]);
        Assert.Equal(1, bill[mind]);
        Assert.Equal(1, bill[body]);
        foreach (var (item, quantity) in bill) Assert.Equal(quantity, ready.Tally.Used[item]);
    }

    [GameDataFact]
    public void The_last_equipped_arrow_is_separate_from_the_bank_stack()
    {
        const string arrow = "MelvorBase:IronArrows", slot = "MelvorBase:Ammo";
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:OakBow", [slot] = arrow };
        var setup = new CombatRequest(gear, "MelvorBase:Accurate", null, [], "none");
        var request = new SimRequest("MelvorBase:RainbowSlime", null, "none", null, null, false, false,
            false, "hours", 1, null, 770, setup);
        foreach (var (worn, bank, expected) in new[] { (1, 0, 1), (1, 10, 1), (3, 10, 3), (0, 4, 4) })
        {
            string path = Path.GetTempFileName();
            try
            {
                var parts = WorldCombat.Skills.ToDictionary(s => s.Entity,
                    _ => ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(99))));
                if (worn > 0)
                    parts[EquipmentReader.CombatEntity] = (EquipmentReader.ComponentId, FormatTests.Region(w =>
                    {
                        byte[] active = FormatTests.Region(r => { r.Write(worn); r.Write(false); r.Write(true); r.Write(arrow); });
                        w.Write(1); w.Write(slot); w.Write(active.Length); w.Write(active);
                        w.Write(0); // No saved loadouts.
                    }));
                File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, extra: parts,
                    bankItems: bank > 0 ? new Dictionary<string, int> { [arrow] = bank } : null));
                using var watch = new SaveWatcher(() => path);
                watch.Poll();
                Assert.Null(watch.Error);
                var enemies = new EnemyView(lookup, new ItemView(lookup, watch));
                var sim = new SimView(lookup, watch, new CombatView(lookup, enemies, watch), enemies);
                var job = sim.StartCombatSim(request);
                Assert.True(SpinWait.SpinUntil(() => sim.CombatSimStatus(job.JobId)?.Finished == true, TimeSpan.FromSeconds(15)));
                var status = sim.CombatSimStatus(job.JobId)!;
                Assert.Null(status.Error);
                var result = Assert.IsType<SimResultDto>(status.Result);
                Assert.Contains("Out of", result.StopReason);
                Assert.Equal(expected, Assert.Single(result.Spent, s => s.Item.Id == arrow).Total);
                Assert.Equal(0, Assert.Single(result.Counters, c => c.Name.StartsWith("Left:", StringComparison.Ordinal)).Total);
            }
            finally { File.Delete(path); }
        }
    }

    [GameDataFact]
    public void An_unaffordable_opening_cast_does_not_win_a_short_training_window()
    {
        var summary = CombatFight.Summarize(BowFight(), 10, 1);
        var candidate = new OptimizerCandidate(new Dictionary<string, string>(), new Dictionary<string, string>(), [],
            null, "Accurate", null, summary, 0, 0);
        var fast = WorldCombat.Fight(Casting(), "fast")! with { Training = candidate };
        var slow = WorldCombat.Fight(Bare, "slow")! with { Training = candidate, XpPerHour = fast.XpPerHour / 2 };
        var world = Start(("rune", 1));
        var window = new Choice(world, 0, "magic", [fast, slow], null, [], false)
        {
            TrainingXp = 1, TrainingWindowHours = 0.1, Gather = item => item == "rune" ? 0.1 : null,
        };
        Assert.Equal(0, EventLoop.WindowBatch(world, fast, 0.1, null, window.Gather));
        Assert.Same(slow, new RunnablePolicy().Choose(window));
        Assert.Same(fast, new RunnablePolicy().Choose(window with { World = Start(("rune", 3)) }));
        Assert.Same(fast, new RunnablePolicy(_ => true).Choose(window));
    }
}
