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
}
