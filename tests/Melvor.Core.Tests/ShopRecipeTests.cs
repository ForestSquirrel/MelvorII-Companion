// SPDX-License-Identifier: MIT
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>Shop purchases as planner recipes: only what the shop lists, with every item and currency cost.</summary>
public class ShopRecipeTests
{
    private static Lookups Lk() => new(TestEnv.Data, TestEnv.Index);

    // The data still holds "Cowhide" (and raw dragonhides, old tools…) as ShopPurchase objects, but
    // ShopEntityConfig.Purchases doesn't list them: the game never shows them.
    [GameDataFact]
    public void Purchases_the_shop_does_not_list_are_unavailable()
    {
        var lk = Lk();
        Assert.NotNull(lk.Locations.UnavailableReason("ShopPurchase", "MelvorBase:Cowhide"));
        Assert.Null(lk.Locations.UnavailableReason("ShopPurchase", "MelvorBase:TanBlueDragonhide"));
        Assert.DoesNotContain(ItemRecipes.For(lk, "MelvorBase:Cowhide", null), r => r.Kind == "shop");
    }

    [GameDataFact]
    public void Tanning_takes_hides_and_gold()
    {
        var r = Assert.Single(ItemRecipes.For(Lk(), "MelvorBase:BlueDragonhideLeather", null), x => x.Kind == "shop");
        Assert.Equal(1, r.Costs["MelvorBase:Cowhide"]);
        Assert.Equal(1, r.Costs["MelvorBase:BlueDragonhide"]);
        Assert.Equal(80, r.Currencies["MelvorBase:GoldPieces"]);
    }
}
