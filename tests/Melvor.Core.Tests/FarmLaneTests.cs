// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

/// <summary>Farming plots as lanes, harvest by harvest (EVENT_WORLD_MODEL Phase 4b), and the plot reader's new fields.</summary>
public class FarmLaneTests
{
    private const string Farming = "MelvorBase:Farming";

    // ---- reader ---------------------------------------------------------------------------------------------------

    private static byte[] Region(Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) body(w);
        return ms.ToArray();
    }

    private static SaveFile Save(params (string Id, byte[] Region)[] plots) => Save(DateTimeKind.Utc, plots);

    private static SaveFile Save(DateTimeKind kind, params (string Id, byte[] Region)[] plots)
    {
        byte[] comp = Region(w =>
        {
            w.Write(false);
            w.Write(1_000_000L);
            w.Write(plots.Length);
            foreach (var (id, r) in plots) { w.Write(id); w.Write(r.Length); w.Write(r); }
        });
        byte[] raw = Region(w =>
        {
            w.Write(33);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 12, 2, 0, 0, 0, kind).ToBinary());
            w.Write("Farming"); w.Write(""); w.Write(""); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(1);
            byte[] body = Region(e => { e.Write(1); e.Write(FarmingReader.ComponentId); e.Write(comp.Length); e.Write(comp); });
            w.Write(FarmingReader.FarmingEntity); w.Write(body.Length); w.Write(body);
            w.Write(new byte[16]);
        });
        return SaveFile.Parse(raw);
    }

    private static void Head(BinaryWriter p, bool autoPlant, bool autoHarvest, string? compost)
    {
        p.Write(true); p.Write(autoPlant); p.Write(autoHarvest); p.Write(false); p.Write(false);
        p.Write(true); p.Write("MelvorBase:AppleTree");
        p.Write(compost is not null); if (compost is not null) p.Write(compost);
        p.Write(compost is not null); if (compost is not null) p.Write(compost);
    }

    // GrownState: recipe, { int quantity, item }, regrows; RegrowingState: recipe, timer, regrows. Flags and compost too.
    [Fact]
    public void Reader_gets_grown_and_regrowing_orchard_plots()
    {
        var save = Save(
            ("MelvorBase:Orchard1", Region(p =>
            {
                Head(p, true, true, "MelvorBase:SuperCompost");
                p.Write(FarmingPlotSave.Grown); p.Write("MelvorBase:AppleTree"); p.Write(7); p.Write("MelvorBase:Apple"); p.Write(11);
            })),
            ("MelvorBase:Orchard2", Region(p =>
            {
                Head(p, false, false, null);
                p.Write(FarmingPlotSave.Regrowing); p.Write("MelvorBase:AppleTree");
                p.Write(false); p.Write(2); p.Write(1_728_000); p.Write(1_000_000L + 216_000); p.Write(0);
                p.Write(4);
            })));
        var plots = save.ReadFarmingPlots().ToDictionary(p => p.Plot);
        var a = plots["MelvorBase:Orchard1"];
        Assert.Equal((FarmingPlotSave.Grown, "MelvorBase:Apple", 7, 11), (a.State, a.Product, a.ProductQuantity, a.RegrowsLeft));
        Assert.True(a.AutoPlant && a.AutoHarvest && a.Watered);
        Assert.Equal("MelvorBase:SuperCompost", a.Compost);
        Assert.Equal("MelvorBase:AppleTree", a.Selected);
        Assert.Null(a.Due);
        var b = plots["MelvorBase:Orchard2"];
        Assert.Equal((FarmingPlotSave.Regrowing, 4, 216_000L), (b.State, b.RegrowsLeft, b.TicksLeft));
        Assert.Equal(save.Header.UtcTimestamp.AddHours(1), b.Due);
    }

    // The game writes a local time: timers' due times are in UTC, on the snapshot's clock, whatever the time zone.
    [Fact]
    public void Due_times_are_on_the_snapshot_clock_for_a_local_timestamp()
    {
        var save = Save(DateTimeKind.Local, ("MelvorBase:Orchard2", Region(p =>
        {
            Head(p, false, false, null);
            p.Write(FarmingPlotSave.Regrowing); p.Write("MelvorBase:AppleTree");
            p.Write(false); p.Write(2); p.Write(1_728_000); p.Write(1_000_000L + 216_000); p.Write(0);
            p.Write(4);
        })));
        var due = save.ReadFarmingPlots().Single().Due!.Value;
        Assert.Equal(DateTimeKind.Utc, due.Kind);
        Assert.Equal(save.Header.Timestamp.ToUniversalTime().AddHours(1), due);
    }

    // ---- lanes ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// "crop": grows 2 h, 5 a harvest (20 % doubling), 10 XP, 1 seed a planting. "tree": grows 48 h, 3 regrows of 8 h,
    /// 2 a harvest, 30 XP. "flower": grows 3 h, gives its bonus 4 h. Automation: 1 wine per automatic step.
    /// </summary>
    private sealed class Rates(bool automatable = true) : IFarmRates
    {
        public string Skill => Farming;

        public FarmCycle? Cycle(WorldSnapshot world, string plot, string recipe, string? compost) => recipe switch
        {
            "crop" => new("crop", 1, 2, 0, 0, 0, "veg", 5, 0.2, 10, Cost(("seed", 1), compost), Wine, automatable, false),
            "tree" => new("tree", 1, 48, 8, 3, 0, "apple", 2, 0, 30, Cost(("sapling", 1), compost), Wine, automatable, false),
            "flower" => new("flower", 1, 3, 0, 0, 4, null, 0, 0, 0, Cost(("bulb", 1), compost), Wine, automatable, true),
            _ => null,
        };

        private static readonly IReadOnlyDictionary<string, double> Wine = new Dictionary<string, double> { ["wine"] = 1 };

        private static Dictionary<string, double> Cost((string Item, double Q) seed, string? compost)
        {
            var d = new Dictionary<string, double> { [seed.Item] = seed.Q };
            if (compost is not null) d[compost] = 1;
            return d;
        }
    }

    /// <summary>No active action: only the lanes run.</summary>
    private sealed class Idle : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Farming;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey) => [];
        public int TechniqueCap(string techniqueId) => 1;
    }

    private sealed class Nothing : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => null;
    }

    private static WorldSnapshot World(FarmingPlotSave plot, params (string Item, double Q)[] bank) => new()
    {
        Time = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
        Plots = WorldSnapshot.Empty<FarmingPlotSave>().Add(plot.Plot, plot),
        Bank = WorldSnapshot.Empty<Flow>().AddRange(bank.Select(b => KeyValuePair.Create(b.Item, new Flow(b.Q)))),
    };

    private static FarmingPlotSave Empty(string selected, bool autoPlant = false, bool autoHarvest = false) =>
        new("P1", FarmingPlotSave.Empty, null, 0, 0) { Selected = selected, AutoPlant = autoPlant, AutoHarvest = autoHarvest };

    private static WorldRun Run(WorldSnapshot w, double hours, bool automatable = true, IReadOnlyList<AwayPeriod>? away = null) =>
        EventLoop.Run(w, new Idle(), "farming", new WorldGoal.Xp(Farming, 1e12), new Nothing(),
            new LoopOptions { Lanes = [new FarmLane("P1", new Rates(automatable))], HorizonHours = hours, Away = away ?? [] });

    private static double Bank(WorldRun r, string item) => r.End.Bank.TryGetValue(item, out var f) ? f.Value : 0;

    private sealed class Cooking : IWorldRates
    {
        public string SkillEntity(string key) => "cook";
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
            [new("stew", "Stew", true, 1, 100, 100, new Dictionary<string, double>(), new Dictionary<string, double> { ["veg"] = 10 })];
    }

    [Fact]
    public void The_check_runs_automatic_harvests_beside_the_action_and_counts_the_product_once()
    {
        var w = World(Empty("crop", autoHarvest: true), ("veg", 6), ("wine", 1));
        var p = w.Plots["P1"] with { State = FarmingPlotSave.Growing, Recipe = "crop", Due = w.Time.AddHours(0.5) };
        w = w with { Plots = w.Plots.SetItem("P1", p) };
        var to = w with
        {
            Time = w.Time.AddHours(1), Xp = w.Xp.Add("cook", new Flow(100)),
            Bank = w.Bank.SetItem("veg", new Flow(1)).SetItem("wine", new Flow(0)),
            Statistics = w.Statistics.Add(Farming + "ItemGained|veg", 5).Add(Farming + "RecipeHarvested|crop", 1),
        };
        var check = ProgressCheck.Of(w, to, new Cooking(), "cook", "stew", null, lanes: new SaveLanes(new Rates(), null))!;
        Assert.Contains(check.Run.Events, e => e.Event is PlotHarvested { Auto: true });
        Assert.Empty(check.Stops);
        Assert.Equal(100, check.Run.End.Xp["cook"].Value, 8);
        Assert.Equal(-5, check.Flows.Single(f => f.Key == "veg").Predicted, 8);
        Assert.All(check.Flows.Concat(check.Passive!.Flows), f => Assert.True(f.Within, f.ToString()));
    }

    [Fact]
    public void Manual_harvests_can_wait_or_happen_later_without_hiding_a_wrong_yield()
    {
        var w = World(Empty("crop"), ("veg", 100), ("seed", 100));
        var p = w.Plots["P1"] with { State = FarmingPlotSave.Grown, Recipe = "crop", Product = "veg", ProductQuantity = 5 };
        w = w with { Plots = w.Plots.SetItem("P1", p) };
        var lanes = new SaveLanes(new Rates(), null);
        var later = w with { Time = w.Time.AddHours(7) };
        var waiting = lanes.Check(w, later);
        Assert.Equal(0, waiting.Bank("veg"));
        Assert.Equal(0, waiting.Bank("seed"));
        Assert.Equal(10, waiting.Tolerance("veg")); // one possible doubled harvest, not three cycles
        var after = later with
        {
            Time = later.Time.AddMinutes(2), Plots = later.Plots.SetItem("P1", Empty("crop")),
            Statistics = w.Statistics.Add(Farming + "RecipeHarvested|crop", 1).Add(Farming + "ItemGained|veg", 10),
        };
        var picked = lanes.Check(later, after);
        Assert.Equal(10, picked.Bank("veg"));
        Assert.True(Assert.Single(picked.Flows).Within);
        var error = after with { Statistics = after.Statistics.SetItem(Farming + "ItemGained|veg", 100) };
        Assert.False(Assert.Single(lanes.Check(later, error).Flows).Within);
    }

    // Online: planted at once, harvested and replanted every 2 h; products × (1 + doubling), XP per harvest, seeds per planting.
    [Fact]
    public void Crop_cycles_harvest_by_harvest_online()
    {
        var run = Run(World(Empty("crop"), ("seed", 100)), 9);
        Assert.Equal([0, 2, 4, 6, 8], run.Events.Where(e => e.Event is PlotPlanted).Select(e => e.Hours).ToList());
        Assert.Equal([2, 4, 6, 8], run.Events.Where(e => e.Event is PlotHarvested).Select(e => e.Hours).ToList());
        Assert.Equal(4 * 5 * 1.2, Bank(run, "veg"), 9);
        Assert.Equal(95, Bank(run, "seed"), 9);
        Assert.Equal(40, run.End.Xp[Farming].Value, 9);
        // Grown fires before its harvest at the same hour; an emptied plot is a decision, a planting a rate change.
        var at2 = run.Events.Where(e => e.Hours == 2).Select(e => e.Event).ToList();
        Assert.IsType<PlotGrown>(at2[0]);
        Assert.Equal(EventKind.Decision, Assert.IsType<PlotHarvested>(at2[1]).Kind);
        Assert.Equal(EventKind.RateChange, at2[2].Kind);
        // Farming XP from harvests fires level-ups (83 XP is level 2: at the 9th harvest — not reached by hour 9).
        Assert.DoesNotContain(run.Events, e => e.Event is LevelUp);
        var longer = Run(World(Empty("crop"), ("seed", 100)), 19);
        Assert.Single(longer.Events, e => e.Event is LevelUp { Level: 2 });
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 40)]
    public void A_ready_crop_can_be_harvested_at_departure_but_waits_if_already_offline(bool offline, double harvestAt)
    {
        var ready = new FarmingPlotSave("P1", FarmingPlotSave.Grown, "crop", 0, 0) { Product = "veg", ProductQuantity = 5 };
        var gap = new AwayPeriod(0, 40);
        if (offline) gap = gap with { InProgress = (new HoldPolicy("idle", null), 0) };
        var run = Run(World(ready), 41, away: [gap]);
        var harvest = Assert.Single(run.Events, e => e.Event is PlotHarvested { Auto: false });
        Assert.Equal(harvestAt, harvest.Hours, 9);
        Assert.Equal(6, Bank(run, "veg"), 9);
    }

    // An orchard regrows only after each harvest: away without automation, the grown tree waits for the player.
    [Fact]
    public void Orchard_waits_for_the_harvest_while_away()
    {
        // Away 30 → 55 h (within the 24 h cap but its last hour, which changes nothing for a grown tree).
        var run = Run(World(Empty("tree"), ("sapling", 1)), 140, away: [new AwayPeriod(30, 25)]);
        // Planted at 0 (online), grown at 48 while away, harvested on return at 55, then every 8 h: 63, 71, 79.
        Assert.Equal(48, run.Events.First(e => e.Event is PlotGrown).Hours, 9);
        Assert.Equal([55, 63, 71, 79], run.Events.Where(e => e.Event is PlotHarvested).Select(e => Math.Round(e.Hours, 9)).ToList());
        Assert.True(run.Events.First(e => e.Event is PlotGrown).Deferred);
        // Regrown at 63, 71, 79 (8 h after each harvest, the player there).
        Assert.Equal([48, 63, 71, 79], run.Events.Where(e => e.Event is PlotGrown).Select(e => Math.Round(e.Hours, 9)).ToList());
        Assert.True(((PlotHarvested)run.Events.Last(e => e.Event is PlotHarvested).Event).Emptied);
        Assert.Equal(8, Bank(run, "apple"), 9);
        // No sapling left: the empty plot stays empty.
        Assert.DoesNotContain(run.Events, e => e.Event is PlotPlanted && e.Hours > 0);
    }

    // With automation (Farmhand met, wine in the bank) the same gap runs as online, one wine per automatic step; when
    // the wine runs out the plot waits for the player again.
    [Fact]
    public void Automation_runs_through_a_gap_until_the_wine_runs_out()
    {
        var plot = Empty("crop", autoPlant: true, autoHarvest: true);
        var online = Run(World(plot, ("seed", 100), ("wine", 1000)), 9);
        var away = Run(World(plot, ("seed", 100), ("wine", 1000)), 9, away: [new AwayPeriod(0, 20)]);
        Assert.Equal(Bank(online, "veg"), Bank(away, "veg"), 9);
        Assert.Equal(1000 - 9, Bank(away, "wine"), 9); // 5 plantings + 4 harvests, all automatic
        Assert.All(away.Events.Select(e => e.Event).OfType<PlotHarvested>(), h => Assert.True(h.Auto));

        // 5 wine: plant (0), harvest + plant (2), harvest + plant (4); the crop grown at 6 waits (no wine) until 20.
        var short5 = Run(World(plot, ("seed", 100), ("wine", 5)), 21, away: [new AwayPeriod(0, 20)]);
        var harvests = short5.Events.Where(e => e.Event is PlotHarvested).Select(e => Math.Round(e.Hours, 9)).ToList();
        Assert.Equal([2, 4, 20], harvests);
        Assert.False(((PlotHarvested)short5.Events.Last(e => e.Event is PlotHarvested).Event).Auto);

        // Farmhand not bought: no automation at all, so nothing happens in the gap after the first growth.
        var noFarmhand = Run(World(plot, ("seed", 100), ("wine", 1000)), 19, automatable: false, away: [new AwayPeriod(0.5, 18)]);
        Assert.Equal([18.5], noFarmhand.Events.Where(e => e.Event is PlotHarvested).Select(e => Math.Round(e.Hours, 9)).ToList());
        Assert.Equal(1000, Bank(noFarmhand, "wine"), 9);
    }

    // Past the offline cap no ticks run: the plot's timer stands still from the cap to the return, then goes on.
    [Fact]
    public void Timers_stand_still_past_the_offline_cap()
    {
        var plot = Empty("crop", autoPlant: true, autoHarvest: true);
        // Away 0.5 → 40.5 h, cap 24 h (at 24.5): automatic harvests every 2 h to 24; the crop planted at 24 has 1.5 h
        // left at the cap, so it is grown 1.5 h after the return (42), not at 26.
        var run = Run(World(plot, ("seed", 100), ("wine", 1000)), 43, away: [new AwayPeriod(0.5, 40)]);
        var harvests = run.Events.Where(e => e.Event is PlotHarvested).Select(e => Math.Round(e.Hours, 9)).ToList();
        Assert.Equal([.. Enumerable.Range(1, 12).Select(i => 2.0 * i), 42], harvests);
        Assert.DoesNotContain(run.Events, e => e.Event is LaneEvent && e.Hours > 24.5 && e.Hours < 40.5);
    }

    // A flower grows, gives its bonus, then the plot empties; replanted while the bank has bulbs.
    [Fact]
    public void Flower_blooms_then_empties()
    {
        var run = Run(World(Empty("flower"), ("bulb", 1)), 10);
        Assert.Equal(3, run.Events.Single(e => e.Event is FlowerBlooms).Hours, 9);
        Assert.Equal(7, run.Events.Single(e => e.Event is FlowerDone).Hours, 9);
        Assert.Equal(FarmingPlotSave.Empty, run.End.Plots["P1"].State);
    }

    // A plot from the save, mid-growth: its timer (Due) is when it fires.
    [Fact]
    public void Plot_from_the_save_fires_at_its_due_time()
    {
        var start = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var growing = new FarmingPlotSave("P1", FarmingPlotSave.Growing, "crop", 0, 0) { Selected = "crop", Due = start.AddMinutes(30) };
        var run = Run(World(growing, ("seed", 1)), 3);
        Assert.Equal(0.5, run.Events.First(e => e.Event is PlotGrown).Hours, 9);
        Assert.Equal(2.5, run.Events.Where(e => e.Event is PlotGrown).Skip(1).First().Hours, 9);
    }
}
