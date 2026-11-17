using Melvor.Core.Index;
using Melvor.Core.Saves;
using Xunit.Abstractions;

namespace Melvor.Core.Tests;

/// <summary>Checks against the real extracted game data. Skipped without a local cache.</summary>
public class GameDataTests(ITestOutputHelper output)
{
    [GameDataFact]
    public void Every_pattern_that_can_point_at_an_item_is_classified()
    {
        var missing = TestEnv.Index.UnclassifiedItemPatterns();
        Assert.True(missing.Count == 0,
            "Classify these in RoleTableData.cs (new game content?):\n  " + string.Join("\n  ", missing));
    }

    [GameDataFact]
    public void Role_table_has_no_stale_entries()
    {
        var seen = TestEnv.Index.RawEdges.Select(e => e.Pattern).ToHashSet();
        var stale = RoleTable.Default.Entries.Keys.Where(k => !seen.Contains(k)).Order().ToList();
        Assert.True(stale.Count == 0, "Patterns no longer in the data (renamed?):\n  " + string.Join("\n  ", stale));
    }

    [GameDataFact]
    public void Classified_item_edges_resolve_to_real_items()
    {
        var bad = TestEnv.Index.Edges
            .Where(e => e.TargetType == "Item" && TestEnv.Data.Get("Item", e.TargetId) is null)
            .Select(e => $"{e.SourceType}|{e.Path} -> {e.TargetId}").Distinct().Take(20).ToList();
        Assert.True(bad.Count == 0, "Item edges pointing at non-items:\n  " + string.Join("\n  ", bad));
    }

    [GameDataFact]
    public void Drop_table_chance_matches_weights()
    {
        // Golbin's table (0.11.6): Stone 15, Shrimp 5, StoneHelmet 2, StoneSword 1; table Chance 1.
        var stone = TestEnv.Index.SourcesOf("MelvorBase:Stone").Single(e => e.SourceId == "MelvorBase:Golbin");
        Assert.Equal(15.0 / 23, stone.Chance!.Value, 6);
    }

    [GameDataFact]
    public void Production_cycles_are_listed()
    {
        // Not an assertion on the exact set: prints every cycle for review after game updates.
        foreach (var c in TestEnv.Index.Cycles)
            output.WriteLine($"cycle[{c.Count}]: {string.Join(" ", c)}");
        Assert.All(TestEnv.Index.Cycles, c => Assert.All(c, id => Assert.NotNull(TestEnv.Data.Get("Item", id))));
    }

    [SaveFact]
    public void Real_save_parses_and_bank_items_exist_in_data()
    {
        var save = SaveFile.Load(TestEnv.NewestSave!);
        Assert.InRange(save.Version, 28, SaveFile.NewestKnownVersion);
        var bank = save.ReadBank();
        Assert.NotEmpty(bank);
        var unknown = bank.Keys.Where(id => TestEnv.Data.Get("Item", id) is null).ToList();
        Assert.True(unknown.Count == 0, "Bank items missing from data: " + string.Join(", ", unknown));
    }
}
