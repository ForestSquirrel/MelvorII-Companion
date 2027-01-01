// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class LoadoutSearchTests
{
    private static GameData Fixture()
    {
        var data = CombatOptimizerFastPathTests.BuildSyntheticGameData(1, 1, 1);
        object Gear(string id, string slot, int melee, int ranged = 0, int defence = 0) => new
        {
            Id = id,
            Capabilities = new Dictionary<string, object>
            {
                ["MelvorBase:Equipment"] = new
                {
                    Type = "MelvorBase:" + slot,
                    Stats = new { Stats = new[]
                    {
                        new { Stat = "MelvorBase:MeleeStrength", Value = melee },
                        new { Stat = "MelvorBase:RangedStrength", Value = ranged },
                        new { Stat = "MelvorBase:SlashEvasion", Value = defence },
                    } },
                },
            },
        };
        data.AddPackage(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Namespace = "Fixture",
            Objects = new
            {
                Item = new[]
                {
                    Gear("SwordHat", "Helmet", 20), Gear("BowHat", "Helmet", 0, 20),
                    Gear("TankHat", "Helmet", 0, defence: 50), Gear("SwordBody", "Torso", 20),
                    Gear("SetHat", "Helmet", 1), Gear("SetBody", "Torso", 1), Gear("MidHat", "Helmet", 5),
                },
                EquipmentSetBonus = new[]
                {
                    new
                    {
                        Id = "Pair", Items = new[] { "Fixture:SetHat", "Fixture:SetBody" },
                        Bonuses = new[] { new { ItemCount = 2, Modifiers = new { Component = new[]
                        {
                            new { Stat = new { StatsType = "MelvorBase:Character", Name = "PercentMaxHit" },
                                Value = 2, LocalContext = new { Component = new { Entity = "MelvorBase:Combat", Component = "Player" } } },
                        } } } },
                    },
                },
            },
        }));
        return data;
    }

    private const string Head = "MelvorBase:Helmet", Body = "MelvorBase:Torso";
    private const string Weapon = "MelvorBase:Weapon", Ammo = "MelvorBase:Ammo", Offhand = "MelvorBase:Offhand";
    private static OptimizerInput Input(GameData data, params OptimizerSlot[] slots) =>
        new(data, data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 80), new ModifierSet(),
            data.OfType("Enemy").First(), null, slots,
            new Dictionary<string, string?> { ["MelvorBase:Weapon"] = "MelvorBase:Sword0" },
            new Dictionary<string, string>(), "MelvorBase:Slash", null, null, [], Simulate: false);

    [Fact]
    public void Pool_analysis_keeps_tradeoffs_and_removes_only_dominated_stats_until_soft_locks_are_enabled()
    {
        using var data = Fixture();
        var input = Input(data, new OptimizerSlot(Head, Head, ["Fixture:SwordHat", "Fixture:TankHat", "Fixture:BowHat"]));
        var hard = CombatOptimizer.InspectPools(input);
        var branch = Assert.Single(hard.Branches);
        Assert.Equal("4", hard.Before);
        Assert.Equal("2", hard.After);
        Assert.Equal(["Fixture:SwordHat", "Fixture:TankHat"], branch.Choices[Head]);
        Assert.Contains(branch.Cuts, c => c.Item == "Fixture:BowHat" && c.ReplacedBy == "Fixture:SwordHat");
        var soft = Assert.Single(CombatOptimizer.InspectPools(input, true).Branches);
        Assert.Equal("Fixture:SwordHat", Assert.Single(soft.Choices[Head]));
        Assert.DoesNotContain(branch.Cuts, c => c.Reason.StartsWith("soft", StringComparison.Ordinal));
        Assert.Equal(3, input.Slots[0].Pool.Count);
    }

    [Fact]
    public void Joint_frontier_keeps_both_the_tier_and_the_best_plain_pair()
    {
        using var data = Fixture();
        var input = Input(data, new(Head, Head, ["Fixture:SwordHat", "Fixture:SetHat"]),
            new(Body, Body, ["Fixture:SwordBody", "Fixture:SetBody"]));
        var independent = CombatOptimizer.InspectPools(input);
        Assert.Equal("4", independent.After);
        var branch = Assert.Single(CombatOptimizer.InspectPools(input, joint: true).Branches);
        Assert.Equal("2", branch.After);
        var joint = Assert.IsType<SetFrontier>(branch.Joint);
        Assert.Equal(4, joint.Before);
        var pairs = joint.Rows.Select(row => string.Join("/", row.Select((i, s) => branch.Choices[joint.Slots[s]][i]))).ToList();
        Assert.Contains("Fixture:SwordHat/Fixture:SwordBody", pairs);
        Assert.Contains("Fixture:SetHat/Fixture:SetBody", pairs);
        Assert.Equal(2, pairs.Count);
    }

    [Fact]
    public void A_missing_set_piece_releases_the_other_slot_to_dominance()
    {
        using var data = Fixture();
        const string extra = "Fixture:SecondHelmet";
        var input = Input(data, new(Head, Head, ["Fixture:SwordHat", "Fixture:SetHat"]),
            new(Body, Body, ["Fixture:SwordBody", "Fixture:SetBody"]), new(extra, Head, ["Fixture:SwordHat"])) with
        {
            Pinned = new Dictionary<string, string?> { [Weapon] = "MelvorBase:Sword0", [extra] = "Fixture:SwordHat" },
            Copies = new Dictionary<string, long>
            {
                ["MelvorBase:Sword0"] = 1, ["Fixture:SwordHat"] = 1, ["Fixture:SetHat"] = 1,
                ["Fixture:SwordBody"] = 1, ["Fixture:SetBody"] = 1,
            },
        };
        var open = Assert.Single(CombatOptimizer.InspectPools(input).Branches);
        Assert.Contains("Fixture:Pair/2", open.Sets);
        Assert.DoesNotContain("Fixture:SwordHat", open.Choices[Head]);
        Assert.Contains("Fixture:SetBody", open.Choices[Body]);
        var unavailable = input with { Copies = new Dictionary<string, long>(input.Copies) { ["Fixture:SetHat"] = 0 } };
        var closed = Assert.Single(CombatOptimizer.InspectPools(unavailable).Branches);
        Assert.Empty(closed.Sets);
        Assert.Equal("Fixture:SwordBody", Assert.Single(closed.Choices[Body]));
        Assert.Null(Assert.Single(closed.Choices[Head]));
    }

    [Fact]
    public void A_Pareto_cut_frees_a_copy_and_unlocks_another_cut_on_the_next_pass()
    {
        using var data = Fixture();
        const string other = "Fixture:SecondHelmet";
        var input = Input(data, new(Head, Head, ["Fixture:SetHat", "Fixture:MidHat"]),
            new(other, Head, ["Fixture:MidHat", "Fixture:SwordHat"])) with
        {
            Copies = new Dictionary<string, long>
            {
                ["MelvorBase:Sword0"] = 1, ["Fixture:SetHat"] = 1, ["Fixture:MidHat"] = 1, ["Fixture:SwordHat"] = 1,
            },
        };
        var branch = Assert.Single(CombatOptimizer.InspectPools(input).Branches);
        Assert.Equal("1", branch.After);
        Assert.Equal("Fixture:MidHat", Assert.Single(branch.Choices[Head]));
        Assert.Equal("Fixture:SwordHat", Assert.Single(branch.Choices[other]));
        Assert.Contains(branch.Cuts, c => c.Pass == 2 && c.Slot == Head && c.Item == "Fixture:SetHat");
        var reverse = Assert.Single(CombatOptimizer.InspectPools(input with { Slots = [.. input.Slots.Reverse()] }).Branches);
        Assert.Equal(branch.Choices[Head], reverse.Choices[Head]);
        Assert.Equal(branch.Choices[other], reverse.Choices[other]);
    }

    [Fact]
    public void Dominating_item_cannot_replace_both_slots_without_a_second_copy()
    {
        using var data = Fixture();
        const string other = "Fixture:SecondHelmet";
        var input = Input(data, new(Head, Head, ["Fixture:SwordHat", "Fixture:BowHat"]),
            new(other, Head, ["Fixture:SwordHat", "Fixture:BowHat"])) with
        {
            Copies = new Dictionary<string, long> { ["MelvorBase:Sword0"] = 1, ["Fixture:SwordHat"] = 1, ["Fixture:BowHat"] = 1 },
        };
        var one = Assert.Single(CombatOptimizer.InspectPools(input).Branches);
        Assert.Contains("Fixture:BowHat", one.Choices[Head]);
        Assert.Contains("Fixture:BowHat", one.Choices[other]);
        var two = Assert.Single(CombatOptimizer.InspectPools(input with
        {
            Copies = new Dictionary<string, long>(input.Copies) { ["Fixture:SwordHat"] = 2 },
        }).Branches);
        Assert.Equal("Fixture:SwordHat", Assert.Single(two.Choices[Head]));
        Assert.Equal("Fixture:SwordHat", Assert.Single(two.Choices[other]));
    }

    [Fact]
    public void Joint_offence_projection_agrees_with_every_pinned_combination_including_the_set()
    {
        using var data = Fixture();
        string[] hats = ["Fixture:SwordHat", "Fixture:TankHat", "Fixture:SetHat", "Fixture:MidHat"];
        string[] bodies = ["Fixture:SwordBody", "Fixture:SetBody"];
        var input = Input(data, new(Head, Head, hats), new(Body, Body, bodies));
        StanceAlternatives Slash(OptimizerInput sample) =>
            Assert.Single(CombatOptimizer.InspectAlternatives(sample).Stances, s => s.Stance == "MelvorBase:Slash");

        var reduced = Slash(input);
        var all = (from hat in hats.Cast<string?>().Append(null)
                   from body in bodies.Cast<string?>().Append(null)
                   select Slash(input with
                   {
                       Pinned = new Dictionary<string, string?>(input.Pinned) { [Head] = hat, [Body] = body },
                   }).Fastest!).ToList();
        var winner = Assert.Single(reduced.Frontier);
        Assert.Equal(all.Min(x => x.Seconds), winner.Seconds);
        Assert.True(reduced.Evaluated < all.Count);
        Assert.True(reduced.OptimisticSeconds <= winner.Seconds);
        Assert.Equal("Fixture:SetHat", winner.Equipment[Head]);
        Assert.Equal("Fixture:SetBody", winner.Equipment[Body]);
        Assert.Empty(winner.Supplies);
    }

    [GameDataFact]
    public void Style_comparison_keeps_ammo_stacks_thrown_weapons_and_spells_outside_the_overall_frontier()
    {
        var data = TestEnv.Data;
        var input = Input(data, new(Weapon, Weapon, ["MelvorBase:IronSword", "MelvorBase:IronCrossbow",
            "MelvorBase:IronJavelin", "MelvorBase:AirStaff"]),
            new(Ammo, Ammo, ["MelvorBase:TopazBolts", "MelvorBase:EmeraldBolts"])) with
        {
            Enemy = data.Get("Enemy", "MelvorBase:WillowTreant")!,
            Pinned = new Dictionary<string, string?>(), Spells = ["MelvorBase:AirStrike", "MelvorBase:WaterStrike"],
        };
        var report = CombatOptimizer.InspectAlternatives(input);
        Assert.Equal(3, report.Styles.Count);
        Assert.True(report.Styles[0].OverlapsLeader);
        Assert.Equal(0, report.Styles[0].GapSeconds);
        var ranged = Assert.Single(report.Stances, s => s.Stance == "MelvorBase:Accurate");
        foreach (var ammo in new[] { "MelvorBase:IronJavelin", "MelvorBase:TopazBolts", "MelvorBase:EmeraldBolts" })
        {
            var attack = Assert.Single(ranged.Frontier, a => a.Supplies.Any(x => x.Item == ammo));
            var cost = Assert.Single(attack.Supplies);
            Assert.Equal(1, cost.Required);
            Assert.Equal(attack.Attacks, cost.ExpectedPerKill);
            Assert.Contains(ammo, attack.Equipment.Values);
        }
        var magic = Assert.Single(report.Stances, s => s.Stance == "MelvorBase:Offensive").Fastest!;
        Assert.Equal("MelvorBase:AirStrike", magic.Spell);
        Assert.Equal(2, Assert.Single(magic.Supplies, x => x.Item == "MelvorBase:AirRune").Required);
        Assert.Equal(1, Assert.Single(magic.Supplies, x => x.Item == "MelvorBase:MindRune").Required);
        var melee = report.Styles.Single(s => s.Style == "MelvorBase:Melee");
        Assert.Empty(melee.Supplies);
        Assert.Contains(melee.Stance, report.PlannerFrontier.Keys);
        foreach (var (stance, indices) in report.PlannerFrontier)
        foreach (int i in indices)
            Assert.True(report.Stances.Single(x => x.Stance == stance).Frontier[i].Seconds <= melee.Seconds);

        var pinned = CombatOptimizer.InspectAlternatives(input with
        {
            Pinned = new Dictionary<string, string?> { [Weapon] = "MelvorBase:IronCrossbow", [Ammo] = null },
        });
        Assert.Empty(pinned.Styles);
        Assert.Empty(pinned.PlannerFrontier);
    }

    [GameDataFact]
    public void Preservation_and_interval_bonuses_are_different_dimensions_in_the_stance_frontier()
    {
        const string ring = "MelvorBase:RingSlot1";
        var data = TestEnv.Data;
        var input = Input(data, new OptimizerSlot(ring, "MelvorBase:Ring", ["MelvorBase:SilverEmeraldRing", "MelvorBase:GoldSapphireRing"])) with
        {
            Enemy = data.Get("Enemy", "MelvorBase:WillowTreant")!,
            Pinned = new Dictionary<string, string?> { [Weapon] = "MelvorBase:AirStaff" },
            Spells = ["MelvorBase:AirStrike"],
        };
        var options = CombatOptimizer.InspectAlternatives(input).Stances.Single(s => s.Stance == "MelvorBase:Offensive").Frontier;
        Assert.Equal(2, options.Count);
        Assert.True(options[0].Seconds < options[1].Seconds);
        Assert.Equal(0.05, options[1].Supplies[0].Preservation, 8);
        Assert.True(options[1].Supplies[0].ExpectedPerKill < options[0].Supplies[0].ExpectedPerKill);
    }

    [GameDataFact]
    public void A_light_set_can_rescue_both_spells_before_darkness_eliminates_the_outfit()
    {
        const string legs = "MelvorBase:Legs";
        var data = TestEnv.Data;
        var input = Input(data, new(Head, Head, ["MelvorBase:DawnsteelHelmetU"]),
            new(Body, Body, ["MelvorBase:DawnsteelPlatebodyU"]), new(legs, legs, ["MelvorBase:DawnsteelPlatelegsU"])) with
        {
            Pinned = new Dictionary<string, string?>
            {
                [Weapon] = "MelvorBase:AirWand", [Offhand] = "MelvorBase:DawnsteelLanternLit",
            },
            Area = data.Get("CombatArea", "MelvorBase:DrearyBarrens"),
            Enemy = data.Get("Enemy", "MelvorBase:ElderVampire")!,
            Spells = ["MelvorBase:AirStrike", "MelvorBase:AirBolt"],
        };
        var result = CombatOptimizer.InspectAlternatives(input).Stances.Single(s => s.Stance == "MelvorBase:Offensive");
        Assert.True(result.TooDark > 0);
        Assert.Equal(2, result.Evaluated);
        Assert.All(result.Frontier, choice => Assert.Equal("MelvorBase:DawnsteelHelmetU", choice.Equipment[Head]));
        Assert.NotEmpty(result.Frontier);
        var blind = CombatOptimizer.InspectAlternatives(input with
        {
            Pinned = new Dictionary<string, string?>(input.Pinned) { [Head] = null },
        });
        Assert.Empty(blind.PlannerFrontier);
        Assert.All(blind.Stances, s => Assert.Equal(0, s.Evaluated));
    }

    [GameDataFact]
    public void Crossbow_requires_bolts_but_thrown_weapons_supply_their_own_ammo()
    {
        var input = Input(TestEnv.Data, new(Weapon, Weapon, ["MelvorBase:IronCrossbow", "MelvorBase:IronJavelin"]),
            new(Ammo, Ammo, ["MelvorBase:IronArrows", "MelvorBase:TopazBolts"])) with
        {
            Pinned = new Dictionary<string, string?>(), Stance = "MelvorBase:Accurate",
        };
        var branches = CombatOptimizer.InspectPools(input).Branches;
        var bow = Assert.Single(branches, b => b.RequiredAmmo == "MelvorBase:Bolts");
        Assert.Equal("MelvorBase:TopazBolts", Assert.Single(bow.Choices[Ammo]));
        var thrown = Assert.Single(branches, b => b.RequiredAmmo == "MelvorBase:Javelins");
        Assert.Null(Assert.Single(thrown.Choices[Ammo]));
        var empty = CombatOptimizer.InspectPools(input with { Pinned = new Dictionary<string, string?> { [Ammo] = null } });
        Assert.Equal("1", empty.After);
        Assert.NotNull(Assert.Single(empty.Branches, b => b.RequiredAmmo == "MelvorBase:Bolts").Conflict);
    }

    [GameDataFact]
    public void A_pinned_offhand_rules_out_a_two_handed_weapon()
    {
        var input = Input(TestEnv.Data, new(Weapon, Weapon, ["MelvorBase:IronSword", "MelvorBase:Iron2HSword"]),
            new(Offhand, Offhand, ["MelvorBase:IronShield"])) with
        {
            Pinned = new Dictionary<string, string?> { [Offhand] = "MelvorBase:IronShield" },
        };
        var result = CombatOptimizer.InspectPools(input);
        Assert.Equal("0", Assert.Single(result.Branches, b => b.Blocked.Contains(Offhand)).After);
        Assert.Equal("MelvorBase:IronShield", Assert.Single(Assert.Single(result.Branches, b => b.Conflict is null).Choices[Offhand]));
    }

    [GameDataFact]
    public void Passive_light_fills_only_available_utility_slots_in_darkness()
    {
        const string slot = "MelvorBase:CombatUtility1", helmet = "MelvorBase:MinersHelmet";
        var data = TestEnv.Data;
        var input = Input(data, new(Weapon, Weapon, ["MelvorBase:IronSword"]),
            new("tb:" + slot, "MelvorBase:CombatUtility", ["MelvorBase:GhostlyButterflyinaJar", helmet])) with
        {
            Area = data.Get("CombatArea", "MelvorBase:DrearyBarrens"),
        };
        var pick = new LoadoutPick("MelvorBase:Slash", null, new Dictionary<string, string> { [Weapon] = "MelvorBase:IronSword" },
            new Dictionary<string, string>(), [], null, 0);
        LoadoutPick Fill(OptimizerInput setup) =>
            CombatOptimizer.FillPassiveLight(setup, PreparedOptimizerPool.Build(setup), pick);
        Assert.Equal(helmet, Fill(input).Toolbelt[slot]);
        Assert.Empty(Fill(input with { Area = null }).Toolbelt);
        Assert.Empty(Fill(input with { Pinned = new Dictionary<string, string?> { ["tb:" + slot] = null } }).Toolbelt);
        Assert.Empty(Fill(CombatOptimizer.Without(input, new HashSet<string> { helmet })).Toolbelt);
        Assert.Empty(pick.Toolbelt);
    }

    [GameDataFact]
    public void Dark_area_retry_can_use_equipment_light_after_the_last_light_utility_is_excluded()
    {
        var data = TestEnv.Data;
        var player = new PlayerState(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), data);
        const string utility = "MelvorBase:CombatUtility1", jar = "MelvorBase:GhostlyButterflyinaJar";
        const string lantern = "MelvorBase:DawnsteelLanternLit", legs = "MelvorBase:Legs";
        var input = Input(data, new(Weapon, Weapon, ["MelvorBase:IronSword"]),
            new("tb:" + utility, "MelvorBase:CombatUtility", [jar, "MelvorBase:BoneCasing"]),
            new(Head, Head, ["MelvorBase:DawnsteelHelmetU"]), new(Body, Body, ["MelvorBase:DawnsteelPlatebodyU"]),
            new(legs, legs, ["MelvorBase:DawnsteelPlatelegsU"])) with
        {
            Pinned = new Dictionary<string, string?> { [Offhand] = lantern },
            Area = data.Get("CombatArea", "MelvorBase:DrearyBarrens"),
            Enemy = data.Get("Enemy", "MelvorBase:ElderVampire")!,
        };
        var excluded = new HashSet<string> { jar };
        var retry = new CombatOptimizer.RankSession(CombatOptimizer.Without(input, excluded), player)
            { ExcludedSupplies = excluded };
        var picks = retry.PlannerPicks(input.Enemy, input.Area, 1).Picks;
        Assert.NotEmpty(picks);
        Assert.All(picks, pick =>
        {
            Assert.Equal(lantern, pick.Equipment[Offhand]);
            Assert.DoesNotContain(jar, pick.Toolbelt.Values);
        });
    }

    [GameDataFact]
    public void A_light_set_needs_a_dark_area_and_enough_available_slots()
    {
        const string legs = "MelvorBase:Legs";
        var data = TestEnv.Data;
        var input = Input(data, new(Head, Head, ["MelvorBase:DawnsteelHelmetU"]),
            new(Body, Body, ["MelvorBase:DawnsteelPlatebodyU"]), new(legs, legs, ["MelvorBase:DawnsteelPlatelegsU"])) with
        {
            Pinned = new Dictionary<string, string?> { [Weapon] = "MelvorBase:IronSword" },
        };
        Assert.Empty(Assert.Single(CombatOptimizer.InspectPools(input).Branches).Sets);
        var dark = input with { Area = data.Get("CombatArea", "MelvorBase:DrearyBarrens") };
        Assert.Contains("MelvorBase:DawnsteelU/3", Assert.Single(CombatOptimizer.InspectPools(dark).Branches).Sets);
        var locked = dark with { Pinned = new Dictionary<string, string?>(dark.Pinned) { [Head] = null } };
        Assert.Empty(Assert.Single(CombatOptimizer.InspectPools(locked).Branches).Sets);
    }

    [Fact]
    public void Ahead_pilots_keep_a_competitive_weapon_after_several_variants_of_one_weapon()
    {
        var budget = new PilotBudget(new("ahead", null, null, null, 50, false, 1, 1, "Sword"), 32);
        LoadoutPick Pick(string weapon, int i) => new("Slash", null,
            new Dictionary<string, string> { [Weapon] = weapon, [Body] = $"Body{i}" },
            new Dictionary<string, string>(), [], null, 100 - i);
        var picks = Enumerable.Range(0, 7).Select(i => Pick("Sword", i)).ToList();
        picks.Add(Pick("Dagger", 8));
        picks.Add(Pick("Club", 15));
        var first = budget.First(picks);
        Assert.Contains(picks[7], first);
        Assert.DoesNotContain(picks[6], first);
        Assert.DoesNotContain(picks[8], first);
    }

    [Fact]
    public void Per_resource_totals_use_actual_withdrawals_and_count_a_shared_rune_once()
    {
        var empty = new Dictionary<string, double>();
        var used = new Dictionary<string, double> { ["Air"] = 20, ["Fire"] = 5, ["Bolt"] = 15, ["Potion"] = 3 };
        var run = new RunSummary(1, 0, 0, empty, 0, 0, 0, 0, used, empty, empty, 1, null)
        {
            Replay = new CombatReplay(null!, 0)
            {
                Runes = [new("Air", 1)], ImbuementRunes = [new("Air", 2), new("Fire", 1)],
                Ammo = "Bolt", Charges = ["Potion", "Bolt"],
            },
        };
        Assert.Equal(25, run.RunesPerHour);
        Assert.Equal(3, run.ConsumablesPerHour);
    }

    [GameDataFact]
    public void Combat_sim_confirms_distinct_stances_with_a_pinned_weapon()
    {
        var data = TestEnv.Data;
        var player = new PlayerState(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), data);
        const string sword = "MelvorBase:IronSword";
        var input = Input(data, new OptimizerSlot(Weapon, Weapon, [sword])) with
        {
            Pinned = new Dictionary<string, string?> { [Weapon] = sword },
            Enemy = data.Get("Enemy", "MelvorBase:Golbin")!, Stance = null, Style = "MelvorBase:Melee",
            Food = "MelvorBase:Shrimp",
        };
        input.BaseMods.Add(new("Test", "Auto-eat"), JsonSerializer.SerializeToElement(new
        {
            Global = new[] { new { StatGroup = "GlobalFlatAutoEatThreshold", Value = .5 } },
        }));
        var pool = PreparedOptimizerPool.Build(input);
        LoadoutPick Pick(string stance) => new("MelvorBase:" + stance, null,
            new Dictionary<string, string> { [Weapon] = sword }, new Dictionary<string, string>(), [], null, 600);
        var search = new LightSearch(32) { Assessment = new("ahead", null, null, null, 50, false, 1, 1, sword) };
        var result = search.Measure(input, pool, player, [Pick("Slash"), Pick("Stab"), Pick("Block")], 1, alternatives: true);
        Assert.Equal(3, result.Candidates.Select(c => c.Stance).Distinct().Count());
        Assert.All(result.Candidates, c => Assert.Equal(sword, c.Equipment[Weapon]));
        Assert.Equal(result.Candidates.Max(c => c.Run.KillsPerHour), result.Candidates[0].Run.KillsPerHour);
    }

    [GameDataFact]
    public void Short_pilot_upset_allows_one_analytical_challenger_even_on_the_same_weapon()
    {
        var data = TestEnv.Data;
        var player = new PlayerState(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), data);
        const string sword = "MelvorBase:IronSword", rally = "MelvorBase:Rally", chivalry = "MelvorBase:Chivalry";
        var input = Input(data, new(Weapon, Weapon, [sword]), new("pr:0", "MelvorBase:CombatPrayer", [rally, chivalry])) with
        {
            Pinned = new Dictionary<string, string?>(),
            Enemy = data.Get("Enemy", "MelvorBase:Golbin")!,
        };
        var pool = PreparedOptimizerPool.Build(input);
        LoadoutPick Pick(string prayer, double estimate) => new("MelvorBase:Slash", null,
            new Dictionary<string, string> { [Weapon] = sword }, new Dictionary<string, string>(), [prayer], null, estimate);
        // With the fixed pilot seed Chivalry wins the sprint, but its confirmed
        // rate falls below Rally's pilot. Only the latter has the higher projection.
        var favorite = Pick(rally, 600);
        var leader = Pick(chivalry, 580);
        var match = new PilotMatchup("ahead", null, null, null, 50, false, 1, 1, sword);
        var search = new LightSearch(32) { Assessment = match };
        var stages = search.Measure(input, pool, player, [favorite, leader], 1, resources: false);
        Assert.Contains(stages.Candidates, c => c.Prayers.SequenceEqual([chivalry]));
        Assert.Equal(2, stages.Finals);
        Assert.Equal(rally, Assert.Single(stages.Candidates[0].Prayers));

        // A supply retry can exclude the challenger even when the previous
        // confirmation remains in the session cache.
        var retry = search.Measure(input, pool, player, [leader], 1, resources: false);
        Assert.Equal(0, retry.Finals);
        Assert.Equal(chivalry, Assert.Single(Assert.Single(retry.Candidates).Prayers));
        Assert.False(new PilotBudget(match with { Guard = true }, 32).CheckProjection);
        Assert.False(new PilotBudget(match with { Grade = "behind" }, 8).CheckProjection);
    }

    [GameDataFact]
    public void Single_enemy_search_respects_pins_stance_and_cancellation_without_reusing_an_incompatible_pick()
    {
        var data = TestEnv.Data;
        var player = new PlayerState(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), data);
        const string sword = "MelvorBase:IronSword", shield = "MelvorBase:IronShield";
        var input = Input(data, new(Weapon, Weapon, [sword, "MelvorBase:Iron2HSword"]), new(Offhand, Offhand, [shield])) with
        {
            Enemy = data.Get("Enemy", "MelvorBase:Wolf")!,
            Pinned = new Dictionary<string, string?> { [Offhand] = shield },
            Copies = new Dictionary<string, long> { [shield] = 1, [sword] = 1 },
            Food = "MelvorBase:Shrimp", LockedSpell = "",
        };
        input.BaseMods.Add(new("Test", "Auto-eat"), JsonSerializer.SerializeToElement(new
        {
            Global = new[] { new { StatGroup = "GlobalFlatAutoEatThreshold", Value = .5 } },
        }));
        var pool = PreparedOptimizerPool.Build(input);
        var search = new EnemyLoadouts(player, LoadoutCatalog.Create(data, Melvor.Core.Index.ReverseIndex.Build(data)));
        var phases = new List<string>();
        var winner = search.Find(input, pool, null, true, default, p => phases.Add(p.Phase)).Best.First();
        Assert.Equal(sword, winner.Equipment[Weapon]);
        Assert.Equal(shield, winner.Equipment[Offhand]);
        Assert.Equal(input.Stance, winner.Stance);
        Assert.Null(winner.Spell);
        Assert.Contains("screening", phases);
        Assert.Contains("simulating", phases);
        Assert.Empty(search.Find(input with { Stance = "MelvorBase:Accurate" }, pool, null, true, default, null).Best);
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => search.Find(input, pool, null, true, cts.Token, _ => cts.Cancel()));
    }

    [GameDataFact]
    public void Effect_swaps_share_one_screened_pilot_and_respect_pins_and_inventory()
    {
        var data = TestEnv.Data;
        var player = new PlayerState(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), data);
        const string blades = "MelvorBase:MeteoriteTwinBlades", ring = "MelvorBase:RingSlot1";
        const string helm = "MelvorBase:DawnsteelHelmetU", elk = "MelvorBase:ElkAntlerHelmet";
        const string emerald = "MelvorBase:SilverEmeraldRing", bee = "MelvorBase:RoyalBeeRing";
        var input = Input(data, new(Weapon, Weapon, [blades]), new(Head, Head, [helm, elk]),
            new(ring, "MelvorBase:Ring", [emerald, bee])) with
        {
            Pinned = new Dictionary<string, string?>(),
            Food = "MelvorBase:Shrimp",
            Enemy = data.Get("Enemy", "MelvorBase:WindRipperDrake")!,
        };
        // The synthetic player has no other armour or auto-eat upgrades.
        input.BaseMods.Add(new("Test", "Auto-eat"), JsonSerializer.SerializeToElement(new
        {
            Global = new[] { new { StatGroup = "GlobalFlatAutoEatThreshold", Value = .5 } },
        }));
        var pool = PreparedOptimizerPool.Build(input);
        var basis = new LoadoutPick("MelvorBase:Slash", null,
            new Dictionary<string, string> { [Weapon] = blades, [Head] = helm, [ring] = emerald },
            new Dictionary<string, string>(), [], null, 50);
        LoadoutPick? Alternative(OptimizerInput snapshot) => LightSearch.EffectChallenger(
            snapshot, pool, player, basis, new ParallelOptions { MaxDegreeOfParallelism = 1 });
        var screen = new CombatEngine(CombatOptimizer.PickSetup(input, basis), 1).DirectHits();
        Assert.True(screen.AutoMargin > 0, screen.ToString());
        var joint = Assert.IsType<LoadoutPick>(Alternative(input));
        Assert.Equal(elk, joint.Equipment[Head]);
        Assert.Equal(bee, joint.Equipment[ring]);
        Assert.Equal(blades, joint.Equipment[Weapon]);
        Assert.Equal(emerald, basis.Equipment[ring]);
        var pinned = input with { Pinned = new Dictionary<string, string?> { [Head] = helm } };
        var sting = Assert.IsType<LoadoutPick>(Alternative(pinned));
        Assert.Equal(helm, sting.Equipment[Head]);
        Assert.Equal(bee, sting.Equipment[ring]);
        Assert.True(joint.EstimatedKph > sting.EstimatedKph && sting.EstimatedKph > basis.EstimatedKph);
        Assert.Null(Alternative(pinned with { Copies = new Dictionary<string, long> { [bee] = 0 } }));
        Assert.Null(Alternative(input with { Food = null }));

        int Pilots(string grade)
        {
            var matchup = new PilotMatchup(grade, null, null, null, 50, false, 1, 1, blades);
            var search = new LightSearch(8) { Assessment = matchup };
            return search.Measure(input with { FinalKills = 8 }, pool, player, [basis], 1, resources: false).Pilots;
        }
        Assert.Equal(1, Pilots("ahead"));
        Assert.Equal(2, Pilots("close"));
        Assert.Equal(2, Pilots("behind"));
    }

    [GameDataFact]
    public void Rate_boosts_keep_the_utility_and_obey_style_task_pins_and_supply_exclusions()
    {
        var data = TestEnv.Data;
        var player = new PlayerState(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), data);
        const string potion = "MelvorBase:CombatPotion", slot = "tb:" + potion, utility = "MelvorBase:CombatUtility1";
        const string melee = "MelvorBase:MeleePotionP2A", slayer = "MelvorBase:SlayerPotionP2A";
        const string strength = "MelvorBase:Strength", hat = "MelvorBase:DesertHat";
        var input = Input(data, new(Weapon, Weapon, ["MelvorBase:IronSword"]),
            new(slot, potion, ["MelvorBase:RangedPotionP2A", slayer, melee]),
            new("pr:0", "MelvorBase:CombatPrayer", ["MelvorBase:Power", strength]),
            new("pr:1", "MelvorBase:CombatPrayer", [strength, "MelvorBase:Rally"])) with
        {
            Pinned = new Dictionary<string, string?> { ["tb:" + utility] = hat, ["pr:0"] = strength },
            Enemy = data.Get("Enemy", "MelvorBase:WillowTreant")!,
        };
        LoadoutPick Best(OptimizerInput snapshot, bool boosts = true) =>
            CombatOptimizer.RankEncounter(snapshot, player, 1, boosts: boosts).Picks.First();
        var selected = Best(input);
        Assert.Equal(hat, selected.Toolbelt[utility]);
        Assert.Equal(melee, selected.Toolbelt[potion]);
        Assert.Equal([strength, "MelvorBase:Rally"], selected.Prayers);
        Assert.Equal(slayer, Best(input with { SlayerTask = true }).Toolbelt[potion]);
        var plain = Best(input, false);
        Assert.DoesNotContain(potion, plain.Toolbelt.Keys);
        Assert.Equal(strength, Assert.Single(plain.Prayers));
        var pinned = new Dictionary<string, string?>(input.Pinned) { [slot] = null };
        Assert.DoesNotContain(potion, Best(input with { Pinned = pinned }).Toolbelt.Keys);
        pinned[slot] = slayer;
        Assert.Equal(slayer, Best(input with { Pinned = pinned }).Toolbelt[potion]);
        var queue = new CombatOptimizer.RankSession(input, player) { ExcludedSupplies = new HashSet<string> { melee } };
        Assert.DoesNotContain(potion, queue.Rank(input.Enemy, input.Area, 1).Picks.First().Toolbelt.Keys);
    }

    [GameDataFact]
    public void Ward_breaker_requires_ward_and_a_mixed_prayer_can_help_another_style()
    {
        var data = TestEnv.Data;
        var player = new PlayerState(SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave())), data);
        const string potion = "MelvorBase:CombatPotion", breaker = "MelvorBase:WardBreakerPotionP1A";
        var input = Input(data, new(Weapon, Weapon, ["MelvorBase:IronSword"]), new("tb:" + potion, potion, [breaker]),
            new("pr:0", "MelvorBase:CombatPrayer", ["MelvorBase:Power", "MelvorBase:Deadeye"])) with
        {
            Pinned = new Dictionary<string, string?>(),
        };
        var queue = new CombatOptimizer.RankSession(input, player);
        LoadoutPick Best(string enemy) => queue.Rank(data.Get("Enemy", "MelvorBase:" + enemy)!, null, 1).Picks.First();
        var armoured = Best("WillowTreant");
        Assert.DoesNotContain(potion, armoured.Toolbelt.Keys);
        Assert.Equal("MelvorBase:Deadeye", Assert.Single(armoured.Prayers));
        Assert.Equal(breaker, Best("DarkWizard").Toolbelt[potion]);
        Assert.DoesNotContain(potion, Best("WillowTreant").Toolbelt.Keys);
    }

    [GameDataFact]
    public void Desert_heat_suggests_one_hat_only_with_soft_locks_and_a_free_slot()
    {
        var data = TestEnv.Data;
        const string utility = "MelvorBase:CombatUtility", slot = "tb:" + utility + "1", hat = "MelvorBase:DesertHat";
        var input = Input(data, new OptimizerSlot(slot, utility, [hat])) with
        {
            Enemy = data.Get("Enemy", "MelvorBase:SandScorpion")!,
            Area = data.Get("CombatArea", "MelvorBase:DesertPlains"),
            Levels = data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => 99),
            Pinned = new Dictionary<string, string?> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" },
        };
        Assert.Empty(CombatOptimizer.InspectPools(input).ToolbeltLocks);
        Assert.Empty(CombatOptimizer.InspectPools(input with { Area = null }, true).ToolbeltLocks);
        Assert.Empty(CombatOptimizer.InspectPools(input with
        {
            Pinned = new Dictionary<string, string?>(input.Pinned) { [slot] = null },
        }, true).ToolbeltLocks);
        Assert.Equal(hat, Assert.Single(CombatOptimizer.InspectPools(input, true).ToolbeltLocks).FixedItem);
    }
}
