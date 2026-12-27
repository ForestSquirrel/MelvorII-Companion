// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

/// <summary>The horizon search (EVENT_WORLD_MODEL Phase 6) on hand-made rates and upgrades.</summary>
public class HorizonSearchTests
{
    private const string Skill = "S:Skill";

    /// <summary>
    /// One row, 100 XP an hour, times <c>multiplier</c> for each upgrade bought; a second row "slow" at 60 XP an hour.
    /// </summary>
    private sealed class Rates(IReadOnlyDictionary<string, double> multiplier) : IWorldRates
    {
        public int Calls;
        public string? SkillEntity(string skillKey) => skillKey == "skill" ? Skill : null;
        public int TechniqueCap(string techniqueId) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
        {
            Calls++;
            double m = 1;
            foreach (var (id, n) in world.ShopPurchases) if (n > 0) m *= multiplier.GetValueOrDefault(id, 1);
            var none = new Dictionary<string, double>();
            return [new("chop", "Chop", true, 1, 100 * m, 10, none, none), new("slow", "Slow", true, 1, 60, 10, none, none)];
        }
    }

    /// <summary>Upgrades on offer from a level, each costing gems.</summary>
    private sealed class Shop(params (string Id, int Level, double Gems)[] list) : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
        {
            int level = ExperienceTable.LevelFromXp(world.Xp.TryGetValue(Skill, out var f) ? f.Value : 0);
            return list.Where(u => level >= u.Level && world.ShopPurchases.GetValueOrDefault(u.Id) == 0)
                .Select(u => new Upgrade(u.Id, u.Id, new Dictionary<string, double> { ["gem"] = u.Gems }, new Dictionary<string, double>())).ToList();
        }
    }

    private static readonly WorldSnapshot Start = new()
    {
        Time = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
        Xp = WorldSnapshot.Empty<Flow>().Add(Skill, new Flow(0)),
    };

    private static SearchOptions Opts(double gemHours = 0.1) => new() { UnitHours = new Dictionary<string, double?> { ["gem"] = gemHours } };

    private static readonly WorldGoal Goal = new WorldGoal.Xp(Skill, 2_000); // 20 h at 100 XP/h

    [Fact]
    public void A_worthwhile_upgrade_is_bought_first_and_explained()
    {
        var r = HorizonSearch.Solve(Start, new Rates(new Dictionary<string, double> { ["axe"] = 2 }), new Shop(("axe", 1, 10)), "skill", Goal,
            new FastestPolicy(), Opts());
        Assert.Equal(20, r.Baseline.Hours, 9);
        // 1 h getting 10 gems, then 10 h at 200 XP/h.
        Assert.Equal(11, r.Best.Hours, 9);
        var c = Assert.Single(r.Choices);
        Assert.IsType<SearchStep.Buy>(c.Step);
        Assert.Equal(0, c.Hours, 9);
        Assert.Equal(9, c.SavesHours, 9);
        Assert.Contains(r.Best.Events, e => e.Event is ActionTaken { Id: "axe" });
        Assert.Contains(r.Best.Stretches, s => !s.Running && s.Hours > 0.99);
    }

    [Fact]
    public void The_first_move_table_can_improve_a_budget_limited_search()
    {
        var rates = new Rates(new Dictionary<string, double> { ["axe"] = 2 });
        var shop = new Shop(("axe", 1, 10));
        var options = Opts() with { MaxDepth = 0 };
        var initial = HorizonSearch.Solve(Start, rates, shop, "skill", Goal, new FastestPolicy(), options);
        var alternatives = HorizonSearch.Alternatives(Start, rates, shop, "skill", Goal, new FastestPolicy(), options);
        var result = HorizonSearch.IncludeAlternatives(initial, alternatives);
        Assert.Equal(11, result.Best.Hours, 9);
        Assert.Equal(9, Assert.Single(result.Choices).SavesHours, 9);
        var stocked = Start with { Bank = Start.Bank.Add("gem", new Flow(10)) };
        Assert.Equal(10, HorizonSearch.Evaluate(stocked, rates, shop, "skill", Goal, new FastestPolicy(), result.Steps).Run.Hours, 9);
    }

    [Fact]
    public void Never_slower_than_the_baseline()
    {
        // A useless upgrade (no rate change), and a dear one: neither is taken; the plan is the baseline's.
        var r = HorizonSearch.Solve(Start, new Rates(new Dictionary<string, double> { ["dear"] = 1.1 }), new Shop(("useless", 1, 1), ("dear", 1, 1000)),
            "skill", Goal, new FastestPolicy(), Opts());
        Assert.Equal(r.Baseline.Hours, r.Best.Hours);
        Assert.Empty(r.Choices);
        Assert.True(r.Pruned >= 2);
    }

    [Fact]
    public void An_upgrade_that_opens_at_a_level_is_bought_when_it_opens()
    {
        // The axe opens at level 10 (XP 1,154 at hour 11.5): bought then, the rest at double speed.
        var r = HorizonSearch.Solve(Start, new Rates(new Dictionary<string, double> { ["axe"] = 2 }), new Shop(("axe", 10, 1)), "skill", Goal,
            new FastestPolicy(), Opts());
        double at = ExperienceTable.XpForLevel(10) / 100;
        var c = Assert.Single(r.Choices);
        Assert.Equal(at, c.Hours, 6);
        Assert.Equal(at + 0.1 + (2_000 - ExperienceTable.XpForLevel(10)) / 200, r.Best.Hours, 6);
    }

    [Fact]
    public void Two_upgrades_are_bought_once_each_in_one_order()
    {
        var r = HorizonSearch.Solve(Start, new Rates(new Dictionary<string, double> { ["a"] = 1.5, ["b"] = 1.5 }), new Shop(("a", 1, 5), ("b", 1, 5)),
            "skill", Goal, new FastestPolicy(), Opts());
        Assert.Equal(2, r.Choices.Count);
        Assert.Equal(["a", "b"], r.Choices.Select(c => ((SearchStep.Buy)c.Step).Upgrade.Id));
        Assert.Equal(1 + 2_000 / 225.0, r.Best.Hours, 6);
    }

    /// <summary>"head" opens "axe" (ids out of order on purpose); only "axe" speeds the row.</summary>
    private sealed class ChainShop : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
        {
            var list = new List<Upgrade>();
            Upgrade U(string id) => new(id, id, new Dictionary<string, double> { ["gem"] = 5 }, new Dictionary<string, double>());
            if (world.ShopPurchases.GetValueOrDefault("head") == 0) list.Add(U("head"));
            else if (world.ShopPurchases.GetValueOrDefault("axe") == 0) list.Add(U("axe"));
            return list;
        }
    }

    [Fact]
    public void An_enabler_worth_nothing_alone_is_bought_for_what_it_opens()
    {
        var r = HorizonSearch.Solve(Start, new Rates(new Dictionary<string, double> { ["axe"] = 2 }), new ChainShop(), "skill", Goal,
            new FastestPolicy(), Opts());
        // 0.5 h each for the gems, then 10 h at 200 XP/h.
        Assert.Equal(["head", "axe"], r.Choices.Where(c => c.Step is SearchStep.Buy).Select(c => ((SearchStep.Buy)c.Step).Upgrade.Id));
        Assert.Equal(11, r.Best.Hours, 6);
        // Without the enabler the tool cannot be bought (20 h); without the tool the enabler is a wasted half hour (20.5 h).
        Assert.Equal([9, 9.5], r.Choices.Where(c => c.Step is SearchStep.Buy).Select(c => Math.Round(c.SavesHours, 6)));
    }

    [Fact]
    public void A_passed_purchase_not_made_yet_is_still_ahead()
    {
        var u = new Upgrade("axe", "axe", new Dictionary<string, double>(), new Dictionary<string, double>());
        IReadOnlyList<SearchStep> steps = [new SearchStep.Buy(u, 0.2), new SearchStep.Run("oak", null, "Oak"), new SearchStep.Run("yew", null, "Yew")];
        double[] points = [0, 0.2, 5];
        Assert.Equal([SearchStep.Same, steps[1], steps[2]], HorizonSearch.Remaining(steps, points, 0.1));
        Assert.Equal([steps[0], SearchStep.Same, steps[1], steps[2]], HorizonSearch.Remaining(steps, points, 0.1, _ => true));
        Assert.Equal([steps[0], steps[1], steps[2]], HorizonSearch.Remaining(steps, points, 1, _ => true));
    }

    /// <summary>"chop" (100 XP/h) burns 1 ore an hour and the bank has 5; "slow" (60 XP/h) needs nothing.</summary>
    private sealed class OreRates : IWorldRates
    {
        public string? SkillEntity(string skillKey) => skillKey == "skill" ? Skill : null;
        public int TechniqueCap(string techniqueId) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot world, string skillKey)
        {
            var none = new Dictionary<string, double>();
            return [new("chop", "Chop", true, 1, 100, 10, none, new Dictionary<string, double> { ["ore"] = 1 }), new("slow", "Slow", true, 1, 60, 10, none, none)];
        }
    }

    [Fact]
    public void Another_activity_where_the_default_stalls()
    {
        var start = Start with { Bank = WorldSnapshot.Empty<Flow>().Add("ore", new Flow(5)) };
        var r = HorizonSearch.Solve(start, new OreRates(), new Shop(), "skill", Goal, new FastestPolicy(), Opts());
        // Chop 5 h (500 XP), then the rest at 60 XP/h; the default either stalls or does the same.
        Assert.True(r.Best.Reached);
        Assert.Equal(5 + 1_500 / 60.0, r.Best.Hours, 6);
        Assert.True(r.Best.Hours <= r.Baseline.Hours || !r.Baseline.Reached);
        // The chosen activity holds: after the switch every stretch is "slow".
        Assert.All(r.Best.Stretches.Where(x => x.From >= 5 - 1e-9 && x.Running), x => Assert.Equal("slow", x.RowId));
    }
}

/// <summary>Effective level, advance mode and goal mode at a luck level (EVENT_WORLD_MODEL Phase 6).</summary>
public class AdvanceSearchTests
{
    [Fact]
    public void Effective_level_is_exact_at_whole_levels_and_inverts()
    {
        for (int l = 1; l <= Planner.LevelCap; l++)
            Assert.Equal(l, EffectiveLevel.Of(ExperienceTable.XpForLevel(l)), 9);
        for (double x = 1; x < Planner.LevelCap; x += 0.37)
            Assert.Equal(x, EffectiveLevel.Of(EffectiveLevel.Xp(x)), 9);
    }

    [Fact]
    public void Effective_level_closed_form_is_within_a_tenth_of_a_level()
    {
        // §4.8: ℓ ≈ 7·log₂(xp / 720.5 + 2^(1/7)).
        double worst = 0;
        for (double l = 1; l < 99; l += 0.05)
        {
            double xp = EffectiveLevel.Xp(l);
            worst = Math.Max(worst, Math.Abs(7 * Math.Log2(xp / 720.5 + Math.Pow(2, 1 / 7.0)) - l));
        }
        Assert.True(worst < 0.1, $"worst {worst:F3} levels");
    }

    [Fact]
    public void Generated_goals_stop_at_the_game_cap_and_explicit_goals_still_credit_virtual_xp()
    {
        var world = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>()
                .Add("S:A", new Flow(EffectiveLevel.Xp(96.5)))
                .Add("S:B", new Flow(EffectiveLevel.Xp(104))),
        };
        var rates = new TwoSkills();
        var goal = Assert.Single(AdvanceSearch.Goals(world, rates, ["a", "b"]));
        Assert.Equal("S:A", goal.Entity);
        Assert.Equal(ExperienceTable.XpForLevel(99), goal.Xp);
        var custom = new ReferenceGoal("b", "S:B", EffectiveLevel.Xp(105));
        Assert.Equal((custom.Xp - EffectiveLevel.Xp(104)) / 1000, AdvanceSearch.Estimate(world, rates, custom), 8);
    }

    /// <summary>Two skills, each 100 XP/h; skill B's "big" row (1,000 XP/h) opens at level 10.</summary>
    private sealed class TwoSkills : IWorldRates
    {
        public string? SkillEntity(string k) => k switch { "a" => "S:A", "b" => "S:B", _ => null };
        public string? SkillKey(string e) => e switch { "S:A" => "a", "S:B" => "b", _ => null };
        public int TechniqueCap(string t) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var none = new Dictionary<string, double>();
            int level = ExperienceTable.LevelFromXp(w.Xp.TryGetValue(SkillEntity(key)!, out var f) ? f.Value : 0);
            var rows = new List<PlanRow> { new("plain", "Plain", true, 1, 100, 10, none, none) };
            if (key == "b") rows.Add(new("big", "Big", level >= 10, 10, 1000, 10, none, none));
            return rows;
        }
    }

    private sealed class NoShop : IUpgradeSource
    {
        public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity) => [];
    }

    [Fact]
    public void Advance_mode_trains_the_skill_whose_next_unlock_saves_most()
    {
        var start = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add("S:A", new Flow(ExperienceTable.XpForLevel(9))).Add("S:B", new Flow(ExperienceTable.XpForLevel(9))),
        };
        var rates = new TwoSkills();
        var r = AdvanceSearch.Solve(start, rates, new NoShop(), ["a", "b"], 3, new FastestPolicy());
        Assert.Equal(2, r.Goals.Count);
        var a = r.Skills.Single(p => p.SkillKey == "a");
        Assert.Equal(3, a.Saved, 6);
        Assert.Equal("b", r.Best!.SkillKey);
        Assert.True(r.Best.Saved > a.Saved);
    }

    /// <summary>"risky" (more XP, 1.2 gems/h) dies about 2 h into a gap; "safe" (1 gem/h) never does.</summary>
    private sealed class GemRates : IWorldRates
    {
        public string? SkillEntity(string k) => k == "skill" ? "S:Skill" : null;
        public int TechniqueCap(string t) => 10;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            var none = new Dictionary<string, double>();
            return [new("risky", "Risky", true, 1, 200, 10, new Dictionary<string, double> { ["gem"] = 1.2 }, none),
                    new("safe", "Safe", true, 1, 100, 10, new Dictionary<string, double> { ["gem"] = 1 }, none)];
        }
    }

    private sealed class RiskyOdds : IWorldOdds
    {
        public ActivityOdds Odds(WorldSnapshot world, string skillKey, PlanRow row) =>
            row.RowId == "risky" ? new ActivityOdds(new Dictionary<string, double>(), 0.5, DeathTime: new TimeDist(2, 0.25)) : ActivityOdds.None;
    }

    [Fact]
    public void At_a_luck_level_a_plan_that_dies_in_the_gap_loses()
    {
        var start = new WorldSnapshot { Xp = WorldSnapshot.Empty<Flow>().Add("S:Skill", new Flow(0)) };
        var goal = new WorldGoal.Made("gem", 10);
        var loop = new LoopOptions { Away = [new AwayPeriod(0, 20)] };
        var plain = HorizonSearch.Solve(start, new GemRates(), new NoShop(), "skill", goal, new FastestPolicy(), new SearchOptions { Loop = loop });
        // Without odds, risky is fastest (its expected gems come sooner) and the default already picks it.
        Assert.Equal(10 / 1.2, plain.Best.Hours, 6);
        var lucky = HorizonSearch.Solve(start, new GemRates(), new NoShop(), "skill", goal, new FastestPolicy(),
            new SearchOptions { Loop = loop, Odds = new RiskyOdds() });
        Assert.Contains(lucky.Steps, s => s is SearchStep.Run { RowId: "safe" });
        Assert.True(lucky.BestScore < lucky.BaselineScore, $"{lucky.BestScore} vs {lucky.BaselineScore}");
    }
}
