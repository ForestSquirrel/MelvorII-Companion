// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class PastureToolTests
{
    private const string Skill = Ranching.Entity;
    private const string Potion = "MelvorBase:RanchingPotion", Super = "MelvorBase:SuperRanchingPotionP2B";
    private const string Utility = "MelvorBase:RanchingUtility1", Honeycomb = "MelvorBase:GiantHoneycomb";
    private const string Tool = "MelvorBase:RanchingTool", Kit = "MelvorBase:IronsteelRepairKit";
    private const string Chicken = "MelvorBase:Chicken", Grain = "MelvorBase:Grain", Gp = "MelvorBase:GoldPieces";
    private const string Land2 = "MelvorBase:Land2", Land10 = "MelvorBase:Land10";
    private static readonly DateTime Start = DateTime.UnixEpoch;

    private static IRanchRates Rates(bool isolated)
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var rates = new WorldRanchRates(lk, new CalcView(lk, null));
        return isolated ? rates.ForHerdForecast() : rates;
    }

    private static WorldSnapshot Chickens(int grain, double hunger, params (string Slot, string Item, int Qty)[] tools)
    {
        var hen = new RanchingAnimalSave(Chicken, false, hunger, 1, 1, true, 0, "MelvorBase:ChickenAdult", [], 600, 0);
        RanchingLandSave Land(string id) => new(id, true, "MelvorBase:ChickenEnclosure", 1, [hen], [], []);
        var w = new WorldSnapshot
        {
            Time = Start,
            Bank = WorldSnapshot.Empty<Flow>().Add(Grain, new Flow(grain)),
            Pastures = WorldSnapshot.Empty<RanchingLandSave>().Add(Land10, Land(Land10)).Add(Land2, Land(Land2)),
            RanchClock = new RanchingClockSave(Start, Start, Start, null),
        };
        var belt = WorldSnapshot.Empty<ToolSlot>();
        foreach (var (slot, item, qty) in tools) belt = belt.Add(slot, new ToolSlot(item, qty));
        return w with { Toolbelts = w.Toolbelts.Add(Skill, belt) };
    }

    [GameDataFact]
    public void Last_meal_goes_to_the_first_occupied_land_in_configuration_order()
    {
        foreach (bool isolated in new[] { false, true })
        {
            var lane = new RanchLane(Rates(isolated));
            var w = Chickens(10, .4);
            var paid = lane.Fire(new RanchFed(), new(w, 0, Start, false)).World;
            Assert.Equal(1, paid.Pastures[Land2].Animals[0].Hunger);
            Assert.Equal(.3, paid.Pastures[Land10].Animals[0].Hunger, 10);
            Assert.Equal(0, paid.Stock(Grain));
        }
    }

    [GameDataFact]
    public void Honeycomb_spends_before_each_attempt_and_never_reduces_the_recipe_payment()
    {
        foreach (bool isolated in new[] { false, true })
        {
            var rates = Rates(isolated);
            var lane = new RanchLane(rates);
            var w = Chickens(20, 0, (Utility, Honeycomb, 2));
            var hen = rates.Animal(w, Land2, Chicken, null)!;
            Assert.Equal(10, hen.Eats[Grain]);
            Assert.Equal(.03, hen.FoodKeep, 10);
            var fed = lane.Fire(new RanchFed(), new(w, 0, Start, false) { ReportCosts = true });
            Assert.Equal(19.7, fed.Costs![Grain], 10);
            Assert.Equal(.97, fed.World.Pastures[Land2].Animals[0].Hunger, 10);
            Assert.Equal(1, fed.World.Pastures[Land10].Animals[0].Hunger);
            Assert.Empty(fed.World.Toolbelts[Skill]);
            Assert.Equal(0, rates.Animal(fed.World, Land2, Chicken, null)!.FoodKeep);
            Assert.Equal(2, PassiveTools.Spent(w, fed.World, Skill)![Honeycomb]);
            Assert.Contains(WorldInput.Toolbelts, fed.Touched);

            var missed = Chickens(9, .4, (Utility, Honeycomb, 3));
            var hungry = lane.Fire(new RanchFed(), new(missed, 0, Start, true)).World;
            Assert.Equal(9, hungry.Stock(Grain));
            Assert.Equal(1, hungry.Toolbelts[Skill][Utility].Quantity);
            Assert.Equal(.303, hungry.Pastures[Land10].Animals[0].Hunger, 10);
        }
    }

    [GameDataFact]
    public void All_products_roll_before_the_first_XP_award_and_kit_charges_follow_distinct_positive_stacks()
    {
        foreach (bool isolated in new[] { false, true })
        {
            var rates = Rates(isolated);
            var lane = new RanchLane(rates);
            var w = Chickens(20, 1, (Potion, Super, 1), (Tool, Kit, 5));
            var tick = Assert.IsType<RanchProduced>(lane.Next(new(w, 0, Start, false))!.Value.Event);
            Assert.Equal(4, tick.Items.Count);
            Assert.Equal(Math.Floor(2 * 4 * 1.1 * 1.12), tick.Items["MelvorBase:Feathers"]);
            Assert.Equal(31 * (1.1 + 1), tick.Xp, 9);
            var end = lane.Fire(tick, new(w, 0, Start, false)).World;
            Assert.Equal(1, Assert.Single(end.Toolbelts[Skill]).Value.Quantity);
            Assert.Equal(Kit, end.Toolbelts[Skill][Tool].Item);
            Assert.Equal(1, w.Toolbelts[Skill][Potion].Quantity);
            var fed = lane.Fire(new RanchFed(), new(end, 0, Start, false)).World;
            Assert.Equal(0, fed.Stock(Grain));
            Assert.Equal(.03, rates.MaintenanceSkip(fed, Land2), 10);
            var second = lane.Fire(lane.Produce(fed), new(fed, 1, Start, false)).World;
            Assert.Empty(second.Toolbelts[Skill]);
            Assert.Equal(0, rates.MaintenanceSkip(second, Land2));
        }
    }

    [GameDataFact]
    public void A_hungry_herd_uses_no_kit_charges_and_pets_or_purchases_spend_only_on_XP()
    {
        var lane = new RanchLane(Rates(true));
        var start = Chickens(0, 0, (Potion, Super, 6), (Tool, Kit, 1));
        var w = start with { Currencies = start.Currencies.Add(Gp, new Flow(12_000)) };
        var tick = lane.Produce(w);
        var hungry = lane.Fire(tick, new(w, 0, Start, false)).World;
        Assert.Empty(tick.Items);
        Assert.Equal(1, hungry.Toolbelts[Skill][Tool].Quantity);
        Assert.Equal(4, hungry.Toolbelts[Skill][Potion].Quantity);
        var pet = new AnimalsPetted(2);
        Assert.Same(hungry, lane.Fire(pet, new(hungry, 0, Start, false)).World);
        var petted = lane.Fire(pet, new(hungry, 0, Start, true)).World;
        Assert.Equal(2, petted.Toolbelts[Skill][Potion].Quantity);
        var asked = lane.Fire(new AnimalWantsPets(Land2, 0), new(petted, 1, Start, true)).World;
        var again = lane.Fire(pet, new(asked, 1, Start, true)).World;
        Assert.Equal(2, again.Toolbelts[Skill][Potion].Quantity);
        var order = new HerdPurchase(Land2, "Two chicks", new Dictionary<string, double>(),
            new Dictionary<string, double> { [Gp] = 12_000 }, Animal: Chicken, Count: 2);
        var bought = lane.Fire(order, new(again, 1, Start, true));
        Assert.Contains(WorldInput.Toolbelts, bought.Touched);
        Assert.Equal(3, bought.World.Pastures[Land2].Animals.Count);
        Assert.Equal(Kit, Assert.Single(bought.World.Toolbelts[Skill]).Value.Item);
    }

    [GameDataFact]
    public void Reuse_a_pending_product_tick_only_for_the_same_herd_and_player_rates()
    {
        var lane = new RanchLane(Rates(false));
        var w = Chickens(20, 1, (Utility, Honeycomb, 2));
        var tick = lane.Produce(w);
        var changed = w with { Bank = w.Bank.Remove(Grain), Time = Start.AddMinutes(2) };
        Assert.Same(tick, lane.Produce(changed));
        var belt = w.Toolbelts[Skill].SetItem(Utility, new ToolSlot(Honeycomb, 1));
        var less = changed with { Toolbelts = changed.Toolbelts.SetItem(Skill, belt) };
        var refreshed = lane.Produce(less);
        Assert.NotSame(tick, refreshed);
        Assert.Same(refreshed, lane.Produce(less));
        var empty = less with { Pastures = less.Pastures.Clear() };
        Assert.Empty(lane.Produce(empty).Items);
        Assert.NotEmpty(lane.Produce(w).Items);
    }
}
