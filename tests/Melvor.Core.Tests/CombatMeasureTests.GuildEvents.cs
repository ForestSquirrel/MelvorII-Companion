// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class CombatMeasureTests
{
    private static PlanCombatSource EventsFight => Base with
    {
        Guild = new(AutoEat: 60, Lifesteal: 30, Bleed: 200, Stuns: 3, Ward: 150),
        FoodHp = new(80, "stew", 20), Style = Melee, Stance = Slash,
    };

    [GameDataFact]
    public void Event_goals_use_enemy_level_base_ward_and_the_required_player_style()
    {
        var data = TestEnv.Data;
        var lk = new Lookups(data, TestEnv.Index);
        var enemyView = new EnemyView(lk, new ItemView(lk, null));
        var mastery = new MasteryView(lk, null, enemyView);
        var enemies = data.OfType("Enemy").Where(e => lk.Locations.AreasOf(e.Id).Count > 0)
            .Select(e => new
            {
                e.Id,
                Level = enemyView.CombatLevel(e),
                Ward = CombatModel.Compute(data, CombatFight.EnemySetup(e,
                    CombatFight.EnemyStances(e)[0].Stance, new Modifiers.ModifierSet())).BaseMaxWard
            }).ToArray();
        var tasks = mastery.CombatTasks();
        var events = tasks.Values.Where(t => GuildFightRates.Supports(t.Fight.Measure)).ToList();
        Assert.Equal(66, events.Count);
        foreach (var t in events)
        {
            Assert.Null(t.Unsupported);
            Assert.Null(mastery.CombatGoal(t.Counter.TaskId));
            Assert.NotEmpty(t.Fight.Enemies);
            var d = data.Get("MasteryGuildTask", t.Counter.TaskId)!.Json.GetProperty("Goal").GetProperty("Data");
            var filter = d.GetProperty("Conditions")[0].GetProperty("Data");
            if (t.Fight.Measure == "stuns")
            {
                Assert.Equal(filter.GetProperty("Style").GetString(), t.Fight.Style);
                Assert.Equal("MelvorBase:Stun", d.GetProperty("Effect").GetString());
                continue;
            }
            Assert.Null(t.Fight.Style);
            if (t.Fight.Measure == "bleed") Assert.Equal("MelvorBase:Bleed", d.GetProperty("CombatEffect").GetString());
            var stat = t.Fight.Measure == "ward" ? "Ward" : "CombatLevel";
            int lo = filter.GetProperty("Min" + stat).GetInt32(), hi = filter.GetProperty("Max" + stat).GetInt32();
            var expected = enemies.Where(e =>
            {
                var value = stat == "Ward" ? e.Ward : e.Level;
                return value >= lo && value <= hi;
            }).Select(e => e.Id);
            Assert.Equal(expected.Order(), t.Fight.Enemies.Order());
        }
        var picker = new WorldCombatTasks(lk, mastery);
        const string id = "MelvorBase:HitpointsTask90";
        var start = Start();
        var noFood = picker.Unfinished(start).Single(t => t.Id == id);
        Assert.Contains("Select food", noFood.Unavailable);
        var fed = start with { Food = start.Food.Add(Combat, "MelvorBase:Lasagna") };
        var task = picker.Resolve(fed, new WorldPlanRequestDto("task", TaskId: id));
        Assert.Equal("autoEat", task.Goal.Target.Measure);
        Assert.Equal("MelvorBase:Lasagna", task.Info.CombatFood!.Id);
        Assert.Null(task.Info.Unavailable);
        Assert.Throws<InvalidOperationException>(() => WorldView.EnemyTarget(data,
            new WorldPlanRequestDto("kills", Enemy: "MelvorBase:Golbin", Count: 1, Measure: "stuns")));
    }

    [Theory]
    [InlineData("autoEat", 60)]
    [InlineData("lifesteal", 30)]
    [InlineData("bleed", 200)]
    [InlineData("stuns", 3)]
    [InlineData("ward", 150)]
    public void The_Guild_counter_alone_earns_replay_progress_for_combat_events(string measure, double rate)
    {
        var goal = Guild("A", 2 * rate, measure);
        var f = EventsFight;
        var config = f.Config("gear", f.Style, f.Stance, null);
        Assert.Equal(rate, CombatSchedule.Rate(config, goal.Target));
        Assert.Equal(0, CombatSchedule.Rate(config with { Guild = default }, goal.Target));
        Assert.Equal(0, CombatSchedule.Rate(config, goal.Target with { Style = Magic }));
        Assert.Null(WorldCombat.Counter(goal.Target));
        var rates = new PlanRatesWorld(new Rates(f));
        var tracker = new PlanTracker(rates, new AnyUpgrades(), WorldCombat.TaskPrefix + "A", goal, new RunnablePolicy());
        Observation At(double hour, double earned)
        {
            var obs = Save(hour, "EnemyKilled", 10000 * hour, offline: hour);
            var w = obs.World with { Bank = Start(("stew", 20), ("pie", 100)).Bank };
            return obs with { World = w with { GuildTasks = w.GuildTasks.Add("A", new(earned, false, false)) } };
        }
        Assert.Equal(2, tracker.Adopt(At(0, 0), []).PlanHours, 8);
        Assert.Equal(2, tracker.Observe(At(1, 0)).PlanHours, 8);
        Assert.Equal(1, tracker.Observe(At(2, rate)).PlanHours, 8);
        Assert.Equal(rate, tracker.CombatDone);
        Assert.False(tracker.Complete);
        Assert.True(tracker.Observe(At(3, rate * 2)).Has(InterruptKind.Milestone));
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void A_shared_fight_pays_for_the_simulated_food_once_and_credits_both_kinds_of_healing()
    {
        var goals = new PairedFights(Guild("A", 60, "lifesteal"), Guild("B", 120, "autoEat"));
        var result = SolvePair(goals, Start(("stew", 8), ("pie", 100)), EventsFight);
        Assert.True(result.CanShare);
        var r = result.Search.Best;
        Assert.True(r.Reached);
        Assert.Equal(2, r.Hours, 8);
        Assert.Equal(0, r.End.Stock("stew"), 8);
        Assert.Equal(100, r.End.Stock("pie"), 8);
        Assert.Equal(40, r.End.Stock("ore"), 8);
        var only = Assert.Single(r.Merged());
        Assert.Equal(60, only.CombatAdvances!["A"]);
        Assert.Equal(120, only.CombatAdvances!["B"]);
        Assert.Equal(8, only.Costs["stew"]);
        Assert.Equal(20, only.Actions);
    }

    [Fact]
    public void Auto_Eat_respects_the_locked_food_switch_and_does_not_replace_the_measured_meal()
    {
        var goal = Guild("A", 60, "autoEat");
        var bank = Start(("stew", 5), ("pie", 100)) with { LockedBank = WorldSnapshot.Empty<long>().Add("stew", 5) };
        WorldRun Run(bool protect, double hp) =>
            EventLoop.Run(bank.ReserveStock(protect, null),
                new PlanRatesWorld(new Rates(EventsFight with { FoodHp = new(hp, "stew", 20) })),
                WorldCombat.TaskPrefix + "A", goal, new RunnablePolicy());
        Assert.False(Run(true, 80).Reached);
        var paid = Run(false, 80);
        Assert.True(paid.Reached);
        Assert.Equal(1, paid.End.Stock("stew"), 8);
        Assert.Equal(100, paid.End.Stock("pie"), 8);
        Assert.False(Run(true, 0).Reached);
        var kept = Run(false, 0);
        Assert.True(kept.Reached);
        Assert.Equal(5, kept.End.Stock("stew"), 8);
    }
}
