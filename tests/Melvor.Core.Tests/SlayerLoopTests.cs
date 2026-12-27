// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class SlayerLoopTests
{
    private const string A = "MelvorBase:Allevia", B = "MelvorBase:Kuren", Enemy = "MelvorBase:BlueSlime";
    private const string Area = "forest", Other = "wolf";
    private static readonly Dictionary<string, double> Empty = [];

    private static WorldSnapshot Start(int left, int other = 0)
    {
        var w = new WorldSnapshot { Time = DateTime.UnixEpoch };
        var tasks = w.SlayerTasks.Add(A, new SlayerTask(A, Enemy, left + 10, 10, true, true, ["blocked"]));
        if (other > 0) tasks = tasks.Add(B, new SlayerTask(B, Enemy, other, 0, false, false, []));
        return w with
        {
            SlayerTasks = tasks, Bank = w.Bank.Add("food", new Flow(1000, 0)),
            Currencies = w.Currencies.Add(CombatEngine.SlayerCoins, new Flow(500, 0)),
            Statistics = w.Statistics.Add(SlayerGoal.CompletedKey(A), 9),
        };
    }

    private sealed class Rates(double chance = 0, string area = Area, RunSummary? sim = null, WorldSnapshot? cached = null,
        double gold = 0) : IWorldRates
    {
        public int Searches { get; private set; }
        public int TechniqueCap(string id) => 1;
        public string? SkillEntity(string key) => WorldCombat.Entity(key);
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => [];
        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot w, CombatTarget target)
        {
            ++Searches;
            string enemy = target.Enemies.Single();
            var active = (cached ?? w).SlayerTasks.Values.Where(t => t.EnemyId == enemy && t.Progress < t.Length).Select(t => t.MasterId).ToList();
            if ((target.RequiresSlayer && active.Count == 0) || enemy == "locked") return [];
            var awards = sim?.Slayer.Where(r => active.Contains(r.Master)).ToList() ??
                active.Select(id => new SlayerReward(id, id == A ? 10 : 8, id == A ? 3 : 2, chance)).ToList();
            double rate = sim?.KillsPerHour ?? (active.Count > 0 ? 10 : 5);
            var xp = sim?.XpBySkill ?? new Dictionary<string, double> { [CombatEngine.SlayerEntity] = 1000000 };
            var costs = sim?.UsedPerHour ?? new Dictionary<string, double> { ["food"] = rate * 2 };
            return [new PlanRow(WorldCombat.EnemyPrefix + enemy, enemy, true, 0, xp.GetValueOrDefault(WorldCombat.Hitpoints), rate,
                Empty, costs, Earns: gold > 0 ? new Dictionary<string, double> { [UnitCosts.Gold] = gold } : null)
            {
                Slayer = awards, EnemyId = enemy, FightArea = area, FightProgressPerHour = target.Measure == "damage" ? rate * 10 : rate,
                XpTo = xp.Where(p => p.Key != WorldCombat.Hitpoints && (p.Key != CombatEngine.SlayerEntity || active.Count > 0))
                    .ToDictionary(),
                FightConfig = new CombatConfig("gear", enemy, null, null, null, rate, rate * 10, 0, 0) { OnSlayerTask = active.Count > 0 },
            }];
        }
    }

    private static SlayerGoal Tasks(int count = 1) => new(A, SlayerMeasure.Tasks, 9 + count);
    private static LoopOptions Draws(params SlayerEnemy[] entries) => new()
    {
        Slayer = new SlayerDraws(new Dictionary<string, SlayerPool> { [A] = new(A, 5, entries) }, Samples: Math.Max(1, entries.Length)),
    };

    private static WorldRun Run(WorldSnapshot w, SlayerGoal goal, LoopOptions? o = null, Rates? rates = null) =>
        EventLoop.Run(w, rates ?? new Rates(), goal.Key, goal, new RunnablePolicy(), o);

    [Fact]
    public void Remaining_assignment_credits_other_masters_and_never_charges_for_the_redraw()
    {
        var w = Start(3, 5);
        var run = Run(w, Tasks(), Draws(new SlayerEnemy(Other, "cave"), new SlayerEnemy(Enemy, Area)));
        Assert.True(run.Reached);
        Assert.Equal(0.3, run.Hours, 8);
        Assert.Equal(10, Tasks().Completed(run.End));
        Assert.Equal(3, run.End.SlayerTasks[B].Progress);
        Assert.Equal(6, run.End.Statistics["MelvorBase:SlayerTotalTaskEnemiesKilled"]);
        Assert.Equal(1, run.End.Statistics["MelvorBase:EnemyTasksCompleted|" + Enemy]);
        Assert.Equal(515, SlayerGoal.Balance(run.End));
        Assert.Equal(54, SlayerGoal.Experience(run.End));
        Assert.Equal(994, run.End.Bank["food"].Value);
        Assert.False(run.End.Bank.ContainsKey(CombatEngine.SlayerCoins));
        var s = Assert.Single(run.Merged());
        Assert.Equal(54, s.FightXp![CombatEngine.SlayerEntity]);
        Assert.Equal(3, s.Slayer!.PaidKills);
        Assert.Equal(3, s.Slayer.Progress[A]);
        Assert.Equal(3, s.Slayer.Progress[B]);
        Assert.Equal(15, s.Slayer.Coins);
        var ev = Assert.Single(run.Events.Select(e => e.Event).OfType<SlayerCompleted>());
        Assert.True(ev.AutoSelected);
        Assert.Equal(Other, ev.Next!.EnemyId);
        Assert.Equal(0, ev.Next.Progress);
        Assert.False(ev.Next.Extended);
        Assert.Equal(["blocked"], ev.Next.BlockedEnemies);
        Assert.Equal(10, w.SlayerTasks[A].Progress);
    }

    [Theory]
    [InlineData(true, Area, true)]
    [InlineData(false, Area, false)]
    [InlineData(true, "cave", false)]
    public void Same_enemy_redraw_and_selecting_it_are_distinct(bool auto, string area, bool selects)
    {
        var w = Start(1);
        w = w with { SlayerTasks = w.SlayerTasks.SetItem(A, w.SlayerTasks[A] with { AutoSlayer = auto }) };
        var run = Run(w, Tasks(2), Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Enemy, "cave")), new Rates(area: area));
        Assert.True(run.Reached);
        var events = run.Events.Select(e => e.Event).OfType<SlayerCompleted>().ToList();
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(selects, e.AutoSelected));
        Assert.Equal(2, run.Merged().Count);
        Assert.Equal((1 + events[0].Next!.Length) / 10.0, run.Hours, 8);
    }

    [Fact]
    public void Empty_pool_clears_the_assignment_and_the_last_double_pays_in_full()
    {
        var run = Run(Start(1), Tasks(2), Draws(), new Rates(1));
        Assert.False(run.Reached);
        Assert.Equal(0.1, run.Hours, 8);
        Assert.Null(run.End.SlayerTasks[A].EnemyId);
        Assert.Equal(506, SlayerGoal.Balance(run.End));
        Assert.Equal(20, SlayerGoal.Experience(run.End));
        Assert.Equal(1, run.End.Statistics["MelvorBase:SlayerTotalTaskEnemiesKilled"]);
        var gain = Assert.Single(run.Merged()).Slayer!;
        Assert.Equal(1, gain.PaidKills);
        Assert.Equal(2, gain.Progress[A]);
    }

    [Fact]
    public void Incidental_task_credit_stops_per_master_then_combat_loses_task_bonuses()
    {
        var goal = new WorldGoal.Combat(new CombatTarget("target", 10, "kills", new HashSet<string> { Enemy }, null, null));
        var run = EventLoop.Run(Start(2, 5), new Rates(), WorldCombat.EnemyPrefix + Enemy, goal, new RunnablePolicy());
        Assert.True(run.Reached);
        Assert.Equal(1.5, run.Hours, 8);
        Assert.Equal([2d, 3d, 5d], run.Merged().Select(s => s.Actions));
        Assert.Equal(516, SlayerGoal.Balance(run.End));
        Assert.Equal(60, SlayerGoal.Experience(run.End));
        Assert.Equal(980, run.End.Bank["food"].Value);
        Assert.Null(run.Merged()[2].Slayer);
        Assert.DoesNotContain(CombatEngine.SlayerEntity, run.Merged()[2].FightXp!.Keys);
    }

    [Theory]
    [InlineData(SlayerMeasure.Coins, 506, 2)]
    [InlineData(SlayerMeasure.Coins, 507, 3)]
    [InlineData(SlayerMeasure.Level, 21, 3)]
    public void Stop_at_a_paid_kill_even_when_interrupted(SlayerMeasure measure, double end, int kills)
    {
        var goal = new SlayerGoal(A, measure, end);
        var w = Start(20);
        var partial = Run(w, goal, new LoopOptions { HorizonHours = 0.075 });
        Assert.False(partial.Reached);
        Assert.Equal(500, SlayerGoal.Balance(partial.End));
        Assert.Equal(0, SlayerGoal.Experience(partial.End));
        Assert.Equal(0d, Assert.Single(partial.Stretches).FightProgress);
        var rest = Run(partial.End, goal);
        Assert.True(rest.Reached);
        Assert.Equal(kills / 10.0, partial.Hours + rest.Hours, 8);
        Assert.Equal(500 + 3 * kills, SlayerGoal.Balance(rest.End));
        Assert.Equal(10 * kills, SlayerGoal.Experience(rest.End));
        Assert.Equal((measure == SlayerMeasure.Coins ? 3d : 10d) * kills, Assert.Single(rest.Stretches).FightProgress);
        Assert.Equal(10 + kills, rest.End.SlayerTasks[A].Progress);
        Assert.Empty(rest.End.CombatProgress);
    }

    [Fact]
    public void Independent_double_rolls_are_stable_across_breaks()
    {
        var goal = Tasks();
        var w = Start(20, 20);
        var r = new Rates(0.45);
        var whole = Run(w, goal, rates: r);
        var first = Run(w, goal, new LoopOptions { HorizonHours = 0.57 }, r);
        var rest = Run(first.End, goal, rates: r);
        Assert.True(whole.Reached && rest.Reached);
        Assert.Equal(whole.Hours, first.Hours + rest.Hours, 9);
        Assert.Equal(SlayerGoal.Balance(whole.End), SlayerGoal.Balance(rest.End));
        Assert.Equal(SlayerGoal.Experience(whole.End), SlayerGoal.Experience(rest.End));
        Assert.Equal(whole.End.SlayerTasks[B], rest.End.SlayerTasks[B]);
    }

    [Fact]
    public void First_draw_keeps_duplicate_weight_and_locked_assignments_count_against_the_percentile()
    {
        var w = Start(1);
        var loop = Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Enemy, "cave"), new SlayerEnemy("locked", "volcano", true));
        var opts = new SearchOptions { Loop = loop };
        var f = SlayerForecast.Solve(w, new Rates(), Tasks(2), opts);
        Assert.Equal(2.0 / 3, f.ReachedChance, 8);
        Assert.False(f.Reached);
        Assert.True(double.IsPositiveInfinity(f.Hours));
        Assert.True(f.Example.Reached);
        var half = SlayerForecast.Solve(w, new Rates(), Tasks(2), opts with { Luck = LuckLevel.Optimistic });
        Assert.True(half.Reached);
        Assert.Equal(f.Times, half.Times);
        Assert.Equal(half.Hours, half.Example.Hours, 8);
        var current = SlayerForecast.Solve(w, new Rates(), Tasks(), opts);
        Assert.Single(current.Times);
        Assert.True(current.Reached);
    }

    [Fact]
    public void Draw_uses_inclusive_lengths_resets_extension_and_includes_level_earned_on_the_last_kill()
    {
        var pool = new SlayerPool(A, 5, [new(Enemy, Area)]);
        Assert.Equal((6, 14), pool.Lengths(2, 0.3));
        Assert.Equal((1, 1), pool.Lengths(99, -1.5));
        var seen = new HashSet<int>();
        var next = new HashSet<string>();
        var second = new HashSet<int>();
        var history = new HashSet<(int, int)>();
        for (int i = 0; i < 128; i++)
        {
            var w = Start(1);
            w = w with { Xp = w.Xp.Add(CombatEngine.SlayerEntity, new Flow(ExperienceTable.XpForLevel(2) - 5)) };
            var o = new LoopOptions { Slayer = new SlayerDraws(new Dictionary<string, SlayerPool> { [A] = pool }, i, 128) };
            var run = Run(w, Tasks(2), o);
            var events = run.Events.Select(e => e.Event).OfType<SlayerCompleted>().ToList();
            var first = events[0];
            Assert.Equal(2, first.DrawLevel);
            seen.Add(first.Next!.Length);
            next.Add(first.Next.EnemyId!);
            int finalLevel = ExperienceTable.LevelFromXp(SlayerGoal.Experience(run.End));
            Assert.Equal(finalLevel, events[1].DrawLevel);
            Assert.InRange(events[1].Next!.Length, 5, 5 + 3 * finalLevel);
            second.Add(events[1].Next!.Length);
            history.Add((first.Next.Length, events[1].Next!.Length));
        }
        Assert.Equal(Enumerable.Range(5, 7), seen.Order());
        Assert.Equal([Enemy], next);
        Assert.Contains(14, second); // The next task can also reach level 3.
        Assert.True(history.Count > 35); // Independent redraws, not an arithmetic sequence of lengths.
    }

    [Fact]
    public void Forecast_rolls_at_most_once_per_enemy_setup_and_obeys_cancellation()
    {
        var opts = new SearchOptions { Loop = Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Other, "cave")) };
        var rates = new Rates();
        var f = SlayerForecast.Solve(Start(3), rates, Tasks(8), opts);
        Assert.True(f.Reached);
        Assert.Equal(128, f.Times.Count);
        Assert.Equal(2, rates.Searches);
        Assert.Throws<OperationCanceledException>(() => SlayerForecast.Solve(Start(1), rates, Tasks(2), opts,
            cancel: new CancellationToken(true)));
    }

    private static Observation At(WorldSnapshot w, double hours) =>
        new(w with { Time = DateTime.UnixEpoch.AddHours(hours) }, CombatFight.Entity, WorldCombat.EnemyPrefix + w.SlayerTasks[A].EnemyId)
        { Combat = new CombatActivity(Area, w.SlayerTasks[A].EnemyId, null, false) };

    private static PlanTracker Tracker(SlayerGoal goal) => new(new Rates(), new AnyUpgrades(), goal.Key, goal, new RunnablePolicy(),
        new TrackerOptions { Search = new SearchOptions { Loop = Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Other, "cave")) } });

    [Fact]
    public void Follow_reads_actual_tasks_and_completion_counter_across_rerolls_and_late_same_enemy_redraws()
    {
        var w = Start(1);
        var tracker = Tracker(Tasks(2));
        var first = tracker.Start(At(w, 0));
        Assert.Equal(Enemy, first.Next);
        var reroll = w with
        {
            SlayerTasks = w.SlayerTasks.SetItem(A, w.SlayerTasks[A] with { EnemyId = Other, Length = 21, Progress = 0 }),
            Statistics = w.Statistics.Add("MelvorBase:SlayerMasterTasksRerolled|" + A, 1),
        };
        var changed = tracker.Observe(At(reroll, 5));
        Assert.Equal(Other, changed.Next);
        Assert.True(changed.Replanned);
        Assert.False(tracker.Complete);
        Assert.Equal(21, tracker.Run!.Merged()[0].Actions, 8);
        var same = reroll with
        {
            SlayerTasks = reroll.SlayerTasks.SetItem(A, reroll.SlayerTasks[A] with { Progress = 14 }),
            Statistics = reroll.Statistics.SetItem(SlayerGoal.CompletedKey(A), 10),
        };
        var later = tracker.Observe(At(same, 28));
        Assert.False(tracker.Complete);
        Assert.True(later.Replanned);
        Assert.Equal(0.7, later.PlanHours, 8);
        Assert.Single(tracker.Forecast!.Times);
        var done = same with { Statistics = same.Statistics.SetItem(SlayerGoal.CompletedKey(A), 11) };
        Assert.Equal(0, tracker.Observe(At(done, 29)).PlanHours);
        Assert.True(tracker.Complete);
        Assert.Equal(14, tracker.Run!.End.SlayerTasks[A].Progress);
    }

    [Fact]
    public void Coin_target_follows_the_wallet_after_spending_instead_of_lifetime_gains()
    {
        var w = Start(30);
        var tracker = Tracker(new SlayerGoal(A, SlayerMeasure.Coins, 506));
        Assert.Equal(0.2, tracker.Start(At(w, 0)).PlanHours, 8);
        w = w with
        {
            Currencies = w.Currencies.SetItem(CombatEngine.SlayerCoins, new Flow(494)),
            Statistics = w.Statistics.Add("MelvorBase:SlayerCurrencyGained|" + CombatEngine.SlayerCoins, 900),
        };
        Assert.Equal(0.4, tracker.Observe(At(w, 1)).PlanHours, 8);
        Assert.False(tracker.Complete);
        w = w with { Currencies = w.Currencies.SetItem(CombatEngine.SlayerCoins, new Flow(507)) };
        Assert.Equal(0, tracker.Observe(At(w, 2)).PlanHours);
        Assert.True(tracker.Complete);
        Assert.Equal(507, SlayerGoal.Balance(tracker.Run!.End));
    }

    [GameDataFact]
    public void Simulated_remaining_kills_match_slayer_rewards_other_xp_ammunition_and_duration()
    {
        var data = TestEnv.Data;
        var enemy = data.Get("Enemy", Enemy)!;
        var levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99);
        var gear = new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:OakBow", ["MelvorBase:Ammo"] = "MelvorBase:IronArrows" };
        var mods = new ModifierSet();
        PlayerModifiers.AddEquipment(data, mods, gear.Values.ToHashSet());
        foreach (bool shared in new[] { false, true })
        {
            const int kills = 25;
            var targets = new Dictionary<string, IReadOnlyList<string>> { [Enemy] = shared ? [A, B] : [A] };
            var l = new CombatLoadout(gear, "MelvorBase:Accurate", null, [], null, false, targets);
            var input = new CombatSetupInput(data, levels, l, mods, enemy, null, null,
                SlayerKillsLeft: new Dictionary<string, int> { [A] = kills, [B] = 9 });
            var finite = CombatFight.Summarize(input, kills, 10, 7);
            var steady = CombatFight.Summarize(input with { SlayerKillsLeft = null }, kills, 10, 7);
            Assert.Equal(kills, finite.KillsPerHour * finite.Hours, 7);
            Assert.NotEmpty(finite.UsedPerHour);
            var w = Start(kills, shared ? 9 : 0);
            w = w with { Bank = w.Bank.Add("MelvorBase:IronArrows", new Flow(1000)) };
            var run = Run(w, Tasks(), rates: new Rates(sim: steady));
            Assert.True(run.Reached);
            Assert.Equal(finite.Hours, run.Hours, 8);
            Assert.Equal(finite.DropsPerHour[CombatEngine.SlayerCoins] * finite.Hours, SlayerGoal.Balance(run.End) - 500, 7);
            foreach (var (skill, xp) in finite.XpBySkill) Assert.Equal(xp * finite.Hours, run.End.Xp[skill].Value, 7);
            foreach (var (item, used) in finite.UsedPerHour) Assert.Equal(used * finite.Hours, 1000 - run.End.Bank[item].Value, 7);
        }
    }

    [Fact]
    public void Large_wallet_targets_still_need_the_last_coin()
    {
        var w = Start(1);
        w = w with { Currencies = w.Currencies.SetItem(CombatEngine.SlayerCoins, new Flow(int.MaxValue - 1)) };
        var goal = new SlayerGoal(A, SlayerMeasure.Coins, int.MaxValue);
        var run = Run(w, goal);
        Assert.True(run.Reached);
        Assert.Equal(0.1, run.Hours, 8);
        Assert.Equal(int.MaxValue + 2d, SlayerGoal.Balance(run.End));
        Assert.Equal(3d, Assert.Single(run.Stretches).FightProgress);
        Assert.Equal(10, Tasks().Completed(run.End));
    }

    [Fact]
    public void Current_assignment_without_replacements_still_samples_double_progress()
    {
        var f = SlayerForecast.Solve(Start(2), new Rates(0.5), Tasks(), new SearchOptions());
        Assert.True(f.Reached);
        Assert.Equal(128, f.Times.Count);
        Assert.Equal(0.1, f.Times.First(), 8);
        Assert.Equal(0.2, f.Times.Last(), 8);
        Assert.Equal(f.Hours, f.Example.Hours);
        Assert.Equal(new[] { 2d, 3d }, Enumerable.Range(0, f.Times.Count)
            .Select(i => Run(Start(2), Tasks(), Draws() with { Slayer = Draws().Slayer! with { Sample = i } }, new Rates(0.5)))
            .Select(r => Assert.Single(r.Stretches).FightProgress!.Value).Distinct().Order());
    }

    [Fact]
    public void Guard_stop_is_an_incomplete_forecast_and_does_not_run_another_hundred_samples()
    {
        var progress = new List<string>();
        var opts = new SearchOptions { Loop = Draws(new SlayerEnemy(Enemy, Area)) with { MaxEvents = 4 } };
        var f = SlayerForecast.Solve(Start(1), new Rates(), Tasks(5000), opts, (phase, _, _) => progress.Add(phase));
        Assert.True(f.Incomplete);
        Assert.False(f.Reached);
        Assert.DoesNotContain("confidence", progress);
        Assert.IsType<Stuck>(f.Example.Events[^1].Event);
    }

    [Fact]
    public void Assigned_Guild_damage_counts_the_final_hit_then_stops_even_with_a_cached_loadout()
    {
        var w = Start(2);
        var enemies = new HashSet<string> { Enemy };
        var g = new WorldGoal.Combat(new CombatTarget("guild", 30, "damage", enemies, null, null) { RequiresSlayer = true },
            new GuildTaskCounter("guild", 30));
        var manual = new WorldGoal.Combat(new CombatTarget("manual", 4, "kills", enemies, null, null));
        var pair = new PairedFights(g, manual);
        foreach (var rates in new[] { new Rates(), new Rates(cached: w) })
        {
            var single = EventLoop.Run(w, rates, WorldCombat.TaskPrefix + "guild", g, new RunnablePolicy());
            Assert.False(single.Reached);
            Assert.Equal(20d, Assert.Single(single.Merged()).FightProgress);
            var run = EventLoop.Run(w, rates, WorldCombat.PairPrefix + "pair", pair, new RunnablePolicy());
            Assert.False(run.Reached);
            Assert.Equal(4d, run.End.CombatProgress["manual"]);
            Assert.Equal(20d, run.End.GuildTasks["guild"].Progress);
            Assert.Equal(20d, run.Merged().First().CombatAdvances!["guild"]);
            Assert.False(run.Merged().Last().CombatAdvances!.ContainsKey("guild"));
            Assert.Equal(506, SlayerGoal.Balance(run.End));
        }
    }

    [Fact]
    public void Stocked_shortcut_matches_all_seeds_but_defers_shortages_and_shared_credit_to_the_loop()
    {
        var w = Start(2);
        var goal = Tasks(15);
        var loop = Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Other, "cave"));
        var opts = new SearchOptions { Loop = loop };
        var quick = SlayerForecast.Solve(w, new Rates(gold: 250), goal, opts);
        var full = SlayerForecast.Solve(w, new Rates(gold: 250), goal, opts with { Loop = loop with { HorizonHours = 10000 } });
        Assert.True(quick.Reached);
        Assert.Equal(full.Times.Count, quick.Times.Count);
        foreach (var (a, b) in quick.Times.Zip(full.Times)) Assert.Equal(a, b, 8);
        Assert.Equal(full.Example.End.Hash, quick.Example.End.Hash);
        Assert.Equal(250 * quick.Example.Hours, quick.Example.End.Currencies[UnitCosts.Gold].Value, 7);
        var draws = loop.Slayer! with { Samples = 128 };
        Assert.NotNull(new SlayerStock(w, new Rates(gold: 250), goal, loop).Hours(draws, default));
        Assert.NotNull(new SlayerStock(w, new Rates(), goal, loop).Hours(draws, default));
        Assert.Null(new SlayerStock(w with { Bank = w.Bank.Clear() }, new Rates(), goal, loop).Hours(draws, default));
        Assert.Null(new SlayerStock(Start(2, 1), new Rates(), goal, loop).Hours(draws, default));
    }

    private sealed class CookingRates(bool cache) : IWorldRates
    {
        private readonly Rates _fights = new();
        public int Searches => _fights.Searches;
        public int TechniqueCap(string id) => 1;
        public string? SkillEntity(string key) => key == "cook" ? key : WorldCombat.Entity(key);
        public string? SupplyLevels(WorldSnapshot w) => cache ? "constant" : null;
        public IReadOnlyList<PlanRow> TaskRows(WorldSnapshot w, CombatTarget target) =>
            [.. _fights.TaskRows(w, target).Select(r => r with { Costs = Empty, Eats = new PlanFoodNeed(10, "pie", 1) })];
        public IReadOnlyList<PlanFood> Foods() => [new("stew", 1), new("pie", 1)];
        public IReadOnlyList<PlanRecipe> Recipes(string id, WorldSnapshot w) => id != "stew" ? [] :
            [new("buy", PlanRecipe.Shop, "Buy stew", new Dictionary<string, double> { ["stew"] = 1 },
                new Dictionary<string, double> { ["spice"] = 1 }, new Dictionary<string, double> { ["token"] = 1 }, true, null, null, Empty)];
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key != "cook" ? [] :
            [new("pie", "Bake", true, 0, 0, 20, new Dictionary<string, double> { ["pie"] = 20 }, Empty)];
    }

    [Theory]
    [InlineData(2, 20)]
    [InlineData(20, 2)]
    public void Reprice_food_when_the_shop_runs_out_of_ingredients_or_currency(int spices, int tokens)
    {
        var w = Start(1);
        w = w with { Bank = w.Bank.Add("spice", new Flow(spices)), Currencies = w.Currencies.Add("token", new Flow(tokens)) };
        var loop = Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Other, "cave")) with { Suppliers = ["cook"] };
        var g = Tasks(6);
        var run = EventLoop.Run(w, new CookingRates(true), g.Key, g, new RunnablePolicy(), loop);
        var full = EventLoop.Run(w, new CookingRates(false), g.Key, g, new RunnablePolicy(), loop);
        Assert.True(run.Reached);
        Assert.Equal(full.End.Hash, run.End.Hash);
        Assert.Equal(full.Hours, run.Hours);
        Assert.Equal(spices - 2, run.End.Bank["spice"].Value);
        Assert.Equal(tokens - 2, run.End.Currencies["token"].Value);
        Assert.Equal(2, run.Events.Count(e => e.Event is Converted));
        Assert.Contains(run.Stretches, s => s.Skill == "cook");
        double kills = run.Stretches.Where(s => s.Skill == g.Key).Sum(s => s.Actions);
        Assert.Equal(kills / 10 + (kills - 2) / 20, run.Hours, 8);
    }

    [Fact]
    public void Long_supplied_forecast_keeps_the_same_routes_as_individual_full_runs()
    {
        var w = Start(1);
        var options = new SearchOptions { Loop = Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Other, "cave")) with { Suppliers = ["cook"] } };
        var g = Tasks(45);
        var rates = new CookingRates(true);
        var f = SlayerForecast.Solve(w, rates, g, options);
        var full = SlayerForecast.Solve(w, new CookingRates(false), g, options);
        Assert.True(f.Reached);
        Assert.True(f.Example.Events.Count > 128);
        Assert.Equal(2, rates.Searches);
        Assert.Equal(full.Times, f.Times);
        Assert.Equal(full.Example.End.Hash, f.Example.End.Hash);
        Assert.Equal(full.ExampleIndex, f.ExampleIndex);
    }

    [Fact]
    public void Whole_paid_kills_carry_across_a_partial_fight_and_a_supply_break()
    {
        var w = Start(4);
        w = w with { Bank = w.Bank.SetItem("food", new Flow(3)) };
        var first = Run(w, Tasks());
        Assert.False(first.Reached);
        var step = Assert.Single(first.Merged());
        Assert.Equal(1.5, step.Actions, 8);
        Assert.Equal(1, step.Slayer!.PaidKills);
        Assert.Equal(503, SlayerGoal.Balance(first.End));
        var after = first.End with { Bank = first.End.Bank.SetItem("food", new Flow(100)) };
        var rest = Run(after, Tasks());
        Assert.True(rest.Reached);
        var last = Assert.Single(rest.Merged());
        Assert.Equal(2.5, last.Actions, 8);
        Assert.Equal(3, last.Slayer!.PaidKills);
        Assert.Equal(512, SlayerGoal.Balance(rest.End));
        Assert.Equal(40, SlayerGoal.Experience(rest.End));
    }

    [Fact]
    public void A_masters_doubling_length_and_coin_bonuses_do_not_apply_to_a_shared_master()
    {
        var mods = new ModifierSet();
        var source = new ModifierSource("synthetic", "A");
        const string stat = "MelvorBase:SlayerTasks";
        var ctx = new HashSet<string> { "Master=" + A };
        mods.AddRange([
            new ModifierEntry(source, stat, "TaskDoublingChance", ctx, 1, false, null, null),
            new ModifierEntry(source, stat, "PercentTaskLength", ctx, 0.25, false, null, null),
            new ModifierEntry(source, stat, "FlatRewardCurrency", ctx, 17, false, null, null),
            new ModifierEntry(source, "MelvorBase:Experience", "FlatXPGained", new HashSet<string>(), 3, false, ctx, null),
        ]);
        var a = SlayerReward.For(mods, A, 80);
        var b = SlayerReward.For(mods, B, 80);
        Assert.Equal(1, a.DoubleChance);
        Assert.Equal(0.25, a.LengthModifier);
        Assert.Equal(b.Coins + 17, a.Coins);
        Assert.Equal(17, a.Xp);
        Assert.Equal(14, b.Xp);
        Assert.Equal(0, b.DoubleChance);
        Assert.Equal(0, b.LengthModifier);
    }

    [Fact]
    public void Shared_kill_draws_in_master_order_using_the_level_and_area_at_each_handler()
    {
        var w = Start(1, 1);
        w = w with
        {
            Xp = w.Xp.Add(CombatEngine.SlayerEntity, new Flow(ExperienceTable.XpForLevel(2) - 12)),
            SlayerTasks = w.SlayerTasks.SetItem(B, w.SlayerTasks[B] with { AutoSlayer = true }),
        };
        var pools = new Dictionary<string, SlayerPool>
        {
            [A] = new(A, 5, [new(Enemy, Area)], 10000),
            [B] = new(B, 5, [new(Other, "cave"), new(Enemy, Area)], 0),
        };
        var run = Run(w, new SlayerGoal(B, SlayerMeasure.Tasks, 1), new LoopOptions { Slayer = new(pools, 0, 2) });
        Assert.True(run.Reached);
        var draws = run.Events.Select(e => e.Event).OfType<SlayerCompleted>().ToArray();
        Assert.Equal([B, A], draws.Select(e => e.Master));
        Assert.Equal(1, draws[0].DrawLevel);
        Assert.True(draws[0].AutoSelected);
        Assert.Equal(Other, draws[0].Next!.EnemyId);
        Assert.Equal(2, draws[1].DrawLevel);
        Assert.False(draws[1].AutoSelected);
        Assert.Equal(10, Tasks().Completed(run.End));
        Assert.Equal(1, run.End.Statistics[SlayerGoal.CompletedKey(B)]);
        Assert.Equal(1, Assert.Single(run.Merged()).Slayer!.PaidKills);
        Assert.Equal(18, SlayerGoal.Experience(run.End) - SlayerGoal.Experience(w));
    }

    [GameDataFact]
    public void Master_order_comes_from_the_slayer_configuration_and_draws_respect_blocks()
    {
        var w = Start(2);
        w = w with
        {
            Xp = w.Xp.Add(CombatEngine.SlayerEntity, new Flow(ExperienceTable.XpForLevel(10))),
            SlayerTasks = w.SlayerTasks.SetItem(A, w.SlayerTasks[A] with { BlockedEnemies = ["MelvorBase:BlackSlime"] }),
        };
        var pools = SimView.AssignmentPools(TestEnv.Data, w);
        Assert.Equal(0, pools[B].Priority);
        Assert.Equal(10000, pools[A].Priority);
        Assert.Contains(pools[A].Entries, e => e.Enemy == Enemy);
        Assert.DoesNotContain(pools[A].Entries, e => e.Enemy == "MelvorBase:BlackSlime");
    }

    [Fact]
    public void Guild_progress_only_advances_for_completed_assignments_at_the_requested_master()
    {
        var w = Start(2, 1);
        var work = new GuildWork("guild", "slayer", GuildMeasure.Assignments, 11)
            { Statistic = SlayerGoal.CompletedKey(A), Subject = A };
        var goal = Tasks(2) with { Work = work };
        var tracker = Tracker(goal);
        tracker.Start(At(w, 0));
        Assert.Equal(9, tracker.GuildDone);
        var elsewhere = w with { Statistics = w.Statistics.SetItem(SlayerGoal.CompletedKey(B), 12) };
        tracker.Observe(At(elsewhere, 1));
        Assert.Equal(9, tracker.GuildDone);
        Assert.False(tracker.Complete);
        var later = elsewhere with { Statistics = elsewhere.Statistics.SetItem(SlayerGoal.CompletedKey(A), 10) };
        tracker.Observe(At(later, 3));
        Assert.Equal(10, tracker.GuildDone);
        Assert.False(tracker.Complete);
        later = later with { Statistics = later.Statistics.SetItem(SlayerGoal.CompletedKey(A), 13) };
        Assert.Equal(0, tracker.Observe(At(later, 9)).PlanHours);
        Assert.True(tracker.Complete);
        Assert.Equal(11, tracker.GuildDone);
    }

    [Fact]
    public void Slayer_pet_restarts_the_same_XP_budget_on_a_miss_and_finishes_on_the_unlock()
    {
        var w = Start(30);
        var pet = new SkillPet("pet", CombatEngine.SlayerEntity, 10);
        var work = new GuildWork("guild", "slayer", GuildMeasure.Pet, 1) { Pet = pet };
        var tracker = Tracker(new SlayerGoal(A, SlayerMeasure.Level, work.PetTarget(w, Luck.Default)) { Work = work });
        Assert.Equal(0.2, tracker.Start(At(w, 0)).PlanHours, 8);
        var later = w with { Xp = w.Xp.Add(pet.Entity, new Flow(2000)) };
        Assert.Equal(0.2, tracker.Observe(At(later, 20)).PlanHours, 8);
        Assert.Equal(2019, tracker.AssignmentGoal!.Target);
        Assert.Equal(2020, SlayerGoal.Experience(tracker.Run!.End), 8);
        Assert.Equal(0, tracker.GuildDone);
        Assert.False(tracker.Complete);
        var unlocked = later with { Pets = later.Pets.Add(pet.Id) };
        Assert.Equal(0, tracker.Observe(At(unlocked, 21)).PlanHours);
        Assert.True(tracker.Complete);
        Assert.Equal(1, tracker.GuildDone);
        Assert.Null(tracker.Forecast);
        Assert.Equal(2000, tracker.AssignmentGoal!.Target);
    }

    [Fact]
    public void A_later_limited_sample_keeps_its_full_route_and_never_counts_as_a_miss()
    {
        // The first sample draws a locked enemy. The second keeps fighting into the guard.
        var w = Start(1);
        var goal = Tasks(30);
        var loop = Draws(new SlayerEnemy("locked", Area, true), new SlayerEnemy(Enemy, Area)) with { MaxEvents = 1 };
        var result = SlayerForecast.Solve(w, new Rates(), goal, new SearchOptions { Loop = loop });
        Assert.True(result.Incomplete);
        Assert.Equal(1, result.ExampleIndex);
        Assert.Single(result.Times);
        Assert.False(result.Reached);
        Assert.Equal(Stuck.Limit, Assert.IsType<Stuck>(result.Example.Events[^1].Event).Why);
        var expected = Run(w, goal, loop with { Slayer = loop.Slayer! with { Sample = 1, Samples = 128 } });
        Assert.NotEmpty(expected.Stretches);
        Assert.Equal(expected.End.Hash, result.Example.End.Hash);
        Assert.Equal(expected.Stretches.Select(s => (s.RowId, s.From, s.To)),
            result.Example.Stretches.Select(s => (s.RowId, s.From, s.To)));
    }

    [Fact]
    public void Sampling_without_a_timeline_preserves_each_draw_supply_and_final_state()
    {
        var w = Start(2, 1);
        var goal = new SlayerGoal(A, SlayerMeasure.Level, 2000);
        var loop = Draws(new SlayerEnemy(Enemy, Area), new SlayerEnemy(Other, "cave")) with { Suppliers = ["cook"] };
        for (int seed = 0; seed < 16; ++seed)
        {
            var options = loop with { Slayer = loop.Slayer! with { Sample = seed, Samples = 16 } };
            var expected = EventLoop.Run(w, new CookingRates(true), goal.Key, goal, new RunnablePolicy(), options);
            var runner = new EventLoop.Runner(w, new CookingRates(true), goal.Key, goal, new RunnablePolicy(), options);
            var (hours, limited) = runner.TimeToGoal();
            Assert.True(expected.Reached);
            Assert.Contains(expected.Stretches, s => s.Skill == "cook");
            Assert.False(limited);
            Assert.Equal(expected.Hours, hours);
            Assert.Equal(expected.End.Hash, runner.Result().End.Hash);
            Assert.Empty(runner.Result().Stretches);
        }
    }
}
