using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public partial class CombatDropTests
{
    private const string IronAmmo = "MelvorBase:IronArrows", Red = "MelvorBase:RedSlime";
    private const string ShotKey = WorldCombat.EnemyPrefix + Red;

    private sealed class KillRates(params PlanCombatSource[] fights) : IWorldRates, IUpgradeSource
    {
        public string? SkillEntity(string key) => WorldCombat.Entity(key);
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => [];
        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot w, CombatTarget target) => WorldCombat.Fights(fights, target: target);
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string entity) => [];
    }

    private static PlanCombatSource Measured(CombatSetupInput input)
    {
        var run = CombatFight.Summarize(input, 500, 20);
        return new PlanCombatSource(input.Enemy.Id, input.Enemy.Id, run.KillsPerHour,
            run.XpBySkill, run.DropsPerHour, run.UsedPerHour) { Replay = run.Replay };
    }

    private static PlanCombatSource SlimeBow() => Measured(BowFight() with { Enemy = TestEnv.Data.Get("Enemy", Red)! });
    private static WorldGoal.Combat KillGoal(string enemy, int count) =>
        new(new CombatTarget(enemy, count, "kills", new HashSet<string> { enemy }, null, null));
    private static LoopOptions ShopKills => new() { FightShopping = ShopForFight, KillSupplies = new(Luck.Default) };

    [GameDataFact]
    public void Kill_orders_buy_once_keep_the_margin_and_reuse_it_for_the_next_goal()
    {
        var fight = SlimeBow();
        var rates = new KillRates(fight);
        var world = Start((IronAmmo, 51)) with { CurrentHitpoints = 990 };
        var first = EventLoop.Run(world, rates, ShotKey, KillGoal(Red, 50), new RunnablePolicy(), ShopKills);
        Assert.True(first.Reached);
        var step = Assert.Single(first.Merged());
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, step, Luck.Default));
        var ammo = Assert.Single(check.Items);
        Assert.True(check.Covered >= check.Chance * check.Samples);
        Assert.Equal(ammo.Ready - 51, Receipts(first)[IronAmmo]);
        Assert.Equal(0, Assert.Single(first.Events, e => e.Event is Converted).Hours);
        double expected = 50 / fight.KillsPerHour;
        Assert.Equal(expected, first.Hours, 8);
        Assert.Equal(fight.Costs[IronAmmo] * expected, step.Costs[IronAmmo], 8);
        double left = ammo.Ready + step.Gives[IronAmmo] - step.Costs[IronAmmo];
        Assert.Equal(left, first.End.Stock(IronAmmo), 8);

        var second = EventLoop.Run(first.End, rates, ShotKey, KillGoal(Red, 50), new RunnablePolicy(), ShopKills);
        Assert.True(second.Reached);
        Assert.Equal(ammo.Ready - Math.Floor(left), Receipts(second)[IronAmmo]);
        Assert.Equal(left + Receipts(second)[IronAmmo] + step.Gives[IronAmmo] - step.Costs[IronAmmo],
            second.End.Stock(IronAmmo), 8);
    }

    [GameDataFact]
    public void Kill_orders_stop_at_the_assignment_and_do_not_shop_in_a_gap()
    {
        const string master = "master";
        var fight = SlimeBow() with { Slayer = [new SlayerReward(master, 10, 2)] };
        var rates = new KillRates(fight);
        var world = Start((IronAmmo, 3)) with
        {
            CurrentHitpoints = 990,
            SlayerTasks = WorldSnapshot.Empty<SlayerTask>().Add(master, new(master, Red, 75, 50, false, false, [])),
        };
        var goal = KillGoal(Red, 50);
        goal = goal with { Target = goal.Target with { RequiresSlayer = true } };
        var run = EventLoop.Run(world, rates, ShotKey, goal, new RunnablePolicy(), ShopKills);
        Assert.False(run.Reached);
        var step = Assert.Single(run.Merged());
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, step, Luck.Default));
        Assert.Equal(25, check.Kills);
        Assert.Equal(Assert.Single(check.Items).Ready - 3, Receipts(run)[IronAmmo]);
        var gap = new AwayPeriod(0, 1) { InProgress = (new HoldPolicy(ShotKey, null), 0) };
        var away = ShopKills with { Away = [gap], HorizonHours = .5 };
        var offline = EventLoop.Run(world, rates, ShotKey, goal, new RunnablePolicy(), away);
        Assert.NotEmpty(offline.Stretches);
        Assert.False(offline.Reached);
        Assert.Empty(Receipts(offline));
    }

    [GameDataFact]
    public void Kill_orders_allow_previous_rune_drops_and_respect_free_inputs_and_missing_health()
    {
        const string rune = "MelvorBase:AirRune", mind = "MelvorBase:MindRune", enemy = "MelvorBase:MindGolbin";
        var data = TestEnv.Data;
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:AirStaff" };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        var fight = Measured(BowFight() with
        {
            PlayerMods = mods, Loadout = new(gear, "MelvorBase:Offensive", "MelvorBase:AirStrike", [], null),
            Enemy = data.Get("Enemy", enemy)!,
        });
        var rates = new KillRates(fight);
        var world = Start((rune, 197)) with { CurrentHitpoints = 990 };
        var options = ShopKills with { IsFree = id => id == mind };
        WorldRun Run(WorldSnapshot w, LoopOptions opts) => EventLoop.Run(w, rates, WorldCombat.EnemyPrefix + enemy,
            KillGoal(enemy, 100), new RunnablePolicy(opts.IsFree), opts);
        var plan = Run(world, options);
        Assert.True(plan.Reached);
        var step = Assert.Single(plan.Merged());
        var check = Assert.IsType<CombatStock>(CombatStock.Measure(990, step, Luck.Default));
        var line = Assert.Single(check.Items);
        Assert.Equal(rune, line.Item);
        Assert.True(line.Ready < step.Costs[rune]);
        Assert.Equal(line.Ready - 197, Assert.Single(Receipts(plan)).Value);
        Assert.Equal(line.Ready + step.Gives[rune] - step.Costs[rune], plan.End.Stock(rune), 8);
        var old = Run(world, options with { KillSupplies = null });
        var unknown = Run(world with { CurrentHitpoints = null }, options);
        Assert.Equal(Receipts(old), Receipts(unknown));
        Assert.Equal(old.End.Bank, unknown.End.Bank);
        Assert.Throws<OperationCanceledException>(() =>
            Run(world, options with { KillSupplies = new(Luck.Default, new CancellationToken(true)) }));
    }
}
