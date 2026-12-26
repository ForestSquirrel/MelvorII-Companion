using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string Corn = "MelvorBase:Corn", CornSeed = "MelvorBase:CornSeed", Milk = "MelvorBase:Milk";

    // Complete version-34 save components. Poll the same character at known instants so
    // both the reader and the tracker see the real timer, bank and find-counter formats.
    private sealed class SupplySaves : IDisposable
    {
        private readonly Guid _id = Guid.NewGuid();
        private readonly string _path = Path.GetTempFileName();
        private readonly SaveWatcher _watch;
        public WorldView View { get; }

        public SupplySaves(int state = FarmingPlotSave.Growing, int seeds = 0, bool locked = false)
        {
            _watch = new SaveWatcher(() => _path);
            Load(0, state, seeds: seeds, locked: locked);
            (View, _) = Setup(out _, source: _watch);
        }

        private static byte[] Region(Action<BinaryWriter> body)
        {
            using var m = new MemoryStream();
            using var writer = new BinaryWriter(m);
            body(writer);
            return m.ToArray();
        }

        private static void Nested(BinaryWriter parent, string id, Action<BinaryWriter> body)
        {
            byte[] data = Region(body);
            parent.Write(id);
            parent.Write(data.Length);
            parent.Write(data);
        }

        private static byte[] Farming(int state) => Region(w =>
        {
            w.Write(false);
            w.Write(1000L);
            w.Write(1);
            Nested(w, "MelvorBase:Allotment1", p =>
            {
                for (int i = 0; i < 5; i++) p.Write(false);
                p.Write(true); p.Write(Corn);
                p.Write(false); p.Write(false);
                p.Write(state);
                if (state == FarmingPlotSave.Growing)
                {
                    p.Write(Corn);
                    p.Write(false); p.Write(2); p.Write(216_000); p.Write(1000L + 54_000); p.Write(0);
                }
                else if (state == FarmingPlotSave.Grown)
                {
                    p.Write(Corn); p.Write(7); p.Write(Corn); p.Write(0);
                }
            });
        });

        private static byte[] Ranching() => Region(w =>
        {
            static void NoTimer(BinaryWriter t)
            {
                t.Write(false); t.Write(0); t.Write(0); t.Write(0L); t.Write(0);
            }
            foreach (int left in new[] { 216_000, 216_000, 108_000, 0 })
            {
                w.Write(true); w.Write(left > 0 ? 2 : 0); w.Write(216_000); w.Write(left);
            }
            for (int i = 0; i < 9; i++) w.Write(false);
            w.Write(0L); w.Write(1);
            Nested(w, "MelvorBase:Land3", p =>
            {
                p.Write(true); p.Write(true);
                Nested(p, "MelvorBase:CowSheepEnclosureVII", e =>
                {
                    NoTimer(e); e.Write(1d); e.Write(3);
                    for (int i = 0; i < 3; i++)
                        Nested(e, "MelvorBase:Cow", a =>
                        {
                            a.Write(false); a.Write(1d); a.Write(1d); a.Write(1d);
                            a.Write(false); a.Write(0); a.Write("MelvorBase:CowAdult"); a.Write(0);
                            a.Write(600d); a.Write(0d);
                        });
                    e.Write(0); NoTimer(e); e.Write(0);
                });
            });
        });

        public void Load(int minute, int state, int corn = 10, int finds = 50, int seeds = 0, bool locked = false, int milk = 0)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var entities = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>();
            foreach (string skill in new[] { "Farming", "Ranching", "Mining", "Cooking" })
            {
                var parts = new Dictionary<string, byte[]> { ["Experience"] = BitConverter.GetBytes(ExperienceTable.XpForLevel(95)) };
                if (skill == "Farming") parts[FarmingReader.ComponentId] = Farming(state);
                if (skill == "Ranching") parts[RanchingReader.ComponentId] = Ranching();
                entities["MelvorBase:" + skill] = parts;
            }
            var bank = new Dictionary<string, int> { [Corn] = corn };
            if (seeds > 0) bank[CornSeed] = seeds;
            if (milk > 0) bank[Milk] = milk;
            File.WriteAllBytes(_path, FormatTests.SyntheticSave(version: 34, character: _id, timestamp: time,
                bankItems: bank, components: entities, locked: locked ? new HashSet<string> { CornSeed } : null,
                found: new Dictionary<string, double> { [Corn] = finds }));
            File.SetLastWriteTimeUtc(_path, time);
            _watch.Poll();
            Assert.Null(_watch.Error);
        }

        public WorldTrackDto Seen(int saves)
        {
            Assert.True(SpinWait.SpinUntil(() => View.Track().Saves == saves, TimeSpan.FromSeconds(15)));
            var t = View.Track();
            Assert.True(t.Tracking);
            return t;
        }

        public void Dispose()
        {
            _watch.Dispose();
            File.Delete(_path);
        }
    }

    [GameDataFact]
    public void Saved_plots_follow_a_growing_crop_then_a_manual_harvest_until_the_find_counter_advances()
    {
        using var saves = new SupplySaves();
        var w = saves.View;
        var result = Wait(w, w.Start(new("item", Item: Corn, Quantity: 7, FromScratch: true, Sources: Via(Corn, SavedSupplies.Plots))));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal("wait", result.Next!.Kind);
        Assert.Equal("Wait for Corn to grow", result.Next.What);
        Assert.Equal(.25, result.BestHours);
        Assert.Equal(.25, saves.Seen(0).WaitHours);

        saves.Load(15, FarmingPlotSave.Grown);
        var ready = saves.Seen(1);
        Assert.Equal(0, ready.Production!.Done);
        Assert.Equal(0, ready.PlanHours);
        Assert.Null(ready.WaitHours);
        Assert.NotEqual("complete", ready.Status);
        Assert.Equal("Harvest Corn on Allotment 1", ready.Next);
        var harvest = Assert.Single(ready.Passive!);
        Assert.Equal(("farming", 1, 1, 0d), (harvest.Skill, harvest.Batches, harvest.Manual, harvest.WaitHours));
        Assert.Equal(7, Assert.Single(harvest.Products).Quantity);

        // Seven found, all spent. The bank alone cannot prove this gain.
        saves.Load(16, FarmingPlotSave.Empty, finds: 57);
        var complete = saves.Seen(2);
        Assert.Equal("complete", complete.Status);
        Assert.Equal(7, complete.Production!.Done);
        Assert.Equal("done", complete.Next);
        Assert.Null(complete.Passive);
    }

    [GameDataFact]
    public void Saved_plots_track_an_immediate_harvest_and_stop_when_the_empty_plot_needs_seeds()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Grown);
        var w = saves.View;
        var req = new WorldPlanRequestDto("item", Item: Corn, Quantity: 17, Sources: Via(Corn, SavedSupplies.Plots));
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(0, result.BestHours);
        Assert.Equal("manual", result.Next!.Kind);
        Assert.Equal("Harvest Corn on Allotment 1", result.Next.What);
        Assert.Equal(result.Next.What, saves.Seen(0).Next);
        saves.Load(1, FarmingPlotSave.Empty, corn: 12, finds: 57);
        var missing = saves.Seen(1);
        Assert.Equal("off track", missing.Status);
        Assert.Contains("seeds", missing.Next);
        Assert.Null(missing.PlanHours);
        Assert.Null(missing.WaitHours);
        Assert.Equal(12, missing.Production!.Done);
        saves.Load(2, FarmingPlotSave.Empty, corn: 12, finds: 57, seeds: 3);
        var plant = saves.Seen(2);
        Assert.Equal("Plant Corn on Allotment 1", plant.Next);
        Assert.True(plant.PlanHours > 0);
        saves.Load(3, FarmingPlotSave.Empty, corn: 17, finds: 62);
        Assert.Equal("complete", saves.Seen(3).Status);
    }

    [GameDataFact]
    public void Saved_plots_respect_locked_seeds_and_explicit_exclusions()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Empty, seeds: 3, locked: true);
        var w = saves.View;
        var req = new WorldPlanRequestDto("item", Item: Corn, Quantity: 11,
            Sources: Via(Corn, SavedSupplies.Plots), ProtectLocked: true);
        var blocked = Wait(w, w.Start(req));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Equal(3, blocked.ReservedBank![CornSeed]);
        var allowed = Wait(w, w.Start(req with { ProtectLocked = false }));
        Assert.True(allowed.Reached && allowed.Tracking, allowed.OutOfReach);
        var cost = Assert.Single(Assert.Single(allowed.Passive!).Supplies);
        Assert.Equal(CornSeed, cost.Item.Id);
        Assert.Equal(3, cost.Quantity);
        Assert.False(Wait(w, w.Start(req with { ProtectLocked = false, Blacklist = [CornSeed] })).Reached);
        Assert.Equal(allowed.Next!.What, saves.Seen(0).Next);
    }

    [GameDataFact]
    public void Saved_pastures_wait_for_the_shared_production_tick_and_resume_on_the_next_bank_update()
    {
        using var saves = new SupplySaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("actions", "cooking", Rows: ["MelvorBase:Cheese"], Count: 1,
            Sources: Via(Milk, SavedSupplies.Pastures));
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal("wait", result.Next!.Kind);
        Assert.Equal(.5, result.Next.UntilHours);
        Assert.True(result.BestHours > .5);
        var pasture = Assert.Single(result.Passive!);
        Assert.Equal(("ranching", 1, 0, .5), (pasture.Skill, pasture.Batches, pasture.Manual, pasture.WaitHours));
        Assert.Contains(pasture.Products, p => p.Item.Id == Milk && p.Quantity >= 1);
        Assert.Equal(result.Next.What, saves.Seen(0).Next);
        saves.Load(30, FarmingPlotSave.Growing, milk: 4);
        var cook = saves.Seen(1);
        Assert.Contains("Cheese", cook.Next);
        Assert.Equal(result.BestHours!.Value - .5, cook.PlanHours!.Value, 8);
        Assert.Null(cook.WaitHours);
    }

    [GameDataFact]
    public void Saved_plots_and_pastures_use_the_same_elapsed_time_as_the_active_work()
    {
        using var saves = new SupplySaves();
        var w = saves.View;
        var mining = Wait(w, w.Start(new("actions", "mining", Rows: [Coal], Count: 3000)));
        Assert.True(mining.BestHours > .5, mining.OutOfReach);
        var result = Wait(w, w.Start(new("sequence",
            Sequence: [Work("mining", Coal, 3000), Have(Corn, 11), Have(Milk, 1)],
            Sources: new Dictionary<string, string> { [Corn] = SavedSupplies.Plots, [Milk] = SavedSupplies.Pastures })));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(mining.BestHours!.Value, result.BestHours!.Value, 8);
        Assert.Equal(mining.Next!.What, result.Next!.What);
        Assert.Equal(result.Next.What, saves.Seen(0).Next);
        var ranch = Assert.Single(result.Passive!, x => x.Skill == "ranching");
        Assert.Equal(1, ranch.GoalNumber);
        Assert.Equal(.5, ranch.FirstHours);
        var plot = Assert.Single(result.Passive!, x => x.Skill == "farming");
        Assert.Equal(2, plot.GoalNumber);
        Assert.Equal(1, plot.Manual);
        Assert.All(result.Passive!, x => Assert.Equal(0, x.WaitHours));
    }
}
