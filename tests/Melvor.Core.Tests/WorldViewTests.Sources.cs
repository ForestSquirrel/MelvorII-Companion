// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private static Dictionary<string, string> Via(string item, string source) => new() { [item] = source };

    // Dense Coal needs Mining 80 and 50 completions of Dense Cave Trail.
    private static byte[] MiningSave(int trails, Guid? character = null, DateTime? timestamp = null, int coal = 0)
    {
        byte[] xp = BitConverter.GetBytes(ExperienceTable.XpForLevel(95));
        var stats = FormatTests.KeyedStatistics("MelvorBase:AgilityCourseCompleted",
            new Dictionary<string, double> { ["MelvorBase:DenseCaveTrail"] = trails });
        return FormatTests.SyntheticSave(version: 34, character: character, timestamp: timestamp,
            bankItems: new Dictionary<string, int> { [Coal] = coal },
            components: new Dictionary<string, IReadOnlyDictionary<string, byte[]>>
            {
                ["MelvorBase:Mining"] = new Dictionary<string, byte[]> { ["Experience"] = xp },
                ["MelvorBase:Smithing"] = new Dictionary<string, byte[]> { ["Experience"] = xp },
                ["MelvorBase:Agility"] = new Dictionary<string, byte[]> { ["Experience"] = xp, ["Statistics"] = stats },
            });
    }

    [GameDataFact]
    public void Source_choices_use_Planner_keys_for_activities_recipes_and_supplies()
    {
        const string ordinary = "row:mining/MelvorBase:Coal", dense = "row:mining/MelvorBase:DenseCoal";
        const string open = "open:MelvorBase:Geode", key = "MelvorBase:BankChestKey";
        using var watch = SyntheticPlanner(out _, MiningSave(50));
        var (w, _) = Setup(out var planner, source: watch);
        var menu = w.ItemSources(Coal);
        Assert.Equal(menu.Count, menu.DistinctBy(x => x.Key).Count());
        foreach (var k in new[] { ordinary, dense, open })
            Assert.True(menu.Single(x => x.Key == k).Available, k);
        var ctx = planner.Context(new PlanRequestDto([]));
        var old = new Planner(ctx.Rates, ctx.Xp, ctx.Bank, lists: ctx.Lists)
            .Run([new ItemGoal("coal", Coal, 10, false) { Sources = Via(Coal, ordinary) }]);
        Assert.Equal(ordinary, old.Steps[0].Source);
        Assert.All(old.Steps[0].Sources.Where(s => s.Key is ordinary or dense or open),
            s => Assert.Contains(menu, m => m.Key == s.Key && m.Available == s.Available));

        var goal = new WorldPlanRequestDto("item", Item: Coal, Quantity: 10, FromScratch: true, FreeInputs: true);
        foreach (var (choice, row) in new[] { (ordinary, Coal), (dense, "MelvorBase:DenseCoal"), (open, open) })
        {
            var r = Wait(w, w.Start(goal with { Sources = Via(Coal, choice) }));
            Assert.True(r.Reached && r.Tracking, r.OutOfReach);
            Assert.Equal(row, Assert.Single(r.Stretches).RowId);
            Assert.Equal(choice, r.Sources![Coal].Key);
            Assert.Equal(r.BestHours!.Value, w.Track().PlanHours!.Value, 8);
        }
        var recipe = "upgrade:" + key;
        var assembly = Wait(w, w.Start(goal with { Item = key, Quantity = 1, Sources = Via(key, recipe) }));
        Assert.True(assembly.Tracking && assembly.Reached, assembly.OutOfReach);
        Assert.Equal(recipe, Assert.Single(assembly.Stretches).RowId);
        Assert.Equal(0, assembly.BestHours);

        var actions = new WorldPlanRequestDto("actions", "smithing", Count: 10, Rows: [Steel], FromScratch: true);
        var forced = Wait(w, w.Start(actions with { Sources = Via(Coal, ordinary) }));
        Assert.True(forced.Tracking && forced.Reached, forced.OutOfReach);
        Assert.Contains(forced.Stretches, t => t.RowId == Coal && t.Production!.Main == false);
        Assert.Contains(forced.Stretches, t => t.RowId == IronOre);
        Assert.DoesNotContain(forced.Stretches, t => t.RowId == "MelvorBase:DenseCoal");
        var other = Wait(w, w.Start(actions with { Sources = Via(Coal, dense) }));
        Assert.True(other.Tracking && other.Reached, other.OutOfReach);
        Assert.Contains(other.Stretches, t => t.RowId == "MelvorBase:DenseCoal");
        Assert.DoesNotContain(other.Stretches, t => t.RowId == Coal);
        Assert.True(other.BestHours < forced.BestHours);
        var automatic = Wait(w, w.Start(actions));
        Assert.True(automatic.BestHours <= other.BestHours);
        Assert.Null(automatic.Sources);
        var fromOre = Wait(w, w.Start(actions with { Sources = Via(Coal, open) }));
        Assert.True(fromOre.Reached && fromOre.Tracking, fromOre.OutOfReach);
        Assert.Contains(fromOre.Stretches, t => t.RowId == open && t.Production!.Conversion);
        Assert.DoesNotContain(fromOre.Stretches, t => t.RowId is Coal or "MelvorBase:DenseCoal");
        Assert.Contains(fromOre.Stretches, t => t.RowId == Steel);
    }

    [GameDataFact]
    public void Source_choices_preserve_bank_and_list_rules_and_reject_unknown_pairs_before_replacing_tracking()
    {
        const string ordinary = "row:mining/MelvorBase:Coal", open = "open:MelvorBase:Geode";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [Coal] = 100, [IronOre] = 100 }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "smithing", Rows: [Steel], Count: 3, Sources: Via(Coal, ordinary));
        Assert.Equal(Steel, Assert.Single(Wait(w, w.Start(req)).Stretches).RowId);
        var held = req with { Keep = new Dictionary<string, long> { [Coal] = 100 } };
        Assert.Contains(Wait(w, w.Start(held)).Stretches, x => x.RowId == Coal);
        Assert.Equal(Steel, Assert.Single(Wait(w, w.Start(held with { Whitelist = [Coal] })).Stretches).RowId);
        var tracked = w.Track();
        var blocked = Wait(w, w.Start(held with { Sources = Via(Coal, open), Blacklist = ["MelvorBase:Geode"] }));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Contains("Coal", blocked.OutOfReach);
        Assert.Throws<InvalidOperationException>(() => w.ItemSources("Unknown:Coal"));
        foreach (var pair in new[] { Via(IronOre, ordinary), Via(Coal, "enemy:MelvorBase:MagicCow"), Via(Coal, "open:" + Steel),
            Via("Unknown:Coal", ordinary), Via(Coal, ""), Via(Coal, "row:mining/") })
            Assert.Throws<InvalidOperationException>(() => w.Start(held with { Sources = pair }));
        Assert.Equal(tracked, w.Track());
    }

    [GameDataFact]
    public void Source_choices_limit_drops_to_the_requested_enemy_before_the_owned_gear_search()
    {
        const string bone = "MelvorBase:Bone", enemy = "MelvorBase:MagicCow", weapon = "MelvorBase:ViciousStabsDagger";
        string via = "enemy:" + enemy;
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [weapon] = 1 }));
        var (w, _) = Setup(out var planner, source: watch);
        Assert.Contains(w.ItemSources(bone), source => source.Key == via && source.Available);
        var request = new WorldPlanRequestDto("drops", Item: bone, Quantity: 4, Sources: Via(bone, via),
            FreeInputs: true, AlwaysBestLoadout: true, Loadout: new("none", "none", true));
        var drop = Wait(w, w.Start(request));
        Assert.True(drop.Reached && drop.Tracking, drop.OutOfReach);
        var step = Assert.Single(drop.Stretches);
        Assert.Equal(via, step.RowId);
        Assert.Contains(weapon, step.Loot!.Loadout!.Equipment.Values);
        Assert.Equal(drop.BestHours!.Value, w.Track().PlanHours!.Value, 8);
        var item = request with { Mode = "item", FromScratch = true, CombatSuppliers = true };
        var result = Wait(w, w.Start(item));
        Assert.True(result.Tracking && result.Reached, result.OutOfReach);
        Assert.Equal(via, Assert.Single(result.Stretches).RowId);
        Assert.Equal(drop.BestHours!.Value, result.BestHours!.Value, 8);
        var noFights = Wait(w, w.Start(item with { CombatSuppliers = false, AlwaysBestLoadout = false, Loadout = null }));
        Assert.False(noFights.Reached || noFights.Tracking);
        Assert.Contains("combat", noFights.OutOfReach);
        string hunt = w.ItemSources(bone).First(s => s.Kind == "row").Key;
        Assert.Throws<InvalidOperationException>(() => w.Start(request with { Sources = Via(bone, hunt) }));

        var rates = new WorldPlanRates(planner, request.RateSettings()) { Sources = request.Sources };
        var world = WorldSnapshot.FromSave(watch.Current!, TestEnv.Data);
        var key = WorldCombat.DropPrefix + bone;
        Assert.Contains(rates.Rows(world, key), r => r.EnemyId == enemy);
        Assert.All(rates.Rows(world, key), r => Assert.Equal(enemy, r.EnemyId));
        Assert.Contains(rates.SavedRates.Rows(world, key), r => r.EnemyId != enemy);
        var supply = rates.PrayerSupplies(world, bone);
        Assert.NotEmpty(supply);
        Assert.All(supply, r => Assert.Equal(enemy, r.EnemyId));
    }

    [GameDataFact]
    public async Task Source_choices_share_one_catalog_per_save_across_concurrent_requests()
    {
        using var watch = SyntheticPlanner(out _, MiningSave(50));
        var (w, _) = Setup(out _, source: watch);
        string[] ids = [Coal, Steel, "MelvorBase:Leather", "MelvorBase:Bone", "MelvorBase:BankChestKey"];
        var requests = Enumerable.Range(0, 3).SelectMany(_ => ids).Select(id =>
            Task.Run(() => (Id: id, Menu: w.ItemSources(id))));
        var menus = await Task.WhenAll(requests);
        foreach (var (id, menu) in menus)
        {
            Assert.NotEmpty(menu);
            Assert.Same(w.ItemSources(id), menu);
        }
        Assert.Contains(w.ItemSources(Coal), s => s.Key == "row:mining/MelvorBase:DenseCoal" && s.Available);
        Assert.DoesNotContain(w.ItemSources(Steel), s => s.Key == "row:mining/MelvorBase:DenseCoal");
    }

    [GameDataFact]
    public void Source_choices_survive_a_save_that_unlocks_a_faster_source()
    {
        const string dense = "row:mining/MelvorBase:DenseCoal";
        string path = Path.GetTempFileName();
        var id = Guid.NewGuid();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int trails, int coal)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            File.WriteAllBytes(path, MiningSave(trails, id, time, coal));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 49, 0);
            var (w, _) = Setup(out _, source: watch);
            var initial = w.ItemSources(Coal).Single(s => s.Key == dense);
            Assert.False(initial.Available);
            Assert.False(string.IsNullOrEmpty(initial.Reason));
            var request = new WorldPlanRequestDto("item", Item: Coal, Quantity: 100, Sources: Via(Coal, dense));
            var locked = Wait(w, w.Start(request));
            Assert.False(locked.Tracking || locked.Reached, $"{initial.Reason} · {locked.BestHours} h · " +
                string.Join(", ", locked.Stretches.Take(8).Select(s => $"{s.RowId} {s.Name} ×{s.Production?.Actions}")));
            Assert.Contains(initial.Reason, locked.OutOfReach);
            var choice = Via(Coal, WorldSources.Row("mining", Coal));
            var first = Wait(w, w.Start(request with { Sources = choice }));
            Assert.True(first.Reached && first.Tracking);
            Assert.Equal(Coal, Assert.Single(first.Stretches).RowId);
            choice[Coal] = dense; // the caller's dictionary must no longer affect Following
            Load(1, 50, 20);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(10)));
            var progress = w.Track();
            Assert.Equal(20, progress.Production!.Done);
            Assert.Equal(first.Next!.What, progress.Next);
            Assert.True(progress.PlanHours < first.BestHours);
            Assert.True(w.ItemSources(Coal).Single(s => s.Key == dense).Available);
            Load(2, 50, 100);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 2, TimeSpan.FromSeconds(10)));
            Assert.Equal("complete", w.Track().Status);
            var fresh = Wait(w, w.Start(request with { FromScratch = true }));
            Assert.Equal("MelvorBase:DenseCoal", Assert.Single(fresh.Stretches).RowId);
            Assert.True(fresh.BestHours < first.BestHours);
        }
        finally { File.Delete(path); }
    }
}
