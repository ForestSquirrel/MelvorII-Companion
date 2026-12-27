// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string ListArrow = "MelvorBase:IronArrows", ListBone = "MelvorBase:Bone";
    private static WorldPlanRequestDto CowBones() =>
        new("drops", Item: ListBone, Quantity: 50, Sources: Via(ListBone, WorldSources.Enemy(ListCow)), FightSupplies: false);

    [GameDataFact]
    public void Fight_shopping_covers_only_the_shortfall_and_respects_stock_protection()
    {
        var save = ListSave(99, new() { [ListArrow] = 4 }, new HashSet<string> { ListArrow },
            combat: new Dictionary<string, byte[]> { ["Equipment"] = SavedBow(2) });
        using var watch = SyntheticPlanner(out _, save);
        var (w, _) = Setup(out _, source: watch);
        var req = CowBones();
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        var line = Assert.Single(result.Shopping!);
        Assert.Equal(ListArrow, line.Item.Id);
        double used = result.Stretches.Sum(s => s.Loot?.Supplies.Single(p => p.Item.Id == ListArrow).Quantity ?? 0);
        Assert.Equal(Math.Ceiling(used - 6 - 1e-9), line.Quantity);
        Assert.Equal(line.Quantity, result.Stretches.Sum(s => s.Outside?.Quantity ?? 0));
        Assert.Equal(line, Assert.Single(w.Track().Shopping!));
        Assert.Equal(result.BestHours, w.Track().PlanHours);
        var protect = Wait(w, w.Start(req with { ProtectLocked = true }));
        Assert.Equal(4, protect.ReservedBank![ListArrow]);
        Assert.Equal(line.Quantity + 4, Assert.Single(protect.Shopping!).Quantity);
        var keep = Wait(w, w.Start(req with { Keep = new Dictionary<string, long> { [ListArrow] = 2 } }));
        Assert.Equal(line.Quantity + 2, Assert.Single(keep.Shopping!).Quantity);
        var free = Wait(w, w.Start(req with { Whitelist = [ListArrow] }));
        Assert.True(free.Reached);
        Assert.Null(free.Shopping);
        Assert.Null(w.Track().Shopping);
        var excluded = Wait(w, w.Start(req with { Blacklist = [ListArrow] }));
        Assert.False(excluded.Reached);
        Assert.Null(excluded.Shopping);
    }

    [GameDataFact]
    public void Fight_shopping_follows_each_goal_setting_across_an_ordered_list()
    {
        var save = ListSave(99, combat: new Dictionary<string, byte[]> { ["Equipment"] = SavedBow(3) });
        using var watch = SyntheticPlanner(out _, save);
        var (w, _) = Setup(out _, source: watch);
        WorldSequenceGoalDto bones = new("drops", Item: ListBone, Quantity: 12);
        var req = new WorldPlanRequestDto("sequence", Sources: Via(ListBone, WorldSources.Enemy(ListCow)),
            Sequence: [Note("Check the bow"), bones with { FightSupplies = false }, bones]);
        Assert.True(req.FightSupplies);
        var result = Wait(w, w.Start(req));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        var bought = Assert.Single(result.Parts![1].Shopping!);
        Assert.Equal(ListArrow, bought.Item.Id);
        Assert.Null(result.Parts[2].Shopping);
        Assert.Equal(bought, Assert.Single(result.Shopping!));
        Assert.True(result.Parts[2].Hours > result.Parts[1].Hours);
        Assert.Null(w.Track().Shopping);
        var resumed = w.CompleteNote(w.Track().NoteId!.Value);
        Assert.Equal(2, resumed.Sequence!.Position);
        Assert.Equal(bought, Assert.Single(resumed.Shopping!));
        var inverse = Wait(w, w.Start(req with { FightSupplies = false, Sequence = [bones, bones with { FightSupplies = true }] }));
        Assert.True(inverse.Tracking && inverse.Reached, inverse.OutOfReach);
        Assert.Equal(bought, Assert.Single(inverse.Parts![0].Shopping!));
        Assert.Null(inverse.Parts[1].Shopping);
        Assert.Equal(result.BestHours, inverse.BestHours);
        var all = Wait(w, w.Start(req with { FightSupplies = false, Sequence = [bones, bones] }));
        Assert.True(all.Tracking && all.Reached, all.OutOfReach);
        Assert.Equal(all.Parts!.Sum(p => Assert.Single(p.Shopping!).Quantity), Assert.Single(all.Shopping!).Quantity);
        Assert.True(all.BestHours < inverse.BestHours);
    }

    [GameDataFact]
    public void Fight_shopping_respects_the_consumers_of_a_shared_combat_ingredient()
    {
        const string big = "MelvorBase:BigBone", bait = "MelvorBase:BonemealBait";
        using var watch = SyntheticPlanner(out _, ListSave(99, combat: new Dictionary<string, byte[]> { ["Equipment"] = SavedBow(3) }));
        var (w, _) = Setup(out _, source: watch);
        var cook = Work("cooking", bait, 10);
        var req = new WorldPlanRequestDto("sequence", Sequence: [cook, cook], MergeShared: true,
            CombatSuppliers: true, Whitelist: [big], Sources: Via(ListBone, WorldSources.Enemy(ListCow)), FightSupplies: false);
        var grouped = Wait(w, w.Start(req));
        Assert.True(grouped.Reached && grouped.Tracking, grouped.OutOfReach);
        Assert.True(grouped.Merge!.Applied, grouped.Merge.Reason);
        var shared = Assert.Single(grouped.Parts!, p => p.SharedFor is not null);
        Assert.Equal([1, 2], shared.SharedFor);
        Assert.Equal(ListBone, shared.Production!.Item);
        var refill = Assert.Single(shared.Shopping!);
        Assert.Equal(ListArrow, refill.Item.Id);
        Assert.Equal(refill, Assert.Single(grouped.Shopping!));
        Assert.Equal(refill, Assert.Single(w.Track().Shopping!));
        foreach (bool makeFirst in new[] { true, false })
        {
            var split = Wait(w, w.Start(req with { FightSupplies = makeFirst, Sequence = [cook, cook with { FightSupplies = !makeFirst }] }));
            Assert.True(split.Reached && split.Tracking, split.OutOfReach);
            Assert.False(split.Merge!.Applied);
            Assert.Contains("different fight supply settings", split.Merge.Reason);
            Assert.Equal(2, split.Parts!.Count);
            Assert.Null(split.Parts[makeFirst ? 0 : 1].Shopping);
            var only = Assert.Single(split.Parts[makeFirst ? 1 : 0].Shopping!);
            Assert.Equal(ListArrow, only.Item.Id);
            Assert.Equal(only, Assert.Single(split.Shopping!));
            Assert.Equal(makeFirst, w.Track().Shopping is null);
        }
    }

    [GameDataFact]
    public void Fight_shopping_reprices_the_unfinished_fight_on_each_save()
    {
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int arrows, int bones)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var combat = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(2),
                ["Statistics"] = FormatTests.CombatStatistics(new Dictionary<string, double> { [ListBone] = bones },
                    new Dictionary<string, IReadOnlyDictionary<string, double>>()),
            };
            File.WriteAllBytes(path, ListSave(99, new() { [ListArrow] = arrows }, new HashSet<string> { ListArrow }, character, time, combat));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 4, 10);
            var (w, _) = Setup(out _, source: watch);
            var req = CowBones() with { ProtectLocked = true };
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
            var full = Assert.Single(plan.Shopping!);
            Assert.Equal(ListArrow, full.Item.Id);
            WorldTrackDto After(int minute, int arrows, int bones)
            {
                Load(minute, arrows, bones);
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == minute, TimeSpan.FromSeconds(15)));
                var track = w.Track();
                Assert.Equal(4, track.ReservedBank![ListArrow]);
                Assert.Equal(bones - 10, track.DropsDone);
                return track;
            }
            var part = After(1, 14, 10);
            Assert.Equal(full.Quantity - 10, Assert.Single(part.Shopping!).Quantity);
            var more = After(2, 14, 30);
            Assert.InRange(Assert.Single(more.Shopping!).Quantity, 1, full.Quantity - 11);
            var stocked = After(3, 300, 30);
            Assert.Null(stocked.Shopping);
            Assert.True(stocked.PlanHours > 0);
            var empty = After(4, 4, 30);
            Assert.Equal(10 + Assert.Single(more.Shopping!).Quantity, Assert.Single(empty.Shopping!).Quantity);
            var done = After(5, 4, 60);
            Assert.Equal("complete", done.Status);
            Assert.Null(done.Shopping);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Kill_shopping_loads_enough_for_the_whole_fight_and_updates_on_each_save() => CheckKillSupplies(true);

    [GameDataFact]
    public void Kill_crafting_shows_the_work_and_replans_with_locked_ammo_on_each_save() => CheckKillSupplies(false);

    private static void CheckKillSupplies(bool shopping)
    {
        const string enemy = "MelvorBase:RedSlime";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int arrows, int kills)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var combat = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(51),
                ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(990); }),
                ["Statistics"] = FormatTests.CombatStatistics(new Dictionary<string, double>(),
                    new Dictionary<string, IReadOnlyDictionary<string, double>>
                    {
                        ["MelvorBase:CombatEnemyKilled"] = new Dictionary<string, double> { [enemy] = kills },
                    }),
            };
            File.WriteAllBytes(path, ListSave(99, new() { [ListArrow] = arrows }, new HashSet<string> { ListArrow },
                character, time, combat));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 4, 10);
            var (w, _) = Setup(out _, source: watch);
            var req = new WorldPlanRequestDto("kills", Enemy: enemy, Kills: 50, Loadout: new("none"),
                ProtectLocked: true, FightSupplies: !shopping);
            var plan = Wait(w, w.Start(req));
            Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
            var check = Assert.IsType<WorldCombatStockDto>(plan.CombatStock);
            var ammo = Assert.Single(check.Items);
            Assert.Equal(50, check.Kills);
            var time = Assert.IsType<CombatTiming>(plan.CombatTiming);
            Assert.Equal(check.Kills, time.Kills);
            Assert.Equal(check.Chance, time.Chance);
            Assert.Equal(check.Samples, time.Samples);
            Assert.Equal(check.Enemy, time.Enemy);
            Assert.InRange(plan.Stretches.Last().To - plan.Stretches.Last().From - time.EstimateHours, 0,
                1 / Calc.CombatEngine.TicksPerHour);
            Assert.True(time.SuppliedByLuck <= check.Covered && time.SuppliedByLuck <= time.ByLuck);
            Assert.Null(w.Track().CombatTiming);
            Assert.True(ammo.Ready > ammo.WithRefills && ammo.WithRefills > 51);
            if (!shopping)
            {
                Assert.Null(plan.Shopping);
                Assert.Equal(51, ammo.PlanStart);
                Assert.InRange(ammo.Available, ammo.Ready, ammo.Ready + 3);
                Assert.True(check.Covered >= check.Samples * check.Chance);
                Assert.Empty(check.Targets);
                var prep = plan.Stretches.TakeWhile(s => s.Fight is null).ToList();
                Assert.NotEmpty(prep);
                Assert.All(prep, s =>
                {
                    Assert.True(s.Production is { Main: false, Actions: > 0 });
                    Assert.Equal(Math.Round(s.Production.Actions), s.Production.Actions, 8);
                });
                var crafted = Assert.Single(prep, s => s.RowId == ListArrow).Production!;
                Assert.Equal(ammo.Available - 51, Assert.Single(crafted.Products, q => q.Item.Id == ListArrow).Quantity);
                Assert.Equal(prep.Sum(s => s.To - s.From), plan.Stretches.Last().From, 8);
                Assert.Equal(plan.BestHours, w.Track().PlanHours);
                Assert.Equal(plan.Next!.What, w.Track().Next);
                Assert.Null(w.Track().CombatStock);

                Load(1, 200, 10);
                var full = GroupReport(w, 1);
                Assert.Equal(4, full.ReservedBank![ListArrow]);
                Assert.Equal(247, Assert.Single(full.CombatStock!.Items).Available);
                Assert.Equal(50, full.CombatStock.Kills);
                Assert.Equal(time.MedianHours, full.CombatTiming!.MedianHours);
                Assert.Equal(time.AtLuckHours, full.CombatTiming.AtLuckHours);
                Assert.Equal(full.CombatTiming.ByLuck, full.CombatTiming.SuppliedByLuck);
                Assert.True(time.Uninterrupted.Completed < full.CombatTiming.Uninterrupted.Completed);
                Assert.Equal(full.CombatTiming.Samples, full.CombatTiming.Uninterrupted.Completed);
                Assert.Equal(full.CombatTiming.AtLuckHours, full.CombatTiming.Uninterrupted.AtLuckHours);
                Assert.Equal(plan.BestHours!.Value - prep.Sum(s => s.To - s.From), full.PlanHours!.Value, 7);

                Load(2, 4, 20);
                var low = GroupReport(w, 2);
                Assert.Equal(10, low.KillsDone);
                Assert.Null(low.Shopping);
                Assert.Null(low.CombatStock);
                Assert.Null(low.CombatTiming);
                Assert.True(low.PlanHours > full.PlanHours);
                Assert.NotEqual(full.Next, low.Next);
                Load(3, 200, 20);
                var back = GroupReport(w, 3);
                Assert.Equal(40, back.CombatStock!.Kills);
                Assert.Equal(40, back.CombatTiming!.Kills);
                Assert.True(back.CombatTiming.AtLuckHours < time.AtLuckHours);
                Assert.True(back.PlanHours < full.PlanHours);
                return;
            }
            var order = Assert.Single(plan.Shopping!);
            Assert.Equal(ListArrow, order.Item.Id);
            Assert.Equal(ammo.Ready - 51, order.Quantity);
            Assert.Equal(order.Quantity, plan.Stretches.First().Outside!.Quantity);
            Assert.Equal(order, Assert.Single(w.Track().Shopping!));
            Assert.Equal(51, ammo.PlanStart);
            Assert.Equal(ammo.Ready, ammo.Available);
            Assert.True(check.Covered >= check.Samples * check.Chance);
            Assert.Empty(check.Targets);

            Load(1, 14, 10);
            var partial = GroupReport(w, 1);
            Assert.Equal(4, partial.ReservedBank![ListArrow]);
            Assert.Equal(order.Quantity - 10, Assert.Single(partial.Shopping!).Quantity);
            Load(2, 4, 20);
            var fewer = GroupReport(w, 2);
            Assert.Equal(10, fewer.KillsDone);
            Assert.Equal("get", fewer.CombatStep!.Kind);
            Assert.Null(fewer.CombatStock);
            double missing = Assert.Single(fewer.Shopping!).Quantity;
            Assert.InRange(missing, 1, order.Quantity - 1);
            Load(3, 200, 20);
            var stocked = GroupReport(w, 3);
            Assert.Null(stocked.Shopping);
            Assert.Equal("run", stocked.CombatStep!.Kind);
            Assert.Equal(40, stocked.CombatStock!.Kills);
            Assert.Equal(40, stocked.CombatTiming!.Kills);
            Assert.True(stocked.CombatTiming.AtLuckHours < time.AtLuckHours);
            var ready = Assert.Single(stocked.CombatStock.Items);
            Assert.Null(ready.PlanStart);
            Assert.Equal(247, ready.Available);
            Assert.Equal(ready.Ready - 51, missing);
            Load(4, 4, 60);
            var done = GroupReport(w, 4);
            Assert.Equal("complete", done.Status);
            Assert.Null(done.Shopping);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Kill_shopping_checks_the_winner_even_when_the_bank_covers_mean_spending()
    {
        const int equipped = 95;
        var save = ListSave(99, combat: new Dictionary<string, byte[]>
        {
            ["Equipment"] = SavedBow(equipped),
            ["Player"] = FormatTests.Region(p => { p.Write(4); p.Write(990); }),
        });
        using var watch = SyntheticPlanner(out _, save);
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("kills", Enemies: ["MelvorBase:RedSlime", "MelvorBase:RainbowSlime"],
            Count: 50, Loadout: new("none"), FightSupplies: false);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        var fight = Assert.Single(plan.Stretches, s => s.Fight is not null).Fight!;
        double spent = Assert.Single(fight.Supplies, line => line.Item.Id == ListArrow).Quantity;
        var practical = Assert.Single(plan.CombatStock!.Items);
        Assert.True(spent < equipped && equipped < practical.Ready);
        Assert.Equal(practical.Ready - equipped, Assert.Single(plan.Shopping!).Quantity);
        var safer = Wait(w, w.Start(req with { Luck = "VerySafe" }));
        var ammo = Assert.Single(safer.CombatStock!.Items);
        Assert.True(ammo.Ready > practical.Ready);
        Assert.Equal(ammo.Ready - equipped, Assert.Single(safer.Shopping!).Quantity);
        Assert.Equal(safer.Shopping, w.Track().Shopping);
        Assert.Equal(plan.BestHours, safer.BestHours);
        var exempt = Wait(w, w.Start(req with { Whitelist = [ListArrow] }));
        Assert.True(exempt.Reached, exempt.OutOfReach);
        Assert.Null(exempt.Shopping);
        Assert.Null(exempt.CombatStock);
    }

    [GameDataFact]
    public void Kill_choices_charge_for_the_extra_stock_even_when_another_enemy_wins()
    {
        const string slime = "MelvorBase:RedSlime", cow = "MelvorBase:MagicCow";
        var save = ListSave(99, combat: new Dictionary<string, byte[]>
        {
            ["Equipment"] = SavedBow(95),
            ["Player"] = FormatTests.Region(p => { p.Write(4); p.Write(990); }),
        });
        using var watch = SyntheticPlanner(out _, save);
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("kills", Enemy: slime, Kills: 50, Loadout: new("none"));
        var single = Wait(w, w.Start(req));
        Assert.True(single.Reached, single.OutOfReach);
        var ammo = Assert.Single(single.CombatStock!.Items);
        Assert.True(ammo.Ready > 95 && ammo.Available >= ammo.Ready);
        Assert.True(single.Stretches.Last().From > 0);
        var either = Wait(w, w.Start(req with { Enemy = null, Enemies = [slime, cow], Kills = null, Count = 50 }));
        Assert.True(either.Reached, either.OutOfReach);
        Assert.Equal(WorldCombat.EnemyPrefix + cow, Assert.Single(either.Stretches).RowId);
        Assert.True(either.BestHours < single.BestHours);
        var other = either.BestWays.First(a => a.Id == WorldCombat.EnemyPrefix + slime);
        Assert.Equal(single.BestHours!.Value, other.Hours!.Value, 8);
        Assert.Equal(single.BestHours.Value - either.BestHours!.Value, other.VsPlanHours!.Value, 8);
    }
}
