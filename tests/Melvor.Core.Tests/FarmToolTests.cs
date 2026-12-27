// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class FarmToolTests
{
    private const string Skill = Farming.Entity, Plot = "MelvorBase:Allotment1", Corn = "MelvorBase:Corn";
    private const string Potion = "MelvorBase:FarmingPotion", Super = "MelvorBase:SuperFarmingPotionP2A";
    private const string Utility = "MelvorBase:FarmingUtility1", Pod = "MelvorBase:PoisonPod";
    private const string Second = "MelvorBase:FarmingUtility2", Jar = "MelvorBase:FirefliesinaJarFarming";
    private static readonly DateTime Start = DateTime.UnixEpoch;

    private static IFarmRates Rates(bool training)
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var source = new WorldFarmRates(lk, new CalcView(lk, null));
        return training ? source.ForTraining() : source;
    }

    private static WorldSnapshot Growing(params (string Slot, string Item, int Qty)[] tools)
    {
        var crop = new FarmingPlotSave(Plot, FarmingPlotSave.Growing, Corn, 0, 0) { Selected = Corn, Due = Start.AddHours(1) };
        var w = new WorldSnapshot
        {
            Time = Start,
            Plots = WorldSnapshot.Empty<FarmingPlotSave>().Add(Plot, crop),
            Xp = WorldSnapshot.Empty<Flow>().Add(Skill, ExperienceTable.XpForLevel(95)),
        };
        var belt = WorldSnapshot.Empty<ToolSlot>();
        foreach (var (slot, item, qty) in tools) belt = belt.Add(slot, new(item, qty));
        return w with { Toolbelts = w.Toolbelts.Add(Skill, belt) };
    }

    [GameDataFact]
    public void Growth_freezes_the_product_before_the_last_potion_and_only_harvesting_uses_the_jar()
    {
        foreach (bool training in new[] { false, true })
        {
            var farm = Rates(training);
            var lane = new FarmLane(Plot, farm) { SavedActions = true };
            var w = Growing((Potion, Super, 1), (Utility, Pod, 3), (Second, Jar, 1));
            var cycle = farm.Cycle(w, Plot, Corn, null)!;
            var grown = lane.Fire(new PlotGrown(Plot, Corn), new(w, 1, Start, false));
            var ready = grown.World;
            Assert.Null(grown.Automatic);
            Assert.Contains(WorldInput.Toolbelts, grown.Touched);
            Assert.Equal(cycle.ProductPerHarvest, ready.Plots[Plot].ProductQuantity);
            Assert.False(ready.Toolbelts[Skill].ContainsKey(Potion));
            Assert.Equal(2, ready.Toolbelts[Skill][Utility].Quantity);
            Assert.Equal(1, ready.Toolbelts[Skill][Second].Quantity);
            Assert.True(farm.Cycle(ready, Plot, Corn, null)!.ProductPerHarvest < cycle.ProductPerHarvest);
            Assert.Null(lane.Next(new(ready, 1, Start, false)));

            var now = new LaneView(ready, 2, Start, true);
            var harvest = Assert.IsType<PlotHarvested>(lane.Next(now)!.Value.Event);
            Assert.False(harvest.Auto);
            var picked = lane.Fire(harvest, now).World;
            Assert.Equal(harvest.Quantity, picked.Stock(Corn));
            Assert.Equal(2, picked.Toolbelts[Skill][Utility].Quantity);
            Assert.False(picked.Toolbelts[Skill].ContainsKey(Second));
            Assert.Equal(3, w.Toolbelts[Skill][Utility].Quantity);
        }
    }

    [GameDataFact]
    public void Planting_pays_the_discount_before_spending_the_potion_and_never_uses_a_growth_only_potion()
    {
        foreach (bool training in new[] { false, true })
        {
            var farm = Rates(training);
            var lane = new FarmLane(Plot, farm) { SavedActions = true };
            foreach (var (item, charges) in new[] { (Super, 2), (Super, 1), ("MelvorBase:FarmingPotionP2A", 1) })
            {
                var w = Growing((Potion, item, charges), (Utility, Pod, 1), (Second, Jar, 1));
                var empty = w.Plots[Plot] with { State = FarmingPlotSave.Empty, Recipe = null, Due = null };
                w = w with { Plots = w.Plots.SetItem(Plot, empty) };
                var cycle = farm.Cycle(w, Plot, Corn, null)!;
                var seed = Assert.Single(cycle.Required);
                Assert.True(cycle.PerPlanting[seed.Key] < seed.Value);
                var attempt = new PlotPlanted(Plot, Corn, null, false);
                Assert.Same(w, lane.Fire(attempt, new(w, 0, Start, true)).World);
                w = w with { Bank = w.Bank.Add(seed.Key, seed.Value) };
                var planted = lane.Fire(attempt, new(w, 0, Start, true)).World;
                Assert.Equal(seed.Value - cycle.PerPlanting[seed.Key], planted.Stock(seed.Key), 8);
                Assert.Equal(charges - (item == Super ? 1 : 0), planted.Toolbelts[Skill].GetValueOrDefault(Potion).Quantity);
                Assert.Equal(1, planted.Toolbelts[Skill][Utility].Quantity);
                Assert.Equal(1, planted.Toolbelts[Skill][Second].Quantity);
                var fresh = Rates(false).Cycle(planted, Plot, Corn, null)!;
                var crop = lane.Fire(new PlotGrown(Plot, Corn), new(planted, cycle.GrowHours, Start, false)).World;
                Assert.Equal(fresh.ProductPerHarvest, crop.Plots[Plot].ProductQuantity);
                Assert.Equal(Jar, Assert.Single(crop.Toolbelts[Skill]).Value.Item);
            }
        }
    }

    [GameDataFact]
    public void Rates_reuse_a_smaller_stack_but_recheck_the_last_charge_and_an_item_swap()
    {
        foreach (bool training in new[] { false, true })
        {
            var farm = Rates(training);
            var many = Growing((Potion, Super, 100));
            var last = Growing((Potion, Super, 1));
            var other = Growing((Potion, "MelvorBase:FarmingPotionP2B", 1));
            var bare = Growing();
            FarmCycle Cycle(WorldSnapshot w) => farm.Cycle(w, Plot, Corn, null)!;
            var boosted = Cycle(many);
            Assert.Same(boosted, Cycle(last));
            Assert.True(Cycle(other).ProductPerHarvest < boosted.ProductPerHarvest);
            Assert.True(Cycle(bare).ProductPerHarvest < boosted.ProductPerHarvest);
            Assert.Equal(boosted.ProductPerHarvest, Cycle(many).ProductPerHarvest);
        }
    }
}
