// SPDX-License-Identifier: MIT
using System.Text;
using Melvor.Core.Data;
using Melvor.Core.Index;

namespace Melvor.Core.Tests;

public class EdgeDiscoveryTests
{
    // Synthetic package: id collision (Item and Recipe both "Sword"), polymorphic requirement,
    // weighted table with a table-level chance, and a capability key that is also an item id.
    internal const string Package = """
    {
      "Namespace": "T",
      "Objects": {
        "Item": [
          { "Id": "Ore" }, { "Id": "Bar" }, { "Id": "Sword" }, { "Id": "Compost" },
          { "Id": "Chest", "Capabilities": { "T:Compost": { "X": 1 } } }
        ],
        "Recipe": [
          { "Id": "Sword",
            "Ingredients": { "Items": [ { "Item": "T:Bar", "Quantity": 2 } ] },
            "Products": [ { "Item": "T:Sword", "Quantity": 1 } ],
            "Requirements": [ { "Type": "T:Level", "Data": { "Item": "T:Ore" } } ] },
          { "Id": "Smelt",
            "Ingredients": { "Items": [ { "Item": "T:Ore", "Quantity": 1 } ] },
            "Products": [ { "Item": "T:Bar", "Quantity": 1 } ] },
          { "Id": "Melt",
            "Ingredients": { "Items": [ { "Item": "T:Sword", "Quantity": 1 } ] },
            "Products": [ { "Item": "T:Bar", "Quantity": 1 } ] }
        ],
        "Enemy": [
          { "Id": "Goblin",
            "Drops": { "ItemTables": [ { "Chance": 0.5, "Table": [
              { "Item": "T:Ore", "Weight": 3 }, { "Item": "T:Bar", "Weight": 1 } ] } ] } }
        ]
      }
    }
    """;

    internal static GameData Load()
    {
        var gd = new GameData();
        gd.AddPackage(Encoding.UTF8.GetBytes(Package));
        return gd;
    }

    [Fact]
    public void Ids_are_namespaced_and_may_repeat_across_types()
    {
        using var gd = Load();
        Assert.Equal(["Item", "Recipe"], gd.ById("T:Sword").Select(o => o.Type).Order());
        Assert.NotNull(gd.Get("Recipe", "T:Sword"));
    }

    [Fact]
    public void Paths_collapse_arrays_and_annotate_type_tags()
    {
        using var gd = Load();
        var (edges, tags) = EdgeDiscovery.Discover(gd);
        var patterns = edges.Select(e => e.Pattern).ToHashSet();
        Assert.Contains("Recipe|Ingredients.Items[].Item", patterns);
        Assert.Contains("Recipe|Requirements[]<Level>.Data.Item", patterns);
        Assert.Contains("Item|Capabilities.T:Compost", patterns); // key collision is discovered, classified later
        Assert.Contains(tags, t => t.Tag == "T:Level" && t.Path == "Requirements[]<Level>");
        // An object's own Id is not an edge.
        Assert.DoesNotContain(edges, e => e.SourceId == e.TargetId && e.Path == "Id");
    }

    [Fact]
    public void Weighted_tables_carry_table_chance()
    {
        using var gd = Load();
        var (edges, _) = EdgeDiscovery.Discover(gd);
        var ore = Assert.Single(edges, e => e.SourceId == "T:Goblin" && e.TargetId == "T:Ore");
        Assert.Equal(3, ore.Weight);
        Assert.Equal(4, ore.WeightTotal);
        Assert.Equal(0.5, ore.TableChance);

        var index = ReverseIndex.Build(gd, new RoleTable(new Dictionary<string, RoleEntry>
        {
            ["Enemy|Drops.ItemTables[].Table[].Item"] = new(EdgeRole.Drops, "Item"),
        }));
        var drop = Assert.Single(index.SourcesOf("T:Ore"));
        Assert.Equal(0.5 * 3 / 4, drop.Chance!.Value, 6);
    }

    [Fact]
    public void Production_cycles_are_found_and_unclassified_item_patterns_reported()
    {
        using var gd = Load();
        var roles = new RoleTable(new Dictionary<string, RoleEntry>
        {
            ["Recipe|Ingredients.Items[].Item"] = new(EdgeRole.Consumes, "Item"),
            ["Recipe|Products[].Item"] = new(EdgeRole.Produces, "Item"),
        });
        var index = ReverseIndex.Build(gd, roles);
        // Bar -> Sword (craft) and Sword -> Bar (melt) form a cycle; Ore is not in it.
        var cycle = Assert.Single(index.Cycles);
        Assert.Equal(["T:Bar", "T:Sword"], cycle);
        Assert.Equal(index.CycleGroupOf("T:Bar"), index.CycleGroupOf("T:Sword"));
        Assert.Null(index.CycleGroupOf("T:Ore"));

        Assert.Contains("Enemy|Drops.ItemTables[].Table[].Item", index.UnclassifiedItemPatterns());
        Assert.Contains("Recipe|Requirements[]<Level>.Data.Item", index.UnclassifiedItemPatterns());
    }

    [Fact]
    public void Tarjan_handles_self_loops_and_deep_chains_without_recursion()
    {
        var g = new Dictionary<string, HashSet<string>>();
        for (int i = 0; i < 200_000; i++) g[$"n{i}"] = [$"n{i + 1}"];
        g["n200000"] = ["n0"]; // one huge cycle
        g["self"] = ["self"];
        var sccs = ReverseIndex.Tarjan(g);
        Assert.Contains(sccs, c => c.Count == 200_001);
        Assert.Contains(sccs, c => c is ["self"]);
    }
}
