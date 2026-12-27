// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Smithing_one_bar_unlocks_a_firemaking_supplier_in_the_same_order()
    {
        const string smith = "MelvorBase:Smithing", fire = "MelvorBase:Firemaking";
        const string bar = "MelvorBase:CopperBar", ore = "MelvorBase:CopperOre";
        const string core = "MelvorBase:BlessedCore", glass = "MelvorBase:MoltenGlass";
        using var watch = SyntheticPlanner(out var planner);
        var rates = new WorldPlanRates(planner, new([]))
        {
            Sources = new Dictionary<string, string>
            {
                [bar] = WorldSources.Row("smithing", bar),
                [glass] = WorldSources.Row("firemaking", core),
            },
        };
        double next = ExperienceTable.XpForLevel(72);
        var start = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(smith, new(next - 1)).Add(fire, new(next)),
            Bank = WorldSnapshot.Empty<Flow>().Add(ore, new(1)).Add(core, new(1)),
        };
        var initial = rates.Rows(start, "firemaking");
        Assert.False(initial.Single(r => r.RowId == core).Unlocked);
        var order = new WorldGoal.Stock(new Dictionary<string, double> { [bar] = 1, [glass] = 20 });
        WorldRun Run(WorldSnapshot w) => EventLoop.Run(w, rates, ProductGoal.Inventory, order,
            new ProductionPolicy(), new LoopOptions { Suppliers = ["smithing", "firemaking"], WholeActions = true });

        var result = Run(start);
        Assert.True(result.Reached);
        Assert.Equal([bar, core], result.Stretches.Select(s => s.RowId));
        Assert.Equal(20, result.End.Stock(glass));
        Assert.Equal(1, result.End.Stock(bar));
        Assert.Equal(0, result.End.Stock(core));
        Assert.Equal(0, result.End.Stock(ore));
        Assert.True(result.End.Xp[smith].Value >= next);
        Assert.True(rates.Rows(result.End, "firemaking").Single(r => r.RowId == core).Unlocked);

        // A sibling rollout that missed the level must not borrow this unlock.
        var lower = start with { Xp = start.Xp.SetItem(smith, new(next - 100)) };
        var blocked = Run(lower);
        Assert.False(blocked.Reached);
        Assert.Equal(0, blocked.End.Stock(glass));
        Assert.Equal(1, blocked.End.Stock(core));
        Assert.Same(initial, rates.Rows(lower, "firemaking"));
        Assert.Same(initial, rates.Rows(start, "firemaking"));
    }

    [GameDataFact]
    public void Terra_reprices_mining_at_projected_strength_and_reuses_it_until_the_next_level()
    {
        const string mine = "MelvorBase:Mining", strength = "MelvorBase:Strength", terra = "MelvorBase:Terra";
        using var watch = SyntheticPlanner(out var planner);
        var rates = new WorldPlanRates(planner, new([]));
        var start = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(mine, new(ExperienceTable.XpForLevel(79)))
                .Add(strength, new(ExperienceTable.XpForLevel(22))),
            Astrology = WorldSnapshot.Empty<ConstellationNodes>().Add(terra, new([], ["MelvorBase:TerraMajor2"])),
        };
        var later = start with { Xp = start.Xp.SetItem(strength, new(ExperienceTable.XpForLevel(50))) };
        var before = rates.Rows(start, "mining");
        var after = rates.Rows(later, "mining");
        var fresh = new WorldPlanRates(planner, new([])).Rows(later, "mining");
        Assert.Contains(after, r => r.Unlocked && before.Single(b => b.RowId == r.RowId).XpPerHour < r.XpPerHour);
        Assert.Equal(fresh.Select(r => (r.RowId, r.XpPerHour, r.ActionsPerHour)),
            after.Select(r => (r.RowId, r.XpPerHour, r.ActionsPerHour)));
        var unrelated = later with { Xp = later.Xp.SetItem(strength, new(ExperienceTable.XpForLevel(50) + 1))
            .SetItem("MelvorBase:Fletching", new(ExperienceTable.XpForLevel(60))) };
        Assert.Same(after, rates.Rows(unrelated, "mining"));
        Assert.Same(before, rates.Rows(start, "mining"));
    }

    private sealed class EquipForSupply(string row, string ingredient, WorldAction equip) : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => c.Rows.First(r => r.RowId == row && r.Unlocked);

        public WorldAction? Act(Choice c)
        {
            if (c.World.Toolbelts.Count != 0) return null;
            // Force the opening price lookup before changing the Mining toolbelt.
            Assert.True(c.Gather!(ingredient) > 0);
            return equip;
        }
    }

    [GameDataFact]
    public void A_toolbelt_change_reprices_the_mining_step_inside_a_smithing_plan()
    {
        const string smith = "MelvorBase:Smithing", mine = "MelvorBase:Mining", hat = "MelvorBase:NoviceMiningHat";
        const string bar = "MelvorBase:RuniteBar", ore = "MelvorBase:RuniteOre", coal = "MelvorBase:Coal";
        using var watch = SyntheticPlanner(out var planner);
        var rates = new WorldPlanRates(planner, new([]))
        {
            Sources = new Dictionary<string, string> { [ore] = WorldSources.Row("mining", ore) },
        };
        var xp = new Flow(ExperienceTable.XpForLevel(85));
        var start = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(smith, xp).Add(mine, xp),
            Bank = WorldSnapshot.Empty<Flow>().Add(coal, new(600)).Add(hat, new(1)),
        };
        WorldSnapshot Equip(WorldSnapshot s) => s.WithToolbelt(mine,
            new Dictionary<string, string?> { ["MelvorBase:MiningHelmet"] = hat }) with { Bank = s.Bank.Remove(hat) };
        var before = rates.Rows(start, "mining").Single(r => r.RowId == ore);
        var after = new WorldPlanRates(planner, new([])).Rows(Equip(start), "mining").Single(r => r.RowId == ore);
        Assert.True(after.ActionsPerHour > before.ActionsPerHour);
        var gear = new WorldAction("equip:" + hat, "Equip a Mining hat", 0, Equip);
        var run = EventLoop.Run(start, rates, "smithing", new WorldGoal.Actions(10) { RowIds = new HashSet<string> { bar } },
            new EquipForSupply(bar, ore, gear), new LoopOptions { Suppliers = ["mining"], WholeActions = true });
        Assert.True(run.Reached);
        var mined = Assert.Single(run.Stretches, s => s.RowId == ore);
        Assert.Equal(after.ActionsPerHour, mined.Actions / mined.Hours, 7);
        Assert.Equal(after.XpPerHour, mined.XpPerHour, 7);
        Assert.Equal(0, run.End.Stock(hat));
        Assert.Equal(hat, run.End.Toolbelts[mine]["MelvorBase:MiningHelmet"].Item);
    }

    private sealed class StrengthSupply : IWorldRates
    {
        public const string Item = "hide", Strength = "MelvorBase:Strength";

        public string? SkillEntity(string key) => key == ProductGoal.Inventory ? ProductGoal.BankEntity : WorldCombat.Entity(key);
        public string? SkillKey(string entity) => WorldCombat.Key(entity);
        public int TechniqueCap(string techniqueId) => 1;

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            if (WorldCombat.DropOf(key) != Item) return [];
            double speed = ExperienceTable.SkillLevel(w.Xp[Strength].Value) >= 2 ? 10 : 2;
            var fight = new PlanCombatSource("cow", "Cow", speed, new Dictionary<string, double> { [Strength] = speed },
                new Dictionary<string, double> { [Item] = speed }, new Dictionary<string, double>());
            return [WorldCombat.Fight(fight, null)!];
        }
    }

    [Fact]
    public void A_strength_level_during_a_supply_fight_updates_the_remaining_whole_kills()
    {
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(StrengthSupply.Strength, new(ExperienceTable.XpForLevel(2) - 1)),
        };
        var order = new WorldGoal.Stock(new Dictionary<string, double> { [StrengthSupply.Item] = 4 });
        var run = EventLoop.Run(world, new StrengthSupply(), ProductGoal.Inventory, order,
            new ProductionPolicy(), new LoopOptions { CombatSuppliers = true, WholeActions = true });
        Assert.True(run.Reached);
        Assert.Equal(0.5 + 0.3, run.Hours, 8);
        Assert.Equal(4, run.End.Stock(StrengthSupply.Item), 8);
        Assert.Equal(1, run.Stretches[0].Actions, 8);
        Assert.Equal(3, run.Stretches[1].Actions, 8);
        Assert.Equal(ExperienceTable.XpForLevel(2) + 3, run.End.Xp[StrengthSupply.Strength].Value, 8);
    }

    [GameDataFact]
    public void Parallel_draws_agree_with_serial_fights_across_levels_and_the_last_slayer_kill()
    {
        const string cow = "MelvorBase:MagicCow", hide = "MelvorBase:Cowhide", craft = "MelvorBase:Crafting";
        const string row = "MelvorBase:StripedHyenaLeather";
        using var watch = SyntheticPlanner(out var planner, ListSave(95));
        var world = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch).Snapshot(watch.Current!);
        var task = new SlayerTask("MelvorBase:Kuren", cow, 4, 1, false, false, []);
        double next = ExperienceTable.XpForLevel(96);
        var start = world with
        {
            Xp = world.Xp.SetItem(craft, new Flow(next - 1)),
            SlayerTasks = world.SlayerTasks.SetItem(task.MasterId, task),
        };
        var goal = new WorldGoal.Xp(craft, next + 1_500) { RowIds = new HashSet<string> { row } };
        var loop = new LoopOptions { CombatSuppliers = true, WholeActions = true, IsFree = item => item != hide };
        BranchTree Run(bool parallel)
        {
            var rates = new WorldPlanRates(planner, new([])) { Sources = Via(hide, WorldSources.Enemy(cow)) };
            rates.OnSave(start);
            var leather = Assert.Single(rates.Rows(start, "crafting"), r => r.RowId == row && r.Unlocked && r.Variant is null);
            Assert.True(leather.Costs.GetValueOrDefault(hide) > 0);
            var fight = Assert.Single(rates.Rows(start, WorldCombat.DropPrefix + hide));
            Assert.True(fight.Unlocked);
            return ForkLoop.Run(start, rates, new SimOdds(TestEnv.Data), "crafting", goal, new RunnablePolicy(loop.IsFree), loop,
                new ForkOptions { CombatSamples = 64, SupplyExample = parallel ? Luck.Default : null, SupplyWorkers = parallel ? 4 : 1 });
        }

        var serial = Run(false);
        var compact = Run(true);
        Assert.Equal(64, compact.LootSamples);
        Assert.Equal(1, compact.ReachedChance);
        Assert.Equal(serial.Leaves.Select(l => (l.Run.End.Hash, l.Time)), compact.Leaves.Select(l => (l.Run.End.Hash, l.Time)));
        var example = Assert.Single(compact.Leaves, l => l.Run.Stretches.Count > 0).Run;
        Assert.Equal(serial.ExampleAt(Luck.Default)!.End.Hash, example.End.Hash);
        Assert.Contains(example.Stretches, s => s.EnemyId == cow);
        Assert.Contains(example.Stretches, s => s.RowId == row);
        Assert.True(example.End.Xp[craft].Value > next);
        // A supply route clears the last known task and records completion.
        // The next actual assignment comes from the next save.
        Assert.Null(example.End.SlayerTasks[task.MasterId].EnemyId);
        Assert.Equal(1, example.End.Statistics[SlayerGoal.CompletedKey(task.MasterId)]);
        Assert.Single(example.Events, e => e.Event is SlayerCompleted { Enemy: cow });
    }

    [GameDataFact]
    public void Fletching_stations_spend_the_full_bill_and_unlock_in_sequence()
    {
        const string smith = "MelvorBase:Smithing", fletch = "MelvorBase:Fletching";
        const string bar = "MelvorBase:MithrilBar", rune = "MelvorBase:RuniteBar", shaft = "MelvorBase:ArrowShaft";
        const string fourth = "MelvorBase:FletchingStationIV", fifth = "MelvorBase:FletchingStationV";
        using var watch = SyntheticPlanner(out var planner);
        var rates = new WorldPlanRates(planner, new([]));
        var shop = new ShopUpgrades(TestEnv.Data);
        double xp = ExperienceTable.XpForLevel(62);
        var start = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(smith, new(ExperienceTable.XpForLevel(70))).Add(fletch, new(xp)),
            ShopPurchases = WorldSnapshot.Empty<int>().Add("MelvorBase:FletchingStationI", 1)
                .Add("MelvorBase:FletchingStationII", 1).Add("MelvorBase:FletchingStationIII", 1),
            Currencies = WorldSnapshot.Empty<Flow>().Add(UnitCosts.Gold, new(350_000)),
            Bank = WorldSnapshot.Empty<Flow>().Add(bar, new(249)).Add(rune, new(500))
                .Add("MelvorBase:MithrilOre", new(1)).Add("MelvorBase:Coal", new(2)).Add("MelvorBase:NormalLog", new(1)),
        };
        var first = Assert.Single(shop.Available(start, fletch), u => u.Id == fourth);
        Assert.DoesNotContain(shop.Available(start, fletch), u => u.Id == fifth);
        var second = Assert.Single(shop.Available(start with { ShopPurchases = start.ShopPurchases.Add(fourth, 1) },
            fletch), u => u.Id == fifth);
        var run = HorizonSearch.Evaluate(start, rates, shop, "fletching", new WorldGoal.Xp(fletch, xp + 2),
            new FastestPolicy(), [new SearchStep.Buy(first, 1), new SearchStep.Buy(second, 0), new SearchStep.Run(shaft, null, "Arrow Shafts")],
            new LoopOptions { EquipmentSuppliers = ["smithing"], WholeActions = true }).Run;

        Assert.True(run.Reached);
        Assert.Equal([bar, shaft], run.Stretches.Select(t => t.RowId));
        Assert.Equal(fourth, run.Stretches[0].ForUpgrade);
        Assert.Equal(1, run.Stretches[0].Actions);
        Assert.Equal(9, run.End.Xp[smith].Value - start.Xp[smith].Value, 9);
        var purchases = run.Events.Select(e => e.Event).OfType<ActionTaken>().ToArray();
        Assert.Equal([fourth, fifth], purchases.Select(t => t.Id));
        Assert.Equal(250, purchases[0].ItemCosts![bar]);
        Assert.Equal(100_000, purchases[0].CurrencyCosts![UnitCosts.Gold]);
        Assert.Equal(500, purchases[1].ItemCosts![rune]);
        Assert.Equal(250_000, purchases[1].CurrencyCosts![UnitCosts.Gold]);
        Assert.All(purchases, t => Assert.Equal(0, t.Hours));
        Assert.Equal(new GoldFlow(350_000, 0, 350_000, 0), GoldFlow.Of(run));
        foreach (var id in new[] { bar, rune, "MelvorBase:MithrilOre", "MelvorBase:Coal" })
            Assert.Equal(0, run.End.Stock(id));
        // Station III adds one shaft and 2% preservation. II and IV
        // together double the full stack on 5% of attempts.
        Assert.Equal(0.02, run.End.Stock("MelvorBase:NormalLog"), 9);
        Assert.Equal(21 * 1.05, run.End.Stock(shaft), 9);
        Assert.DoesNotContain(shop.Available(run.End, fletch), u => u.Id is fourth or fifth);
    }
}
