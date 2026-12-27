// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class CombatMeasureTests
{
    private const string Camp = "MelvorBase:HobgolbinCamp", Chief = "MelvorBase:GhelbaktheHobChief";

    [GameDataFact]
    public void Dungeon_tasks_name_the_guaranteed_boss_and_check_access_and_style()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var mastery = new MasteryView(lk, null, new EnemyView(lk, new ItemView(lk, null)));
        var tasks = new WorldCombatTasks(lk, mastery);
        var bosses = mastery.CombatTasks().Values.Where(t => t.Fight.Dungeon is not null).ToList();
        Assert.Equal(105, bosses.Count);
        Assert.Equal(12, bosses.Select(t => t.Fight.Dungeon!.Id).Distinct().Count());
        foreach (var t in bosses)
        {
            var dungeon = t.Fight.Dungeon!;
            Assert.Null(t.Unsupported);
            Assert.Equal(dungeon.Id, WorldDungeons.ForBoss(lk, Assert.Single(t.Fight.Enemies))!.Id);
            Assert.Equal(dungeon.Boss, t.Fight.Enemies[0]);
            var data = lk.Data.Get("MasteryGuildTask", t.Counter.TaskId)!.Json.GetProperty("Goal").GetProperty("Data");
            Assert.Equal(data.GetProperty("Enemy").GetString(), dungeon.Boss);
            if (dungeon.TimeMs is not null)
            {
                Assert.Equal(data.GetProperty("TimeMS").GetInt32(), dungeon.TimeMs);
                Assert.Equal(1, t.Counter.Max);
                Assert.Null(mastery.CombatGoal(t.Counter.TaskId));
            }
            else Assert.NotNull(t.Fight.Style);
        }
        Assert.Null(WorldDungeons.ForBoss(lk, "MelvorBase:Golbin"));
        var req = new WorldPlanRequestDto("task", TaskId: "MelvorBase:MagicTask121", Luck: "Paranoid");
        const string stat = "MelvorBase:CombatEnemyKilled|MelvorBase:Hobgolbin";
        var locked = Start() with { Statistics = WorldSnapshot.Empty<double>().Add(stat, 14) };
        var task = tasks.Unfinished(locked).Single(t => t.Id == req.TaskId);
        Assert.Contains("Hobgolbin Camp", task.Unavailable);
        Assert.Equal(0, task.OpenEnemies);
        Assert.Throws<InvalidOperationException>(() => tasks.Resolve(locked, req));
        var open = locked with { Statistics = locked.Statistics.SetItem(stat, 15) };
        var (goal, info) = tasks.Resolve(open, req);
        Assert.Null(info.Unavailable);
        Assert.Equal(Camp, info.Dungeon!.Id);
        Assert.Equal(17610, info.TimeLimitMs);
        Assert.Equal(new DungeonTarget(Camp, Chief, 17610) { Chance = 0.99 }, goal.Target.Dungeon);
        Assert.Null(goal.Target.Style);
        Assert.Null(WorldCombat.Counter(goal.Target));
        var pair = tasks.ResolvePair(open, req with { SecondTaskId = "MelvorBase:MagicTask119" });
        Assert.All(pair.Goal.Tasks, t => Assert.Equal(0.99, t.Target.Dungeon!.Chance));
        Assert.Equal(2, pair.Goal.Searches.Count);
        var ranged = tasks.Resolve(open, req with { TaskId = "MelvorBase:RangedTask144" }).Goal;
        var magic = tasks.Resolve(open, req with { TaskId = "MelvorBase:MagicTask118" }).Goal;
        Assert.Equal("MelvorBase:Ranged", ranged.Target.Style);
        Assert.Equal(1, PairedFights.CommonEnemies(goal.Target, ranged.Target));
        Assert.Equal(0, PairedFights.CommonEnemies(magic.Target, ranged.Target));
    }

    [GameDataFact]
    public void Wurm_hunt_requires_levels_technique_and_an_equipped_lure_in_the_original_slot()
    {
        var data = TestEnv.Data;
        var area = data.Get("Dungeon", "MelvorBase:WurmHunt")!;
        const string slot = "MelvorBase:CombatUtility1", lure = "MelvorBase:WurmLure";
        var high = new Flow(ExperienceTable.XpForLevel(92));
        var w = Start((lure, 1)) with
        {
            Xp = WorldSnapshot.Empty<Flow>().Add("MelvorBase:Hunting", high).Add("MelvorBase:Agility", high),
            Techniques = WorldSnapshot.Empty<Flow>().Add("MelvorBase:Balancing", new(MoreProgressReader.TechniqueXpFor(36))),
        };
        Assert.Null(WorldDungeons.Pins(area, w, w.State(data)));
        var equipped = w with { Toolbelts = w.Toolbelts.Add(Combat, WorldSnapshot.Empty<ToolSlot>().Add(slot, new(lure, 1))) };
        var pins = WorldDungeons.Pins(area, equipped, equipped.State(data))!;
        Assert.Equal(lure, pins[CombatOptimizer.ToolbeltPrefix + slot]);
        var low = equipped with { Techniques = equipped.Techniques.Clear() };
        Assert.Null(WorldDungeons.Pins(area, low, low.State(data)));
        low = equipped with { Xp = equipped.Xp.Remove("MelvorBase:Hunting") };
        Assert.Null(WorldDungeons.Pins(area, low, low.State(data)));
    }

    [GameDataFact]
    public void Boss_ticks_begin_at_the_previous_waves_death_and_costs_include_the_whole_dungeon()
    {
        var data = TestEnv.Data;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var loadout = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:DragonSword" },
            "MelvorBase:Slash", null, [], null);
        var mods = new ModifierSet();
        var input = new CombatSetupInput(data, levels, loadout, mods, data.Get("Enemy", "MelvorBase:Golbin")!,
            data.Get("Dungeon", Camp)!, new CombatFood("MelvorBase:Shark", null, mods));
        var sim = new CombatEngine(input, 3);
        var ticks = new List<long>();
        sim.Run(e =>
        {
            if (ticks.Count < e.Tally.Kills) ticks.Add(e.Tick);
            return e.Tally.Dungeons == 20;
        }, (long)(20 * CombatEngine.TicksPerHour));
        Assert.Equal(100, ticks.Count);
        Assert.Equal(0, sim.Tally.Deaths);
        var run = CombatFight.Summarize(input, 20, 20, 3, recordHits: true);
        var rates = run.Dungeon!;
        Assert.Equal(Camp, rates.Id);
        Assert.Equal(20, rates.Count(Chief));
        Assert.Equal(0, rates.Count("MelvorBase:Golbin"));
        var bossTicks = Enumerable.Range(1, 20).Select(i => ticks[i * 5 - 1] - ticks[i * 5 - 2]).ToArray();
        foreach (long time in bossTicks)
        {
            int limit = (int)Math.Ceiling(time * CombatEngine.TickMs);
            foreach (int ms in new[] { limit - 1, limit })
                Assert.Equal(bossTicks.Count(t => t * CombatEngine.TickMs <= ms), rates.Count(Chief, ms));
        }
        Assert.Equal(sim.Tally.Hours, run.Hours);
        Assert.Equal(20 / run.Hours, rates.PerHour(Chief), 8);
        Assert.Equal(run.DungeonsPerHour, rates.PerHour(Chief), 8);
        Assert.Equal(run.KillsPerHour, 5 * rates.PerHour(Chief), 8);
        Assert.Equal(run.DungeonsPerHour, run.DropsPerHour["MelvorBase:HobgolbinChest"], 8);
        Assert.Equal(sim.Tally.FoodEaten / run.Hours, run.FoodPerHour, 8);
        Assert.Equal(sim.Tally.Xp.Values.Sum() / run.Hours, run.XpPerHour, 8);
    }

    private static PlanCombatSource BossFight => Base with
    {
        Dungeon = new DungeonRates(Camp, [(Enemy, 600), (Enemy, 601)], 0.2), Style = Melee, Stance = Stab,
        FightArea = Camp, Costs = D(("rune", 20)), XpPerHour = D(),
    };

    private static WorldGoal.Combat BossTask(string id, int? limit = 10000, double chance = .84, int count = 1, string? style = null)
    {
        var t = Guild(id, count, style: style);
        return t with { Target = t.Target with { Dungeon = new(Camp, Enemy, limit) { Chance = limit is null ? null : chance } } };
    }

    [Theory]
    [InlineData(0.5, 1)]
    [InlineData(0.84, 3)]
    [InlineData(0.9, 4)]
    [InlineData(0.95, 5)]
    [InlineData(0.99, 7)]
    public void Dungeon_deadlines_count_inclusive_ticks_and_charge_whole_attempts(double chance, int clears)
    {
        var t = BossTask("A", chance: chance);
        var config = BossFight.Config("set", Melee, Stab, null);
        Assert.Equal(5, t.Target.Dungeon!.Rate(config.Dungeon));
        Assert.Equal(0, CombatSchedule.Rate(config, BossTask("A", 9999).Target));
        Assert.Equal(10, CombatSchedule.Rate(config, BossTask("A", 10017).Target));
        Assert.Equal(10, CombatSchedule.Rate(config, BossTask("A", null).Target));
        Assert.Equal(0, CombatSchedule.Rate(config, BossTask("A", style: Magic).Target));
        Assert.Equal(0, CombatSchedule.Rate(config, Guild("plain", 1).Target));
        Assert.Equal(0, CombatSchedule.Rate(config with { Dungeon = null }, t.Target));
        Assert.Equal(0, CombatSchedule.Rate(config with { Dungeon = new("T:Other", [(Enemy, 1)], 1) }, t.Target));
        Assert.Equal(0, CombatSchedule.Rate(config with { Dungeon = new(Camp, [(Bat, 1)], 1) }, t.Target));
        var rates = new PlanRatesWorld(new Rates(BossFight with { GoldPerHour = 1500 }));
        WorldRun Run(int stock) => EventLoop.Run(Start(("rune", stock)), rates, WorldCombat.TaskPrefix + "A", t,
            new RunnablePolicy(), new LoopOptions { WholeActions = true });
        var r = Run(2 * clears);
        Assert.True(r.Reached);
        Assert.Equal(clears / 10d, r.Hours, 8);
        var stretch = Assert.Single(r.Merged());
        Assert.Equal(clears, stretch.Actions);
        Assert.Equal(1, stretch.FightProgress!.Value, 8);
        Assert.Equal(2 * clears, stretch.Costs["rune"], 8);
        Assert.Equal(2 * clears, stretch.Gives["ore"], 8);
        Assert.Equal(150 * clears, r.End.Currencies[UnitCosts.Gold].Value, 8);
        Assert.Equal(2, stretch.Dungeon!.Samples);
        Assert.Equal(new BossDeadline("A", 10000, 1, chance), Assert.Single(stretch.Dungeon.Deadlines));
        Assert.False(Run(2 * clears - 1).Reached);
    }

    [Fact]
    public void Dungeon_pairs_share_the_approach_and_apply_both_timers_to_their_own_tasks()
    {
        var w = Start(("rune", 6));
        var rates = new PlanRatesWorld(new Rates(BossFight));
        var opts = new SearchOptions { Loop = new LoopOptions { WholeActions = true } };
        foreach (var first in new[] { BossTask("A", 10017), BossTask("A", null, count: 2, style: Melee) })
        {
            var tasks = new PairedFights(first, BossTask("B"));
            var plan = CombatLoop.PlanPair(w, rates, PairKey, tasks, opts);
            Assert.True(plan.CanShare);
            var run = plan.Search.Best;
            Assert.True(run.Reached);
            Assert.Equal(.3, run.Hours, 8);
            Assert.Equal(0, run.End.Stock("rune"), 8);
            Assert.All(tasks.Tasks, t => Assert.True(run.End.GuildTasks[t.Target.GoalId].GoalComplete));
            var both = run.Stretches.First(s => s.Dungeon is not null);
            var timers = both.Dungeon!.Deadlines;
            Assert.Equal(1, timers.Single(d => d.GoalId == "B").InTime);
            if (first.Target.Dungeon!.TimeMs is not null)
                Assert.Equal(2, timers.Single(d => d.GoalId == "A").InTime);
            else Assert.Single(timers);
            Assert.All(run.Merged(), s => Assert.Equal(s.Dungeon!.Deadlines.Count,
                s.CombatAdvances!.Keys.Count(g => tasks.Tasks.Single(t => t.Target.GoalId == g).Target.Dungeon!.TimeMs.HasValue)));
            Assert.Equal(1, run.Stretches.Sum(s => s.CombatAdvances?.GetValueOrDefault("B") ?? 0), 8);
        }
    }

    [Fact]
    public void Following_a_dungeon_reads_only_saved_Guild_progress_and_checks_the_dungeon_and_style()
    {
        string style = Melee;
        var fight = BossFight with { Costs = D() };
        var tracker = new PlanTracker(new PlanRatesWorld(new Rates(fight)), new AnyUpgrades(), WorldCombat.TaskPrefix + "A",
            BossTask("A", style: Melee), new RunnablePolicy(), new TrackerOptions
            {
                Search = new() { Loop = new() { WholeActions = true } }, DungeonStyle = _ => style,
                Fight = (_, _) => throw new InvalidOperationException("No single enemy is selected inside a dungeon."),
            });
        Observation At(double hour, string dungeon = Camp, bool paused = false, bool done = false)
        {
            var s = Save(hour, "EnemyKilled", hour * 1000, offline: hour);
            return new(s.World with { GuildTasks = s.World.GuildTasks.Add("A", new(0, done, false)) }, Combat, null)
                { Combat = new(null, null, dungeon, paused) };
        }
        Assert.Equal(.3, tracker.Adopt(At(0), []).PlanHours, 8);
        var same = tracker.Observe(At(.1));
        Assert.False(same.Has(InterruptKind.Deviation));
        Assert.Equal(.3, same.PlanHours, 8);
        Assert.Equal(0, tracker.CombatDone);
        Assert.True(tracker.Observe(At(.2, paused: true)).Has(InterruptKind.Deviation));
        Assert.True(tracker.Observe(At(.3, "T:Other")).Has(InterruptKind.Deviation));
        style = Magic;
        Assert.True(tracker.Observe(At(.4)).Has(InterruptKind.Deviation));
        Assert.False(tracker.Complete);
        var final = tracker.Observe(At(.5, done: true));
        Assert.True(final.Has(InterruptKind.Milestone));
        Assert.True(tracker.Complete);
        Assert.Equal(1, tracker.CombatDone);
        Assert.Equal(0, final.PlanHours);
    }

    [Fact]
    public void Dungeon_shortage_shows_the_first_full_clears_cost_and_respects_free_and_reserved_inputs()
    {
        var world = Start(("rune", 12)) with { LockedBank = WorldSnapshot.Empty<long>().Add("rune", 12) };
        var rows = WorldCombat.Fights([BossFight], target: BossTask("A").Target);
        Assert.Null(WorldDungeons.Shortfall(world, rows, null, x => x));
        var reserved = world.ReserveStock(true, null);
        var reason = WorldDungeons.Shortfall(reserved, rows, null, x => x);
        Assert.Contains("rune (2 needed, 0 available)", reason);
        Assert.Null(WorldDungeons.Shortfall(reserved, rows, x => x == "rune", x => x));
    }
}
