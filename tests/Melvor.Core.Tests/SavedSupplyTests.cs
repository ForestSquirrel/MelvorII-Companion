// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class SavedSupplyTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch;
    private static Dictionary<string, double> Qty(string item, double n = 1) => new() { [item] = n };
    private static readonly Dictionary<string, string> Selected = new() { ["veg"] = SavedSupplies.Plots, ["egg"] = SavedSupplies.Pastures };

    private sealed class Rates(bool pets = false, double purchaseXp = 0) : IWorldRates, IFarmRates, IRanchRates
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
            "stable" =>
            [
                new("thresh", "Thresh grain", true, 1, 0, 10, Qty("grain", 10), new Dictionary<string, double>()),
                new("chop", "Chop wood", true, 1, 0, 100, Qty("wood", 100), new Dictionary<string, double>()),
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
        public IReadOnlyList<ToolUse> Tools(WorldSnapshot world, string recipe) =>
        [
            new("potion", "mix", "FarmingRecipePlanted", 1, 0, 100, null),
            new("potion", "mix", "FarmingRecipeGrown", 1, 0, 100, null),
            new("utility", "jar", "FarmingRecipeHarvested", 1, 0, 100, null),
            new("guard", "scarecrow", "FarmingRecipeGrown", 1, .5, 100, null),
        ];
        public GrainBatch? Mill(WorldSnapshot world, string recipe) => recipe == "mill"
            ? new("grain", 20, 3, 18000, new Dictionary<string, int> { ["wheat"] = 10 }) : null;
        public FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost)
        {
            if (recipe == "flower") return new(recipe, 1, 1, 0, 0, 2, null, 0, 0, 0, Qty("seed"), Qty("wine"), true, true);
            var cost = recipe == "recycle" ? Qty("veg") : Qty("seed", recipe == "keep" ? 1.5 : 1);
            if (compost is not null) cost[compost] = 1;
            var belt = world.Toolbelts.GetValueOrDefault("farm");
            var paid = new Dictionary<string, double>(cost);
            if (belt?.ContainsKey("utility") == true && paid.ContainsKey("seed")) paid["seed"] *= .8;
            int amount = (compost is null ? 5 : 8) + (belt?.ContainsKey("potion") == true ? 2 : 0);
            return new(recipe, 1, 2, 1, recipe == "orchard" ? 2 : 0, 0, recipe is "other" or "recycle" ? "other" : "veg", amount, 0,
                10, paid, Qty("wine"), true, false)
            {
                CanWater = true, FreeWatering = recipe == "sprinklers",
                Required = recipe == "keep" ? Qty("seed", 3) : cost,
            };
        }

        string IRanchRates.Skill => "ranch";
        public double FoodHours(WorldSnapshot world) => 1;
        public double MaintenanceHours(WorldSnapshot world) => 1;
        public double MaintenanceSkip(WorldSnapshot world, string land) => 0;
        public EnclosureRepair Repair(RanchingLandSave land) => new(land.Land, $"Repair {land.Land}",
            Qty("wood", EnclosureRepair.Quantity(1500, land.Maintenance)), Qty("gp"));
        public RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant) =>
            new([(1, new RanchTick(0, 10, Qty(animal == "sheep" ? "wool" : "egg", variant == "child" ? 0 : 2.5), 0))], Qty("grain"), 0,
                [new RanchTreat("fruit", 2, .1)], pets, [], 10, 1, "child", Qty("gp", 5), Qty("token"), purchaseXp);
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
        PlotChoice? choice = null, bool otherCrop = false, bool gather = false, bool repair = false, bool upkeep = false)
    {
        var sources = choice is null ? Selected : new Dictionary<string, string>(Selected) { [choice.Item] = SavedSupplies.ChosenPlots };
        if (otherCrop) sources = new Dictionary<string, string>(sources) { ["other"] = SavedSupplies.Plots };
        var rates = new Rates { Sources = sources };
        var passive = new SavedSupplies(sources, rates, rates, lists ?? PlanLists.None, x => x, x => x,
            choice is null ? null : new Dictionary<string, PlotChoice> { ["P"] = choice }) { GatherPlanting = gather, RepairPastures = repair, GatherUpkeep = upkeep };
        return EventLoop.Run(w, rates, g is ProductGoal ? ProductGoal.Inventory : "cook", g, new ProductionPolicy(product: g as ProductGoal),
            (loop ?? new()) with { WholeActions = true, Suppliers = ["cook", "well", "garden", "stable"], Passive = passive });
    }

    private static WorldGoal Cook(string row, int n) => new WorldGoal.Actions(n) { RowIds = new HashSet<string> { row } };

    [Fact]
    public void The_mill_supplies_feed_before_the_due_meal_and_never_uses_protected_bank_ingredients()
    {
        var w = World();
        var pen = w.Pastures["pen"];
        w = w with
        {
            Pastures = w.Pastures.SetItem("pen", pen with { Animals = [pen.Animals[0] with { Hunger = 0 }] }),
            GrainMill = new("mill", Start.AddHours(.5), WorldSnapshot.Empty<long>().Add("wheat", 19)),
            Bank = w.Bank.Add("wheat", 500),
        };
        w = w.ReserveStock(false, new Dictionary<string, long> { ["grain"] = 6, ["wheat"] = 500 });
        var goal = new ProductGoal("egg", 2);
        Assert.False(Run(w with { GrainMill = null }, goal).Reached);
        var run = Run(w, goal);
        Assert.True(run.Reached);
        Assert.Equal(1.5, run.Hours, 9);
        Assert.Equal([typeof(MillTimerFired), typeof(RanchProduced), typeof(RanchFed), typeof(RanchWorn)],
            run.Events.Where(e => e.Hours == .5 && e.Event is LaneEvent).Select(e => e.Event.GetType()));
        var batch = Assert.Single(run.Events, e => e.Event is MillTimerFired).Supply!;
        Assert.Equal(20, batch.Gives["grain"]);
        Assert.Equal(10, batch.Costs["wheat"]);
        Assert.False(batch.Manual);
        Assert.Equal(18, run.End.Stock("grain"));
        Assert.Equal(24, run.End.OwnedStock("grain"));
        Assert.Equal(500, run.End.OwnedStock("wheat"));
        Assert.Equal(9, run.End.GrainMill!.Storage["wheat"]);
        Assert.Null(run.End.GrainMill.Due);
        Assert.Equal(3, run.End.Xp["farm"].Value);
        Assert.Equal(19, w.GrainMill!.Storage["wheat"]);
        var failed = Run(w with { GrainMill = w.GrainMill with { Storage = WorldSnapshot.Empty<long>() } },
            goal, new(new HashSet<string> { "wheat" }, new HashSet<string>()));
        Assert.False(failed.Reached);
        Assert.Equal(0, failed.End.Xp.GetValueOrDefault("farm").Value);
    }

    [Fact]
    public void The_mill_pauses_at_the_offline_cap_and_finishes_the_remaining_partial_batch_on_return()
    {
        var w = World() with { GrainMill = new("mill", Start.AddMinutes(2), WorldSnapshot.Empty<long>().Add("wheat", 30)) };
        var rates = new Rates();
        var gap = new AwayPeriod(0, 3) { InProgress = (new HoldPolicy("cook", null), 0) };
        var r = EventLoop.Run(w, rates, "cook", new WorldGoal.Xp("cook", 1e12), new HoldPolicy("cook", null),
            new LoopOptions { Lanes = [new GrainMillLane(rates)], Away = [gap], OfflineCapHours = .1, HorizonHours = 3.2 });
        var ticks = r.Events.Where(e => e.Event is MillTimerFired).Select(e => Math.Round(e.Hours * 60, 6));
        Assert.Equal([2d, 181, 186], ticks);
        Assert.Equal(66, r.End.Stock("grain"));
        Assert.Equal(9, r.End.Xp["farm"].Value);
        Assert.Null(r.End.GrainMill!.Due);
        var empty = w with { GrainMill = w.GrainMill! with { Storage = WorldSnapshot.Empty<long>().Add("wheat", 9) } };
        var stopped = new GrainMillLane(rates).Fire(new MillTimerFired(), new(empty, 2.0 / 60, Start, true));
        Assert.Null(stopped.World.GrainMill!.Due);
        Assert.Same(empty.Bank, stopped.World.Bank);
        Assert.Same(empty.Xp, stopped.World.Xp);
    }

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

    private static SavedSupplies Herd(bool pets = false, PlanLists? lists = null)
    {
        var rates = new Rates(pets);
        return new SavedSupplies(new Dictionary<string, string>(), rates, rates, lists ?? PlanLists.None, x => x, x => x);
    }

    private static RanchGoal Hours(double target) => new(new GuildWork("hours", "ranching", GuildMeasure.AnimalHours, target)
        { Statistic = "alive|hen", Subject = "hen" }, "Hen");
    private static RanchGoal Pet(int count) => new(new GuildWork("pets", "ranching", GuildMeasure.PetAnimals, count)
        { Counter = new GuildTaskCounter("pets", count) });

    [Fact]
    public void Animal_hours_add_each_minute_from_each_clock_even_for_children_and_at_zero_safety()
    {
        var w = World();
        var pen = w.Pastures["pen"];
        var hen = pen.Animals.Single();
        var chick = hen with { Variant = "child", Hunger = 0, Safety = 0 };
        var first = pen with { AnimalTick = Start.AddSeconds(41), Animals = [hen, chick, hen with { Animal = "other" }] };
        var second = pen with { Land = "pen2", AnimalTick = Start.AddSeconds(12) };
        w = w with { Pastures = w.Pastures.SetItem("pen", first).Add("pen2", second) };
        // At 12, 41, 72 and 101 seconds the totals are 1, 3, 4 and 6 minutes.
        var runs = new[] { 1, 2, 3, 4, 5 }.Select(i => Hours((i - .1) / 60).Forecast(w, Herd())).ToList();
        Assert.Equal([12, 41, 41, 72, 101], runs.Select(x => (int)Math.Round(x.Hours * 3600)));
        Assert.All(runs, x => Assert.True(x.Reached));
        Assert.False(Hours(1).Forecast(World(), Herd()).Reached); // stopped queue
        // At one tier the actual double after 120 additions is just below 2.0.
        var single = w with { Pastures = w.Pastures.Remove("pen") };
        var boundary = Hours(2).Forecast(single, Herd());
        Assert.Equal(12 + 120 * 60, boundary.Hours * 3600, 7);
        Assert.Equal(boundary.Hours, boundary.FirstSupply()!.Value.Hours);
        var saved = single with { Statistics = single.Statistics.Add("alive|hen", Math.BitDecrement(2.0)) };
        Assert.Equal(12, Hours(2).Forecast(saved, Herd()).Hours * 3600, 7);
    }

    [Fact]
    public void Last_minute_precedes_death_and_Auto_Buy_pays_once_before_the_child_begins_earning()
    {
        var w = World();
        var next = Start.AddSeconds(17);
        var pen = w.Pastures["pen"];
        var hen = pen.Animals.Single() with { DiesAt = next, GrowsAt = next };
        var land = pen with { AnimalTick = next, Animals = [hen], AutoBuy = ["hen"] };
        w = w with
        {
            Pastures = w.Pastures.SetItem("pen", land), Bank = w.Bank.Add("token", 1),
            Currencies = w.Currencies.Add("gp", 5),
        };
        var first = Hours(1d / 60).Forecast(w, Herd());
        Assert.True(first.Reached);
        Assert.Equal(17, first.Hours * 3600, 8);
        var death = Assert.Single(first.Events, e => e.Event is AnimalDied);
        Assert.True(Assert.IsType<AnimalDied>(death.Event).Rebought);
        Assert.Equal(5, death.Supply!.Currencies["gp"]);
        Assert.Equal(1, death.Supply.Costs["token"]);
        Assert.Equal(0, first.End.Currencies["gp"].Value);
        Assert.Equal("child", first.End.Pastures["pen"].Animals.Single().Variant);
        Assert.DoesNotContain(first.Events, e => e.Event is AnimalGrewUp);
        var second = Hours(2d / 60).Forecast(w, Herd());
        Assert.True(second.Reached);
        Assert.Equal(77, second.Hours * 3600, 8);
        var poor = w with { Currencies = w.Currencies.SetItem("gp", 4) };
        Assert.True(Hours(1d / 60).Forecast(poor, Herd()).Reached);
        var failed = Hours(2d / 60).Forecast(poor, Herd());
        Assert.False(failed.Reached);
        Assert.Contains("5 gp (4 left)", Assert.IsType<Stuck>(failed.Events[^1].Event).Why);
        var excluded = Hours(2d / 60).Forecast(w, Herd(lists: new PlanLists(new HashSet<string>(), new HashSet<string> { "token" })));
        Assert.False(excluded.Reached);
        Assert.Contains("excluded", Assert.IsType<Stuck>(excluded.Events[^1].Event).Why);
        Assert.Equal(1, w.Stock("token"));
    }

    [Fact]
    public void Individual_petting_credits_real_requests_only_and_leaves_other_cooldowns_untouched()
    {
        var w = World();
        var pen = w.Pastures["pen"];
        var ready = pen.Animals.Single() with { WantsPets = true };
        var soon = ready with { WantsPets = false, PetCount = 1, PetTicks = 2, WantsPetsAt = Start.AddSeconds(90) };
        w = w with
        {
            Pastures = w.Pastures.SetItem("pen", pen with { AnimalTick = Start.AddSeconds(30), Animals = [ready, soon] }),
            RanchClock = new(null, null, null, null),
            GuildTasks = w.GuildTasks.Add("pets", new SavedMasteryTask(3, false, false)),
        };
        var lane = new RanchLane(new Rates(true));
        Assert.Same(w, lane.Fire(new AnimalsPetted(1), new(w, 0, Start, false)).World);
        Assert.False(Pet(4).Forecast(w, Herd(false)).Reached);
        var now = Pet(4).Forecast(w, Herd(true));
        Assert.Equal(0, now.Hours);
        Assert.Equal(10, now.End.Xp["ranch"].Value);
        Assert.Equal(soon.WantsPetsAt, now.End.Pastures["pen"].Animals[1].WantsPetsAt);
        Assert.Equal(Start.AddSeconds(30).AddMinutes(2879), now.End.Pastures["pen"].Animals[0].WantsPetsAt);
        var later = Pet(6).Forecast(w, Herd(true));
        Assert.True(later.Reached);
        Assert.Equal(10, later.End.Xp["ranch"].Value);
        var clicks = later.Events.Where(e => e.Supply?.Manual == true).ToArray();
        Assert.Equal(3, clicks.Length);
        Assert.Equal(90, 3600 * clicks[1].Hours, 8);
        Assert.Equal(48 * 3600 - 30, 3600 * clicks[2].Hours, 8);
        Assert.Equal(2, later.Merged().Count);
        Assert.All(clicks, c => Assert.Equal(1, c.Supply!.TaskProgress));
        Assert.Equal(3, later.End.GuildTasks["pets"].Progress); // only real saves commit Guild counters
    }

    [Fact]
    public void A_replacement_can_ask_for_attention_on_its_first_tick_without_credit_for_the_dead_animal()
    {
        var w = World();
        var first = Start.AddSeconds(30);
        var pen = w.Pastures["pen"];
        var hen = pen.Animals.Single() with { DiesAt = first, WantsPetsAt = first };
        w = w with
        {
            Pastures = w.Pastures.SetItem("pen", pen with { AnimalTick = first, Animals = [hen], AutoBuy = ["hen"] }),
            Currencies = w.Currencies.Add("gp", 5), Bank = w.Bank.Add("token", 1),
        };
        var run = Pet(1).Forecast(w, Herd(true));
        Assert.True(run.Reached);
        Assert.Equal(30, run.Hours * 3600, 8);
        Assert.Equal(run.Hours, run.FirstSupply()!.Value.Hours);
        Assert.Equal(1, run.End.Pastures["pen"].Animals.Single().PetCount);
        Assert.DoesNotContain(run.Events, e => e.Event is AnimalWantsPets);
        Assert.False(Pet(1).Forecast(w with { Bank = w.Bank.Remove("token") }, Herd(true)).Reached);
    }

    private static PassiveTraining Train(string key, string entity) =>
        new(new GuildWork("level", key, GuildMeasure.Level, 2) { Subject = entity });

    [Fact]
    public void Passive_training_pays_for_automation_triggered_by_the_last_harvest()
    {
        var p = Plot() with { AutoHarvest = true, AutoPlant = true, AutoCompost = true, SelectedCompost = "compost" };
        var w = World(p);
        double target = ExperienceTable.XpForLevel(2);
        w = w with
        {
            Bank = w.Bank.Add("wine", 3).Add("compost", 1).Add("seed", 1),
            Xp = w.Xp.Add("farm", target - 10),
        };
        var goal = Train("farming", "farm");
        var r = goal.Forecast(w, Herd(), Luck.Default);
        Assert.True(r.Reached);
        Assert.Equal(1.5, r.Hours);
        Assert.Equal(10, r.Events.Sum(e => e.Supply?.Xp ?? 0));
        Assert.Equal(3, r.Events.Sum(e => e.Supply?.Costs.GetValueOrDefault("wine") ?? 0));
        Assert.Equal(target, r.End.Xp["farm"].Value);
        Assert.Equal(FarmingPlotSave.Growing, r.End.Plots["P"].State);
        Assert.Equal(0, r.End.Stock("seed"));
        Assert.Equal(0, r.End.Stock("compost"));
        Assert.DoesNotContain(r.Events, e => e.Supply?.Manual == true);
        Assert.Throws<OperationCanceledException>(() => goal.Forecast(w, Herd(), Luck.Default, new(true)));
    }

    [Fact]
    public void Passive_training_credits_pet_odds_only_for_new_XP_and_waits_for_the_saved_unlock()
    {
        var pet = new SkillPet("test", "farm", 14);
        var task = new GuildWork("pet", "farming", GuildMeasure.Pet, 1) { Pet = pet };
        var goal = new PassiveTraining(task);
        var w = World(Plot() with { Recipe = "orchard", Selected = "orchard" });
        w = w with { Xp = w.Xp.Add("farm", 20_000_000) };
        var saved = Herd();
        var quick = goal.Forecast(w, saved, LuckLevel.Optimistic);
        Assert.Equal(1.5, quick.Hours);
        Assert.Equal(20_000_010, quick.End.Xp["farm"].Value);
        Assert.DoesNotContain("test", quick.End.Pets);
        var tracker = new PlanTracker(new Rates(), new AnyUpgrades(), "farming", goal, new ProductionPolicy(), new TrackerOptions
        {
            Search = new SearchOptions { Luck = LuckLevel.Practical, Loop = new LoopOptions { Passive = saved } },
        });
        tracker.Start(new(w, null, null));
        Assert.False(tracker.Complete);
        Assert.Equal(3.5, tracker.Run!.Hours);
        Assert.Equal(20_000_030, tracker.Run.End.Xp["farm"].Value);
        Assert.Equal(3, tracker.Run.Events.Count(e => e.Event is PlotHarvested));
        var stillLocked = w with { Time = Start.AddHours(5), Xp = w.Xp.SetItem("farm", 21_000_000),
            Plots = w.Plots.SetItem("P", w.Plots["P"] with { Due = Start.AddHours(5.5) }) };
        tracker.Observe(new(stillLocked, null, null));
        Assert.False(tracker.Complete);
        Assert.Equal(2.5, tracker.Run.Hours);
        Assert.Equal(21_000_030, tracker.Run.End.Xp["farm"].Value);
        tracker.Observe(new(stillLocked with { Time = Start.AddHours(6), Pets = w.Pets.Add("test") }, null, null));
        Assert.True(tracker.Complete);
        Assert.Equal(0, tracker.Run.Hours);
    }

    [Fact]
    public void Passive_training_credits_XP_without_products_then_a_paid_replacement_then_its_first_pet()
    {
        var w = World();
        var pen = w.Pastures["pen"];
        var hen = pen.Animals.Single() with { Hunger = 0, Safety = 0, Satisfaction = 1, DiesAt = Start.AddHours(.75) };
        double target = ExperienceTable.XpForLevel(2);
        w = w with
        {
            Xp = w.Xp.Add("ranch", target - 21),
            Bank = w.Bank.Add("token", 1), Currencies = w.Currencies.Add("gp", 5),
            Pastures = w.Pastures.SetItem("pen", pen with { AutoBuy = ["hen"], Animals = [hen] }),
        };
        var rates = new Rates(true, 7);
        var herd = new SavedSupplies(Selected, rates, rates, PlanLists.None, x => x, x => x);
        var goal = Train("ranching", "ranch");
        var r = goal.Forecast(w, herd, Luck.Default);
        Assert.True(r.Reached);
        Assert.Equal(.75, r.Hours);
        Assert.Equal([4, 7, 10], r.Events.Where(e => e.Supply?.Xp > 0).Select(e => e.Supply!.Xp));
        Assert.Equal(0, r.End.Stock("egg"));
        Assert.Equal(0, r.End.Stock("token"));
        Assert.Equal(0, r.End.Currencies["gp"].Value);
        Assert.Equal(target, r.End.Xp["ranch"].Value);
        var poor = goal.Forecast(w with { Currencies = w.Currencies.Clear() }, herd, Luck.Default);
        Assert.False(poor.Reached);
        Assert.Contains("Auto Buy", Assert.IsType<Stuck>(poor.Events.Last().Event).Why);
        Assert.Equal(target - 17, poor.End.Xp["ranch"].Value);
        Assert.Equal(1, poor.End.Stock("token"));
    }

    [Fact]
    public void Passive_training_with_paused_production_only_waits_for_a_first_pet_or_replacement()
    {
        var goal = Train("ranching", "ranch");
        var w = World();
        var land = w.Pastures["pen"];
        var hen = land.Animals.Single() with { WantsPetsAt = Start.AddHours(2) };
        w = w with
        {
            RanchClock = w.RanchClock! with { Product = null },
            Pastures = w.Pastures.SetItem("pen", land with { Animals = [hen] }),
        };
        var run = goal.Forecast(w, Herd(true), Luck.Default);
        Assert.False(run.Reached);
        Assert.Equal(2, run.Hours);
        Assert.Equal(10, run.End.Xp["ranch"].Value);
        Assert.Contains("production timer", Assert.IsType<Stuck>(run.Events.Last().Event).Why);
        var idle = goal.Forecast(w, Herd(false), Luck.Default);
        Assert.False(idle.Reached);
        Assert.Equal(0, idle.Hours);
        Assert.IsType<Stuck>(Assert.Single(idle.Events).Event);
    }

    private static WorldSnapshot Worn(double maintenance, int wood, double gp = 1)
    {
        var w = World();
        var land = w.Pastures["pen"];
        var hen = land.Animals.Single() with { Safety = maintenance, Satisfaction = maintenance >= .5 ? .9 : .5 };
        return w with
        {
            Pastures = w.Pastures.SetItem("pen", land with { Maintenance = maintenance, Animals = [hen] }),
            Currencies = w.Currencies.Add("gp", gp),
            Bank = w.Bank.Add("wood", wood),
        };
    }

    [Fact]
    public void Pasture_repairs_wait_for_the_warning_and_skip_the_last_tick_and_unrelated_herds()
    {
        var w = Worn(.75, 26);
        var pen = w.Pastures["pen"];
        w = w with { Pastures = w.Pastures.Add("A", pen with { Land = "A", Maintenance = .74,
            Animals = [pen.Animals.Single() with { Animal = "sheep", Safety = .74 }] }) };
        var first = Run(w, new ProductGoal("egg", 2), repair: true);
        Assert.True(first.Reached);
        Assert.Equal(26, first.End.Stock("wood"));
        Assert.DoesNotContain(first.Events, e => e.Event is EnclosureRepair);
        var second = Run(w, new ProductGoal("egg", 4), repair: true);
        Assert.True(second.Reached);
        var action = Assert.Single(second.Events, e => e.Event is EnclosureRepair);
        Assert.Equal("pen", ((EnclosureRepair)action.Event).Land);
        Assert.Equal(.5, action.Hours);
        Assert.True(action.Supply!.Manual);
        Assert.Equal(26, action.Supply.Costs["wood"]);
        Assert.Equal(1, action.Supply.Currencies["gp"]);
        Assert.Equal(0, second.End.Stock("wood"));
        Assert.Equal(.99, second.End.Pastures["pen"].Maintenance, 10);
        Assert.Equal(.72, second.End.Pastures["A"].Maintenance, 10);
        Assert.Equal(1.5, second.Hours);
    }

    [Fact]
    public void Pasture_repairs_need_a_whole_payment_and_cannot_use_reserved_or_excluded_wood()
    {
        var w = Worn(0, 100);
        var goal = new ProductGoal("egg", 2);
        Assert.False(Run(w, goal).Reached);
        var ready = Run(w, goal, repair: true);
        Assert.True(ready.Reached);
        Assert.Equal(("Repair pen", 0d), ready.FirstSupply());
        Assert.Equal(.5, ready.Hours);
        Assert.True(Run(w, Cook("omelet", 1), repair: true).Reached);
        var held = w.ReserveStock(false, new Dictionary<string, long> { ["wood"] = 1 });
        var blocked = Run(held, goal, repair: true);
        Assert.False(blocked.Reached);
        Assert.Equal(100, blocked.End.OwnedStock("wood"));
        Assert.Contains("1 × wood", Assert.IsType<Stuck>(blocked.Events.Last().Event).Why);
        var exclude = new PlanLists(new HashSet<string>(), new HashSet<string> { "wood" });
        var banned = Run(w, goal, exclude, repair: true);
        Assert.False(banned.Reached);
        Assert.Contains("excluded", Assert.IsType<Stuck>(banned.Events.Last().Event).Why);
        var free = Run(held, goal, new PlanLists(exclude.Banned, exclude.Free), repair: true);
        Assert.True(free.Reached);
        Assert.DoesNotContain(free.Events, e => e.Supply?.Costs.ContainsKey("wood") == true);
        Assert.Equal(100, free.End.OwnedStock("wood"));
        Assert.Equal(0, free.End.Currencies["gp"].Value);
        Assert.False(Run(Worn(0, 100, 0), goal, repair: true).Reached);
    }

    [Fact]
    public void Pasture_repairs_are_manual_even_with_auto_buy_and_resume_only_on_return()
    {
        var w = Worn(0, 100);
        w = w with { Pastures = w.Pastures.SetItem("pen", w.Pastures["pen"] with { AutoBuy = ["hen"] }) };
        var gap = new AwayPeriod(0, 3) { InProgress = (new HoldPolicy("idle", null), 0) };
        var r = Run(w, new ProductGoal("egg", 2), loop: new() { Away = [gap] }, repair: true);
        Assert.True(r.Reached);
        Assert.Equal(3.5, r.Hours, 9);
        var action = Assert.Single(r.Events, e => e.Supply?.Manual == true);
        Assert.IsType<EnclosureRepair>(action.Event);
        Assert.Equal(3, action.Hours, 9);
        Assert.DoesNotContain(r.Events, e => e.Hours < 3 && e.Supply?.Gives.ContainsKey("egg") == true);
    }

    private static WorldSnapshot Hungry(WorldSnapshot w)
    {
        var pen = w.Pastures["pen"];
        return w with { Pastures = w.Pastures.SetItem("pen", pen with { Animals = [pen.Animals[0] with { Hunger = 0 }] }) };
    }

    [Fact]
    public void Gather_only_feed_due_before_the_last_needed_product_and_leave_reserved_stock_alone()
    {
        var w = Hungry(World()).ReserveStock(false, new Dictionary<string, long> { ["grain"] = 6 });
        var goal = new ProductGoal("egg", 4);
        Assert.False(Run(w, goal).Reached);
        var r = Run(w, goal, upkeep: true);
        Assert.True(r.Reached);
        Assert.Equal(2.5, r.Hours, 9);
        Assert.Equal(2, r.Stretches.Where(s => s.RowId == "thresh").Sum(s => s.Actions), 8);
        Assert.Equal(2, r.Events.Sum(e => e.Supply?.Costs.GetValueOrDefault("grain") ?? 0));
        Assert.Equal(6, r.End.OwnedStock("grain"));
        Assert.Equal(0, r.End.Stock("grain"));
        var single = Run(World() with { Bank = w.Bank }, new ProductGoal("egg", 2), upkeep: true);
        Assert.True(single.Reached);
        Assert.DoesNotContain(single.Stretches, s => s.Running);
        Assert.Equal(.5, single.Hours);
        var meal = Run(w, Cook("omelet", 1), upkeep: true);
        Assert.True(meal.Reached);
        Assert.Equal(1.6, meal.Hours, 9);
        Assert.Equal(1, meal.Stretches.Where(s => s.RowId == "thresh").Sum(s => s.Actions));
    }

    [Fact]
    public void Feed_includes_earlier_competing_animals_but_does_not_restock_unrelated_pastures()
    {
        var w = Hungry(World()) with { Bank = WorldSnapshot.Empty<Flow>() };
        var pen = w.Pastures["pen"];
        RanchingLandSave Sheep(string land) => pen with { Land = land, Animals = [pen.Animals[0] with { Animal = "sheep" }] };
        w = w with { Pastures = w.Pastures.Add("early", Sheep("early")).Add("trailing", Sheep("trailing")) };
        var r = Run(w, new ProductGoal("egg", 2), upkeep: true);
        Assert.True(r.Reached);
        Assert.Equal(2, r.Stretches.Where(s => s.RowId == "thresh").Sum(s => s.Actions), 8);
        Assert.Equal(1.5, r.Hours, 9);
        Assert.Equal(2, r.End.Stock("wool"));
        Assert.Equal(0, r.End.Pastures["trailing"].Animals[0].Hunger);
    }

    [Theory]
    [InlineData(.5, 10, 0)]
    [InlineData(.51, 10, 1)]
    [InlineData(.5, 9, 1)]
    public void Only_funded_mill_batches_arriving_in_time_reduce_the_order(double millAt, int wheat, int gather)
    {
        var w = Hungry(World()) with
        {
            GrainMill = new("mill", Start.AddHours(millAt), WorldSnapshot.Empty<long>().Add("wheat", wheat)),
            Bank = WorldSnapshot.Empty<Flow>(),
        };
        var r = Run(w, new ProductGoal("egg", 2), upkeep: true);
        Assert.True(r.Reached);
        Assert.Equal(1.5, r.Hours, 8);
        Assert.Equal(gather, r.Stretches.Where(s => s.RowId == "thresh").Sum(s => s.Actions), 8);
        Assert.Equal(wheat >= 10 ? 18 + gather : 0, r.End.Stock("grain"), 8);
    }

    [Fact]
    public void Repairs_use_gathered_materials_and_recheck_the_current_price_before_paying()
    {
        var w = Worn(0, 1).ReserveStock(false, new Dictionary<string, long> { ["wood"] = 1 });
        var goal = new ProductGoal("egg", 2);
        Assert.False(Run(w, goal, upkeep: true).Reached);
        var r = Run(w, goal, repair: true, upkeep: true);
        Assert.True(r.Reached);
        Assert.Equal(100, r.Stretches.Where(s => s.RowId == "chop").Sum(s => s.Actions));
        Assert.Equal(1, Assert.Single(r.Events, e => e.Event is EnclosureRepair).Hours, 8);
        Assert.Equal(1, r.End.OwnedStock("wood"));
        Assert.Equal(1.5, r.Hours, 9);

        var both = Run(Hungry(w) with { Bank = w.Bank.Remove("grain") }, goal, repair: true, upkeep: true);
        Assert.True(both.Reached);
        Assert.Equal(2.5, both.Hours, 8);
        Assert.Contains(both.Stretches, s => s.RowId == "thresh");
        Assert.Equal(1, both.End.OwnedStock("wood"));
    }

    [Fact]
    public void Unfunded_currency_and_exclusions_stop_the_order_and_free_materials_need_no_gathering()
    {
        var w = Hungry(Worn(0, 0));
        var goal = new ProductGoal("egg", 2);
        var banned = new PlanLists(new HashSet<string>(), new HashSet<string> { "wood", "grain" });
        var denied = Run(w, goal, banned, repair: true, upkeep: true);
        Assert.False(denied.Reached);
        Assert.DoesNotContain(denied.Stretches, s => s.Running);
        var noGold = Run(Worn(0, 0, 0), goal, repair: true, upkeep: true);
        Assert.False(noGold.Reached);
        Assert.Empty(noGold.Stretches);
        var given = Run(w, goal, new(banned.Banned, banned.Free), repair: true, upkeep: true);
        Assert.True(given.Reached);
        Assert.DoesNotContain(given.Stretches, s => s.Running);
        Assert.Equal(6, given.End.Stock("grain"));
    }

    [Fact]
    public void No_feed_order_for_a_broken_enclosure_without_funds_or_a_last_meal_with_no_product_tick()
    {
        var w = Hungry(Worn(0, 0, 0)) with { Bank = WorldSnapshot.Empty<Flow>() };
        var goal = new ProductGoal("egg", 2);
        var broken = Run(w, goal, repair: true, upkeep: true);
        Assert.False(broken.Reached);
        Assert.Empty(broken.Stretches);

        w = Hungry(World()) with { Bank = w.Bank };
        var pen = w.Pastures["pen"];
        WorldSnapshot DiesAt(double h) => w with
        {
            Pastures = w.Pastures.SetItem("pen", pen with { Animals = [pen.Animals[0] with { DiesAt = Start.AddHours(h) }] }),
        };
        var late = Run(DiesAt(1.49), goal, upkeep: true);
        Assert.False(late.Reached);
        Assert.Empty(late.Stretches);
        // Products run before the land queue on a tie.
        var last = Run(DiesAt(1.5), goal, upkeep: true);
        Assert.True(last.Reached);
        Assert.Equal(1, last.Stretches.Where(s => s.RowId == "thresh").Sum(s => s.Actions));
    }

    [Fact]
    public void Secure_one_meal_before_stocking_up_and_recheck_after_the_next_herd_change()
    {
        var rates = new Rates();
        var orders = new SavedSupplies(Selected, rates, rates, PlanLists.None, x => x, x => x) { GatherUpkeep = true };
        var w = World() with { Bank = WorldSnapshot.Empty<Flow>() };
        double Needed(WorldSnapshot s) => orders.Materials(s, "egg", 12)!.Required["grain"];
        Assert.Equal(1, Needed(w));
        var fed = w with { Bank = w.Bank.Add("grain", 1) };
        Assert.Equal(5, Needed(fed));
        Assert.Equal(2, Needed(fed with { RanchClock = w.RanchClock! with { Treat = Start.AddHours(2) } }));
        var r = Run(w, new ProductGoal("egg", 12), upkeep: true);
        Assert.True(r.Reached);
        Assert.Equal(5, r.Stretches.Where(s => s.RowId == "thresh").Sum(s => s.Actions));
        Assert.Equal(0, r.End.Stock("grain"));
    }

    private static WorldSnapshot Equipped(FarmingPlotSave plot, int potions, int seeds, int wine)
    {
        var w = World(plot);
        var belt = WorldSnapshot.Empty<ToolSlot>().Add("utility", new("jar", 1)).Add("guard", new("scarecrow", 1));
        if (potions > 0) belt = belt.Add("potion", new("mix", potions));
        return w with
        {
            Toolbelts = w.Toolbelts.Add("farm", belt),
            Bank = w.Bank.Add("seed", seeds).Add("wine", wine).Add("compost", 1),
        };
    }

    [Theory]
    [InlineData(true, 3, 1, .2)]
    [InlineData(false, 2, 1, .2)]
    [InlineData(true, 2, 1, 1)]
    [InlineData(true, 3, 0, 0)]
    public void The_last_jar_covers_immediate_replanting_and_expires_even_when_that_attempt_fails(
        bool compost, int wine, int seeds, double left)
    {
        var p = Plot() with { AutoHarvest = true, AutoCompost = compost, SelectedCompost = "compost", AutoPlant = true };
        var w = Equipped(p, 2, seeds, wine);
        var target = ExperienceTable.XpForLevel(2);
        w = w with { Xp = w.Xp.Add("farm", target - 10) };
        foreach (var run in new[] { Run(w, new ProductGoal("veg", 7)), Train("farming", "farm").Forecast(w, Herd(), Luck.Default) })
        {
            bool planted = left < seeds;
            Assert.True(run.Reached);
            Assert.Equal(1.5, run.Hours);
            Assert.Equal(7, run.End.Stock("veg"));
            Assert.Equal(left, run.End.Stock("seed"), 9);
            Assert.Equal(compost ? 0 : 1, run.End.Stock("compost"));
            Assert.Equal(wine - 1 - (compost ? 1 : 0) - (planted ? 1 : 0), run.End.Stock("wine"));
            Assert.Equal(planted ? FarmingPlotSave.Growing : FarmingPlotSave.Empty, run.End.Plots["P"].State);
            var belt = run.End.Toolbelts["farm"];
            Assert.False(belt.ContainsKey("utility"));
            Assert.Equal(planted ? 0 : 1, belt.GetValueOrDefault("potion").Quantity);
            Assert.Equal(.5, belt["guard"].PartialUse);
            double Spent(string item) => run.Events.Sum(e => e.Supply?.Toolbelt?.GetValueOrDefault(item) ?? 0);
            Assert.Equal(1, Spent("jar"));
            Assert.Equal(planted ? 2 : 1, Spent("mix"));
            Assert.Equal(.5, Spent("scarecrow"));
            Assert.DoesNotContain(run.Events, e => e.Supply?.Manual == true);
        }
    }

    [Fact]
    public void An_already_ready_harvest_spends_only_the_jar_before_a_later_manual_plant()
    {
        var p = Plot() with { State = FarmingPlotSave.Grown, Due = null, Product = "veg", ProductQuantity = 4 };
        var w = Equipped(p, 1, 1, 0);
        var run = Run(w, new ProductGoal("veg", 9));
        Assert.True(run.Reached);
        Assert.Equal(9, run.End.Stock("veg"));
        Assert.Equal(0, run.End.Stock("seed"));
        var first = Assert.Single(run.Events, e => e.Hours == 0 && e.Event is PlotHarvested);
        Assert.Equal("jar", Assert.Single(first.Supply!.Toolbelt!).Key);
        var plant = Assert.Single(run.Events, e => e.Event is PlotPlanted);
        Assert.Equal("mix", Assert.Single(plant.Supply!.Toolbelt!).Key);
        Assert.Equal(1, plant.Supply.Costs["seed"]);
        var growth = Assert.Single(run.Events, e => e.Event is PlotGrown);
        Assert.Equal(.5, Assert.Single(growth.Supply!.Toolbelt!).Value);
    }

    [Fact]
    public void Regrowth_uses_remaining_charges_once_per_crop_with_partial_preservation()
    {
        var p = Plot() with { Recipe = "orchard", Selected = "orchard", AutoHarvest = true };
        var run = Run(Equipped(p, 1, 0, 3), new ProductGoal("veg", 17));
        Assert.True(run.Reached);
        Assert.Equal(3.5, run.Hours);
        Assert.Equal([7d, 5d, 5d], run.Events.Select(e => e.Event).OfType<PlotHarvested>().Select(e => e.Quantity));
        Assert.Equal([.5, .5, 0], run.Events.Where(e => e.Event is PlotGrown)
            .Select(e => e.Supply?.Toolbelt?.GetValueOrDefault("scarecrow") ?? 0));
        Assert.Empty(run.End.Toolbelts["farm"]);
    }

    [Fact]
    public void A_grain_delivery_never_uses_a_plant_growth_or_harvest_charge()
    {
        var w = Equipped(Plot(), 2, 1, 1);
        w = w with { GrainMill = new("mill", Start.AddHours(.5), WorldSnapshot.Empty<long>().Add("wheat", 10)) };
        var lane = new GrainMillLane(new Rates());
        var next = lane.Fire(new MillTimerFired(), new(w, .5, Start, false));
        Assert.Equal(26, next.World.Stock("grain"));
        Assert.Same(w.Toolbelts, next.World.Toolbelts);
        Assert.DoesNotContain(WorldInput.Toolbelts, next.Touched);
    }

    [Fact]
    public void A_flower_blooms_without_a_growth_or_harvest_charge_then_pays_for_auto_plant()
    {
        var w = Equipped(Plot() with { Recipe = "flower", Selected = "flower", AutoPlant = true }, 2, 1, 1);
        var rates = new Rates();
        var lanes = new SaveLanes(rates, null).Begin(w, w with { Time = w.Time.AddHours(4) }).Lanes;
        var r = EventLoop.Run(w, rates, "idle", new WorldGoal.Actions(1), new HoldPolicy("idle", null),
            new LoopOptions { Lanes = lanes, HorizonHours = 4 });
        Assert.Equal([typeof(FlowerBlooms), typeof(FlowerDone), typeof(PlotPlanted)],
            r.Events.Where(e => e.Event is LaneEvent).Select(e => e.Event.GetType()));
        var belt = r.End.Toolbelts["farm"];
        Assert.Equal(1, belt["potion"].Quantity);
        Assert.Equal(0, belt["guard"].PartialUse);
        Assert.Equal(1, belt["utility"].Quantity);
        Assert.Equal(0, r.End.Stock("seed"));
    }

    [Fact]
    public void Save_replay_finishes_each_growth_chain_before_another_plot_during_idle_or_combat()
    {
        var p = Plot() with { AutoHarvest = true, AutoPlant = true };
        var w = Equipped(p, 2, 1, 3);
        w = w with { Plots = w.Plots.Add("Q", p with { Plot = "Q" }) };
        var rates = new Rates();
        var snapshots = new SaveLanes(rates, null);
        LoopOptions Options() => new() { Lanes = snapshots.Begin(w, w with { Time = w.Time.AddHours(2) }).Lanes, HorizonHours = 2 };
        var idle = EventLoop.Run(w, rates, "idle", new WorldGoal.Actions(1), new HoldPolicy("idle", null), Options());
        var combat = CombatLoop.Run(w, [new CombatTarget("task", 100, "kills", new HashSet<string> { "cow" }, null, null)],
            [new CombatConfig("cow", "cow", null, null, null, 50, 500, 0, 0)], new GreedyCombatPolicy(), Options());
        foreach (var (end, events) in new[] { (idle.End, idle.Events), (combat.End, combat.Events) })
        {
            Assert.Equal(["P", "P", "P", "Q", "Q"], events.Select(e => e.Event).OfType<LaneEvent>().Select(e => e.Lane));
            Assert.Equal(12, end.Stock("veg"));
            Assert.Equal(.2, end.Stock("seed"), 9);
            Assert.Equal(0, end.Stock("wine"));
            Assert.Empty(end.Toolbelts["farm"]);
        }
    }
}
