// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>Phase 4 gates on the live save: lanes against the calculators.</summary>
public class WorldLaneGateTests(ITestOutputHelper output)
{
    private sealed class Idle : IWorldRates
    {
        public string? SkillEntity(string skillKey) => Farming.Entity;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey) => [];
        public int TechniqueCap(string techniqueId) => 1;
    }

    private sealed class Nothing : IActivityPolicy
    {
        public PlanRow? Choose(Choice c) => null;
    }

    private static CalcView Calc(out Lookups lk)
    {
        lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = TestEnv.Watch();
        return new CalcView(lk, watch);
    }

    /// <summary>
    /// Gate 1 (farming): for every recipe on the save's plots, two whole cycles harvest by harvest (planted at once,
    /// harvested as soon as grown, online) give exactly the calculator's product, XP and seeds per hour × the hours.
    /// Farming XP is put at the cap so no level-up changes the numbers mid-run.
    /// </summary>
    [SaveFact]
    public void Farming_harvests_add_up_to_the_calculator_rates()
    {
        var calc = Calc(out var lk);
        var live = calc.Live!;
        var rates = new WorldFarmRates(lk, calc);
        var capped = live with { Xp = live.Xp.SetItem(Farming.Entity, new Flow(ExperienceTable.XpForLevel(Planner.LevelCap))) };
        var problems = new List<string>();
        int checkedCount = 0;
        foreach (var (plotId, plot) in capped.Plots)
        {
            if ((plot.Recipe ?? plot.Selected) is not { } recipe) continue;
            foreach (var compost in new[] { null, plot.Compost ?? plot.SelectedCompost }.Distinct())
            {
                var empty = plot with
                {
                    State = FarmingPlotSave.Empty, Recipe = null, Due = null, Selected = recipe, SelectedCompost = compost, AutoPlant = false,
                    AutoHarvest = false, AutoCompost = false, Compost = null, RegrowsLeft = -1,
                };
                var w = capped with { Plots = capped.Plots.SetItem(plotId, empty) };
                if (calc.FarmRecipe(w, recipe, compost, plot.Watered) is not var (r, _) || r.IsFlower) continue;
                // Seeds and compost in plenty, so the lane never waits for them.
                var bank = w.Bank;
                foreach (var (id, _) in r.PerPlanting) bank = bank.SetItem(id, new Flow(1e9));
                w = w with { Bank = bank };
                double cycle = r.GrowHours + r.Regrows * r.RegrowHours;
                if (r.GrownHours != 0) problems.Add($"{recipe}: a crop with a grown interval ({r.GrownHours} h) — the calculator adds it per harvest, the game has no such timer");
                double hours = 2 * cycle;
                var run = EventLoop.Run(w, new Idle(), "farming", new WorldGoal.Xp(Farming.Entity, 1e12), new Nothing(),
                    new LoopOptions { Lanes = [new FarmLane(plotId, rates)], HorizonHours = hours + 1e-6 }); // timers are clock times (100 ns)
                double Gain(string id) => (run.End.Bank.TryGetValue(id, out var f) ? f.Value : 0) - (w.Bank.TryGetValue(id, out var g) ? g.Value : 0);
                int harvests = run.Events.Count(e => e.Event is PlotHarvested);
                double product = r.ProductItem is null ? 0 : Gain(r.ProductItem);
                double xp = run.End.Xp[Farming.Entity].Value - w.Xp[Farming.Entity].Value;
                checkedCount++;
                output.WriteLine($"{plotId} {recipe} compost={compost ?? "-"}: cycle {cycle:0.##} h, {harvests} harvests, product {product:0.###} " +
                    $"(calc {r.ProductPerHourPerPlot * hours:0.###}), XP {xp:0.###} (calc {r.XpPerHourPerPlot * hours:0.###})");
                if (harvests != 2 * r.Harvests) problems.Add($"{recipe}: {harvests} harvests in two cycles, expected {2 * r.Harvests}");
                if (!Close(product, r.ProductPerHourPerPlot * hours)) problems.Add($"{recipe}: product {product} vs {r.ProductPerHourPerPlot * hours}");
                if (!Close(xp, r.XpPerHourPerPlot * hours)) problems.Add($"{recipe}: XP {xp} vs {r.XpPerHourPerPlot * hours}");
                // Planted at 0, after each cycle's last harvest, and again at the end: 3 plantings. The calculator's cost
                // per hour is one planting per cycle.
                int planted = run.Events.Count(e => e.Event is PlotPlanted);
                if (planted != 3) problems.Add($"{recipe}: planted {planted} times, expected 3");
                foreach (var c in r.Costs)
                {
                    if (!Close(-Gain(c.Id), planted * r.PerPlanting[c.Id])) problems.Add($"{recipe}: spent {-Gain(c.Id)} {c.Id} vs {planted} × {r.PerPlanting[c.Id]}");
                    if (!Close(c.PerHour * cycle, r.PerPlanting[c.Id])) problems.Add($"{recipe}: {c.Id} per hour × cycle {c.PerHour * cycle} vs per planting {r.PerPlanting[c.Id]}");
                }
            }
        }
        output.WriteLine($"{checkedCount} plot recipes checked");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>The live ranching rates with no enclosure wear: the calculator's assumption (safety stays 1).</summary>
    private sealed class NoWear(IRanchRates inner) : IRanchRates
    {
        public string Skill => inner.Skill;
        public RanchAnimal? Animal(WorldSnapshot world, string land, string animal, string? variant) => inner.Animal(world, land, animal, variant);
        public double FoodHours(WorldSnapshot world) => inner.FoodHours(world);
        public double MaintenanceHours(WorldSnapshot world) => inner.MaintenanceHours(world);
        public double MaintenanceSkip(WorldSnapshot world, string land) => 1;
    }

    /// <summary>
    /// Gate 1 (ranching): one animal of every kind, bought as a child on its own pasture (food in plenty, no treats, no
    /// wear) and run tick by tick to its death, against the Ranching calculator's life figures (life-averaged over the
    /// child and the weighted adult variants, the same care). XP matches to within one hourly tick at each of the two
    /// edges (growing up, death) that fall between ticks. Products: the lane floors each item's total every tick, so it
    /// gives at most the calculator's, and at most one per item per tick less (the calculator does not floor). The
    /// overstatement is printed.
    /// </summary>
    [SaveFact]
    public void Ranching_lives_add_up_to_the_calculator()
    {
        var calc = Calc(out var lk);
        var live = calc.Live!;
        var rates = new NoWear(new WorldRanchRates(lk, calc));
        var mods = calc.Modifiers(live);
        var problems = new List<string>();
        var start = live.Time;
        foreach (var obj in lk.Data.OfType("RanchingAnimal"))
        {
            var r = rates.Animal(live, "L", obj.Id, null)!;
            var calcLife = Ranching.Calculate(lk.Data, obj, mods, 99, new RanchingCare(0, true, 1));
            var child = new RanchingAnimalSave(obj.Id, false, 1, 1, 0.9 + (r.RequiresPets ? 0.04 : 0), false, 0, r.ChildVariant, [], r.LifeHours * 60, r.ChildHours * 60)
            {
                DiesAt = start.AddHours(r.LifeHours), GrowsAt = r.ChildHours > 0 ? start.AddHours(r.ChildHours) : null,
            };
            var bank = live.Bank;
            foreach (var (food, _) in r.Eats) bank = bank.SetItem(food, new Flow(1e9));
            foreach (var t in r.Treats) bank = bank.Remove(t.Item);
            var w = live with
            {
                Pastures = WorldSnapshot.Empty<RanchingLandSave>().Add("L", new RanchingLandSave("L", true, "pen", 1, [child], [], [])),
                RanchClock = new RanchingClockSave(start.AddHours(0.5), start.AddHours(0.5), start.AddHours(0.5), start.AddHours(24)),
                Bank = bank,
                Xp = live.Xp.SetItem(Ranching.Entity, new Flow(ExperienceTable.XpForLevel(Planner.LevelCap))),
            };
            var run = EventLoop.Run(w, new Idle(), "ranching", new WorldGoal.Xp(Ranching.Entity, 1e12), new Nothing(),
                new LoopOptions { Lanes = [new RanchLane(rates)], HorizonHours = r.LifeHours + 2 });
            double xp = run.End.Xp[Ranching.Entity].Value - w.Xp[Ranching.Entity].Value;
            double calcXp = calcLife.XpPerLife - r.PurchaseXp;
            var adult = Ranching.LaneAnimal(lk.Data, obj, mods, RanchLane.AdultMix);
            double H(RanchAnimal a) => a.Phases.Sum(p => p.Weight * p.Tick.Xp * RanchLane.Happiness(child with { Satisfaction = child.Satisfaction }, p.Tick.FlatHappiness));
            double tickChild = H(r), tickAdult = H(adult);
            double tolXp = 0.5 * Math.Abs(tickAdult - tickChild) + 0.5 * Math.Max(tickAdult, tickChild) + 1e-6;
            int ticks = run.Events.Count(e => e.Event is RanchProduced);
            var line = $"{obj.Id}: life {r.LifeHours:0.##} h ({ticks} ticks), XP {xp:0.##} vs calc {calcXp:0.##}";
            if (Math.Abs(xp - calcXp) > tolXp) problems.Add(line + $" — off by more than {tolXp:0.##}");
            foreach (var item in calcLife.Items)
            {
                double got = run.End.Bank.TryGetValue(item.ItemId, out var f) ? f.Value - (w.Bank.TryGetValue(item.ItemId, out var g) ? g.Value : 0) : 0;
                double want = item.PerHour * calcLife.LifespanHours;
                double tickMax = Math.Max(adult.Phases.Sum(p => p.Weight * p.Tick.Products.GetValueOrDefault(item.ItemId) * (1 + p.Tick.Doubling)),
                    r.Phases.Sum(p => p.Weight * p.Tick.Products.GetValueOrDefault(item.ItemId) * (1 + p.Tick.Doubling))) * 1.1;
                line += $"; {item.ItemId.Split(':')[1]} {got:0.#} vs {want:0.#} (calc +{(want - got) / Math.Max(1, want):P1})";
                if (got > want + tickMax || want - got > ticks + tickMax) problems.Add($"{obj.Id} {item.ItemId}: lane {got} vs calc {want}");
            }
            output.WriteLine(line);
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>
    /// The save's own pastures for 48 h as the game runs them (wear, food from the bank, deaths and auto-buys), next to
    /// the current Planner's per-hour gives (life-averaged, the save's care, no floor). Printed; asserted only that the
    /// clock keeps going (48 product ticks), the enclosures only wear, and every death is accounted for.
    /// </summary>
    [SaveFact]
    public void Ranching_live_pastures_report()
    {
        var calc = Calc(out var lk);
        var live = calc.Live!;
        if (live.RanchClock is null || !live.Pastures.Values.Any(l => l.Animals.Count > 0)) return;
        var run = EventLoop.Run(live, new Idle(), "ranching", new WorldGoal.Xp(Ranching.Entity, 1e12), new Nothing(),
            new LoopOptions { Lanes = [new RanchLane(new WorldRanchRates(lk, calc))], HorizonHours = 48 });
        var planner = RanchPastures.GivesPerHour(calc, TestEnv.NewestSave is { } path ? SaveFile.Load(path) : null, calc.State);
        foreach (var (item, ph) in planner.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            double got = (run.End.Bank.TryGetValue(item, out var f) ? f.Value : 0) - (live.Bank.TryGetValue(item, out var g) ? g.Value : 0);
            output.WriteLine($"{item}: lane {got:0.#} in 48 h, planner {ph * 48:0.#}");
        }
        foreach (var (land, l) in run.End.Pastures.Where(kv => kv.Value.Animals.Count > 0 || live.Pastures[kv.Key].Animals.Count > 0))
            output.WriteLine($"{land}: maintenance {live.Pastures[land].Maintenance:0.###} → {l.Maintenance:0.###}, animals {live.Pastures[land].Animals.Count} → {l.Animals.Count}");
        var deaths = run.Events.Select(e => e.Event).OfType<AnimalDied>().ToList();
        output.WriteLine($"deaths {deaths.Count}, rebought {deaths.Count(d => d.Rebought)}; XP {run.End.Xp[Ranching.Entity].Value - live.Xp[Ranching.Entity].Value:0}");
        output.WriteLine("ticks at " + string.Join(", ", run.Events.Where(e => e.Event is RanchProduced).Select(e => e.Hours.ToString("0.###"))));
        output.WriteLine("last: " + string.Join(", ", run.Events.TakeLast(5).Select(e => $"{e.Hours:0.###} {e.Event}")));
        Assert.Equal(48, run.Events.Count(e => e.Event is RanchProduced));
        Assert.All(run.End.Pastures, kv => Assert.True(kv.Value.Maintenance <= live.Pastures[kv.Key].Maintenance + 1e-12));
        int before = live.Pastures.Values.Sum(l => l.Animals.Count), after = run.End.Pastures.Values.Sum(l => l.Animals.Count);
        Assert.Equal(before - deaths.Count(d => !d.Rebought), after);
    }

    /// <summary>
    /// Gate 2: an item the save's plots grow, wanted in a quantity of about three cycles. The plots as they are now
    /// (mid-crop), online, seeds and compost in plenty, run harvest by harvest until the bank holds it; today's
    /// estimate is the quantity over the calculator's per hour of those plots. The two agree to within one cycle plus
    /// the longest time left on a plot's current crop (the lane starts from the save's crops, the estimate from a
    /// steady rate).
    /// </summary>
    [SaveFact]
    public void Lane_fed_item_is_ready_when_the_estimate_says()
    {
        var calc = Calc(out var lk);
        var live = calc.Live!;
        var rates = new WorldFarmRates(lk, calc);
        var problems = new List<string>();
        var byProduct = new Dictionary<string, List<(string Plot, FarmingResult R, double Left)>>(StringComparer.Ordinal);
        foreach (var (id, p) in live.Plots)
        {
            if (p.Selected is not { } recipe || calc.FarmRecipe(live, recipe, p.SelectedCompost, p.Watered) is not var (r, _)
                || r.IsFlower || r.ProductItem is not { } item || !(r.ProductPerHourPerPlot > 0)) continue;
            // Only plots whose current crop is the selected one (or empty): otherwise the first harvest is another item.
            if (p.Recipe is { } cur && cur != recipe) continue;
            double left = p.Due is { } due ? Math.Max(0, (due - live.Time).TotalHours) : 0;
            if (!byProduct.TryGetValue(item, out var list)) byProduct[item] = list = [];
            list.Add((id, r, left));
        }
        foreach (var (item, plots) in byProduct)
        {
            double perHour = plots.Sum(p => p.R.ProductPerHourPerPlot);
            double cycle = plots.Max(p => p.R.HoursPerCycle);
            double need = Math.Ceiling(perHour * 3 * cycle);
            double estimate = need / perHour;
            var bank = live.Bank;
            foreach (var (_, r, _) in plots)
                foreach (var (id, _) in r.PerPlanting) bank = bank.SetItem(id, new Flow(1e9));
            var w = live with { Bank = bank.SetItem(item, new Flow(0)) };
            var run = EventLoop.Run(w, new Idle(), "farming", new WorldGoal.Xp(Farming.Entity, 1e12), new Nothing(),
                new LoopOptions { Lanes = [.. plots.Select(p => (ILane)new FarmLane(p.Plot, rates))], HorizonHours = 10 * cycle + plots.Max(p => p.Left) });
            double got = 0, ready = double.NaN;
            foreach (var e in run.Events)
                if (e.Event is PlotHarvested h && h.Item == item && (got += h.Quantity) >= need - 1e-9) { ready = e.Hours; break; }
            double tol = cycle + plots.Max(p => p.Left);
            output.WriteLine($"{item} × {need} from {plots.Count} plot(s): ready at {ready:0.##} h, estimate {estimate:0.##} h (allowed ± {tol:0.##})");
            if (!(Math.Abs(ready - estimate) <= tol + 1e-9)) problems.Add($"{item}: ready at {ready} h vs estimate {estimate} h (± {tol})");
        }
        Assert.NotEmpty(byProduct);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>
    /// Gate 4: offline and automation on the save's plots and pastures. Already offline for this 40 h run (cap 24 h): nothing
    /// happens on any lane between the cap and the return; a plot without auto-harvest is never harvested in the gap,
    /// and its grown crop is harvested the moment the player is back; ranching ticks in the gap are those due before
    /// the cap; an automatic step always paid its wine.
    /// </summary>
    [SaveFact]
    public void Offline_and_automation_follow_the_game()
    {
        var calc = Calc(out var lk);
        var live = calc.Live!;
        var farm = new WorldFarmRates(lk, calc);
        var lanes = live.Plots.Keys.Select(id => (ILane)new FarmLane(id, farm)).Append(new RanchLane(new WorldRanchRates(lk, calc))).ToList();
        const double away = 40, cap = 24;
        // A scheduled departure still gives the player a turn at hour zero. Replay an idle
        // offline interval instead, including plots that were already ready in the save.
        var offline = new AwayPeriod(0, away) { InProgress = (new HoldPolicy("idle", null), 0) };
        var run = EventLoop.Run(live, new Idle(), "farming", new WorldGoal.Xp(Farming.Entity, 1e12), new Nothing(),
            new LoopOptions { Lanes = lanes, Away = [offline], OfflineCapHours = cap, HorizonHours = away + 1 });
        var gap = run.Events.Where(e => e.Event is LaneEvent && e.Hours < away).ToList();
        Assert.DoesNotContain(gap, e => e.Hours > cap + 1e-9);
        foreach (var e in gap.Where(e => e.Event is PlotHarvested))
        {
            var h = (PlotHarvested)e.Event;
            Assert.True(h.Auto, $"{h.Plot} harvested by hand while away at {e.Hours} h");
            Assert.True(live.Plots[h.Plot].AutoHarvest);
        }
        Assert.DoesNotContain(gap, e => e.Event is PlotPlanted { Auto: false });
        foreach (var plot in live.Plots.Values.Where(p => p.State == FarmingPlotSave.Grown && !p.AutoHarvest))
            Assert.Contains(run.Events, e => e.Hours == away && e.Event is PlotHarvested { Auto: false } h && h.Plot == plot.Plot);
        int ticks = run.Events.Count(e => e.Event is RanchProduced && e.Hours < away);
        if (live.RanchClock?.Product is { } p && live.Pastures.Values.Any(l => l.Animals.Count > 0))
        {
            double first = (p - live.Time).TotalHours;
            Assert.Equal((int)Math.Floor(cap - first + 1e-9) + 1, ticks);
        }
        output.WriteLine($"in the gap: {gap.Count} lane events ({gap.Count(e => e.Event is PlotHarvested)} harvests, {ticks} ranching ticks); " +
            $"at the return: {run.Events.Count(e => e.Event is PlotHarvested && Math.Abs(e.Hours - away) < 1e-9)} harvests; " +
            $"wine {(live.Bank.TryGetValue("MelvorBase:Wine", out var w0) ? w0.Value : 0)} → {(run.End.Bank.TryGetValue("MelvorBase:Wine", out var w1) ? w1.Value : 0)}");
    }

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

    [GameDataFact]
    public void Farm_rates_share_timers_but_follow_watering_compost_levels_and_each_flowers_bonus()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        using var watch = new SaveWatcher(() => null);
        var calc = new CalcView(lk, watch);
        var rates = new WorldFarmRates(lk, calc);
        const string recipe = "MelvorBase:Cauliflower";
        var plot = new FarmingPlotSave("MelvorBase:Allotment1", FarmingPlotSave.Growing, recipe, 100, 25);
        var flower = new FarmingPlotSave("MelvorBase:Flower1", FarmingPlotSave.Growing, "MelvorBase:Marigold", 100, 10);
        var w = new WorldSnapshot
        {
            Plots = WorldSnapshot.Empty<FarmingPlotSave>().Add(plot.Plot, plot).Add(flower.Plot, flower),
            Xp = WorldSnapshot.Empty<Flow>().Add(Farming.Entity, ExperienceTable.XpForLevel(95)),
        };
        FarmCycle Check(WorldSnapshot current, string? compost = null)
        {
            var cycle = rates.Cycle(current, plot.Plot, recipe, compost)!;
            var fresh = new WorldFarmRates(lk, calc).Cycle(current, plot.Plot, recipe, compost);
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(fresh), System.Text.Json.JsonSerializer.Serialize(cycle));
            return cycle;
        }
        var original = Check(w);
        var advanced = w with
        {
            Plots = w.Plots.SetItem(plot.Plot, plot with { TicksLeft = 1, Due = DateTime.UnixEpoch })
                .SetItem(flower.Plot, flower with { TicksLeft = 1 }),
        };
        Assert.Same(original, Check(advanced));
        Assert.NotSame(original, Check(w with { Plots = w.Plots.SetItem(plot.Plot, plot with { Watered = true }) }));
        Assert.NotSame(original, Check(w, "MelvorBase:Fertiliser"));
        Assert.NotSame(original, Check(w with { Xp = w.Xp.SetItem(Farming.Entity, ExperienceTable.XpForLevel(96)) }));
        var full = flower with { State = FarmingPlotSave.ProvidingBonus };
        var bloom = w with { Plots = w.Plots.SetItem(full.Plot, full) };
        var first = Check(bloom);
        Assert.True(first.XpPerHarvest > original.XpPerHarvest);
        var second = full with { Plot = "MelvorBase:Flower2" };
        Assert.True(Check(bloom with { Plots = bloom.Plots.Add(second.Plot, second) }).XpPerHarvest > first.XpPerHarvest);
        Assert.NotSame(first, Check(bloom with { Plots = bloom.Plots.SetItem(full.Plot, full with { Recipe = "MelvorBase:Nasturtium" }) }));
    }
}
