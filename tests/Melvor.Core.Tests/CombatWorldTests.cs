// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Calc.World;

namespace Melvor.Core.Tests;

/// <summary>
/// Combat skills in the world model: a fight row gives XP to every skill it trains, eats food the loop picks (the bank's,
/// else one it cooks), and inputs come from recipes (paid from the bank and currencies) before gathering.
/// </summary>
public class CombatWorldTests
{
    private const string A = "MelvorBase:Attack", H = "MelvorBase:Hitpoints", C = "E:Cooking", Hu = "E:Hunting", Gp = "GP";
    private static readonly Dictionary<string, double> None = new();

    /// <summary>
    /// Attack: "fight" gives 1,000 Attack XP/h and 300 Hitpoints XP/h, eats 100 HP/h and uses 10 arrows/h.
    /// Cooking: "fish" makes 50 fish/h (worth 10 HP each). Hunting: "fang" makes 2 fangs/h.
    /// Recipes: 1 fang → 100 arrows (an upgrade); 10 GP → 1 arrow (the shop).
    /// </summary>
    private sealed class Rates(bool shop = true, bool upgrade = true) : IWorldRates
    {
        public string? SkillEntity(string k) => k switch { "attack" => A, "cooking" => C, "hunting" => Hu, _ => null };
        public string? SkillKey(string e) => e switch { A => "attack", C => "cooking", Hu => "hunting", _ => null };
        public int TechniqueCap(string techniqueId) => 10;
        public IReadOnlyList<PlanFood> Foods() => [new("fish", 10), new("shark", 20)];

        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k) => k switch
        {
            "attack" =>
            [
                new("fight:" + A, "Treant", true, 0, 1000, 0, None, new Dictionary<string, double> { ["arrow"] = 10 })
                {
                    XpTo = new Dictionary<string, double> { [H] = 300 },
                    Eats = new PlanFoodNeed(100, "shark", 20),
                },
            ],
            "cooking" => [new("fish", "Fish", true, 1, 40, 50, new Dictionary<string, double> { ["fish"] = 50 }, None)],
            "hunting" => [new("fang", "Fang", true, 1, 40, 2, new Dictionary<string, double> { ["fang"] = 2 }, None)],
            _ => [],
        };

        public IReadOnlyList<PlanRecipe> Recipes(string itemId, WorldSnapshot world) => itemId != "arrow" ? [] :
        [
            .. upgrade ? new[] { new PlanRecipe("upgrade:arrow", PlanRecipe.Upgrade, "Arrow", new Dictionary<string, double> { ["arrow"] = 100 },
                new Dictionary<string, double> { ["fang"] = 1 }, None, true, null, null, None) } : [],
            .. shop ? new[] { new PlanRecipe("shop:arrow", PlanRecipe.Shop, "Arrow", new Dictionary<string, double> { ["arrow"] = 1 }, None,
                new Dictionary<string, double> { [Gp] = 10 }, true, null, null, None) } : [],
        ];
    }

    private static WorldSnapshot Start(Dictionary<string, double> bank, double gp = 0) => new()
    {
        Time = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
        Bank = bank.ToImmutableSortedDictionary(kv => kv.Key, kv => new Flow(kv.Value), StringComparer.Ordinal),
        Currencies = (gp > 0 ? new Dictionary<string, double> { [Gp] = gp } : new Dictionary<string, double>())
            .ToImmutableSortedDictionary(kv => kv.Key, kv => new Flow(kv.Value), StringComparer.Ordinal),
    };

    private static LoopOptions Opts(params string[] suppliers) => new() { Suppliers = suppliers };

    [Fact]
    public void A_fight_trains_every_skill_it_gives_xp_to_and_eats_the_bank_food_with_most_hp()
    {
        // 2,000 Attack XP: 2 h, with 600 Hitpoints XP on the way. 200 HP eaten: 10 sharks (30 sharks hold 600 HP, 40 fish 400).
        var run = EventLoop.Run(Start(new() { ["arrow"] = 100, ["shark"] = 30, ["fish"] = 40 }), new Rates(), "attack",
            new WorldGoal.Xp(A, 2000), new RunnablePolicy(), Opts());
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 6);
        Assert.Equal(600, run.End.Xp[H].Value, 6);
        Assert.Equal(20, run.End.Bank["shark"].Value, 6);
        Assert.Equal(40, run.End.Bank["fish"].Value, 6);
    }

    [Fact]
    public void When_the_food_runs_out_the_fight_eats_the_next_food()
    {
        // 3 h, 300 HP: the 10 sharks (200 HP, the most) for 2 h, then 10 of the 15 fish.
        var run = EventLoop.Run(Start(new() { ["arrow"] = 100, ["shark"] = 10, ["fish"] = 15 }), new Rates(), "attack",
            new WorldGoal.Xp(A, 3000), new RunnablePolicy(), Opts());
        Assert.True(run.Reached);
        Assert.Equal(3, run.Hours, 6);
        Assert.Equal(0, run.End.Bank["shark"].Value, 6);
        Assert.Equal(5, run.End.Bank["fish"].Value, 6);
        Assert.Contains(run.Events, e => e.Event is InputRunsOut { Item: "shark" } && Math.Abs(e.Hours - 2) < 1e-9);
    }

    [Fact]
    public void Without_food_the_plan_cooks_it_first()
    {
        // 200 HP: 20 fish, 0.4 h of cooking, then 2 h of fighting.
        var run = EventLoop.Run(Start(new() { ["arrow"] = 100 }), new Rates(), "attack", new WorldGoal.Xp(A, 2000), new RunnablePolicy(), Opts("cooking"));
        Assert.True(run.Reached);
        Assert.Equal(2.4, run.Hours, 6);
        Assert.Equal(["cooking/fish", "attack/fight:" + A], run.Merged().Where(s => s.Running).Select(s => s.Skill + "/" + s.RowId));
    }

    [Fact]
    public void Missing_arrows_come_from_an_upgrade_the_bank_pays_for_at_no_time()
    {
        var run = EventLoop.Run(Start(new() { ["fang"] = 1, ["shark"] = 100 }), new Rates(), "attack", new WorldGoal.Xp(A, 2000),
            new RunnablePolicy(), Opts("cooking", "hunting"));
        Assert.True(run.Reached);
        Assert.Equal(2, run.Hours, 6);
        var got = Assert.Single(run.Events.Select(e => e.Event).OfType<Converted>());
        Assert.Same(got, run.InitialAction());
        Assert.Equal(("upgrade:arrow", 1.0), (got.Id, got.Uses));
        Assert.Equal(80, run.End.Bank["arrow"].Value, 6);
    }

    [Fact]
    public void Show_the_mid_fight_ammo_recipe_before_the_kills_that_need_it()
    {
        var start = Start(new() { ["arrow"] = 10, ["fang"] = 1, ["shark"] = 100 });
        var run = EventLoop.Run(start, new Rates(), "attack", new WorldGoal.Xp(A, 2000),
            new RunnablePolicy(), Opts("cooking", "hunting"));
        Assert.True(run.Reached);
        Assert.Null(run.InitialAction());
        var refill = Assert.Single(run.Events, e => e.Event is Converted);
        Assert.Equal(1, refill.Hours, 6);
        var parts = run.Merged();
        Assert.Equal(2, parts.Count);
        Assert.Equal(parts[0].RowId, parts[1].RowId);
        Assert.Equal(refill.Hours, parts[0].To);
        Assert.Equal(refill.Hours, parts[1].From);
        Assert.Equal(2, parts[1].To, 6);
        Assert.All(parts, p => Assert.Equal(10, p.Costs["arrow"], 6));
    }

    [Fact]
    public void A_shop_recipe_is_bought_only_with_the_currency_there_is()
    {
        // No upgrade; 100 GP buys 10 arrows (1 h of fighting); then nothing gets arrows.
        var run = EventLoop.Run(Start(new() { ["shark"] = 100 }, gp: 100), new Rates(upgrade: false), "attack", new WorldGoal.Xp(A, 2000),
            new RunnablePolicy(), Opts("cooking"));
        Assert.False(run.Reached);
        Assert.Equal(1, run.Hours, 6);
        Assert.Equal(0, run.End.Currencies[Gp].Value, 6);
    }

    [Fact]
    public void A_recipe_input_is_gathered_first_then_upgraded()
    {
        // No fangs, no GP: 1 fang (0.5 h of hunting) upgrades to 100 arrows, enough for 2 h of fighting.
        var run = EventLoop.Run(Start(new() { ["shark"] = 100 }), new Rates(shop: false), "attack", new WorldGoal.Xp(A, 2000),
            new RunnablePolicy(), Opts("cooking", "hunting"));
        Assert.True(run.Reached);
        Assert.Equal(2.5, run.Hours, 6);
        Assert.Equal(["hunting/fang", "attack/fight:" + A], run.Merged().Where(s => s.Running).Select(s => s.Skill + "/" + s.RowId));
        Assert.Contains(run.Events, e => e.Event is Converted { Id: "upgrade:arrow" });
    }

    [Fact]
    public void Combat_skills_have_keys_in_the_world_model()
    {
        Assert.Equal("MelvorBase:Ranged", WorldCombat.Entity("ranged"));
        Assert.Equal("slayer", WorldCombat.Key("MelvorBase:Slayer"));
        Assert.Null(WorldCombat.Entity("woodcutting"));
    }

    [Fact]
    public void A_kill_goal_counts_the_fights_kills_only()
    {
        // A fight of 50 kills/h short of food: cooking (50 actions/h) for 0.4 h does not count; 100 kills: 2 h of fighting.
        var rates = new KillRates();
        var run = EventLoop.Run(Start(new() { ["arrow"] = 1000 }), rates, "enemy:E:Golbin", new WorldGoal.Actions(100), new RunnablePolicy(), Opts("cooking"));
        Assert.True(run.Reached);
        Assert.Equal(2.4, run.Hours, 6);
    }

    private sealed class KillRates : IWorldRates
    {
        private readonly Rates _inner = new();
        public string? SkillEntity(string k) => k.StartsWith(WorldCombat.EnemyPrefix, StringComparison.Ordinal) ? H : _inner.SkillEntity(k);
        public string? SkillKey(string e) => _inner.SkillKey(e);
        public int TechniqueCap(string techniqueId) => 10;
        public IReadOnlyList<PlanFood> Foods() => _inner.Foods();
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string k) => k.StartsWith(WorldCombat.EnemyPrefix, StringComparison.Ordinal)
            ?
            [
                new(k, "Golbin", true, 0, 500, 50, None, new Dictionary<string, double> { ["arrow"] = 10 })
                {
                    Eats = new PlanFoodNeed(100, "shark", 20),
                },
            ]
            : _inner.Rows(w, k);
    }
}
