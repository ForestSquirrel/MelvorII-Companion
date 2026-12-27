// SPDX-License-Identifier: MIT
using Melvor.Core.Index;

namespace Melvor.Core.Tests;

public class AcquisitionTreeTests
{
    // Synthetic data (EdgeDiscoveryTests.Package): Smelt Ore->Bar, Sword recipe 2 Bar->Sword,
    // Melt Sword->Bar (a loop), Goblin drops Ore (3/4) or Bar (1/4) at table chance 0.5.
    private static readonly RoleTable Roles = new(new Dictionary<string, RoleEntry>
    {
        ["Recipe|Ingredients.Items[].Item"] = new(EdgeRole.Consumes, "Item"),
        ["Recipe|Products[].Item"] = new(EdgeRole.Produces, "Item"),
        ["Enemy|Drops.ItemTables[].Table[].Item"] = new(EdgeRole.Drops, "Item"),
    });

    private static ReverseIndex Index()
    {
        var gd = EdgeDiscoveryTests.Load();
        return ReverseIndex.Build(gd, Roles);
    }

    private static IEnumerable<TreeNode> All(TreeNode n) => n.Children.SelectMany(All).Prepend(n);

    [Fact]
    public void Loops_end_in_a_cycle_leaf_instead_of_recursing()
    {
        var root = AcquisitionTree.Build(Index(), "T:Bar", 1);
        Assert.Contains(All(root), n => n.Kind == TreeNodeKind.Cycle && n.Id == "T:Bar");
        // No branch expands the same item twice on one path.
        void Check(TreeNode n, HashSet<string> path)
        {
            if (n.Kind == TreeNodeKind.Item && n.Children.Count > 0) Assert.True(path.Add(n.Id), $"{n.Id} twice on a path");
            foreach (var c in n.Children) Check(c, [.. path]);
        }
        Check(root, []);
    }

    [Fact]
    public void Personal_rates_put_the_fastest_available_way_first_and_locked_ways_last()
    {
        // Bar: Smelt (locked), Melt (no rate), Goblin (available, 100/h).
        var options = new TreeOptions
        {
            Personal = e => e.SourceId switch
            {
                "T:Smelt" => (false, 500),
                "T:Goblin" => (true, 100),
                _ => (null, null),
            },
        };
        var root = AcquisitionTree.Build(Index(), "T:Bar", 1, options);
        Assert.Equal(["T:Goblin", "T:Melt", "T:Smelt"], root.Children.Where(c => c.Kind == TreeNodeKind.Action).Select(c => c.Id));

        var available = AcquisitionTree.Build(Index(), "T:Bar", 1, options with { OnlyAvailable = true });
        Assert.DoesNotContain(available.Children, c => c.Id == "T:Smelt");
    }

    [Fact]
    public void Quantities_scale_through_recipes()
    {
        var root = AcquisitionTree.Build(Index(), "T:Sword", 3);
        var craft = root.Children.Single(c => c.Kind == TreeNodeKind.Action && c.Id == "T:Sword");
        Assert.Equal(3, craft.Times);
        var bars = Assert.Single(craft.Children);
        Assert.Equal(("T:Bar", 6.0), (bars.Id, bars.Quantity));
    }

    [Fact]
    public void Drops_use_expected_values()
    {
        var root = AcquisitionTree.Build(Index(), "T:Ore", 3);
        var kill = root.Children.Single(c => c.Id == "T:Goblin");
        Assert.True(kill.Approximate);
        Assert.Equal(3 / (0.5 * 3 / 4), kill.Times!.Value, 6); // 8 kills on average
    }

    [Fact]
    public void Owned_items_are_not_expanded_and_reduce_the_need()
    {
        var owned = new Dictionary<string, long> { ["T:Bar"] = 5, ["T:Sword"] = 1 };
        var enough = AcquisitionTree.Build(Index(), "T:Bar", 3, new TreeOptions { Owned = owned });
        Assert.True(enough.Satisfied);
        Assert.Empty(enough.Children);

        var some = AcquisitionTree.Build(Index(), "T:Sword", 4, new TreeOptions { Owned = owned });
        var craft = some.Children.Single(c => c.Id == "T:Sword");
        Assert.Equal(3, craft.Times); // own 1 of 4
    }

    [Fact]
    public void Alternatives_are_capped_and_unavailable_sources_skipped()
    {
        var capped = AcquisitionTree.Build(Index(), "T:Bar", 1, new TreeOptions { MaxAlternatives = 1 });
        var more = Assert.Single(capped.Children, c => c.Kind == TreeNodeKind.More);
        Assert.Equal(2, more.Hidden); // Smelt shown; Melt and Goblin hidden

        var skipped = AcquisitionTree.Build(Index(), "T:Bar", 1, new TreeOptions { IsUnavailable = (t, id) => id == "T:Smelt" });
        Assert.DoesNotContain(skipped.Children, c => c.Id == "T:Smelt");
    }

    [GameDataFact]
    public void Plagueheart_amulet_comes_from_the_bank_upgrade()
    {
        var root = AcquisitionTree.Build(TestEnv.Index, "MelvorBase:PlagueheartAmulet", 2);
        var upgrade = Assert.Single(root.Children);
        Assert.Equal(("ItemUpgrade", 2.0), (upgrade.Type, upgrade.Times!.Value));
        var inputs = upgrade.Children.ToDictionary(c => c.Id, c => c.Quantity);
        Assert.Equal(2, inputs["MelvorBase:SilverRubyAmulet"]);
        Assert.Equal(40, inputs["MelvorBase:PlaguewingHeart"]);
    }

    [GameDataFact]
    public void One_time_costs_do_not_scale_with_the_number_of_actions()
    {
        var root = AcquisitionTree.Build(TestEnv.Index, "MelvorBase:UncutRuby", 10, new TreeOptions { MaxAlternatives = 12 });
        var golem = root.Children.Single(c => c.Id == "MelvorBase:RubyGolem");
        var gold = golem.Children.Single(c => c.Id == "MelvorBase:GoldPieces");
        Assert.Equal(CostKind.OneTime, gold.Cost);
        Assert.Equal(1_135_000, gold.Quantity); // the animal's price, not ×10
    }

    [GameDataFact]
    public void Every_item_tree_builds_within_limits()
    {
        var opts = new TreeOptions();
        foreach (var item in TestEnv.Data.OfType("Item"))
        {
            var root = AcquisitionTree.Build(TestEnv.Index, item.Id, 1, opts);
            Assert.True(All(root).Count() <= opts.MaxNodes + opts.MaxAlternatives * 4, $"{item.Id} too big");
        }
    }
}
