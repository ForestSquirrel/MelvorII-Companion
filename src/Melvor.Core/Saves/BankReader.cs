// SPDX-License-Identifier: MIT
namespace Melvor.Core.Saves;

public static class BankReader
{
    public const string BankEntity = "MelvorBase:Bank";
    public const string InventoryComponent = "Inventory";

    /// <summary>CurrencyWalletComponent stores Int64 quantities followed by currency IDs.</summary>
    public static Dictionary<string, long> ReadWallet(this SaveFile save)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!save.HasComponent(BankEntity, "Wallet")) return result;
        using var r = save.OpenComponent(BankEntity, "Wallet");
        int count = r.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            long amount = r.ReadInt64();
            result[r.ReadString()] = amount;
        }
        return result;
    }

    internal static void ReadStacks(BinaryReader r, int version, Dictionary<string, long> totals,
        Dictionary<string, long>? locked = null, ISet<string>? lockedItems = null)
    {
        // StackableInventory.ReadFrom
        r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); // MaxStacks, MinStackQuantity, MaxStackQuantity
        r.ReadBoolean(); r.ReadBoolean();            // AllowStackCombining, AllowSameItemStacks
        int stacks = r.ReadInt32();
        for (int s = 0; s < stacks; s++)
        {
            int quantity = r.ReadInt32();
            r.ReadBoolean(); // IsPlaceholder
            bool isLocked = version >= SaveFile.VersionAlpha0_4_4 && r.ReadBoolean();
            string item = r.ReadString();
            if (isLocked) lockedItems?.Add(item);
            if (isLocked && quantity > 0 && locked is not null) locked[item] = locked.GetValueOrDefault(item) + quantity;
            totals[item] = totals.GetValueOrDefault(item) + quantity;
        }
    }

    /// <summary>
    /// Item id → total quantity in the bank (BankInventoryComponent.ReadFrom → tabs →
    /// StackableInventory.ReadFrom). The placeholder flag only means "keep the slot when it reaches
    /// 0" (StackableInventory removes a stack at MinStackQuantity unless IsPlaceholder); the quantity
    /// is always real, so it is counted as-is.
    /// </summary>
    public static Dictionary<string, long> ReadBank(this SaveFile save, string componentId = InventoryComponent) =>
        ReadBank(save, out _, componentId);

    /// <summary>Totals include locked items. The second map counts positive locked quantities.
    /// The optional set also receives locks on placeholders and absent stacks.</summary>
    public static Dictionary<string, long> ReadBank(this SaveFile save, out Dictionary<string, long> locked,
        string componentId = InventoryComponent, ISet<string>? lockedItems = null)
    {
        locked = new(StringComparer.Ordinal);
        using var r = save.OpenComponent(BankEntity, componentId);
        r.ReadInt32(); // DefaultNewItemTab
        int tabs = r.ReadInt32();
        var totals = new Dictionary<string, long>(StringComparer.Ordinal);
        for (int t = 0; t < tabs; t++)
        {
            ReadStacks(r, save.Version, totals, locked, lockedItems);
            // BankTabInventory.ReadFrom: label, associated tags (Alpha0_8_0+), then an optional
            // tab icon item (Alpha0_11_7+: bool hasIcon, item id)
            r.ReadString();
            if (save.Version >= SaveFile.VersionAlpha0_8_0)
            {
                int tags = r.ReadInt32();
                for (int i = 0; i < tags; i++) { r.ReadBoolean(); r.ReadBoolean(); r.ReadString(); }
            }
            if (save.Version >= SaveFile.VersionAlpha0_11_7 && r.ReadBoolean()) r.ReadString(); // IconItem
        }
        // BankInventoryComponent also remembers locks by item, even if a
        // stack has disappeared. Only an existing positive quantity can be
        // reserved. The tab data alone is sufficient for a stack lock.
        if (componentId == InventoryComponent && r.BaseStream.Position < r.BaseStream.Length)
        {
            if (save.Version is >= SaveFile.VersionAlpha0_4_5 and < SaveFile.VersionAlpha0_9_0) r.ReadInt32();
            if (save.Version >= SaveFile.VersionAlpha0_5_0)
            {
                int count = r.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string item = r.ReadString();
                    lockedItems?.Add(item);
                    if (totals.GetValueOrDefault(item) is > 0 and var quantity) locked[item] = quantity;
                }
            }
        }
        return totals;
    }
}
