using Melvor.Calc.Planning;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class PlannerTests
{
    private const string Smith = "MelvorBase:Smithing";
    private const string Mine = "MelvorBase:Mining";

    /// <summary>
    /// A made-up world: mining "ore" (1000 XP/h, 100 ore/h); smithing "bar" (2000 XP/h, 50 bars/h from 100 ore/h,
    /// level 1) and "fastbar" (4000 XP/h from level 10, same bars and ore).
    /// </summary>
    private sealed class FakeRates : IPlanRates
    {
        public int RowsCalls;
        public string ItemName(string itemId) => itemId;
        public string SkillName(string s) => s;
        public string? SkillEntity(string key) => key switch { "smithing" => Smith, "mining" => Mine, _ => null };

        public IReadOnlyList<PlanRow> Rows(string skillKey, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null)
        {
            RowsCalls++;
            int lv(string s) => ExperienceTable.LevelFromXp(xp.GetValueOrDefault(s));
            // Option "pick" = "on" doubles mining's ore per hour (a calculator option such as a hunting trap).
            double ore = options?.GetValueOrDefault("pick") == "on" ? 200 : 100;
            return skillKey switch
            {
                "mining" => [new PlanRow("ore", "Ore", true, 1, 1000, 100, D(("ore", ore)), D())],
                "smithing" =>
                [
                    new PlanRow("bar", "Bar", true, 1, 2000, 50, D(("bar", 50)), D(("ore", 100))),
                    new PlanRow("fastbar", "Fast bar", lv(Smith) >= 10, 10, 4000, 50, D(("bar", 50)), D(("ore", 100))),
                    // A kit takes ore and a pick, and the pick takes ore too (a Trap's String and its Net's String).
                    new PlanRow("kit", "Kit", true, 1, 1, 50, D(("kit", 50)), D(("ore", 100), ("pick", 10))),
                    new PlanRow("pick", "Pick", true, 1, 1, 50, D(("pick", 50)), D(("ore", 100))),
                ],
                _ => [],
            };
        }

        public IReadOnlyList<PlanProducer> Producers(string itemId) => itemId switch
        {
            "ore" => [new PlanProducer("mining", "ore")],
            "bar" => [new PlanProducer("smithing", "bar"), new PlanProducer("smithing", "fastbar")],
            "kit" => [new PlanProducer("smithing", "kit")],
            "pick" => [new PlanProducer("smithing", "pick")],
            _ => [],
        };

        public double? UnitHours(string itemId) => itemId == "ore" ? 0.01 : null;

        public List<PlanCombatSource> Fights { get; } = [];

        public IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel) =>
            Fights.Where(f => f.Gives.ContainsKey(itemId)).ToList();

        public PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
            Action<string, int, int>? progress, CancellationToken cancel)
        {
            progress?.Invoke("training", 1, 2);
            progress?.Invoke("training", 2, 2);
            return new PlanCombatSpot(skills.ToDictionary(s => s, _ => 10_000.0), "spot:" + string.Join(",", skills));
        }

        internal static Dictionary<string, double> D(params (string K, double V)[] kv) => kv.ToDictionary(x => x.K, x => x.V, StringComparer.Ordinal);
    }

    private static Dictionary<string, double> D(params (string K, double V)[] kv) => FakeRates.D(kv);

    private static Dictionary<string, double> Xp(double smith = 0, double mine = 0) => new(StringComparer.Ordinal) { [Smith] = smith, [Mine] = mine };

    [Fact]
    public void Level_goal_sums_hours_and_switches_to_the_faster_row_once_unlocked()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9 });
        var r = planner.Run([new SkillLevelGoal("g", "smithing", 15, LevelMethod.Fastest, [])]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        Assert.Equal(2, step.Segments.Count);
        Assert.Equal("bar", step.Segments[0].RowId);
        Assert.Equal(1, step.Segments[0].FromLevel);
        Assert.Equal(10, step.Segments[0].ToLevel);
        Assert.Equal("fastbar", step.Segments[1].RowId);
        Assert.Equal(15, step.Segments[1].ToLevel);
        double expected = ExperienceTable.XpForLevel(10) / 2000 + (ExperienceTable.XpForLevel(15) - ExperienceTable.XpForLevel(10)) / 4000;
        Assert.Equal(expected, r.TotalHours, 6);
        var skill = Assert.Single(r.Skills);
        Assert.Equal(15, skill.ToLevel);
        Assert.Empty(r.Shopping);
    }

    [Fact]
    public void Chosen_rows_restrict_the_pick()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9 });
        var r = planner.Run([new SkillLevelGoal("g", "smithing", 15, LevelMethod.Chosen, ["bar"])]);
        Assert.All(r.Steps[0].Segments, s => Assert.Equal("bar", s.RowId));
        Assert.Equal(ExperienceTable.XpForLevel(15) / 2000, r.TotalHours, 6);
    }

    [Fact]
    public void Missing_inputs_become_sub_steps()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>());
        var r = planner.Run([new ActionGoal("g", "smithing", ["bar"], 100)]);
        var step = r.Steps[0];
        Assert.Equal(2, step.Hours, 6); // 100 crafts at 50/h
        var ore = Assert.Single(step.Children);
        Assert.Equal("ore", ore.ItemId);
        Assert.Equal(2, ore.Hours, 6); // 200 ore at 100/h
        Assert.Empty(step.Missing);
        Assert.Empty(r.Shopping);
        Assert.Equal(0, r.BankChange.GetValueOrDefault("ore"), 6);
    }

    [Fact]
    public void Bought_inputs_go_to_the_shopping_list_with_unit_hours()
    {
        var goal = new ActionGoal("g", "smithing", ["bar"], 100) { Sources = new Dictionary<string, string> { ["ore"] = Planner.BuySource } };
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>()).Run([goal]);
        var line = Assert.Single(r.Shopping);
        Assert.Equal("ore", line.ItemId);
        Assert.Equal(200, line.Quantity, 6);
        Assert.Equal(0.01, line.UnitHours);
    }

    [Fact]
    public void Ordered_goals_share_xp_and_bank()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>());
        var r = planner.Run(
        [
            new ActionGoal("mine", "mining", ["ore"], 200),   // 2 h, 200 ore into the bank
            new ActionGoal("smith", "smithing", ["bar"], 100), // spends exactly that ore
        ]);
        Assert.Empty(r.Shopping);
        Assert.Equal(200, r.Steps[1].FromBank["ore"], 6);
        Assert.Equal(100, r.BankChange["bar"], 6);
        Assert.False(r.BankChange.ContainsKey("ore"));
    }

    private static PlanLists Lists(string[]? free = null, string[]? banned = null) =>
        new((free ?? []).ToHashSet(StringComparer.Ordinal), (banned ?? []).ToHashSet(StringComparer.Ordinal));

    [Fact]
    public void Whitelisted_inputs_are_free_not_made_bought_or_spent()
    {
        var bank = new Dictionary<string, double> { ["ore"] = 30 };
        var planner = new Planner(new FakeRates(), Xp(), bank, lists: Lists(free: ["ore"]));
        var r = planner.Run([new ItemGoal("g", "kit", 50, UseBank: false)]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        // Only the pick is made (its ore is free too); no ore step, nothing missing, the bank's ore untouched.
        var pick = Assert.Single(step.Children);
        Assert.Equal("pick", pick.ItemId);
        Assert.Equal(100, step.Free["ore"], 6);       // 50 kits: 100 ore
        Assert.Equal(20, pick.Free["ore"], 6);        // 10 picks: 20 ore
        Assert.False(step.Consumed.ContainsKey("ore"));
        Assert.Empty(r.Shopping);
        Assert.Equal(120, r.Free!["ore"], 6);
        Assert.False(r.BankChange.ContainsKey("ore"));
    }

    [Fact]
    public void Whitelisted_item_goal_is_free_and_reached()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>(), lists: Lists(free: ["bar"]))
            .Run([new ItemGoal("g", "bar", 10, UseBank: true)]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        Assert.Equal(0, r.TotalHours, 6);
        Assert.Equal(10, step.Free["bar"], 6);
        Assert.Empty(r.Shopping);
    }

    [Fact]
    public void Blacklisted_input_rules_out_the_rows_that_spend_it()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9, ["pick"] = 1e9 }, lists: Lists(banned: ["pick"]))
            .Run([new ActionGoal("g", "smithing", ["kit"], 10)]);
        var step = Assert.Single(r.Steps);
        Assert.False(step.Reached);
        Assert.Contains(step.Notes, n => n.Contains("blacklisted", StringComparison.Ordinal));
        Assert.Equal(0, step.Hours, 6);
    }

    [Fact]
    public void Blacklisted_item_is_never_got_but_owned_ones_count()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["pick"] = 3 }, lists: Lists(banned: ["pick"]))
            .Run([new ItemGoal("g", "pick", 5, UseBank: true)]);
        var step = Assert.Single(r.Steps);
        Assert.False(step.Reached);
        Assert.Equal(3, step.FromBank["pick"], 6);
        Assert.Equal(2, step.Missing["pick"], 6);
        Assert.Empty(step.Segments);
    }

    [Fact]
    public void Blacklisted_main_product_rules_a_row_out_but_a_byproduct_does_not()
    {
        var lists = Lists(banned: ["gem"]);
        var mine = new PlanRow("ore", "Ore", true, 1, 1000, 100, D(("ore", 100), ("gem", 1)), D());
        var cut = new PlanRow("gem", "Gem", true, 1, 1000, 100, D(("gem", 50)), D());
        Assert.False(lists.Bans(mine));
        Assert.True(lists.Bans(cut));
        Assert.False(PlanLists.None.Bans(cut));
    }

    [Fact]
    public void Level_goal_skips_rows_making_a_blacklisted_item()
    {
        // Banning bars leaves only kit and pick (1 XP/h each): the level goal must use one of those.
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double> { ["ore"] = 1e9, ["pick"] = 1e9 }, lists: Lists(banned: ["bar"]))
            .Run([new SkillLevelGoal("g", "smithing", 2, LevelMethod.Fastest, [])]);
        Assert.DoesNotContain(r.Steps[0].Segments, x => x.RowId is "bar" or "fastbar");
        Assert.NotEmpty(r.Steps[0].Segments);
    }

    [Fact]
    public void Item_goal_gets_its_inputs_first()
    {
        var planner = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>());
        var r = planner.Run([new ItemGoal("g", "bar", 50, UseBank: true)]);
        var step = Assert.Single(r.Steps);
        Assert.True(step.Reached);
        var child = Assert.Single(step.Children);
        Assert.Equal("ore", child.ItemId);
        Assert.Equal(1, child.Hours, 6);     // 100 ore at 100/h
        Assert.Equal(1, step.Hours, 6);      // 50 bars at 50/h
        Assert.Equal(2, r.TotalHours, 6);
        Assert.Empty(r.Shopping);
    }

    [Fact]
    public void Item_goal_uses_the_bank_when_allowed_and_not_otherwise()
    {
        var bank = new Dictionary<string, double> { ["bar"] = 30, ["ore"] = 1e9 };
        var a = new Planner(new FakeRates(), Xp(), bank).Run([new ItemGoal("g", "bar", 50, UseBank: true)]);
        Assert.Equal(20.0 / 50, a.TotalHours, 6);
        // From scratch: the 50 bars (1 h) and their 100 ore (1 h); the bank's ore is ignored too.
        var b = new Planner(new FakeRates(), Xp(), bank).Run([new ItemGoal("g", "bar", 50, UseBank: false)]);
        Assert.Equal(2, b.TotalHours, 6);
    }

    [Fact]
    public void Locked_action_is_reported_not_reached()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>()).Run([new ActionGoal("g", "smithing", ["fastbar"], 10)]);
        Assert.False(r.Steps[0].Reached);
        Assert.Contains(r.Steps[0].Notes, n => n.Contains("unlocked", StringComparison.Ordinal));
    }

    [Fact]
    public void Combat_goal_uses_the_given_rates()
    {
        var rates = new Dictionary<string, double> { ["MelvorBase:Attack"] = 20_000, ["MelvorBase:Hitpoints"] = 5_000 };
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>())
            .Run([new CombatLevelGoal("g", ["MelvorBase:Attack"], 30, rates, null)]);
        Assert.Equal(ExperienceTable.XpForLevel(30) / 20_000, r.TotalHours, 6);
        Assert.Contains(r.Skills, s => s.Skill == "MelvorBase:Hitpoints" && s.XpGained > 0);
    }

    [Fact]
    public void Rows_are_asked_once_per_level_not_per_segment_merge()
    {
        var fake = new FakeRates();
        new Planner(fake, Xp(), new Dictionary<string, double> { ["ore"] = 1e9 }).Run([new SkillLevelGoal("g", "smithing", 20, LevelMethod.Fastest, [])]);
        Assert.InRange(fake.RowsCalls, 19, 21);
    }

    [Fact]
    public void Combat_search_progress_reaches_the_caller()
    {
        var seen = new List<PlanProgress>();
        new Planner(new FakeRates(), Xp(), new Dictionary<string, double>())
            .Run([new ActionGoal("a", "mining", ["ore"], 10), new CombatLevelGoal("g", ["MelvorBase:Attack"], 10, null, null)], seen.Add);
        Assert.Contains(seen, p => p.Phase == "training" && p.GoalsDone == 1 && p.Done == 1 && p.Total == 2);
        var half = seen.First(p => p.Phase == "training" && p.Done == 1);
        Assert.Equal(0.75, half.Fraction, 6);
        Assert.Equal(1, seen[^1].Fraction, 6);
    }

    [Fact]
    public void Enemy_drop_is_a_source_when_no_skill_makes_it()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 100, D(("MelvorBase:Attack", 5000)), D(("hide", 50), ("bones", 100)), D(("food", 20))));
        var r = new Planner(rates, Xp(), D(("food", 1000))).Run([new ItemGoal("g", "hide", 100, true)]);
        var step = r.Steps[0];
        Assert.True(step.Reached);
        Assert.Equal("dragon", step.Enemy);
        Assert.Equal(2, step.Hours, 6);
        Assert.Equal(200, step.Kills, 6);
        Assert.Equal(200, step.Produced["bones"], 6);
        Assert.Equal(40, step.FromBank["food"], 6);
        Assert.Equal(10_000, step.Skills.Single(k => k.Skill == "MelvorBase:Attack").XpGained, 6);
        Assert.Empty(r.Shopping);
    }

    [Fact]
    public void Enemy_the_gear_cannot_kill_is_named_not_used()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 0, D(), D(("hide", 0)), D()));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 10, false)]).Steps[0];
        Assert.False(step.Reached);
        Assert.Null(step.Enemy);
        Assert.Contains(step.Notes, n => n.Contains("Dragon") && n.Contains("kills none"));
    }

    [Fact]
    public void Fight_with_a_searched_loadout_names_it()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 100, D(), D(("hide", 10)), D(), Loadout: "dragon|sig"));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 10, false)]).Steps[0];
        Assert.Equal("dragon|sig", step.FightLoadout);
        Assert.Equal(["dragon"], step.DroppedBy);
    }

    [Fact]
    public void Best_loadout_that_cannot_kill_says_so()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("dragon", "Dragon", 0, D(), D(("hide", 0)), D(), Loadout: "dragon|sig"));
        var step = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "hide", 10, false)]).Steps[0];
        Assert.Contains(step.Notes, n => n.Contains("even the best loadout"));
    }

    [Fact]
    public void Chosen_source_beats_the_fastest()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("rock", "Rock golem", 100, D(), D(("ore", 10)), D()));
        var goal = new ItemGoal("g", "ore", 100, false) { Sources = new Dictionary<string, string> { ["ore"] = "enemy:rock" } };
        var step = new Planner(rates, Xp(), D()).Run([goal]).Steps[0];
        Assert.Equal("rock", step.Enemy);
        Assert.Equal("enemy:rock", step.Source);
        Assert.Equal(["row:mining/ore", "enemy:rock"], step.Sources.Select(o => o.Key));
    }

    [Fact]
    public void A_later_input_does_not_spend_an_earlier_inputs_items()
    {
        var r = new Planner(new FakeRates(), Xp(), D()).Run([new ItemGoal("g", "kit", 50, false)]);
        var kit = r.Steps[0];
        Assert.Empty(kit.Missing);
        Assert.Empty(r.Shopping);
        Assert.Equal(100, kit.Consumed["ore"], 6);
        // The pick's ore is mined for the pick (20), not taken from the kit's 100.
        var pick = kit.Children.Single(c => c.ItemId == "pick");
        Assert.Equal(20, pick.Children.Single(c => c.ItemId == "ore").Produced["ore"], 6);
    }

    [Fact]
    public void Item_goal_without_the_bank_makes_its_inputs_too()
    {
        // 500 ore in the bank: counted for a bank goal's inputs, ignored (but kept) for one from scratch.
        var withBank = new Planner(new FakeRates(), Xp(), D(("ore", 500))).Run([new ItemGoal("g", "bar", 50, true)]);
        Assert.Empty(withBank.Steps[0].Children);
        var scratch = new Planner(new FakeRates(), Xp(), D(("ore", 500))).Run([new ItemGoal("g", "bar", 50, false)]);
        var ore = scratch.Steps[0].Children.Single();
        Assert.Equal("ore", ore.ItemId);
        Assert.Equal(100, ore.Produced["ore"], 6);
        Assert.Equal(500, scratch.BankChange.GetValueOrDefault("ore") + 500, 6);
    }

    [Fact]
    public void Goal_options_reach_the_calculator_rows()
    {
        var plain = new Planner(new FakeRates(), Xp(), D()).Run([new ItemGoal("g", "ore", 100, false)]).Steps[0];
        var goal = new ItemGoal("g", "ore", 100, false)
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["mining"] = new Dictionary<string, string> { ["pick"] = "on" } },
        };
        var withPick = new Planner(new FakeRates(), Xp(), D()).Run([goal]).Steps[0];
        Assert.Equal(plain.Hours / 2, withPick.Hours, 6);
    }

    [Fact]
    public void Chosen_source_applies_to_inputs()
    {
        var goal = new ItemGoal("g", "bar", 50, false) { Sources = new Dictionary<string, string> { ["ore"] = Planner.BuySource } };
        var r = new Planner(new FakeRates(), Xp(), D()).Run([goal]);
        var ore = r.Steps[0].Children.Single();
        Assert.Equal(Planner.BuySource, ore.Source);
        Assert.Empty(ore.Segments);
        Assert.Equal(100, r.Shopping.Single(l => l.ItemId == "ore").Quantity, 6);
    }

    [Fact]
    public void Unavailable_chosen_source_falls_back()
    {
        var goal = new ItemGoal("g", "bar", 50, false) { Sources = new Dictionary<string, string> { ["bar"] = "row:smithing/fastbar" } };
        var step = new Planner(new FakeRates(), Xp(), D(("ore", 1000))).Run([goal]).Steps[0];
        Assert.Equal("row:smithing/bar", step.Source);
        Assert.Contains(step.Notes, n => n.Contains("your choice"));
    }

    [Fact]
    public void Faster_skilling_beats_a_slow_drop()
    {
        var rates = new FakeRates();
        rates.Fights.Add(new PlanCombatSource("rock", "Rock golem", 100, D(), D(("ore", 10)), D()));
        var r = new Planner(rates, Xp(), D()).Run([new ItemGoal("g", "ore", 100, false)]);
        Assert.Null(r.Steps[0].Enemy);
        Assert.Equal("ore", r.Steps[0].Segments[0].RowId);
    }

    [Fact]
    public void Searched_combat_goal_names_its_spot()
    {
        var r = new Planner(new FakeRates(), Xp(), new Dictionary<string, double>())
            .Run([new CombatLevelGoal("g", ["MelvorBase:Attack"], 10, null, null)]);
        Assert.Equal("spot:MelvorBase:Attack", r.Steps[0].CombatSpot);
    }

    // ---- real data and save ----------------------------------------------------------------------------------------

    private static (PlannerView Planner, SaveWatcher Watch) Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        var view = new ItemView(lk, watch);
        var enemies = new EnemyView(lk, view);
        var calc = new CalcView(lk, watch);
        view.Calc = calc;
        var combat = new CombatView(lk, enemies, watch);
        var sim = new SimView(lk, watch, combat, enemies) { Calc = calc };
        var mastery = new MasteryView(lk, watch, enemies);
        return (new PlannerView(lk, watch, calc, view, sim, mastery, combat), watch);
    }

    private static PlanResultDto Run(PlannerView planner, params PlanGoalDto[] goals)
    {
        var s = planner.Start(new PlanRequestDto(goals));
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (planner.Status(s.JobId) is { Finished: false } && DateTime.UtcNow < deadline) Thread.Sleep(20);
        var done = planner.Status(s.JobId)!;
        Assert.Null(done.Error);
        return done.Result!;
    }

    // Woodcutting five levels up by the fastest tree: segments chain level to level, and the hours are positive.
    [SaveFact]
    public void Real_level_plan_chains_segments()
    {
        var (planner, watch) = Setup();
        try
        {
            int level = ExperienceTable.LevelFromXp(new Melvor.Core.Progress.PlayerState(watch.Current!, TestEnv.Data).Xp.GetValueOrDefault("MelvorBase:Woodcutting"));
            if (level >= Planner.LevelCap - 5) return;
            var r = Run(planner, new PlanGoalDto("g", "level", Skill: "woodcutting", Target: level + 5, Method: "fastest"));
            var step = Assert.Single(r.Steps);
            Assert.True(step.Reached, string.Join("; ", step.Notes));
            Assert.True(r.TotalHours > 0);
            Assert.Equal(level, step.Segments[0].FromLevel);
            Assert.Equal(level + 5, step.Segments[^1].ToLevel);
            for (int i = 1; i < step.Segments.Count; i++) Assert.Equal(step.Segments[i - 1].ToLevel, step.Segments[i].FromLevel);
        }
        finally { watch.Dispose(); }
    }

    // A copper bar from nothing: the plan mines its ores first (children), then smelts.
    [SaveFact]
    public void Real_item_plan_expands_into_its_inputs()
    {
        var (planner, watch) = Setup();
        try
        {
            var r = Run(planner, new PlanGoalDto("g", "item", Item: "MelvorBase:CopperBar", Quantity: 10, UseBank: false));
            var step = Assert.Single(r.Steps);
            Assert.True(step.Hours > 0, string.Join("; ", step.Notes));
            Assert.NotEmpty(step.Children);
        }
        finally { watch.Dispose(); }
    }

    // Every Mastery Guild task of every skill expands into at least one goal, each with a kind the planner knows.
    [SaveFact]
    public void Mastery_tasks_expand_into_goals()
    {
        var (planner, watch) = Setup();
        try
        {
            var lk = new Lookups(TestEnv.Data, TestEnv.Index);
            var mastery = new MasteryView(lk, watch, new EnemyView(lk, new ItemView(lk, watch)));
            var tasks = mastery.List().SelectMany(s => mastery.Detail(s.Id)!.Tasks.Take(8)).ToList();
            Assert.NotEmpty(tasks);
            foreach (var t in tasks)
            {
                var dto = planner.MasteryTask(t.Id);
                Assert.NotNull(dto);
                Assert.NotEmpty(dto.Goals);
                Assert.All(dto.Goals, g => Assert.Contains(g.Kind, new[] { "level", "action", "item", "combat", "note" }));
            }
        }
        finally { watch.Dispose(); }
    }
}
