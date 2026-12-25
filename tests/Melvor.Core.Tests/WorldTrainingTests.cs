using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public class WorldTrainingTests
{
    private const string Ranged = "MelvorBase:Ranged", Hp = TrainingObjective.Hitpoints, Weapon = "MelvorBase:Weapon";
    private const string Enemy = "Test:Wisp", Bow = "Test:Bow", Crossbow = "Test:Crossbow";
    private static readonly double LevelTwo = ExperienceTable.XpForLevel(2);

    private sealed class Rates(Func<WorldSnapshot, IReadOnlyList<PlanRow>> rows) : IWorldRates
    {
        public string? SkillEntity(string key) => WorldCombat.Entity(key);
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => rows(w);
    }

    private static PlanRow Fight(string weapon = Bow, double speed = 1, string enemy = Enemy, double side = 0, string? ammo = null)
    {
        Dictionary<string, double> costs = ammo is null ? [] : new() { [ammo] = 100 };
        var xp = LevelTwo * speed;
        var run = new RunSummary(10, 0, xp + side, new Dictionary<string, double> { [Ranged] = xp, [Hp] = side },
            0, 0, 0, 0, costs, new Dictionary<string, double>(), new Dictionary<string, double>(), 1, null);
        var setup = new OptimizerCandidate(new Dictionary<string, string> { [Weapon] = weapon }, new Dictionary<string, string>(), [],
            null, "Accurate", null, run, 0, 0);
        return new PlanRow("fight:" + Ranged, enemy, true, 0, xp, 10, new Dictionary<string, double>(), costs, weapon)
        {
            EnemyId = enemy, XpTo = new Dictionary<string, double> { [Hp] = side }, Training = setup, FightLoadout = weapon,
        };
    }

    private static WorldSnapshot Start => new()
    {
        Time = new DateTime(2026, 12, 25, 1, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Ranged, default).Add(Hp, default),
        Worn = WorldSnapshot.Empty<WornSlot>().Add(Weapon, new WornSlot(Bow, 1, false)),
    };

    [Theory]
    [InlineData(Enemy)]
    [InlineData("Test:Treant")]
    public void A_side_level_can_change_the_enemy_or_just_the_setup(string next)
    {
        var before = Fight(side: LevelTwo * 2, ammo: "arrows");
        var after = Fight(Crossbow, 2, next, ammo: "bolts");
        var rates = new Rates(w => w.Xp[Hp].Value >= LevelTwo ? [before, after] : [before]);
        var w = Start with { Bank = Start.Bank.Add("arrows", new Flow(200)).Add("bolts", new Flow(200)) };
        var run = EventLoop.Run(w, rates, "ranged", new WorldGoal.Xp(Ranged, LevelTwo * 1.5), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(1, run.Hours, 8);
        var trigger = Assert.Single(run.Events, e => e.Event is LevelUp { Skill: Hp, ReviewTraining: true });
        Assert.Equal(EventKind.Decision, trigger.Event.Kind);
        Assert.Equal(0.5, trigger.Hours, 8);
        var plan = run.Merged();
        Assert.Equal([Bow, Crossbow], plan.Select(x => x.Training!.Equipment[Weapon]));
        Assert.Equal(next, plan[1].EnemyId);
        Assert.Equal(50, plan[0].Costs["arrows"], 8);
        Assert.Equal(50, plan[1].Costs["bolts"], 8);
        Assert.Equal(150, run.End.Bank["bolts"].Value, 8);
        Assert.Equal(150, run.End.Bank["arrows"].Value, 8);
        Assert.Equal(LevelTwo, run.End.Xp[Hp].Value, 8);
        Assert.Equal(LevelTwo * 1.5, plan.Sum(s => s.FightXp![Ranged]), 8);
    }

    [Fact]
    public void Simultaneous_levels_remeasure_once_and_keep_one_continuous_instruction()
    {
        var rates = new Rates(w => [w.Xp[Hp].Value < LevelTwo ? Fight(side: LevelTwo) : Fight(speed: 2)]);
        var run = EventLoop.Run(Start, rates, "ranged", new WorldGoal.Xp(Ranged, LevelTwo * 1.5), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(1.25, run.Hours, 8);
        Assert.Equal(2, run.Events.Count(e => e.Event is LevelUp { ReviewTraining: true }));
        Assert.Equal(2, run.Stretches.Count);
        var step = Assert.Single(run.Merged());
        Assert.Equal(LevelTwo, step.FightXp![Hp], 8);
        Assert.Equal(LevelTwo * 1.5, step.FightXp[Ranged], 8);
        Assert.Equal(step.XpPerHour * step.Hours, step.FightXp[Ranged], 8);
    }

    [Fact]
    public void A_training_level_cannot_equip_the_new_weapon_until_the_player_is_back()
    {
        var rates = new Rates(w => w.Xp[Ranged].Value < LevelTwo ? [Fight()] : [Fight(), Fight(Crossbow, 2)]);
        var run = EventLoop.Run(Start, rates, "ranged", new WorldGoal.Xp(Ranged, LevelTwo * 1.8), new RunnablePolicy(),
            new LoopOptions { Away = [new AwayPeriod(0, 1.5)] });
        Assert.True(run.Reached);
        Assert.Equal(1.65, run.Hours, 8);
        Assert.All(run.Stretches.Where(s => !s.Online && s.Running), s => Assert.Equal(Bow, s.Variant));
        Assert.Equal(Crossbow, run.Stretches.Last().Variant);
    }

    [Fact]
    public void A_few_remaining_bolts_cannot_justify_an_expensive_switch()
    {
        var current = Fight();
        var faster = Fight(Crossbow, 1.25, ammo: "bolts");
        var w = Start with { Bank = Start.Bank.Add("bolts", new Flow(3)) };
        var choice = new Choice(w, 0, "ranged", [current, faster], current, [], false)
        {
            TrainingXp = LevelTwo, Gather = _ => 0.01,
        };
        var policy = new RunnablePolicy(minTrainingGain: 1.0 / 60);
        Assert.Same(current, policy.Choose(choice));
        Assert.Same(faster, policy.Choose(choice with { Gather = _ => 0.001 }));
        Assert.Same(faster, new RunnablePolicy(_ => true).Choose(choice));
        Assert.Same(current, policy.Choose(choice with { Rows = [current, Fight(Crossbow, 1.001)] }));
        Assert.Same(faster, policy.Choose(choice with { Rows = [faster], Gather = null }));
    }

    [Fact]
    public void A_slightly_quicker_opening_with_an_extra_swap_has_to_clear_the_margin()
    {
        var cheap = Fight();
        var quick = Fight(Crossbow, 1.01, ammo: "bolts");
        var rates = new Rates(_ => [cheap, quick]);
        var w = Start with { Bank = Start.Bank.Add("bolts", new Flow(2)) };
        var goal = new WorldGoal.Xp(Ranged, LevelTwo);
        var policy = new RunnablePolicy();
        var shop = new AnyUpgrades();
        var options = new SearchOptions { Budget = TimeSpan.FromSeconds(5), MaxDepth = 2 };
        var search = HorizonSearch.Solve(w, rates, shop, "ranged", goal, policy, options);
        var alts = HorizonSearch.Alternatives(w, rates, shop, "ranged", goal, policy, options);
        Assert.Single(search.Best.Merged());
        Assert.True(alts.Min(a => a.Hours) < search.BestScore);
        Assert.Same(search, HorizonSearch.IncludeAlternatives(search, alts, options.MinGainHours));
        Assert.Equal(2, HorizonSearch.IncludeAlternatives(search, alts).Best.Merged().Count);
    }

    [Theory]
    [InlineData(0.9, true, Crossbow, true)]
    [InlineData(1.1, false, Bow, false)]
    [InlineData(1.1, true, "Test:Other", false)]
    public void Following_uses_the_saved_level_and_recognizes_the_recommended_change(double hour, bool levelled, string item, bool switched)
    {
        var rates = new Rates(w => w.Xp[Ranged].Value < LevelTwo ? [Fight()] : [Fight(), Fight(Crossbow, 2)]);
        var predicted = new ObservedFight(Fight() with { XpTo = new Dictionary<string, double> { [Ranged] = LevelTwo } }, null, 0, 0)
            { Stance = "Accurate" };
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "ranged", new WorldGoal.Xp(Ranged, 1.8 * LevelTwo), new RunnablePolicy(),
            new TrackerOptions { Fight = (_, _) => predicted });
        Observation Read(WorldSnapshot world) => new(world, CombatFight.Entity, WorldCombat.EnemyPrefix + Enemy)
            { Combat = new CombatActivity("Test:Area", Enemy, null, false) };
        tracker.Adopt(Read(Start), []);
        var report = tracker.Observe(Read(Start with
        {
            Time = Start.Time.AddHours(hour),
            Xp = Start.Xp.SetItem(Ranged, new Flow(LevelTwo * (levelled ? 1.05 : 0.9))),
            Worn = Start.Worn.SetItem(Weapon, new WornSlot(item, 1, false)),
        }));
        Assert.Equal(levelled ? Crossbow : Bow, tracker.Run!.Stretches[0].Variant);
        Assert.Equal(switched, report.Interrupts.Any(i => i.Kind == InterruptKind.Milestone && i.What.Contains("planned loadout")));
        Assert.Equal(item == "Test:Other", report.Interrupts.Any(i => i.Kind == InterruptKind.Deviation));
    }

    [Fact]
    public void Matching_a_setup_ignores_quantities_and_occupied_slots_but_checks_combat_choices()
    {
        var row = Fight();
        var setup = row.Training! with
        {
            Spell = "Water", Imbuement = "Fire", Prayers = ["Fury", "Shield"],
            Toolbelt = new Dictionary<string, string> { ["Utility"] = "Potion" },
        };
        var fight = new ObservedFight(row, null, 0, 0) { Stance = setup.Stance, Imbuement = setup.Imbuement };
        var world = Start with
        {
            Worn = Start.Worn.SetItem(Weapon, new WornSlot(Bow, 80, false)).Add("Offhand", new WornSlot(Bow, 1, true)),
            Spell = new SpellChoice("Water", "Fire", null),
            Prayers = Start.Prayers.Add("1", "Shield").Add("2", "Fury"),
            Toolbelts = Start.Toolbelts.Add(CombatFight.Entity, WorldSnapshot.Empty<ToolSlot>().Add("Utility", new ToolSlot("Potion", 20))),
        };
        Assert.True(fight.Matches(world, setup));
        Assert.False(fight.Matches(world with { Toolbelts = Start.Toolbelts }, setup));
        Assert.False(fight.Matches(world with { Prayers = Start.Prayers }, setup));
        Assert.False(fight.Matches(world, setup with { Spell = "Earth" }));
        Assert.False(fight.Matches(world, setup with { Imbuement = null }));
        Assert.False(fight.Matches(world, setup with { Stance = "Rapid" }));
    }

    [Fact]
    public void Inactive_loadouts_are_part_of_the_snapshot_but_do_not_inflate_the_bank()
    {
        var initial = Start;
        var w = initial with { StoredGear = initial.StoredGear.Add(Bow, 2) };
        Assert.NotEqual(initial.Hash, w.Hash);
        Assert.NotEqual(DeclaredInputs.Key(initial, [WorldInput.StoredGear]), DeclaredInputs.Key(w, [WorldInput.StoredGear]));
        Assert.Same(initial.Bank, w.Bank);
        Assert.Equal("storedGear", Assert.Single(WorldDiff.Changes(initial, w)).Section);
    }

    [GameDataFact]
    public void The_projected_level_and_item_copies_control_the_equipment_pools_without_a_save()
    {
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        const string bow = "MelvorBase:HarpyBow", arrow = "MelvorBase:DragonBoneArrow", bolts = "MelvorBase:DragonBoneBolts";
        var world = new WorldSnapshot
        {
            Xp = Start.Xp.SetItem(Ranged, new Flow(ExperienceTable.XpForLevel(64)))
                .Add(TrainingObjective.Slayer, new Flow(ExperienceTable.XpForLevel(55))),
            Bank = Start.Bank.Add(arrow, new Flow(10)),
            StoredGear = Start.StoredGear.Add(bow, 1),
        };
        var early = sim.TrainingAt(world, Ranged).Template;
        Assert.Equal(1, early.Copies![bow]);
        Assert.Contains(bow, early.Slots.SelectMany(s => s.Pool));
        Assert.DoesNotContain(arrow, early.Slots.SelectMany(s => s.Pool));
        var at65 = world with { Xp = world.Xp.SetItem(Ranged, new Flow(ExperienceTable.XpForLevel(65))) };
        var unlocked = sim.TrainingAt(at65, Ranged).Template;
        Assert.Contains(arrow, unlocked.Slots.SelectMany(s => s.Pool));
        Assert.DoesNotContain(bolts, unlocked.Slots.SelectMany(s => s.Pool));
        Assert.Contains(65, unlocked.Levels.Values);
        Assert.NotEmpty(unlocked.Pinned);
        var bought = at65 with { Bank = at65.Bank.Add(bolts, new Flow(5)), StoredGear = Start.StoredGear };
        var changed = sim.TrainingAt(bought, Ranged).Template;
        Assert.Contains(bolts, changed.Slots.SelectMany(s => s.Pool));
        Assert.DoesNotContain(bow, changed.Slots.SelectMany(s => s.Pool));
        var task = new SlayerTask("MelvorBase:Kuren", "MelvorBase:Golbin", 10, 9, false, false, []);
        var assigned = world with { SlayerTasks = world.SlayerTasks.Add(task.MasterId, task) };
        Assert.Equal(task.EnemyId, Assert.Single(sim.TrainingAt(assigned, TrainingObjective.Slayer).Targets).Enemy.Id);
        var done = assigned with { SlayerTasks = assigned.SlayerTasks.SetItem(task.MasterId, task with { Progress = task.Length }) };
        Assert.Empty(sim.TrainingAt(done, TrainingObjective.Slayer).Targets);
    }

    [Fact]
    public void A_held_fight_with_deaths_gives_way_to_a_surviving_setup()
    {
        var starter = Fight();
        var c = starter.Training!;
        var risky = starter with { Training = c with { Run = c.Run with { DeathsPerHour = 2 } } };
        var safe = Fight(Crossbow, 0.75);
        var rates = new Rates(w => w.Xp[Ranged].Value < LevelTwo ? [starter] : [risky, safe]);
        var run = EventLoop.Run(Start, rates, "ranged", new WorldGoal.Xp(Ranged, 1.6 * LevelTwo), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(1.8, run.Hours, 8);
        Assert.Equal([Bow, Crossbow], run.Merged().Select(s => s.Variant));
    }

    [Fact]
    public void Following_keeps_a_confirmed_setup_between_saves_but_allows_a_meaningful_improvement()
    {
        var rates = new Rates(w => w.Xp[Ranged].Value switch
        {
            0 => [Fight()],
            < 10 => [Fight(), Fight(Crossbow, 1.001)],
            _ => [Fight(), Fight(Crossbow, 1.5)],
        });
        var actual = new ObservedFight(Fight() with { XpTo = new Dictionary<string, double> { [Ranged] = LevelTwo } }, null, 0, 0)
            { Stance = "Accurate" };
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "ranged", new WorldGoal.Xp(Ranged, 1.8 * LevelTwo),
            new RunnablePolicy(minTrainingGain: 1.0 / 60), new TrackerOptions { Fight = (_, _) => actual });
        Observation Read(double xp) => new(Start with
        {
            Time = Start.Time.AddHours(xp / LevelTwo),
            Xp = Start.Xp.SetItem(Ranged, new Flow(xp)),
        }, CombatFight.Entity, WorldCombat.EnemyPrefix + Enemy) { Combat = new CombatActivity("Test:Area", Enemy, null, false) };
        tracker.Adopt(Read(0), []);
        Assert.Equal(Bow, tracker.Run!.Stretches[0].Variant);
        tracker.Observe(Read(5));
        Assert.Equal(Bow, tracker.Run!.Stretches[0].Variant);
        tracker.Observe(Read(15));
        Assert.Equal(Crossbow, tracker.Run!.Stretches[0].Variant);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 2)]
    public void A_secondary_Slayer_level_is_reviewed_on_the_actual_paying_kill(double doubleChance, int kills)
    {
        const string master = "Test:Master", skill = TrainingObjective.Slayer;
        var reward = new SlayerReward(master, LevelTwo / 2.5, 1, doubleChance);
        var task = new SlayerTask(master, Enemy, 50, 0, false, false, []);
        var w = Start with { Xp = Start.Xp.Add(skill, default), SlayerTasks = Start.SlayerTasks.Add(master, task) };
        var first = Fight() with
        {
            Slayer = [reward],
            XpTo = new Dictionary<string, double> { [skill] = reward.Xp * 10 * (1 + doubleChance) },
        };
        var rates = new Rates(s => s.Xp[skill].Value < LevelTwo ? [first] : [first, Fight(Crossbow, 2, "Test:Treant")]);
        var run = EventLoop.Run(w, rates, "ranged", new WorldGoal.Xp(Ranged, 1.5 * LevelTwo), new RunnablePolicy());
        Assert.True(run.Reached);
        var level = Assert.Single(run.Events, e => e.Event is LevelUp { Skill: skill, ReviewTraining: true });
        Assert.Equal(kills / 10.0, level.Hours, 8);
        var steps = run.Merged();
        Assert.Equal(2, steps.Count);
        Assert.Equal(kills, steps[0].Actions, 8);
        Assert.Equal(kills * reward.Xp * (1 + doubleChance), steps[0].FightXp![skill], 8);
        Assert.Equal(steps[0].FightXp![skill], run.End.Xp[skill].Value, 8);
        Assert.Equal(Crossbow, steps[1].Variant);
    }

    [GameDataFact]
    public void A_purchase_unlocks_a_weapon_but_mean_drop_flow_does_not()
    {
        const string iron = "MelvorBase:IronSword", rune = "MelvorBase:RuneSword";
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        var task = new SlayerTask("MelvorBase:Kuren", "MelvorBase:Golbin", 50, 0, false, false, []);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().AddRange(WorldCombat.Skills.ToDictionary(s => s.Entity,
                _ => new Flow(ExperienceTable.XpForLevel(60)))),
            Bank = Start.Bank.Add(iron, new Flow(1)),
            SlayerTasks = Start.SlayerTasks.Add(task.MasterId, task),
        };
        int searches = 0;
        var study = new WorldTraining(sim, TestEnv.Data, null, new WorldTraining.Library())
        {
            FreeInputs = true, Progress = (phase, _, _) => { if (phase == "equipment") searches++; },
        };
        var first = Assert.Single(study.Rows(world, TrainingObjective.Slayer, []));
        Assert.Equal(iron, first.Training!.Equipment[Weapon]);
        var expected = world with { Bank = world.Bank.Add(rune, new Flow(1, 0.1)) };
        Assert.Same(first, Assert.Single(study.Rows(expected, TrainingObjective.Slayer, [])));
        Assert.Equal(0, searches);
        var buy = new Upgrade("Test:BuySword", "Rune sword", new Dictionary<string, double>(), new Dictionary<string, double>())
        {
            Apply = w => w with { Bank = w.Bank.Add(rune, new Flow(1)) },
        };
        var bought = Upgrades.Buy(world, buy);
        var later = study.Rows(bought, TrainingObjective.Slayer, []);
        Assert.Equal(1, searches);
        Assert.Equal(rune, later[0].Training!.Equipment[Weapon]);
        Assert.True(later[0].XpPerHour > first.XpPerHour);
        Assert.Same(later[0], study.Rows(bought, TrainingObjective.Slayer, [])[0]);
        Assert.Equal(1, searches);
        // A confirmed new save can make that same item available.
        study.OnSave(bought);
        Assert.Equal(rune, study.Rows(expected, TrainingObjective.Slayer, [])[0].Training!.Equipment[Weapon]);
        Assert.Equal(1, searches);
    }

    [Fact]
    public void A_cancelled_gear_search_is_never_reused()
    {
        var library = new WorldTraining.Library();
        Assert.Throws<OperationCanceledException>(() => library.Find("goal", () => throw new OperationCanceledException()));
        var found = library.Find("goal", () => []);
        Assert.Empty(found);
        Assert.Same(found, library.Find("goal", () => throw new InvalidOperationException()));
    }
}
