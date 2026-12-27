// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

/// <summary>Plans across skills: an activity short of an input gathers it with a supplier skill's row first.</summary>
public class SupplyTests
{
    private const string F = "E:Fletching", W = "E:Woodcutting", M = "E:Mining";
    private static readonly Dictionary<string, double> None = new();

    /// <summary>
    /// Fletching: "bow" (100 XP/h) uses 10 logs/h; at level 5 "longbow" (300 XP/h) uses 20 logs/h and 2 bars/h.
    /// Woodcutting: "tree" makes 20 logs/h (50 XP/h). Mining: "smelt" makes 4 bars/h and uses 4 ore/h; "ore" makes 8 ore/h.
    /// </summary>
    private sealed class Rates : IWorldRates
    {
        public string? SkillEntity(string k) => k switch { "fletching" => F, "woodcutting" => W, "mining" => M, _ => null };
        public string? SkillKey(string e) => e switch { F => "fletching", W => "woodcutting", M => "mining", _ => null };
        public int TechniqueCap(string techniqueId) => 10;

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k)
        {
            int level = ExperienceTable.LevelFromXp(w.Xp.TryGetValue(SkillEntity(k)!, out var f) ? f.Value : 0);
            return k switch
            {
                "fletching" =>
                [
                    new("bow", "Bow", true, 1, 100, 10, None, new Dictionary<string, double> { ["log"] = 10 }),
                    new("longbow", "Longbow", level >= 5, 5, 300, 10, None, new Dictionary<string, double> { ["log"] = 20, ["bar"] = 2 }),
                ],
                "woodcutting" => [new("tree", "Tree", true, 1, 50, 20, new Dictionary<string, double> { ["log"] = 20 }, None)],
                "mining" =>
                [
                    new("smelt", "Smelt", true, 1, 10, 4, new Dictionary<string, double> { ["bar"] = 4 }, new Dictionary<string, double> { ["ore"] = 4 }),
                    new("ore", "Ore", true, 1, 10, 8, new Dictionary<string, double> { ["ore"] = 8 }, None),
                ],
                _ => [],
            };
        }
    }

    private static readonly WorldSnapshot Start = new() { Time = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc) };

    private static LoopOptions Opts(params string[] suppliers) => new() { Suppliers = suppliers };

    [Fact]
    public void Without_suppliers_an_activity_short_of_an_input_stalls()
    {
        var run = EventLoop.Run(Start, new Rates(), "fletching", new WorldGoal.Xp(F, 200), new FastestPolicy(), Opts());
        Assert.False(run.Reached);
    }

    [Fact]
    public void Logs_are_gathered_first_then_fletched()
    {
        // 200 XP: 2 h of bows, 20 logs: 1 h of trees first.
        var run = EventLoop.Run(Start, new Rates(), "fletching", new WorldGoal.Xp(F, 200), new FastestPolicy(), Opts("woodcutting"));
        Assert.True(run.Reached);
        Assert.Equal(3, run.Hours, 6);
        var merged = run.Merged().Where(s => s.Running).ToList();
        Assert.Equal(["woodcutting/tree", "fletching/bow"], merged.Select(s => s.Skill + "/" + s.RowId));
        Assert.Equal(50, run.End.Xp[W].Value, 6);
        Assert.Contains(run.Events, e => e.Event is StockReached { Item: "log" });
    }

    [Fact]
    public void Gathering_stops_at_the_next_unlock_so_the_better_row_is_chosen_there()
    {
        // Level 5 (388 XP) unlocks the longbow: logs for 3.88 h of bows are gathered, then bows to level 5, then the longbow
        // needs bars (ore mined, smelted) and more logs.
        var goal = new WorldGoal.Xp(F, ExperienceTable.XpForLevel(7));
        var run = EventLoop.Run(Start, new Rates(), "fletching", goal, new RunnablePolicy(), Opts("woodcutting", "mining"));
        Assert.True(run.Reached);
        var rows = run.Merged().Where(s => s.Running).Select(s => s.RowId).ToList();
        Assert.Equal(["tree", "bow"], rows.Take(2));
        Assert.Contains("ore", rows);
        Assert.Contains("smelt", rows);
        Assert.Equal("longbow", rows[^1]);
    }

    [Fact]
    public void Stock_in_the_bank_is_used_before_gathering()
    {
        var start = Start with { Bank = WorldSnapshot.Empty<Flow>().Add("log", new Flow(10)) };
        var run = EventLoop.Run(start, new Rates(), "fletching", new WorldGoal.Xp(F, 200), new FastestPolicy(), Opts("woodcutting"));
        Assert.True(run.Reached);
        // 1 h of bows on the 10 logs, then 10 logs gathered (0.5 h), then 1 h more.
        Assert.Equal(2.5, run.Hours, 6);
        Assert.Equal("bow", run.Merged().First(s => s.Running).RowId);
    }

    private sealed class CompetingInputs : IWorldRates
    {
        public string? SkillEntity(string k) => k == "smith" ? M : F;
        public int TechniqueCap(string techniqueId) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k) => k == "smith"
            ? [new("ore", "Ore", true, 1, 0, 20, new Dictionary<string, double> { ["ore"] = 20 }, None),
               new("bar", "Bar", true, 1, 0, 10, new Dictionary<string, double> { ["bar"] = 10 }, new Dictionary<string, double> { ["ore"] = 10 })]
            : [new("bolts", "Bolts", true, 1, 100, 1, None, new Dictionary<string, double> { ["bar"] = 1 }),
               new("arrows", "Arrows", true, 1, 96, 100, None, new Dictionary<string, double> { ["ore"] = 100 })];
    }

    [Fact]
    public void A_competing_row_does_not_consume_the_intermediate_input_of_the_chosen_recipe()
    {
        var result = EventLoop.Run(Start, new CompetingInputs(), "make", new WorldGoal.Xp(F, 100), new RunnablePolicy(),
            Opts("smith") with { MaxEvents = 10 });
        Assert.True(result.Reached);
        Assert.Equal(["ore", "bar", "bolts"], result.Merged().Select(s => s.RowId));
        Assert.Equal(1.15, result.Hours, 9);
    }

    [Fact]
    public void The_runnable_policy_counts_gathering_time_in_its_pick()
    {
        // At level 5 with no stock: bow = 100 / (1 + 10 × 1/20) = 66.7 XP/h; longbow = 300 / (1 + 20/20 + 2 × (1 + 4/8)/4)
        // = 300 / 2.75 = 109 XP/h: the longbow, though it needs two inputs gathered.
        var start = Start with { Xp = WorldSnapshot.Empty<Flow>().Add(F, new Flow(ExperienceTable.XpForLevel(5))) };
        var run = EventLoop.Run(start, new Rates(), "fletching", new WorldGoal.Xp(F, ExperienceTable.XpForLevel(6)), new RunnablePolicy(),
            Opts("woodcutting", "mining"));
        Assert.True(run.Reached);
        Assert.All(run.Merged().Where(s => s.Running && s.Skill == "fletching"), s => Assert.Equal("longbow", s.RowId));
    }

    [Fact]
    public void Fastest_xp_can_require_a_longer_route_and_still_pays_for_supplies()
    {
        // At level 5 a longbow is faster while crafting, but bows can use the bank's logs.
        // There are enough logs for either recipe. Mining the missing bars takes two hours.
        var start = Start with
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(F, new Flow(ExperienceTable.XpForLevel(5))),
            Bank = WorldSnapshot.Empty<Flow>().Add("log", new Flow(100)),
        };
        var rates = new ExpensiveBars();
        var goal = new WorldGoal.Xp(F, ExperienceTable.XpForLevel(5) + 60);
        var options = new SearchOptions { Loop = Opts("mining") };
        var policy = new RunnablePolicy();
        var shop = new AnyUpgrades();
        SearchResult Plan(WorldGoal.Xp g) => HorizonSearch.Solve(start, rates, shop, "fletching", g, policy, options);
        var ordinary = Plan(goal);
        Assert.Equal(0.6, ordinary.BestScore, 8);
        Assert.Equal("bow", Assert.Single(ordinary.Best.Merged()).RowId);
        var byXp = goal with { FastestXp = true };
        var fast = Plan(byXp);
        Assert.True(fast.Best.Reached);
        Assert.Equal(["bar", "longbow"], fast.Best.Merged().Select(s => s.RowId));
        Assert.Equal(2.2, fast.BestScore, 8);
        Assert.Equal(96, fast.Best.End.Stock("log"), 8);
        Assert.Equal(0, fast.Best.End.Stock("bar"), 8);
        var alt = Assert.Single(HorizonSearch.Alternatives(start, rates, shop, "fletching", byXp, policy, options));
        Assert.Equal("Longbow", alt.Name);
        Assert.Equal(fast.BestScore, alt.Hours, 8);
        Assert.Equal(0.6, Plan(byXp with { RowIds = new HashSet<string> { "bow" } }).BestScore, 8);
        var free = EventLoop.Run(start, rates, "fletching", byXp, new RunnablePolicy(_ => true), new() { IsFree = _ => true });
        Assert.Equal(0.2, free.Hours, 8);
        Assert.Equal(100, free.End.Stock("log"), 8);
        Assert.False(EventLoop.Run(start, rates, "fletching", byXp, policy).Reached);
    }

    private sealed class ExpensiveBars : IWorldRates
    {
        private readonly Rates _rows = new();
        public string? SkillEntity(string k) => _rows.SkillEntity(k);
        public string? SkillKey(string entity) => _rows.SkillKey(entity);
        public int TechniqueCap(string id) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k) => k == "mining"
            ? [new("bar", "Bar", true, 1, 0, 1, new Dictionary<string, double> { ["bar"] = 0.2 }, None)]
            : _rows.Rows(w, k);
    }

    [Fact]
    public void Fastest_xp_keeps_unlocks_and_defers_the_switch_while_offline()
    {
        var goal = new WorldGoal.Xp(F, ExperienceTable.XpForLevel(7)) { FastestXp = true };
        var run = EventLoop.Run(Start, new Rates(), "fletching", goal, new RunnablePolicy(_ => true),
            new() { IsFree = _ => true, Away = [new AwayPeriod(0, 4.5)] });
        Assert.True(run.Reached);
        Assert.Contains(run.Events, e => e.Event is LevelUp { Level: 5 } && e.Deferred);
        var before = Assert.Single(run.Merged(), s => !s.Online);
        Assert.Equal("bow", before.RowId);
        Assert.Equal(4.5, before.Hours, 8);
        Assert.Equal("longbow", Assert.Single(run.Merged(), s => s.Online).RowId);
    }

    [Fact]
    public void Fastest_xp_uses_the_planners_consumable_margin()
    {
        var goal = new WorldGoal.Xp(F, 1000) { FastestXp = true };
        var bare = new PlanRow("bow", "Bow", true, 1, 100, 10, None, None, PlanRow.NoPotion);
        var paid = bare with { XpPerHour = 104, Variant = null, Costs = new Dictionary<string, double> { ["potion"] = 1 } };
        Assert.Same(bare, Assert.Single(goal.Choices([paid, bare])));
        var better = paid with { XpPerHour = 106 };
        Assert.Same(better, Assert.Single(goal.Choices([better, bare])));
        Assert.Empty(goal.Choices([better with { Unlocked = false }]));
    }

    [Fact]
    public void The_rate_after_gathering_bounds_which_competing_supplies_need_a_price()
    {
        // Bow gives 100 XP/h, or 50 after getting logs. An alternative
        // at 75 must still compete. A 40 XP/h row cannot win even for free.
        PlanRow Activity(string item, double xp) =>
            new(item, item, true, 1, xp, 1, None, new Dictionary<string, double> { [item] = 1 });
        var rows = new[] { Activity("log", 100), Activity("flax", 40), Activity("bar", 75) };
        var calls = new List<string>();
        var choice = new Choice(Start, 0, "fletching", rows, null, [], false)
        {
            Gather = item =>
            {
                calls.Add(item);
                return item == "log" ? 1 : .25;
            },
        };
        Assert.Same(rows[2], new RunnablePolicy().Choose(choice));
        Assert.Equal(["log", "bar"], calls);
    }
}
