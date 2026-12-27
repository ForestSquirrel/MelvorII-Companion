// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class GrainMillTests
{
    internal const string Grain = "MelvorBase:Grain", Wheat = "MelvorBase:Wheat", Recipe = "MelvorBase:BasicGrain";

    internal static void AddMill(Dictionary<string, byte[]> parts, int wheat, int? ticks, int state = 2)
    {
        static byte[] Bytes(Action<BinaryWriter> write)
        {
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            write(w);
            return m.ToArray();
        }
        parts["GrainMill"] = Bytes(w =>
        {
            w.Write(ticks.HasValue);
            w.Write(false); w.Write(state); w.Write(18000); w.Write(ticks ?? 0);
            w.Write(true); w.Write(Recipe);
            w.Write(true); w.Write(0); w.Write(Grain);
        });
        parts["GrainMillInventory"] = Bytes(w =>
        {
            w.Write(4); w.Write(0); w.Write(6000); w.Write(true); w.Write(false);
            w.Write(3);
            w.Write(wheat); w.Write(true); w.Write(false); w.Write(Wheat);
            w.Write(3); w.Write(false); w.Write(true); w.Write("MelvorBase:Corn");
            w.Write(8); w.Write(false); w.Write(false); w.Write("MelvorBase:Flax");
        });
    }

    private static SaveFile Save(int? ticks = 7886, int state = 2, bool truncated = false)
    {
        var parts = new Dictionary<string, byte[]>();
        AddMill(parts, 4370, ticks, state);
        if (truncated) parts["GrainMillInventory"] = parts["GrainMillInventory"][..^1];
        return SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave(version: 34,
            bankItems: new Dictionary<string, int> { [Wheat] = 123 },
            components: new Dictionary<string, IReadOnlyDictionary<string, byte[]>> { [Farming.Entity] = parts })));
    }

    [Fact]
    public void Mill_has_an_independent_inventory_and_only_an_active_running_timer_is_due()
    {
        var save = Save();
        var mill = save.ReadGrainMill()!;
        Assert.Equal(Recipe, mill.Recipe);
        Assert.Equal(save.Header.UtcTimestamp.AddTicks(7886L * TimeSpan.TicksPerSecond / 60), mill.Due);
        Assert.Equal(4370, mill.Storage[Wheat]);
        Assert.Equal(3, mill.Storage["MelvorBase:Corn"]);
        Assert.Equal(8, mill.Storage["MelvorBase:Flax"]);
        Assert.Equal(123, save.ReadBank()[Wheat]);
        Assert.Null(Save(null).ReadGrainMill()!.Due);
        Assert.Null(Save(100, 1).ReadGrainMill()!.Due);
        Assert.Null(Save(truncated: true).ReadGrainMill());
    }

    [Fact]
    public void Snapshot_compares_the_timer_and_contents_by_value()
    {
        var a = new WorldSnapshot { GrainMill = Save().ReadGrainMill() };
        var b = new WorldSnapshot { GrainMill = Save().ReadGrainMill() };
        Assert.Equal(a.Hash, b.Hash);
        Assert.Empty(WorldDiff.Diff(a, b));
        var empty = b with { GrainMill = b.GrainMill! with { Storage = b.GrainMill.Storage.Clear() } };
        Assert.NotEqual(a.Hash, empty.Hash);
        Assert.Single(WorldDiff.Diff(a, empty));
        Assert.NotEqual(a.Hash, (b with { GrainMill = b.GrainMill with { Due = null } }).Hash);
    }

    [GameDataFact]
    public void All_six_recipes_pay_for_whole_batches_and_grant_one_award_per_batch()
    {
        var recipes = TestEnv.Data.OfType("GrainMillRecipe").ToDictionary(r => r.Id, r => Farming.Mill(r, new ModifierSet()));
        Assert.Equal(6, recipes.Count);
        void Check(string id, string product, int quantity, double xp, int wheat = 10)
        {
            var batch = recipes["MelvorBase:" + id];
            Assert.Equal(("MelvorBase:" + product, quantity, xp, 18000), (batch.Product, batch.Quantity, batch.Xp, batch.IntervalTicks));
            Assert.Equal(wheat, batch.Costs[id == "Sugar" ? "MelvorBase:Sugarcane" : Wheat]);
            Assert.Equal(id == "FineGrain" ? 3 : 1, batch.Costs.Count);
        }
        Check("Flour", "Flour", 50, 2);
        Check("Sugar", "Sugar", 50, 2);
        Check("BasicGrain", "Grain", 20, 3);
        Check("QualityGrain", "Grain", 40, 5, 20);
        Check("HighQualityGrain", "Grain", 80, 7, 30);
        Check("FineGrain", "Grain", 240, 10, 40);
        var fine = recipes["MelvorBase:FineGrain"];
        Assert.Equal(10, fine.Costs["MelvorBase:Corn"]);
        Assert.Equal(10, fine.Costs["MelvorBase:Flax"]);
        var inventory = new Dictionary<string, long> { [Wheat] = 400, ["MelvorBase:Corn"] = 20, ["MelvorBase:Flax"] = 19 };
        Assert.Equal(1, fine.Batches(inventory));
        inventory.Remove("MelvorBase:Corn");
        Assert.Equal(0, fine.Batches(inventory));
    }
}
