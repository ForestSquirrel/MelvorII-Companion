// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class ThievingDropTests
{
    private static readonly ThievingStats Stats = new(1000, 1, 2000, 0, 0, 1, 1, 0, 1, 1, 0, 0, null, 0, 0, 0, 0);

    private static GameObject One(string id = "target", int n = 1) => new(id, "ThievingRecipe",
        JsonSerializer.SerializeToElement(new { CommonDropTable = new[] { new { Item = "logs", MinQuantity = n, MaxQuantity = n, Weight = 1 } } }));

    [Fact]
    public void The_area_roll_is_shared_but_the_other_targets_have_separate_success_fortune_and_doubling()
    {
        var main = Stats with
        {
            CommonChance = 0, SameAreaChance = 0.1, SameArea =
            [
                new(One("first", 3), Stats with { Fortune = 50, Doubling = 1 }), // floor(3 × 1.5) × 2 = 8
                new(One("second"), Stats with { SuccessChance = 0.25 }),
            ],
        };
        var table = ThievingDrop.For(One(), main, "logs")!;
        Assert.Equal(0.1, table.Chance, 10);
        Assert.Equal(0.825, table.Mean, 10);
        Assert.Equal([8, 9], table.Outcomes.Select(x => x.Stack));
        Assert.Equal(0.75, table.Outcomes[0].P, 12);
        Assert.Equal(0.25, table.Outcomes[1].P, 12);
        Assert.Null(ThievingDrop.For(One(), main, "other"));
    }

    [Fact]
    public void A_skipped_stage_does_not_get_an_extra_roll_and_completion_pays_once()
    {
        var target = new GameObject("heist", "ThievingRecipe", JsonSerializer.SerializeToElement(new
        {
            CommonDropTable = new[] { new { Item = "logs", MinQuantity = 1, MaxQuantity = 1, Weight = 1 } },
            CompletionDropTable = new[] { new { Item = "logs", MinQuantity = 5, MaxQuantity = 5, Weight = 1 } },
        }));
        var table = ThievingDrop.For(target, Stats with { Stages = 2, SkipStage = 0.25 }, "logs")!;
        Assert.Equal(1, table.Chance);
        Assert.Equal([(6, 0.25), (7, 0.75)], table.Outcomes);
    }

    [GameDataFact]
    public void All_thieving_tables_including_the_carpenter_agree_with_the_calculator_means()
    {
        var data = TestEnv.Data;
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(Thieving.Entity, new Flow(ExperienceTable.XpForLevel(99))),
            Astrology = WorldSnapshot.Empty<ConstellationNodes>().Add("MelvorBase:Ko", new([], ["MelvorBase:KoMajor2"])),
        };
        var mods = world.Modifiers(data);
        var req = RecipeRequirements.OtherThanLevel(world.State(data));
        var skills = new Skills(data, TestEnv.Index);
        var rows = Thieving.All(data, skills, mods, 99, req);
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var target = data.Get("ThievingRecipe", row.RecipeId)!;
            var direct = Thieving.Calculate(data, target, mods, 99, req);
            Assert.Equal(JsonSerializer.Serialize(direct), JsonSerializer.Serialize(row));
            if (row.CompletionsPerHour <= 0) continue;
            foreach (var products in row.Items.Where(i => i.PerHour > 0).GroupBy(i => i.ItemId))
            {
                var dist = ThievingDrop.For(target, row.Stats!, products.Key)!;
                Assert.InRange(dist.Chance, double.Epsilon, 1);
                Assert.Equal(1, dist.Outcomes.Sum(z => z.P), 9);
                Assert.Equal(products.Sum(i => i.PerHour), dist.Mean * row.CompletionsPerHour, 7);
            }
        }

        const string mason = "MelvorBase:StoneMason";
        var only = Assert.Single(Thieving.All(data, skills, mods, 99, req, new HashSet<string> { mason }));
        Assert.Equal(JsonSerializer.Serialize(rows.Single(r => r.RecipeId == mason)), JsonSerializer.Serialize(only));
        Assert.Contains(only.Items, i => i.ItemId == "MelvorBase:MagicLog" && i.When == "same area");
    }

    [Fact]
    public void A_change_in_success_at_a_level_preserves_the_remaining_wait_percentile()
    {
        var early = new StackDistribution("logs", [(3, 0.0025), (5, 0.0075)]);
        var late = new StackDistribution("logs", [(3, 0.005), (5, 0.015)]);
        // Ten misses and then the 84th percentile of the original wait,
        // with each later action having twice the original success chance.
        var sequence = new LootRolls(215, 256);
        var atLevel = sequence.Roll("mason", early, 10, 1, 3, 0, true, 0);
        Assert.False(atLevel.Reached);
        var result = atLevel.Next.Roll("mason", late, 10, 100, 3, 0, true, 0);
        Assert.True(result.Reached);
        double after = (double.LogP1(-0.84) - 10 * double.LogP1(-0.01)) / double.LogP1(-0.02);
        Assert.InRange(Math.Abs(result.Hours * 10 - Math.Ceiling(after)), 0, 1.00001);
        Assert.True(result.Quantity is 3 or 5);
    }

    private sealed class EquipmentScenario : IWorldRates, IWorldOdds, IUpgradeSource
    {
        public const string Id = "toolbelt:top";
        public string? SkillEntity(string key) => Thieving.Entity;
        public int TechniqueCap(string id) => 1;

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            double speed = w.ShopPurchases.ContainsKey(Id) ? 20 : 10;
            return [new PlanRow("mason", "Mason", true, 1, ExperienceTable.XpForLevel(2), speed,
                new Dictionary<string, double> { ["logs"] = speed, ["top"] = speed / 10 }, new Dictionary<string, double>())];
        }

        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string entity) =>
            w.Xp.GetValueOrDefault(entity).Value < ExperienceTable.XpForLevel(2) || w.ShopPurchases.ContainsKey(Id)
                ? [] : [new Upgrade(Id, "Top", new Dictionary<string, double> { ["top"] = 1 }, Upgrades.NoCost)];

        public ActivityOdds Odds(WorldSnapshot world, string key, PlanRow row) => ActivityOdds.None;
        public Func<PlanRow, StackDistribution?>? StacksFor(string key, string item)
        {
            var table = new StackDistribution(item, [(1, item == "logs" ? 1 : 0.1)]);
            return _ => table;
        }
    }

    [Fact]
    public void Equipment_from_a_side_drop_is_optional_and_a_miss_keeps_the_old_setup()
    {
        var scenario = new EquipmentScenario();
        var goal = new ProductGoal("logs", 20);
        var world = new WorldSnapshot { Xp = WorldSnapshot.Empty<Flow>().Add(Thieving.Entity, new Flow(0)) };
        var options = new SearchOptions { Odds = scenario, Luck = LuckLevel.Optimistic, StockedUpgradesOnly = true,
            Loop = new LoopOptions { WholeActions = true }, Fork = new ForkOptions { CombatSamples = 1024 } };
        var policy = new ProductionPolicy(product: goal);
        var search = HorizonSearch.Solve(world, scenario, scenario, "thieving", goal, policy, options);
        var buy = Assert.Single(search.Steps.OfType<SearchStep.Buy>());
        Assert.True(buy.IfFound);
        Assert.Contains("if found", HorizonSearch.Describe(buy));
        var tree = search.Tree!;
        Assert.Equal(1.5, tree.HoursAt(LuckLevel.Optimistic), 8);
        Assert.Equal(2, tree.HoursAt(LuckLevel.Practical), 8);
        Assert.InRange(Math.Abs(tree.ChanceBy(1.5) - (1 - Math.Pow(0.9, 10))), 0, 0.05);
        Assert.All(tree.Leaves, leaf =>
        {
            double earned = leaf.Run.Stretches.Where(s => s.From < 1).Sum(s => s.Gives.GetValueOrDefault("top"));
            Assert.Equal(Math.Round(earned), earned, 8);
            Assert.Equal(earned >= 1, leaf.Run.End.ShopPurchases.ContainsKey(EquipmentScenario.Id));
            Assert.Equal(20, leaf.Run.End.Bank["logs"].Value, 8);
        });
    }

    [Fact]
    public void The_last_meal_changes_the_very_next_attempt()
    {
        bool fed = true;
        var sim = new ThievingSim(One(), (_, _) => Stats with { SuccessChance = fed ? 0 : 1, StunAvoid = 1 }, 0,
            new SurvivalInfo(2, 0.5, 2, "food"), new SimFood("food", 1, 1, 1, 0), [], id => id,
            new SimStop(StopKind.Hours, 6.0 / 3600), 27, () => fed = false);
        var r = sim.Run();
        Assert.False(fed);
        Assert.Equal(1, r.Spent["food"]);
        Assert.Equal(1, r.Counters["Failed attempts"]);
        Assert.True(r.Counters["Completions"] >= 4);
    }

    [GameDataFact]
    public void Zero_food_means_no_bonus_but_an_unlimited_supply_still_has_one()
    {
        const string food = "MelvorBase:CodSushi", method = "MelvorBase:StoneMason";
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(Thieving.Entity, new Flow(ExperienceTable.XpForLevel(78))),
            Food = WorldSnapshot.Empty<string>().Add(Thieving.Entity, food),
            Bank = WorldSnapshot.Empty<Flow>().Add(food, new Flow(34)),
        };
        SimBuild Build(SimLoadout setup) => WorldSims.Build(TestEnv.Data, world, "thieving", setup, new SimStop(StopKind.Hours, 1), 580)!;
        var empty = Build(new(method, FoodCount: 0));
        var none = Build(new(method, Food: "none"));
        Assert.Equal(none.ExpectedXp, empty.ExpectedXp);
        Assert.Equal(JsonSerializer.Serialize(none.Sim.Run()), JsonSerializer.Serialize(empty.Sim.Run()));
        Assert.False(empty.Survival!.HasFood);
        Assert.Equal(0, empty.FoodAtStart);
        var stocked = Build(new(method));
        Assert.True(stocked.Survival!.HasFood);
        Assert.Equal(34, stocked.FoodAtStart);
        Assert.True(stocked.ExpectedXp > empty.ExpectedXp);
        Assert.Equal(stocked.ExpectedXp, Build(new(method, FoodCount: 0, Unlimited: true)).ExpectedXp);
    }

    private sealed class Ingredients : IWorldRates, IWorldOdds
    {
        public string? SkillEntity(string key) => key == "thieving" ? Thieving.Entity : "Cook";
        public int TechniqueCap(string id) => 1;
        public ActivityOdds Odds(WorldSnapshot world, string key, PlanRow row) => ActivityOdds.None;

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var stall = new PlanRow("stall", "Stall", true, 1, 0, 10,
                new Dictionary<string, double> { ["base"] = 10 }, new Dictionary<string, double>());
            var job = new PlanRow("job", "Job", true, 1, 0, 10,
                new Dictionary<string, double> { ["logs"] = 1 }, new Dictionary<string, double> { ["base"] = 10 });
            return key == "thieving" ? [stall, job] : [job];
        }

        public Func<PlanRow, StackDistribution?>? StacksFor(string key, string item)
        {
            if (key != "thieving") return null;
            var stacks = item == "logs" ? new StackDistribution(item, [(1, 0.1)]) : new StackDistribution(item, [(5, 0.2)]);
            return _ => stacks;
        }
    }

    [Fact]
    public void A_thieving_supply_wait_pays_the_whole_stack_and_preserves_surplus()
    {
        var scenario = new Ingredients();
        var goal = new WorldGoal.Actions(3) { RowIds = new HashSet<string> { "job" } };
        var loop = new LoopOptions { Suppliers = ["thieving"], WholeActions = true };
        var start = new WorldSnapshot();
        var options = new SearchOptions { Loop = loop, Odds = scenario, MaxDepth = 0 };
        var policy = new ProductionPolicy();
        var upgrades = new AnyUpgrades();
        var search = HorizonSearch.Solve(start, scenario, upgrades, "cooking", goal, policy, options);
        var alternatives = HorizonSearch.Alternatives(start, scenario, upgrades, "cooking", goal, policy, options);
        var (result, choices) = HorizonSearch.CompareLoot(search, alternatives, start, scenario, upgrades, "cooking", goal, policy, options);
        // 1 - .8^8 < .84, 1 - .8^9 > .84. Then three cooking actions.
        Assert.Equal(1.2, result.BestScore, 8);
        Assert.Equal(result.BestScore, Assert.Single(choices).Hours, 8);
        Assert.All(result.Tree!.Leaves, leaf =>
        {
            var first = leaf.Run.Stretches.First();
            Assert.Equal("base", first.RolledItem);
            Assert.Equal(5, first.Gives["base"]);
            Assert.Equal(2, leaf.Run.End.Bank["base"].Value);
            Assert.Equal(3, leaf.Run.Stretches.Last().Actions);
        });
    }

    [Fact]
    public void Waiting_for_more_supplies_does_not_reroll_the_main_target()
    {
        var scenario = new Ingredients();
        var goal = new ProductGoal("logs", 1, true);
        BranchTree Run(Func<string, bool>? free) => ForkLoop.Run(new WorldSnapshot(), scenario, scenario, "thieving",
            goal, new ProductionPolicy(free, goal), new LoopOptions { Suppliers = ["thieving"], WholeActions = true, IsFree = free });
        var paid = Run(null);
        var unlimited = Run(_ => true);
        static double[] Attempts(BranchTree t) => [.. t.Leaves.Select(l => l.Run.Stretches.Where(s => s.RowId == "job").Sum(s => s.Actions)).Order()];
        Assert.Equal(Attempts(unlimited), Attempts(paid));
        Assert.True(paid.HoursAt(LuckLevel.Practical) > unlimited.HoursAt(LuckLevel.Practical));
        Assert.Contains(paid.Leaves, l => l.Run.Stretches.Count(s => s.RowId == "stall") > 1);
        Assert.All(paid.Leaves, leaf =>
        {
            Assert.True(leaf.Run.Reached);
            Assert.Equal(1, leaf.Run.End.Bank["logs"].Value);
            Assert.All(leaf.Run.Stretches.Where(s => s.RowId == "stall"), s => Assert.True(s.Gives["base"] >= 10));
        });
    }

    [Theory]
    [InlineData(LuckLevel.Optimistic, 0)]
    [InlineData(LuckLevel.Practical, 0)]
    [InlineData(LuckLevel.Paranoid, 0)]
    [InlineData(LuckLevel.Practical, 3)]
    [InlineData(LuckLevel.Paranoid, .1)]
    public void A_single_supply_timeline_keeps_all_outcomes_and_replays_the_same_draw(LuckLevel luck, double horizon)
    {
        var scenario = new Ingredients();
        var goal = new WorldGoal.Actions(13) { RowIds = new HashSet<string> { "job" } };
        var loop = new LoopOptions
        {
            Suppliers = ["thieving"], WholeActions = true,
            HorizonHours = horizon > 0 ? horizon : double.PositiveInfinity,
        };
        BranchTree Run(LuckLevel? example) => ForkLoop.Run(new WorldSnapshot(), scenario, scenario, "cooking", goal,
            new ProductionPolicy(), loop, new ForkOptions { CombatSamples = 64, SupplyExample = example, SupplyWorkers = 3 });
        var full = Run(null);
        var compact = Run(luck);
        Assert.Equal(64, compact.LootSamples);
        if (horizon == 3) Assert.InRange(compact.ReachedChance, .01, .99);
        Assert.Equal(full.TotalProbability, compact.TotalProbability);
        Assert.Equal(full.ReachedChance, compact.ReachedChance);
        Assert.Equal(full.FoldedChance, compact.FoldedChance);
        Assert.Equal(full.HoursAt(luck), compact.HoursAt(luck));
        Assert.Equal(full.Leaves.Select(l => (l.Run.End.Hash, l.Run.Reached, l.Time, l.Probability)),
            compact.Leaves.Select(l => (l.Run.End.Hash, l.Run.Reached, l.Time, l.Probability)));
        Assert.Single(compact.Leaves, l => l.Run.Stretches.Count > 0);
        var actual = compact.ExampleAt(luck)!;
        var expected = full.ExampleAt(luck)!;
        Assert.Equal(expected.End.Hash, actual.End.Hash);
        Assert.Equal(JsonSerializer.Serialize(expected.Stretches), JsonSerializer.Serialize(actual.Stretches));
        Assert.Equal(JsonSerializer.Serialize(expected.Events), JsonSerializer.Serialize(actual.Events));
    }

    [Fact]
    public void Hitting_a_guard_in_a_supply_draw_discards_the_incomplete_forecast()
    {
        var scenario = new Ingredients();
        var goal = new WorldGoal.Actions(13) { RowIds = new HashSet<string> { "job" } };
        // Permit the initial supply draw but no subsequent activity.
        var loop = new LoopOptions { Suppliers = ["thieving"], WholeActions = true, MaxEvents = 0 };
        var options = new ForkOptions { SupplyExample = LuckLevel.Practical, StopOnLootLimit = true, SupplyWorkers = 3 };
        var result = ForkLoop.Run(new WorldSnapshot(), scenario, scenario, "cooking", goal, new ProductionPolicy(), loop, options);
        Assert.True(result.LootIncomplete);
        Assert.Empty(result.Leaves);
        Assert.Null(result.Example);
        Assert.Equal(2, result.Nodes);
        Assert.True(double.IsPositiveInfinity(result.HoursAt(LuckLevel.Practical)));
    }
}
