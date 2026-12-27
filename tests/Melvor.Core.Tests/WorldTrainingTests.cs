// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldTrainingTests
{
    private const string Ranged = "MelvorBase:Ranged", Hp = TrainingObjective.Hitpoints, Weapon = "MelvorBase:Weapon";
    private const string Enemy = "Test:Wisp", Bow = "Test:Bow", Crossbow = "Test:Crossbow";
    private static readonly double LevelTwo = ExperienceTable.XpForLevel(2);

    private sealed class Rates(Func<WorldSnapshot, IReadOnlyList<PlanRow>> rows, params PlanRow[] supplies) : IWorldRates
    {
        public IReadOnlyList<PlanFood> Menu { get; init; } = [];
        public IReadOnlyList<PlanFood> Foods() => Menu;
        public IReadOnlyList<PlanRecipe> Conversions { get; init; } = [];
        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) =>
            Conversions.Where(r => r.Gives.ContainsKey(id)).ToList();
        public string? SkillEntity(string key) => key == "workshop" ? "Test:Workshop" : WorldCombat.Entity(key);
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == "workshop" ? supplies : rows(w);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_short_ammo_quote_cannot_make_a_deeper_chain_look_runnable(bool shortFirst)
    {
        // Bars can directly supply the first setup. Reaching them through
        // arrows, feathers, a net and wire exceeds the four supplier tiers.
        static PlanRow Make(string item, string? need = null) =>
            new(item, item, true, 1, 0, 1000, new Dictionary<string, double> { [item] = 1000 },
                need is null ? new Dictionary<string, double>() : new() { [need] = 1000 });
        var shortRoute = Fight(Bow, ammo: "bars");
        var deep = Fight(Crossbow, speed: 2, ammo: "arrows");
        var rates = new Rates(_ => shortFirst ? [shortRoute, deep] : [deep, shortRoute],
            Make("bars"), Make("wire", "bars"), Make("net", "wire"), Make("feathers", "net"), Make("arrows", "feathers"));
        var start = Start with { Xp = Start.Xp.Add("Test:Workshop", default) };
        var run = EventLoop.Run(start, rates, "ranged", new WorldGoal.Xp(Ranged, LevelTwo),
            new RunnablePolicy(), new LoopOptions { Suppliers = ["workshop"] });
        Assert.True(run.Reached);
        Assert.Equal(1.1, run.Hours, 8);
        Assert.Equal(Bow, run.Stretches.Last().Variant);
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
        string key = WorldFightSearch.GearKey(unlocked);
        Assert.NotEqual(key, WorldFightSearch.GearKey(early));
        Assert.NotEqual(key, WorldFightSearch.GearKey(unlocked with { FinalKills = 75 }));
        Assert.NotEqual(key, WorldFightSearch.GearKey(CombatOptimizer.Without(unlocked, new HashSet<string> { arrow })));
        Assert.Equal(key, WorldFightSearch.GearKey(CombatOptimizer.Without(unlocked, new HashSet<string> { bolts })));
        var restocked = at65 with
        {
            Xp = at65.Xp.SetItem("MelvorBase:Mining", new Flow(ExperienceTable.XpForLevel(35))),
            Bank = at65.Bank.SetItem(arrow, new Flow(5000)),
        };
        Assert.Equal(key, WorldFightSearch.GearKey(sim.TrainingAt(restocked, Ranged).Template));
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
            FreeInputs = true, Progress = (skill, phase, _, _) => { if (phase == "equipment" && skill == TrainingObjective.Slayer) searches++; },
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
    public void The_shared_gear_cache_evicts_in_insertion_order_and_keeps_a_concurrent_winner()
    {
        var library = new WorldTraining.Library();
        IReadOnlyList<TrainingSpot> kept = new List<TrainingSpot>();
        var first = library.Find("0", () =>
        {
            library.Find("0", () => kept);
            return [];
        });
        Assert.Same(kept, first);
        for (int i = 1; i <= 257; i++) library.Find(i.ToString(), () => kept);
        Assert.Same(kept, library.Find("2", () => throw new InvalidOperationException()));
        Assert.Same(kept, library.Find("256", () => throw new InvalidOperationException()));
        Assert.NotSame(kept, library.Find("1", () => []));
        Assert.NotSame(kept, library.Find("0", () => []));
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

    [Fact]
    public void A_window_prices_each_combat_skill_once_and_caps_side_XP_at_its_target()
    {
        var world = Start;
        var rates = new ReferenceRates();
        ReferenceGoal[] refs = [new("ranged", Ranged, 10), new("hitpoints", Hp, 20), new("ranged", Ranged, 30)];
        var r = AdvanceSearch.Solve(world, rates, new AnyUpgrades(), ["ranged", "hitpoints", "ranged"], 2,
            new RunnablePolicy(), new SearchOptions { MaxDepth = 0 }, refs);
        Assert.Equal(2, r.Goals.Count);
        Assert.Equal(2, r.Skills.Count);
        Assert.Equal("ranged", r.Best!.SkillKey);
        Assert.Equal(30, r.Goals[0].Xp);
        Assert.Equal(100, r.Goals[0].CombatXpPerHour!.Value, 8);
        Assert.Equal(80, r.Goals[1].CombatXpPerHour!.Value, 8);
        var run = r.Best.Search.Timeline;
        Assert.True(run.Reached);
        Assert.Equal(0.3, run.Hours, 8);
        Assert.Equal(24, run.End.Xp[Hp].Value, 8);
        Assert.Equal(20, AdvanceSearch.CreditedXp(world, run.End, r.Goals[1]));
        Assert.Equal(0.3 + 0.25, r.Best.Saved, 8);
        Assert.Equal(0.25, r.Skills.Single(s => s.SkillKey == "hitpoints").Saved, 8);
        Assert.Equal(r.Best.Saved, AdvanceSearch.Saved(world, run.End, rates, refs), 8);
        int calls = rates.Calls;
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(0, AdvanceSearch.Estimate(run.End, rates, r.Goals[1]));
            Assert.Equal(r.Best.Saved, AdvanceSearch.Saved(world, run.End, rates, r.Goals), 8);
        }
        Assert.Equal(calls, rates.Calls);
    }

    private sealed class ReferenceRates : IWorldRates
    {
        public int Calls { get; private set; }
        public string? SkillEntity(string key) => WorldCombat.Entity(key);
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            Calls++;
            return key switch
            {
                "ranged" => [Fight(speed: 100 / LevelTwo, side: 80)],
                "hitpoints" => [Fight(speed: 80 / LevelTwo) with { RowId = "fight:" + Hp, XpTo = null }],
                _ => [],
            };
        }
    }

    [Fact]
    public void A_window_has_no_combat_search_for_a_finished_or_unrequested_skill()
    {
        var rates = new ReferenceRates();
        var result = AdvanceSearch.Solve(Start, rates, new AnyUpgrades(), ["ranged", "hitpoints"], 1,
            new RunnablePolicy(), goals: [new("ranged", Ranged, 0)]);
        Assert.Null(result.Best);
        Assert.Empty(result.Skills);
        Assert.Equal(0, rates.Calls);
        var none = AdvanceSearch.Solve(Start, rates, new AnyUpgrades(), ["slayer"], 1,
            new RunnablePolicy(), goals: [new("slayer", TrainingObjective.Slayer, 100)]);
        Assert.Null(none.Best);
        Assert.Equal(0, Assert.Single(none.Goals).CombatXpPerHour);
        Assert.True(double.IsPositiveInfinity(AdvanceSearch.Estimate(Start, rates, none.Goals[0])));
        Assert.Equal(1, rates.Calls);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var options = new SearchOptions { Fork = new ForkOptions { Cancellation = cts.Token } };
        Assert.ThrowsAny<OperationCanceledException>(() => AdvanceSearch.Solve(Start, rates, new AnyUpgrades(),
            ["ranged"], 1, new RunnablePolicy(), options, [new("ranged", Ranged, 10)]));
        Assert.Equal(1, rates.Calls);
    }

    [Fact]
    public void A_window_rejects_an_extra_setup_for_a_few_seconds_of_credit()
    {
        var rates = new Rates(_ => [Fight(), Fight(Crossbow, 1.01, ammo: "bolts")]);
        var world = Start with { Bank = Start.Bank.Add("bolts", new Flow(2)) };
        AdvanceSearch.SkillPlan Pick(double margin) => AdvanceSearch.Solve(world, rates, new AnyUpgrades(), ["ranged"],
            0.5, new RunnablePolicy(), new SearchOptions { MinGainHours = margin, MaxDepth = 1 },
            [new("ranged", Ranged, 2 * LevelTwo)]).Best!;
        var chosen = Pick(1.0 / 60);
        var raw = Pick(0);
        Assert.Single(chosen.Search.Timeline.Merged());
        Assert.Equal(2, raw.Search.Timeline.Merged().Count);
        // Both openings are valued at the fastest opening XP rate, even after the bolts run out.
        Assert.Equal(0.5 / 1.01, chosen.Saved, 8);
        Assert.Equal((0.02 * 1.01 + 0.48) / 1.01, raw.Saved, 8);
    }

    [Fact]
    public void The_next_saved_assignment_can_make_a_window_reference_finishable()
    {
        const string master = "Test:Master", skill = TrainingObjective.Slayer, other = "Test:New";
        var first = new SlayerTask(master, Enemy, 1, 0, false, false, []);
        var world = Start with { Xp = Start.Xp.Add(skill, default), SlayerTasks = Start.SlayerTasks.Add(master, first) };
        var rates = new Rates(w => w.SlayerTasks[master].EnemyId is { } enemy
            ? [Fight(enemy: enemy) with
            {
                RowId = "fight:" + skill, XpPerHour = 100, XpTo = null, Slayer = [new SlayerReward(master, 10, 0, 0)],
            }]
            : []);
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "slayer", new WorldGoal.Xp(skill, 30),
            new RunnablePolicy(), new TrackerOptions { ReviewHours = 0.1 });
        var opening = tracker.Adopt(new Observation(world, null, null), []);
        Assert.True(double.IsPositiveInfinity(opening.PlanHours));
        Assert.Equal(Enemy, opening.Next);
        var next = world with
        {
            Time = world.Time.AddHours(0.1),
            Xp = world.Xp.SetItem(skill, new Flow(10)),
            SlayerTasks = world.SlayerTasks.SetItem(master, first with { EnemyId = other, Length = 3 }),
        };
        var saved = new Observation(next, CombatFight.Entity, WorldCombat.EnemyPrefix + other)
            { Combat = new CombatActivity("Test:Area", other, null, false) };
        var updated = tracker.Observe(saved);
        Assert.True(updated.Replanned);
        Assert.Equal(other, updated.Next);
        Assert.Equal(0.2, updated.PlanHours, 8);
        Assert.Equal(other, tracker.Run!.Stretches[0].EnemyId);
        Assert.Equal(1, tracker.Searches);
        Assert.False(tracker.Observe(saved).Replanned);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_short_return_past_the_expected_finish_reads_the_combat_clock(bool offline)
    {
        var w = Start;
        var fight = Fight(speed: 100 / LevelTwo);
        var tracker = new PlanTracker(new Rates(_ => [fight]), new AnyUpgrades(), "ranged", new WorldGoal.Xp(Ranged, 1),
            new RunnablePolicy());
        Observation At(double hour) => new(w with
        {
            Time = w.Time.AddHours(hour), Xp = w.Xp.SetItem(Ranged, new Flow(hour * 50)),
            Statistics = WorldSnapshot.Empty<double>()
                .Add(CombatFight.Entity + "OnlineTimeSpent", offline ? 0 : hour * 3.6e6)
                .Add(CombatFight.Entity + "OfflineTimeSpent", offline ? hour * 3.6e6 : 0),
        }, CombatFight.Entity, WorldCombat.EnemyPrefix + Enemy) { Combat = new CombatActivity("Test:Area", Enemy, null, false) };
        Assert.Equal(0.01, tracker.Adopt(At(0), []).PlanHours, 8);
        var saved = At(0.012);
        var report = tracker.Observe(saved);
        Assert.Equal(offline, report.Interrupts.Any(i => i.What.Contains("estimated finish", StringComparison.Ordinal)));
        Assert.Equal(offline, report.Replanned);
        Assert.False(tracker.Observe(saved).Replanned);
    }

    [Fact]
    public void A_short_window_uses_the_bolts_in_stock_and_following_keeps_the_same_opening()
    {
        const double window = 0.2;
        var world = Start with { Bank = Start.Bank.Add("bolts", new Flow(25)) };
        var rates = new Rates(_ => [Fight(), Fight(Crossbow, 2, ammo: "bolts")]);
        var upgrades = new AnyUpgrades();
        var policy = new RunnablePolicy();
        var level = new WorldGoal.Xp(Ranged, LevelTwo);
        var full = EventLoop.Run(world, rates, "ranged", level, policy);
        Assert.Equal(Bow, Assert.Single(full.Merged()).Variant);

        // No beam expansion. The window itself has enough bolts, unlike the whole level.
        var pick = AdvanceSearch.Solve(world, rates, upgrades, ["ranged"], window, policy,
            new SearchOptions { MaxDepth = 0 }, [new("ranged", Ranged, level.Total)]).Best!;
        Assert.Equal(Crossbow, Assert.Single(pick.Search.Timeline.Merged()).Variant);
        Assert.Equal(window, pick.Saved, 8);
        var tracker = new PlanTracker(rates, upgrades, "ranged", level, policy, new TrackerOptions { ReviewHours = window });
        var report = tracker.Adopt(new Observation(world, null, null), pick.Search.Steps);
        Assert.Equal([Crossbow, Bow], tracker.Run!.Merged().Select(s => s.Variant));
        Assert.Equal(0.75, report.PlanHours, 8);

        // The next save has less stock. It still covers what remains of the original window.
        var later = world with
        {
            Time = world.Time.AddHours(0.1),
            Xp = world.Xp.SetItem(Ranged, new Flow(0.2 * LevelTwo)),
            Bank = world.Bank.SetItem("bolts", new Flow(15)),
            Worn = world.Worn.SetItem(Weapon, new WornSlot(Crossbow, 1, false)),
        };
        tracker.Observe(new Observation(later, CombatFight.Entity, WorldCombat.EnemyPrefix + Enemy)
            { Combat = new CombatActivity("Test:Area", Enemy, null, false) });
        Assert.Equal(Crossbow, tracker.Run.Merged()[0].Variant);
        Assert.Equal(0.65, tracker.Run.Hours, 8);
    }

    [Theory]
    [InlineData(0.001, Crossbow)]
    [InlineData(0.03, Bow)]
    public void A_short_window_includes_the_time_needed_to_refill_ammo(double price, string expected)
    {
        var world = Start with { Bank = Start.Bank.Add("bolts", new Flow(5)) };
        var choice = new Choice(world, 0, "ranged", [Fight(), Fight(Crossbow, 2, ammo: "bolts")], null, [], false)
        {
            TrainingXp = LevelTwo, TrainingWindowHours = 0.2, Gather = item => item == "bolts" ? price : null,
        };
        Assert.Equal(expected, new RunnablePolicy().Choose(choice)!.Variant);
    }

    [Fact]
    public void Fight_shopping_prices_the_training_window_and_only_orders_ammo_for_the_time_used()
    {
        var opts = new LoopOptions
        {
            Suppliers = ["workshop"], FightShopping = new(PlanLists.None, x => x),
            HorizonHours = .2, FitSuppliesToHorizon = true,
        };
        var world = Start with { Bank = Start.Bank.Add("bolts", new Flow(5)) };
        var make = new PlanRow("make", "Bolts", true, 0, 1, 10, new Dictionary<string, double> { ["bolts"] = 10 }, new Dictionary<string, double>());
        var rates = new Rates(_ => [Fight(), Fight(Crossbow, 2, ammo: "bolts")], make);
        WorldRun Run(LoopOptions options) =>
            EventLoop.Run(world, rates, "ranged", new WorldGoal.Xp(Ranged, LevelTwo), new RunnablePolicy(), options);
        var paid = Run(opts with { FightShopping = null });
        Assert.Equal(Bow, Assert.Single(paid.Merged()).Variant);
        Assert.Equal(.2 * LevelTwo, paid.End.Xp[Ranged].Value, 8);
        var shop = Run(opts);
        Assert.All(shop.Merged(), s => Assert.Equal(Crossbow, s.Variant));
        var receipt = Assert.Single(shop.Events, e => e.Event is Converted);
        Assert.Equal(.05, receipt.Hours, 8);
        Assert.Equal(15, Assert.IsType<Converted>(receipt.Event).Uses);
        Assert.Equal(.4 * LevelTwo, shop.End.Xp[Ranged].Value, 8);
        Assert.Equal(0, shop.End.Stock("bolts"), 8);
        var full = Run(opts with { HorizonHours = 2 });
        Assert.True(full.Reached);
        Assert.Equal(.5, full.Hours, 8);
        Assert.Equal(45, Assert.Single(full.Events.Select(e => e.Event).OfType<Converted>()).Uses);
    }

    [GameDataFact]
    public void Training_compares_a_measured_setup_without_prayers_when_the_wallet_is_empty()
    {
        const string sword = "MelvorBase:IronSword";
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        var task = new SlayerTask("MelvorBase:Kuren", "MelvorBase:Golbin", 50, 0, false, false, []);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().AddRange(WorldCombat.Skills.ToDictionary(s => s.Entity,
                _ => new Flow(ExperienceTable.XpForLevel(60)))),
            Bank = Start.Bank.Add(sword, new Flow(1)).Add("MelvorBase:Lasagna", new Flow(500)),
            Food = Start.Food.Add(CombatFight.Entity, "MelvorBase:Lasagna"),
            SlayerTasks = Start.SlayerTasks.Add(task.MasterId, task),
        };
        var study = new WorldTraining(sim, TestEnv.Data, null, new WorldTraining.Library());
        var foods = new[] { new PlanFood("MelvorBase:Lasagna", 100) };
        var rows = study.Rows(world, TrainingObjective.Slayer, foods);
        var active = Assert.Single(rows, r => r.PrayerActivation > 0);
        Assert.True(active.Costs[PrayerRules.Points] > 0);
        var bare = Assert.Single(rows, r => r.PrayerActivation == 0);
        Assert.Empty(bare.Training!.Prayers);
        Assert.True(bare.XpPerHour > 0);
        Assert.DoesNotContain(PrayerRules.Points, bare.Costs.Keys);
        Assert.NotEqual(active.XpPerHour, bare.XpPerHour);
        Assert.Same(bare, Assert.Single(rows, r => RunnablePolicy.CanRun(r, world, null)));
        var funded = world with { Currencies = world.Currencies.Add(PrayerRules.Points, new Flow(1e6)) };
        Assert.Same(active, Assert.Single(study.Rows(funded, TrainingObjective.Slayer, foods)));
        Assert.Same(bare, Assert.Single(study.Rows(world, TrainingObjective.Slayer, foods), r => r.PrayerActivation == 0));

        // Covering an hour is still short of a full level. Keep the option
        // to fight without prayers after the next affordable stretch.
        var later = world with { Xp = world.Xp.SetItem(TrainingObjective.Slayer, new Flow(ExperienceTable.XpForLevel(95))) };
        var longFight = Assert.Single(study.Rows(later, TrainingObjective.Slayer, foods), r => r.PrayerActivation > 0);
        Assert.True(ExperienceTable.XpForLevel(96) - ExperienceTable.XpForLevel(95) > longFight.XpPerHour);
        var oneHour = later with { Currencies = world.Currencies.Add(PrayerRules.Points, new Flow(longFight.Costs[PrayerRules.Points])) };
        Assert.Contains(study.Rows(oneHour, TrainingObjective.Slayer, foods), r => r.PrayerActivation == 0);

        // Without any food the same swap has a measured death rate. Keep
        // the safe winner and require the player to fund its prayers.
        var hungry = world with { Food = Start.Food, Bank = world.Bank.Remove("MelvorBase:Lasagna") };
        var other = new WorldTraining(sim, TestEnv.Data, null, new WorldTraining.Library());
        var safe = Assert.Single(other.Rows(hungry, TrainingObjective.Slayer, []));
        Assert.True(safe.PrayerActivation > 0);
        Assert.Equal(0, safe.Training!.Run.DeathsPerHour);
        var input = sim.TrainingAt(hungry, TrainingObjective.Slayer);
        var risky = new TrainingSpot(input.Targets.Single(), safe.Training with { Prayers = [] }, null, 0, 0);
        Assert.True(Assert.Single(CombatTrainer.Replay(input, [risky])).Best.Run.DeathsPerHour > 0);
    }

    [GameDataFact]
    public void Reuse_training_inputs_only_while_access_levels_and_owned_gear_agree()
    {
        const string arrow = "MelvorBase:DragonBoneArrow", bow = "MelvorBase:HarpyBow", pet = "MelvorBase:Sparrow";
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        var library = new WorldTraining.Library();
        var study = new WorldTraining(sim, TestEnv.Data, null, library);
        double xp = ExperienceTable.XpForLevel(64);
        var origin = new WorldSnapshot
        {
            Xp = Start.Xp.SetItem(Ranged, new Flow(xp)),
            Bank = Start.Bank.Add(arrow, new Flow(10)),
        };
        study.OnSave(origin);
        var original = study.Prepare(origin, Ranged);
        var use = origin with
        {
            Xp = origin.Xp.SetItem(Ranged, new Flow(xp + 1)),
            Bank = origin.Bank.SetItem(arrow, new Flow(0, -300)).Add("MelvorBase:CopperOre", new Flow(1500)),
            Time = origin.Time.AddHours(1),
        };
        Assert.Same(original, study.Prepare(use, Ranged));
        Assert.DoesNotContain(arrow, original.Input.Template.Slots.SelectMany(s => s.Pool));

        var ranged = use with { Xp = use.Xp.SetItem(Ranged, new Flow(ExperienceTable.XpForLevel(65))) };
        var locked = study.Prepare(ranged, Ranged);
        Assert.NotSame(original, locked);
        Assert.DoesNotContain(arrow, locked.Input.Template.Slots.SelectMany(s => s.Pool));
        var next = ranged with { Xp = ranged.Xp.SetItem(TrainingObjective.Slayer, new Flow(ExperienceTable.XpForLevel(55))) };
        var unlocked = study.Prepare(next, Ranged);
        Assert.NotSame(locked, unlocked);
        Assert.NotSame(original, unlocked);
        Assert.Contains(arrow, unlocked.Input.Template.Slots.SelectMany(s => s.Pool));
        Assert.Same(unlocked, study.Prepare(next with { Bank = next.Bank.Add(bow, new Flow(1, .2)) }, Ranged));
        var bought = next with { Bank = next.Bank.Add(bow, new Flow(1)) };
        var equipped = study.Prepare(bought, Ranged);
        Assert.Contains(bow, equipped.Input.Template.Slots.SelectMany(s => s.Pool));
        var second = study.Prepare(bought with { Bank = bought.Bank.SetItem(bow, new Flow(2)) }, Ranged);
        Assert.Equal(2, second.Input.Template.Copies![bow]);
        Assert.NotSame(equipped, study.Prepare(bought with { Pets = bought.Pets.Add(pet) }, Ranged));
        var task = new SlayerTask("MelvorBase:Kuren", "MelvorBase:Golbin", 10, 9, false, false, []);
        var assigned = bought with { SlayerTasks = bought.SlayerTasks.Add(task.MasterId, task) };
        Assert.Contains(task.EnemyId!, study.Prepare(assigned, Ranged).Input.Template.SlayerTargets!.Keys);
        var restricted = new WorldTraining(sim, TestEnv.Data, new PlanLoadoutDto(Prayers: "none", NonConsumableToolbelt: true), library);
        Assert.NotEqual(equipped.Key, restricted.Prepare(bought, Ranged).Key);

        // A fresh save can remove spent ammunition from the optimizer's candidates too.
        study.OnSave(next with { Bank = next.Bank.Remove(arrow) });
        Assert.DoesNotContain(arrow, study.Prepare(next, Ranged).Input.Template.Slots.SelectMany(s => s.Pool));
    }

    [Fact]
    public void Loadout_searches_cover_the_whole_question_and_keep_required_prayers()
    {
        var settings = new PlanLoadoutDto("none", "none", true);
        var training = new WorldPlanRequestDto(Skill: "magic", Loadout: settings);
        var series = training with { Skill = "mining", Then = [new("ranged", 66)] };
        var window = new WorldPlanRequestDto("advance", Goals: [new("mining", 85), new("attack", 80)], Loadout: settings);
        var fight = new WorldPlanRequestDto("kills", Enemy: Enemy, Loadout: settings);
        var guild = new WorldPlanRequestDto("task", TaskId: "task", Loadout: settings);
        foreach (var question in new[] { training, series, window, fight, guild, new WorldPlanRequestDto("slayer", Loadout: settings) })
        {
            Assert.Equal(settings, WorldView.SearchLoadout(question));
            Assert.Equal(settings, WorldView.SearchLoadout(question with { FreeInputs = true }));
            Assert.Null(WorldView.SearchLoadout(question with { Loadout = null }));
        }
        foreach (var prayer in new[] { training with { Skill = "prayer" }, series with { Then = [new("prayer", 80)] },
            window with { Goals = [new("prayer", 70)] } })
        {
            Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(prayer));
            Assert.Equal(new PlanLoadoutDto("search", "none", true),
                WorldView.SearchLoadout(prayer with { Loadout = settings with { Prayers = "unknown" } }));
        }
        Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(guild, prayerTask: true));
        Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(fight with { SecondTaskId = "prayer" }, prayerTask: true));
        foreach (var invalid in new[] { series with { Then = null }, window with { Goals = null },
            window with { Goals = [new("mining", 80)] }, new WorldPlanRequestDto("drops", Loadout: settings),
            new WorldPlanRequestDto("item", Loadout: settings), new WorldPlanRequestDto("actions", Loadout: settings) })
            Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(invalid));
    }

    [Fact]
    public void A_shared_level_counts_each_skill_once_and_stops_at_the_last_target()
    {
        var before = Fight(side: LevelTwo / 2);
        var after = Fight(Crossbow, speed: 0, side: LevelTwo * 2);
        var rates = new Rates(w => w.Xp[Ranged].Value < LevelTwo ? [before] : [before, after]);
        var goal = new CombatLevelSet([Ranged, Hp], LevelTwo);
        var run = EventLoop.Run(Start, rates, "ranged", goal, new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(1.25, run.Hours, 8);
        Assert.Equal([Bow, Crossbow], run.Merged().Select(s => s.Variant));
        Assert.Single(run.Events, e => e.Event is GoalReached);
        foreach (var skill in goal.Skills)
        {
            Assert.Equal(LevelTwo, run.End.Xp[skill].Value, 8);
            Assert.Equal(LevelTwo, run.Stretches.Sum(s => s.FightXp!.GetValueOrDefault(skill)), 8);
        }
        // Remaining on the first stance until return still earns both kinds of XP.
        var offline = EventLoop.Run(Start, rates, "ranged", goal, new RunnablePolicy(),
            new LoopOptions { Away = [new AwayPeriod(0, 1.5)] });
        Assert.True(offline.Reached);
        Assert.All(offline.Stretches.Where(s => !s.Online && s.Running), s => Assert.Equal(Bow, s.Variant));
        Assert.Equal(1.625, offline.Hours, 8);
        Assert.Equal(LevelTwo * 1.5, offline.End.Xp[Ranged].Value, 8);
        Assert.Equal(LevelTwo, offline.End.Xp[Hp].Value, 8);
    }

    [Fact]
    public void Above_the_skill_cap_each_shared_xp_target_still_triggers_a_decision()
    {
        double target = ExperienceTable.XpForLevel(103);
        var start = Start with { Xp = Start.Xp.SetItem(Ranged, new Flow(target - LevelTwo))
            .SetItem(Hp, new Flow(target - LevelTwo * 2)) };
        var first = Fight(side: LevelTwo);
        var rates = new Rates(w => w.Xp[Ranged].Value < target ? [first] : [first, Fight(Crossbow, 0, side: LevelTwo * 2)]);
        var run = EventLoop.Run(start, rates, "ranged", new CombatLevelSet([Ranged, Hp], target), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(1.5, run.Hours, 8);
        Assert.Equal([Ranged, Hp], run.Events.Select(e => e.Event).OfType<TrainingTargetReached>().Select(e => e.Skill));
        Assert.DoesNotContain(run.Events, e => e.Event is LevelUp);
        Assert.All(run.Stretches, s => Assert.Equal(ExperienceTable.SkillCap, s.ToLevel));
        Assert.Equal(target, run.End.Xp[Ranged].Value);
        Assert.Equal(target, run.End.Xp[Hp].Value);
    }

    [Fact]
    public void Shared_prayer_training_keeps_hit_xp_and_costs_separate_from_completed_kills()
    {
        const string prayer = TrainingObjective.Prayer;
        var start = Start with { Currencies = Start.Currencies.Add(PrayerRules.Points, new Flow(200)) };
        var row = WorldCombat.WithPrayers(Fight() with
        {
            Gives = new Dictionary<string, double> { ["bone"] = 10 },
            XpTo = new Dictionary<string, double> { [prayer] = LevelTwo },
        }, new(14, 8, 1400, 800));
        var goal = new CombatLevelSet([Ranged, prayer], 0.14 * LevelTwo);
        var run = EventLoop.Run(start, new Rates(_ => [row]), "ranged", goal, new RunnablePolicy());
        Assert.True(run.Reached);
        var step = Assert.Single(run.Merged());
        Assert.Equal(0.14, step.Hours, 8);
        Assert.Equal(goal.Total, step.FightXp![prayer], 8);
        Assert.Equal(goal.Total, step.FightXp[Ranged], 8);
        Assert.Equal(88, run.End.Stock(PrayerRules.Points), 8);
        Assert.Equal(1, step.Actions, 8);
        Assert.Equal(1, run.End.Stock("bone"), 8);
        Assert.Null(CombatWindow.For(step)!.Value.Kills);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 2)]
    public void Meeting_the_shared_Slayer_target_on_a_kill_does_not_finish_the_other_skill(double bonus, int kills)
    {
        const string master = "Test:Master", skill = TrainingObjective.Slayer;
        var reward = new SlayerReward(master, LevelTwo / 2.5, 1, bonus);
        var task = new SlayerTask(master, Enemy, 50, 0, false, false, []);
        var w = Start with { Xp = Start.Xp.Add(skill, default), SlayerTasks = Start.SlayerTasks.Add(master, task) };
        var first = Fight() with { Slayer = [reward], XpTo = new Dictionary<string, double> { [skill] = reward.Xp * 10 * (1 + bonus) } };
        var rates = new Rates(s => s.Xp[skill].Value < LevelTwo ? [first] : [Fight(Crossbow, 2, "Test:Treant")]);
        var run = EventLoop.Run(w, rates, "ranged", new CombatLevelSet([Ranged, skill], LevelTwo), new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(kills, run.Merged()[0].Actions, 8);
        Assert.Equal(kills / 10.0 + (1 - kills / 10.0) / 2, run.Hours, 8);
        Assert.Equal(kills * reward.Xp * (1 + bonus), run.End.Xp[skill].Value, 8);
        Assert.Equal(LevelTwo, run.End.Xp[Ranged].Value, 8);
    }

    [Fact]
    public void Following_a_group_waits_for_each_saved_skill_even_after_the_forecast()
    {
        var rates = new Rates(w => w.Xp[Ranged].Value < LevelTwo ? [Fight(side: LevelTwo)] : [Fight(Crossbow, 0, side: LevelTwo)]);
        var tracker = new PlanTracker(rates, new AnyUpgrades(), "ranged", new CombatLevelSet([Ranged, Hp], LevelTwo), new RunnablePolicy());
        Observation Seen(int hour, double ranged, double hp) => new(Start with
        {
            Time = Start.Time.AddHours(hour), Xp = Start.Xp.SetItem(Ranged, new Flow(ranged)).SetItem(Hp, new Flow(hp)),
        }, null, null);
        tracker.Adopt(Seen(0, 0, 0), []);
        var changed = tracker.Observe(Seen(3, 10 * LevelTwo, LevelTwo - 1));
        Assert.False(tracker.Complete);
        Assert.Equal(1 / LevelTwo, changed.PlanHours, 8);
        Assert.Equal(Crossbow, tracker.Run!.Stretches[0].Variant);
        tracker.Observe(Seen(4, 10 * LevelTwo, LevelTwo));
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void Already_offline_keep_the_old_stance_even_if_only_the_next_stance_advances_the_group()
    {
        var before = Fight();
        var after = Fight(Crossbow, speed: 0, side: LevelTwo);
        var rates = new Rates(_ => [before, after]);
        var old = EventLoop.Run(Start, rates, "ranged", new WorldGoal.Xp(Ranged, LevelTwo), new RunnablePolicy());
        var run = EventLoop.Run(old.End, rates, "ranged", new CombatLevelSet([Ranged, Hp], LevelTwo), new RunnablePolicy(),
            new LoopOptions
            {
                TrainingFight = old.Stretches[0],
                Away = [new AwayPeriod(0, 0.5) { InProgress = (new HoldPolicy(before.RowId, before.Variant), 2) }],
            });
        Assert.True(run.Reached);
        Assert.Equal(1.5, run.Hours, 8);
        Assert.Equal(1.5 * LevelTwo, run.End.Xp[Ranged].Value, 8);
        Assert.Equal(LevelTwo, run.End.Xp[Hp].Value, 8);
        Assert.Equal(Bow, Assert.Single(run.Stretches, s => !s.Online && s.Running).Variant);
        Assert.Equal(Crossbow, run.Stretches.Last().Variant);
    }

    [GameDataFact]
    public void Shared_training_selects_compatible_stances_and_retains_the_original_setup_for_replay()
    {
        const string attack = "MelvorBase:Attack", strength = "MelvorBase:Strength", defence = "MelvorBase:Defence";
        const string slayer = TrainingObjective.Slayer;
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        var study = new WorldTraining(sim, TestEnv.Data, new PlanLoadoutDto("none", "none", true), new WorldTraining.Library())
            { FreeInputs = true };
        Assert.Equal([attack, strength, Hp], study.Compatible([attack, defence, strength, Hp]));
        Assert.Equal([defence, Ranged, Hp, slayer], study.Compatible([defence, Ranged, strength, Hp, slayer]));
        var task = new SlayerTask("MelvorBase:Kuren", "MelvorBase:Golbin", 50, 0, false, false, []);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().AddRange(WorldCombat.Skills.ToDictionary(s => s.Entity,
                _ => new Flow(ExperienceTable.XpForLevel(60)))),
            Bank = Start.Bank.Add("MelvorBase:IronSword", new Flow(1)),
            SlayerTasks = Start.SlayerTasks.Add(task.MasterId, task),
        };
        study.OnSave(world);
        var first = study.SharedRows(world, attack, [attack, strength, slayer], [], null, null).First();
        Assert.Equal("MelvorBase:Slash", first.Training!.Stance);
        Assert.True(first.XpPerHour > 0 && first.XpTo![strength] > 0 && first.XpTo[slayer] > 0);
        var rows = study.SharedRows(world, attack, [defence, slayer], [], first.EnemyId, first.Training);
        var block = Assert.Single(rows, r => r.Training!.Stance == "MelvorBase:Block");
        Assert.Equal(0, block.XpPerHour);
        Assert.True(block.XpTo![defence] > 0 && block.XpTo[slayer] > 0);
        Assert.Equal(first.XpPerHour, Assert.Single(rows, r => r.Variant == first.Variant).XpPerHour, 8);
    }

    [GameDataFact]
    public void Selected_training_uses_the_same_fight_and_remeasures_it_after_levels_and_assignments()
    {
        const string attack = "MelvorBase:Attack", strength = "MelvorBase:Strength", sword = "MelvorBase:IronSword";
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        var task = new SlayerTask("MelvorBase:Kuren", "MelvorBase:Golbin", 50, 0, false, false, []);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().AddRange(WorldCombat.Skills.ToDictionary(s => s.Entity,
                _ => new Flow(ExperienceTable.XpForLevel(60)))),
            Bank = Start.Bank.Add(sword, new Flow(1)),
            SlayerTasks = Start.SlayerTasks.Add(task.MasterId, task),
        };
        var gear = new Dictionary<string, string> { [Weapon] = sword };
        var selected = new TrainingSelection(task.EnemyId!, "MelvorBase:Slash", gear, new Dictionary<string, string>(), []);
        var study = new WorldTraining(sim, TestEnv.Data, null, new WorldTraining.Library()) { Selection = selected };
        study.OnSave(world);
        var objective = new[] { attack, strength, TrainingObjective.Slayer };
        var row = Assert.Single(study.SharedRows(world, attack, objective, [], null, null));
        Assert.Equal(task.EnemyId, row.EnemyId);
        Assert.Equal(selected.Stance, row.Training!.Stance);
        Assert.Equal(gear, row.Training.Equipment);
        Assert.True(row.XpPerHour > 0 && row.XpTo![strength] > 0 && row.XpTo[TrainingObjective.Slayer] > 0);
        // Independently simulate a fully pinned search on this one enemy.
        var input = sim.TrainingAt(world, objective, new PlanLoadoutDto("none", "none", true));
        var target = Assert.Single(input.Targets);
        var pinned = input.Template.Pinned.ToDictionary();
        pinned[Weapon] = sword;
        var direct = CombatTrainer.Best(input with { Template = input.Template with { Pinned = pinned, Stance = selected.Stance } }, target, default);
        Assert.NotNull(direct);
        Assert.Equal(direct.Run.KillsPerHour, row.ActionsPerHour, 8);
        Assert.Equal(direct.Run.XpBySkill[attack], row.XpPerHour, 8);
        Assert.Equal(direct.Run.XpBySkill[strength], row.XpTo![strength], 8);
        var later = world with { Xp = world.Xp.SetItem(attack, new Flow(ExperienceTable.XpForLevel(90))) };
        var leveled = Assert.Single(study.SharedRows(later, attack, objective, [], row.EnemyId, row.Training));
        Assert.Equal(row.Variant, leveled.Variant);
        Assert.NotEqual(row.XpPerHour, leveled.XpPerHour);
        var done = later with { SlayerTasks = later.SlayerTasks.Clear() };
        Assert.Empty(study.SharedRows(done, attack, objective, [], row.EnemyId, row.Training));
        var after = Assert.Single(study.SharedRows(done, attack, [strength], [], row.EnemyId, row.Training));
        Assert.Equal(row.Variant, after.Variant);
        Assert.False(after.XpTo!.ContainsKey(TrainingObjective.Slayer));
        Assert.True(after.XpTo[strength] > 0);
        Assert.Empty(study.SharedRows(done, attack, [attack, Ranged], [], row.EnemyId, row.Training));
        var sold = done with { Bank = done.Bank.Remove(sword) };
        study.OnSave(sold);
        Assert.Empty(study.Rows(sold, attack, []));
    }

    [GameDataFact]
    public void Selected_training_rejects_illegal_equipment_ammo_and_spell_combinations()
    {
        const string bow = "MelvorBase:HarpyBow", arrow = "MelvorBase:DragonBoneArrow", ammo = "MelvorBase:Ammo";
        const string potion = "MelvorBase:RangedPotionP2A", slot = "MelvorBase:CombatPotion";
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().AddRange(WorldCombat.Skills.ToDictionary(s => s.Entity,
                _ => new Flow(ExperienceTable.XpForLevel(99)))),
            Bank = Start.Bank.Add(bow, new Flow(1)).Add(arrow, new Flow(20)).Add(potion, new Flow(5)),
        };
        var input = sim.TrainingAt(world, Ranged);
        var gear = new Dictionary<string, string> { [Weapon] = bow, [ammo] = arrow };
        var tools = new Dictionary<string, string> { [slot] = potion };
        var selected = new TrainingSelection("MelvorBase:Golbin", "MelvorBase:Accurate", gear, tools, ["MelvorBase:Deadeye"]);
        var best = CombatTrainer.Selected(input, selected, default);
        Assert.NotNull(best);
        Assert.Equal(tools, best.Best.Toolbelt);
        Assert.True(best.Best.AmmoPerHour > 0);
        Assert.Equal(selected.Prayers, best.Best.Prayers);
        foreach (var invalid in new[]
        {
            selected with { Enemy = "Test:Missing" },
            selected with { Equipment = new Dictionary<string, string> { [Weapon] = bow } },
            selected with { Equipment = new Dictionary<string, string>(gear) { ["MelvorBase:Helmet"] = bow } },
            selected with { Equipment = new Dictionary<string, string>(gear) { [CombatOptimizer.PrayerPrefix + "0"] = "MelvorBase:Deadeye" } },
            selected with { Toolbelt = new Dictionary<string, string> { [slot] = bow } },
            selected with { Prayers = ["MelvorBase:Deadeye", "MelvorBase:Deadeye"] },
            selected with { Stance = "MelvorBase:Slash" },
            selected with { Spell = "MelvorBase:WaterTorrent" },
            selected with { Imbuement = "Test:Missing" },
        }) Assert.Null(CombatTrainer.Selected(input, invalid, default));
        var banned = input with { Template = CombatOptimizer.Without(input.Template, new HashSet<string> { potion }) };
        Assert.Null(CombatTrainer.Selected(banned, selected, default));
        Assert.Throws<OperationCanceledException>(() => CombatTrainer.Selected(input, selected, new CancellationToken(true)));
    }

    [GameDataFact]
    public void Selected_training_keeps_the_spell_and_imbuement_only_on_a_matching_weapon()
    {
        const string magic = "MelvorBase:Magic", staff = "MelvorBase:WaterStaff", strike = "MelvorBase:WaterStrike";
        const string drench = "MelvorBase:DrenchI", burn = "MelvorBase:BurnI";
        var lookup = new Lookups(TestEnv.Data, TestEnv.Index);
        var enemies = new EnemyView(lookup, new ItemView(lookup, null));
        var sim = new SimView(lookup, null, new CombatView(lookup, enemies, null), enemies);
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().AddRange(WorldCombat.Skills.ToDictionary(s => s.Entity,
                _ => new Flow(ExperienceTable.XpForLevel(99)))),
            Bank = Start.Bank.Add(staff, new Flow(1)),
        };
        var chosen = new TrainingSelection("MelvorBase:Golbin", "MelvorBase:Offensive",
            new Dictionary<string, string> { [Weapon] = staff }, new Dictionary<string, string>(), [], strike, drench);
        var input = sim.TrainingAt(world, magic);
        var options = input.Template.Slots.Single(s => s.SlotId == CombatOptimizer.ImbuementKey).Pool;
        Assert.Contains(drench, options);
        Assert.Contains(burn, options);
        var direct = CombatTrainer.Selected(input, chosen, default);
        Assert.NotNull(direct);
        Assert.True(direct.XpPerHour > 0);
        // An automatic search elsewhere in a list may have imbuements off.
        var study = new WorldTraining(sim, TestEnv.Data, new PlanLoadoutDto(Imbuement: "none"), new WorldTraining.Library())
            { Selection = chosen };
        var row = Assert.Single(study.Rows(world, magic, []));
        Assert.Equal(strike, row.Training!.Spell);
        Assert.Equal(drench, row.Training.Imbuement);
        Assert.Equal(direct.XpPerHour, row.XpPerHour, 8);
        Assert.Null(CombatTrainer.Selected(input, chosen with { Spell = null }, default));
        Assert.Null(CombatTrainer.Selected(input, chosen with { Spell = "MelvorBase:FireStrike" }, default));
        Assert.Null(CombatTrainer.Selected(input, chosen with { Imbuement = burn }, default));
    }
}
