// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public class MultiLoadoutTests
{
    private const string Weapon = "MelvorBase:Weapon", Blades = "MelvorBase:MeteoriteTwinBlades";
    private const string Utility = "MelvorBase:CombatUtility", First = Utility + "1", Second = Utility + "2";
    private const string Guard = "MelvorBase:Guard", Reflect = "MelvorBase:Retribution";
    private const string Buckle = "MelvorBase:ThornedBuckle", Skull = "MelvorBase:SkullButterflyinaJar";
    private static readonly Lazy<LoadoutCatalog> Catalog = new(() => LoadoutCatalog.Create(TestEnv.Data, TestEnv.Index));
    private static PlayerState Player() => new(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), TestEnv.Data);

    [GameDataFact]
    public void Missing_save_has_unlimited_gear_and_max_skills_but_still_checks_the_equipped_weapon()
    {
        var data = TestEnv.Data;
        var lookup = new Lookups(data, TestEnv.Index);
        var (_, _, _, _, combat, sim, _, _) = ToolHost.CreatePlanner(lookup, null);
        var player = SimView.MaxedPlayer(data);
        Assert.All(SimView.TrainableSkills, skill => Assert.Equal(99, player.Level(skill)));
        Assert.Equal(99, player.Level("MelvorBase:Astrology"));
        var enemy = data.Get("Enemy", "MelvorBase:Golbin")!;
        var input = new SimView.TaskSearch(sim, enemy, null, PlanLoadoutDto.Default).Input;
        Assert.Null(input.Copies);
        Assert.All(input.Levels.Values, level => Assert.Equal(99, level));
        Assert.Contains(Blades, input.Slots.Single(s => s.SlotId == Weapon).Pool);
        Assert.Equal(data.OfType("MagicSpell").Count(), input.Spells.Count);
        Assert.NotNull(input.Food);
        Assert.Null(combat.SetupFor(new(null, null, null, null, "none")).Food);
        Assert.Equal("MelvorBase:Shark", combat.SetupFor(new(null, null, null, null, "MelvorBase:Shark")).Food);
        bool? CanCast(PlayerState state, string spell) =>
            state.AllMet(data.Get("MagicSpell", "MelvorBase:" + spell)!.Json.GetProperty("UnlockRequirements"));
        Assert.True(CanCast(player, "Gust"));
        Assert.True(CanCast(player, "DracolithFlameburst"));
        Assert.False(CanCast(player, "Hypnosis"));
        Assert.True(CanCast(player.With(wornItems: new HashSet<string> { "MelvorBase:HypnosisStaff" }), "Hypnosis"));

        using var watch = new SaveWatcher(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())));
        var real = ToolHost.CreatePlanner(lookup, watch);
        var saved = new SimView.TaskSearch(real.Item6, enemy, null, PlanLoadoutDto.Default).Input;
        Assert.NotNull(saved.Copies);
        Assert.DoesNotContain(Blades, saved.Slots.Single(s => s.SlotId == Weapon).Pool);
        Assert.Equal(watch.Current!.ReadSelectedFood(CombatFight.Entity), saved.Food);
    }

    [GameDataFact]
    public void Training_retry_cannot_restore_an_excluded_rune_via_a_staff_spell()
    {
        const string staff = "MelvorBase:HypnosisStaff", spell = "MelvorBase:Hypnosis";
        var input = Input() with
        {
            Style = "MelvorBase:Magic", Slots = [new(Weapon, Weapon, [staff])],
            Spells = [spell], LockedSpell = spell,
        };
        var train = new TrainingInput(input, new(["MelvorBase:Magic"]), [new(input.Enemy, input.Area, [])]);
        var player = SimView.MaxedPlayer(input.Data);
        var result = MultiLoadouts.Train(train, player, Catalog.Value, default, null);
        Assert.Equal(spell, Assert.Single(result.Spots).Best.Spell);
        var retry = MultiLoadouts.Train(train, player, Catalog.Value, default, null,
            new HashSet<string> { "MelvorBase:DecayRune" });
        Assert.Empty(retry.Spots);
    }

    [GameDataFact]
    public void Planner_training_keeps_all_assignments_for_a_shared_target()
    {
        var input = Input();
        TrainingResult Search(params string[] masters)
        {
            var template = input with
            {
                SlayerTargets = new Dictionary<string, IReadOnlyList<string>> { [input.Enemy.Id] = masters },
            };
            var train = new TrainingInput(template, new([TrainingObjective.Slayer]), [new(input.Enemy, null, masters)])
                { UseAssignments = true };
            return MultiLoadouts.Train(train, Player(), Catalog.Value, default, null);
        }
        double one = Assert.Single(Search("MelvorBase:Hans").Spots).XpPerHour;
        double both = Assert.Single(Search("MelvorBase:Hans", "MelvorBase:Kuren").Spots).XpPerHour;
        Assert.True(both > one);
    }

    private static OptimizerInput Input(params OptimizerSlot[] extras)
    {
        var data = TestEnv.Data;
        return new(data, data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99), new ModifierSet(),
            data.Get("Enemy", "MelvorBase:Golbin")!, null,
            [new(Weapon, Weapon, [Blades, "MelvorBase:IronSword"]), .. extras],
            new Dictionary<string, string?>(), new Dictionary<string, string>(), null, "MelvorBase:Melee", null, [],
            FinalKills: 40);
    }

    [GameDataFact]
    public void Equipment_below_the_threshold_keeps_damage_for_later_boosts()
    {
        const string ring = "MelvorBase:RingSlot1", damage = "MelvorBase:SilverBlackOpalRing";
        var input = Input(new OptimizerSlot(ring, "MelvorBase:Ring", ["MelvorBase:SilverEmeraldRing", damage])) with
        {
            Enemy = TestEnv.Data.Get("Enemy", "MelvorBase:BlueDragon")!,
            Stance = "MelvorBase:Slash", BigHitAt = 630,
            Pinned = new Dictionary<string, string?> { [Weapon] = "MelvorBase:IronSword" },
        };
        var session = new CombatOptimizer.RankSession(input, Player(), Catalog.Value);
        var pick = session.PlannerPicks(input.Enemy, input.Area, 1).Picks.First();
        Assert.Equal(damage, pick.Equipment[ring]);
    }

    [GameDataFact]
    public void Hit_tasks_share_a_pool_without_reusing_rates_across_thresholds()
    {
        var input = Input() with { Food = "MelvorBase:Whale", Stance = "MelvorBase:Slash" };
        var pool = PreparedOptimizerPool.Build(input);
        var search = new EnemyLoadouts(Player(), Catalog.Value);
        OptimizerResult Find(int minimum) => search.Find(input with { BigHitAt = minimum },
            pool, null, true, default, null);

        var first = Find(1);
        Assert.True(first.Pilots > 0);
        var best = first.Best.First();
        Assert.True(best.Run.BigHitsPerHour > 0);
        Assert.Equal(best.Run.HitRates!.AtLeast(1), best.Run.BigHitsPerHour);
        Assert.All(first.Best, c => Assert.Equal(input.Stance, c.Stance));
        Assert.Equal(first.Best.OrderByDescending(c => c.Run.BigHitsPerHour), first.Best);

        // The game credits actual HP lost, even on a lethal crit.
        Assert.Empty(Find(EnemyView.BaseHitpoints(input.Enemy) + 1).Best);
        Assert.Equal(best.Run.BigHitsPerHour, Find(1).Best.First().Run.BigHitsPerHour);
    }

    [Fact]
    public void Qualifying_hit_probability_matches_the_full_damage_distribution()
    {
        foreach (var (min, max, crit, mult, negation, factor, armour) in new[]
        {
            (1, 200, 0.15, 1.5, 0.12, 1.1, 30),
            (4, 4, 1.0, 1.25, 0.0, 0.8, 2),
            (20, 75, 0.0, 2.0, 0.0, 0.9, 0),
        })
        {
            var (_, rolls) = CombatModel.HitDamage(min, max, crit, mult, negation, factor, armour);
            for (int threshold = 1; threshold <= 350; threshold++)
                Assert.Equal(rolls.Where(r => r.Damage >= threshold).Sum(r => r.P),
                    CombatModel.ChanceAtLeast(min, max, crit, mult, negation, factor, armour, threshold), 12);
        }
    }

    [GameDataFact]
    public void Prayer_counts_both_strikes_and_considers_a_reflect_prayer()
    {
        var input = Input(new OptimizerSlot("pr:0", "MelvorBase:CombatPrayer", [Guard, Reflect]));
        var pool = PreparedOptimizerPool.Build(input);
        var item = pool.GetInfo(Blades)!;
        Assert.Equal(1, item.ExtraHits);
        Assert.Equal(1.2, item.SpNormal, 6);
        var objective = new TrainingObjective([TrainingObjective.Prayer]);
        var probe = new CombatOptimizer.RankSession(input, Player(), Catalog.Value)
            .Propose(input.Enemy, input.Area, 1, objective);
        var pick = probe.Picks.First(p => p.Equipment.GetValueOrDefault(Weapon) == Blades);
        Assert.Equal(Reflect, Assert.Single(pick.Prayers));
        var slots = new Dictionary<string, string>(pick.Equipment) { ["pr:0"] = Reflect };
        var fight = PreparedFight.Build(input.Data, input.Enemy, input.Area);
        double Score(bool split) => CombatOptimizer.ScoreLoadout(pool, fight, new(slots, pick.Stance, null, 0),
            objective, false, null, out _, splitPrayerHits: split);
        Assert.True(Score(true) > Score(false));

        var train = new TrainingInput(input, objective, [new(input.Enemy, input.Area, [])]);
        var result = MultiLoadouts.Train(train, Player(), Catalog.Value, default, null);
        var spot = Assert.Single(result.Spots);
        Assert.NotNull(spot.Alternative);
        Assert.Equal(spot.Best.Run.PrayerXpPerHour, spot.XpPerHour);
        Assert.True(spot.XpPerHour > 0);
    }

    [GameDataFact]
    public void Dungeon_finalists_preserve_pinned_prayers_and_empty_utility_slots()
    {
        var input = Input(new OptimizerSlot("tb:" + First, Utility, [Skull, Buckle]),
            new OptimizerSlot("tb:" + Second, Utility, [Skull, Buckle])) with
        {
            Area = TestEnv.Data.Get("Dungeon", "MelvorBase:HobgolbinCamp"),
            Pinned = new Dictionary<string, string?>
            {
                ["pr:0"] = Guard, ["pr:1"] = null, ["imb"] = null,
                ["tb:" + First] = Buckle, ["tb:" + Second] = null,
            },
        };
        var result = MultiLoadouts.Dungeon(input, Player(), Catalog.Value, default, null);
        Assert.NotEmpty(result.Best);
        Assert.All(result.Best, pick =>
        {
            Assert.Equal(Guard, Assert.Single(pick.Prayers));
            Assert.Null(pick.Imbuement);
            Assert.Equal(Buckle, pick.Toolbelt[First]);
            Assert.False(pick.Toolbelt.ContainsKey(Second));
        });
        Assert.True(result.Pilots > 0);
    }

    [GameDataFact]
    public void Slayer_replays_each_enemy_and_respects_the_consumable_permission()
    {
        var input = Input(new OptimizerSlot("tb:" + First, Utility, [Skull, Buckle]),
            new OptimizerSlot("tb:" + Second, Utility, [Skull, Buckle]));
        var other = TestEnv.Data.Get("Enemy", "MelvorBase:MindGolbin")!;
        input = input with
        {
            Objective = new([TrainingObjective.Slayer]),
            Mix = [new(input.Enemy, null), new(other, null)],
            SlayerTargets = new Dictionary<string, IReadOnlyList<string>>
            {
                [input.Enemy.Id] = ["MelvorBase:Hans"], [other.Id] = ["MelvorBase:Hans"],
            },
            Pinned = new Dictionary<string, string?> { ["tb:" + First] = Buckle },
        };
        var results = MultiLoadouts.Slayer(input,
            [("MelvorBase:Melee", false, false), ("MelvorBase:Melee", false, true)], Player(), Catalog.Value, default);
        Assert.Equal(2, results.Length);
        Assert.All(results, result =>
        {
            Assert.NotNull(result);
            Assert.Empty(result.Prayers);
            Assert.Equal(Buckle, result.Toolbelt[First]);
            Assert.Equal(2, result.Parts!.Count);
            Assert.All(result.Parts, p => Assert.True(p.Run.KillsPerHour > 0));
        });
        Assert.False(results[0]!.Toolbelt.ContainsKey(Second));
    }
}
