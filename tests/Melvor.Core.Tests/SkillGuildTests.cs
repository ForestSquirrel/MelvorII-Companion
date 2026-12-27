// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class SkillGuildTests
{
    private static readonly DateTime Epoch = new(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);
    private const string Key = "crafting", Entity = "MelvorBase:Crafting", TaskId = "task", Item = "gems", Input = "ore";
    private const string ItemStat = Entity + "ItemGained|" + Item;
    private static readonly WorldSnapshot Start = new() { Time = Epoch };
    private static readonly Dictionary<string, double> Empty = [];

    private sealed class Rates(params PlanRow[] rows) : IWorldRates
    {
        public string? SkillEntity(string key) => key == Key ? Entity : "MelvorBase:Mining";
        public int TechniqueCap(string id) => 99;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) =>
            [.. rows.Where(r => (r.Skill ?? Key) == key).Select(r => r with { Skill = null })];
    }

    private static PlanRow Row(string id, double actions, double products = 0) =>
        new(id, id, true, 1, 0, actions, new Dictionary<string, double> { [Item] = products }, Empty)
        { Guild = new GuildEvents { Products = products } };

    private static GuildWork Counter(GuildMeasure measure, double max) =>
        new(TaskId, Key, measure, max) { Counter = new GuildTaskCounter(TaskId, max) };

    private static WorldGoal.Actions Count(GuildWork work, params string[] rows) =>
        new(work.Max) { RowIds = rows.ToHashSet(StringComparer.Ordinal), Work = work };

    private static readonly LoopOptions Loop = new() { WholeActions = true, Suppliers = [Key, "mining"] };

    [Fact]
    public void Whole_batches_earn_primary_products_and_rank_by_credit_instead_of_action_speed()
    {
        var rates = new Rates(Row("outside", 200, 2000), Row("small", 6, 6), Row("bulk", 4, 20));
        var product = Count(Counter(GuildMeasure.Products, 11), "small", "bulk");
        var policy = new ProductionPolicy(work: product.Work);
        var opts = new SearchOptions { Loop = Loop };
        var best = HorizonSearch.Solve(Start, rates, new AnyUpgrades(), Key, product, policy, opts);
        Assert.True(best.Best.Reached);
        var s = Assert.Single(best.Best.Merged());
        Assert.Equal("bulk", s.RowId);
        Assert.Equal(0.75, s.Hours);
        Assert.Equal(3, s.Actions);
        Assert.Equal(15, s.TaskProgress);
        var alternatives = HorizonSearch.Alternatives(Start, rates, new AnyUpgrades(), Key, product, policy, opts);
        Assert.Equal(2, alternatives.Count);
        Assert.Equal(11.0 / 6, alternatives.Single(a => a.Name == "small").Hours, 8);

        var actions = Count(Counter(GuildMeasure.Action, 11), "small", "bulk");
        var run = EventLoop.Run(Start, rates, Key, actions, new ProductionPolicy(work: actions.Work), Loop);
        Assert.Equal("small", Assert.Single(run.Merged()).RowId);
        Assert.Equal(11, run.Stretches.Sum(x => x.TaskProgress));
    }

    [Fact]
    public void An_item_gained_in_the_wrong_skill_does_not_count_even_when_it_supplies_the_requested_skill()
    {
        var craft = Row("polish", 5, 5) with { Costs = new Dictionary<string, double> { [Input] = 5 } };
        var mine = Row("find", 10) with { Gives = new Dictionary<string, double> { [Input] = 10, [Item] = 20 }, Skill = "mining" };
        var rates = new Rates(craft, mine);
        var work = new GuildWork(TaskId, Key, GuildMeasure.ItemGained, 9) { Subject = Item, Statistic = ItemStat };
        var start = Start with { Bank = Start.Bank.Add(Item, new Flow(99)), Statistics = Start.Statistics.Add(ItemStat, 4) };
        var goal = new ProductGoal(Item, work.Left(start), true) { Work = work };
        var run = EventLoop.Run(start, rates, Key, goal, new ProductionPolicy(product: goal), Loop);
        Assert.True(run.Reached);
        Assert.Equal(1.5, run.Hours, 8);
        Assert.Equal(114, run.End.Bank[Item].Value);
        Assert.Equal(0, run.Stretches.First().TaskProgress);
        Assert.Equal(5, run.Stretches.Last().TaskProgress);
        Assert.Equal(0, work.Rate(mine));
    }

    [Fact]
    public void The_tracker_uses_linked_task_progress_after_offline_play_or_a_change_of_activity()
    {
        var work = Counter(GuildMeasure.Products, 50) with { Counter = new GuildTaskCounter(TaskId, 50, new("prev", 20)) };
        var goal = Count(work, "row");
        var tracker = new PlanTracker(new Rates(Row("row", 5, 10)), new AnyUpgrades(), Key, goal, new ProductionPolicy(work: work),
            new TrackerOptions { Search = new SearchOptions { Loop = Loop } });
        static Observation At(int h, double progress, bool active = true) => new(Start with
        {
            Time = Epoch.AddHours(h),
            GuildTasks = Start.GuildTasks.Add("prev", new(0, true, false)).Add(TaskId, new(progress, false, false)),
            Statistics = Start.Statistics.Add(Entity + "RecipesCreated", h * 500),
        }, active ? Entity : null, active ? "row" : null);
        Assert.Equal(3, tracker.Adopt(At(0, 5), []).PlanHours, 8);
        Assert.Equal(20, tracker.GuildDone);
        Assert.Null(tracker.Actions);
        var midway = tracker.Observe(At(1, 38));
        Assert.False(tracker.Complete);
        Assert.Equal(38, tracker.GuildDone);
        Assert.Equal(1.2, midway.PlanHours, 8);
        var finish = tracker.Observe(At(12, 65, false));
        Assert.True(tracker.Complete);
        Assert.Equal(50, tracker.GuildDone);
        Assert.Equal(0, finish.PlanHours);
        Assert.False(finish.Replanned);
    }

    [Fact]
    public void Skill_statistic_progress_survives_sales_and_ignores_purchases()
    {
        var work = new GuildWork(TaskId, Key, GuildMeasure.ItemGained, 100) { Subject = Item, Statistic = ItemStat };
        var goal = new ProductGoal(Item, 10, true) { Work = work };
        var tracker = new PlanTracker(new Rates(Row("row", 5, 5)), new AnyUpgrades(), Key, goal, new ProductionPolicy(product: goal));
        static Observation At(int h, double gained, double bank) => new(Start with
        {
            Time = Epoch.AddHours(h),
            Bank = Start.Bank.Add(Item, new Flow(bank)),
            Statistics = Start.Statistics.Add(ItemStat, gained).Add("MelvorBase:BankItemFound|" + Item, 1000 + h * 200),
        }, Entity, "row");
        Assert.Equal(2, tracker.Adopt(At(0, 90, 50), []).PlanHours, 8);
        Assert.Equal(2, tracker.Observe(At(1, 90, 250)).PlanHours, 8);
        Assert.Equal(1, tracker.Observe(At(2, 95, 0)).PlanHours, 8);
        Assert.Equal(95, tracker.GuildDone);
        tracker.Observe(At(3, 100, 0));
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void The_damage_event_includes_overkill_and_one_HP_never_rolls_an_instant_cut()
    {
        Assert.Equal((1d, 1d, 0d), Woodcutting.ExpectedCut(1, 1, 1, 1));
        Assert.Equal((1d, 6d, 0d), Woodcutting.ExpectedCut(2, 0, 1, 1));
        Assert.Equal((1d, 4d, 0.5), Woodcutting.ExpectedCut(2, .5, 1, 1));
        Assert.Equal((1.75, 3d, .75), Woodcutting.ExpectedCut(3, .5, 0, 0));
    }

    private static WorldSkillTasks Catalogue()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        return new WorldSkillTasks(lk, new CalcView(lk, null),
            new MasteryView(lk, null, new EnemyView(lk, new ItemView(lk, null))));
    }

    private static WorldPlanRequestDto Request(string name) => new("skilltask", TaskId: "MelvorBase:" + name);

    [GameDataFact]
    public void The_catalogue_uses_attached_tasks_and_rejects_changes_to_their_requirements()
    {
        var catalogue = Catalogue();
        var skills = CalcView.SkillKeys.Where(s => s.Key is not ("farming" or "ranching")).Select(s => s.Entity).ToHashSet();
        var guild = new MasteryGuild(TestEnv.Data);
        var tasks = skills.SelectMany(entity => guild.AnalyzeSkill(entity, Start.GuildTasks, Start.State(TestEnv.Data))!.Tasks).ToList();
        Assert.Equal(1777, tasks.Count);
        Assert.Equal(1773, tasks.Count(t => !t.HasTrigger && catalogue.Supports(t.TaskId)));
        Assert.Equal(4, tasks.Count(t => t.HasTrigger && catalogue.Supports(t.TaskId)));
        foreach (var t in tasks.Where(t => catalogue.Supports(t.TaskId)))
        {
            var task = catalogue.Resolve(Start, new WorldPlanRequestDto("skilltask", TaskId: t.TaskId));
            Assert.Equal(t.TaskId, task.Info.Id);
            Assert.Equal(t.BasePoints, task.Info.Points);
            // Agility technique levels use the same display unit as skill levels.
            Assert.Equal(task.Work?.Measure == GuildMeasure.Level ? (int?)task.Info.Max : null, task.Info.TargetLevel);
            bool binary = t.HasTrigger || task.Info.Pet is not null;
            Assert.Equal(binary ? 1 : t.GoalMax ?? t.ConditionMax, task.Info.Max);
            Assert.Equal(binary ? 0 : t.GoalProgress ?? t.ConditionProgress, task.Info.Progress);
            Assert.False(string.IsNullOrWhiteSpace(task.Info.Rule));
            if (task.Goal(Start) is WorldGoal.Actions a) Assert.NotEmpty(a.RowIds!);
        }
        var original = Request("ThievingTask64");
        foreach (var request in new[] { original with { Count = 1 }, original with { Skill = "mining" }, original with { FromScratch = true },
            original with { Rows = ["MelvorBase:Carpenter"] }, original with { SecondTaskId = original.TaskId }, Request("AttackTask10"),
            Request("FishingPetTask1") with { Count = 2 }, Request("NotATask") })
            Assert.Throws<InvalidOperationException>(() => catalogue.Resolve(Start, request));
    }

    [GameDataFact]
    public void Eligible_actions_obey_both_recipe_filters_and_the_exact_type_of_event()
    {
        var catalogue = Catalogue();
        SkillTask Get(string id) => catalogue.Resolve(Start, Request(id));
        static string[] Names(SkillTask t) => [.. t.Rows!.Select(r => r.Split(':')[1]).Order(StringComparer.Ordinal)];
        var pick = Get("ThievingTask64");
        Assert.Equal(["LockedBankChest"], Names(pick));
        Assert.Equal(GuildMeasure.Action, pick.Work!.Measure);
        Assert.Equal(["Sapphire"], Names(Get("MiningTask58")));
        Assert.Equal(["YewLog"], Names(Get("FiremakingTask27")));
        Assert.Equal(["GlowingSushi"], Names(Get("CookingTask110")));
        Assert.Equal(GuildMeasure.Products, Get("CookingTask110").Work!.Measure);
        Assert.Equal(["RangedPotionP2A", "RangedPotionP2B"], Names(Get("HerbloreTask170")));
        Assert.DoesNotContain("MelvorBase:RangedPotionP2A", Get("HerbloreTask18").Rows!);
        Assert.Equal(["MysticAirStaff", "MysticEarthStaff", "MysticFireStaff", "MysticWaterStaff"], Names(Get("RunecraftingTask49")));
        Assert.Equal(GuildMeasure.Products, Get("RunecraftingTask49").Work!.Measure);
        Assert.Equal(GuildMeasure.Action, Get("CraftingTask48").Work!.Measure);
        Assert.Equal(130, Get("BeastcraftingTask85").Work!.Rate(Row("MelvorBase:RaptorBow", 10)));
        Assert.Equal(0, Get("BeastcraftingTask85").Work!.Rate(Row("MelvorBase:NotThisRecipe", 10)));
    }

    [GameDataFact]
    public void Saved_links_preservation_and_sale_value_use_their_own_units()
    {
        var catalogue = Catalogue();
        var linked = Start with { GuildTasks = Start.GuildTasks.Add("MelvorBase:SmithingTask37", new(0, true, false)) };
        var task = catalogue.Resolve(linked, Request("SmithingTask38"));
        Assert.Equal(80, task.Info.Progress);
        Assert.Equal(420, Assert.IsType<WorldGoal.Actions>(task.Goal(linked)).Count);
        var plate = Row("MelvorBase:AdamantPlatebody", 10) with { Guild = new GuildEvents { PreservationChance = .2 } };
        Assert.Equal(10, task.Work!.Rate(plate), 8);
        Assert.Equal(2, task.Work.Rate(plate with { RowId = "MelvorBase:AdamantDagger" }), 8);
        Assert.Equal(0, task.Work.Rate(plate with { RowId = "MelvorBase:IronDagger" }));
        Assert.Equal(0, task.Work.Rate(plate with { Guild = new GuildEvents() }));
        var value = catalogue.Resolve(linked, Request("SmithingTask90"));
        Assert.Equal(152, value.Work!.Rate(plate with
        {
            Gives = new Dictionary<string, double> { ["MelvorBase:AdamantiteBar"] = 2 },
            Earns = new Dictionary<string, double> { ["MelvorBase:GoldPieces"] = 1000 },
        }));
    }

    [GameDataFact]
    public void Catches_require_fish_first_tries_or_the_named_bait()
    {
        var catalogue = Catalogue();
        var row = Row("MelvorBase:WildChicken", 100, 300) with
        {
            Guild = new GuildEvents { FishCaught = 82, FirstTryCatches = 63, Bait = "MelvorBase:SeedBait" },
        };
        var fish = catalogue.Resolve(Start, Request("FishingTask10"));
        Assert.Equal(82, fish.Work!.Rate(row with { RowId = "MelvorBase:CalmShallows" }));
        var first = catalogue.Resolve(Start, Request("HuntingTask103"));
        Assert.Equal(63, first.Work!.Rate(row with { RowId = "MelvorBase:Harpy" }));
        var bait = catalogue.Resolve(Start, Request("HuntingTask62"));
        Assert.Equal(100, bait.Work!.Rate(row));
        Assert.Equal(0, bait.Work.Rate(row with { Guild = row.Guild! with { Bait = "Wrong" } }));
        Assert.Equal("MelvorBase:SeedBait", bait.Work.Subject);
    }

    [GameDataFact]
    public void Keyed_statistics_and_levels_are_absolute_across_gear_changes_and_imports()
    {
        var catalogue = Catalogue();
        const string evading = "MelvorBase:Evading";
        var world = Start with
        {
            Xp = Start.Xp.Add(Mining.Entity, new Flow(ExperienceTable.XpForLevel(85))),
            Techniques = Start.Techniques.Add(evading, new Flow(MoreProgressReader.TechniqueXpFor(34))),
            Statistics = Start.Statistics.Add("MelvorBase:AgilityCourseCompleted|MelvorBase:Arena2", 18)
                .Add("MelvorBase:CraftingItemGained|MelvorBase:Emerald", 49)
                .Add("MelvorBase:MiningItemGained|MelvorBase:Emerald", 999),
        };
        var mining = catalogue.Resolve(world, Request("MiningTask5"));
        Assert.Equal(85, mining.Info.Progress);
        Assert.Equal(ExperienceTable.XpForLevel(92), Assert.IsType<WorldGoal.Xp>(mining.Goal(world)).Total);
        var technique = catalogue.Resolve(world, Request("AgilityTask20"));
        Assert.Equal(34, technique.Info.Progress);
        Assert.Equal(MoreProgressReader.TechniqueXpFor(35), Assert.IsType<WorldGoal.Technique>(technique.Goal(world)).Total);
        var course = catalogue.Resolve(world, Request("AgilityTask55"));
        Assert.Equal(12, Assert.IsType<WorldGoal.Actions>(course.Goal(world)).Count);
        Assert.All(course.Rows!, id => Assert.StartsWith("MelvorBase:Arena2/", id));
        var product = catalogue.Resolve(world, Request("CraftingTask10"));
        Assert.Equal(49, product.Info.Progress);
        Assert.Equal(201, Assert.IsType<ProductGoal>(product.Goal(world)).Quantity);
    }

    [Fact]
    public void Shared_technique_xp_counts_only_until_each_target_and_tracking_uses_each_saved_level()
    {
        double target = MoreProgressReader.TechniqueXpFor(2);
        var targets = new Dictionary<string, double> { ["first"] = target, ["second"] = target };
        var work = new GuildWork(TaskId, Key, GuildMeasure.Techniques, 2) { Units = targets };
        var goal = new TechniqueSet(targets) { Work = work };
        var rates = new Rates(Row("shared", 10) with
        {
            Progress = new Dictionary<string, double> { ["first"] = 100, ["second"] = 50, ["other"] = 30 },
        });
        static WorldSnapshot At(int minute, double first, double second) => Start with
        {
            Time = Epoch.AddMinutes(minute),
            Techniques = Start.Techniques.Add("first", new Flow(first)).Add("second", new Flow(second)),
        };
        var start = At(0, target - 10, target - 15);
        var opts = Loop with { Techniques = TechniqueEvents.All };
        var run = EventLoop.Run(start, rates, Key, goal, new ProductionPolicy(work: work), opts);
        Assert.True(run.Reached);
        var step = Assert.Single(run.Merged());
        Assert.Equal(3, step.Actions, 8);
        Assert.Equal(25, step.TaskProgress!.Value, 8);
        Assert.Equal(10, step.TechniqueCredit!["first"], 8);
        Assert.Equal(15, step.TechniqueCredit["second"], 8);
        Assert.DoesNotContain("other", step.TechniqueCredit);
        Assert.Equal(target + 20, run.End.Techniques["first"].Value, 8);
        Assert.Equal(9, run.End.Techniques["other"].Value, 8);
        Assert.Equal(2, work.Read(run.End));

        var tracker = new PlanTracker(rates, new AnyUpgrades(), Key, goal, new ProductionPolicy(work: work),
            new TrackerOptions { Search = new SearchOptions { Loop = opts } });
        Assert.Equal(0.3, tracker.Adopt(new(start, Entity, "shared"), []).PlanHours, 8);
        var next = tracker.Observe(new(At(6, target + 40, target - 5), Entity, "shared"));
        Assert.Equal(1, tracker.GuildDone);
        Assert.False(tracker.Complete);
        Assert.Equal(0.1, next.PlanHours, 8);
        tracker.Observe(new(At(12, target + 60, target), null, null));
        Assert.True(tracker.Complete);
        Assert.Equal(2, tracker.GuildDone);
    }

    [GameDataFact]
    public void The_five_technique_task_credits_every_technique_once_and_includes_exact_level_boundaries()
    {
        double target = MoreProgressReader.TechniqueXpFor(35);
        var save = Start with
        {
            Techniques = Start.Techniques.Add("MelvorBase:Evading", new Flow(target))
                .Add("MelvorBase:Rappelling", new Flow(target - 0.25))
                .Add("MelvorBase:Climbing", new Flow(target + 300)),
        };
        var task = Catalogue().Resolve(save, Request("AgilityTask35"));
        Assert.Equal(2, task.Info.Progress);
        Assert.Equal(5, task.Info.Max);
        var goal = Assert.IsType<TechniqueSet>(task.Goal(save));
        Assert.Equal(5, goal.Targets.Count);
        Assert.Equal(2 * target + 0.25, goal.RemainingXp(save));
    }

    [GameDataFact]
    public void The_combat_progress_catalogue_reads_attached_levels_assignments_pets_and_Prayer_loot()
    {
        var catalogue = Catalogue();
        var guild = new MasteryGuild(TestEnv.Data);
        var tasks = WorldCombat.Skills.SelectMany(s =>
            guild.AnalyzeSkill(s.Entity, Start.GuildTasks, Start.State(TestEnv.Data))!.Tasks)
            .Where(t => !t.HasTrigger && catalogue.Supports(t.TaskId)).ToList();
        Assert.Equal(126, tasks.Count);
        int levels = 0, counts = 0, pets = 0;
        var drops = new List<string>();
        foreach (var t in tasks)
        {
            var task = catalogue.Resolve(Start, new("skilltask", TaskId: t.TaskId));
            Assert.True(task.Info.Combat);
            Assert.Equal(t.BasePoints, task.Info.Points);
            if (task.Info.Pet is { } pet)
            {
                Assert.False(t.ConditionMet);
                Assert.Equal(1, task.Info.Max);
                Assert.Equal(0, task.Info.Progress);
                Assert.Equal(pet.Id, task.Work!.Pet!.Id);
                pets++;
                continue;
            }
            Assert.Equal(t.ConditionMax, task.Info.Max);
            Assert.Equal(t.ConditionProgress, task.Info.Progress);
            if (task.Info.Master is { } master)
            {
                var goal = Assert.IsType<SlayerGoal>(task.Goal(Start));
                Assert.Equal(SlayerMeasure.Tasks, goal.Measure);
                Assert.Equal(master.Id, goal.Master);
                Assert.Equal(task.Info.Max, goal.Target);
                Assert.Equal(SlayerGoal.CompletedKey(master.Id), goal.Work!.Statistic);
                counts++;
            }
            else if (task.Info.CombatItem is { } item)
            {
                var goal = Assert.IsType<WorldGoal.Made>(task.Goal(Start));
                Assert.Equal("prayer", task.Info.Key);
                Assert.Equal(item.Id, goal.Item);
                Assert.Equal(task.Info.Max, goal.Quantity);
                Assert.Equal($"MelvorBase:CombatItemGained|{item.Id}", goal.Work!.Statistic);
                drops.Add(item.Id);
            }
            else
            {
                var goal = Assert.IsType<WorldGoal.Xp>(task.Goal(Start));
                Assert.Equal(task.Info.Skill.Id, goal.Skill);
                Assert.Equal(ExperienceTable.XpForLevel((int)task.Info.Max), goal.Total);
                levels++;
            }
        }
        Assert.Equal(8, pets);
        Assert.Equal(48, levels);
        Assert.Equal(36, counts);
        Assert.Equal(34, drops.Count);
        Assert.Equal(9, drops.Distinct().Count());
        Assert.Equal("1 task for Feriken", catalogue.Resolve(Start, Request("SlayerTask26")).Info.Label);
    }

    [GameDataFact]
    public void Prayer_loot_uses_all_time_combat_gains_and_rejects_replacing_the_item_or_target()
    {
        const string log = "MelvorBase:BlessedLog", stat = "MelvorBase:CombatItemGained|" + log;
        var world = Start with
        {
            Bank = Start.Bank.Add(log, new Flow(5000)),
            Statistics = Start.Statistics.Add(stat, 2810).Add("MelvorBase:WoodcuttingItemGained|" + log, 4000)
                .Add("MelvorBase:CombatItemGained|MelvorBase:BlessedOakLog", 6000),
        };
        var cat = Catalogue();
        var req = Request("PrayerTask113");
        var task = cat.Resolve(world, req);
        Assert.Equal(2810, task.Info.Progress);
        Assert.Equal(3000, task.Info.Max);
        Assert.Equal(log, task.Info.CombatItem!.Id);
        var goal = Assert.IsType<WorldGoal.Made>(task.Goal(world));
        Assert.Equal(190, goal.Quantity);
        Assert.Equal(task.Info.Progress, WorldCombat.Gained(world, goal.Item));
        var after = world with { Statistics = world.Statistics.SetItem(stat, 3002), Bank = Start.Bank };
        var done = cat.Resolve(after, req);
        Assert.Equal(3000, done.Info.Progress);
        Assert.Equal(0, done.Work!.Left(after));
        foreach (var bad in new[] { req with { Item = log }, req with { Quantity = 10 }, req with { MasterId = "MelvorBase:Kuren" },
            req with { FromScratch = true }, req with { Enemy = "MelvorBase:Treant" }, req with { Rows = ["logs"] } })
            Assert.Throws<InvalidOperationException>(() => cat.Resolve(world, bad));
    }

    [GameDataFact]
    public void A_Guild_target_is_absolute_and_only_a_Slayer_level_lets_the_player_choose_a_master()
    {
        var catalogue = Catalogue();
        const string kuren = "MelvorBase:Kuren", other = "MelvorBase:Allevia";
        var world = Start with
        {
            Xp = Start.Xp.Add("MelvorBase:Slayer", new Flow(ExperienceTable.XpForLevel(77))),
            Statistics = Start.Statistics.Add(SlayerGoal.CompletedKey(kuren), 13).Add(SlayerGoal.CompletedKey(other), 90),
        };
        var task = catalogue.Resolve(world, Request("SlayerTask10"));
        Assert.Equal(13, task.Info.Progress);
        var goal = Assert.IsType<SlayerGoal>(task.Goal(world));
        Assert.Equal(kuren, goal.Master);
        Assert.Equal(20, goal.Target);
        Assert.Equal(7, goal.Work!.Left(world));
        Assert.False(goal.Met(world));
        var after = world with { Statistics = world.Statistics.SetItem(SlayerGoal.CompletedKey(kuren), 23) };
        Assert.True(goal.Met(after));
        Assert.Equal(20, catalogue.Resolve(after, Request("SlayerTask10")).Info.Progress);
        var level = catalogue.Resolve(world, Request("SlayerTask6") with { MasterId = other });
        Assert.Equal(77, level.Info.Progress);
        var training = Assert.IsType<SlayerGoal>(level.Goal(world, other));
        Assert.Equal(SlayerMeasure.Level, training.Measure);
        Assert.Equal(other, training.Master);
        Assert.Equal(ExperienceTable.XpForLevel(80), training.Target);
        foreach (var bad in new[] { Request("SlayerTask10") with { MasterId = other }, Request("AttackTask6") with { MasterId = kuren },
            Request("SlayerTask10") with { Count = 5 }, Request("SlayerTask6") with { TargetLevel = 90 } })
            Assert.Throws<InvalidOperationException>(() => catalogue.Resolve(world, bad));
    }

    [GameDataFact]
    public void Equipment_catalogue_uses_only_the_named_item_and_saved_trigger_in_all_145_Guild_tasks()
    {
        var catalogue = Catalogue();
        var guild = new MasteryGuild(TestEnv.Data);
        var tasks = CalcView.SkillKeys.Concat(WorldCombat.Skills)
            .Where(s => s.Key != "ranching")
            .SelectMany(s => guild.AnalyzeSkill(s.Entity, Start.GuildTasks, Start.State(TestEnv.Data))!.Tasks)
            .Where(t => t.HasTrigger).ToList();
        Assert.Equal(145, tasks.Count);
        int equipment = 0, belts = 0;
        var seen = new HashSet<string>();
        foreach (var t in tasks)
        {
            Assert.True(catalogue.Supports(t.TaskId));
            var request = new WorldPlanRequestDto("skilltask", TaskId: t.TaskId);
            var task = catalogue.Resolve(Start, request);
            var definition = TestEnv.Data.Get("MasteryGuildTask", t.TaskId)!.Json.GetProperty("TriggerGoal");
            string id = definition.GetProperty("Data").GetProperty("Item").GetString()!;
            seen.Add(id);
            Assert.Equal(t.BasePoints, task.Info.Points);
            Assert.Equal(id, task.Info.EquipItem!.Id);
            Assert.Equal(1, task.Info.Max);
            Assert.Equal(0, task.Info.Progress);
            var goal = Assert.IsType<ProductGoal>(task.Goal(Start));
            Assert.Equal(id, goal.Item);
            Assert.False(goal.Gain);
            Assert.Equal(1, goal.Quantity);
            var equip = goal.Equip!;
            Assert.Equal(t.TaskId, equip.TaskId);
            Assert.Equal(id, equip.Item);
            Assert.False(equip.Ready(Start));
            if (definition.GetProperty("Type").GetString() == "MelvorBase:EquipmentItemEquipped")
            {
                Assert.Null(equip.Toolbelt);
                Assert.Contains("Combat", equip.Slot);
                equipment++;
            }
            else
            {
                Assert.Equal("MelvorBase:Thieving", equip.Toolbelt);
                Assert.Contains("Thieving Tool", equip.Slot);
                belts++;
            }
            var completed = Start with { GuildTasks = Start.GuildTasks.Add(t.TaskId, new(0, false, true)) };
            var done = catalogue.Resolve(completed, request);
            Assert.Null(done.Info.Unavailable);
            Assert.Equal(1, done.Info.Progress);
        }
        Assert.Equal(141, equipment);
        Assert.Equal(4, belts);
        Assert.Equal(120, seen.Count);
    }

    [GameDataFact]
    public void Equipment_checks_all_skill_levels_and_rejects_an_overridden_item_master_or_source()
    {
        var catalogue = Catalogue();
        var request = Request("SlayerTask101");
        const string id = "MelvorBase:GemDragonscaleShield";
        var world = Start with
        {
            Bank = Start.Bank.Add(id, new Flow(1)),
            Xp = Start.Xp.Add("MelvorBase:Defence", new Flow(ExperienceTable.XpForLevel(88)))
                .Add(TrainingObjective.Slayer, new Flow(ExperienceTable.XpForLevel(78) - 1)),
        };
        var locked = catalogue.Resolve(world, request);
        Assert.Contains("Slayer 78", locked.Info.Unavailable);
        var ready = world with { Xp = world.Xp.SetItem(TrainingObjective.Slayer, new Flow(ExperienceTable.XpForLevel(78))) };
        var first = catalogue.Resolve(ready, request);
        Assert.Null(first.Info.Unavailable);
        Assert.Equal(0, first.Info.Progress);
        Assert.Contains("Equip", first.Info.Setup);
        var lowered = ready with { Xp = ready.Xp.Remove("MelvorBase:Defence") };
        Assert.Contains("Defence 88", catalogue.Resolve(lowered, request).Info.Unavailable);
        foreach (var bad in new[] { request with { MasterId = "MelvorBase:Telbran" }, request with { Item = id },
            request with { Quantity = 1 }, request with { FromScratch = true }, request with { Rows = ["shield"] } })
            Assert.Throws<InvalidOperationException>(() => catalogue.Resolve(ready, bad));
    }

    [Fact]
    public void Following_waits_for_the_equip_trigger_through_bank_and_loadout_changes()
    {
        var gear = new GuildEquipment(TaskId, Item, "Amulet", "Combat · Amulet", null);
        var goal = new ProductGoal(Item, 1) { Equip = gear };
        var rates = new Rates(Row("make", 1, 1) with { Gives = new Dictionary<string, double> { [Item] = 1 } });
        var tracker = new PlanTracker(rates, new AnyUpgrades(), Key, goal, new ProductionPolicy(product: goal));
        Assert.Equal(1, tracker.Adopt(new(Start, null, null), []).PlanHours, 7);
        Assert.False(tracker.ReadyToEquip);
        SyncReport At(WorldSnapshot w, double hour) => tracker.Observe(new(w with { Time = Epoch.AddHours(hour) }, null, null));
        var held = Start with { Bank = Start.Bank.Add(Item, new Flow(1)) };
        var bank = At(held, 1);
        Assert.True(tracker.ReadyToEquip);
        Assert.Equal("Equip Amulet (Combat · Amulet)", bank.Next);
        Assert.Equal(0, bank.PlanHours);
        Assert.False(tracker.Complete);
        Assert.Equal(0, tracker.GuildDone);
        Assert.DoesNotContain(bank.Interrupts, i => i.What.Contains("goal is reached"));
        var stored = Start with { StoredGear = Start.StoredGear.Add(Item, 1) };
        Assert.Contains("Switch to the loadout", At(stored, 2).Next);
        var worn = Start with { Worn = Start.Worn.Add("slot", new WornSlot(Item, 1, false)) };
        Assert.Contains("Unequip and re-equip", At(worn, 3).Next);
        Assert.False(tracker.Complete);
        // Selling or moving the only copy away before activating the trigger reopens the supply route.
        Assert.Equal(1, At(Start, 4).PlanHours, 7);
        Assert.False(tracker.ReadyToEquip);
        var wrong = held with { GuildTasks = held.GuildTasks.Add("other", new(0, false, true)).Add(TaskId, new(1, true, false)) };
        Assert.Equal("Equip Amulet (Combat · Amulet)", At(wrong, 5).Next);
        Assert.Equal(0, tracker.GuildDone);
        var met = Start with { GuildTasks = Start.GuildTasks.Add(TaskId, new(0, false, true)) };
        Assert.Equal("done", At(met, 6).Next);
        Assert.True(tracker.Complete);
        Assert.False(tracker.ReadyToEquip);
        Assert.Equal(1, tracker.GuildDone);
    }

    [Fact]
    public void A_toolbelt_trigger_requires_a_copy_in_the_correct_skill_and_survives_using_the_last_one()
    {
        var goal = new ProductGoal(Item, 1) { Equip = new GuildEquipment(TaskId, Item, "Key", "Thieving toolbelt", Entity) };
        var belt = WorldSnapshot.Empty<ToolSlot>().Add("slot", new ToolSlot(Item, 1));
        var other = Start with { Toolbelts = Start.Toolbelts.Add("other", belt), StoredGear = Start.StoredGear.Add(Item, 1) };
        Assert.Equal(0, goal.Owned(other));
        var world = Start with { Toolbelts = Start.Toolbelts.Add(Entity, belt) };
        Assert.Equal(1, goal.Owned(world));
        Assert.Equal(0, new ProductGoal(Item, 1).Owned(world));
        var tracker = new PlanTracker(new Rates(), new AnyUpgrades(), Key, goal, new ProductionPolicy(product: goal));
        Assert.Contains("re-equip", tracker.Adopt(new(world, null, null), []).Next);
        Assert.False(tracker.Complete);
        var used = Start with { Time = Epoch.AddMinutes(1), GuildTasks = Start.GuildTasks.Add(TaskId, new(0, false, true)) };
        Assert.Equal("done", tracker.Observe(new(used, null, null)).Next);
        Assert.Equal(1, tracker.GuildDone);
    }

    [GameDataFact]
    public void Passive_Guild_catalogue_binds_every_named_harvest_and_skill_inventory_counter()
    {
        var catalogue = Catalogue();
        var guild = new MasteryGuild(TestEnv.Data);
        var tasks = new[] { Farming.Entity, Ranching.Entity }
            .SelectMany(id => guild.AnalyzeSkill(id, Start.GuildTasks, Start.State(TestEnv.Data))!.Tasks)
            .Select(t => (t.TaskId, task: TestEnv.Data.Get("MasteryGuildTask", t.TaskId)!))
            .Where(x => catalogue.Supports(x.TaskId))
            .Select(x => (info: catalogue.Resolve(Start, new("skilltask", TaskId: x.TaskId)), raw: x.task.Json))
            .Where(x => x.info.Info.PassiveItem is not null).ToList();
        Assert.Equal(156, tasks.Count);
        Assert.Equal(47, tasks.Count(x => x.info.Work!.Measure == GuildMeasure.Harvest));
        Assert.Equal(68, tasks.Count(x => x.info.Work!.Measure == GuildMeasure.ItemGained && x.info.Info.Key == "farming"));
        Assert.Equal(41, tasks.Count(x => x.info.Work!.Measure == GuildMeasure.ItemGained && x.info.Info.Key == "ranching"));
        foreach (var (task, raw) in tasks)
        {
            var credited = task.Work!;
            var goal = Assert.IsType<ProductGoal>(task.Goal(Start));
            Assert.True(goal.Gain);
            Assert.Equal(task.Info.PassiveItem!.Id, goal.Item);
            Assert.Equal(task.Info.Max, goal.Quantity);
            Assert.Same(credited, goal.Work);
            if (credited.Measure == GuildMeasure.Harvest)
            {
                var data = raw.GetProperty("Goal").GetProperty("Data");
                Assert.Equal(data.GetProperty("Recipe").GetString(), credited.Subject);
                Assert.Equal(data.GetProperty("MaxProgress").GetDouble(), goal.Quantity);
                var crop = TestEnv.Data.Get("FarmingRecipe", credited.Subject!)!;
                Assert.Equal(crop.Json.GetProperty("Product").GetProperty("Item").GetString(), goal.Item);
                Assert.Equal(task.Info.Id, credited.Counter!.TaskId);
            }
            else
            {
                var data = raw.GetProperty("ConditionGoal").GetProperty("Data");
                Assert.Equal(data.GetProperty("Item").GetString(), goal.Item);
                Assert.Equal(data.GetProperty("Value").GetDouble(), goal.Quantity);
                Assert.Equal(task.Info.Skill.Id + "ItemGained|" + goal.Item, credited.Statistic);
            }
        }
        var linked = Start with { GuildTasks = Start.GuildTasks.Add("MelvorBase:FarmingTask91", new(1, true, true)) };
        var willow = catalogue.Resolve(linked, Request("FarmingTask92"));
        Assert.Equal(1, willow.Info.Progress);
        Assert.Equal(4, Assert.IsType<ProductGoal>(willow.Goal(linked)).Quantity);
    }

    [GameDataFact]
    public void Ranching_catalogue_uses_species_statistics_and_linked_pet_counters()
    {
        var catalogue = Catalogue();
        var guild = new MasteryGuild(TestEnv.Data);
        var tasks = guild.AnalyzeSkill(Ranching.Entity, Start.GuildTasks, Start.State(TestEnv.Data))!.Tasks
            .Where(t => catalogue.Supports(t.TaskId)).Select(t => catalogue.Resolve(Start, new("skilltask", TaskId: t.TaskId)))
            .Where(t => t.Info.RanchTask && t.Info.HerdSize is null).ToList();
        Assert.Equal(58, tasks.Count);
        Assert.Equal(52, tasks.Count(t => t.Work!.Measure == GuildMeasure.AnimalHours));
        Assert.Equal(6, tasks.Count(t => t.Work!.Measure == GuildMeasure.PetAnimals));
        foreach (var task in tasks)
        {
            var raw = TestEnv.Data.Get("MasteryGuildTask", task.Info.Id)!.Json;
            var work = task.Work!;
            Assert.Same(work, Assert.IsType<RanchGoal>(task.Goal(Start)).Work);
            if (work.Measure == GuildMeasure.AnimalHours)
            {
                var data = raw.GetProperty("ConditionGoal").GetProperty("Data");
                Assert.Equal(data.GetProperty("Animal").GetString(), task.Info.Animal!.Id);
                Assert.Equal(task.Info.Animal.Id, work.Subject);
                Assert.Equal(data.GetProperty("Statistic").GetString() + "|" + work.Subject, work.Statistic);
                Assert.Equal(data.GetProperty("Value").GetDouble(), work.Max);
                Assert.Contains("animal hours", task.Info.Label);
                Assert.Contains(task.Info.Animal.Name, task.Info.Label);
            }
            else
            {
                var data = raw.GetProperty("Goal").GetProperty("Data");
                Assert.Equal(data.GetProperty("MaxProgress").GetDouble(), work.Max);
                Assert.Equal(task.Info.Id, work.Counter!.TaskId);
                Assert.Null(task.Info.Animal);
            }
        }
        var linked = Start with { GuildTasks = Start.GuildTasks.Add("MelvorBase:RanchingTask135", new(10, true, true)) };
        var pet = catalogue.Resolve(linked, Request("RanchingTask136"));
        Assert.Equal(10, pet.Info.Progress);
        Assert.Equal(50, pet.Work!.Left(linked));
    }

    [GameDataFact]
    public void Passive_training_uses_the_Guild_level_and_the_pet_trigger_for_both_skills()
    {
        var catalogue = Catalogue();
        var guild = new MasteryGuild(TestEnv.Data);
        foreach (var entity in new[] { Farming.Entity, Ranching.Entity })
        {
            var all = guild.AnalyzeSkill(entity, Start.GuildTasks, Start.State(TestEnv.Data))!.Tasks;
            Assert.All(all, t => Assert.True(catalogue.Supports(t.TaskId), t.TaskId));
            var tasks = all.Select(t => catalogue.Resolve(Start, new("skilltask", TaskId: t.TaskId)))
                .Where(t => t.Info.PassiveTraining).ToList();
            Assert.Equal(7, tasks.Count);
            var pet = Assert.Single(tasks, t => t.Info.Pet is not null);
            Assert.Null(pet.Info.TargetLevel);
            Assert.Equal(entity, pet.Work!.Pet!.Entity);
            Assert.Equal(GuildMeasure.Pet, pet.Work.Measure);
            var levels = tasks.Where(t => t.Info.Pet is null).OrderBy(t => t.Info.Max).ToList();
            Assert.Equal([10, 30, 60, 80, 92, 99], levels.Select(t => t.Info.Max));
            foreach (var t in levels)
            {
                Assert.Equal(GuildMeasure.Level, t.Work!.Measure);
                Assert.Equal((int)t.Info.Max, t.Info.TargetLevel);
                Assert.Equal(entity, t.Work.Subject);
                var goal = Assert.IsType<PassiveTraining>(t.Goal(Start));
                Assert.Equal(entity, goal.Entity);
                Assert.Equal(ExperienceTable.XpForLevel((int)t.Info.Max), goal.Target(Start, Luck.Default));
            }
        }
    }
}
