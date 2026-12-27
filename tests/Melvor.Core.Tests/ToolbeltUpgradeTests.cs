// SPDX-License-Identifier: MIT
using Melvor.Calc.World;

namespace Melvor.Core.Tests;

public class ToolbeltUpgradeTests
{
    [GameDataFact]
    public void Tools_for_the_skill_s_slots_are_upgrades_and_buying_one_equips_it()
    {
        var world = new WorldSnapshot();
        var src = new ToolbeltUpgrades(TestEnv.Data);
        var list = src.Available(world, "MelvorBase:Woodcutting");
        Assert.NotEmpty(list);
        Assert.All(list, u => Assert.StartsWith("toolbelt:", u.Id));
        Assert.Contains(list, u => u.Name.StartsWith("Bushy Axe", StringComparison.Ordinal));
        var u = list.First(u => u.Name.StartsWith("Bushy Axe", StringComparison.Ordinal));
        var after = Upgrades.Buy(world, u);
        Assert.Contains(after.Toolbelts["MelvorBase:Woodcutting"].Values, t => t.Item.EndsWith("BushyAxe", StringComparison.Ordinal));
        Assert.DoesNotContain(src.Available(after, "MelvorBase:Woodcutting"), x => x.Id == u.Id);
        Assert.Equal(0, after.ShopPurchases.GetValueOrDefault(u.Id));
    }

    [GameDataFact]
    public void Replacing_a_stack_on_the_toolbelt_does_not_create_spare_stock()
    {
        const string skill = "MelvorBase:Thieving", slot = "MelvorBase:ThievingTool";
        const string picks = "MelvorBase:Lockpick", key = "MelvorBase:ThugChestKey";
        var src = new ToolbeltUpgrades(TestEnv.Data);
        var world = new WorldSnapshot
        {
            Toolbelts = WorldSnapshot.Empty<System.Collections.Immutable.ImmutableSortedDictionary<string, ToolSlot>>()
                .Add(skill, WorldSnapshot.Empty<ToolSlot>().Add(slot, new ToolSlot(picks, 1073))),
        };
        var equip = src.Available(world, skill).Single(u => u.Items.ContainsKey(key));

        foreach (int available in new[] { 1073, 0 }) // carried, or set aside for a from-scratch goal
        {
            var before = world with { Bank = world.Bank.Add(key, new Flow(1)).Add(picks, new Flow(available)) };
            var after = Upgrades.Buy(before, equip);
            Assert.Equal(new ToolSlot(key, 1), after.Toolbelts[skill][slot]);
            Assert.Equal(0, after.Bank[key].Value);
            Assert.Equal(available, after.Bank[picks].Value);
        }

        // A reusable tool, by contrast, goes back into the bank.
        const string other = "MelvorBase:RanchersChestKey";
        var swapped = Upgrades.Buy(world.WithToolbelt(skill, new Dictionary<string, string?> { [slot] = other }), equip);
        Assert.Equal(1, swapped.Bank[other].Value);
    }
}
