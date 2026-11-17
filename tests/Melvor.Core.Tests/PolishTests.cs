using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

/// <summary>Phase 1 polish: effects, locations, grouped trees, tree toggles, equipment.</summary>
public class PolishTests
{
    private static Skills Skills => new(TestEnv.Data, TestEnv.Index);

    [GameDataFact]
    public void Mantis_defender_effect_and_location()
    {
        var fx = new EffectText(TestEnv.Data, TestEnv.Data.PackageRoots);
        var item = TestEnv.Data.Get("Item", "MelvorBase:MantisDefender")!;
        var bonuses = item.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Equipment").GetProperty("Bonuses");
        Assert.Equal(["On hit: 5% chance to inflict Bleed on the target"], fx.Bonuses(bonuses));

        var loc = new Locations(TestEnv.Data, TestEnv.Index, Skills);
        Assert.Equal(["Combat", "Green Mangroves", "Mangrove Mantis"], loc.PathsOf("Enemy", "MelvorBase:MangroveMantis").Single());
        Assert.Equal(["Hunting", "Bushlands", "Wild Chicken"], loc.PathsOf("HuntingAnimal", "MelvorBase:WildChicken").Single());
        Assert.Equal(["Shop", "Slayer", "Slayer General", "Bone Ammo Supply"], loc.PathsOf("ShopPurchase", "MelvorBase:BoneAmmoSupply").Single());
        Assert.Equal(["Bank", "Upgrade to Bone Arrow"], loc.PathsOf("ItemUpgrade", "MelvorBase:BoneArrows").Single());
    }

    [GameDataFact]
    public void Every_equipment_and_passive_effect_renders_from_a_template()
    {
        var fx = new EffectText(TestEnv.Data, TestEnv.Data.PackageRoots);
        var lines = TestEnv.Data.OfType("Item")
            .Where(i => i.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Equipment", out var e) && e.TryGetProperty("Bonuses", out _))
            .SelectMany(i => fx.Bonuses(i.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Equipment").GetProperty("Bonuses")))
            .ToList();
        Assert.NotEmpty(lines);
        Assert.DoesNotContain(lines, l => l.Contains('{') || l.Contains("MelvorBase:"));
    }

    [GameDataFact]
    public void Bone_ways_collapse_per_skill()
    {
        var root = AcquisitionTree.Build(TestEnv.Index, "MelvorBase:Bone", 1, new TreeOptions
        {
            MaxAlternatives = 12, GroupOf = (t, id) => Skills.GroupOf(t, id)?.Id,
        });
        var hunting = root.Children.Single(c => c.Group == "MelvorBase:Hunting");
        Assert.Equal(TreeNodeKind.Group, hunting.Kind);
        Assert.Equal(13, hunting.Hidden);
        Assert.Single(root.Children, c => c.Group == "MelvorBase:Combat");
    }

    [GameDataFact]
    public void Quests_and_wine_can_be_left_out_of_trees()
    {
        var withWine = AcquisitionTree.Build(TestEnv.Index, "MelvorBase:Potato", 1, new TreeOptions { IncludeAutomation = true, MaxAlternatives = 12 });
        var noWine = AcquisitionTree.Build(TestEnv.Index, "MelvorBase:Potato", 1, new TreeOptions { MaxAlternatives = 12 });
        static IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);
        Assert.Contains(All(withWine), n => n.Id == "MelvorBase:Wine");
        Assert.DoesNotContain(All(noWine), n => n.Id == "MelvorBase:Wine");

        var noQuests = AcquisitionTree.Build(TestEnv.Index, "MelvorBase:Geode", 1, new TreeOptions { IncludeQuests = false, MaxAlternatives = 12 });
        Assert.DoesNotContain(All(noQuests), n => n.Type == "Quest");
    }

    [SaveFact]
    public void Worn_gear_is_read_from_the_save()
    {
        var eq = SaveFile.Load(TestEnv.NewestSave!).ReadEquipment();
        Assert.NotNull(eq);
        Assert.All(eq!.Slots.Where(s => s.ItemId is not null), s => Assert.NotNull(TestEnv.Data.Get("Item", s.ItemId!)));
        Assert.All(eq.Slots, s => Assert.NotNull(TestEnv.Data.Get("EquipmentSlot", s.SlotId)));
    }
}
