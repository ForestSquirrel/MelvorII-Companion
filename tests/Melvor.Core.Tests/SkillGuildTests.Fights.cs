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
    private const string Ranged = "MelvorBase:Ranged", Accurate = "MelvorBase:Accurate";
    private const string Kuren = "MelvorBase:Kuren", Early = "MelvorBase:RangedTask9", Late = "MelvorBase:RangedTask10";

    private static GuildProgress BattleProgress(out IReadOnlyDictionary<string, GuildCombatTask> tasks)
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var mastery = new MasteryView(lk, null, new EnemyView(lk, new ItemView(lk, null)));
        tasks = mastery.CombatTasks();
        return Catalogue().Progress(new WorldCombatTasks(lk, mastery));
    }

    [GameDataFact]
    public void Every_combat_task_receives_its_own_measure_only_in_eligible_fights()
    {
        var progress = BattleProgress(out var tasks);
        var world = Start;
        foreach (var (_, skill) in WorldCombat.Skills) world = InGuild(skill, world);
        var setups = tasks.Values.Select(t =>
        {
            var f = t.Fight;
            string stance = f.Stance ?? (f.Style switch
            {
                Ranged => Accurate, "MelvorBase:Magic" => "MelvorBase:Offensive", _ => "MelvorBase:Stab",
            });
            return (Enemy: f.Dungeon?.Boss ?? f.Enemies.First(), Stance: stance, Dungeon: f.Dungeon?.Id, f.RequiresSlayer);
        }).Distinct();
        var covered = new HashSet<string>();
        foreach (var (enemy, stance, dungeon, assigned) in setups)
        {
            var w = !assigned ? world : world with
            {
                SlayerTasks = world.SlayerTasks.Add(Kuren, new(Kuren, enemy, 100, 0, false, false, [])),
            };
            string style = CombatFight.StyleOf(TestEnv.Data, stance);
            var config = new CombatConfig("test", enemy, style, stance, null, 2, 13, 0, 7)
            {
                HitRates = new CombatHitRates(new Dictionary<int, long> { [1] = 8, [9999] = 4 }, 1),
                Dungeon = dungeon is null ? null : new(dungeon, [(enemy, 1), (enemy, 2)], 1),
                OnSlayerTask = assigned, Prayer = new(100, 100, 17, 5), Guild = new(19, 23, 29, 31, 37),
            };
            var row = Fight(2) with
            {
                EnemyId = enemy, FightConfig = config, Slayer = assigned ? [new SlayerReward(Kuren, 10, 3)] : [],
                Eats = new(20, "meal", 10), FightFood = "meal",
            };
            var after = progress.CombatEvents(w, w, row, new WorldGoal.Actions(2), 1, 1);
            // Derive eligibility from the task picker without CombatSchedule.Rate
            // or the index used by GuildProgress.
            var expected = new HashSet<string>();
            foreach (var (id, task) in tasks)
            {
                var f = task.Fight;
                if (!f.Enemies.Contains(enemy) || f.Dungeon?.Id != dungeon || f.RequiresSlayer && !assigned ||
                    f.Style is not null && f.Style != style || f.Stance is not null && f.Stance != stance) continue;
                double amount = f.Measure switch
                {
                    "kills" => 2, "damage" => 13, "evades" => 7, "hits" => f.MinHit > 1 ? 4 : 12,
                    "prayerPoints" => 17, "autoEat" => 19, "lifesteal" => 23, "bleed" => 29,
                    "stuns" => 31, "ward" => 37, _ => throw new InvalidOperationException(f.Measure),
                };
                expected.Add(id);
                covered.Add(id);
                Assert.Equal(Math.Min(amount, task.Counter.Max), after.GuildTasks[id].Progress);
                Assert.Equal(amount >= task.Counter.Max, after.GuildTasks[id].GoalComplete);
            }
            Assert.Equal(expected.Order(), after.GuildTasks.Keys.Order());
            foreach (string key in expected.Select(id => tasks[id].Skill).Distinct()) CheckStanding(key, after);
        }
        Assert.Equal(951, covered.Count);
        Assert.Empty(world.GuildTasks);
    }

    private static WorldSnapshot RangerStart(int killed) => InGuild(Ranged, Start with
    {
        Xp = Start.Xp.Add(Ranged, new(ExperienceTable.XpForLevel(99))),
        GuildTasks = Start.GuildTasks.Add(Early, new(killed, false, false))
            .Add("MelvorBase:RangedTask11", new(90, true, false))
            .Add("MelvorBase:RangedTask12", new(600, true, false))
            .Add("MelvorBase:RangedTask13", new(80, true, false)),
    });

    private static PlanRow Ranger(WorldSnapshot w)
    {
        double rate = w.Guild[Ranged].RankMin == "MelvorBase:ApprenticeRanger" ? 20 : 10;
        return Fight(rate) with
        {
            FightConfig = new("bow", Cow, Ranged, Accurate, null, rate, rate * 60, 0, rate),
        };
    }

    [GameDataFact]
    public void Training_loot_and_kills_earn_the_same_Ranger_rank_and_the_next_tier_continues()
    {
        var progress = BattleProgress(out _);
        var w = RangerStart(98);
        Assert.Equal(35, w.Guild[Ranged].Points.Min);
        foreach (var (key, goal) in new (string, WorldGoal)[]
        {
            (WorldCombat.DropPrefix + Bone, new WorldGoal.Made(Bone, 4)),
            (WorldCombat.EnemyPrefix + Cow, new WorldGoal.Combat(new("cows", 4, "kills", new HashSet<string> { Cow }, null, null))),
            ("ranged", new WorldGoal.Xp(Ranged, w.Xp[Ranged].Value + 40)),
        })
        {
            var rates = new GuildFights(s =>
            {
                var row = Ranger(s);
                return goal is WorldGoal.Xp ? row with { XpPerHour = row.ActionsPerHour * 10 } : row;
            });
            var run = EventLoop.Run(w, rates, key, goal, new RunnablePolicy(), new() { GuildProgress = progress });
            Assert.True(run.Reached);
            Assert.Equal(0.3, run.Hours, 9);
            Assert.Equal(0.2, Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: Ranged }).Hours, 9);
            Assert.Equal(100, run.End.GuildTasks[Early].Progress);
            Assert.True(run.End.GuildTasks[Early].GoalComplete);
            Assert.Equal(102, run.End.GuildTasks[Late].Progress);
            Assert.Equal(36, run.End.Guild[Ranged].Points.Min);
            Assert.Equal("MelvorBase:ApprenticeRanger", run.End.Guild[Ranged].RankMin);
            CheckStanding(Ranged, run.End);
            Assert.False(w.GuildTasks.ContainsKey(Late));
        }
    }

    [GameDataFact]
    public void Explicit_Guild_targets_share_the_credit_without_counting_a_linked_kill_twice()
    {
        var progress = BattleProgress(out var tasks);
        var w = RangerStart(98);
        var rates = new GuildFights(Ranger);
        var named = new WorldGoal.Combat(new(Early, 2, "kills", new HashSet<string> { Cow }, Ranged, null), tasks[Early].Counter);
        var other = new WorldGoal.Combat(new("cows", 4, "kills", new HashSet<string> { Cow }, null, null));
        var loop = new LoopOptions { GuildProgress = progress, WholeActions = true };
        var first = EventLoop.Run(w, rates, WorldCombat.TaskPrefix + Early, named, new RunnablePolicy(), loop);
        Assert.True(first.Reached);
        Assert.Equal(0.2, first.Hours, 9);
        Assert.Equal(100, first.End.GuildTasks[Early].Progress);
        Assert.Equal(100, first.End.GuildTasks[Late].Progress);
        Assert.Equal(36, first.End.Guild[Ranged].Points.Min);
        CheckStanding(Ranged, first.End);

        var both = new PairedFights(named, other);
        foreach (var goal in new[] { both, both.InOrder(false, false), both.InOrder(true, false) })
        {
            var run = EventLoop.Run(w, rates, WorldCombat.PairPrefix + Early, goal, new RunnablePolicy(), loop);
            Assert.True(run.Reached);
            Assert.Equal(0.3, run.Hours, 9);
            Assert.Equal(4, run.End.CombatProgress["cows"]);
            Assert.Equal(100, run.End.GuildTasks[Early].Progress);
            Assert.Equal(102, run.End.GuildTasks[Late].Progress);
            Assert.Equal(36, run.End.Guild[Ranged].Points.Min);
            Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: Ranged });
            CheckStanding(Ranged, run.End);
        }
    }

    [GameDataFact]
    public void Hit_XP_and_damage_do_not_award_a_kill_to_an_unfinished_fight()
    {
        const string hp = WorldCombat.Hitpoints, damage = "MelvorBase:HitpointsTask9";
        var w = InGuild(hp, RangerStart(98));
        var rates = new GuildFights(s => Ranger(s) with { XpPerHour = 100 });
        var run = EventLoop.Run(w, rates, "ranged", new WorldGoal.Xp(Ranged, w.Xp[Ranged].Value + 15), new RunnablePolicy(),
            new() { GuildProgress = BattleProgress(out _) });
        Assert.True(run.Reached);
        Assert.Equal(0.15, run.Hours, 9);
        Assert.Equal(90, run.End.GuildTasks[damage].Progress, 9);
        Assert.Equal(99, run.End.GuildTasks[Early].Progress);
        Assert.Equal(99, run.End.GuildTasks[Late].Progress);
        Assert.DoesNotContain(run.Events, e => e.Event is ActionTaken { GuildSkill: Ranged });
        CheckStanding(Ranged, run.End);
        CheckStanding(hp, run.End);
    }

    [GameDataFact]
    public void Prayer_points_and_bones_together_promote_at_the_second_threshold_even_with_misses()
    {
        const string spend = "MelvorBase:PrayerTask9";
        var progress = BattleProgress(out var tasks);
        string enemy = tasks[spend].Fight.Enemies.First();
        var table = new CombatDrop(Bone, [(1, 0.5)]);
        foreach (var (left, firstDrop) in new[] { (1, 3), (3, 1), (2, 2) })
        {
            var w = PrayerStart(249);
            w = InGuild(Prayer, w with { GuildTasks = w.GuildTasks.Add(spend, new(3000 - left, false, false)) });
            Assert.Equal(19, w.Guild[Prayer].Points.Min);
            var fights = new GuildFights(s =>
            {
                double rate = s.Guild[Prayer].RankMin == Apprentice ? 20 : 10;
                return Fight(rate) with
                {
                    RowId = WorldCombat.EnemyPrefix + enemy, EnemyId = enemy,
                    Gives = new Dictionary<string, double> { [Bone] = table.Mean * rate },
                    FightConfig = new("test", enemy, Ranged, Accurate, null, rate, 0, 0, 0)
                    {
                        Prayer = new(1, 1, rate, 0),
                    },
                };
            });
            var dice = new LootRolls(Cursor: 1, Source: enemy, Drop: table, UntilHit: firstDrop);
            var runner = new EventLoop.Runner(w, fights, WorldCombat.DropPrefix + Bone,
                new WorldGoal.Made(Bone, 5), new RunnablePolicy(), new LoopOptions { GuildProgress = progress, WholeActions = true })
            {
                Rolls = dice, CombatOdds = ActivityOdds.None with { Loot = table },
            };
            while (runner.Prepare() is { } step) runner.Apply(step);
            var run = runner.Result();
            Assert.True(run.Reached);
            double promotion = Math.Max(left, firstDrop) / 10.0;
            Assert.Equal(promotion, Assert.Single(run.Events, e => e.Event is ActionTaken { GuildSkill: Prayer }).Hours, 9);
            Assert.DoesNotContain(run.Events, e => e.Event is GuildWorkDone && e.Hours < promotion - 1e-9);
            var straight = dice.Roll(enemy, table, 10, 100, 5, 0, true, 0);
            Assert.Equal(promotion + (straight.Hours - promotion) / 2, run.Hours, 9);
            Assert.Equal(254, run.End.Statistics[Bones]);
            Assert.Equal(3000, run.End.GuildTasks[spend].Progress);
            Assert.Equal(21, run.End.Guild[Prayer].Points.Min);
            Assert.Equal(Apprentice, run.End.Guild[Prayer].RankMin);
            CheckStanding(Prayer, run.End);
        }
    }

    [GameDataFact]
    public void Reused_combat_measurements_require_the_same_food_and_an_active_assignment_on_the_last_hit()
    {
        const string slayer = CombatEngine.SlayerEntity, damage = "MelvorBase:SlayerTask45";
        const string hp = WorldCombat.Hitpoints, healing = "MelvorBase:HitpointsTask90";
        var progress = BattleProgress(out var tasks);
        var goal = new WorldGoal.Actions(3);
        string enemy = tasks[damage].Fight.Enemies.First();
        var w = InGuild(slayer, Start with { SlayerTasks = Start.SlayerTasks.Add(Kuren, new(Kuren, enemy, 1, 0, false, false, [])) });
        var row = Fight(1) with
        {
            EnemyId = enemy, Slayer = [new SlayerReward(Kuren, 10, 3)],
            FightConfig = new("task", enemy, "MelvorBase:Melee", "MelvorBase:Stab", null, 1, 123, 0, 0) { OnSlayerTask = true },
        };
        var (finished, _) = WorldSlayer.Advance(w, row, 1, 0, null);
        var last = progress.CombatEvents(w, finished, row, goal, 1, 1);
        Assert.Equal(123, last.GuildTasks[damage].Progress);
        var later = progress.CombatEvents(last, last, row, goal, 2, 2);
        Assert.Equal(123, later.GuildTasks[damage].Progress);

        enemy = tasks[healing].Fight.Enemies.First();
        w = InGuild(hp, Start);
        row = Fight(1) with
        {
            EnemyId = enemy, Eats = new(120, "original", 10), FightFood = "substitute",
            FightConfig = new("food", enemy, Ranged, Accurate, null, 1, 0, 0, 0) { Guild = new(120, 0, 0, 0, 0) },
        };
        var changed = progress.CombatEvents(w, w, row, goal, 1, 1);
        Assert.False(changed.GuildTasks.ContainsKey(healing));
        var same = progress.CombatEvents(changed, changed, row with { FightFood = "original" }, goal, 2, 2);
        Assert.Equal(240, same.GuildTasks[healing].Progress);
        CheckStanding(hp, same);
    }

    [GameDataFact]
    public void A_saved_weapon_without_a_valid_stance_uses_the_same_default_as_the_fight()
    {
        var data = TestEnv.Data;
        var progress = BattleProgress(out _);
        var start = RangerStart(98);
        foreach (string? saved in new[] { null, "MelvorBase:Stab" })
        {
            var loadout = new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:HarpyBow" },
                saved, null, [], null);
            var input = new CombatSetupInput(data, start.CombatLevels(data), loadout, new(), data.Get("Enemy", Cow)!, null, null);
            var source = new PlanCombatSource(Cow, "Cow", 2, Empty, Empty, Empty) { Replay = new CombatReplay(input, 1) };
            var row = WorldCombat.Fight(source, null)!;
            Assert.Equal(Ranged, row.FightConfig!.Style);
            Assert.Equal(CombatFight.Stance(data, loadout), row.FightConfig.Stance);
            var after = progress.CombatEvents(start, start, row, new WorldGoal.Actions(2), 1, 1);
            Assert.Equal(100, after.GuildTasks[Early].Progress);
            CheckStanding(Ranged, after);
        }
    }

    [GameDataFact]
    public void Training_reuses_measurements_for_points_but_rechecks_rank_and_combat_levels()
    {
        const string smithing = "MelvorBase:Smithing";
        var data = TestEnv.Data;
        var lk = new Lookups(data, TestEnv.Index);
        var enemies = new EnemyView(lk, new ItemView(lk, null));
        var sim = new SimView(lk, null, new CombatView(lk, enemies, null), enemies);
        var progress = BattleProgress(out _);
        var study = new WorldTraining(sim, data, null, new()) { GuildProgress = progress };
        var ready = RangerStart(98);
        var below = InGuild(Ranged, ready with { GuildTasks = ready.GuildTasks.Remove("MelvorBase:RangedTask11") });
        study.OnSave(below);
        var first = study.Prepare(below, Ranged);
        Assert.True(first.Input.Template.RecordHits);
        var goal = new WorldGoal.Actions(2);
        var points = progress.CombatEvents(below, below, Ranger(below), goal, .2, .2);
        Assert.Equal(35, points.Guild[Ranged].Points.Min);
        Assert.Same(first, study.Prepare(points, Ranged));
        var supply = points with { Xp = points.Xp.SetItem(smithing, new(ExperienceTable.XpForLevel(2))) };
        Assert.Equal(first.Key, study.Prepare(supply, Ranged).Key);
        var combat = points with { Xp = points.Xp.SetItem(WorldCombat.Hitpoints, new(ExperienceTable.XpForLevel(80))) };
        Assert.NotEqual(first.Key, study.Prepare(combat, Ranged).Key);

        study.OnSave(ready);
        var opening = study.Prepare(ready, Ranged);
        var promoted = progress.CombatEvents(ready, ready, Ranger(ready), goal, .2, .2);
        Assert.Equal(36, promoted.Guild[Ranged].Points.Min);
        Assert.NotEqual(opening.Key, study.Prepare(promoted, Ranged).Key);
    }
}
