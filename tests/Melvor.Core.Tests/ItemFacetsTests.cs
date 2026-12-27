// SPDX-License-Identifier: MIT
using Melvor.Core.Data;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>Advanced item search attributes, against the pinned game data.</summary>
public class ItemFacetsTests
{
    private static ItemFacetsDto Facets(string id)
    {
        var facets = new ItemFacets(new Lookups(TestEnv.Data, TestEnv.Index));
        var item = TestEnv.Data.Get("Item", GameData.Qualify("MelvorBase", id));
        Assert.NotNull(item);
        var f = facets.Of(item);
        Assert.NotNull(f);
        return f;
    }

    [GameDataFact]
    public void Equipment_requirements_effects_and_slot()
    {
        var f = Facets("GriffinVambraces");
        Assert.Equal("MelvorBase:Gloves", f.Equip!.Slot.Id);
        var reqs = f.Requires.ToDictionary(r => r.Skill, r => r.Level);
        Assert.Equal(85, reqs["Ranged"]);
        Assert.Equal(75, reqs["Defence"]);
        Assert.Equal(75, reqs["Slayer"]);
        Assert.Contains(f.Effects, e => e.Id == "MelvorBase:Bleed" && e.Applies);
    }

    [GameDataFact]
    public void Weapon_type_and_two_handed()
    {
        var f = Facets("StoneMallet");
        Assert.Equal("MelvorBase:Mallet", f.Equip!.WeaponType!.Id);
        Assert.True(f.Equip.TwoHanded);
        Assert.NotEmpty(f.Equip.Elements);
        Assert.Contains("MelvorBase:AttackInterval", f.Equip.Stats.Keys);
    }

    [GameDataFact]
    public void Food_healing_and_bonus()
    {
        var f = Facets("Glowfin");
        Assert.Equal(142, f.Food!.BaseHealing);
        Assert.True(f.Food.HasBonus);
        Assert.Equal("Combat", f.Food.BonusIn);
        Assert.False(Facets("Herring").Food!.HasBonus);
    }

    [GameDataFact]
    public void Toolbelt_skill_from_slot_type()
    {
        var f = Facets("Seaweed");
        Assert.Contains(f.Toolbelt!.Skills, s => s.Id == "MelvorBase:Herblore");
    }

    [GameDataFact]
    public void Stat_catalog_names_equipment_stats()
    {
        var stats = new ItemFacets(new Lookups(TestEnv.Data, TestEnv.Index)).Stats();
        Assert.Contains(stats, s => s.Id == "MelvorBase:MeleeStrengthBonus" && !s.Name.Contains(':'));
        Assert.Contains(stats, s => s.Id == ItemFacets.PowerRating);
    }

    [GameDataFact]
    public void Modifiers_are_labelled_by_what_they_change()
    {
        Assert.Contains(Facets("SilverEmeraldRing").Modifiers, m => m.Name == "Turn interval");
        Assert.Contains(Facets("MonsterLure").Modifiers, m => m.Name == "Enemy respawn interval");
    }

    [GameDataFact]
    public void Makes_has_the_recipe_level()
    {
        var f = Facets("StoneSword");
        Assert.Contains(f.Makes, r => r.Skill == "Smithing" && r.Level == 1);
    }

    [GameDataFact]
    public void Turn_interval_is_shown_in_seconds()
    {
        var stats = new ItemFacets(new Lookups(TestEnv.Data, TestEnv.Index)).Stats();
        var interval = stats.Single(s => s.Id == "MelvorBase:AttackInterval");
        Assert.Equal(0.001, interval.Scale);
        Assert.Equal("s", interval.Unit);
    }
}
