using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public partial class SkillGuildTests
{
    private static GuildRank Standing(string entity, WorldSnapshot w) =>
        GuildRank.From(MasteryGuild.Standing(new MasteryGuild(TestEnv.Data)
            .AnalyzeSkill(entity, w.GuildTasks, w.State(TestEnv.Data))!));

    private static WorldSnapshot InGuild(string entity, WorldSnapshot w) =>
        w with { Guild = w.Guild.SetItem(entity, Standing(entity, w)) };

    private static void CheckStanding(string entity, WorldSnapshot w)
    {
        // Independent, full reader on the resulting XP, statistics and saved counters.
        var expected = Standing(entity, w);
        var actual = w.Guild[entity];
        Assert.Equal(expected.Points, actual.Points);
        Assert.Equal(expected.RankMin, actual.RankMin);
        Assert.Equal(expected.RankMax, actual.RankMax);
        Assert.Equal(expected.TasksDone, actual.TasksDone);
        Assert.Equal(expected.TasksUnknown, actual.TasksUnknown);
    }

    [GameDataFact]
    public void Fishing_credits_catches_once_and_item_stacks_at_their_actual_quantity()
    {
        const string skill = "MelvorBase:Fishing", clam = "MelvorBase:PearlClam";
        var progress = Catalogue().Progress();
        var start = InGuild(skill, Start with
        {
            Xp = Start.Xp.Add(skill, new(ExperienceTable.XpForLevel(91))),
            GuildTasks = Start.GuildTasks.Add("MelvorBase:FishingTask7", new(199, false, false)),
        });
        var row = Row("MelvorBase:ShallowPools", 10) with
        {
            Skill = "fishing", Guild = new GuildEvents { FishCaught = 8 },
            Gives = new Dictionary<string, double> { [clam] = 4 },
        };
        var leveled = start with { Xp = start.Xp.SetItem(skill, new(ExperienceTable.XpForLevel(92))) };
        var end = progress.Credit(start, leveled, skill, row, 0.5, null);

        Assert.Equal(200, end.GuildTasks["MelvorBase:FishingTask7"].Progress);
        Assert.True(end.GuildTasks["MelvorBase:FishingTask7"].GoalComplete);
        Assert.Equal(203, end.GuildTasks["MelvorBase:FishingTask8"].Progress);
        Assert.Equal(203, end.GuildTasks["MelvorBase:FishingTask9"].Progress);
        Assert.Equal(2, end.Statistics[skill + "ItemGained|" + clam]);
        Assert.Equal(2 * 817, end.GuildTasks["MelvorBase:FishingTask110"].Progress);
        Assert.Equal("MelvorBase:ApprenticeAngler", end.Guild[skill].RankMin);
        CheckStanding(skill, end);
        Assert.Equal(199, start.GuildTasks["MelvorBase:FishingTask7"].Progress);
        Assert.Empty(start.Statistics);
    }

    [GameDataFact]
    public void Incidental_cooking_counts_primary_products_and_preservation_keeps_linked_credit()
    {
        const string cook = "MelvorBase:Cooking", smith = "MelvorBase:Smithing";
        var progress = Catalogue().Progress();
        var start = InGuild(cook, InGuild(smith, Start with
        {
            GuildTasks = Start.GuildTasks.Add("MelvorBase:SmithingTask37", new(0, true, false)),
        }));
        var meal = Row("MelvorBase:Shrimp", 10, 300) with
        {
            Guild = new GuildEvents { Products = 15 }, Skill = "cooking",
        };
        var batch = progress.Credit(start, start, cook, meal, 1, null);
        Assert.Equal(15, batch.GuildTasks["MelvorBase:CookingTask7"].Progress);
        Assert.Equal(300, batch.Statistics[cook + "ItemGained|" + Item]);
        var plate = Row("MelvorBase:AdamantPlatebody", 10) with
        {
            Guild = new GuildEvents { PreservationChance = 0.2 }, Skill = "smithing",
        };
        var end = progress.Credit(batch, batch, smith, plate, 1, null);
        Assert.Equal(90, end.GuildTasks["MelvorBase:SmithingTask38"].Progress);
        Assert.Equal(90, end.GuildTasks["MelvorBase:SmithingTask39"].Progress);
        Assert.Equal(15, end.GuildTasks["MelvorBase:CookingTask7"].Progress);
        CheckStanding(cook, end);
        CheckStanding(smith, end);
    }

    [GameDataFact]
    public void Sampled_Thieving_misses_do_not_pay_mean_sale_value_or_find_a_raincoat()
    {
        const string skill = "MelvorBase:Thieving", coat = "MelvorBase:FishermansRaincoat";
        var progress = Catalogue().Progress();
        var start = InGuild(skill, Start);
        var row = Row("MelvorBase:Citizen", 30) with
        {
            Skill = "thieving", Gives = new Dictionary<string, double> { [coat] = 0.5, ["MelvorBase:NormalLog"] = 3 },
        };
        var rolls = new LootRolls(Drop: new StackDistribution(coat, [(2, 0.01)]));
        var miss = progress.Credit(start, start, skill, row, 1, new LootRolls.Batch(1, 0, false, rolls));
        var hit = progress.Credit(start, start, skill, row, 1, new LootRolls.Batch(1, 2, true, rolls));
        Assert.False(miss.Statistics.ContainsKey(skill + "ItemGained|" + coat));
        Assert.Equal(2, hit.Statistics[skill + "ItemGained|" + coat]);
        Assert.Equal(9, miss.GuildTasks["MelvorBase:ThievingTask1"].Progress);
        Assert.Equal(9 + 2 * 3986, hit.GuildTasks["MelvorBase:ThievingTask1"].Progress);
        Assert.Equal(30, hit.GuildTasks["MelvorBase:ThievingTask14"].Progress);
        Assert.Equal(2, hit.Guild[skill].Points.Min - miss.Guild[skill].Points.Min);
        CheckStanding(skill, miss);
        CheckStanding(skill, hit);
    }

    [GameDataFact]
    public void Every_Agility_course_counts_once_and_only_unlocks_change_the_rate_cache()
    {
        const string skill = "MelvorBase:Agility", course = "MelvorBase:DenseCaveTrail";
        const string stat = skill + "CourseCompleted|";
        var changes = Catalogue().Progress();
        var world = InGuild(skill, Start with { Statistics = Start.Statistics.Add(stat + course, 48) });
        var trail = Row(course + "/MelvorBase:DenseCaveTrailAdvancedPath", 10) with { Skill = "agility" };
        var first = changes.Credit(world, world, skill, trail, 0.1, null);
        var second = changes.Credit(first, first, skill, trail, 0.1, null);
        Assert.Equal(49, first.Statistics[stat + course]);
        Assert.Equal(50, second.Statistics[stat + course]);
        Assert.Same(world.Statistics, changes.ForRates(first).Statistics);
        Assert.Equal(50, changes.ForRates(second).Statistics[stat + course]);
        // Jump 5 has no Guild task. It still has a course statistic.
        var jump = trail with { RowId = "MelvorBase:Jump5/MelvorBase:Jump5SimplePath" };
        var end = changes.Credit(second, second, skill, jump, 0.5, null);
        Assert.Equal(5, end.Statistics[stat + "MelvorBase:Jump5"]);
        Assert.Equal(50, end.Statistics[stat + course]);
        CheckStanding(skill, end);
    }

    [GameDataFact]
    public void A_thousand_potions_opens_the_second_tier_even_when_the_first_tier_was_spent()
    {
        const string skill = "MelvorBase:Herblore", potion = "MelvorBase:WoodcuttingPotionP1A";
        const string key = skill + "ItemGained|" + potion;
        var changes = Catalogue().Progress();
        var start = InGuild(skill, Start with
        {
            Statistics = Start.Statistics.Add(key, 998),
            Xp = Start.Xp.Add(skill, new Flow(ExperienceTable.XpForLevel(35))),
        });
        var row = Row(potion, 1) with
        {
            Skill = "herblore", Gives = new Dictionary<string, double> { [potion] = 1 },
        };
        var first = changes.Credit(start, start, skill, row, 1, null);
        var second = changes.Credit(first, first, skill, row, 1, null);
        var requirement = TestEnv.Data.Get("HerbloreRecipe", "MelvorBase:WoodcuttingPotionP2A")!
            .Json.GetProperty("Requirements")[1];
        Assert.Equal(0, second.Stock(potion));
        Assert.False(changes.ForRates(first).State(TestEnv.Data).Check(requirement));
        Assert.True(changes.ForRates(second).State(TestEnv.Data).Check(requirement));
        CheckStanding(skill, second);
    }
}
