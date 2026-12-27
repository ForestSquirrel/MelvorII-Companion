// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Potion_training_switches_tier_mid_level_and_Following_checks_lifetime_bottles()
    {
        const string herb = "MelvorBase:Herblore", first = "MelvorBase:WoodcuttingPotionP1A", second = "MelvorBase:WoodcuttingPotionP2A";
        var id = Guid.NewGuid();
        string target = 1000.ToString("N0");
        var epoch = DateTime.UnixEpoch.AddYears(55);
        string file = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => file);

        void Load(int seconds, int bottles, double xp)
        {
            var time = epoch.AddSeconds(seconds);
            var parts = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>
            {
                [herb] = new Dictionary<string, byte[]>
                {
                    ["Experience"] = BitConverter.GetBytes(ExperienceTable.XpForLevel(35) + xp),
                    ["Statistics"] = FormatTests.KeyedStatistics(herb + "ItemGained", new Dictionary<string, double> { [first] = bottles }),
                },
            };
            File.WriteAllBytes(file, FormatTests.SyntheticSave(version: 34, character: id, timestamp: time,
                components: parts, activeSkill: "Herblore", activeAction: "Woodcutting Potion P1-A"));
            File.SetLastWriteTimeUtc(file, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }

        try
        {
            Load(0, 999, 0);
            var (w, _) = Setup(out _, source: watch);
            var plan = Wait(w, w.Start(new("goal", "herblore", 36, FreeInputs: true, Rows: [first, second])));
            Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
            var brew = Assert.Single(plan.Stretches, s => s.RowId == first);
            Assert.Equal(1, brew.Production!.Actions);
            var next = Assert.Single(plan.Stretches, s => s.RowId == second);
            Assert.Equal(brew.To, next.From, 9);
            Assert.Equal(brew.XpPerHour * 3, next.XpPerHour, 7);
            Assert.Equal(brew.To, plan.Next!.UntilHours, 9);
            Assert.Contains("Woodcutting Potion P1-A", plan.Next.Until);
            Assert.Contains(target, plan.Next.Until);
            Assert.Contains("P1-A", w.Track().Next);
            // The forecast time passed, but the save still shows 999.
            int delayed = (int)Math.Ceiling(plan.Next.UntilHours * 3600) + 1;
            Load(delayed, 999, 0);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(15)));
            var waiting = w.Track();
            Assert.Contains("P1-A", waiting.Next);
            Assert.DoesNotContain(waiting.Interrupts, i => i.What.Contains(target) || i.Kind == nameof(InterruptKind.Deviation));
            // An early save can show a completed craft even if every bottle has been used.
            Load(delayed + 1, 1014, 3);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 2, TimeSpan.FromSeconds(15)));
            var opened = w.Track();
            Assert.Contains("P2-A", opened.Next);
            Assert.Contains(opened.Interrupts, i => i.Kind == nameof(InterruptKind.Milestone) && i.What.Contains(target));
            Assert.DoesNotContain(opened.Interrupts, i => i.Kind == nameof(InterruptKind.Deviation));
        }
        finally { File.Delete(file); }
    }
}

public class RecipeUnlockTests
{
    private const string Skill = "Test:Brew", Other = "Test:Gather", Early = "Test:Small", Late = "Test:Large";
    private const string Seed = "Test:Seed", Product = "Test:Potion", Count = Skill + "ItemGained|" + Product;

    private static GameData Config()
    {
        var data = new GameData();
        data.AddPackage("""
          {"Namespace":"Test","Objects":{"BrewRecipe":[
            {"Id":"Large","Requirements":[{"Type":"MelvorBase:ItemStatistic","Data":{
              "Statistic":"Test:BrewItemGained","Item":"Test:Potion","Value":25}}]}]}}
          """u8.ToArray());
        return data;
    }

    private sealed class Rates(int required = 1) : IWorldRates
    {
        public string SkillEntity(string key) => key == "brew" ? Skill : Other;
        public string SkillKey(string entity) => entity == Skill ? "brew" : "gather";
        public int TechniqueCap(string id) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == "gather"
            ? [new(Seed, "Seeds", true, 1, 0, 10, Stock(Seed, 10), Stock())]
            : [
                new(Early, "Small", true, 1, 100, 10, Stock(Product, 120), Stock(Seed, 10))
                    { RecipeInputs = Stock(Seed, 2) },
                new(Late, "Large", w.Statistics.GetValueOrDefault(Count) >= 25 &&
                    ExperienceTable.SkillLevel(w.Xp[Skill].Value) >= required, required, 300, 10, Stock("Test:LargePotion", 10), Stock())
                    { RecipeInputs = Stock() },
            ];

        private static Dictionary<string, double> Stock(string? item = null, int amount = 0) =>
            item is null ? [] : new() { [item] = amount };
    }

    private static WorldSnapshot Start(double made = 0) => new()
    {
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, default).Add(Other, default),
        Guild = WorldSnapshot.Empty<GuildRank>().Add(Skill, new GuildRank(new Interval(0, 0), null, null, 0, 0, 1)),
        Statistics = WorldSnapshot.Empty<double>().Add(Count, made),
    };

    private static LoopOptions Loop(GameData data) => new()
    {
        WholeActions = true,
        Suppliers = ["gather"],
        GuildProgress = new GuildProgress(data,
        [
            new(Skill, new GuildWork("Test:Level", "brew", GuildMeasure.Level, 99) { Subject = Skill }, null, 1),
        ]),
    };

    [Fact]
    public void Gather_only_to_the_craft_that_opens_a_better_recipe()
    {
        using var data = Config();
        var run = EventLoop.Run(Start(), new Rates(), "brew", new WorldGoal.Xp(Skill, 60), new RunnablePolicy(), Loop(data));
        Assert.True(run.Reached);
        // Three crafts reach the threshold of 25, with 12 bottles each.
        // Each needs two seeds to start and preserves one on average.
        Assert.Equal(4, Assert.Single(run.Stretches, s => s.RowId == Seed).Actions);
        Assert.Equal(3, Assert.Single(run.Stretches, s => s.RowId == Early).Actions);
        Assert.Equal(1, Assert.Single(run.Stretches, s => s.RowId == Late).Actions);
        Assert.Equal(36, run.End.Statistics[Count]);
        Assert.Equal(1, run.End.Stock(Seed));
        Assert.Equal(60, run.End.Xp[Skill].Value);
        Assert.Equal(0.7, Assert.Single(run.Events, e => e.Event is RecipeThreshold).Hours, 9);
        Assert.Equal(0.8, run.Hours, 9);
    }

    [Fact]
    public void Excluded_recipes_and_unmet_levels_do_not_interrupt_supply_orders()
    {
        using var data = Config();
        var goal = new WorldGoal.Xp(Skill, 60);
        foreach (bool excluded in new[] { true, false })
        {
            var choice = excluded ? goal with { RowIds = new HashSet<string> { Early } } : goal;
            var run = EventLoop.Run(Start(), new Rates(excluded ? 1 : 2), "brew", choice, new RunnablePolicy(), Loop(data));
            Assert.True(run.Reached);
            Assert.Equal(7, Assert.Single(run.Stretches, s => s.RowId == Seed).Actions);
            Assert.Equal(6, Assert.Single(run.Stretches, s => s.RowId == Early).Actions);
            Assert.DoesNotContain(run.Events, e => e.Event is RecipeThreshold);
        }
    }

    [Fact]
    public void A_recipe_opened_mid_gap_waits_for_the_return_and_records_the_whole_action()
    {
        using var data = Config();
        foreach (bool whole in new[] { true, false })
        {
            var loop = Loop(data) with { WholeActions = whole, IsFree = _ => true, Away = [new(0.05, 0.35)] };
            var run = EventLoop.Run(Start(11), new Rates(), "brew", new WorldGoal.Xp(Skill, 70), new FastestPolicy(), loop);
            Assert.True(run.Reached);
            var unlock = Assert.Single(run.Events, e => e.Event is RecipeThreshold);
            Assert.True(unlock.Deferred);
            Assert.Equal(0.2, unlock.Hours, 9);
            Assert.Equal(4, run.Stretches.Where(s => s.RowId == Early).Sum(s => s.Actions), 9);
            Assert.Equal(0.4, Assert.Single(run.Stretches, s => s.RowId == Late).From, 9);
            Assert.Equal(0.5, run.Hours, 9);
        }
    }
}
