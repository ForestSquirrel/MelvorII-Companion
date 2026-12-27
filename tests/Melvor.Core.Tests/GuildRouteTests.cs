// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class GuildRouteTests
{
    private const string Skill = "MelvorBase:Fletching", Smith = "Test:Smithing", Mine = "Test:Mining";
    private const string Heads = "Test:Heads", Ore = "Test:Ore", Bolts = "Test:Bolts";
    private const string First = "Test:First", Next = "Test:Next", Rank = "guild:" + Next;
    private const string Count = Skill + "ItemGained|" + Bolts;
    private static readonly Dictionary<string, double> Empty = [];
    private static readonly WorldSnapshot Start = new()
    {
        Time = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, default).Add(Smith, default).Add(Mine, default),
        Guild = WorldSnapshot.Empty<GuildRank>().Add(Skill, new GuildRank(new Interval(0, 0), First, First, 0, 0, 2)),
    };
    private static readonly LoopOptions Loop = new() { Suppliers = ["mine", "smith"], WholeActions = true };

    // Four creations and six bolts count together. With two bolts per
    // craft the two tasks take four actions. The last still needs three
    // heads, although preservation cuts mean spending to two per action.
    private sealed class Rates(bool freeAlternative = false, double promotedTraining = 200) : IWorldRates
    {
        public string? SkillEntity(string key) => key switch { "fletch" => Skill, "mine" => Mine, "smith" => Smith, _ => null };
        public string? SkillKey(string entity) => entity == Skill ? "fletch" : null;
        public int TechniqueCap(string id) => 1;
        private static PlanRow Make(WorldSnapshot w)
        {
            double actions = w.Xp[Skill].Value >= ExperienceTable.XpForLevel(2) ? 20 : 10;
            return new("Test:Make", "Make bolts", true, 1, 10 * actions, actions,
                new Dictionary<string, double> { [Bolts] = 2 * actions },
                new Dictionary<string, double> { [Heads] = 2 * actions })
            {
                RecipeInputs = new Dictionary<string, double> { [Heads] = 3 },
                Guild = new GuildEvents { Products = 1.5 * actions },
            };
        }
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key switch
        {
            "mine" => [new(Ore, "Ore", true, 1, 50, 20, new Dictionary<string, double> { [Ore] = 20 }, Empty)],
            "smith" => [new(Heads, "Heads", true, 1, 20, 10, new Dictionary<string, double> { [Heads] = 20 },
                new Dictionary<string, double> { [Ore] = 10 })],
            "fletch" =>
            [
                Make(w),
                new("Test:Train", "Train", true, 1, w.Guild[Skill].RankMin == Next ? promotedTraining : 100, 10,
                    freeAlternative ? new Dictionary<string, double> { [Bolts] = 10 } : Empty, Empty),
            ],
            _ => [],
        };
    }

    private static GameData Config()
    {
        var data = new GameData();
        data.AddPackage("""
          {"Namespace":"Test","EntityConfig":{"MelvorBase:Fletching":{
            "MasteryGuildTasks":[{"Id":"Test:Create"},{"Id":"Test:Gain"}],
            "MasteryGuildRanks":[{"Id":"Test:First"},{"Id":"Test:Next"}]}},
           "Objects":{"MasteryGuildCategory":[{"Id":"Test","BasePoints":1}],
            "MasteryGuildRank":[{"Id":"First","PointPercentRequired":0},{"Id":"Next","PointPercentRequired":1}],
            "MasteryGuildTask":[
              {"Id":"Create","Category":"Test:Test","Goal":{"Type":"MelvorBase:ArtisanCreateRecipe","Data":{"Recipe":"Test:Make","MaxProgress":4}}},
              {"Id":"Gain","Category":"Test:Test","ConditionGoal":{"Type":"MelvorBase:ItemStatistic","Data":{
                  "Statistic":"MelvorBase:FletchingItemGained","Item":"Test:Bolts","Value":6}}}]}}
          """u8.ToArray());
        return data;
    }

    private static WorldRun Play(WorldSnapshot start, double xp = 60, LoopOptions? options = null, double? price = 3)
    {
        using var data = Config();
        var rates = new Rates();
        var prices = new Dictionary<string, double?> { [Heads] = price };
        var guild = new GuildUpgrades(data, rates, prices, schedule: true);
        var order = Assert.Single(guild.Available(start, Skill));
        var opts = new SearchOptions { Loop = options ?? Loop, UnitHours = prices };
        var buy = opts.Buy(start, order, opts.OpeningPrice(start, order)!.Value);
        return HorizonSearch.Evaluate(start, rates, guild, "fletch", new WorldGoal.Xp(Skill, xp),
            new FastestPolicy(), [buy, new SearchStep.Run("Test:Train", null, "Train")], opts.Loop).Run;
    }

    [Fact]
    public void The_rank_uses_real_suppliers_and_counts_shared_work_once()
    {
        var start = (Start with { Bank = Start.Bank.Add(Heads, new Flow(9)) }).ReserveStock(true,
            new Dictionary<string, long> { [Heads] = 8 });
        var r = Play(start);
        Assert.True(r.Reached);
        Assert.Equal(1.1, r.Hours, 9);
        Assert.Equal([Ore, Heads, "Test:Make", "Test:Train"], r.Merged().Select(s => s.RowId));
        Assert.All(r.Stretches.Take(3), s => Assert.Equal(Rank, s.ForUpgrade));
        Assert.Null(r.Stretches[^1].ForUpgrade);
        Assert.Equal(60, r.End.Xp[Skill].Value, 9);
        Assert.Equal(10, r.End.Xp[Mine].Value, 9);
        Assert.Equal(8, r.End.Xp[Smith].Value, 9);
        Assert.Equal(8, r.End.Statistics[Count]);
        Assert.Equal(8, r.End.Stock(Bolts));
        Assert.Equal(4, r.End.GuildTasks["Test:Create"].Progress);
        Assert.Equal(1, r.End.Stock(Heads));
        Assert.Equal(8, r.End.ReservedBank[Heads]);
        Assert.Equal(Next, r.End.Guild[Skill].RankMin);
        var rank = Assert.Single(r.Events, e => e.Event is ActionTaken);
        Assert.Equal(1, rank.Hours, 9);
        Assert.Equal(0, ((ActionTaken)rank.Event).Hours);
    }

    [Fact]
    public void An_unavailable_supply_stops_before_awarding_points_or_materials()
    {
        var r = Play(Start, options: Loop with { Suppliers = ["smith"] });
        Assert.False(r.Reached);
        Assert.Equal(0, r.Hours);
        Assert.Equal(First, r.End.Guild[Skill].RankMin);
        Assert.Empty(r.End.GuildTasks);
        Assert.Equal(0, r.End.Stock(Bolts));
        Assert.DoesNotContain(r.Events, e => e.Event is ActionTaken);
    }

    [Fact]
    public void Partial_work_is_paid_and_resumes_from_actual_counters()
    {
        var world = Start with { Bank = Start.Bank.Add(Heads, new Flow(9)) };
        var partial = Play(world, options: Loop with { HorizonHours = 0.25 });
        Assert.False(partial.Reached);
        Assert.Equal(20, partial.End.Xp[Skill].Value);
        Assert.Equal(4, partial.End.Statistics[Count]);
        Assert.Equal(5, partial.End.Stock(Heads));
        Assert.Equal(2, partial.End.GuildTasks["Test:Create"].Progress);
        Assert.Equal(First, partial.End.Guild[Skill].RankMin);
        var resumed = Play(partial.End);
        Assert.True(resumed.Reached);
        Assert.Equal(0.3, resumed.Hours, 9);
        Assert.Equal(8, resumed.End.Statistics[Count]);
        Assert.Equal(1, resumed.End.Stock(Heads));
        Assert.Equal(Next, resumed.End.Guild[Skill].RankMin);

        var stop = Play(world, xp: 30);
        Assert.True(stop.Reached);
        Assert.Equal(0.3, stop.Hours, 9);
        Assert.Equal(6, stop.End.Stock(Bolts));
        Assert.Equal(First, stop.End.Guild[Skill].RankMin);
        Assert.Equal(1, stop.End.Guild[Skill].Points.Min);
        Assert.DoesNotContain(stop.Events, e => e.Event is ActionTaken);
    }

    [Fact]
    public void Following_keeps_the_activities_until_the_rank_is_earned_on_the_save()
    {
        using var data = Config();
        var rates = new Rates();
        var world = Start with { Bank = Start.Bank.Add(Heads, new Flow(9)) };
        var options = new SearchOptions { Loop = Loop };
        var guild = new GuildUpgrades(data, rates, options.UnitHours, schedule: true);
        var order = Assert.Single(guild.Available(world, Skill));
        var tracker = new PlanTracker(rates, guild, "fletch", new WorldGoal.Xp(Skill, 60), new FastestPolicy(),
            new TrackerOptions { Search = options, GapSeconds = double.PositiveInfinity });
        SearchStep[] script = [options.Buy(world, order, 42), new SearchStep.Run("Test:Train", null, "Train")];
        var first = tracker.Adopt(new Observation(world, Skill, "Test:Make"), script);
        Assert.Equal("Make bolts", first.Next);
        Assert.Equal(0.5, first.PlanHours, 9);
        for (int i = 1; i <= 4; i++)
        {
            var progress = world with
            {
                Time = world.Time.AddMinutes(i * 6),
                Xp = world.Xp.SetItem(Skill, new Flow(i * 10)),
                Bank = world.Bank.SetItem(Heads, new Flow(9 - i * 2)).Add(Bolts, new Flow(i * 2)),
                Statistics = world.Statistics.Add(Count, i * 2),
                GuildTasks = world.GuildTasks.Add("Test:Create", new SavedMasteryTask(i, i == 4, false)),
            };
            var earned = new MasteryGuild(data).AnalyzeSkill(Skill, progress.GuildTasks, progress.State(data))!;
            progress = progress with { Guild = world.Guild.SetItem(Skill, GuildRank.From(MasteryGuild.Standing(earned))) };
            var sync = tracker.Observe(new Observation(progress, Skill, "Test:Make"));
            Assert.Equal(0.5 - i * 0.1, sync.PlanHours, 9);
            Assert.Equal(i < 4 ? "Make bolts" : "Train", sync.Next);
            Assert.Equal(i < 4, tracker.Steps.Any(step => step is SearchStep.Buy));
            Assert.Equal(8, tracker.Run!.End.Stock(Bolts));
            Assert.Equal(60, tracker.Run.End.Xp[Skill].Value);
        }
    }

    [Fact]
    public void A_missing_quote_does_not_hide_a_workable_recipe_or_make_a_free_one_expensive()
    {
        var made = Play(Start, price: null);
        Assert.True(made.Reached);
        Assert.Equal(1.25, made.Hours, 9);
        Assert.Equal(2, made.End.Stock(Heads));
        Assert.Equal(Next, made.End.Guild[Skill].RankMin);
        var free = Play(Start, options: Loop with { Suppliers = [], IsFree = item => item == Heads }, price: null);
        Assert.True(free.Reached);
        Assert.Equal(0.5, free.Hours, 9);
        Assert.Equal(0, free.End.Stock(Heads));
        Assert.Equal(Next, free.End.Guild[Skill].RankMin);
        Assert.DoesNotContain(free.Stretches, t => t.Skill is "smith" or "mine");
    }

    [Fact]
    public void A_level_mid_order_changes_the_rate_for_the_remaining_two_actions()
    {
        double edge = ExperienceTable.XpForLevel(2);
        var world = Start with
        {
            Bank = Start.Bank.Add(Heads, new Flow(9)),
            Xp = Start.Xp.SetItem(Skill, new Flow(edge - 20)),
        };
        var r = Play(world, edge + 40);
        Assert.True(r.Reached);
        var crafts = r.Stretches.Where(s => s.RowId == "Test:Make").ToArray();
        Assert.Equal([2d, 2d], crafts.Select(s => s.Actions));
        Assert.Equal([100d, 200d], crafts.Select(s => s.XpPerHour));
        Assert.Equal(0.3, crafts.Sum(s => s.Hours), 9);
        Assert.Equal(0.4, r.Hours, 9);
        Assert.Equal(8, r.End.Statistics[Count]);
        Assert.Equal(1, r.End.Stock(Heads));
        Assert.Equal(edge + 40, r.End.Xp[Skill].Value, 9);
        Assert.Equal(Next, r.End.Guild[Skill].RankMin);
    }

    [Fact]
    public void A_rank_earned_on_the_last_action_is_reported_at_the_goal()
    {
        var world = Start with { Bank = Start.Bank.Add(Heads, new Flow(9)) };
        var r = Play(world, 40);
        Assert.True(r.Reached);
        Assert.Equal(0.4, r.Hours, 9);
        Assert.Equal(Next, r.End.Guild[Skill].RankMin);
        var marker = Assert.Single(r.Events, e => e.Event is ActionTaken { Id: Rank, Hours: 0 });
        Assert.Equal(r.Hours, marker.Hours, 9);
        Assert.Contains(WorldInput.Guild, marker.Touched);
    }

    [Fact]
    public void Following_reprices_only_the_ingredients_still_missing_at_each_save()
    {
        using var data = Config();
        var rates = new Rates();
        var world = Start with { Bank = Start.Bank.Add(Heads, new Flow(1)) };
        var options = new SearchOptions { Loop = Loop };
        var guild = new GuildUpgrades(data, rates, options.UnitHours, schedule: true);
        var order = Assert.Single(guild.Available(world, Skill));
        var tracker = new PlanTracker(rates, guild, "fletch", new WorldGoal.Xp(Skill, 60), new FastestPolicy(),
            new TrackerOptions { Search = options, GapSeconds = double.PositiveInfinity });
        SearchStep[] script = [options.Buy(world, order, 42), new SearchStep.Run("Test:Train", null, "Train")];
        var first = tracker.Adopt(new Observation(world, Mine, Ore), script);
        Assert.Equal(1.1, first.PlanHours, 9);
        foreach (var (mine, smith) in new[] { (2, 0), (4, 0), (4, 2), (4, 4) })
        {
            var progress = world with
            {
                Time = world.Time.AddMinutes(3 * mine + 6 * smith),
                Bank = world.Bank.SetItem(Ore, new Flow(mine - smith)).SetItem(Heads, new Flow(1 + 2 * smith)),
                Xp = world.Xp.SetItem(Mine, new Flow(2.5 * mine)).SetItem(Smith, new Flow(2 * smith)),
            };
            var sync = tracker.Observe(new Observation(progress, smith == 0 ? Mine : Smith, smith == 0 ? Ore : Heads));
            Assert.Equal(1.1 - mine * 0.05 - smith * 0.1, sync.PlanHours, 9);
            if (smith == 4) Assert.Equal("Make bolts", sync.Next);
            var steps = tracker.Run!.Stretches;
            Assert.Equal(4 - mine, steps.Where(s => s.RowId == Ore).Sum(s => s.Actions), 9);
            Assert.Equal(4 - smith, steps.Where(s => s.RowId == Heads).Sum(s => s.Actions), 9);
            Assert.Equal(4, steps.Where(s => s.RowId == "Test:Make").Sum(s => s.Actions), 9);
            Assert.Contains(tracker.Steps, step => step is SearchStep.Buy);
            Assert.Equal(8, tracker.Run!.End.Stock(Bolts));
            Assert.Equal(60, tracker.Run.End.Xp[Skill].Value);
        }
    }

    [Fact]
    public void Cooking_credit_is_primary_products_after_success_and_doubling()
    {
        using var data = new GameData();
        data.AddPackage("""
          {"Namespace":"Test","EntityConfig":{"MelvorBase:Fletching":{
            "MasteryGuildTasks":[{"Id":"Test:Cook"}],
            "MasteryGuildRanks":[{"Id":"Test:First"},{"Id":"Test:Next"}]}},
           "Objects":{"MasteryGuildCategory":[{"Id":"Test","BasePoints":2}],
            "MasteryGuildRank":[{"Id":"First","PointPercentRequired":0},{"Id":"Next","PointPercentRequired":1}],
            "MasteryGuildTask":[{"Id":"Cook","Category":"Test:Test","Goal":{"Type":"MelvorBase:CookRecipe",
              "Data":{"Recipe":"Test:Make","MaxProgress":6,"UseOutputQuantity":true}}}]}}
          """u8.ToArray());
        var rates = new Rates();
        var guild = new GuildUpgrades(data, rates, new Dictionary<string, double?>(), schedule: true);
        var world = Start with { Bank = Start.Bank.Add(Heads, new Flow(9)) };
        var order = Assert.Single(guild.Available(world, Skill));
        // Model 1.5 primary products per attempt and a second yield that
        // does not count. Neither the attempt nor all drops are the event.
        Assert.Equal(0.4, order.WorkHours, 9);
        var opts = new SearchOptions { Loop = Loop };
        var buy = opts.Buy(world, order, order.WorkHours);
        WorldRun Run(WorldSnapshot w, double horizon) => HorizonSearch.Evaluate(w, rates, guild, "fletch",
            new WorldGoal.Xp(Skill, 40), new FastestPolicy(), [buy], Loop with { HorizonHours = horizon }).Run;
        var partial = Run(world, 0.1);
        Assert.Equal(1.5, partial.End.GuildTasks["Test:Cook"].Progress, 9);
        Assert.Equal(2, partial.End.Statistics[Count]);
        Assert.Equal(First, partial.End.Guild[Skill].RankMin);
        Assert.Equal(0.3, Assert.Single(guild.Available(partial.End, Skill)).WorkHours, 9);
        var end = Run(partial.End, 1);
        Assert.Equal(0.3, end.Hours, 9);
        Assert.Equal(6, end.End.GuildTasks["Test:Cook"].Progress, 9);
        Assert.Equal(1, end.End.Stock(Heads));
        Assert.Equal(Next, end.End.Guild[Skill].RankMin);
    }

    [Fact]
    public void An_unpriced_input_cannot_displace_a_known_way_to_earn_the_points()
    {
        using var data = Config();
        var rates = new Rates(freeAlternative: true);
        var world = Start with
        {
            GuildTasks = Start.GuildTasks.Add("Test:Create", new SavedMasteryTask(4, true, false)),
            Guild = Start.Guild.SetItem(Skill, Start.Guild[Skill] with { Points = new Interval(1, 1), TasksDone = 1 }),
        };
        var guild = new GuildUpgrades(data, rates, new Dictionary<string, double?>(), schedule: true);
        var order = Assert.Single(guild.Available(world, Skill));
        Assert.Empty(order.Items);
        Assert.Equal(0.6, order.WorkHours, 9);
        var options = new SearchOptions { Loop = Loop with { Suppliers = [] } };
        var run = HorizonSearch.Evaluate(world, rates, guild, "fletch", new WorldGoal.Xp(Skill, 60),
            new FastestPolicy(), [options.Buy(world, order, 0.6)], options.Loop).Run;
        Assert.True(run.Reached);
        Assert.Equal("Test:Train", Assert.Single(run.Stretches).RowId);
        Assert.Equal(6, run.End.Statistics[Count]);
        Assert.Equal(Next, run.End.Guild[Skill].RankMin);
    }

    private static GuildProgress Activities(GameData data) => new(data,
    [
        new(Skill, new GuildWork("Test:Create", "fletch", GuildMeasure.Action, 4)
            { Counter = new GuildTaskCounter("Test:Create", 4) }, new HashSet<string> { "Test:Make" }, 1),
        new(Skill, new GuildWork("Test:Gain", "fletch", GuildMeasure.ItemGained, 6)
            { Statistic = Count, Subject = Bolts }, null, 1),
    ]);

    private static WorldSnapshot Created => Start with
    {
        GuildTasks = Start.GuildTasks.Add("Test:Create", new(4, true, false)),
        Guild = Start.Guild.SetItem(Skill, new(new Interval(1, 1), First, First, 1, 0, 2)),
    };

    [Fact]
    public void Ordinary_training_switches_rates_on_the_action_that_earns_the_rank()
    {
        using var data = Config();
        var start = Created;
        var goal = new WorldGoal.Xp(Skill, 100) { RowIds = new HashSet<string> { "Test:Train" } };
        var run = EventLoop.Run(start, new Rates(freeAlternative: true), "fletch", goal, new FastestPolicy(),
            Loop with { GuildProgress = Activities(data) });
        Assert.True(run.Reached);
        Assert.Equal(0.8, run.Hours, 9); // six actions at 10 XP, then two at 20
        Assert.Equal(8, run.End.Statistics[Count]);
        Assert.Equal(2, run.End.Guild[Skill].TasksDone);
        Assert.Equal(Next, run.End.Guild[Skill].RankMin);
        Assert.Equal(0.6, Assert.Single(run.Events, e => e.Event is ActionTaken { Id: Rank }).Hours, 9);
        Assert.All(run.Stretches, s => Assert.Null(s.ForUpgrade));
        Assert.Equal(6, run.Stretches.Where(s => s.XpPerHour == 100).Sum(s => s.Actions), 9);
        Assert.Equal(2, run.Stretches.Where(s => s.XpPerHour == 200).Sum(s => s.Actions), 9);
    }

    [Fact]
    public void An_explicit_order_and_an_ordinary_activity_never_pay_the_same_credit_twice()
    {
        using var data = Config();
        var world = Start with { Bank = Start.Bank.Add(Heads, new Flow(9)) };
        var options = Loop with { GuildProgress = Activities(data) };
        var half = Play(world, options: options with { HorizonHours = 0.2 });
        Assert.Equal(2, half.End.GuildTasks["Test:Create"].Progress);
        Assert.Equal(4, half.End.Statistics[Count]);
        Assert.Equal(First, half.End.Guild[Skill].RankMin);
        var rest = Play(half.End, options: options);
        Assert.Equal(0.3, rest.Hours, 9);
        Assert.Equal(4, rest.End.GuildTasks["Test:Create"].Progress);
        Assert.Equal(8, rest.End.Statistics[Count]);
        Assert.Single(rest.Events, e => e.Event is GuildWorkDone);
        Assert.Equal(Next, rest.End.Guild[Skill].RankMin);
        Assert.Single(rest.Events, e => e.Event is ActionTaken { Id: Rank });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Following_distinguishes_expected_and_unexpected_rank_changes(bool expected)
    {
        using var data = Config();
        var rates = new Rates(freeAlternative: true);
        var start = Created;
        var goal = new WorldGoal.Xp(Skill, expected ? 100 : 50) { RowIds = new HashSet<string> { "Test:Train" } };
        var guild = new GuildUpgrades(data, rates, new Dictionary<string, double?>(), schedule: true);
        var options = new SearchOptions { Loop = Loop with { GuildProgress = Activities(data) } };
        var tracker = new PlanTracker(rates, guild, "fletch", goal, new FastestPolicy(),
            new TrackerOptions { Search = options, GapSeconds = double.PositiveInfinity });
        var before = tracker.Adopt(new Observation(start, Skill, "Test:Train"), []);
        Assert.Equal(expected ? 0.8 : 0.5, before.PlanHours, 9);
        var after = start with
        {
            Time = start.Time.AddMinutes(expected ? 36 : 24),
            Xp = start.Xp.SetItem(Skill, new Flow(expected ? 60 : 40)),
            Statistics = start.Statistics.Add(Count, 6),
            Bank = start.Bank.Add(Bolts, new Flow(6)),
            Guild = start.Guild.SetItem(Skill, new(new Interval(2, 2), Next, Next, 2, 0, 2)),
        };
        var saved = tracker.Observe(new Observation(after, Skill, "Test:Train"));
        Assert.Equal(expected ? 0.2 : 0.1, saved.PlanHours, 9);
        Assert.Equal(!expected, saved.Interrupts.Any(i => i.Kind == InterruptKind.Deviation && i.What.Contains("guild")));
        Assert.Equal(expected, saved.Interrupts.Any(i => i.Kind == InterruptKind.Milestone && i.What.Contains("Next")));
        Assert.Equal(!expected, saved.Replanned);
    }

    [Fact]
    public void A_rank_from_ordinary_crafts_limits_the_first_supply_order()
    {
        using var data = Config();
        var run = EventLoop.Run(Created, new Rates(), "fletch", new WorldGoal.Xp(Skill, 70),
            new FastestPolicy(), Loop with { GuildProgress = Activities(data) });
        Assert.True(run.Reached);
        // Three crafts need seven heads. Rounding the smithing order up
        // produces eight and leaves two after the six bolts earn the rank.
        Assert.Equal(4, Assert.Single(run.Stretches, s => s.RowId == Ore).Actions);
        Assert.Equal(4, Assert.Single(run.Stretches, s => s.RowId == Heads).Actions);
        Assert.Equal(3, Assert.Single(run.Stretches, s => s.RowId == "Test:Make").Actions);
        Assert.Equal(2, Assert.Single(run.Stretches, s => s.RowId == "Test:Train").Actions);
        Assert.Equal(2, run.End.Stock(Heads));
        Assert.Equal(6, run.End.Stock(Bolts));
        Assert.Equal(70, run.End.Xp[Skill].Value);
        Assert.Equal(Next, run.End.Guild[Skill].RankMin);
    }

    private sealed class UseStock : IActivityPolicy
    {
        public PlanRow Choose(Choice c) => c.Rows.Single(r => r.RowId ==
            (c.World.Guild[Skill].RankMin == First || c.World.Stock(Heads) >= 3 ? "Test:Make" : "Test:Train"));
    }

    [Theory]
    [InlineData(20, true, 1.65)]
    [InlineData(200, false, 1.1)]
    public void Compare_small_and_large_orders_across_the_same_promotion(double laterRate, bool large, double hours)
    {
        using var data = Config();
        var rates = new Rates(promotedTraining: laterRate);
        var goal = new WorldGoal.Xp(Skill, 60);
        var policy = new UseStock();
        var options = new SearchOptions { Loop = Loop with { GuildProgress = Activities(data) } };
        var chosen = HorizonSearch.CompareSupplyOrders(Created, rates, "fletch", goal, policy, options);
        Assert.Equal(large, chosen.Loop.GatherPastRank);
        var run = EventLoop.Run(Created, rates, "fletch", goal, policy, chosen.Loop);
        Assert.True(run.Reached);
        Assert.Equal(hours, run.Hours, 9);
        Assert.Equal(large ? 7 : 4, Assert.Single(run.Stretches, s => s.RowId == Ore).Actions);
        var earned = Assert.Single(run.Events, e => e.Event is ActionTaken { Id: Rank });
        Assert.Equal(3, run.Stretches.Where(s => s.To <= earned.Hours && s.RowId == "Test:Make").Sum(s => s.Actions));
    }
}
