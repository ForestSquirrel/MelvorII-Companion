// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class EquipmentSupplyTests
{
    private const string Skill = "S:Skill", Weave = "S:Weave", Key = WorldSims.Thieving;
    private const string Tool = "toolbelt:head:hat";
    private static readonly Dictionary<string, double> Empty = [];
    private static readonly WorldSnapshot Start = new()
    {
        Time = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, Flow.Zero).Add(Weave, Flow.Zero),
    };
    private static readonly Upgrade Hat = new(Tool, "Hat", new Dictionary<string, double> { ["hat"] = 1 }, Empty);
    private static readonly WorldGoal Target = new WorldGoal.Xp(Skill, 50);
    private static readonly LoopOptions Loop = new() { EquipmentSuppliers = [Key, "weave"] };
    private static readonly SearchStep.Buy Order = new(Hat, 999);

    private sealed class Shop : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string skill) => w.ShopPurchases.ContainsKey(Tool) ? [] : [Hat];
    }

    private sealed class Rates(bool direct = false) : IWorldRates
    {
        public string? SkillEntity(string key) => key == Key ? Skill : key == "weave" ? Weave : null;
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == Key ?
        [
            new("work", "Work", true, 1, w.ShopPurchases.ContainsKey(Tool) ? 100 : 10, 10, Empty, Empty),
            new("dig", "Dig", true, 1, 2, 2, new Dictionary<string, double> { [direct ? "hat" : "gem"] = 1 }, Empty),
        ] : [new("spin", "Spin", true, 1, 6, 2, new Dictionary<string, double> { ["thread"] = 2 }, Empty)];

        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot w) => itemId == "hat" && !direct
            ? [new PlanRecipe("upgrade:hat", PlanRecipe.Upgrade, "Make hat", Hat.Items,
                new Dictionary<string, double> { ["gem"] = 3, ["thread"] = 2 }, Empty, true, null, null, Empty)] : [];
    }

    private sealed class StackOdds : IWorldOdds
    {
        public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) =>
            throw new InvalidOperationException("The whole-stack supplier must handle this roll.");
        public Func<PlanRow, StackDistribution?>? StacksFor(string skillKey, string item) =>
            skillKey == Key && item == "hat" ? r => r.RowId == "dig" ? new StackDistribution(item, [(1, 0.2), (3, 0.1)]) : null : null;
    }

    private static WorldRun Play(WorldSnapshot w, WorldGoal? goal = null, LoopOptions? loop = null) =>
        HorizonSearch.Evaluate(w, new Rates(), new Shop(), Key, goal ?? Target, new FastestPolicy(), [Order], loop ?? Loop).Run;

    [Fact]
    public void The_equipment_order_pays_the_recipe_once_and_credits_training_while_gathering()
    {
        var run = Play(Start);
        Assert.True(run.Reached);
        Assert.Equal(4.44, run.Hours, 9);
        Assert.Equal(50, run.End.Xp[Skill].Value, 9);
        Assert.Equal(6, run.End.Xp[Weave].Value, 9);
        Assert.Equal(1, run.End.ShopPurchases[Tool]);
        foreach (var id in new[] { "gem", "thread", "hat" }) Assert.Equal(0, run.End.Stock(id), 9);
        var supply = run.Stretches.Where(s => s.ForUpgrade == Tool).ToList();
        Assert.Equal(4, supply.Sum(s => s.Hours), 9);
        Assert.Equal(8, supply.Sum(s => s.Actions), 9);
        Assert.Null(run.Stretches[^1].ForUpgrade);
        var recipe = Assert.Single(run.Events, e => e.Event is Converted);
        Assert.Equal(4, recipe.Hours, 9);
        Assert.Equal(3, ((Converted)recipe.Event).Costs!["gem"]);
        var equip = Assert.Single(run.Events, e => e.Event is ActionTaken);
        Assert.Equal(4, equip.Hours, 9);
        Assert.Equal(0, ((ActionTaken)equip.Event).Hours);
    }

    [Fact]
    public void Only_the_missing_units_are_gathered_and_an_owned_hat_is_immediate()
    {
        var partial = Start with { Bank = Start.Bank.Add("gem", new Flow(2)).Add("thread", new Flow(3)) };
        var run = Play(partial);
        Assert.True(run.Reached);
        Assert.Equal(1.48, run.Hours, 9);
        Assert.Equal(1, run.End.Stock("thread"));
        var ready = Play(Start with { Bank = Start.Bank.Add("hat", new Flow(1)) });
        Assert.True(ready.Reached);
        Assert.Equal(0.5, ready.Hours, 9);
        Assert.DoesNotContain(ready.Stretches, s => s.ForUpgrade is not null);
        Assert.Equal(0, ready.End.Stock("hat"));
    }

    [Fact]
    public void An_unavailable_ingredient_never_buys_the_upgrade_on_credit()
    {
        var run = Play(Start, loop: Loop with { EquipmentSuppliers = [Key] });
        Assert.False(run.Reached);
        Assert.DoesNotContain(run.Events, e => e.Event is ActionTaken or Converted);
        Assert.DoesNotContain(Tool, run.End.ShopPurchases.Keys);
        Assert.Contains("Hat", Assert.IsType<Stuck>(run.Events[^1].Event).Why);
        var old = Play(Start, loop: Loop with { EquipmentSuppliers = null });
        Assert.Equal(999.5, old.Hours, 9);
    }

    [Fact]
    public void Reaching_the_target_on_a_whole_supply_action_ends_the_plan_before_crafting()
    {
        var run = Play(Start, new WorldGoal.Xp(Skill, 2.5));
        Assert.True(run.Reached);
        Assert.Equal(3, run.End.Xp[Skill].Value, 9);
        Assert.Equal(1.5, run.End.Stock("gem"), 9);
        Assert.DoesNotContain(run.Events, e => e.Event is ActionTaken or Converted);
        Assert.DoesNotContain(Tool, run.End.ShopPurchases.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicitly_gathering_a_watched_drop_rolls_once_and_can_end_before_the_hat_arrives(bool singleTimeline)
    {
        var rates = new Rates(direct: true);
        var shop = new Shop();
        var goal = new WorldGoal.Xp(Skill, 4);
        var policy = new FastestPolicy();
        var options = new SearchOptions
        {
            Loop = Loop,
            Odds = new StackOdds(),
            MaxDepth = 0,
            UnitHours = new Dictionary<string, double?> { ["hat"] = 999 },
            Fork = new ForkOptions
            {
                Watch = new HashSet<string> { "hat" }, WatchOnce = true,
                SupplyExample = singleTimeline ? Luck.Default : null,
            },
        };
        var result = HorizonSearch.Solve(Start, rates, shop, Key, goal, policy, options);
        var alts = HorizonSearch.Alternatives(Start, rates, shop, Key, goal, policy, options);
        var (_, compared) = HorizonSearch.CompareLoot(result, alts, Start, rates, shop, Key, goal, policy, options);
        var alt = Assert.Single(compared, a => a.Step is SearchStep.Buy);
        // Four actions reach the level. The hat is useful only on the first three.
        double expected = 1 - Math.Pow(0.7, 3);
        Assert.InRange(alt.EquipChance!.Value, expected - 0.025, expected + 0.025);
        Assert.DoesNotContain("999", HorizonSearch.Describe(alt.Step));
        var tree = ForkLoop.Run(Start, rates, options.Odds, Key, goal, HorizonSearch.Follow([alt.Step], policy, shop, Skill),
            options.Loop, options.Fork);
        Assert.Equal(256, tree.LootSamples);
        Assert.Equal(256, tree.Leaves.Count);
        Assert.Equal(singleTimeline ? 1 : 256, tree.Leaves.Count(l => l.Run.Stretches.Count > 0));
        Assert.Equal(1, tree.Forks);
        Assert.Equal(tree.HoursAt(options.Luck), alt.Hours, 9);
        Assert.Equal(tree.Leaves.Where(l => l.Run.End.ShopPurchases.ContainsKey(Tool)).Sum(l => l.Probability), alt.EquipChance.Value, 9);
        Assert.All(tree.Leaves, leaf =>
        {
            Assert.True(leaf.Run.Reached);
            Assert.Equal(4, leaf.Run.End.Xp[Skill].Value, 9);
            Assert.Empty(leaf.Path);
            Assert.InRange(leaf.Run.Hours, 0.53, 2);
        });
    }

    private static SearchOptions Options(bool roll = false) => new()
    {
        Loop = Loop,
        Odds = roll ? new StackOdds() : null,
        UnitHours = new Dictionary<string, double?> { ["hat"] = 999 },
        Fork = new ForkOptions { Watch = new HashSet<string> { "hat" }, WatchOnce = true },
    };

    [Fact]
    public void Following_keeps_an_unfilled_order_and_the_activity_after_it_across_saves()
    {
        var options = Options();
        var tracker = new PlanTracker(new Rates(), new Shop(), Key, Target, new FastestPolicy(),
            new TrackerOptions { Search = options, GapSeconds = double.PositiveInfinity });
        SearchStep[] script = [options.Buy(Start, Hat, 999), new SearchStep.Run("work", null, "Work")];
        var start = tracker.Adopt(new Observation(Start, Skill, "dig"), script);
        Assert.Equal("Dig", start.Next);
        Assert.Equal(4.44, start.PlanHours, 9);
        for (int i = 1; i <= 2; i++)
        {
            var progress = Start with
            {
                Time = Start.Time.AddHours(i),
                Xp = Start.Xp.SetItem(Skill, new Flow(2 * i)),
                Bank = Start.Bank.Add("gem", new Flow(i)),
            };
            var report = tracker.Observe(new Observation(progress, Skill, "dig"));
            Assert.Equal(4.44 - i, report.PlanHours, 9);
            Assert.Equal("Dig", report.Next);
            Assert.Equal(script, tracker.Steps);
        }
        var ready = Start with
        {
            Time = Start.Time.AddHours(4),
            Xp = Start.Xp.SetItem(Skill, new Flow(6)).SetItem(Weave, new Flow(6)),
            Bank = Start.Bank.Add("hat", new Flow(1)),
        };
        var arrived = tracker.Observe(new Observation(ready, Weave, "spin"));
        Assert.Equal("equip Hat", arrived.Next);
        Assert.Equal(0.44, arrived.PlanHours, 9);
        var equipped = Upgrades.Buy(ready, Hat) with { Time = ready.Time.AddSeconds(1) };
        var after = tracker.Observe(new Observation(equipped, Skill, "work"));
        Assert.Equal("Work", after.Next);
        Assert.Equal(0.44, after.PlanHours, 9);
        Assert.DoesNotContain(tracker.Steps, step => step is SearchStep.Buy);
        Assert.DoesNotContain(tracker.Run!.Events, e => e.Event is Converted or ActionTaken);
    }

    [Fact]
    public void Following_reprices_a_late_drop_from_stock_and_stops_sampling_once_it_arrives()
    {
        var options = Options(roll: true);
        var tracker = new PlanTracker(new Rates(direct: true), new Shop(), Key, Target, new FastestPolicy(),
            new TrackerOptions { Search = options, TauHours = 100, GapSeconds = double.PositiveInfinity });
        tracker.Adopt(new Observation(Start, Skill, "dig"), [options.Buy(Start, Hat, 999)]);
        Assert.Equal(256, tracker.Tree?.LootSamples);
        var late = Start with { Time = Start.Time.AddHours(6), Xp = Start.Xp.SetItem(Skill, new Flow(12)) };
        var missed = tracker.Observe(new Observation(late, Skill, "dig"));
        Assert.Equal("Dig", missed.Next);
        Assert.DoesNotContain(missed.Interrupts, e => e.Kind == InterruptKind.Deviation);
        Assert.Equal(256, tracker.Tree?.LootSamples);
        var ready = late with
        {
            Time = late.Time.AddHours(0.5),
            Xp = Start.Xp.SetItem(Skill, new Flow(13)),
            Bank = Start.Bank.Add("hat", new Flow(3)),
        };
        var hit = tracker.Observe(new Observation(ready, Skill, "dig"));
        Assert.Equal("equip Hat", hit.Next);
        Assert.Equal(0.37, hit.PlanHours, 9);
        Assert.Equal(0, tracker.Tree?.LootSamples ?? 0);
        Assert.Equal(2, tracker.Run!.End.Stock("hat"));
        Assert.DoesNotContain(tracker.Run.Stretches, s => s.ForUpgrade is not null);
    }

    [Fact]
    public void The_level_comparison_tries_a_recipe_without_a_unit_price_and_still_enforces_stock_restrictions()
    {
        var rates = new Rates();
        var shop = new Shop();
        var policy = new FastestPolicy();
        var options = new SearchOptions { Loop = Loop, MaxDepth = 0, Odds = NoOdds.Instance };
        var baseline = HorizonSearch.Solve(Start, rates, shop, Key, Target, policy, options);
        var alts = HorizonSearch.Alternatives(Start, rates, shop, Key, Target, policy, options);
        var (result, compared) = HorizonSearch.CompareLoot(baseline, alts, Start, rates, shop, Key, Target, policy, options);
        var hat = Assert.Single(compared, a => a.Step is SearchStep.Buy);
        Assert.Equal(1, hat.EquipChance);
        Assert.Equal(4.44, hat.Hours, 9);
        Assert.Equal(hat.Hours, result.BestScore);
        Assert.Single(result.Steps);
        Assert.Equal(1, result.Best.End.ShopPurchases[Tool]);
        var without = HorizonSearch.Alternatives(Start, rates, shop, Key, Target, policy,
            options with { StockedUpgradesOnly = true });
        Assert.False(Assert.Single(without, a => a.Step is SearchStep.Buy).Reached);
    }

    private sealed class OutfitShop : IWorldRates
    {
        public string? SkillEntity(string key) => key == "agility" ? Weave : Skill;
        public int TechniqueCap(string id) => 2;

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            if (key != "agility")
                return [new("work", "Work", true, 1, 10, 10, Empty, new Dictionary<string, double> { ["fuel"] = 20 })];
            double xp = MoreProgressReader.TechniqueXpFor(2);
            int level = MoreProgressReader.TechniqueLevel(w.Techniques.GetValueOrDefault("climb").Value, 2);
            return [new("course", "Climb", true, 1, 1, 1, new Dictionary<string, double> { ["mark"] = level },
                new Dictionary<string, double> { ["fuel"] = 1 }, Progress: new Dictionary<string, double> { ["climb"] = xp })];
        }

        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) => id == "hat"
            ? [new PlanRecipe("shop:hats", PlanRecipe.Shop, "Shop: Hat box",
                new Dictionary<string, double> { [id] = 2 }, new Dictionary<string, double> { ["mark"] = 350 },
                new Dictionary<string, double> { ["gp"] = 10 }, true, null,
                2 - w.ShopPurchases.GetValueOrDefault("hats"), Empty)] : [];
    }

    private sealed class Outfit : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot w, string skill) =>
            [Hat with { Items = new Dictionary<string, double> { ["hat"] = 3 } }];
    }

    private static WorldRun OrderHats(double marks, double gold, int purchases = 0, int hats = 0) =>
        HorizonSearch.Evaluate(Start with
        {
            Bank = Start.Bank.Add("mark", new Flow(marks)).Add("hat", new Flow(hats)).Add("fuel", new Flow(2)),
            Currencies = Start.Currencies.Add("gp", new Flow(gold)),
            ShopPurchases = Start.ShopPurchases.Add("hats", purchases),
        }, new OutfitShop(), new Outfit(), Key, Target, new FastestPolicy(), [Order],
            Loop with { IsFree = _ => true, EquipmentSuppliers = [Key] }).Run;

    [Fact]
    public void Unlimited_action_inputs_still_pay_shop_items_currency_and_whole_packs_for_gear()
    {
        var run = OrderHats(720, 22);
        Assert.True(run.Reached);
        Assert.Equal(5, run.Hours);
        Assert.Equal(2, run.End.Stock("fuel"));
        Assert.Equal(20, run.End.Stock("mark"));
        Assert.Equal(2, run.End.Currencies["gp"].Value);
        Assert.Equal(1, run.End.Stock("hat"));
        Assert.Equal(2, run.End.ShopPurchases["hats"]);
        var trade = Assert.IsType<Converted>(run.InitialAction());
        Assert.Equal(2, trade.Uses);
        Assert.Equal(700, trade.Costs!["mark"]);
        Assert.Equal(20, trade.Currencies!["gp"]);
        Assert.Equal(4, trade.Gives!["hat"]);
        Assert.Equal(1, run.End.ShopPurchases[Tool]);

        var owned = OrderHats(350, 10, purchases: 1, hats: 1);
        Assert.True(owned.Reached);
        Assert.Equal(1, Assert.IsType<Converted>(owned.InitialAction()).Uses);
        Assert.Equal(0, owned.End.Stock("mark"));
        Assert.Equal(0, owned.End.Stock("hat"));
        Assert.Equal(2, owned.End.ShopPurchases["hats"]);
    }

    [Theory]
    [InlineData(699.99, 20, 0)]
    [InlineData(700, 19, 0)]
    [InlineData(700, 20, 1)]
    public void A_short_wallet_item_stack_or_purchase_limit_stops_an_unpaid_outfit(double marks, double gp, int bought)
    {
        var run = OrderHats(marks, gp, bought);
        Assert.False(run.Reached);
        Assert.DoesNotContain(run.Events, e => e.Event is ActionTaken);
        Assert.Equal(2, run.End.Stock("hat"));
        Assert.Equal(marks - 350, run.End.Stock("mark"), 9);
        Assert.Equal(gp - 10, run.End.Currencies["gp"].Value);
        Assert.Equal(bought + 1, run.End.ShopPurchases["hats"]);
    }

    [Fact]
    public void Free_inputs_still_require_the_materials_of_an_equipment_upgrade()
    {
        var run = Play(Start, loop: Loop with { IsFree = _ => true });
        Assert.True(run.Reached);
        Assert.Equal(4.44, run.Hours, 9);
        Assert.Equal(6, run.End.Xp[Weave].Value, 9);
        Assert.Equal(4, Assert.Single(run.Events, e => e.Event is Converted).Hours);
        Assert.All(new[] { "thread", "gem", "hat" }, item => Assert.Equal(0, run.End.Stock(item), 9));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_outfit_can_earn_missing_marks_and_speed_up_at_a_technique_level(bool free)
    {
        var world = Start with
        {
            Bank = Start.Bank.Add("mark", new Flow(345)).Add("fuel", new Flow(110)),
            Currencies = Start.Currencies.Add("gp", new Flow(10)),
        };
        var loop = Loop with
        {
            IsFree = free ? _ => true : null, Techniques = TechniqueEvents.GoalOnly,
            EquipmentSuppliers = [Key, "agility"],
        };
        var run = HorizonSearch.Evaluate(world, new OutfitShop(), new Shop(), Key,
            Target, new RunnablePolicy(loop.IsFree), [Order], loop).Run;
        Assert.True(run.Reached);
        Assert.Equal(8, run.Hours, 9);
        Assert.Equal(3, run.End.Xp[Weave].Value, 9);
        Assert.Equal(1, Assert.Single(run.Events, e => e.Event is TechniqueLevelUp).Hours);
        Assert.Equal(3, Assert.Single(run.Events, e => e.Event is Converted).Hours);
        Assert.Equal(0, run.End.Stock("mark"));
        Assert.Equal(0, run.End.Currencies["gp"].Value);
        Assert.Equal(1, run.End.Stock("hat"));
        Assert.Equal(free ? 110 : 7, run.End.Stock("fuel"), 9);
    }
}
