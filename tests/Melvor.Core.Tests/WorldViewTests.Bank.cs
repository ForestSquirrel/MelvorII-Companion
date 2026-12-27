// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Protecting_current_stock_collects_only_the_missing_ingredients_and_counts_owned_products()
    {
        var bank = new Dictionary<string, int> { [Steel] = 4, [IronOre] = 10, [Coal] = 30 };
        using var watch = SyntheticPlanner(out _, ListSave(bank: bank, locked: new HashSet<string> { Steel, IronOre }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("actions", "smithing", Rows: [Steel], Count: 3);
        double Gather(WorldPlanResultDto result, string id)
        {
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            return result.Stretches.Where(s => s.Production?.Main == false).SelectMany(s => s.Production!.Products)
                .Where(p => p.Item.Id == id).Sum(p => p.Quantity);
        }
        var useAll = Wait(w, w.Start(req));
        Assert.Null(useAll.ReservedBank);
        Assert.Equal(0, Gather(useAll, IronOre));
        Assert.Equal(0, Gather(useAll, Coal));
        var reserve = req with { ProtectLocked = true, Keep = new Dictionary<string, long> { [IronOre] = 2, [Coal] = 99 } };
        var both = Wait(w, w.Start(reserve));
        var held = both.ReservedBank!;
        Assert.Equal(30, held[Coal]);
        Assert.Equal(10, held[IronOre]);
        Assert.Equal(4, held[Steel]);
        Assert.Equal(held, w.Track().ReservedBank);
        Assert.True(Gather(both, IronOre) > 0);
        Assert.True(Gather(both, Coal) > 0);
        var partial = Wait(w, w.Start(req with { Keep = new Dictionary<string, long> { [IronOre] = 9 } }));
        Assert.InRange(Gather(partial, IronOre), double.Epsilon, Gather(both, IronOre) - 0.1);
        Assert.Equal(0, Gather(partial, Coal));
        Assert.True(useAll.BestHours < partial.BestHours && partial.BestHours < both.BestHours);
        var free = Wait(w, w.Start(reserve with { Whitelist = [Coal, IronOre] }));
        Assert.Equal(useAll.BestHours, free.BestHours);
        Assert.Equal(0, Gather(free, Coal));
        var have = new WorldPlanRequestDto("item", Item: Steel, Quantity: 4, ProtectLocked: true);
        var enough = Wait(w, w.Start(have));
        Assert.True(enough.Reached && !enough.Tracking);
        Assert.Equal(4, enough.ReservedBank![Steel]);
        Assert.Equal(4, enough.Production!.Done);
        Assert.Equal(0, enough.BestHours);
        var more = Wait(w, w.Start(have with { Quantity = 5 }));
        Assert.True(more.Tracking && more.Reached);
        Assert.Equal(4, more.Production!.Done);
        Assert.Equal(4, w.Track().Production!.Done);
        Assert.Equal(1, more.Stretches.Where(s => s.Production?.Main == true).Sum(s => s.Production!.Actions));
        var fresh = Wait(w, w.Start(have with { FromScratch = true, Quantity = 1 }));
        Assert.Equal(0, fresh.Production!.Done);
        Assert.Equal(4, fresh.ReservedBank![Steel]);
        Assert.True(fresh.Tracking && fresh.Reached && fresh.BestHours > 0);
        Assert.True(Gather(fresh, Coal) > 0);
        Assert.True(Gather(fresh, IronOre) > 0);
        foreach (var (id, amount) in new[] { (Coal, 0L), (Coal, -1L), (Coal, 1L + int.MaxValue), ("Missing:Coal", 10L) })
            Assert.Throws<InvalidOperationException>(() => w.Start(req with { Keep = new Dictionary<string, long> { [id] = amount } }));
    }

    [GameDataFact]
    public void Reserved_gear_is_available_only_when_the_bank_has_a_spare_copy()
    {
        const string item = "MelvorBase:MagicCowhide", weapon = "MelvorBase:ViciousStabsDagger";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [weapon] = 2 }, new HashSet<string> { weapon }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("drops", Item: item, Quantity: 3, FreeInputs: true,
            AlwaysBestLoadout: true, Loadout: new("none", "none", true));
        foreach (var request in new[] { req, req with { ProtectLocked = true },
            req with { Keep = new Dictionary<string, long> { [weapon] = 1 } }, req with { Keep = new Dictionary<string, long> { [weapon] = 2 } } })
        {
            bool usable = !request.ProtectLocked && request.Keep?.GetValueOrDefault(weapon) != 2;
            var plan = Wait(w, w.Start(request));
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            Assert.Equal(request.ProtectLocked ? 2L : request.Keep?.GetValueOrDefault(weapon) ?? 0L,
                plan.ReservedBank?.GetValueOrDefault(weapon) ?? 0L);
            CheckCowhideFights(plan, weapon, usable);
            Assert.Equal(usable, w.Track().CombatLoot?.Loadout?.Equipment.Values.Contains(weapon) == true);
        }
    }

    [GameDataFact]
    public void Auto_eat_replay_can_use_the_last_locked_meal_even_when_the_plan_protects_it()
    {
        const string skill = "MelvorBase:Thieving", food = "MelvorBase:CodSushi", id = "MelvorBase:StoneMason";
        using var watch = SyntheticPlanner(out var planner);
        var rates = new WorldPlanRates(planner, new PlanRequestDto([]));
        var raw = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(skill, new Flow(ExperienceTable.XpForLevel(78))),
            Food = WorldSnapshot.Empty<string>().Add(skill, food),
            Bank = WorldSnapshot.Empty<Flow>().Add(food, new Flow(1)),
            LockedBank = WorldSnapshot.Empty<long>().Add(food, 1),
        };
        var start = raw.ReserveStock(true, null);
        Assert.Equal(0, start.Stock(food));
        var rows = rates.Rows(start, "thieving");
        var row = rows.Single(r => r.RowId == id);
        Assert.True(row.Costs[food] > 0);
        Assert.False(EventLoop.HasInput(start, food, row.Costs[food], row.ActionsPerHour, true));
        Assert.True(EventLoop.HasInput(raw, food, row.Costs[food], row.ActionsPerHour, true));
        var safe = rows.Single(r => r.RowId == "MelvorBase:Citizen" && r.Meal?.KeepOne == true);
        Assert.Equal(food, EventLoop.MissingMeal(safe, start, null));
        Assert.Null(EventLoop.MissingMeal(safe, raw, null));
        var end = start with { Time = start.Time.AddHours(2 / row.Costs[food]), ReservedBank = WorldSnapshot.Empty<long>() };
        var replay = ProgressCheck.Of(start, end, rates, "thieving", id, null)!;
        Assert.Equal(1, replay.Run.Stretches.Sum(s => s.Costs.GetValueOrDefault(food)), 7);
        Assert.DoesNotContain(food, replay.Run.Stretches[^1].Costs);
    }

    [GameDataFact]
    public void Following_holds_the_original_amounts_and_spends_newly_gathered_locked_copies()
    {
        var character = Guid.NewGuid();
        var start = DateTime.UnixEpoch.AddYears(55);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int iron, int bars, bool locked)
        {
            var time = start.AddMinutes(minute);
            var bank = new Dictionary<string, int> { [IronOre] = iron, [Coal] = 100, [Steel] = bars };
            File.WriteAllBytes(path, ListSave(50, bank, locked ? new HashSet<string> { IronOre, Steel } : null, character, time));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 10, 4, true);
            var (w, _) = Setup(out _, source: watch);
            var req = new WorldPlanRequestDto("item", Item: Steel, Quantity: 6, ProtectLocked: true,
                Keep: new Dictionary<string, long> { [Coal] = 50 });
            var first = Wait(w, w.Start(req));
            Assert.True(first.Reached && first.Tracking, first.OutOfReach);
            Assert.Equal(4, w.Track().Production!.Done);
            Assert.Contains(first.Stretches, s => s.RowId == IronOre);
            WorldTrackDto Next(int minute, int iron, int bars, bool locked = true)
            {
                Load(minute, iron, bars, locked);
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == minute, TimeSpan.FromSeconds(10)));
                var track = w.Track();
                Assert.Equal(50, track.ReservedBank![Coal]);
                Assert.Equal(Math.Min(10, iron), track.ReservedBank[IronOre]);
                Assert.Equal(4, track.ReservedBank[Steel]);
                Assert.Equal(bars, track.Production!.Done);
                return track;
            }
            var stocked = Next(1, 15, 4);
            Assert.True(stocked.PlanHours < first.BestHours);
            Assert.Contains("Steel Bar", stocked.Next);
            var shortOfOre = Next(2, 8, 4, false);
            Assert.Contains("Iron Ore", shortOfOre.Next);
            Assert.Contains("Steel Bar", Next(3, 14, 5).Next);
            Assert.Equal("complete", Next(4, 12, 6).Status);
            var again = Wait(w, w.Start(req with { Quantity = 7 }));
            Assert.Equal(12, again.ReservedBank![IronOre]);
            Assert.Equal(6, again.ReservedBank[Steel]);
            Assert.Contains(again.Stretches, s => s.RowId == IronOre);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Bank_reserves_block_assembly_and_equipping_without_changing_the_actual_bank()
    {
        const string key = "MelvorBase:ThugChestKey", id = "MelvorBase:ThievingTask92";
        var req = new WorldPlanRequestDto("skilltask", TaskId: id);
        foreach (bool whole in new[] { false, true })
        {
            var bank = whole ? new Dictionary<string, int> { [key] = 1 }
                : new Dictionary<string, int> { [key + "HalfA"] = 1, [key + "HalfB"] = 1 };
            string blocked = whole ? key : key + "HalfA";
            using var watch = SyntheticPlanner(out _, FormatTests.SyntheticSave(version: 34, bankItems: bank,
                locked: new HashSet<string> { blocked }));
            var (w, _) = Setup(out _, source: watch);
            var enough = Wait(w, w.Start(req));
            Assert.True(enough.Tracking && enough.Reached && enough.BestHours == 0, enough.OutOfReach);
            var reserve = Wait(w, w.Start(req with { ProtectLocked = true }));
            Assert.Equal(1, reserve.ReservedBank![blocked]);
            Assert.True(!reserve.Reached || reserve.BestHours > 0);
            Assert.Equal(1, watch.Current!.ReadBank()[blocked]);
        }
    }
}
