// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class HerdTests
{
    private const string Cow = "MelvorBase:Cow", Sheep = "MelvorBase:Sheep", First = "MelvorBase:Land1";
    private const string Yew = "MelvorBase:YewLog", Bars = "MelvorBase:DawnsteelBar";
    private const string Pasture = "MelvorBase:CowSheepEnclosure";
    private static readonly DateTime Epoch = DateTime.UnixEpoch;

    private sealed class Model
    {
        private readonly Lookups _lk = new(TestEnv.Data, TestEnv.Index);
        private readonly CalcView _calc;
        public WorldSkillTasks Tasks { get; }

        public Model()
        {
            _calc = new CalcView(_lk, null);
            Tasks = new WorldSkillTasks(_lk, _calc, new MasteryView(_lk, null, new EnemyView(_lk, new ItemView(_lk, null))));
        }

        public WorldRun Run(WorldSnapshot w, int task, PlanLists? lists = null)
        {
            var resolved = Tasks.Resolve(w, new("skilltask", TaskId: "MelvorBase:RanchingTask" + task));
            var supplies = new SavedSupplies(new Dictionary<string, string>(), new WorldFarmRates(_lk, _calc),
                new WorldRanchRates(_lk, _calc), lists ?? PlanLists.None, x => x, x => x);
            return Assert.IsType<RanchGoal>(resolved.Goal(w)).Forecast(w, supplies);
        }
    }

    private static WorldSnapshot World(int level, long gp) => new()
    {
        Time = Epoch,
        Xp = WorldSnapshot.Empty<Flow>().Add(Ranching.Entity, ExperienceTable.XpForLevel(level)),
        Currencies = WorldSnapshot.Empty<Flow>().Add(UnitCosts.Gold, gp),
        RanchClock = new(null, null, null, null),
    };

    private static RanchingLandSave Land(string land, string tier, int cows, int sheep = 0)
    {
        RanchingAnimalSave Adult(string species) => new(species, false, 1, .6, .9, false, 1, species + "Adult", [], 300, 0);
        return new(land, true, Pasture + tier, .6,
            [.. Enumerable.Repeat(Adult(Cow), cows), .. Enumerable.Repeat(Adult(Sheep), sheep)], [Cow], [])
            { AnimalTick = Epoch.AddSeconds(12) };
    }

    [GameDataFact]
    public void Every_herd_trigger_fits_one_legal_enclosure_and_pays_for_land_construction_and_animals()
    {
        var model = new Model();
        var w = World(99, 50000000);
        var data = TestEnv.Data;
        w = w with
        {
            Bank = w.Bank.AddRange(data.OfType("RanchingEnclosure").SelectMany(e =>
                    e.Json.GetProperty("Costs").GetProperty("Items").EnumerateArray().Select(i => i.GetProperty("Item").GetString()!))
                .Distinct().Select(id => KeyValuePair.Create(id, new Flow(10000)))),
            ShopPurchases = w.ShopPurchases.Add("MelvorBase:GrainMill", 1),
            Statistics = w.Statistics.Add("MelvorBase:HuntingAnimalSpeciesTrapped|MelvorBase:TameElk", 1)
                .Add("MelvorBase:HuntingAnimalSpeciesTrapped|MelvorBase:TameCaribou", 1)
                .Add("MelvorBase:EnemyTasksCompleted|MelvorBase:Wolf", 1),
        };
        var attached = new MasteryGuild(data).AnalyzeSkill(Ranching.Entity, w.GuildTasks, w.State(data))!.Tasks;
        var triggers = attached.Where(t => t.HasTrigger && data.Get("MasteryGuildTask", t.TaskId)!.Json
            .GetProperty("TriggerGoal").GetProperty("Type").GetString() == "MelvorBase:RanchingSameAnimalCount").ToList();
        Assert.Equal(30, triggers.Count);
        foreach (var t in triggers)
        {
            var target = data.Get("MasteryGuildTask", t.TaskId)!.Json.GetProperty("TriggerGoal").GetProperty("Data");
            var animal = target.GetProperty("Animal").GetString()!;
            int size = target.GetProperty("MinimumCount").GetInt32();
            Assert.True(target.GetProperty("SameEnclosure").GetBoolean());
            var task = model.Tasks.Resolve(w, new("skilltask", TaskId: t.TaskId));
            Assert.Equal(size, task.Info.HerdSize);
            Assert.Equal(animal, task.Info.Animal!.Id);
            Assert.Equal(1, task.Info.Max);
            var run = model.Run(w, int.Parse(t.TaskId.Split("Task")[1]));
            Assert.True(run.Reached, (run.Events[^1].Event as Stuck)?.Why);
            var land = Assert.Single(run.End.Pastures).Value;
            Assert.True(land.Purchased);
            Assert.Equal(First, land.Land);
            var tier = data.Get("RanchingEnclosure", land.Enclosure!)!.Json;
            Assert.True(tier.GetProperty("AnimalLimit").GetInt32() >= size);
            Assert.Contains(tier.GetProperty("Animals").EnumerateArray(), x => x.GetString() == animal);
            Assert.Equal(size, land.Animals.Count);
            Assert.All(land.Animals, a => Assert.Equal(animal, a.Animal));
            Assert.Equal(0, task.Work!.Read(run.End));
            var steps = run.Events.Where(e => e.Supply?.Manual == true).ToArray();
            Assert.Equal(3, steps.Length);
            Assert.Equal(5000, steps[0].Supply!.Currencies[UnitCosts.Gold]);
            foreach (var cost in tier.GetProperty("Costs").GetProperty("Items").EnumerateArray())
                Assert.Equal(cost.GetProperty("Quantity").GetDouble(), steps[1].Supply!.Costs[cost.GetProperty("Item").GetString()!]);
            var price = data.Get("RanchingAnimal", animal)!.Json.GetProperty("PurchaseCosts")
                .GetProperty("Currencies")[0].GetProperty("Quantity").GetDouble();
            Assert.Equal(50000000 - 5000 - size * price, run.End.Currencies[UnitCosts.Gold].Value);
            Assert.Equal(1, steps[2].Supply!.TaskProgress);
        }
    }

    [GameDataFact]
    public void Two_smaller_herds_do_not_count_together_and_a_direct_upgrade_keeps_the_other_animals()
    {
        var model = new Model();
        var w = World(65, 96000);
        // Five cows in either pasture. Two sheep in the first, four in the second.
        w = w with
        {
            Pastures = w.Pastures.Add(First, Land(First, "VI", 5, 2))
                .Add("MelvorBase:Land2", Land("MelvorBase:Land2", "VII", 5, 4)),
            Bank = w.Bank.Add(Yew, 1500).Add(Bars, 200).Add("MelvorBase:Pumpkin", 3),
        };
        var run = model.Run(w, 205);
        Assert.True(run.Reached);
        var first = run.End.Pastures[First];
        Assert.Equal(Pasture + "VIII", first.Enclosure);
        Assert.Equal(2, first.Animals.Count(a => a.Animal == Sheep));
        Assert.Equal(9, first.Animals.Count(a => a.Animal == Cow));
        Assert.Same(w.Pastures["MelvorBase:Land2"], run.End.Pastures["MelvorBase:Land2"]);
        Assert.Equal(1, first.Maintenance);
        Assert.Contains(Cow, first.AutoBuy);
        Assert.Equal(0, run.End.Stock(Yew));
        Assert.Equal(0, run.End.Stock(Bars));
        Assert.Equal(0, run.End.Stock("MelvorBase:Pumpkin"));
        Assert.Equal(0, run.End.Currencies[UnitCosts.Gold].Value);
        Assert.Equal(3, run.Events[1].Supply!.Costs["MelvorBase:Pumpkin"]);
        Assert.Equal(2, run.Events.Count(e => e.Supply?.Manual == true));
        Assert.Equal(Epoch.AddSeconds(12).AddMinutes(192 * 60 - 1), first.Animals[^1].DiesAt);
    }

    [GameDataFact]
    public void Herd_costs_respect_free_excluded_and_protected_stock_without_partial_purchases()
    {
        var model = new Model();
        var w = World(65, 96000);
        w = w with
        {
            Pastures = w.Pastures.Add(First, Land(First, "VI", 5, 2)),
            Bank = w.Bank.Add(Yew, 1500).Add(Bars, 200),
            LockedBank = w.LockedBank.Add(Yew, 300),
        };
        w = w.ReserveStock(true, new Dictionary<string, long> { [Bars] = 50 });
        var blocked = model.Run(w, 205);
        Assert.False(blocked.Reached);
        Assert.Same(w, blocked.End);
        var targets = Assert.IsType<Stuck>(blocked.Events[^1].Event).StockTargets!;
        Assert.Equal(1800, targets[Yew]);
        Assert.Equal(250, targets[Bars]);
        var excluded = model.Run(w, 205, new PlanLists(new HashSet<string>(), new HashSet<string> { Bars }));
        Assert.False(excluded.Reached);
        var free = model.Run(w, 205, new PlanLists(new HashSet<string> { Yew, Bars }, new HashSet<string>()));
        Assert.True(free.Reached);
        Assert.Equal(w.OwnedStock(Yew), free.End.OwnedStock(Yew));
        Assert.Equal(w.OwnedStock(Bars), free.End.OwnedStock(Bars));
        Assert.Equal(0, free.End.Currencies[UnitCosts.Gold].Value);
    }

    [GameDataFact]
    public void Animal_and_enclosure_unlocks_still_apply_with_free_materials()
    {
        var model = new Model();
        var free = TestEnv.Data.OfType("RanchingEnclosure").SelectMany(e =>
            e.Json.GetProperty("Costs").GetProperty("Items").EnumerateArray().Select(i => i.GetProperty("Item").GetString()!)).ToHashSet();
        string Why(WorldSnapshot w, int task) =>
            Assert.IsType<Stuck>(model.Run(w, task, new PlanLists(free, new HashSet<string>())).Events[^1].Event).Why;
        var max = World(99, 50000000);
        Assert.Contains("Grain Mill", Why(max, 202));
        Assert.Contains("Elk", Why(max, 222));
        Assert.Contains("Wolf", Why(max, 225));
        Assert.Contains("Ranching 15", Why(World(14, 50000000), 204));
        Assert.Contains("Ranching 94", Why(World(90, 50000000), 206));
    }
}
