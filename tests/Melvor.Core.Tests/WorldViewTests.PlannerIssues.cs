// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Fletching_comparison_plays_the_quoted_opening_then_resumes_automatic_training()
    {
        using var watch = SyntheticPlanner(out _, ListSave(62));
        var (view, _) = Setup(out _, source: watch);
        const string javelin = "MelvorBase:RuneJavelin";
        var goal = new WorldSequenceGoalDto("goal", "fletching", 73);
        var request = new WorldPlanRequestDto("sequence", Sequence: [goal], QuickPlan: true, CombatSuppliers: true);
        var preview = new WorldView(view);
        var original = Wait(preview, preview.StartPreview(request));
        var quote = Assert.Single(original.BestWays, a => a.Id == javelin);
        Assert.True(quote.Hours > 0, quote.Reason);
        var selected = request with { Sequence = [goal with { OpeningRow = javelin }] };
        var chosen = Wait(view, view.Start(selected));
        Assert.True(chosen.Reached && chosen.Tracking, chosen.OutOfReach);
        Assert.Equal(quote.Hours, chosen.BestHours);
        Assert.Equal(quote.Hours!.Value, view.Track().PlanHours!.Value, 8);
        Assert.Equal(0d, Assert.Single(chosen.BestWays, a => a.Id == javelin).VsPlanHours);
        Assert.Null(Assert.Single(chosen.Parts!).LevelChoice);
        var training = chosen.Stretches.Where(s => s.Work is { Skill: "fletching", SupplyItem: null }).ToList();
        Assert.Equal(javelin, training.First().RowId);
        Assert.Contains(training, s => s.RowId != javelin);
        Assert.Throws<InvalidOperationException>(() => view.Start(request with
        {
            Sequence = [goal with { OpeningRow = javelin, Rows = ["MelvorBase:AdamantSpear"] }],
        }));
    }

    [GameDataFact]
    public void Quick_estimate_keeps_the_four_goals_in_order_without_replacing_following()
    {
        using var watch = SyntheticPlanner(out _, ListSave(66));
        var (live, _) = Setup(out _, source: watch);
        var original = Wait(live, live.Start(new("sequence", Sequence: [new("note", Text: "Keep following")])));
        var preview = new WorldView(live);
        var request = new WorldPlanRequestDto("sequence", Sequence: [
            new("item", Item: "MelvorBase:MahoganyLog", Quantity: 1250),
            new("item", Item: "MelvorBase:Cinder", Quantity: 60),
            new("item", Item: "MelvorBase:AdamantiteBar", Quantity: 200),
            new("goal", "astrology", 70),
        ], QuickPlan: true, CombatSuppliers: true, ProtectLocked: true, GatherPlanting: true);
        var result = Wait(preview, preview.StartPreview(request));
        Assert.True(result.Reached, result.OutOfReach);
        Assert.True(result.BestHours > 0);
        Assert.Equal(4, result.Parts!.Count);
        Assert.All(result.Parts, p => Assert.True(p.Upgrades is null or { Count: 0 }));
        Assert.Equal(70, result.Parts[3].TargetLevel);
        Assert.Contains(result.Parts[0].BestWays!, option => option.SourceKey?.StartsWith("row:woodcutting/", StringComparison.Ordinal) == true);
        Assert.NotNull(original.TrackingId);
        Assert.Equal(original.TrackingId, live.Track().TrackingId);
    }

    [GameDataFact]
    public void Planner_and_item_uses_distinguish_retired_tools_from_purchased_upgrades()
    {
        const string axe = "MelvorBase:CopperAxe", head = "MelvorBase:CopperAxeHead", anvil = "MelvorBase:SteelAnvil";
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        using var watch = SyntheticPlanner(out _, ListSave(66));
        var world = WorldSnapshot.FromSave(watch.Current!, TestEnv.Data);
        var shop = new ShopUpgrades(lk.Data);
        var choices = shop.Available(world, "MelvorBase:Woodcutting");
        Assert.DoesNotContain(choices, u => u.Id == axe);
        var actual = Assert.Single(choices, u => u.Id == head);
        Assert.Equal(15, actual.Items["MelvorBase:CopperBar"]);
        Assert.Equal(1000, actual.Currencies["MelvorBase:GoldPieces"]);

        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(new byte[11]); // Shop settings
        writer.Write(2);
        foreach (var id in new[] { head, anvil }) { writer.Write(1); writer.Write(id); }
        using var purchased = SyntheticPlanner(out _, FormatTests.SyntheticSave(version: 34,
            components: new Dictionary<string, IReadOnlyDictionary<string, byte[]>>
            {
                [ProgressReader.ShopEntity] = new Dictionary<string, byte[]> { ["Shop"] = data.ToArray() },
            }));
        var items = new ItemView(lk, purchased);
        var copper = items.Detail("MelvorBase:CopperBar")!.Uses;
        Assert.Contains(copper, e => e.Source.Id == axe && e.Unavailable != null && !e.Purchased);
        Assert.Contains(copper, e => e.Source.Id == head && e.Purchased);
        Assert.Contains(items.Detail("MelvorBase:SteelBar")!.Uses, e => e.Source.Id == anvil && e.Purchased);
    }

    [GameDataFact]
    public void Recipe_categories_gate_training_items_and_suppliers_until_their_own_major_node_is_unlocked()
    {
        const string ring = "MelvorBase:AstralSilverSapphireRing", amulet = "MelvorBase:AstralSilverSapphireAmulet";
        const string helmet = "MelvorBase:IronsteelHelmet", body = "MelvorBase:DragonrunePlatebody";
        using var watch = SyntheticPlanner(out var planner, ListSave(35,
            new() { ["MelvorBase:SilverBar"] = 4000, ["MelvorBase:Sapphire"] = 4000, ["MelvorBase:Stardust"] = 4000 }));
        var (view, _) = Setup(out _, source: watch);
        var blocked = Wait(view, view.Start(new("item", Item: ring, Quantity: 1)));
        Assert.False(blocked.Reached);
        Assert.Contains("Hyden", blocked.OutOfReach);
        var source = Assert.Single(view.ItemSources(ring), s => s.Kind == "row");
        Assert.False(source.Available);
        Assert.Contains("Hyden Major 2", source.Reason);
        var training = Wait(view, view.Start(new("goal", "crafting", 45, FreeInputs: true)));
        Assert.True(training.Reached, training.OutOfReach);
        Assert.DoesNotContain(training.Stretches, s => s.RowId is ring or amulet);

        var rates = new WorldPlanRates(planner, new([]));
        var start = WorldSnapshot.FromSave(watch.Current!, TestEnv.Data);
        var high = start with { Xp = start.Xp.SetItem("MelvorBase:Smithing", new Flow(ExperienceTable.XpForLevel(99))) };
        var hyden = high with { Astrology = high.Astrology.Add("MelvorBase:Hyden", new([], ["MelvorBase:HydenMajor2"], 0)) };
        var iridan = high with { Astrology = high.Astrology.Add("MelvorBase:Iridan", new([], ["MelvorBase:IridanMajor2"], 0)) };
        foreach (var (w, jewellery, armour) in new[]
                 { (high, false, false), (hyden, true, false), (iridan, false, true), (high, false, false) })
        {
            var crafts = rates.Rows(w, "crafting");
            var smiths = rates.Rows(w, "smithing");
            foreach (var id in new[] { ring, amulet })
                Assert.Equal(jewellery, crafts.Single(r => r.RowId == id).Unlocked);
            foreach (var id in new[] { helmet, body })
                Assert.Equal(armour, smiths.Single(r => r.RowId == id).Unlocked);
            Assert.Equal(armour, smiths.Single(r => r.RowId == "MelvorBase:IronsteelBar").Unlocked);
            Assert.True(crafts.Single(r => r.RowId == "MelvorBase:SilverSapphireRing").Unlocked);
        }
    }

    [GameDataFact]
    public void Inventory_shortfall_keeps_all_84_bars_in_the_starting_bank()
    {
        const string bar = "MelvorBase:IronsteelBar";
        using var watch = SyntheticPlanner(out _, FormatTests.SyntheticSave(version: 34,
            bankItems: new Dictionary<string, int> { [bar] = 84, [IronOre] = 400, [Coal] = 900 },
            extra: new Dictionary<string, (string, byte[])>
            {
                ["MelvorBase:Smithing"] = ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(55))),
                ["MelvorBase:Astrology"] = ("Action", FormatTests.AstrologyAction("MelvorBase:Iridan", new([], ["Major2"]))),
            }));
        var (view, _) = Setup(out _, source: watch);
        var result = Wait(view, view.Start(new("sequence", Sequence: [new("item", Item: bar, Quantity: 100)])));
        Assert.True(result.Reached, result.OutOfReach);
        var part = Assert.Single(result.Parts!);
        Assert.Equal(84, part.Production!.Done);
        var line = part.Ledger!.Materials.Single(x => x.Item.Id == bar);
        Assert.Equal(84, line.Start);
        Assert.Equal(16, line.Made);
        Assert.Equal(16, line.Change);
        Assert.Equal(100, line.Start + line.Change);
    }

    [GameDataFact]
    public void A_banked_Mantis_Defender_still_requires_Defence_45_for_the_Guild()
    {
        using var watch = SyntheticPlanner(out _, ListSave(10, new() { ["MelvorBase:MantisDefender"] = 8 }));
        var (view, _) = Setup(out _, source: watch);
        var result = Wait(view, view.Start(new("skilltask", TaskId: "MelvorBase:DefenceTask164")));
        Assert.False(result.Reached);
        Assert.Contains("Defence 45", result.OutOfReach);
        Assert.Null(result.Next);
    }

    [GameDataFact]
    public void Woodcutting_counts_one_action_and_one_XP_trigger_per_felled_tree()
    {
        const string tree = "MelvorBase:OakTree";
        using var watch = SyntheticPlanner(out _, ListSave());
        var (view, _) = Setup(out _, source: watch);
        var plan = Wait(view, view.Start(new("actions", "woodcutting", Count: 7, Rows: [tree])));
        Assert.True(plan.Reached, plan.OutOfReach);
        Assert.Equal(7, plan.Stretches.Where(s => s.RowId == tree).Sum(s => s.Production!.Actions), 8);

        // The current Woodcutting potions trigger on damage. Give a separate test tool
        // a GainExperience trigger so a per-hit or per-log estimate cannot pass.
        using var data = GameData.LoadDirectory(Path.Combine(TestEnv.CacheDir!, "data"));
        data.AddPackage("""
            {"Namespace":"Test","Objects":{"Item":[{"Id":"XpTool","Capabilities":{"MelvorBase:Toolbelt":{
              "CanEquipQuantity":true,"ConsumesOn":[{"Type":"MelvorBase:GainExperience",
                "Data":{"Component":{"Entity":"MelvorBase:Woodcutting","Component":"Experience"}}}]
            }}}]}}
            """u8.ToArray());
        var calc = new CalcView(new Lookups(data, ReverseIndex.Build(data)), watch);
        var row = calc.Table("woodcutting", new Dictionary<string, string?>
        {
            ["tb:MelvorBase:WoodcuttingPotion"] = "Test:XpTool",
        })!.Rows.Single(r => r.Id == tree);
        Assert.True(row.Values["hits"] > 1);
        double trees = 3_600_000 / row.Values["interval"]!.Value / row.Values["hits"]!.Value;
        Assert.Equal(trees, row.CompletionsPerHour!.Value, 8);
        Assert.Equal(trees, row.Costs.Single(x => x.Item.Id == "Test:XpTool").PerHour, 8);
    }

    [GameDataFact]
    public void XP_tools_charge_for_successful_cooks_and_completed_rocks()
    {
        using var watch = SyntheticPlanner(out _, ListSave(10));
        var calc = new CalcView(new Lookups(TestEnv.Data, TestEnv.Index), watch);
        var cook = calc.Table("cooking", new Dictionary<string, string?>
        {
            ["tb:MelvorBase:CookingUtility1"] = "MelvorBase:DesertSpiceJar",
        })!.Rows.Single(r => r.Id == "MelvorBase:Shrimp");
        Assert.True(cook.Values["success"] is > 0 and < 1);
        Assert.Equal(cook.Values["crafts"]!.Value * cook.Values["success"]!.Value,
            cook.Costs.Single(x => x.Item.Id == "MelvorBase:DesertSpiceJar").PerHour, 8);
        var rock = calc.Table("mining", new Dictionary<string, string?>
        {
            ["tb:MelvorBase:MiningUtility1"] = "MelvorBase:ThornbackSpikedNails",
        })!.Rows.First(r => r.Unlocked && r.Values["hits"] > 1);
        Assert.Equal(rock.CompletionsPerHour!.Value,
            rock.Costs.Single(x => x.Item.Id == "MelvorBase:ThornbackSpikedNails").PerHour, 8);
    }
}
