using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class SavedSupplyTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch;
    private static Dictionary<string, double> Qty(string item, double n = 1) => new() { [item] = n };
    private static readonly Dictionary<string, string> Selected = new() { ["veg"] = SavedSupplies.Plots, ["egg"] = SavedSupplies.Pastures };

    private sealed class Rates : IWorldRates, IFarmRates, IRanchRates
    {
        public string SkillEntity(string key) => key;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyDictionary<string, string> Sources { get; init; } = Selected;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key switch
        {
            "cook" =>
            [
                new("soup", "Soup", true, 1, 0, 10, Qty("soup", 10), Qty("veg", 10)),
                new("omelet", "Omelet", true, 1, 0, 10, Qty("omelet", 10), Qty("egg", 10)),
                new("stew", "Stew", true, 1, 0, 10, Qty("stew", 10), new Dictionary<string, double> { ["veg"] = 10, ["water"] = 10 }),
            ],
            "well" => [new("water", "Draw water", true, 1, 0, 1, Qty("water"), new Dictionary<string, double>())],
            "garden" =>
            [
                new("collect", "Pick seeds", true, 1, 0, 2, Qty("seed", 2), new Dictionary<string, double>()),
                new("dig", "Dig compost", true, 1, 0, 1, Qty("compost"), new Dictionary<string, double>()),
            ],
            _ => [],
        };

        string IFarmRates.Skill => "farm";
        public FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost)
        {
            var cost = recipe == "recycle" ? Qty("veg") : Qty("seed", recipe == "keep" ? 1.5 : 1);
            if (compost is not null) cost[compost] = 1;
            return new(recipe, 1, 2, 1, recipe == "orchard" ? 2 : 0, 0, recipe is "other" or "recycle" ? "other" : "veg", compost is null ? 5 : 8, 0,
                10, cost, Qty("wine"), true, false)
            {
                CanWater = true, FreeWatering = recipe == "sprinklers",
                Required = recipe == "keep" ? Qty("seed", 3) : cost,
            };
        }

        string IRanchRates.Skill => "ranch";
        public double FoodHours(WorldSnapshot world) => 1;
        public double MaintenanceHours(WorldSnapshot world) => 1;
        public double MaintenanceSkip(WorldSnapshot world, string land) => 0;
        public RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant) =>
            new([(1, new RanchTick(0, 10, Qty("egg", variant == "child" ? 0 : 2.5), 0))], Qty("grain"), 0,
                [new RanchTreat("fruit", 2, .1)], false, [], 10, 1, "child", Qty("gp", 5), Qty("token"), 0);
    }

    private static FarmingPlotSave Plot(string name = "P") =>
        new(name, FarmingPlotSave.Growing, "crop", 0, 0) { Selected = "crop", Due = Start.AddHours(1.5) };

    private static WorldSnapshot World(params FarmingPlotSave[] plots) => new()
    {
        Time = Start,
        Plots = WorldSnapshot.Empty<FarmingPlotSave>().AddRange(plots.Select(p => KeyValuePair.Create(p.Plot, p))),
        Pastures = WorldSnapshot.Empty<RanchingLandSave>().Add("pen",
            new("pen", true, "coop", 1, [new("hen", false, 1, 1, 1, false, 0, "adult", [], 600, 0)], [], [])),
        RanchClock = new(Start.AddHours(.5), Start.AddHours(.5), Start.AddHours(.5), null),
        Bank = WorldSnapshot.Empty<Flow>().Add("grain", 6),
    };

    private static WorldRun Run(WorldSnapshot w, WorldGoal g, PlanLists? lists = null, LoopOptions? loop = null,
        PlotChoice? choice = null, bool otherCrop = false, bool gather = false)
    {
        var sources = choice is null ? Selected : new Dictionary<string, string>(Selected) { [choice.Item] = SavedSupplies.ChosenPlots };
        if (otherCrop) sources = new Dictionary<string, string>(sources) { ["other"] = SavedSupplies.Plots };
        var rates = new Rates { Sources = sources };
        var passive = new SavedSupplies(sources, rates, rates, lists ?? PlanLists.None, x => x, x => x,
            choice is null ? null : new Dictionary<string, PlotChoice> { ["P"] = choice }) { GatherPlanting = gather };
        return EventLoop.Run(w, rates, g is ProductGoal ? ProductGoal.Inventory : "cook", g, new ProductionPolicy(product: g as ProductGoal),
            (loop ?? new()) with { WholeActions = true, Suppliers = ["cook", "well", "garden"], Passive = passive });
    }

    private static WorldGoal Cook(string row, int n) => new WorldGoal.Actions(n) { RowIds = new HashSet<string> { row } };

    [Fact]
    public void A_harvest_manual_or_automated_pays_for_a_recipe_once()
    {
        foreach (bool auto in new[] { false, true })
        {
            var w = World(Plot() with { AutoHarvest = auto });
            w = w with { Bank = w.Bank.Add("wine", 1).Add("veg", 40) };
            var r = Run(w.ReserveStock(false, new Dictionary<string, long> { ["veg"] = 40 }), Cook("soup", 5));
            Assert.True(r.Reached);
            Assert.Equal(2, r.Hours, 8);
            Assert.Equal(("Wait for veg to grow", 1.5), r.FirstSupply());
            var harvest = Assert.Single(r.Events, e => e.Event is PlotHarvested);
            Assert.Equal(!auto, harvest.Supply!.Manual);
            Assert.Equal(5, harvest.Supply.Gives["veg"]);
            Assert.Equal(auto ? 1 : 0, harvest.Supply.Costs.GetValueOrDefault("wine"));
            Assert.Equal(40, r.End.OwnedStock("veg"));
            Assert.Equal(0, r.End.Stock("veg"));
            Assert.Equal(5, r.End.Stock("soup"));
            Assert.Equal(10, r.End.Xp["farm"].Value);
        }
    }

    [Fact]
    public void A_ready_plot_fulfils_a_new_find_target_with_a_real_instruction_at_zero()
    {
        var w = World(Plot() with { State = FarmingPlotSave.Grown, Due = null, Product = "veg", ProductQuantity = 4 });
        w = w with { Bank = w.Bank.Add("veg", 10) };
        var r = Run(w, new ProductGoal("veg", 4, Gain: true));
        Assert.True(r.Reached);
        Assert.Equal(0, r.Hours);
        Assert.Equal(("Harvest veg on P", 0d), r.FirstSupply());
        Assert.Equal(14, r.End.Stock("veg"));
        Assert.DoesNotContain(Run(w, new ProductGoal("veg", 4)).Events, e => e.Supply is not null);
    }

    [Fact]
    public void Two_empty_plots_can_only_spend_a_single_seed_once()
    {
        var p = new FarmingPlotSave("P1", FarmingPlotSave.Empty, null, 0, 0) { Selected = "crop", SelectedCompost = "compost" };
        var w = World(p, p with { Plot = "P2" });
        w = w with { Bank = w.Bank.Add("seed", 1).Add("compost", 1) };
        var r = Run(w, new ProductGoal("veg", 9));
        Assert.False(r.Reached);
        Assert.Equal(2, r.Hours, 8);
        var plant = Assert.Single(r.Events, e => e.Event is PlotPlanted);
        Assert.Equal(("Plant veg on P1 with compost", 0d), r.FirstSupply());
        Assert.Equal(1, plant.Supply!.Costs["compost"]);
        Assert.Equal(1, plant.Supply.Costs["seed"]);
        Assert.Equal(8, r.End.Stock("veg"));
        Assert.Equal(0, r.End.Stock("seed"));
        var held = w.ReserveStock(false, new Dictionary<string, long> { ["seed"] = 1 });
        Assert.False(Run(held, new ProductGoal("veg", 5)).Reached);
        var banned = new PlanLists(new HashSet<string>(), new HashSet<string> { "seed" });
        Assert.False(Run(w, new ProductGoal("veg", 5), banned).Reached);
        var free = Run(held, new ProductGoal("veg", 5), new(new HashSet<string> { "seed" }, new HashSet<string>()));
        Assert.True(free.Reached);
        Assert.Equal(1, free.End.OwnedStock("seed"));
        Assert.DoesNotContain(free.Events, e => e.Supply?.Costs.ContainsKey("seed") == true);
    }

    [Fact]
    public void Other_inputs_can_be_gathered_while_the_crop_grows()
    {
        var r = Run(World(Plot()), Cook("stew", 2));
        Assert.True(r.Reached);
        Assert.Equal(2.2, r.Hours, 8);
        Assert.Equal(2, r.Stretches.Where(s => s.RowId == "water").Sum(s => s.Actions), 8);
        Assert.Equal(0, r.Stretches.Where(s => !s.Running).Sum(s => s.Hours));
        Assert.Equal(2, r.End.Stock("stew"));
        Assert.Equal(3, r.End.Stock("veg"));
    }

    [Fact]
    public void Pastures_pay_for_their_food_and_keep_producing_during_the_cook()
    {
        var r = Run(World(), Cook("omelet", 3));
        Assert.True(r.Reached);
        Assert.Equal(1.6, r.Hours, 8);
        Assert.Equal(2, r.Events.Count(e => e.Event is RanchProduced));
        Assert.Equal(4, r.End.Stock("grain"));
        Assert.Equal(1, r.End.Stock("egg"));
        Assert.Equal(3, r.End.Stock("omelet"));
        Assert.Equal(10 + 10 * .96, r.End.Xp["ranch"].Value, 8);
        Assert.Equal(2, r.Events.Sum(e => e.Supply?.Costs.GetValueOrDefault("grain") ?? 0));
        Assert.Equal(4, r.Events.Sum(e => e.Supply?.Gives.GetValueOrDefault("egg") ?? 0));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 1.5)]
    public void Already_offline_uses_only_paid_automation_until_return(bool automatic, double hours)
    {
        var w = World(Plot() with { AutoHarvest = automatic });
        var gap = new AwayPeriod(0, 3) { InProgress = (new HoldPolicy("idle", null), 0) };
        var r = Run(w with { Bank = w.Bank.Add("wine", 1) }, new ProductGoal("veg", 5), loop: new() { Away = [gap] });
        Assert.True(r.Reached);
        Assert.Equal(hours, r.Hours, 9);
        Assert.Equal(automatic ? 0 : 1, r.End.Stock("wine"));
        var harvest = Assert.Single(r.Events, e => e.Event is PlotHarvested);
        Assert.Equal(!automatic, harvest.Supply!.Manual);
        Assert.Equal(hours, harvest.Hours, 9);
        Assert.DoesNotContain(r.Events, e => e.Hours < 3 && e.Supply?.Manual == true);
    }

    [Fact]
    public void Offline_cap_pauses_saved_timers_until_return()
    {
        var w = World(Plot());
        var gap = new AwayPeriod(0, 4) { InProgress = (new HoldPolicy("idle", null), 0) };
        var r = Run(w, new ProductGoal("veg", 5), loop: new() { Away = [gap], OfflineCapHours = 1 });
        Assert.True(r.Reached);
        Assert.Equal(4.5, r.Hours, 9);
        Assert.DoesNotContain(r.Events, e => e.Event is LaneEvent && e.Hours > 1 && e.Hours < 4);
        Assert.Equal(4.5, Assert.Single(r.Events, e => e.Event is PlotGrown).Hours, 9);
    }

    [Fact]
    public void Loading_a_ready_or_empty_plot_does_not_repeat_a_state_change()
    {
        var ready = Plot() with { State = FarmingPlotSave.Grown, Due = null, Product = "veg", ProductQuantity = 4,
            AutoHarvest = true, AutoPlant = true, AutoCompost = true, SelectedCompost = "compost" };
        var w = World(ready);
        w = w with { Bank = w.Bank.Add("wine", 5).Add("seed", 1).Add("compost", 1) };
        var r = Run(w, new ProductGoal("veg", 4));
        Assert.True(r.Reached);
        Assert.Equal(("Harvest veg on P", 0d), r.FirstSupply());
        // The hand harvest empties the plot. Compost and replanting are
        // paid immediately even though the harvest completed the goal.
        Assert.Equal(3, r.End.Stock("wine"));
        Assert.Equal(0, r.End.Stock("seed"));
        Assert.Equal(0, r.End.Stock("compost"));
        Assert.Equal(FarmingPlotSave.Growing, r.End.Plots["P"].State);
        Assert.Single(r.Events, e => e.Event is PlotComposted && e.Supply!.Costs["compost"] == 1);
        Assert.Single(r.Events, e => e.Event is PlotPlanted { Auto: true } && e.Supply!.Costs["wine"] == 1);
        Assert.Single(r.Events, e => e.Supply?.Manual == true);

        var empty = ready with { State = FarmingPlotSave.Empty, Recipe = null, Product = null, ProductQuantity = 0, Compost = "compost" };
        var paid = Run(w with { Plots = w.Plots.SetItem("P", empty) }, new ProductGoal("veg", 8));
        Assert.True(paid.Reached);
        Assert.Equal(("Plant veg on P", 0d), paid.FirstSupply());
        Assert.DoesNotContain(paid.Events, e => e.Event is PlotPlanted && e.Supply!.Costs.ContainsKey("compost"));
        Assert.Equal(8, paid.End.Stock("veg"));
    }

    [Theory]
    [InlineData("crop", true, 4, 0, true, true)]
    [InlineData("crop", false, 4, 1, true, false)]
    [InlineData("sprinklers", true, 4, 1, true, true)]
    [InlineData("crop", true, 3, 0, false, true)]
    public void A_harvest_compost_plant_and_watering_each_need_their_own_wine(string recipe,
        bool autoCompost, int wine, int left, bool watered, bool composted)
    {
        var p = Plot() with { Recipe = recipe, Selected = recipe, SelectedCompost = "compost",
            AutoHarvest = true, AutoPlant = true, AutoCompost = autoCompost, AutoWater = true };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("wine", wine).Add("seed", 1).Add("compost", 1) };
        var r = Run(w, new ProductGoal("veg", 5));
        Assert.True(r.Reached);
        Assert.Equal(1.5, r.Hours);
        Assert.DoesNotContain(r.Events, e => e.Supply?.Manual == true);
        Assert.Equal(left, r.End.Stock("wine"));
        Assert.Equal(wine - left, r.Events.Sum(e => e.Supply?.Costs.GetValueOrDefault("wine") ?? 0));
        Assert.Equal(0, r.End.Stock("seed"));
        Assert.Equal(composted ? 0 : 1, r.End.Stock("compost"));
        Assert.Equal(watered, r.End.Plots["P"].Watered);
        Assert.Equal(composted ? "compost" : null, r.End.Plots["P"].Compost);
    }

    [Fact]
    public void A_planting_needs_the_full_seed_payment_even_with_preservation()
    {
        var w = World(new FarmingPlotSave("P", FarmingPlotSave.Empty, null, 0, 0) { Selected = "keep" });
        var goal = new ProductGoal("veg", 5);
        Assert.False(Run(w with { Bank = w.Bank.Add("seed", 2) }, goal).Reached);
        var r = Run(w with { Bank = w.Bank.Add("seed", 3) }, goal);
        Assert.True(r.Reached);
        Assert.Equal(1.5, r.End.Stock("seed"));
        Assert.Equal(1.5, Assert.Single(r.Events, e => e.Event is PlotPlanted).Supply!.Costs["seed"]);
    }

    [Fact]
    public void A_reserved_feed_cannot_revive_a_starving_herd_or_keep_an_impossible_order_pending()
    {
        var w = World();
        var pen = w.Pastures["pen"];
        w = w with { Pastures = w.Pastures.SetItem("pen", pen with { Animals = [pen.Animals[0] with { Hunger = .1, Satisfaction = .4 }] }) };
        var goal = new ProductGoal("egg", 2);
        var empty = Run(w.ReserveStock(false, new Dictionary<string, long> { ["grain"] = 6 }), goal);
        Assert.False(empty.Reached);
        Assert.True(empty.Hours <= .5);
        Assert.Equal(6, empty.End.OwnedStock("grain"));
        // The last hungry tick produces one egg before the failed feed.
        Assert.Equal(1, empty.End.Stock("egg"));
        Assert.Contains("feed", Assert.IsType<Stuck>(empty.Events.Last().Event).Why);
        var fed = Run(w, goal);
        Assert.True(fed.Reached);
        Assert.Equal(1.5, fed.Hours, 9);
        Assert.Equal(4, fed.End.Stock("grain"));
        Assert.Equal(3, fed.End.Stock("egg"));
        Assert.Equal([typeof(RanchProduced), typeof(RanchFed), typeof(RanchWorn)],
            fed.Events.Where(e => e.Hours == 1.5 && e.Event is LaneEvent).Select(e => e.Event.GetType()));
    }

    [Fact]
    public void A_replacement_pays_for_the_animal_and_treats_before_it_grows_up()
    {
        var w = World();
        var pen = w.Pastures["pen"];
        w = w with
        {
            Pastures = w.Pastures.SetItem("pen", pen with { AutoBuy = ["hen"], Animals = [pen.Animals[0] with { DiesAt = Start.AddHours(.25) }] }),
            Bank = w.Bank.Add("token", 1).Add("fruit", 2),
            Currencies = w.Currencies.Add("gp", 5),
        };
        var goal = new ProductGoal("egg", 2, Gain: true);
        var r = Run(w, goal);
        Assert.True(r.Reached);
        Assert.Equal(1.5, r.Hours, 9);
        Assert.Equal(0, r.End.Stock("fruit"));
        Assert.Equal(0, r.End.Stock("token"));
        Assert.Equal(0, r.End.Currencies["gp"].Value);
        var change = Assert.Single(r.Events, e => e.Event is AnimalDied { Rebought: true }).Supply!;
        Assert.Equal(5, change.Currencies["gp"]);
        Assert.Equal(1, change.Costs["token"]);
        Assert.Equal(2, change.Costs["fruit"]);
        var without = Run(w.ReserveStock(false, new Dictionary<string, long> { ["token"] = 1 }), goal);
        Assert.False(without.Reached);
        Assert.Equal(.25, without.Hours, 9);
        Assert.Equal(5, without.End.Currencies["gp"].Value);
    }

    [Fact]
    public void Start_an_empty_plot_before_gathering_the_other_ingredients()
    {
        var p = new FarmingPlotSave("P", FarmingPlotSave.Empty, null, 0, 0) { Selected = "crop" };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("seed", 1) };
        var r = Run(w, Cook("stew", 3));
        Assert.True(r.Reached);
        Assert.Equal(("Plant veg on P", 0d), r.FirstSupply());
        Assert.Equal(3.3, r.Hours, 8);
        Assert.Equal(3, r.Stretches.Where(s => s.RowId == "water").Sum(s => s.Actions), 8);
        Assert.Equal(0, r.Stretches.Where(s => !s.Running).Sum(s => s.Hours));
        Assert.Equal(2, r.End.Stock("veg"));
        Assert.Equal(3, r.End.Stock("stew"));
        var stocked = Run(w with { Bank = w.Bank.Add("veg", 3) }, Cook("stew", 3));
        Assert.Equal(1, stocked.End.Stock("seed"));
        Assert.DoesNotContain(stocked.Events, e => e.Event is PlotPlanted);
    }

    [Theory]
    [InlineData(false, "compost", "turn off Auto Plant", 2, 13)]
    [InlineData(true, "none", "turn off Auto Compost", 3, 10)]
    [InlineData(true, "compost", "select compost", 4, 13)]
    public void The_player_gets_a_setup_step_before_automatic_harvest_and_replanting(bool autoCompost, string compost,
        string expected, int payments, int yield)
    {
        var p = Plot() with { AutoCompost = autoCompost, AutoPlant = true, AutoHarvest = true, SelectedCompost = "old" };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("seed", 1).Add("old", 1).Add("compost", 1).Add("wine", 4) };
        var r = Run(w, new ProductGoal("veg", 10), choice: new("veg", "crop", compost));
        Assert.True(r.Reached);
        Assert.Equal(3.5, r.Hours, 9);
        Assert.Equal(($"On P, {expected} before harvesting", 0d), r.FirstSupply());
        var setup = Assert.Single(r.Events, e => e.Event is PlotConfigured);
        Assert.True(setup.Supply!.Manual);
        Assert.Empty(setup.Supply.Costs);
        Assert.Equal(4 - payments, r.End.Stock("wine"));
        Assert.Equal(yield, r.End.Stock("veg"));
        Assert.Equal(0, r.End.Stock("seed"));
        Assert.Equal(compost == PlotChoice.None ? 1 : 0, r.End.Stock("compost"));
        Assert.Equal(1, r.End.Stock("old"));
        Assert.Equal(p, w.Plots["P"]);
    }

    [Fact]
    public void A_chosen_crop_keeps_paid_compost_and_the_previous_crop_until_the_plot_is_free()
    {
        var p = new FarmingPlotSave("P", FarmingPlotSave.Empty, null, 0, 0) { Compost = "old" };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("seed", 1).Add("old", 1).Add("compost", 1) };
        var choice = new PlotChoice("veg", "crop", "compost");
        var goal = new ProductGoal("veg", 8);
        var r = Run(w, goal, choice: choice);
        Assert.True(r.Reached);
        Assert.Equal(("Plant veg on P", 0d), r.FirstSupply());
        Assert.Equal(1, r.End.Stock("old"));
        Assert.Equal(1, r.End.Stock("compost"));
        Assert.Equal(8, r.End.Stock("veg"));
        var taken = Plot() with { Recipe = "other" };
        var blocked = Run(w with { Plots = w.Plots.SetItem("P", taken) }, goal, choice: choice);
        Assert.False(blocked.Reached);
        Assert.Equal(taken, blocked.End.Plots["P"]);
        Assert.Null(blocked.FirstSupply());
    }

    [Fact]
    public void The_last_orchard_regrowth_can_require_a_selection_before_automatic_harvest()
    {
        var p = Plot() with { State = FarmingPlotSave.Regrowing, RegrowsLeft = 1, AutoHarvest = true, AutoPlant = true, Selected = "other" };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("seed", 1).Add("wine", 3) };
        var r = Run(w, new ProductGoal("veg", 10), choice: new("veg", "crop", null));
        Assert.True(r.Reached);
        Assert.Equal(("On P, select veg before harvesting", 0d), r.FirstSupply());
        Assert.Equal(0, r.End.Stock("wine"));
        Assert.Single(r.Events, e => e.Event is PlotPlanted { Auto: true });
        Assert.Equal(3.5, r.Hours, 9);
    }

    [Fact]
    public void Replant_while_using_the_first_harvest_for_the_active_recipe()
    {
        var p = Plot() with { State = FarmingPlotSave.Grown, Due = null, Product = "veg", ProductQuantity = 5 };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("seed", 1) };
        var r = Run(w, Cook("soup", 8), choice: new("veg", "crop", null));
        Assert.True(r.Reached);
        Assert.Equal(("Harvest veg on P", 0d), r.FirstSupply());
        Assert.Equal(0, Assert.Single(r.Events, e => e.Event is PlotPlanted).Hours);
        Assert.Equal(2.3, r.Hours, 8);
        Assert.Equal(1.5, r.Stretches.Where(s => !s.Running).Sum(s => s.Hours), 8);
        Assert.Equal(8, r.End.Stock("soup"));
        Assert.Equal(2, r.End.Stock("veg"));
        var shortOrder = Run(w, Cook("soup", 4), choice: new("veg", "crop", null));
        Assert.Equal(1, shortOrder.End.Stock("seed"));
        Assert.DoesNotContain(shortOrder.Events, e => e.Event is PlotPlanted);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Missing_compost_still_costs_one_automation_attempt_before_replanting(int wine, bool replanted)
    {
        var p = Plot() with { AutoCompost = true, SelectedCompost = "compost", AutoHarvest = true, AutoPlant = true };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("seed", 1).Add("wine", wine) };
        var r = Run(w, new ProductGoal("veg", 5));
        Assert.True(r.Reached);
        var attempt = Assert.Single(r.Events, e => e.Event is PlotComposted { Applied: false });
        Assert.Equal(1, attempt.Supply!.Costs["wine"]);
        Assert.False(attempt.Supply.Costs.ContainsKey("compost"));
        Assert.Null(r.End.Plots["P"].Compost);
        Assert.Equal(replanted, r.End.Plots["P"].State == FarmingPlotSave.Growing);
        Assert.Equal(replanted ? 0 : 1, r.End.Stock("seed"));
        Assert.Equal(0, r.End.Stock("wine"));
    }

    [Fact]
    public void Other_selected_crops_keep_growing_and_replanting_during_a_wait_but_cannot_unblock_a_missing_crop()
    {
        var other = Plot("B") with { Recipe = "other", Selected = "other", AutoHarvest = true, AutoPlant = true };
        var w = World(Plot() with { Due = Start.AddHours(5) }, other);
        w = w with { Bank = w.Bank.Add("seed", 1).Add("wine", 3) };
        var goal = new ProductGoal("veg", 5);
        var r = Run(w, goal, otherCrop: true);
        Assert.True(r.Reached);
        Assert.Equal(5, r.Hours);
        Assert.Equal(new[] { 1.5, 3.5 }, r.Events.Where(e => e.Event is PlotHarvested { Item: "other" }).Select(e => e.Hours));
        Assert.Equal(10, r.End.Stock("other"));
        Assert.Equal(0, r.End.Stock("wine"));
        var blocked = Run(w with { Plots = w.Plots.Remove("P") }, goal, otherCrop: true);
        Assert.False(blocked.Reached);
        Assert.Equal(0, blocked.Hours);
        Assert.Equal(3, blocked.End.Stock("wine"));
        var manual = Run(w with { Plots = w.Plots.SetItem("B", other with { AutoHarvest = false }) }, goal, otherCrop: true);
        Assert.Equal(FarmingPlotSave.Grown, manual.End.Plots["B"].State);
        Assert.Equal(0, manual.End.Stock("other"));
        Assert.Equal(3, manual.End.Stock("wine"));
    }

    [Fact]
    public void Without_spare_wine_give_the_manual_planting_instruction_with_the_crop_name()
    {
        var p = Plot() with { AutoPlant = true, AutoHarvest = true, Selected = "other" };
        var w = World(p);
        w = w with { Bank = w.Bank.Add("seed", 1).Add("wine", 1) };
        var r = Run(w, new ProductGoal("veg", 10), choice: new("veg", "crop", null, "Veg Tree"));
        Assert.True(r.Reached);
        Assert.Equal(("Wait for veg to grow", 1.5), r.FirstSupply());
        var plant = Assert.Single(r.Events, e => e.Event is PlotPlanted { Auto: false });
        Assert.Equal(1.5, plant.Hours);
        Assert.Equal("Plant Veg Tree on P", plant.Supply!.Label);
        Assert.DoesNotContain(r.Events, e => e.Event is PlotConfigured);
        Assert.Equal(0, r.End.Stock("wine"));
    }

    private static FarmingPlotSave Empty(string plot = "P", string recipe = "crop") =>
        new(plot, FarmingPlotSave.Empty, null, 0, 0) { Selected = recipe };

    [Fact]
    public void Gather_only_the_missing_seeds_for_each_full_planting_after_preservation()
    {
        var w = World(Empty(recipe: "keep"));
        w = w with { Bank = w.Bank.Add("seed", 3) };
        w = w.ReserveStock(false, new Dictionary<string, long> { ["seed"] = 1 });
        var goal = new ProductGoal("veg", 10);
        Assert.False(Run(w, goal).Reached);
        var r = Run(w, goal, gather: true);
        Assert.True(r.Reached);
        Assert.Equal(4.5, r.Hours, 8);
        var gathering = r.Stretches.Where(s => s.RowId == "collect").ToArray();
        Assert.Equal(3, gathering.Sum(s => s.Actions), 8);
        Assert.Equal(1.5, gathering.Max(s => s.To), 8);
        Assert.Equal(new[] { .5, 2.5 }, r.Events.Where(e => e.Event is PlotPlanted).Select(e => e.Hours));
        Assert.Equal(3, r.Events.Sum(e => e.Supply?.Costs.GetValueOrDefault("seed") ?? 0));
        Assert.Equal(3, r.End.OwnedStock("seed"));
        Assert.Equal(2, r.End.Stock("seed"));
        Assert.Equal(10, r.End.Stock("veg"));
    }

    [Fact]
    public void A_cooking_ingredient_can_need_a_seed_and_compost_before_it_has_a_rate()
    {
        var w = World(Empty());
        var r = Run(w, Cook("soup", 7), choice: new("veg", "crop", "compost"), gather: true);
        Assert.True(r.Reached);
        Assert.Equal(4.2, r.Hours, 8);
        Assert.Equal(1.5, Assert.Single(r.Events, e => e.Event is PlotPlanted).Hours);
        Assert.Equal(1, r.End.Stock("veg"));
        Assert.Equal(7, r.End.Stock("soup"));
        Assert.Equal(0, r.End.Stock("seed"));
        Assert.Equal(0, r.End.Stock("compost"));
        Assert.Equal(1, r.Stretches.Where(s => s.RowId == "collect").Sum(s => s.Actions));
        Assert.Equal(1, r.Stretches.Where(s => s.RowId == "dig").Sum(s => s.Actions));
    }

    [Fact]
    public void Saved_compost_is_optional_and_applied_compost_is_already_paid()
    {
        var p = Empty() with { SelectedCompost = "compost" };
        var bare = Run(World(p), new ProductGoal("veg", 5), gather: true);
        Assert.True(bare.Reached);
        Assert.Equal(2.5, bare.Hours, 8);
        Assert.DoesNotContain(bare.Stretches, s => s.RowId == "dig");
        var paid = Run(World(p with { Compost = "old" }), new ProductGoal("veg", 8),
            choice: new("veg", "crop", "compost"), gather: true);
        Assert.True(paid.Reached);
        Assert.Equal(2.5, paid.Hours, 8);
        Assert.DoesNotContain(paid.Stretches, s => s.RowId == "dig");
        Assert.DoesNotContain(paid.Events, e => e.Supply?.Costs.ContainsKey("old") == true);
    }

    [Theory]
    [InlineData(5, 2, 0)]
    [InlineData(9, 2.5, 1)]
    public void Plant_a_funded_plot_before_picking_extra_seeds_for_its_neighbour(int amount, double time, int extra)
    {
        var w = World(Empty(), Empty("Q"));
        w = w with { Bank = w.Bank.Add("seed", 1) };
        var r = Run(w, new ProductGoal("veg", amount), gather: true);
        Assert.True(r.Reached);
        Assert.Equal(("Plant veg on P", 0d), r.FirstSupply());
        Assert.Equal(time, r.Hours, 8);
        Assert.Equal(extra + 1, r.Events.Count(e => e.Event is PlotPlanted));
        Assert.Equal(extra, r.Stretches.Where(s => s.RowId == "collect").Sum(s => s.Actions));
        Assert.Equal(0, r.End.Stock("seed"));
    }

    [Fact]
    public void A_second_plot_can_supply_compost_but_the_two_crops_cannot_fund_each_other()
    {
        var w = World(Empty(), Empty("B", "other"));
        var goal = new ProductGoal("veg", 8);
        var choice = new PlotChoice("veg", "crop", "other");
        var r = Run(w, goal, choice: choice, otherCrop: true, gather: true);
        Assert.True(r.Reached);
        // Pick the second seed while compost is growing on B.
        Assert.Equal(4.5, r.Hours, 8);
        Assert.Equal(new[] { .5, 2.5 }, r.Events.Where(e => e.Event is PlotPlanted).Select(e => e.Hours));
        Assert.Equal(2, r.Stretches.Where(s => s.RowId == "collect").Sum(s => s.Actions));
        Assert.Equal(2, r.Events.Sum(e => e.Supply?.Costs.GetValueOrDefault("seed") ?? 0));
        Assert.Equal(4, r.End.Stock("other"));
        Assert.Equal(8, r.End.Stock("veg"));
        Assert.Equal(0, r.End.Stock("seed"));
        var cyclic = Run(World(Empty(), Empty("B", "recycle")), goal, choice: choice, otherCrop: true, gather: true);
        Assert.False(cyclic.Reached);
        Assert.Equal(0, cyclic.Hours);
        Assert.DoesNotContain(cyclic.Events, e => e.Supply is not null);
    }

    [Fact]
    public void Get_seeds_before_drawing_water_so_both_ingredients_are_ready_for_cooking()
    {
        var r = Run(World(Empty()), Cook("stew", 3), gather: true);
        Assert.True(r.Reached);
        Assert.Equal(3.8, r.Hours, 8);
        Assert.Equal(.5, Assert.Single(r.Events, e => e.Event is PlotPlanted).Hours);
        Assert.Equal(.5, r.Stretches.First(s => s.RowId == "water").From);
        Assert.Equal(3, r.Stretches.Where(s => s.RowId == "water").Sum(s => s.Actions), 8);
        Assert.Equal(0, r.Stretches.Where(s => !s.Running).Sum(s => s.Hours));
        Assert.Equal(3, r.End.Stock("stew"));
        Assert.Equal(2, r.End.Stock("veg"));
    }

    [Fact]
    public void Start_compost_during_the_first_crop_when_another_planting_is_needed()
    {
        var w = World(Plot() with { Compost = "old" }, Empty("B", "other"));
        w = w with { Bank = w.Bank.Add("seed", 2) };
        var choice = new PlotChoice("veg", "crop", "other");
        var r = Run(w, new ProductGoal("veg", 15), choice: choice, otherCrop: true, gather: true);
        Assert.True(r.Reached);
        Assert.Equal(4, r.Hours, 8);
        Assert.Equal(("Plant other on B", 0d), r.FirstSupply());
        var waits = r.Merged().Where(s => s.SupplyItem is not null).ToList();
        Assert.Equal(new[] { "veg", "other", "veg" }, waits.Select(s => s.SupplyItem));
        Assert.Equal(new[] { 1.5, .5, 2 }, waits.Select(s => s.Hours));
        Assert.Equal(1.5, r.Events.First(e => e.Event is PlotHarvested { Plot: "P" }).Hours);
        Assert.Equal(2, Assert.Single(r.Events, e => e.Event is PlotPlanted { Plot: "P", Compost: "other" }).Hours);
        Assert.Equal(4, r.End.Stock("other"));
        Assert.Equal(16, r.End.Stock("veg"));
        Assert.Equal(0, r.End.Stock("seed"));
        var shortOrder = Run(w, new ProductGoal("veg", 8), choice: choice, otherCrop: true, gather: true);
        Assert.Equal(1.5, shortOrder.Hours, 8);
        Assert.Equal(2, shortOrder.End.Stock("seed"));
        Assert.DoesNotContain(shortOrder.Events, e => e.Event is PlotPlanted);
    }

    [Fact]
    public void Count_all_orchard_regrowth_before_collecting_another_seed()
    {
        var p = Plot() with { Recipe = "orchard", Selected = "orchard" };
        var r = Run(World(p), new ProductGoal("veg", 15), gather: true);
        Assert.True(r.Reached);
        Assert.Equal(3.5, r.Hours, 8);
        Assert.Equal(3, r.Events.Count(e => e.Event is PlotHarvested));
        Assert.DoesNotContain(r.Stretches, s => s.Running);
        Assert.Equal(0, r.End.Stock("seed"));
    }

    private static ProductGoal Harvests(string recipe, int count) => new("veg", count, Gain: true)
    {
        Work = new GuildWork("harvest", "farming", GuildMeasure.Harvest, count) { Subject = recipe },
    };

    [Fact]
    public void Guild_harvests_use_the_matching_recipe_once_per_plot_even_on_large_stacks()
    {
        var world = World(Plot(), Empty("Q"));
        world = world with { Bank = world.Bank.Add("veg", 100).Add("seed", 1) };
        var r = Run(world, Harvests("crop", 2));
        Assert.True(r.Reached);
        Assert.Equal(2, r.Hours);
        Assert.Equal(110, r.End.Stock("veg"));
        Assert.Equal(0, r.End.Stock("seed"));
        Assert.Equal(2, r.Events.Count(e => e.Supply?.TaskProgress == 1));
        Assert.Equal(["P", "Q"], r.Events.Select(e => e.Event).OfType<PlotHarvested>().Select(e => e.Plot));
        var wrong = Run(world, Harvests("orchard", 1));
        Assert.False(wrong.Reached);
        Assert.DoesNotContain(wrong.Events, e => e.Supply?.TaskProgress > 0);
    }

    [Theory]
    [InlineData(3, 0, 3.5)]
    [InlineData(4, 1, 5.5)]
    public void Guild_harvests_count_regrowth_and_prepare_only_the_remaining_plantings(int count, int seeds, double hours)
    {
        var world = World(Plot() with { Recipe = "orchard", Selected = "orchard" });
        var r = Run(world, Harvests("orchard", count), gather: true);
        Assert.True(r.Reached);
        Assert.Equal(hours, r.Hours, 8);
        Assert.Equal(count, r.Events.Count(e => e.Event is PlotHarvested));
        Assert.Equal(count, r.Events.Sum(e => e.Supply?.TaskProgress ?? 0));
        Assert.Equal(seeds, r.Stretches.Where(s => s.RowId == "collect").Sum(s => s.Actions));
    }

    [Fact]
    public void Guild_product_totals_count_stacks_from_the_right_skill_and_ignore_the_bank()
    {
        var w = World(Plot());
        w = w with { Bank = w.Bank.Add("egg", 100).Add("veg", 20) };
        static ProductGoal Goal(string key, string item, int count) => new(item, count, Gain: true)
        {
            Work = new GuildWork("guild", key, GuildMeasure.ItemGained, count) { Subject = item },
        };
        var farm = Run(w, Goal("farming", "veg", 5));
        Assert.True(farm.Reached);
        Assert.Equal(1.5, farm.Hours);
        Assert.Equal(5, farm.Events.Sum(e => e.Supply?.TaskProgress ?? 0));
        var ranch = Run(w, Goal("ranching", "egg", 3));
        Assert.True(ranch.Reached);
        Assert.Equal(1.5, ranch.Hours);
        Assert.Equal(4, ranch.Events.Sum(e => e.Supply?.TaskProgress ?? 0));
        Assert.Equal(104, ranch.End.Stock("egg"));
        Assert.False(Run(w, Goal("ranching", "veg", 1)).Reached);
        Assert.Equal(0, Goal("farming", "veg", 1).Work!.Rate(
            new PlanRow("supplier", "Supplier", true, 1, 0, 1, Qty("veg", 500), Qty("seed"))));
    }

    [Fact]
    public void Pasture_shortfalls_identify_missing_feed_wear_and_lost_animals_separately()
    {
        var rates = new Rates();
        var passive = new SavedSupplies(Selected, rates, rates, PlanLists.None, x => x, x => x);
        var w = World();
        var hungry = w with { Bank = w.Bank.Clear() };
        Assert.Contains("grain", passive.Shortfall("egg", hungry));
        Assert.DoesNotContain("Repair", passive.Shortfall("egg", hungry));
        var broken = w with { Pastures = w.Pastures.SetItem("pen", w.Pastures["pen"] with { Maintenance = 0 }) };
        Assert.Contains("Repair", passive.Shortfall("egg", broken));
        Assert.DoesNotContain("grain", passive.Shortfall("egg", broken));
        Assert.Contains("No animal", passive.Shortfall("egg", w with { Pastures = w.Pastures.Clear() }));
    }
}
