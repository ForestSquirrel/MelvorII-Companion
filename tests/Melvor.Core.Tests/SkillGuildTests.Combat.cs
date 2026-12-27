// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public partial class SkillGuildTests
{
    private const string Prayer = "MelvorBase:Prayer", Bone = "MelvorBase:Bone", Cow = "MelvorBase:MagicCow";
    private const string Apprentice = "MelvorBase:ApprenticePrayer";
    private const string Bones = WorldCombat.GainedStat + "|" + Bone;

    private sealed class GuildFights(Func<WorldSnapshot, PlanRow> fight) : IWorldRates
    {
        public int TechniqueCap(string id) => 99;
        public string? SkillEntity(string key) => WorldCombat.Entity(key);
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => [fight(w)];
        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot w, CombatTarget target) => [fight(w)];
    }

    private static PlanRow Fight(double kills) =>
        new(WorldCombat.EnemyPrefix + Cow, Cow, true, 0, 0, kills,
            new Dictionary<string, double> { [Bone] = kills }, Empty)
        {
            EnemyId = Cow, FightProgressPerHour = kills,
        };

    private static WorldSnapshot PrayerStart(int bones, double gap = 0) => InGuild(Prayer, Start with
    {
        Xp = Start.Xp.Add(Prayer, new(ExperienceTable.XpForLevel(92) - gap)),
        Statistics = Start.Statistics.Add(Bones, bones),
    });

    [GameDataFact]
    public void Combat_levels_credit_every_trained_skill_once_even_at_the_cap()
    {
        var progress = Catalogue().Progress();
        var w = Start;
        foreach (var (_, skill) in WorldCombat.Skills) w = InGuild(skill, w);
        foreach (int level in new[] { 29, 30, 79, 99, 104 })
        {
            var xp = w.Xp;
            foreach (var (_, skill) in WorldCombat.Skills)
                xp = xp.SetItem(skill, new Flow(ExperienceTable.XpForLevel(level)));
            w = progress.CombatLevels(w, w with { Xp = xp });
            foreach (var (_, skill) in WorldCombat.Skills) CheckStanding(skill, w);
        }
        Assert.All(w.Guild.Values, rank => Assert.Equal(31, rank.Points.Min));
    }

    [GameDataFact]
    public void A_secondary_level_and_a_bone_stack_can_earn_a_rank_in_either_order()
    {
        foreach (var (bones, gap) in new[] { (1248, 10), (1249, 20) })
        {
            var w = PrayerStart(bones, gap);
            var fights = new GuildFights(s =>
            {
                double rate = s.Guild[Prayer].RankMin == Apprentice ? 20 : 10;
                return Fight(rate) with { XpTo = new Dictionary<string, double> { [Prayer] = 10 * rate } };
            });
            var goal = new WorldGoal.Combat(new CombatTarget("cows", 4, "kills", new HashSet<string> { Cow }, null, null));
            var run = EventLoop.Run(w, fights, WorldCombat.EnemyPrefix + Cow, goal, new RunnablePolicy(),
                new() { WholeActions = true, GuildProgress = Catalogue().Progress() });
            Assert.True(run.Reached);
            Assert.Equal(0.3, run.Hours, 9);
            Assert.Equal(0.2, Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: Prayer }).Hours, 9);
            Assert.Equal(4, run.End.Bank[Bone].Value);
            Assert.Equal(bones + 4, WorldCombat.Gained(run.End, Bone));
            Assert.Equal(22, run.End.Guild[Prayer].Points.Min);
            Assert.Equal(Apprentice, run.End.Guild[Prayer].RankMin);
            CheckStanding(Prayer, run.End);
            Assert.Equal(bones, w.Statistics[Bones]);
        }
    }

    [GameDataFact]
    public void Partial_training_only_credits_loot_from_dead_enemies_and_honours_the_final_level()
    {
        const string hp = WorldCombat.Hitpoints;
        var prayer = PrayerStart(1249);
        double xp = ExperienceTable.XpForLevel(92);
        var w = InGuild(hp, prayer with { Xp = prayer.Xp.Add(hp, new(xp - 15)) });
        var fights = new GuildFights(_ => Fight(10) with { XpPerHour = 100 });
        var run = EventLoop.Run(w, fights, "hitpoints", new WorldGoal.Xp(hp, xp), new FastestPolicy(),
            new() { GuildProgress = Catalogue().Progress() });
        Assert.True(run.Reached);
        Assert.Equal(0.15, run.Hours, 9);
        Assert.Equal(0.1, Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: Prayer }).Hours, 9);
        Assert.Equal(0.15, Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: hp }).Hours, 9);
        Assert.Equal(1, run.End.Bank[Bone].Value);
        Assert.Equal(1250, run.End.Statistics[Bones]);
        CheckStanding(hp, run.End);
        CheckStanding(Prayer, run.End);
    }

    [GameDataFact]
    public void Slayer_levels_and_finished_assignments_pay_separately_during_coin_and_task_goals()
    {
        const string master = "MelvorBase:Kuren", skill = CombatEngine.SlayerEntity;
        var start = InGuild(skill, Start with
        {
            SlayerTasks = Start.SlayerTasks.Add(master, new(master, Cow, 5, 0, false, false, [])),
            Xp = Start.Xp.Add(skill, new(ExperienceTable.XpForLevel(92) - 15)),
        });
        var options = new LoopOptions { GuildProgress = Catalogue().Progress() };
        var rates = new GuildFights(s => Fight(s.Guild[skill].RankMin == "MelvorBase:ApprenticeSlayer" ? 20 : 10)
            with { Slayer = [new SlayerReward(master, 10, 3)] });
        foreach (bool coins in new[] { true, false })
        {
            var goal = new SlayerGoal(master, coins ? SlayerMeasure.Coins : SlayerMeasure.Tasks, coins ? 12 : 1);
            var run = EventLoop.Run(start, rates, goal.Key, goal, new RunnablePolicy(), options);
            Assert.True(run.Reached);
            Assert.Equal(0.2, Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: skill }).Hours, 9);
            Assert.Equal(coins ? 0.3 : 0.35, run.Hours, 9);
            Assert.Equal(coins ? 0 : 1, goal.Completed(run.End));
            Assert.Equal(coins ? 19 : 20, run.End.Guild[skill].Points.Min);
            Assert.Equal(coins ? 12 : 15, SlayerGoal.Balance(run.End));
            CheckStanding(skill, run.End);
        }
    }

    [Fact]
    public void Rolled_bones_stop_at_the_qualifying_stack_and_keep_the_same_future_draws()
    {
        foreach (var drop in new[] { new CombatDrop(Bone, [(2, 1)]), new CombatDrop(Bone, [(1, 0.2), (3, 0.1)]) })
            for (int i = 0; i < 32; ++i)
            {
                var dice = new LootRolls(i, 32);
                var all = dice.Roll(Cow, drop, 8, 1000, 18, 0, true, 0);
                var first = dice.Roll(Cow, drop, 8, 1000, 18, 0, true, 0, promotion: (5, Apprentice));
                Assert.Equal(Apprentice, first.Rank);
                Assert.False(first.Reached);
                Assert.InRange(first.Quantity, 5, 5 + drop.Max - 1);
                var rest = first.Next.Roll(Cow, drop, 8, 1000, 18 - first.Quantity, 0, true, 0);
                Assert.True(rest.Reached);
                Assert.Equal(all.Hours, first.Hours + rest.Hours);
                Assert.Equal(all.Quantity, first.Quantity + rest.Quantity);
                Assert.Equal(all.Next.Cursor, rest.Next.Cursor);
            }

        var fixedDrop = new CombatDrop(Bone, [(2, 1)]);
        var spent = new LootRolls().Roll(Cow, fixedDrop, 10, 1, 4, 1, true, 0, promotion: (4, Apprentice));
        Assert.False(spent.Reached);
        Assert.Equal(Apprentice, spent.Rank);
        Assert.Equal(0.2, spent.Hours);
        var both = new LootRolls().Roll(Cow, fixedDrop, 10, 1, 4, 0, true, 0, promotion: (4, Apprentice));
        Assert.True(both.Reached);
        Assert.Null(both.Rank);
        Assert.Equal(4, both.Quantity);
    }

    [GameDataFact]
    public void Rolled_bones_credit_the_rank_on_the_first_actual_drop_and_apply_it_to_the_remaining_kills()
    {
        var table = new CombatDrop(Bone, [(3, 0.5)]);
        var dice = new LootRolls(Cursor: 1, Source: Cow, Drop: table, UntilHit: 3);
        var rates = new GuildFights(w =>
        {
            double speed = w.Guild[Prayer].RankMin == Apprentice ? 20 : 10;
            return Fight(speed) with { Gives = new Dictionary<string, double> { [Bone] = table.Mean * speed } };
        });
        var runner = new EventLoop.Runner(PrayerStart(1249), rates, WorldCombat.DropPrefix + Bone,
            new WorldGoal.Made(Bone, 5), new RunnablePolicy(), new LoopOptions { GuildProgress = Catalogue().Progress() })
        {
            Rolls = dice, CombatOdds = ActivityOdds.None with { Loot = table },
        };
        // A competing event cuts the preview short after two misses.
        Assert.Equal(0.3, runner.Prepare()!.Dt, 9);
        runner.AdvanceBy(0.2, true);
        Assert.Equal(1249, runner.S.Statistics[Bones]);
        Assert.Empty(runner.S.Bank);
        while (runner.Prepare() is { } step) runner.Apply(step);
        var run = runner.Result();
        var straight = dice.Roll(Cow, table, 10, 100, 5, 0, false, 0);
        Assert.True(run.Reached);
        Assert.Equal(0.3, Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: Prayer }).Hours, 9);
        Assert.Equal(0.3 + (straight.Hours - 0.3) / 2, run.Hours, 9);
        Assert.Equal(1255, run.End.Statistics[Bones]);
        Assert.Equal(6, run.End.Bank[Bone].Value);
        CheckStanding(Prayer, run.End);
    }
}
