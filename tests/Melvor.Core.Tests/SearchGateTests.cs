// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>
/// The Phase 6 exit gate (EVENT_WORLD_MODEL §6): on reference goals the searched plan is never slower than today's
/// planner's choices and is faster where a known detour helps; it runs within the Phase 0 budget; no combat search runs
/// inside the tree (skilling rows only; unit hours computed once at the root).
/// </summary>
public class SearchGateTests(ITestOutputHelper output)
{
    private sealed record Env(PlannerView Planner, CalcView Calc, SaveWatcher Watch, PlannerView.PlanContext Ctx, WorldSnapshot World) : IDisposable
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
        return new Env(planner, calc, watch, planner.Context(new PlanRequestDto([])), calc.Live!);
    }

    [SaveFact]
    public void Snapshot_rates_give_the_planners_rows()
    {
        using var env = Setup();
        var request = new PlanRequestDto([]);
        var plan = new WorldPlanRates(env.Planner, request);
        var live = new PlanRatesWorld(env.Ctx.Rates);
        // A world plan funds auto-eat. The legacy Planner uses the selected
        // food only while stocked. Compare every field in both modes.
        var baseline = new PlanRatesWorld(env.Planner.RatesFor(env.World, request));
        var funded = new PlanRatesWorld(env.Planner.Context(request, fundFood: true).Rates);
        foreach (var (key, _) in CalcView.SkillKeys)
        {
            if (key is "farming" or "ranching") continue;
            Assert.Equal(JsonSerializer.Serialize(live.Rows(env.World, key)), JsonSerializer.Serialize(baseline.Rows(env.World, key)));
            Assert.Equal(JsonSerializer.Serialize(funded.Rows(env.World, key)), JsonSerializer.Serialize(plan.Rows(env.World, key)));
        }
    }

    private static SearchOptions Options(Env env, HashSet<string> free) => new()
    {
        UnitHours = TestEnv.Data.OfType("Item").ToDictionary(i => i.Id, i => env.Ctx.Rates.UnitHours(i.Id), StringComparer.Ordinal),
        Loop = new LoopOptions { IsFree = free.Contains, Techniques = TechniqueEvents.GoalOnly },
        Budget = TimeSpan.FromSeconds(3.5),
    };

    [SaveFact]
    public void Never_slower_than_todays_planner_on_every_skill()
    {
        using var env = Setup();
        var free = TestEnv.Data.OfType("Item").Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var rates = new WorldPlanRates(env.Planner, new PlanRequestDto([]));
        var shop = new ShopUpgrades(TestEnv.Data);
        var opts = Options(env, free);
        var clock = Stopwatch.StartNew();
        foreach (var (key, entity) in CalcView.SkillKeys)
        {
            if (key is "farming" or "ranching" or "agility") continue;
            int level = ExperienceTable.LevelFromXp(env.World.Xp.TryGetValue(entity, out var f) ? f.Value : 0, Planner.LevelCap);
            if (level >= Planner.LevelCap) continue;
            var goal = new WorldGoal.Xp(entity, ExperienceTable.XpForLevel(Math.Min(Planner.LevelCap, level + 10)));
            var r = HorizonSearch.Solve(env.World, rates, shop, key, goal, new FastestPolicy(), opts);
            output.WriteLine($"{key,-14} baseline {r.Baseline.Hours,8:F2} h  searched {r.Best.Hours,8:F2} h  saved {r.SavedHours,6:F2} h  " +
                $"{r.Evaluated,3} rollouts, {r.Pruned,3} pruned, {r.Transpositions} merged, depth {r.Depth}, {r.Elapsed.TotalSeconds:F2} s" +
                (r.OutOfTime ? " (budget)" : "") + string.Concat(r.Choices.Select(c => $"\n    at {c.Hours:F2} h: {c.What}, saves {c.SavesHours:F2} h")));
            Assert.True(r.Best.Hours <= r.Baseline.Hours + 1e-9, $"{key}: slower than the baseline");
            Assert.True(r.Elapsed < opts.Budget + TimeSpan.FromSeconds(2), $"{key}: {r.Elapsed.TotalSeconds:F1} s");
        }
        output.WriteLine($"all skills {clock.Elapsed.TotalSeconds:F1} s, {rates.Contexts} rate contexts");
    }

    [SaveFact]
    public void A_known_detour_helps_buying_woodcutting_tools_back()
    {
        using var env = Setup();
        // What-if: the save without its Woodcutting shop tools (axes), with gold to buy them.
        var tools = TestEnv.Data.OfType("ShopPurchase").Where(p => p.Json.TryGetProperty("Subcategory", out var s) && s.GetString() == "MelvorBase:WoodcuttingTools")
            .Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var world = env.World with
        {
            ShopPurchases = env.World.ShopPurchases.RemoveRange(tools),
            Currencies = env.World.Currencies.SetItem("MelvorBase:GoldPieces", new Flow(1e9)),
        };
        var free = TestEnv.Data.OfType("Item").Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var rates = new WorldPlanRates(env.Planner, new PlanRequestDto([]));
        int level = ExperienceTable.LevelFromXp(world.Xp["MelvorBase:Woodcutting"].Value, Planner.LevelCap);
        var goal = new WorldGoal.Xp("MelvorBase:Woodcutting", ExperienceTable.XpForLevel(Math.Min(Planner.LevelCap, level + 10)));
        var r = HorizonSearch.Solve(world, rates, new ShopUpgrades(TestEnv.Data), "woodcutting", goal, new FastestPolicy(), Options(env, free));
        output.WriteLine($"woodcutting without axes: baseline {r.Baseline.Hours:F2} h, searched {r.Best.Hours:F2} h ({r.Elapsed.TotalSeconds:F2} s)" +
            string.Concat(r.Choices.Select(c => $"\n    at {c.Hours:F2} h: {c.What}, saves {c.SavesHours:F2} h")));
        Assert.True(r.Best.Hours < r.Baseline.Hours * 0.98, "no faster with the axes on offer");
        Assert.Contains(r.Choices, c => c.Step is SearchStep.Buy b && tools.Contains(b.Upgrade.Id));
    }

    [SaveFact]
    public void Advance_mode_on_the_live_save()
    {
        using var env = Setup();
        var free = TestEnv.Data.OfType("Item").Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var rates = new WorldPlanRates(env.Planner, new PlanRequestDto([]));
        var keys = CalcView.SkillKeys.Select(k => k.Key).Where(k => k is not ("farming" or "ranching" or "agility")).ToList();
        var opts = Options(env, free) with { Budget = TimeSpan.FromSeconds(1) };
        var clock = Stopwatch.StartNew();
        var r = AdvanceSearch.Solve(env.World, rates, new ShopUpgrades(TestEnv.Data), keys, 4, new FastestPolicy(), opts);
        output.WriteLine($"{r.Goals.Count} reference goals; {clock.Elapsed.TotalSeconds:F1} s");
        foreach (var p in r.Skills.OrderByDescending(p => p.Saved))
        {
            output.WriteLine($"{p.SkillKey,-14} 4 h saves {p.Saved,7:F2} h (default {p.BaselineSaved,7:F2} h)" +
                string.Concat(p.Search.Choices.Select(c => $"\n    at {c.Hours:F2} h: {c.What}, +{c.SavesHours:F2} h")));
            Assert.True(p.Saved >= p.BaselineSaved - 1e-9, $"{p.SkillKey}: worse than its default");
        }
        Assert.NotNull(r.Best);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60));
    }
}
