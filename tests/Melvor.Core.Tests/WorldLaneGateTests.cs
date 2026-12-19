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
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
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

    private static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));
}
