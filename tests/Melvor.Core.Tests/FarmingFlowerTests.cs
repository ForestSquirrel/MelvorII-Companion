// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class FarmingFlowerTests
{
    private static byte[] Region(Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) body(w);
        return ms.ToArray();
    }

    private static byte[] Plot(int state, string? recipe = null, int timerState = 2, long scheduled = 0, int paused = 0) => Region(p =>
    {
        for (int k = 0; k < 5; k++) p.Write(false);
        p.Write(true); p.Write(recipe ?? "MelvorBase:Potato");  // selected recipe
        p.Write(false);                                          // selected compost
        p.Write(false);                                          // current compost
        p.Write(state);
        if (recipe is null) return;
        p.Write(recipe);
        p.Write(false); p.Write(timerState); p.Write(10_368_000); p.Write(scheduled); p.Write(paused);
    });

    /// <summary>FarmingPassiveComponent.WriteTo: category, TimerQueue tick, plots.</summary>
    private static SaveFile Save()
    {
        byte[] comp = Region(w =>
        {
            w.Write(true); w.Write("MelvorBase:Flowers");
            w.Write(1_000_000L);
            var plots = new[]
            {
                ("MelvorBase:Flower1", Plot(5, "MelvorBase:Nasturtium", scheduled: 1_000_000 + 216_000)),
                ("MelvorBase:Flower2", Plot(2, "MelvorBase:Marigold", timerState: 1, paused: 3600)),
                ("MelvorBase:Flower3", Plot(0)),
            };
            w.Write(plots.Length);
            foreach (var (id, r) in plots) { w.Write(id); w.Write(r.Length); w.Write(r); }
        });
        byte[] raw = Region(w =>
        {
            w.Write(33);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write("Farming"); w.Write(""); w.Write(""); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(1);
            byte[] body = Region(e => { e.Write(1); e.Write(FarmingReader.ComponentId); e.Write(comp.Length); e.Write(comp); });
            w.Write(FarmingReader.FarmingEntity); w.Write(body.Length); w.Write(body);
            w.Write(new byte[16]);
        });
        return SaveFile.Parse(raw);
    }

    [Fact]
    public void Reads_plot_states_recipes_and_time_left()
    {
        var plots = Save().ReadFarmingPlots().ToDictionary(p => p.Plot);
        Assert.Equal(3, plots.Count);
        var a = plots["MelvorBase:Flower1"];
        Assert.Equal(FarmingPlotSave.ProvidingBonus, a.State);
        Assert.Equal("MelvorBase:Nasturtium", a.Recipe);
        Assert.Equal(216_000, a.TicksLeft);
        var b = plots["MelvorBase:Flower2"];
        Assert.Equal(FarmingPlotSave.Growing, b.State);
        Assert.Equal(3600, b.TicksLeft);
        Assert.Equal(FarmingPlotSave.Locked, plots["MelvorBase:Flower3"].State);
        Assert.Null(plots["MelvorBase:Flower3"].Recipe);
    }

    private static FarmingResult Row(string id, ModifierSet mods, IReadOnlyList<FlowerBonus>? flowers = null) =>
        Farming.All(TestEnv.Data, new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index), mods, 120, null, false, flowers).Single(r => r.RecipeId == id);

    private static FlowerBonus Full(string id) => new(TestEnv.Data.Get("FarmingRecipe", id)!, 1, id);

    [GameDataFact]
    public void Flowers_are_never_harvested()
    {
        var f = Row("MelvorBase:Nasturtium", new ModifierSet());
        Assert.Equal(0, f.ProductPerHourPerPlot);
        Assert.Equal(0, f.XpPerHourPerPlot);
        Assert.Empty(f.Items);
        Assert.Equal(72, f.HoursPerCycle, 9);       // 24 h growing + 48 h giving the bonus
        Assert.Equal(48.0 / 72, f.Breakdown.Single(b => b.Name == "Bonus uptime").Value, 9);
    }

    [GameDataFact]
    public void Flower_bonuses_apply_to_crops()
    {
        var none = Row("MelvorBase:Cauliflower", new ModifierSet());
        var nasturtium = Row("MelvorBase:Cauliflower", new ModifierSet(), [Full("MelvorBase:Nasturtium")]);
        Assert.Equal(Math.Max(1, (int)(12 * 1.15 * none.Adjustment)), nasturtium.ProductPerHarvest);
        var marigold = Row("MelvorBase:Cauliflower", new ModifierSet(), [Full("MelvorBase:Marigold")]);
        Assert.Equal(none.XpPerHarvest * 1.1, marigold.XpPerHarvest, 6);
    }

    [GameDataFact]
    public void Growing_flowers_count_only_with_the_growing_node()
    {
        var plots = Save().ReadFarmingPlots();
        var none = Farming.FlowersFromSave(TestEnv.Data, plots, new ModifierSet());
        Assert.Equal(["MelvorBase:Nasturtium"], none.Select(f => f.Recipe.Id));   // the growing Marigold gives nothing
        var mods = new ModifierSet();
        mods.Add(new ModifierSource("Astrology", "DeedreeMajor3"), TestEnv.Data.Get("AstrologyNode", "MelvorBase:DeedreeMajor3")!.Json.GetProperty("Bonuses"));
        var withNode = Farming.FlowersFromSave(TestEnv.Data, plots, mods);
        Assert.Equal(0.5, withNode.Single(f => f.Recipe.Id == "MelvorBase:Marigold").Multiplier, 9);
        var crop = Row("MelvorBase:Cauliflower", new ModifierSet(), withNode.Where(f => f.Recipe.Id == "MelvorBase:Marigold").ToList());
        Assert.Equal(Row("MelvorBase:Cauliflower", new ModifierSet()).XpPerHarvest * 1.05, crop.XpPerHarvest, 6);
        Assert.Equal((48 + 24 * 0.5) / 72, Row("MelvorBase:Nasturtium", mods).Breakdown.Single(b => b.Name == "Bonus uptime").Value, 9);
    }
}
