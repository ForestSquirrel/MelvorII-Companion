// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string Corn = "MelvorBase:Corn", CornSeed = "MelvorBase:CornSeed", Milk = "MelvorBase:Milk";
    private const string Allotment1 = "MelvorBase:Allotment1", Allotment2 = "MelvorBase:Allotment2", Allotment3 = "MelvorBase:Allotment3";
    private const string Fertiliser = "MelvorBase:Fertiliser", Watermelon = "MelvorBase:Watermelon";
    private const string FarmPotion = "MelvorBase:SuperFarmingPotionP2A";
    private const string RepairLog = "MelvorBase:MahoganyLog", RepairBar = "MelvorBase:RuniteBar";
    private sealed record AnimalState(double CowHours = 0, int Ready = 0, int Pets = 0, int? NextTick = 900,
        int Cows = 3, long Gold = 0, bool HerdMet = false, double Maintenance = 1, int Logs = 0, int Bars = 0, int Potions = 0,
        int Chickens = 0, double Hunger = 1, int Grain = 0);
    private sealed record MillState(int Wheat, int? Ticks, int Grain = 0);

    // Complete version-34 save components. Poll the same character at known instants so
    // both the reader and the tracker see the real timer, bank and find-counter formats.
    private sealed class SupplySaves : IDisposable
    {
        private readonly Guid _id = Guid.NewGuid();
        private readonly string _path = Path.GetTempFileName();
        private readonly SaveWatcher _watch;
        public WorldView View { get; }

        public SupplySaves(int state = FarmingPlotSave.Growing, int seeds = 0, bool locked = false, bool extraPlots = false,
            int cornGained = 0, int hidesGained = 0, AnimalState? animals = null, MillState? mill = null, int farmPotions = 0)
        {
            _watch = new SaveWatcher(() => _path);
            Load(0, state, seeds: seeds, locked: locked, extraPlots: extraPlots, cornGained: cornGained, hidesGained: hidesGained, animals: animals,
                mill: mill, farmPotions: farmPotions);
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

        private static byte[] Farming(int state, bool extraPlots, bool herbPlot) => Region(w =>
        {
            w.Write(false);
            w.Write(1000L);
            w.Write((extraPlots ? 3 : 1) + (herbPlot ? 1 : 0));
            if (herbPlot)
                Nested(w, "MelvorBase:Herb1", p =>
                {
                    for (int i = 0; i < 8; i++) p.Write(false);
                    p.Write(FarmingPlotSave.Empty);
                });
            Nested(w, Allotment1, p =>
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
            if (!extraPlots) return;
            Nested(w, Allotment2, p =>
            {
                for (int i = 0; i < 5; i++) p.Write(false);
                p.Write(true); p.Write(Watermelon);
                p.Write(true); p.Write(Fertiliser);
                p.Write(false); p.Write(FarmingPlotSave.Empty);
            });
            Nested(w, Allotment3, p =>
            {
                for (int i = 0; i < 5; i++) p.Write(false);
                p.Write(true); p.Write(Corn);
                p.Write(false); p.Write(false);
                p.Write(FarmingPlotSave.Grown); p.Write(Watermelon);
                p.Write(9); p.Write(Watermelon); p.Write(0);
            });
        });

        private static byte[] Ranching(AnimalState? animals) => Region(w =>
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
            const long tick = 4_294_967_296;
            w.Write(tick); w.Write(1);
            Nested(w, "MelvorBase:Land3", p =>
            {
                p.Write(true); p.Write(true);
                bool chickens = animals?.Chickens > 0;
                Nested(p, chickens ? "MelvorBase:ChickenCoopIV" : "MelvorBase:CowSheepEnclosureVII", e =>
                {
                    int count = chickens ? animals!.Chickens : animals?.Cows ?? 3;
                    NoTimer(e); e.Write(animals?.Maintenance ?? 1d); e.Write(count);
                    for (int i = 0; i < count; i++)
                        Nested(e, chickens ? "MelvorBase:Chicken" : "MelvorBase:Cow", a =>
                        {
                            a.Write(false); a.Write(animals?.Hunger ?? 1d); a.Write(animals?.Maintenance ?? 1d); a.Write(1d);
                            bool wants = i < animals?.Ready;
                            a.Write(wants); a.Write(0); a.Write(chickens ? "MelvorBase:ChickenAdult" : "MelvorBase:CowAdult"); a.Write(0);
                            a.Write(600d); a.Write(0d);
                            if (animals is not null) a.Write(wants ? 0d : 3d);
                        });
                    e.Write(0);
                    if (animals?.NextTick is { } left)
                    {
                        e.Write(false); e.Write(2); e.Write(3600); e.Write(tick + left); e.Write(0);
                    }
                    else NoTimer(e);
                    e.Write(0);
                });
            });
        });

        private static byte[] Tool(string slot, string item, int quantity) => Region(w =>
        {
            w.Write(1);
            Nested(w, slot, t => { t.Write(quantity); t.Write(true); t.Write(item); });
            w.Write(0);
        });

        public void Load(int minute, int state, int corn = 10, int finds = 50, int seeds = 0, bool locked = false, int milk = 0,
            bool extraPlots = false, int cornGained = 0, int hidesGained = 0, AnimalState? animals = null, MillState? mill = null,
            double? farmingXp = null, double? ranchXp = null, string? unlocked = null, int farmPotions = 0, bool herbPlot = false)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var entities = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>();
            foreach (string skill in new[] { "Farming", "Ranching", "Mining", "Cooking", "Woodcutting" })
            {
                double xp = (skill == "Farming" ? farmingXp : skill == "Ranching" ? ranchXp : null) ?? ExperienceTable.XpForLevel(95);
                var parts = new Dictionary<string, byte[]> { ["Experience"] = BitConverter.GetBytes(xp) };
                if (skill == "Farming" && unlocked is not null)
                    parts["Pets"] = Region(w =>
                    {
                        w.Write(1);
                        Nested(w, unlocked, t => { t.Write(true); t.Write(false); t.Write(false); });
                    });
                if (skill == "Farming") parts[FarmingReader.ComponentId] = Farming(state, extraPlots, herbPlot);
                if (skill == "Farming" && farmPotions > 0) parts["Toolbelt"] = Tool("MelvorBase:FarmingPotion", FarmPotion, farmPotions);
                if (skill == "Farming" && mill is not null) GrainMillTests.AddMill(parts, mill.Wheat, mill.Ticks);
                if (skill == "Ranching") parts[RanchingReader.ComponentId] = Ranching(animals);
                if (skill == "Ranching" && animals is not null)
                {
                    if (animals.Potions > 0)
                        parts["Toolbelt"] = Tool("MelvorBase:RanchingPotion", "MelvorBase:SuperRanchingPotionP2B", animals.Potions);
                    parts["Statistics"] = FormatTests.KeyedStatistics(RanchGoal.AliveStat,
                        new Dictionary<string, double> { ["MelvorBase:Cow"] = animals.CowHours });
                    parts[MasteryGuild.ComponentId] = Region(w =>
                    {
                        w.Write(false); w.Write(2);
                        Nested(w, "MelvorBase:RanchingTask205", t => { t.Write(false); t.Write(animals.HerdMet); });
                        Nested(w, "MelvorBase:RanchingTask135", t =>
                        {
                            t.Write(true);
                            Nested(t, "0", g => { g.Write((double)animals.Pets); g.Write(animals.Pets >= 10); });
                            t.Write(false);
                        });
                    });
                }
                if (skill == "Farming" && cornGained > 0)
                    parts["Statistics"] = FormatTests.KeyedStatistics("MelvorBase:FarmingItemGained",
                        new Dictionary<string, double> { [Corn] = cornGained });
                if (skill == "Ranching" && hidesGained > 0)
                    parts["Statistics"] = FormatTests.KeyedStatistics("MelvorBase:RanchingItemGained",
                        new Dictionary<string, double> { ["MelvorBase:Cowhide"] = hidesGained });
                entities["MelvorBase:" + skill] = parts;
            }
            var bank = new Dictionary<string, int> { [Corn] = corn };
            if (seeds > 0) bank[CornSeed] = seeds;
            if (milk > 0) bank[Milk] = milk;
            if (animals?.Logs > 0) bank[RepairLog] = animals.Logs;
            if (animals?.Bars > 0) bank[RepairBar] = animals.Bars;
            if (animals?.Grain > 0) bank[GrainMillTests.Grain] = animals.Grain;
            if (mill is not null)
            {
                bank[GrainMillTests.Grain] = mill.Grain;
                bank[GrainMillTests.Wheat] = 100;
            }
            if (extraPlots) bank[Fertiliser] = 1;
            File.WriteAllBytes(_path, FormatTests.SyntheticSave(version: 34, character: _id, timestamp: time,
                wallet: animals is null ? null : new Dictionary<string, long> { [UnitCosts.Gold] = animals.Gold },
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
    public void The_running_mill_tracks_remaining_batches_and_recovers_only_after_a_saved_restart()
    {
        const string item = GrainMillTests.Grain;
        using var saves = new SupplySaves(mill: new(21, 7200));
        var w = saves.View;
        var source = Assert.Single(w.ItemSources(item), s => s.Kind == "mill");
        Assert.True(source.Available);
        Assert.Contains("40", source.Name);
        Assert.False(Assert.Single(w.ItemSources("MelvorBase:Sugar"), s => s.Kind == "mill").Available);
        var req = new WorldPlanRequestDto("item", Item: item, Quantity: 21, Sources: Via(item, SavedSupplies.Mill));
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(7.0 / 60, result.BestHours!.Value, 9);
        var mill = Assert.Single(result.Passive!);
        Assert.True(mill.GrainMill);
        Assert.Equal(("farming", 2, 0), (mill.Skill, mill.Batches, mill.Manual));
        Assert.Equal(2.0 / 60, mill.FirstHours!.Value, 9);
        Assert.Equal(7.0 / 60, mill.WaitHours, 9);
        Assert.Equal(40, Assert.Single(mill.Products).Quantity);
        Assert.Equal(20, Assert.Single(mill.Supplies).Quantity);
        Assert.Contains("Grain Mill", saves.Seen(0).Next);
        var shortfall = Wait(w, w.Start(req with { Quantity = 41 }));
        Assert.False(shortfall.Reached || shortfall.Tracking);
        Assert.Contains("9 × Wheat", shortfall.OutOfReach);
        saves.Load(2, FarmingPlotSave.Growing, mill: new(11, 18000, 20));
        var next = saves.Seen(1);
        Assert.Equal(5.0 / 60, next.WaitHours!.Value, 9);
        Assert.Equal(1, Assert.Single(next.Passive!).Batches);
        saves.Load(3, FarmingPlotSave.Growing, mill: new(11, null, 20));
        var stopped = saves.Seen(2);
        Assert.Equal("off track", stopped.Status);
        Assert.Contains("Grain Mill", stopped.Next);
        Assert.False(Assert.Single(w.ItemSources(item), s => s.Kind == "mill").Available);
        saves.Load(4, FarmingPlotSave.Growing, mill: new(11, 18000, 20));
        Assert.Equal(5.0 / 60, saves.Seen(3).WaitHours!.Value, 9);
        saves.Load(9, FarmingPlotSave.Growing, mill: new(1, null, 40));
        Assert.Equal("complete", saves.Seen(4).Status);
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

    private static WorldPlanRequestDto ChooseCorn(string[] plots, string? compost = null) =>
        new("item", Item: Corn, Quantity: 11, Sources: Via(Corn, SavedSupplies.ChosenPlots),
            Farming: new Dictionary<string, WorldFarmChoiceDto> { [Corn] = new(plots, compost) });

    [GameDataFact]
    public void Chosen_plots_offer_compatible_slots_and_do_not_spend_or_replace_an_unselected_crop()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Grown, seeds: 3, extraPlots: true);
        var w = saves.View;
        var source = Assert.Single(w.ItemSources(Corn), s => s.Key == SavedSupplies.ChosenPlots);
        Assert.True(source.Available, source.Reason);
        var menu = source.Farm!;
        Assert.Equal(Corn, menu.Recipe);
        Assert.Equal(3, menu.Plots.Count);
        Assert.Equal([Allotment1, Allotment2], menu.Plots.Where(p => p.Available).Select(p => p.Id));
        var taken = Assert.Single(menu.Plots, p => !p.Available);
        Assert.Equal(Allotment3, taken.Id);
        Assert.Contains("Watermelon", taken.State);
        Assert.Contains(menu.Composts, c => c.Item.Id == Fertiliser && c.Quantity == 1);
        Assert.DoesNotContain(w.ItemSources("MelvorBase:NormalLog"), s => s.Kind == "farm");

        // The first field already has enough Corn. An explicit order on the
        // second still needs the entire planting cycle and its own materials.
        var request = ChooseCorn([Allotment2], Fertiliser);
        var result = Wait(w, w.Start(request));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal("Plant Corn on Allotment 2 with Fertiliser", result.Next!.What);
        Assert.Equal(result.Next.What, saves.Seen(0).Next);
        Assert.True(result.BestHours > 0);
        Assert.Equal("Farming · Allotment 2 · Fertiliser", result.Sources![Corn].Name);
        var report = Assert.Single(result.Passive!);
        Assert.True(report.ChosenPlots);
        Assert.Equal((1, 2), (report.Batches, report.Manual));
        Assert.Equal(result.BestHours, report.WaitHours);
        Assert.Equal(result.BestHours, report.FirstHours);
        Assert.Contains(report.Supplies, s => s.Item.Id == Fertiliser && s.Quantity == 1);
        Assert.Contains(report.Supplies, s => s.Item.Id == CornSeed && s.Quantity == 3);
        Assert.All(result.Stretches.Where(s => s.Kind == "manual"), s => Assert.Contains("Allotment 2", s.Name));

        var blocked = Wait(w, w.Start(ChooseCorn([Allotment3])));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.False(blocked.Sources![Corn].Available);
        Assert.Contains("chosen plots", blocked.OutOfReach);
        Assert.Equal(result.Next.What, saves.Seen(0).Next);
        var ready = Wait(w, w.Start(ChooseCorn([Allotment1, Allotment2])));
        Assert.Equal(0, ready.BestHours);
        Assert.Equal("Harvest Corn on Allotment 1", ready.Next!.What);
        Assert.Empty(Assert.Single(ready.Passive!).Supplies);
    }

    [GameDataFact]
    public void Chosen_plots_require_selected_compost_unless_already_applied_and_follow_stock_rules()
    {
        using var saves = new SupplySaves(seeds: 3, extraPlots: true);
        var w = saves.View;
        var reserve = new Dictionary<string, long> { [Fertiliser] = 1 };
        var chosen = ChooseCorn([Allotment2], Fertiliser);
        foreach (var req in new[] { chosen with { Keep = reserve }, chosen with { Blacklist = [Fertiliser] },
            chosen with { FromScratch = true }, ChooseCorn([Allotment2], "MelvorBase:SuperCompost") })
        {
            var blocked = Wait(w, w.Start(req));
            Assert.False(blocked.Reached || blocked.Tracking);
            Assert.Contains("compost", blocked.OutOfReach);
        }
        foreach (var req in new[] { ChooseCorn([Allotment2], PlotChoice.None), ChooseCorn([Allotment2]) with { Keep = reserve } })
        {
            var result = Wait(w, w.Start(req));
            Assert.True(result.Reached, result.OutOfReach);
            Assert.Equal("Plant Corn on Allotment 2", result.Next!.What);
            Assert.DoesNotContain(Assert.Single(result.Passive!).Supplies, x => x.Item.Id == Fertiliser);
        }
        var saved = Wait(w, w.Start(ChooseCorn([Allotment2])));
        Assert.Contains("with Fertiliser", saved.Next!.What);
        var free = Wait(w, w.Start(chosen with { Keep = reserve, Whitelist = [Fertiliser] }));
        Assert.True(free.Reached);
        Assert.Equal(saved.Next.What, free.Next!.What);
        Assert.DoesNotContain(Assert.Single(free.Passive!).Supplies, x => x.Item.Id == Fertiliser);
    }

    [GameDataFact]
    public void Chosen_plots_validate_every_order_before_replacing_following()
    {
        using var saves = new SupplySaves(seeds: 3, extraPlots: true);
        var w = saves.View;
        var req = ChooseCorn([Allotment2]);
        Assert.True(Wait(w, w.Start(req)).Tracking);
        var original = saves.Seen(0);
        foreach (var bad in new[]
        {
            req with { Farming = null }, req with { Sources = null }, req with { Sources = Via(Corn, SavedSupplies.Plots) },
            ChooseCorn([]), ChooseCorn([Allotment2, Allotment2]), ChooseCorn(["MelvorBase:Allotment4"]),
            ChooseCorn(["MelvorBase:Orchard1"]), ChooseCorn([Allotment1], CornSeed),
            req with
            {
                Sources = new Dictionary<string, string> { [Corn] = SavedSupplies.ChosenPlots, [Watermelon] = SavedSupplies.ChosenPlots },
                Farming = new Dictionary<string, WorldFarmChoiceDto> { [Corn] = new([Allotment2]), [Watermelon] = new([Allotment2]) },
            },
        })
            Assert.Throws<InvalidOperationException>(() => w.Start(bad));
        Assert.Equal(original, w.Track());
    }

    [GameDataFact]
    public void Chosen_plots_stay_with_the_list_and_recheck_the_current_plot_on_each_save()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Empty, extraPlots: true);
        var w = saves.View;
        string[] fields = [Allotment1];
        var req = ChooseCorn(fields);
        var list = new WorldPlanRequestDto("sequence", Sequence: [Have(Corn, 10), Have(Corn, 11)],
            Sources: req.Sources, Farming: req.Farming, Whitelist: [CornSeed]);
        var result = Wait(w, w.Start(list));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(2, Assert.Single(result.Passive!).GoalNumber);
        Assert.Equal("Plant Corn on Allotment 1", result.Next!.What);
        fields[0] = Allotment2;
        saves.Load(1, FarmingPlotSave.Growing, extraPlots: true);
        var growing = saves.Seen(1);
        Assert.Equal(.25, growing.WaitHours);
        Assert.Equal(2, growing.Sequence!.Position);
        saves.Load(16, FarmingPlotSave.Grown, extraPlots: true);
        Assert.Equal("Harvest Corn on Allotment 1", saves.Seen(2).Next);
        saves.Load(17, FarmingPlotSave.Empty, corn: 17, finds: 57, extraPlots: true);
        Assert.Equal("complete", saves.Seen(3).Status);
    }

    [GameDataFact]
    public void Planting_supplies_follow_the_shopping_shortfall_until_the_plot_is_planted()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Empty, seeds: 2);
        var w = saves.View;
        var source = Assert.Single(w.ItemSources(Corn), s => s.Key == SavedSupplies.Plots);
        var seed = Assert.Single(source.Planting!);
        Assert.Equal(CornSeed, seed.Item.Id);
        Assert.Equal(3, seed.Quantity);
        var req = new WorldPlanRequestDto("item", Item: Corn, Quantity: 11,
            Keep: new Dictionary<string, long> { [CornSeed] = 2 },
            Sources: new Dictionary<string, string> { [Corn] = SavedSupplies.Plots, [CornSeed] = Planner.BuySource });
        Assert.False(Wait(w, w.Start(req)).Reached);
        var plan = Wait(w, w.Start(req with { GatherPlanting = true }));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(2, plan.ReservedBank![CornSeed]);
        Assert.Equal("get", plan.Next!.Kind);
        Assert.Equal(3, Assert.Single(plan.Shopping!).Quantity);
        Assert.Equal(3, Assert.Single(Assert.Single(plan.Passive!).Supplies).Quantity);
        Assert.Equal(plan.Next.What, saves.Seen(0).Next);
        Assert.Equal(3, Assert.Single(saves.Seen(0).Shopping!).Quantity);
        saves.Load(1, FarmingPlotSave.Empty, seeds: 4);
        var partial = saves.Seen(1);
        Assert.Equal(1, Assert.Single(partial.Shopping!).Quantity);
        Assert.Equal(2, partial.ReservedBank![CornSeed]);
        saves.Load(2, FarmingPlotSave.Empty, seeds: 5);
        var ready = saves.Seen(2);
        Assert.Null(ready.Shopping);
        Assert.Equal("Plant Corn on Allotment 1", ready.Next);
        saves.Load(3, FarmingPlotSave.Growing, seeds: 2);
        var planted = saves.Seen(3);
        Assert.Null(planted.Shopping);
        Assert.Equal(.25, planted.WaitHours);
        Assert.Empty(Assert.Single(planted.Passive!).Supplies);
        saves.Load(18, FarmingPlotSave.Grown, seeds: 2);
        Assert.Equal("Harvest Corn on Allotment 1", saves.Seen(4).Next);
        saves.Load(19, FarmingPlotSave.Empty, corn: 17, finds: 57, seeds: 2);
        var complete = saves.Seen(5);
        Assert.Equal("complete", complete.Status);
        Assert.Null(complete.Shopping);
        Assert.Equal(2, complete.ReservedBank![CornSeed]);
    }

    [GameDataFact]
    public void Planting_supplies_keep_protected_and_excluded_stock_separate_across_a_list()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Empty, seeds: 3, locked: true, extraPlots: true);
        var w = saves.View;
        var chosen = ChooseCorn([Allotment2], Fertiliser);
        var req = new WorldPlanRequestDto("sequence", GatherPlanting: true, ProtectLocked: true,
            Sequence: [Have(Corn, 10), Have(Corn, 11), Have(Corn, 12)], Farming: chosen.Farming,
            Keep: new Dictionary<string, long> { [Fertiliser] = 1 },
            Sources: new Dictionary<string, string> { [Corn] = SavedSupplies.ChosenPlots,
                [CornSeed] = Planner.BuySource, [Fertiliser] = Planner.BuySource });
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(3, result.ReservedBank![CornSeed]);
        Assert.Equal(1, result.ReservedBank[Fertiliser]);
        var receipt = result.Shopping!.ToDictionary(i => i.Item.Id, i => i.Quantity);
        Assert.Equal(2, receipt.Count);
        Assert.Equal(3, receipt[CornSeed]);
        Assert.Equal(1, receipt[Fertiliser]);
        Assert.Equal(2, Assert.Single(result.Passive!).GoalNumber);
        Assert.Null(result.Parts![2].Shopping);
        Assert.Equal(2, saves.Seen(0).Sequence!.Position);
        Assert.Equal(2, saves.Seen(0).Shopping!.Count);
        var blocked = Wait(w, w.Start(chosen with { GatherPlanting = true, Sources = req.Sources, Blacklist = [CornSeed] }));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Contains("Corn Seed (excluded)", blocked.OutOfReach);
        Assert.Null(blocked.Shopping);
        Assert.Equal(2, saves.Seen(0).Sequence!.Position);
    }

    [GameDataFact]
    public void Farming_Guild_production_follows_the_skill_statistic_even_after_the_player_spends_the_crop()
    {
        using var saves = new SupplySaves(cornGained: 394);
        var w = saves.View;
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:FarmingTask22");
        var chosen = Assert.Single(w.SkillTasks(), t => t.Id == req.TaskId);
        Assert.Equal((Corn, 394d, 400d), (chosen.PassiveItem!.Id, chosen.Progress, chosen.Max));
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(chosen, result.Production!.Guild);
        Assert.Equal(.25, result.BestHours);
        Assert.Equal(SavedSupplies.ChosenPlots, result.Sources![Corn].Key);
        Assert.Equal("Wait for Corn to grow", result.Next!.What);
        Assert.True(Assert.Single(result.Passive!).TaskProgress >= 6);
        Assert.Equal(394, saves.Seen(0).Production!.Done);

        saves.Load(15, FarmingPlotSave.Grown, corn: 500, finds: 650, cornGained: 394);
        var ready = saves.Seen(1);
        Assert.Equal(394, ready.Production!.Done);
        Assert.Equal(7, Assert.Single(ready.Passive!).TaskProgress);
        Assert.Equal("Harvest Corn on Allotment 1", ready.Next);
        Assert.NotEqual("complete", ready.Status);
        Assert.Equal(0, ready.PlanHours);
        saves.Load(16, FarmingPlotSave.Empty, corn: 1, finds: 657, cornGained: 401);
        var done = saves.Seen(2);
        Assert.Equal("complete", done.Status);
        Assert.Equal(400, done.Production!.Done);
        Assert.Null(done.Passive);
        Assert.DoesNotContain(w.SkillTasks(), t => t.Id == req.TaskId);
        var again = Wait(w, w.Start(req));
        Assert.True(again.Reached);
        Assert.False(again.Tracking);
        Assert.Equal(done, w.Track());
    }

    [GameDataFact]
    public void Passive_Guild_setup_pins_the_producer_but_keeps_choices_for_supplies_and_blocks_conflicts()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Empty, extraPlots: true, cornGained: 399);
        var w = saves.View;
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:FarmingTask22",
            Sources: Via(CornSeed, Planner.BuySource), GatherPlanting: true);
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(CornSeed, Assert.Single(result.Shopping!).Item.Id);
        Assert.Equal(SavedSupplies.ChosenPlots, result.Sources![Corn].Key);
        Assert.DoesNotContain("Allotment 3", result.Sources[Corn].Name);
        var harvest = Assert.Single(result.Stretches, s => s.Production?.TaskProgress > 0);
        Assert.True(harvest.Production!.Main);
        Assert.Equal(Assert.Single(result.Passive!).TaskProgress, harvest.Production.TaskProgress);

        var route = ChooseCorn([Allotment2], PlotChoice.None);
        var explicitPlan = Wait(w, w.Start(req with
        {
            Sources = new Dictionary<string, string>(req.Sources!) { [Corn] = SavedSupplies.ChosenPlots },
            Farming = route.Farming,
        }));
        Assert.True(explicitPlan.Tracking);
        Assert.Contains("Allotment 2", explicitPlan.Sources![Corn].Name);
        Assert.DoesNotContain("Allotment 1", explicitPlan.Sources[Corn].Name);
        var before = saves.Seen(0);
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sources = Via(Corn, Planner.BuySource) }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Farming = route.Farming }));
        var noSeeds = Wait(w, w.Start(req with { Blacklist = [CornSeed] }));
        Assert.False(noSeeds.Tracking);
        Assert.Contains("excluded", noSeeds.OutOfReach);
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void Ranching_Guild_production_waits_for_a_pasture_tick_and_requires_the_saved_gain()
    {
        using var saves = new SupplySaves(hidesGained: 399);
        var w = saves.View;
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:RanchingTask90");
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(.5, result.BestHours);
        var item = result.Production!.Guild!.PassiveItem!.Id;
        Assert.Equal("MelvorBase:Cowhide", item);
        Assert.Equal(SavedSupplies.Pastures, result.Sources![item].Key);
        var tick = Assert.Single(result.Passive!);
        Assert.Equal(1, tick.Batches);
        Assert.Equal(tick.Products.Single(p => p.Item.Id == item).Quantity, tick.TaskProgress);
        Assert.Equal(399, saves.Seen(0).Production!.Done);
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sources = Via(item, Planner.BuySource) }));
        saves.Load(30, FarmingPlotSave.Grown, hidesGained: 402);
        var done = saves.Seen(1);
        Assert.Equal("complete", done.Status);
        Assert.Equal(400, done.Production!.Done);
    }

    [GameDataFact]
    public void Animal_hours_follow_the_saved_species_total_and_the_phase_of_the_queued_timer()
    {
        using var saves = new SupplySaves(animals: new(CowHours: 84.92));
        var w = saves.View;
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:RanchingTask147");
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal("animal hours", plan.Production!.Guild!.Unit);
        Assert.Equal("MelvorBase:Cow", plan.Production.Guild.Animal!.Id);
        Assert.Equal("wait", plan.Next!.Kind);
        Assert.Equal(75, plan.BestHours!.Value * 3600, 7);
        Assert.Equal(plan.BestHours, saves.Seen(0).WaitHours);
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sources = Via(Milk, Planner.BuySource) }));
        saves.Load(2, FarmingPlotSave.Grown, animals: new(CowHours: 84.97, NextTick: 600));
        var later = saves.Seen(1);
        Assert.Equal(84.97, later.Production!.Done);
        Assert.Equal(10, later.PlanHours!.Value * 3600, 7);
        saves.Load(3, FarmingPlotSave.Grown, animals: new(CowHours: 84.97, NextTick: null));
        var paused = saves.Seen(2);
        Assert.Null(paused.PlanHours);
        Assert.Contains("active enclosure", paused.Next);
        saves.Load(4, FarmingPlotSave.Grown, animals: new(CowHours: 85.02));
        var done = saves.Seen(3);
        Assert.Equal("complete", done.Status);
        Assert.Equal(85, done.Production!.Done);
    }

    [GameDataFact]
    public void Petting_steps_only_count_requests_and_Following_waits_for_the_saved_counter()
    {
        using var saves = new SupplySaves(animals: new(Ready: 2, Pets: 7));
        var w = saves.View;
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:RanchingTask135");
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal("animals petted", plan.Production!.Guild!.Unit);
        Assert.Equal("manual", plan.Next!.Kind);
        Assert.Equal(135, plan.BestHours!.Value * 3600, 7);
        Assert.Equal(["manual", "wait", "manual"], plan.Stretches.Select(step => step.Kind));
        Assert.Equal(2, plan.Stretches[0].Production!.TaskProgress);
        Assert.Equal(1, plan.Stretches[2].Production!.TaskProgress);
        Assert.Equal(3, Assert.Single(plan.Passive!).TaskProgress);
        Assert.Equal(plan.Next.What, saves.Seen(0).Next);
        saves.Load(1, FarmingPlotSave.Grown, animals: new(Pets: 9, NextTick: 300));
        var waiting = saves.Seen(1);
        Assert.Equal(125, waiting.WaitHours!.Value * 3600, 7);
        Assert.Equal(1, Assert.Single(waiting.Passive!).TaskProgress);
        saves.Load(4, FarmingPlotSave.Grown, animals: new(Ready: 1, Pets: 9));
        var ready = saves.Seen(2);
        Assert.Equal(9, ready.Production!.Done);
        Assert.Equal(0, ready.PlanHours);
        Assert.Contains("Pet one", ready.Next);
        saves.Load(5, FarmingPlotSave.Grown, animals: new(Pets: 10));
        Assert.Equal("complete", saves.Seen(3).Status);
    }

    [GameDataFact]
    public void Herd_purchases_reprice_after_each_save_and_only_the_Guild_trigger_completes_the_task()
    {
        using var saves = new SupplySaves(animals: new(Cows: 3, Gold: 144000));
        var w = saves.View;
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:RanchingTask205");
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(0, plan.BestHours);
        Assert.Equal(9, plan.Production!.Guild!.HerdSize);
        Assert.Equal(3, plan.Production.Guild.LargestHerd);
        Assert.Equal(0, plan.Production.Done);
        Assert.Equal("manual", plan.Next!.Kind);
        Assert.Equal("Buy 6 × Cow on Land 3", plan.Next.What);
        var step = Assert.Single(plan.Stretches);
        Assert.Equal(144000, Assert.Single(step.Production!.Supplies).Quantity);
        var herd = Assert.Single(plan.Passive!);
        Assert.Equal(1, herd.TaskProgress);
        Assert.Equal(144000, Assert.Single(herd.Supplies).Quantity);
        Assert.Equal(144000, plan.Gold!.Spent);
        Assert.Equal(0, plan.Gold.End);
        Assert.Equal(0, plan.Gold.Earned);
        Assert.Equal(plan.Gold, w.Track().Gold);
        Assert.Equal("ready to set up", saves.Seen(0).Status);
        saves.Load(1, FarmingPlotSave.Grown, animals: new(Cows: 5, Gold: 95999));
        var shortfall = saves.Seen(1);
        Assert.Equal("check the herd", shortfall.Status);
        Assert.Equal(5, shortfall.Production!.Guild!.LargestHerd);
        Assert.Null(shortfall.PlanHours);
        Assert.Contains("Get 1 more GP", shortfall.Next);
        var blocked = Wait(w, w.Start(req));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Equal(shortfall, w.Track());
        saves.Load(2, FarmingPlotSave.Grown, animals: new(Cows: 8, Gold: 24000));
        Assert.Equal("Buy 1 × Cow on Land 3", saves.Seen(2).Next);
        Assert.Equal(24000, w.Track().Gold!.Spent);
        Assert.Equal(plan.Gold.GpPerHour, w.Track().Gold!.GpPerHour);
        saves.Load(3, FarmingPlotSave.Grown, animals: new(Cows: 9));
        Assert.Contains("flag is still unset", saves.Seen(3).Next);
        Assert.Equal(9, w.Track().Production!.Guild!.LargestHerd);
        Assert.Equal(0, w.Track().Production!.Done);
        saves.Load(4, FarmingPlotSave.Grown, animals: new(Cows: 2, HerdMet: true));
        Assert.Equal("complete", saves.Seen(4).Status);
        Assert.Equal(2, w.Track().Production!.Guild!.LargestHerd);
        Assert.Equal(1, w.Track().Production!.Done);
        Assert.False(Wait(w, w.Start(req)).Tracking);
    }

    [GameDataFact]
    public void Passive_training_follows_the_mill_then_a_manual_harvest_until_the_saved_level_changes()
    {
        using var saves = new SupplySaves();
        double target = ExperienceTable.XpForLevel(80);
        saves.Load(1, FarmingPlotSave.Growing, mill: new(20, 3600), farmingXp: target - 4);
        var w = saves.View;
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:FarmingTask4", ProtectLocked: true);
        var r = Wait(w, w.Start(req));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal("wait", r.Next!.Kind);
        var xp = r.Production!.PassiveXp!;
        Assert.Equal(79, r.Production.Done);
        Assert.Equal((target - 4, target, 80), (xp.From, xp.Target, xp.Level));
        Assert.Equal(target + 2, xp.To, 6);
        Assert.Null(xp.PetChance);
        Assert.False(xp.Truncated);
        Assert.Equal(.1, xp.Hours, 9);
        var mill = Assert.Single(r.Passive!);
        Assert.True(mill.GrainMill);
        Assert.Equal(2, mill.Batches);
        Assert.Equal(6, mill.Xp);
        Assert.Equal(r.BestHours, mill.WaitHours);
        Assert.Equal(r.BestHours, saves.Seen(0).WaitHours);
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sources = Via(Corn, Planner.BuySource) }));
        saves.Load(2, FarmingPlotSave.Growing, mill: new(10, 18000, 20), farmingXp: target - 1);
        var waiting = saves.Seen(1);
        Assert.Equal(5d / 60, waiting.PlanHours!.Value, 9);
        Assert.Equal(target - 1, waiting.Production!.PassiveXp!.From);
        saves.Load(3, FarmingPlotSave.Grown, farmingXp: target - 1);
        var harvest = saves.Seen(2);
        Assert.Equal(0, harvest.PlanHours);
        Assert.Contains("Harvest Corn", harvest.Next);
        Assert.Equal(79, harvest.Production!.Done);
        Assert.Equal(1, Assert.Single(harvest.Passive!).Manual);
        saves.Load(4, FarmingPlotSave.Empty, farmingXp: target + 500);
        var done = saves.Seen(3);
        Assert.Equal("complete", done.Status);
        Assert.Equal(80, done.Production!.Done);
        Assert.Null(done.Production.PassiveXp);
    }

    [GameDataFact]
    public void Passive_training_keeps_the_previous_plan_when_a_pet_forecast_runs_out_of_seeds()
    {
        using var saves = new SupplySaves();
        var w = saves.View;
        double target = ExperienceTable.XpForLevel(80);
        saves.Load(1, FarmingPlotSave.Grown, seeds: 3, locked: true, farmingXp: target - 1);
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:FarmingTask4", ProtectLocked: true);
        Assert.True(Wait(w, w.Start(req)).Tracking);
        var before = saves.Seen(0);
        const string billy = "MelvorBase:Billy";
        var pet = req with { TaskId = "MelvorBase:FarmingPetTask1", Luck = "Optimistic" };
        var r = Wait(w, w.Start(pet));
        Assert.False(r.Reached || r.Tracking);
        Assert.Null(r.BestHours);
        Assert.Equal("manual", r.Next!.Kind);
        var xp = r.Production!.PassiveXp!;
        Assert.Equal(billy, r.Production.Guild!.Pet!.Id);
        Assert.Equal(.5, r.Production.Pet!.Chance);
        Assert.Equal(xp.From + Math.Ceiling(13_034_431 * Math.Log(2)), xp.Target);
        Assert.True(xp.To > xp.From);
        Assert.Equal(1 - Math.Exp(-(xp.To - xp.From) / 13_034_431), xp.PetChance!.Value, 13);
        Assert.Equal(0, xp.Hours);
        var missing = Assert.Single(r.StockTargets!);
        Assert.Equal((CornSeed, 6d), (missing.Item.Id, missing.Quantity));
        Assert.Equal(before, w.Track());
        var available = Wait(w, w.Start(pet with { ProtectLocked = false }));
        Assert.True(available.Production!.PassiveXp!.To > xp.To);
        Assert.Equal(2, Assert.Single(available.Passive!).Batches);
        Assert.Equal(before, w.Track());
        saves.Load(2, FarmingPlotSave.Empty, farmingXp: target + 1, unlocked: billy);
        Assert.Equal("complete", saves.Seen(1).Status);
        var done = Wait(w, w.Start(pet));
        Assert.True(done.Reached);
        Assert.False(done.Tracking);
        Assert.Equal(1, done.Production!.Done);
        Assert.Null(done.Production.PassiveXp);
    }

    [GameDataFact]
    public void Passive_training_uses_the_first_pet_request_and_replans_to_the_hourly_Ranching_tick()
    {
        using var saves = new SupplySaves();
        var w = saves.View;
        double target = ExperienceTable.XpForLevel(80);
        saves.Load(1, FarmingPlotSave.Growing, animals: new(Ready: 1), ranchXp: target - 9);
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:RanchingTask4");
        var r = Wait(w, w.Start(req));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal(0, r.BestHours);
        Assert.Equal("manual", r.Next!.Kind);
        Assert.Contains("Pet one", r.Next.What);
        Assert.Equal(target + 1, r.Production!.PassiveXp!.To);
        Assert.Equal(10, Assert.Single(r.Passive!).Xp);
        Assert.Equal(79, saves.Seen(0).Production!.Done);
        saves.Load(2, FarmingPlotSave.Empty, animals: new(NextTick: null), ranchXp: target - 5);
        var waiting = saves.Seen(1);
        Assert.Equal(.5, waiting.WaitHours);
        Assert.Equal(1, Assert.Single(waiting.Passive!).Batches);
        Assert.Equal(target - 5, waiting.Production!.PassiveXp!.From);
        Assert.True(waiting.Production.PassiveXp.To >= target);
        saves.Load(32, FarmingPlotSave.Empty, animals: new(), ranchXp: target + 4);
        var done = saves.Seen(2);
        Assert.Equal("complete", done.Status);
        Assert.Equal(80, done.Production!.Done);
    }

    [GameDataFact]
    public void Pasture_repairs_use_the_current_tier_for_every_item_and_currency()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tiers = TestEnv.Data.OfType("RanchingEnclosure").ToList();
        Assert.Equal(53, tiers.Count);
        foreach (var tier in tiers)
        {
            var land = new RanchingLandSave("MelvorBase:Land3", true, tier.Id, .5, [], [], []);
            var quote = WorldHerd.Repair(lk, land)!;
            Assert.Contains(lk.NameOf("RanchingEnclosure", tier.Id), quote.Label);
            Assert.Contains("Land 3", quote.Label);
            void Check(string kind, IReadOnlyDictionary<string, double> costs)
            {
                var lines = tier.Json.GetProperty("Costs").GetProperty(kind == "Item" ? "Items" : "Currencies");
                Assert.Equal(lines.GetArrayLength(), costs.Count);
                foreach (var line in lines.EnumerateArray())
                {
                    long thousands = line.GetProperty("Quantity").GetInt64() / 1000;
                    Assert.Equal(Math.Max(1L, thousands * 50), costs[line.GetProperty(kind).GetString()!]);
                }
            }
            Check("Item", quote.Items);
            Check("Currency", quote.Currencies);
            Assert.Null(WorldHerd.Repair(lk, land with { Maintenance = 1 }));
            Assert.Null(WorldHerd.Repair(lk, land with { Purchased = false }));
            Assert.Null(WorldHerd.Repair(lk, land with { Enclosure = null }));
        }
    }

    [GameDataFact]
    public void Pasture_repairs_offer_missing_materials_and_recheck_the_price_on_every_save()
    {
        using var saves = new SupplySaves(animals: new(Maintenance: 0, Logs: 100, Bars: 1));
        var w = saves.View;
        var req = new WorldPlanRequestDto("item", Item: Milk, Quantity: 1, Sources: Via(Milk, SavedSupplies.Pastures));
        var off = Wait(w, w.Start(req));
        Assert.False(off.Reached || off.Tracking);
        Assert.Null(off.StockTargets);
        req = req with { RepairPastures = true };
        var first = Wait(w, w.Start(req));
        Assert.True(first.Reached && first.Tracking, first.OutOfReach);
        Assert.Equal(.5, first.BestHours);
        Assert.Equal("manual", first.Next!.Kind);
        Assert.Contains("Repair", first.Next.What);
        Assert.Contains("Land 3", first.Next.What);
        Assert.Equal(["manual", "wait"], first.Stretches.Select(s => s.Kind));
        var costs = first.Stretches[0].Production!.Supplies.ToDictionary(c => c.Item.Id, c => c.Quantity);
        Assert.Equal(100, costs[RepairLog]);
        Assert.Equal(1, costs[RepairBar]);
        Assert.Equal(1, Assert.Single(first.Passive!).Manual);
        var before = saves.Seen(0);
        Assert.Equal(first.Next.What, before.Next);
        var reserved = Wait(w, w.Start(req with { Keep = new Dictionary<string, long> { [RepairLog] = 5 } }));
        Assert.False(reserved.Reached || reserved.Tracking);
        Assert.Contains("5 × Mahogany", reserved.OutOfReach);
        var missing = Assert.Single(reserved.StockTargets!);
        Assert.Equal((RepairLog, 105d), (missing.Item.Id, missing.Quantity));
        var excluded = Wait(w, w.Start(req with { Blacklist = [RepairBar] }));
        Assert.False(excluded.Reached || excluded.Tracking);
        Assert.Contains("excluded", excluded.OutOfReach);
        Assert.Null(excluded.StockTargets);
        // A separate stock goal cannot fund a rerun which sets that stock aside again.
        var scratch = Wait(w, w.Start(req with { FromScratch = true }));
        Assert.False(scratch.Reached || scratch.Tracking);
        Assert.Contains("Start from scratch", scratch.OutOfReach);
        Assert.Null(scratch.StockTargets);
        Assert.Equal(before, w.Track());
        saves.Load(1, FarmingPlotSave.Empty, animals: new(Maintenance: 0, Logs: 62, Bars: 1));
        var shortfall = saves.Seen(1);
        Assert.Null(shortfall.PlanHours);
        Assert.Contains("38 × Mahogany", shortfall.Next);
        saves.Load(2, FarmingPlotSave.Empty, animals: new(Maintenance: .5, Logs: 62, Bars: 1));
        var affordable = saves.Seen(2);
        Assert.Equal(first.Next.What, affordable.Next);
        Assert.Contains(Assert.Single(affordable.Passive!).Supplies, a => a.Item.Id == RepairLog && a.Quantity == 50);
        saves.Load(3, FarmingPlotSave.Empty, animals: new(Maintenance: 1, Logs: 12));
        var waiting = saves.Seen(3);
        Assert.Equal(.5, waiting.WaitHours);
        Assert.Equal(0, Assert.Single(waiting.Passive!).Manual);
        saves.Load(33, FarmingPlotSave.Empty, animals: new(Maintenance: .99, Logs: 12), milk: 5);
        Assert.Equal("complete", saves.Seen(4).Status);
    }

    [GameDataFact]
    public void Pasture_repairs_apply_to_Ranching_levels_Guild_products_and_supplies_in_a_list()
    {
        using var saves = new SupplySaves();
        var w = saves.View;
        saves.Load(1, FarmingPlotSave.Empty, hidesGained: 399, animals: new(Maintenance: 0, Logs: 100, Bars: 1, NextTick: null),
            ranchXp: ExperienceTable.XpForLevel(80) - 5);
        var level = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:RanchingTask4", RepairPastures: true);
        var guild = level with { TaskId = "MelvorBase:RanchingTask90" };
        var sequence = new WorldPlanRequestDto("sequence", Sequence: [Have(Milk, 1), Have(Corn, 1)],
            Sources: Via(Milk, SavedSupplies.Pastures), RepairPastures: true);
        var ingredient = new WorldPlanRequestDto("actions", "cooking", Rows: ["MelvorBase:Cheese"], Count: 1,
            Sources: Via(Milk, SavedSupplies.Pastures), RepairPastures: true);
        foreach (var request in new[] { level, guild, sequence, ingredient })
        {
            var result = Wait(w, w.Start(request));
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            Assert.Equal("manual", result.Next!.Kind);
            Assert.Contains("Repair", result.Next.What);
            Assert.Equal(result.Next.What, saves.Seen(0).Next);
            Assert.Equal(1, Assert.Single(result.Passive!).Manual);
        }
    }

    [GameDataFact]
    public void Pasture_charges_are_reported_separately_and_follow_the_equipped_stack_on_each_save()
    {
        using var saves = new SupplySaves(animals: new(Potions: 5));
        var w = saves.View;
        var req = new WorldPlanRequestDto("item", Item: Milk, Quantity: 10, Sources: Via(Milk, SavedSupplies.Pastures));
        var r = Wait(w, w.Start(req));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal(.5, r.BestHours);
        void Check(WorldPassiveDto report, int count)
        {
            var tool = Assert.Single(report.Toolbelt!);
            Assert.Equal("MelvorBase:SuperRanchingPotionP2B", tool.Item.Id);
            Assert.Equal(count, tool.Quantity);
            Assert.DoesNotContain(report.Supplies, s => s.Item.Id == tool.Item.Id);
        }
        Check(Assert.Single(r.Passive!), 3);
        Check(Assert.Single(saves.Seen(0).Passive!), 3);
        saves.Load(1, FarmingPlotSave.Empty, animals: new(Potions: 1));
        var one = saves.Seen(1);
        Check(Assert.Single(one.Passive!), 1);
        Assert.Equal(.5, one.PlanHours);
        saves.Load(2, FarmingPlotSave.Empty, animals: new());
        var none = saves.Seen(2);
        Assert.Null(Assert.Single(none.Passive!).Toolbelt);
        Assert.Equal(1.5, none.PlanHours);
    }

    [GameDataFact]
    public void Pasture_feed_is_optional_and_following_only_shops_for_the_remaining_meal()
    {
        const string egg = "MelvorBase:Egg", grain = GrainMillTests.Grain;
        var hens = new AnimalState(Chickens: 3, Hunger: 0, Grain: 2);
        using var saves = new SupplySaves(animals: hens);
        var w = saves.View;
        var source = w.ItemSources(egg).Single(x => x.Key == SavedSupplies.Pastures);
        Assert.Equal(30, Assert.Single(source.Feed!).Quantity);
        Assert.Null(source.Repairs);
        var sources = Via(egg, SavedSupplies.Pastures);
        sources.Add(grain, Planner.BuySource);
        var req = new WorldPlanRequestDto("item", Item: egg, Quantity: 5, Sources: sources,
            Keep: new Dictionary<string, long> { [grain] = 2 });
        Assert.False(Wait(w, w.Start(req)).Reached);
        var free = Wait(w, w.Start(req with { FreeInputs = true, GatherUpkeep = true }));
        Assert.False(free.Reached);
        Assert.Null(free.Shopping);
        var excluded = Wait(w, w.Start(req with { Blacklist = [grain], GatherUpkeep = true }));
        Assert.False(excluded.Reached);
        Assert.Null(excluded.Shopping);
        var run = Wait(w, w.Start(req with { GatherUpkeep = true }));
        Assert.True(run.Reached && run.Tracking, run.OutOfReach);
        Assert.Equal(1.5, run.BestHours);
        Assert.Equal("get", run.Next!.Kind);
        Assert.Null(run.Sources![egg].Feed);
        var order = Assert.Single(run.Shopping!);
        Assert.Equal(grain, order.Item.Id);
        Assert.Equal(30, order.Quantity);
        Assert.Equal(30, Assert.Single(Assert.Single(run.Passive!).Supplies).Quantity);
        Assert.Equal(order, Assert.Single(saves.Seen(0).Shopping!));
        saves.Load(1, FarmingPlotSave.Empty, animals: hens with { Grain = 31 });
        Assert.Equal(1, Assert.Single(saves.Seen(1).Shopping!).Quantity);
        saves.Load(2, FarmingPlotSave.Empty, animals: hens with { Grain = 32 });
        var covered = saves.Seen(2);
        Assert.Null(covered.Shopping);
        Assert.Equal(1.5, covered.PlanHours);
        Assert.Contains("Wait", covered.Next);
    }

    [GameDataFact]
    public void Pasture_repairs_can_gather_or_buy_each_material_and_keep_the_same_options_in_a_list()
    {
        using var saves = new SupplySaves(hidesGained: 399, animals: new(Maintenance: 0, Logs: 96, Bars: 1));
        var w = saves.View;
        var source = w.ItemSources(Milk).Single(x => x.Key == SavedSupplies.Pastures);
        Assert.Null(source.Feed);
        Assert.Equal(100, source.Repairs!.Single(q => q.Item.Id == RepairLog).Quantity);
        var sources = Via(Milk, SavedSupplies.Pastures);
        var wood = w.ItemSources(RepairLog).Single(s => s.Key == WorldSources.Row("woodcutting", "MelvorBase:MahoganyTree"));
        Assert.True(wood.Available, wood.Reason);
        sources.Add(RepairLog, wood.Key);
        var req = new WorldPlanRequestDto("item", Item: Milk, Quantity: 1, Sources: sources,
            RepairPastures: true, GatherUpkeep: true);
        var gathered = Wait(w, w.Start(req));
        Assert.True(gathered.Reached && gathered.Tracking, gathered.OutOfReach);
        Assert.Null(gathered.Shopping);
        Assert.Contains(gathered.Stretches, s => s.RowId == "MelvorBase:MahoganyTree");
        Assert.Contains(gathered.Stretches, s => s.Kind == "manual" && s.Name!.Contains("Repair"));
        Assert.Equal(.5, gathered.BestHours);
        var bought = new Dictionary<string, string>(sources) { [RepairLog] = Planner.BuySource };
        var task = Wait(w, w.Start(new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:RanchingTask90",
            Sources: new Dictionary<string, string> { [RepairLog] = Planner.BuySource },
            GatherUpkeep: true, RepairPastures: true)));
        Assert.True(task.Reached, task.OutOfReach);
        Assert.Equal(4, Assert.Single(task.Shopping!).Quantity);
        var list = Wait(w, w.Start(new WorldPlanRequestDto("sequence", Sources: bought, GatherUpkeep: true, RepairPastures: true,
            Sequence: [new("item", Item: Milk, Quantity: 1), new("item", Item: Corn, Quantity: 1)])));
        Assert.True(list.Reached && list.Tracking, list.OutOfReach);
        Assert.Equal(4, Assert.Single(list.Shopping!).Quantity);
        Assert.Equal(4, Assert.Single(saves.Seen(0).Shopping!).Quantity);
        saves.Load(1, FarmingPlotSave.Empty, animals: new(Maintenance: 0, Logs: 100, Bars: 1));
        var repaired = saves.Seen(1);
        Assert.Null(repaired.Shopping);
        Assert.Contains("Repair", repaired.Next);
    }

    [GameDataFact]
    public void Farming_charges_follow_the_equipped_stack_and_a_saved_ready_crop_keeps_its_quantity()
    {
        using var saves = new SupplySaves(farmPotions: 1);
        var w = saves.View;
        var req = new WorldPlanRequestDto("item", Item: Corn, Quantity: 11, Sources: Via(Corn, SavedSupplies.Plots));
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(.25, result.BestHours);
        double boosted = 0;
        foreach (var lines in new[] { result.Passive, saves.Seen(0).Passive })
        {
            var report = Assert.Single(lines!);
            var tool = Assert.Single(report.Toolbelt!);
            Assert.Equal(FarmPotion, tool.Item.Id);
            Assert.Equal(1, tool.Quantity);
            Assert.DoesNotContain(report.Supplies, s => s.Item.Id == FarmPotion);
            Assert.Equal((1, 1, .25d), (report.Batches, report.Manual, report.FirstHours));
            var amount = Assert.Single(report.Products).Quantity;
            if (boosted > 0) Assert.Equal(boosted, amount);
            boosted = amount;
        }

        saves.Load(1, FarmingPlotSave.Growing);
        var unboosted = saves.Seen(1);
        var plain = Assert.Single(unboosted.Passive!);
        Assert.Equal(.25, unboosted.PlanHours);
        Assert.Null(plain.Toolbelt);
        Assert.True(Assert.Single(plain.Products).Quantity < boosted);

        saves.Load(16, FarmingPlotSave.Grown, farmPotions: 1);
        var ready = saves.Seen(2);
        Assert.Equal(0, ready.PlanHours);
        Assert.Equal("Harvest Corn on Allotment 1", ready.Next);
        var harvest = Assert.Single(ready.Passive!);
        Assert.Null(harvest.Toolbelt);
        Assert.Equal(7, Assert.Single(harvest.Products).Quantity);
    }

    [GameDataFact]
    public void Recipe_training_names_the_missing_crop_and_planting_bill_without_replacing_following()
    {
        const string penril = "MelvorBase:PenrilHerb", plot = "MelvorBase:Herb1";
        using var saves = new SupplySaves();
        saves.Load(1, FarmingPlotSave.Empty, herbPlot: true);
        var w = saves.View;
        var active = Wait(w, w.Start(new("goal", "mining", 96)));
        Assert.True(active.Reached && active.Tracking, active.OutOfReach);
        var following = saves.Seen(0);

        var request = new WorldPlanRequestDto("goal", "herblore", 2, FromScratch: true,
            Whitelist: ["MelvorBase:EmptyVial", "MelvorBase:Seaweed", "MelvorBase:Clay", "MelvorBase:Stick"]);
        var automatic = Wait(w, w.Start(request));
        Assert.False(automatic.Reached || automatic.Tracking);
        Assert.Contains("Penril Herb", automatic.OutOfReach);
        Assert.Contains("Choose plots", automatic.OutOfReach);
        Assert.DoesNotContain("Empty Vial", automatic.OutOfReach);
        Assert.DoesNotContain("Fight for supplies", automatic.OutOfReach);

        var chosen = request with
        {
            Sources = new Dictionary<string, string> { [penril] = SavedSupplies.ChosenPlots },
            Farming = new Dictionary<string, WorldFarmChoiceDto> { [penril] = new([plot]) },
        };
        var blocked = Wait(w, w.Start(chosen));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Contains("Herb 1", blocked.OutOfReach);
        Assert.Contains("2 × Penril Herb Seed", blocked.OutOfReach);
        Assert.Contains("Gather missing planting supplies", blocked.OutOfReach);
        Assert.Equal(following, saves.Seen(0));

        var supplied = Wait(w, w.Start(chosen with { Whitelist = [.. request.Whitelist!, "MelvorBase:PenrilHerbSeed"] }));
        Assert.True(supplied.Reached && supplied.Tracking, supplied.OutOfReach);
        Assert.Contains("Plant Penril Herb", supplied.Next!.What);
        Assert.Null(supplied.OutOfReach);
    }

    [GameDataFact]
    public void Corn_earns_Apprentice_Farmer_before_harvest_XP_and_Following_checks_the_saved_rank()
    {
        using var saves = new SupplySaves();
        double target = ExperienceTable.XpForLevel(99);
        // Level 98 and the first Corn task total 20 points. The stack
        // crosses 2,800 Corn. Its XP bonus makes 219 enough for 230 XP.
        saves.Load(1, FarmingPlotSave.Grown, cornGained: 2799, farmingXp: target - 230);
        var req = new WorldPlanRequestDto("skilltask", TaskId: "MelvorBase:FarmingTask6");
        var plan = Wait(saves.View, saves.View.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(0, plan.BestHours);
        Assert.Equal("Harvest Corn on Allotment 1", plan.Next!.What);
        Assert.Equal(plan.Next.What, saves.Seen(0).Next);
        var harvest = Assert.Single(plan.Passive!);
        Assert.Equal(7, Assert.Single(harvest.Products).Quantity);
        Assert.True(harvest.Xp >= 230);
        Assert.Equal(target - 230 + harvest.Xp.Value, plan.Production!.PassiveXp!.To, 7);
        Assert.Single(plan.Stretches, step => step.RowId == "guild:MelvorBase:ApprenticeFarmer");

        saves.Load(2, FarmingPlotSave.Empty, corn: 0, finds: 57, cornGained: 2806, farmingXp: target);
        var done = saves.Seen(1);
        Assert.Equal("complete", done.Status);
        Assert.Contains(done.Interrupts, i => i.Kind == "Milestone" && i.What.Contains("Apprentice Farmer"));
        Assert.DoesNotContain(done.Interrupts, i => i.Kind == "Deviation" && i.What.Contains("guild"));
    }

    [GameDataFact]
    public void A_harvest_for_an_item_goal_can_earn_a_Farming_rank_without_finishing_the_order()
    {
        using var saves = new SupplySaves(FarmingPlotSave.Grown, seeds: 3, cornGained: 2799);
        var req = new WorldPlanRequestDto("item", Item: Corn, Quantity: 20, Sources: Via(Corn, SavedSupplies.Plots));
        var plan = Wait(saves.View, saves.View.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal("Harvest Corn on Allotment 1", plan.Next!.What);
        Assert.Single(plan.Stretches, step => step.RowId == "guild:MelvorBase:ApprenticeFarmer");
        saves.Load(1, FarmingPlotSave.Empty, corn: 17, finds: 57, seeds: 3, cornGained: 2806);
        var after = saves.Seen(1);
        Assert.Equal(17, after.Production!.Done);
        Assert.Equal("Plant Corn on Allotment 1", after.Next);
        Assert.Contains(after.Interrupts, i => i.Kind == "Milestone" && i.What.Contains("Apprentice Farmer"));
        Assert.DoesNotContain(after.Interrupts, i => i.Kind == "Deviation" && i.What.Contains("guild"));
    }
}
