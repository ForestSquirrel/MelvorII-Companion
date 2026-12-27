// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

/// <summary>Ranching as a lane, timer by timer (EVENT_WORLD_MODEL Phase 4c).</summary>
public class RanchLaneTests
{
    private const string Skill = "MelvorBase:Ranching";
    private const string Gp = "MelvorBase:GoldPieces";
    private static readonly DateTime T0 = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// "hen": 0.5 egg a tick (child 0.25), 10 XP (child 5), eats 1 grain, 1 treat (corn, +0.1), lives 10 h, child 2 h,
    /// adults are "big" (weight 0.5: 1 egg, 20 XP) or "small" (0.5: 0.5 egg, 10 XP); costs 100 GP and gives 7 XP.
    /// </summary>
    private sealed class Rates(double skip = 0, double keep = 0) : IRanchRates
    {
        public string Skill => RanchLaneTests.Skill;

        public RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant)
        {
            RanchTick T(double egg, double xp) => new(0, xp, new Dictionary<string, double> { ["egg"] = egg }, 0);
            IReadOnlyList<(double, RanchTick)> phases = variant switch
            {
                RanchLane.AdultMix => [(0.5, T(1, 20)), (0.5, T(0.5, 10))],
                "child" or null => [(1, T(0.25, 5))],
                _ => [(1, T(0.5, 10))],
            };
            return new RanchAnimal(phases, new Dictionary<string, double> { ["grain"] = 1 }, keep, [new RanchTreat("corn", 1, 0.1)], false, [],
                10, 2, "child", new Dictionary<string, double> { [Gp] = 100 }, new Dictionary<string, double>(), 7);
        }

        public double FoodHours(WorldSnapshot world) => 1;
        public double MaintenanceHours(WorldSnapshot world) => 1;
        public double MaintenanceSkip(WorldSnapshot world, string land) => skip;
    }

    private sealed class Idle : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Skill;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey) => [];
        public int TechniqueCap(string techniqueId) => 1;
    }

    private sealed class Nothing : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => null;
    }

    private static RanchingAnimalSave Hen(string variant = "adult", double diesIn = 100, double hunger = 1, double maintenance = 1) =>
        new("hen", false, hunger, maintenance, 0.9, false, 0, variant, [], diesIn * 60, 0) { DiesAt = T0.AddHours(diesIn) };

    private static WorldSnapshot World(IReadOnlyList<RanchingAnimalSave> animals, double maintenance = 1, bool autoBuy = false,
        double gp = 0, params (string Item, double Q)[] bank) => new()
    {
        Time = T0,
        Pastures = WorldSnapshot.Empty<RanchingLandSave>().Add("L1",
            new RanchingLandSave("L1", true, "pen", maintenance, animals, autoBuy ? ["hen"] : [], [])),
        RanchClock = new RanchingClockSave(T0.AddHours(0.5), T0.AddHours(0.5), T0.AddHours(0.5), T0.AddHours(23.5)),
        Bank = WorldSnapshot.Empty<Flow>().AddRange(bank.Select(b => KeyValuePair.Create(b.Item, new Flow(b.Q)))),
        Currencies = WorldSnapshot.Empty<Flow>().Add(Gp, new Flow(gp)),
    };

    private static WorldRun Run(WorldSnapshot w, double hours, IRanchRates? rates = null) =>
        EventLoop.Run(w, new Idle(), "ranching", new WorldGoal.Xp(Skill, 1e12), new Nothing(),
            new LoopOptions { Lanes = [new RanchLane(rates ?? new Rates())], HorizonHours = hours });

    private static double Bank(WorldRun r, string item) => r.End.Bank.TryGetValue(item, out var f) ? f.Value : 0;

    [Fact]
    public void Passive_checks_use_the_production_counter_even_if_the_eggs_are_gone()
    {
        var w = World([Hen(), Hen(), Hen()], bank: ("grain", 1000));
        var end = Run(w, 10).End;
        var later = end with
        {
            Bank = end.Bank.SetItem("egg", new Flow(0)),
            Statistics = end.Statistics.Add(Skill + "ItemGained|egg", 10),
        };
        var lanes = new SaveLanes(null, new Rates());
        var check = lanes.Check(w, later);
        Assert.Equal(10, check.Bank("egg"));
        Assert.Equal(-30, check.Bank("grain"));
        Assert.Contains(check.Flows, f => f.Key == "egg" && f.Predicted == 10 && f.Within);
        Assert.Contains(check.Flows, f => f.Key == Skill && f.Within);
        var wrong = later with { Xp = later.Xp.SetItem(Skill, new Flow(500)) };
        Assert.Contains(lanes.Check(w, wrong).Flows, f => f.Key == Skill && !f.Within);
    }

    // Each item's total over all animals is floored every tick (the fraction is lost); XP is not.
    [Fact]
    public void Product_tick_floors_each_items_total()
    {
        // 3 adults × 0.5 egg × happiness (0.3 + 0.3 + 0.4 × 0.9 = 0.96) = 1.44 → 1 egg a tick; XP 3 × 10 × 0.96 = 28.8.
        var run = Run(World([Hen(), Hen(), Hen()], bank: ("grain", 1000)), 10);
        var ticks = run.Events.Where(e => e.Event is RanchProduced).ToList();
        Assert.Equal(10, ticks.Count);
        Assert.Equal(0.5, ticks[0].Hours, 9);
        Assert.Equal(10, Bank(run, "egg"), 9);
        Assert.Equal(288, run.End.Xp[Skill].Value, 6);
    }

    // No food: unless kept, hunger falls 0.1 an hour; at 0 the animal gives nothing (XP still, at its happiness).
    [Fact]
    public void Hunger_falls_without_food_and_stops_products_at_zero()
    {
        var run = Run(World([Hen(hunger: 0.2) with { Satisfaction = 0.4 }]), 3);
        // OnTick takes the yield at 0.2 hunger, then tries to feed and applies wear.
        Assert.Equal([typeof(RanchProduced), typeof(RanchFed), typeof(RanchWorn)],
            run.Events.Where(e => e.Hours == .5 && e.Event is LaneEvent).Select(e => e.Event.GetType()));
        var a = run.End.Pastures["L1"].Animals[0];
        Assert.Equal(0, a.Hunger, 9);
        // Satisfaction loses the 0.5 of being fed (hunger < 0.5).
        Assert.Equal(0.4, a.Satisfaction, 9);
        Assert.Equal(0, Bank(run, "egg"), 9);
        double xp = run.End.Xp[Skill].Value;
        Assert.Equal(10 * (0.06 + 0.03 + 3 * (0.3 + 0.4 * 0.4)), xp, 6);

        // A keep chance spreads the loss as its expected value: kept half the time → 0.05 an hour.
        var kept = Run(World([Hen(hunger: 0.2)]), 1, new Rates(keep: 0.5));
        Assert.Equal(0.15, kept.End.Pastures["L1"].Animals[0].Hunger, 9);

        // Fed from the bank: hunger back to 1, one grain an hour.
        var fed = Run(World([Hen(hunger: 0.2)], bank: ("grain", 5)), 3);
        Assert.Equal(1, fed.End.Pastures["L1"].Animals[0].Hunger, 9);
        Assert.Equal(2, Bank(fed, "grain"), 9);
    }

    // The enclosure wears 0.01 an hour (× (1 − skip)); safety follows; below 0.75 it no longer counts as 1. Never repaired.
    [Fact]
    public void Enclosure_wears_and_safety_follows()
    {
        var run = Run(World([Hen(maintenance: 0.8)], maintenance: 0.8, bank: ("grain", 1000)), 10);
        var land = run.End.Pastures["L1"];
        Assert.Equal(0.7, land.Maintenance, 9);
        Assert.Equal(0.7, land.Animals[0].Safety, 9);
        var halved = Run(World([Hen(maintenance: 0.8)], maintenance: 0.8, bank: ("grain", 1000)), 10, new Rates(skip: 0.5));
        Assert.Equal(0.75, halved.End.Pastures["L1"].Maintenance, 9);
        Assert.Equal(1, RanchLane.Happiness(Hen() with { Safety = 0.75, Satisfaction = 0 }, 0) / 0.6, 9);
        Assert.Equal(0.3 + 0.3 * 0.74, RanchLane.Happiness(Hen() with { Safety = 0.74, Satisfaction = 0 }, 0), 9);
    }

    // Treats once a day from the bank: the satisfaction they give counts while given.
    [Fact]
    public void Treats_are_eaten_daily()
    {
        var run = Run(World([Hen()], bank: [("grain", 1000), ("corn", 1)]), 48);
        Assert.Equal(0, Bank(run, "corn"), 9);
        Assert.Equal(1, run.Events.Count(e => e.Event is RanchTreats && e.Hours < 24));
        // Given at 23.5 h, then none left at 47.5 h.
        Assert.Empty(run.End.Pastures["L1"].Animals[0].TreatsGiven);
        var mid = Run(World([Hen()], bank: [("grain", 1000), ("corn", 1)]), 30);
        Assert.Equal(1.0, mid.End.Pastures["L1"].Animals[0].Satisfaction, 9);
    }

    // A child grows into the weighted adult mix; a dead animal is rebought (GP paid, purchase XP) with auto-buy and
    // the price, else its place stays empty — a decision.
    [Fact]
    public void Children_grow_up_and_the_dead_are_rebought()
    {
        var child = Hen("child", diesIn: 10) with { VariantTicks = 120, GrowsAt = T0.AddHours(2) };
        var run = Run(World([child], autoBuy: true, gp: 150, bank: ("grain", 1000)), 11.9);
        Assert.Equal(2, run.Events.Single(e => e.Event is AnimalGrewUp && e.Hours < 5).Hours, 9);
        var died = run.Events.Where(e => e.Event is AnimalDied).ToList();
        Assert.Single(died);
        Assert.Equal(10, died[0].Hours, 9);
        Assert.True(((AnimalDied)died[0].Event).Rebought);
        Assert.Equal(EventKind.RateChange, died[0].Event.Kind);
        Assert.Equal(50, run.End.Currencies[Gp].Value, 9);
        var reborn = Assert.Single(run.End.Pastures["L1"].Animals);
        Assert.Equal("child", reborn.Variant);
        Assert.Equal(T0.AddHours(20), reborn.DiesAt);
        Assert.Equal(T0.AddHours(12), reborn.GrowsAt);
        // XP: child ticks at 0.5, 1.5 (5 × 0.96 each); adult mix ticks 2.5 … 9.5 (8 × 15 × 0.96); purchase 7; then the new
        // child at 10.5, 11.5 (2 × 5 × 0.96).
        Assert.Equal(2 * 4.8 + 8 * 14.4 + 7 + 2 * 4.8, run.End.Xp[Skill].Value, 6);

        var poor = Run(World([Hen(diesIn: 3)], autoBuy: true, gp: 50, bank: ("grain", 1000)), 5);
        var d = poor.Events.Single(e => e.Event is AnimalDied);
        Assert.Equal(EventKind.Decision, d.Event.Kind);
        Assert.Empty(poor.End.Pastures["L1"].Animals);
        // An empty pasture: the lane stops.
        Assert.DoesNotContain(poor.Events, e => e.Event is RanchProduced && e.Hours > 3);
    }

    // The shared timers from the save: TickTimer state 2 is running; ticks left at 60 a second.
    [Fact]
    public void Reader_gets_the_shared_timers()
    {
        static byte[] Region(Action<BinaryWriter> body)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) body(w);
            return ms.ToArray();
        }
        byte[] comp = Region(w =>
        {
            foreach (var (state, left) in new[] { (2, 216_000), (2, 108_000), (0, 0), (2, 60) }) { w.Write(true); w.Write(state); w.Write(216_000); w.Write(left); }
            for (int t = 0; t < 9; t++) w.Write(false);
            w.Write(0L);
            w.Write(0);
        });
        byte[] raw = Region(w =>
        {
            w.Write(33);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write("Ranching"); w.Write(""); w.Write(""); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(1);
            byte[] body = Region(e => { e.Write(1); e.Write(RanchingReader.ComponentId); e.Write(comp.Length); e.Write(comp); });
            w.Write(RanchingReader.RanchingEntity); w.Write(body.Length); w.Write(body);
            w.Write(new byte[16]);
        });
        var save = SaveFile.Parse(raw);
        var c = save.ReadRanchingClock()!;
        var t0 = save.Header.UtcTimestamp;
        Assert.Equal(t0.AddHours(1), c.Maintenance);
        Assert.Equal(t0.AddMinutes(30), c.Food);
        Assert.Null(c.Product);
        Assert.Equal(t0.AddSeconds(1), c.Treat);
    }

    [Theory]
    [InlineData(125, 0, 1)]
    [InlineData(500, .55, 1)]
    [InlineData(999, 0, 1)]
    [InlineData(1000, .75, 25)]
    [InlineData(1250, .75, 25)]
    [InlineData(1250, 0, 100)]
    [InlineData(2500, .743, 52)]
    [InlineData(8000, .55, 360)]
    public void Enclosure_repairs_round_each_build_line_after_integer_division(long cost, double maintenance, int price) =>
        Assert.Equal(price, EnclosureRepair.Quantity(cost, maintenance));

    [Fact]
    public void Enclosure_repairs_charge_every_line_together_and_restore_safety_immediately()
    {
        var world = World([Hen(maintenance: 0) with { Satisfaction = .5 }, Hen(maintenance: 0, hunger: .2)], 0, false, 25,
            ("wood", 100), ("bar", 1));
        var charge = new EnclosureRepair("L1", "Repair", new Dictionary<string, double> { ["wood"] = 100, ["bar"] = 1 },
            new Dictionary<string, double> { [Gp] = 25 });
        var lane = new RanchLane(new Rates());
        LaneOutcome Pay(WorldSnapshot w, bool online = true) => lane.Fire(charge, new LaneView(w, 0, T0, online) { ReportCosts = true });
        Assert.Same(world, Pay(world, false).World);
        var shortBar = world with { Bank = world.Bank.Remove("bar") };
        var shortGp = world with { Currencies = world.Currencies.SetItem(Gp, 24) };
        Assert.Same(shortBar, Pay(shortBar).World);
        Assert.Same(shortGp, Pay(shortGp).World);
        var paid = Pay(world);
        Assert.Equal(100, paid.Costs!["wood"]);
        Assert.Equal(1, paid.Costs["bar"]);
        Assert.Equal(0, paid.World.Currencies[Gp].Value);
        Assert.Equal(0, paid.World.Stock("wood"));
        Assert.Equal(0, paid.World.Stock("bar"));
        var fixedLand = paid.World.Pastures["L1"];
        Assert.Equal(1, fixedLand.Maintenance);
        Assert.All(fixedLand.Animals, a => Assert.Equal(1, a.Safety));
        Assert.Equal(.9, fixedLand.Animals[0].Satisfaction);
        Assert.Equal(.4, fixedLand.Animals[1].Satisfaction);
        Assert.Equal(world.RanchClock, paid.World.RanchClock);
        var restored = world with { Pastures = paid.World.Pastures };
        Assert.Same(restored, Pay(restored).World);
    }

    [Fact]
    public void Expected_tool_use_keeps_fractional_progress_between_events_and_same_item_loadouts()
    {
        var belt = WorldSnapshot.Empty<ToolSlot>().Add("utility", new ToolSlot("comb", 2)).Add("other", new ToolSlot("boots", 1));
        var start = World([Hen()]);
        var world = start with { Toolbelts = start.Toolbelts.Add(Skill, belt) };
        ToolUse use = new("utility", "comb", "RanchingAnimalFed", 1, .25, 2, null);
        var tools = new PassiveTools(world, Skill, [use]);
        tools.Spend("GainExperience");
        Assert.Null(tools.Changed);
        tools.Spend("RanchingAnimalFed", 2);
        Assert.Same(world, tools.Rates);
        var applied = PassiveTools.Apply(LaneOutcome.Same(world), Skill, tools.Changed);
        Assert.Contains(WorldInput.Toolbelts, applied.Touched);
        var same = applied.World.WithToolbelt(Skill, new Dictionary<string, string?> { ["utility"] = "comb" });
        Assert.Equal(1, same.Toolbelts[Skill]["utility"].Quantity);
        Assert.Equal(.5, same.Toolbelts[Skill]["utility"].PartialUse);
        Assert.Equal(1.5, PassiveTools.Spent(world, same, Skill)!["comb"]);
        var fresh = same with { Toolbelts = same.Toolbelts.SetItem(Skill, belt.SetItem("utility", new ToolSlot("comb", 1))) };
        Assert.False(same.SameState(fresh));

        var next = new PassiveTools(same, Skill, [use]);
        next.Spend("RanchingAnimalFed");
        Assert.Equal("boots", Assert.Single(next.Rates.Toolbelts[Skill]).Value.Item);
        Assert.Equal(.5, PassiveTools.Spent(same, next.Rates, Skill)!["comb"]);
        Assert.Same(world.Bank, next.Rates.Bank);
    }
}
