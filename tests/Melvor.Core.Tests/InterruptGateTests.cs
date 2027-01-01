// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>
/// The Phase 7 exit gate (EVENT_WORLD_MODEL §6) on the player's own save history (the game's backups, then the live
/// save; read-only): offline progress matches what the game applied on load; a tracked plan replayed over the saves
/// re-plans on deviations, stays put on silent saves, records resolutions and writes a drift log.
/// </summary>
public class InterruptGateTests(ITestOutputHelper output)
{
    private sealed record Env(WorldPlanRates Rates, SaveWatcher Watch, List<string> Keys, SaveLanes Lanes) : IDisposable
    {
        public void Dispose() => Watch.Dispose();
    }

    private static Env Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = TestEnv.Watch();
        var view = new ItemView(lk, watch);
        var enemies = new EnemyView(lk, view);
        var calc = new CalcView(lk, watch);
        view.Calc = calc;
        var combat = new CombatView(lk, enemies, watch);
        var sim = new SimView(lk, watch, combat, enemies) { Calc = calc };
        var planner = new PlannerView(lk, watch, calc, view, sim, new MasteryView(lk, watch, enemies), combat);
        return new Env(new WorldPlanRates(planner, new PlanRequestDto([])), watch, CalcView.SkillKeys.Select(k => k.Key).ToList(),
            new SaveLanes(new WorldFarmRates(lk, calc), new WorldRanchRates(lk, calc)));
    }

    private static IEnumerable<(string File, Observation Obs)> History(Env env)
    {
        foreach (var f in TestEnv.SaveHistory)
        {
            var save = SaveFile.Load(f);
            var w = WorldSnapshot.FromSave(save, TestEnv.Data);
            yield return (Path.GetFileName(f), Observation.Of(save, w, env.Rates, env.Keys));
        }
    }

    // The Mining clock covers every rock. A gain credited to Mining survives spending
    // the ore and switching back to the original rock before the next save.
    private static string? OtherMiningProduct(WorldSnapshot before, WorldSnapshot after, string row)
    {
        static string Product(GameObject rock) => rock.Json.GetProperty("Product").GetProperty("Item").GetString()!;
        var start = TestEnv.Data.Get("MiningRecipe", row)!;
        var possible = new HashSet<string>(StringComparer.Ordinal) { Product(start) };
        if (ActionCtx.Str(start.Json, "BarItem") is { } bar) possible.Add(bar);
        foreach (var drop in start.Json.GetProperty("RandomProductsPerHit").EnumerateArray())
            possible.Add(drop.GetProperty("Item").GetString()!);
        var config = TestEnv.Data.Get(GameData.EntityConfigType, Mining.Entity)!.Json;
        foreach (string list in new[] { "StoneItems", "EssenceItems" })
            foreach (var drop in config.GetProperty(list).EnumerateArray())
                possible.Add(drop.GetProperty("Id").GetString()!);

        foreach (string item in TestEnv.Data.OfType("MiningRecipe").Select(Product).Except(possible, StringComparer.Ordinal))
        {
            string key = Mining.Entity + "ItemGained" + WorldSnapshot.StatisticKeySeparator + item;
            if (after.Statistics.GetValueOrDefault(key) > before.Statistics.GetValueOrDefault(key)) return item;
        }
        return null;
    }

    [GameDataFact]
    public void Mining_gaps_detect_a_switch_even_after_the_gems_are_spent()
    {
        const string emerald = "MelvorBase:UncutEmerald";
        const string gained = "MelvorBase:MiningItemGained|";
        var before = new WorldSnapshot { Statistics = WorldSnapshot.Empty<double>().Add(gained + emerald, 10) };
        var after = before with { Statistics = before.Statistics.SetItem(gained + emerald, 11) };
        Assert.Null(OtherMiningProduct(before, after, "MelvorBase:Emerald"));
        Assert.Equal(emerald, OtherMiningProduct(before, after, "MelvorBase:DenseCoal"));

        after = after with { Statistics = after.Statistics.Add(gained + "MelvorBase:Coal", 100) };
        Assert.Equal("MelvorBase:Coal", OtherMiningProduct(before, after, "MelvorBase:Emerald"));
        Assert.Equal(emerald, OtherMiningProduct(before, after, "MelvorBase:DenseCoal"));
    }

    [GameDataFact]
    public void Mining_gaps_stay_comparable_with_bonus_drops_and_gems_from_other_skills()
    {
        const string gained = "MelvorBase:MiningItemGained|MelvorBase:";
        var before = new WorldSnapshot { Statistics = WorldSnapshot.Empty<double>().Add(gained + "UncutEmerald", 10) };
        var after = before with
        {
            Bank = before.Bank.Add("MelvorBase:UncutEmerald", new Flow(20)),
            Statistics = before.Statistics.Add(gained + "Coal", 100).Add(gained + "Stone", 2)
                .Add(gained + "PureEssence", 3).Add(gained + "RuneEssence", 4)
                .Add("MelvorBase:ThievingItemGained|MelvorBase:UncutEmerald", 20),
        };

        Assert.Null(OtherMiningProduct(before, after, "MelvorBase:DenseCoal"));
        Assert.Null(OtherMiningProduct(before, after, "MelvorBase:Coal"));
    }

    // Trees and bushes share one clock. Only a different primary product credited
    // to Woodcutting proves a switch, even when the player has spent the drops.
    private static string? OtherWoodcuttingProduct(WorldSnapshot before, WorldSnapshot after, string row)
    {
        static string Product(GameObject tree) => tree.Json.GetProperty("Product").GetProperty("Item").GetString()!;
        var start = TestEnv.Data.Get("WoodcuttingRecipe", row)!;
        var possible = new HashSet<string>(StringComparer.Ordinal) { Product(start) };
        foreach (string list in new[] { "RandomProductsPerCut", "RandomProductsPerHit" })
            foreach (var drop in start.Json.GetProperty(list).EnumerateArray())
                possible.Add(drop.GetProperty("Item").GetString()!);
        foreach (string item in TestEnv.Data.OfType("WoodcuttingRecipe").Select(Product).Except(possible, StringComparer.Ordinal))
        {
            string key = Woodcutting.Entity + "ItemGained" + WorldSnapshot.StatisticKeySeparator + item;
            if (after.Statistics.GetValueOrDefault(key) > before.Statistics.GetValueOrDefault(key)) return item;
        }
        return null;
    }

    [GameDataFact]
    public void Woodcutting_gaps_require_evidence_of_a_switch_from_the_skill_itself()
    {
        const string gained = "MelvorBase:WoodcuttingItemGained|MelvorBase:";
        const string tree = "MelvorBase:MagicTree";
        var before = new WorldSnapshot { Statistics = WorldSnapshot.Empty<double>().Add(gained + "Flax", 40) };
        var after = before with
        {
            Bank = before.Bank.Add("MelvorBase:Flax", new Flow(20)),
            Statistics = before.Statistics.Add(gained + "MagicLog", 100).Add(gained + "EagleNest", 1)
                .Add(gained + "MagicTreeSeed", 1).Add("MelvorBase:FarmingItemGained|MelvorBase:Flax", 20),
        };
        Assert.Null(OtherWoodcuttingProduct(before, after, tree));
        after = after with { Bank = before.Bank, Statistics = after.Statistics.SetItem(gained + "Flax", 41) };
        Assert.Equal("MelvorBase:Flax", OtherWoodcuttingProduct(before, after, tree));
        Assert.Equal("MelvorBase:MagicLog", OtherWoodcuttingProduct(before, after, "MelvorBase:FlaxBush"));
    }

    [SaveFact]
    public void Offline_gaps_match_what_the_game_applied_on_load()
    {
        using var env = Setup();
        var saves = History(env).ToList();
        int checkedGaps = 0;
        for (int i = 1; i < saves.Count; i++)
        {
            var (_, a) = saves[i - 1];
            var (file, b) = saves[i];
            if (a is not { Entity: { } e, RowId: { } row } || env.Keys.FirstOrDefault(k => env.Rates.SkillEntity(k) == e) is not { } key) continue;
            var spent = SaveClock.Spent(a.World, b.World, e);
            // ProgressCheck holds the opening action for the whole skill clock.
            if (spent.Total < 1 || spent.Offline < 0.9 * spent.Total) continue;
            string? other = e switch
            {
                Mining.Entity => OtherMiningProduct(a.World, b.World, row),
                Woodcutting.Entity => OtherWoodcuttingProduct(a.World, b.World, row),
                _ => null,
            };
            if (other != null)
            {
                output.WriteLine($"{file}: mixed {key} gap ({spent.Total:F2} h), started on {row} and also gained {other}. No per-action clock.");
                continue;
            }
            var c = ProgressCheck.Of(a.World, b.World, env.Rates, key, row, a.Variant, lanes: env.Lanes, hunt: a.Hunt)!;
            var xp = c.Flows.Single(f => f.Section == "xp");
            // Hunting rolls both the catch count and XP per catch. Retain the one-action minimum.
            if (e is Mining.Entity or Hunting.Entity)
            {
                double share = e == Hunting.Entity ? 0.05 : 0.03;
                xp = xp with { Tolerance = Math.Max(xp.Tolerance, share * Math.Abs(xp.Predicted)) };
            }
            output.WriteLine($"{file}: {key} {row}, {spent.Offline:F2} h offline + {spent.Online:F2} h online: XP predicted {xp.Predicted:F0}, " +
                $"observed {xp.Observed:F0} ({(xp.Observed - xp.Predicted) / xp.Predicted:+0.00%;-0.00%}, ±{xp.Tolerance / Math.Abs(xp.Predicted):0.0%})" +
                string.Concat(c.Flows.Where(f => f.Section != "xp").Select(f => $"\n    {f.Key}: {f.Predicted:F0} vs {f.Observed:F0} {(f.Within ? "ok" : "off")}")));
            Assert.True(xp.Within, $"{file}: {key} XP off the prediction");
            checkedGaps++;
        }
        output.WriteLine($"{checkedGaps} offline gaps checked of {saves.Count - 1} intervals");
    }

    [SaveFact]
    public void Replaying_fights_counts_only_the_kills_earned_since_the_first_save()
    {
        using var env = Setup();
        var saves = History(env).Select(x => x.Obs).ToList();
        var fights = new CombatObservations(TestEnv.Data);
        int intervals = 0;
        for (int i = 0; i + 1 < saves.Count; i++)
        {
            var first = saves[i];
            if (first.Combat is not { Enemy: { } enemy, Dungeon: null, Paused: false } activity) continue;
            int end = i;
            while (end + 1 < saves.Count && saves[end + 1].Combat == activity) end++;
            double baseline = WorldCombat.Kills(first.World, enemy);
            double goal = WorldCombat.Kills(saves[end].World, enemy) - baseline;
            if (goal <= 0 || fights.Rates(first.World, activity) is not { } fight) continue;
            Assert.Equal(WorldCombat.EnemyPrefix + enemy, first.RowId);
            var tracker = new PlanTracker(new ReplayRates(fight.Row), new AnyUpgrades(), first.RowId!,
                new WorldGoal.Actions(goal), new FastestPolicy(), new TrackerOptions
                {
                    Fight = fights.Rates,
                    Search = new SearchOptions { Loop = new LoopOptions { IsFree = _ => true } },
                });
            tracker.Adopt(first, []);
            Assert.Equal(0, tracker.KillsDone);
            for (int j = i + 1; j <= end; j++)
            {
                var s = saves[j];
                var report = tracker.Observe(s);
                double kills = WorldCombat.Kills(s.World, enemy) - baseline;
                Assert.Equal(kills, tracker.KillsDone);
                Assert.Equal(kills >= goal, tracker.Complete);
                if (report.Interrupts.FirstOrDefault(x => x.Key == enemy && x.Predicted is not null) is { } pace)
                {
                    Assert.Equal(WorldCombat.Kills(s.World, enemy) - WorldCombat.Kills(saves[j - 1].World, enemy), pace.Observed);
                    Assert.True(pace.Predicted > 0);
                    intervals++;
                }
                output.WriteLine($"{s.World.Time:u} {enemy} {kills}/{goal}, {report.PlanHours:F3} h left, {tracker.Drift.Count} drift entries");
            }
            Assert.Equal(0, tracker.Run!.Hours);
            i = end;
        }
        output.WriteLine($"{intervals} uninterrupted fight intervals checked");
    }

    // Keep the observed fight as the planned row. Replaying a backup never optimizes with the live save's gear.
    private sealed class ReplayRates(PlanRow row) : IWorldRates
    {
        public string? SkillEntity(string key) => WorldCombat.Entity(key);
        public int TechniqueCap(string id) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => [row];
    }

    [SaveFact]
    public void Replaying_the_save_history_tracks_the_plan()
    {
        using var env = Setup();
        var saves = History(env).ToList();
        // The skill the history trains most often, +5 levels from the first save.
        // (None trained, as in a recording of combat only: Runecrafting, watched while the player does something else.)
        var skill = saves.Where(s => s.Obs is { RowId: not null, Combat: null }).GroupBy(s => s.Obs.Entity!).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key
            ?? "MelvorBase:Runecrafting";
        string key = env.Keys.First(k => env.Rates.SkillEntity(k) == skill);
        var first = saves[0].Obs.World;
        int level = ExperienceTable.LevelFromXp(first.Xp[skill].Value, Melvor.Calc.Planning.Planner.LevelCap);
        var goal = new WorldGoal.Xp(skill, ExperienceTable.XpForLevel(Math.Min(Melvor.Calc.Planning.Planner.LevelCap, level + 5)));
        string log = Path.Combine(Path.GetTempPath(), $"drift-{Guid.NewGuid():N}.jsonl");
        try
        {
            var opts = new TrackerOptions
            {
                DriftLogPath = log,
                Lanes = () => env.Lanes,
                Search = new SearchOptions { Budget = TimeSpan.FromSeconds(1), Loop = new LoopOptions { IsFree = _ => true } },
            };
            var t = new PlanTracker(env.Rates, new ShopUpgrades(TestEnv.Data), key, goal, new FastestPolicy(), opts);
            var start = t.Start(saves[0].Obs);
            output.WriteLine($"{saves[0].File}: {key} to level {level + 5}: next {start.Next}, {start.PlanHours:F1} h");
            string? next = start.Next;
            int deviations = 0, resolutions = 0, silent = 0, changes = 0;
            foreach (var (file, obs) in saves.Skip(1))
            {
                var r = t.Observe(obs);
                var shown = r.Interrupts.Where(i => i.Kind != InterruptKind.Resync).ToList();
                output.WriteLine($"{file} +{r.Hours:F2} h, doing {obs.RowId ?? obs.Entity}: next {r.Next} ({r.PlanHours:F1} h)" +
                    (r.Replanned ? $" — re-planned: {r.Why}" : "") + string.Concat(shown.Select(i => "\n    " + i)));
                bool deviated = r.Has(InterruptKind.Deviation);
                if (obs.Entity != skill) Assert.True(deviated, $"{file}: off-skill without a deviation");
                if (r.Replanned) Assert.True(deviated, $"{file}: re-planned without a deviation");
                // Stable: a save with nothing to show keeps the recommendation.
                if (r.Silent) { Assert.Equal(next, r.Next); silent++; }
                changes += r.Next != next ? 1 : 0;
                deviations += deviated ? 1 : 0;
                resolutions += r.Has(InterruptKind.Resolution) ? 1 : 0;
                next = r.Next;
            }
            int lines = File.Exists(log) ? File.ReadAllLines(log).Length : 0;
            output.WriteLine($"recommendation changed {changes} times over {saves.Count - 1} saves");
            output.WriteLine($"{saves.Count} saves: {deviations} with deviations, {t.Searches} searches, {resolutions} resolutions, {silent} silent, " +
                $"{t.Drift.Count} drift entries" + string.Concat(t.Drift.Select(d => $"\n    {d.To:MM-dd HH:mm} {d.RowId} {d.Key}: {d.Predicted:F0} → {d.Observed:F0} ({d.Relative:+0.0%;-0.0%}), {d.OnlineHours:F2} h online + {d.OfflineHours:F2} h offline")));
            Assert.Equal(t.Drift.Count, lines);
            Assert.True(t.Searches <= 1 + deviations);
        }
        finally { File.Delete(log); }
    }
}
