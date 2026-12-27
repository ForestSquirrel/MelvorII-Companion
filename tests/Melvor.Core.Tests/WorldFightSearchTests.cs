// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class WorldFightSearchTests
{
    private static CombatEnemyRowDto Row(string id, int kills, int damage, int evades, int hits, int hp = 100) =>
        new(id, id, null, null, 1, hp, new Dictionary<string, double?> { ["kills"] = kills }, null, [], [], [], true, [], [], [])
        {
            Measures = new FightMeasures(damage, evades, new CombatHitRates(new Dictionary<int, long> { [20] = 1000, [90] = hits }, 1)),
        };

    [Fact]
    public void Wider_search_preserves_the_Planner_choices_and_adds_enemies_by_measured_yield()
    {
        var rows = new[]
        {
            Row("A", 30, 3000, 0, 0), Row("B", 29, 2900, 0, 0), Row("C", 28, 2800, 1, 0),
            Row("D", 27, 2700, 6, 3), Row("E", 25, 4900, 7, 1), Row("F", 22, 2200, 80, 14),
            Row("G", 15, 1500, 110, 0), Row("small", 2, 20, 2, 35, 40),
        };
        IEnumerable<string> Ids(string? measure) => WorldFightSearch.Enemies(rows, measure == "damage", measure == "hits" ? 90 : null, measure)
            .Select(e => e.Id);
        Assert.Equal(["A", "B", "C"], Ids(null));
        Assert.Equal(["A", "B", "C", "D"], Ids("kills"));
        Assert.Equal(["A", "B", "C", "E"], Ids("damage"));
        Assert.Equal(["A", "B", "C", "F"], Ids("hits"));
        Assert.Equal(["A", "B", "C", "G", "F"], Ids("evades"));
        Assert.Empty(WorldFightSearch.Enemies(rows, false, 101, "hits"));
        Assert.Single(WorldFightSearch.Enemies([rows[0]], false, null, "evades"));
    }

    private static OptimizerCandidate Candidate(double kills, double damage, double evades, double hits, double deaths = 0)
    {
        var empty = new Dictionary<string, double>();
        var rate = new RunSummary(kills, 0, 0, empty, 0, 0, deaths, 0, empty, empty, empty, 1, null,
            BigHitsPerHour: hits, EvadesPerHour: evades, EnemyHpDamagePerHour: damage);
        return new OptimizerCandidate(new Dictionary<string, string>(), new Dictionary<string, string>(), [], null, "stance", null, rate, 0, 0);
    }

    [Fact]
    public void Duplicate_gear_is_identified_by_slots_and_casts_even_when_search_order_differs()
    {
        static ObjectRefDto Ref(string id) => new(id, "type", id, null);
        var gear = new Dictionary<string, string> { ["weapon"] = "wand", ["ring"] = "ruby" };
        var belt = new Dictionary<string, string> { ["utility"] = "feather" };
        var a = new OptimizeCandidateDto(gear, [], Ref("stance"), Ref("water"), belt, [], [Ref("guard")], Ref("imbue"),
            10, 0, 0, 0, 0, 0, 0, 0, [], []);
        var other = a with { Equipment = gear.Reverse().ToDictionary(), Toolbelt = new Dictionary<string, string>(belt) };
        Assert.True(WorldFightSearch.SameSetup(a, other));
        Assert.False(WorldFightSearch.SameSetup(a, other with { Spell = Ref("air") }));
        Assert.False(WorldFightSearch.SameSetup(a, other with { Equipment = new Dictionary<string, string> { ["weapon"] = "wand" } }));
        Assert.False(WorldFightSearch.SameSetup(a, other with { Stance = Ref("faster") }));
        Assert.False(WorldFightSearch.SameSetup(a, other with { Toolbelt = new Dictionary<string, string>() }));
        Assert.False(WorldFightSearch.SameSetup(a, other with { Prayers = [] }));
        Assert.False(WorldFightSearch.SameSetup(a, other with { Imbuement = null }));
    }

    [Fact]
    public void Only_offer_faster_winning_fights_with_no_extra_deaths_and_the_correct_measure()
    {
        var direct = Candidate(200, 2000, 35, 4);
        var fast = Candidate(201, 2010, 20, 4);
        var damage = Candidate(190, 2450, 80, 3);
        var hits = Candidate(110, 1100, 105, 5);
        var dodge = Candidate(2, 30, 300, 1);
        var dead = Candidate(400, 4000, 400, 10, 0.1);
        var never = Candidate(0, 5000, 500, 20);
        var result = new OptimizerResult([direct, fast, damage, hits, dead, never], 0, 0, []) { EvadeCandidates = [dodge] };
        Assert.Same(fast, WorldFightSearch.Faster(result, "kills"));
        Assert.Same(damage, WorldFightSearch.Faster(result, "damage"));
        Assert.Same(hits, WorldFightSearch.Faster(result, "hits"));
        Assert.Same(dodge, WorldFightSearch.Faster(result, "evades"));
        Assert.Null(WorldFightSearch.Faster(result with { Best = [direct, never, dead] }, "kills"));
        Assert.Null(WorldFightSearch.Faster(result with { Best = [direct, direct] }, "damage"));
    }

    [Fact]
    public void Event_search_keeps_measured_progress_and_falls_back_to_incoming_damage_when_gear_cannot_heal()
    {
        static CombatEnemyRowDto Enemy(string id, int taken, int healed, int deaths = 0)
        {
            var row = Row(id, 1, 0, 0, 0);
            return row with
            {
                Values = new Dictionary<string, double?> { ["taken"] = taken, ["deaths"] = deaths, ["kills"] = 1 },
                Measures = row.Measures! with { Guild = new(0, healed, 0, 0, 0) }
            };
        }
        var picks = WorldFightSearch.Enemies([Enemy("quick", 1, 0), Enemy("largest", 300, 0),
            Enemy("best", 20, 20), Enemy("other", 80, 0), Enemy("second", 10, 10), Enemy("risky", 600, 500, 1)],
            false, null, "lifesteal");
        Assert.Equal(["best", "second", "largest", "other"], picks.Select(e => e.Id));

        static OptimizerCandidate Fight(double kills, double healed, double deaths = 0)
        {
            var c = Candidate(kills, 0, 0, 0, deaths);
            return c with { Run = c.Run with { Guild = new(0, healed, 0, 0, 0) } };
        }
        var slower = Fight(1, 10);
        var result = new OptimizerResult([Fight(100, 5), Fight(0, 30), Fight(150, 100, 2), slower], 0, 0, []);
        Assert.Same(slower, WorldFightSearch.Faster(result, "lifesteal"));
        Assert.Null(WorldFightSearch.Faster(result, "autoEat"));
    }
}
