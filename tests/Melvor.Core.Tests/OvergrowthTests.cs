// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class OvergrowthTests
{
    private static byte[] Region(Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) body(w);
        return ms.ToArray();
    }

    /// <summary>WoodcuttingActionComponent.WriteTo with two trees: one bush with stacks, one tree without.</summary>
    private static SaveFile Save()
    {
        byte[] Tree(int health, int? stacks) => Region(t =>
        {
            t.Write(health);
            t.Write(stacks is null ? 0 : 1);
            if (stacks is { } n)
            {
                t.Write("MelvorBase:BushOvergrowth");
                byte[] e = Region(x => x.Write(n));
                t.Write(e.Length); t.Write(e);
            }
            t.Write(false);
        });
        byte[] action = Region(w =>
        {
            w.Write(true);                                   // IsStarted
            w.Write(true); w.Write(2); w.Write(120); w.Write(40); // ActionTimer
            w.Write(true); w.Write("MelvorBase:FlaxBush");   // cutting
            w.Write(2);
            foreach (var (id, region) in new[] { ("MelvorBase:FlaxBush", Tree(5, 1620)), ("MelvorBase:NormalTree", Tree(3, null)) })
            {
                w.Write(id); w.Write(region.Length); w.Write(region);
            }
            w.Write(false);
        });
        byte[] raw = Region(w =>
        {
            w.Write(33);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write("Woodcutting"); w.Write(""); w.Write(""); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(1);
            byte[] body = Region(e => { e.Write(1); e.Write("Action"); e.Write(action.Length); e.Write(action); });
            w.Write(WoodcuttingReader.WoodcuttingEntity); w.Write(body.Length); w.Write(body);
            w.Write(new byte[16]);
        });
        return SaveFile.Parse(raw);
    }

    [Fact]
    public void Reads_overgrowth_stacks_per_tree()
    {
        var og = Save().ReadOvergrowth();
        Assert.Single(og);
        Assert.Equal(1620, og["MelvorBase:FlaxBush"]["MelvorBase:BushOvergrowth"]);
    }

    private static WoodcuttingResult Row(string id, ModifierSet mods, OvergrowthSetup setup)
    {
        var skills = new Melvor.Core.Data.Skills(TestEnv.Data, TestEnv.Index);
        return Woodcutting.All(TestEnv.Data, skills, mods, 120, setup).Single(r => r.RecipeId == id);
    }

    [GameDataFact]
    public void Bush_overgrowth_adds_one_log_and_spends_a_stack_per_cut()
    {
        var empty = new Dictionary<string, Dictionary<string, int>>();
        var off = Row("MelvorBase:FlaxBush", new ModifierSet(), new OvergrowthSetup(OvergrowthMode.Off, empty));
        var on = Row("MelvorBase:FlaxBush", new ModifierSet(), new OvergrowthSetup(OvergrowthMode.On, empty));
        Assert.Equal(off.ProductQuantity + 1, on.ProductQuantity);
        Assert.False(off.Overgrowth!.Active);
        Assert.True(on.Overgrowth!.Active);
        // On-hit / on-cut items gain +1 quantity each.
        Assert.All(on.ExtraItems.Zip(off.ExtraItems), p => Assert.Equal(p.Second.Quantity + 1, p.First.Quantity));

        var stacks = new Dictionary<string, Dictionary<string, int>> { ["MelvorBase:FlaxBush"] = new() { ["MelvorBase:BushOvergrowth"] = 1620 } };
        var fromSave = Row("MelvorBase:FlaxBush", new ModifierSet(), new OvergrowthSetup(OvergrowthMode.FromSave, stacks));
        Assert.True(fromSave.Overgrowth!.Active);
        Assert.Equal(1620, fromSave.Overgrowth.Stacks);
        Assert.Equal(1620 / fromSave.CutsPerHour, fromSave.Overgrowth.HoursLeft!.Value, 9);
        // Without stacks in the save, the bonus is off.
        Assert.False(Row("MelvorBase:FlaxBush", new ModifierSet(), OvergrowthSetup.None).Overgrowth!.Active);
    }

    [GameDataFact]
    public void Deedree_node_adds_overgrowth_stacks_from_tree_hits()
    {
        var mods = new ModifierSet();
        mods.Add(new ModifierSource("Astrology", "DeedreeMajor1"), TestEnv.Data.Get("AstrologyNode", "MelvorBase:DeedreeMajor1")!.Json.GetProperty("Bonuses"));
        var tree = Row("MelvorBase:NormalTree", mods, OvergrowthSetup.None);
        Assert.Equal(tree.CutsPerHour * tree.HitsPerCut * 0.08, tree.Overgrowth!.StacksPerHour, 6);
        // Bushes are not "Trees": cutting them adds no stacks.
        Assert.Equal(0, Row("MelvorBase:FlaxBush", mods, OvergrowthSetup.None).Overgrowth!.StacksPerHour);
    }
}
