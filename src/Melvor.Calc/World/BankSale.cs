// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Core.Data;

namespace Melvor.Calc.World;

/// <summary>A requested bank sale. Only an executable order has a projected wallet and ending snapshot.</summary>
public sealed record BankSale(long UnitGp, long Available, bool Locked, WorldSnapshot? End = null, GoldFlow? Gold = null)
{
    private static string SoldKey(string item) =>
        "MelvorBase:BankItemSold" + WorldSnapshot.StatisticKeySeparator + item;

    /// <summary>Both single and bulk sales increment this counter. Spending, eating or moving stock does not.</summary>
    public static double Sold(WorldSnapshot world, string item) => world.Statistics.GetValueOrDefault(SoldKey(item));

    /// <summary>Sell only whole, unreserved copies in the bank. Save snapshots contain bank stock alone.
    /// The planning view adds equipment to the bank for use as supplies.</summary>
    public static BankSale Plan(GameData data, WorldSnapshot w, string item, int quantity, long keep = 0, bool includesEquipped = false)
    {
        long price = WorldGold.SellGp(data, item, w.Modifiers(data));
        // BankInventoryComponent.AddQuantity reapplies a remembered lock to the next stack.
        // SellItemOptions disables the button even when the planner allows crafting with locked inputs.
        if (w.LockedBank.ContainsKey(item) || w.EmptyBankLocks.Contains(item)) return new(price, 0, true);
        long equipped = includesEquipped
            ? WorldSims.EquippedSupplies(data, w).Where(s => s.Item == item).Sum(s => (long)s.Quantity) : 0;
        long extra = Math.Max(0, keep - w.ReservedBank.GetValueOrDefault(item));
        var stock = w.Bank.GetValueOrDefault(item);
        long available = (long)Math.Max(0, Math.Floor(stock.Value - equipped - extra));
        if (quantity <= 0 || price <= 0 || quantity > available) return new(price, available, false);

        var wallet = w.Currencies.GetValueOrDefault(UnitCosts.Gold);
        // ItemSaleComponent.SellItem saturates the multiplication. The wallet also limits its credit.
        long total = price > long.MaxValue / quantity ? long.MaxValue : price * quantity;
        double credit = Math.Min(total, Math.Max(0, long.MaxValue - wallet.Value));
        string revenue = "MelvorBase:BankCurrencyFromSale" + WorldSnapshot.StatisticKeySeparator + UnitCosts.Gold;
        var end = w with
        {
            Bank = stock.Value == quantity && stock.Rate == 0 ? w.Bank.Remove(item)
                : w.Bank.SetItem(item, stock with { Value = stock.Value - quantity }),
            Currencies = w.Currencies.SetItem(UnitCosts.Gold, wallet with { Value = wallet.Value + credit }),
            Statistics = w.Statistics.SetItem(SoldKey(item), Sold(w, item) + quantity)
                .SetItem(revenue, w.Statistics.GetValueOrDefault(revenue) + credit),
        };
        return new(price, available, false, end, new(wallet.Value, credit, 0, wallet.Value + credit));
    }
}
