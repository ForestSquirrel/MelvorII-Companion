// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Saves;

public sealed record EquippedSlot(string SlotId, string? ItemId, int Quantity, bool IsOccupied);

/// <summary>Worn gear and saved equipment loadouts (EquipmentComponent / ActiveEquipmentSlot.ReadFrom).</summary>
public sealed record Equipment(IReadOnlyList<EquippedSlot> Slots, IReadOnlyDictionary<string, IReadOnlyList<EquippedSlot>> Loadouts);

public static class EquipmentReader
{
    public const string CombatEntity = "MelvorBase:Combat";
    public const string ComponentId = "Equipment";

    public static Equipment? ReadEquipment(this SaveFile save)
    {
        if (!save.HasComponent(CombatEntity, ComponentId)) return null;
        using var r = save.OpenComponent(CombatEntity, ComponentId);
        var slots = ReadSlots(r);
        var loadouts = new Dictionary<string, IReadOnlyList<EquippedSlot>>(StringComparer.Ordinal);
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string loadout = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            using var rr = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
            loadouts[loadout] = ReadSlots(rr);
        }
        return new Equipment(slots, loadouts);
    }

    /// <summary>count, { slotId, region { int quantity, bool occupied, bool hasItem, [string item] } }</summary>
    private static List<EquippedSlot> ReadSlots(BinaryReader r)
    {
        int count = r.ReadInt32();
        var slots = new List<EquippedSlot>(count);
        for (int i = 0; i < count; i++)
        {
            string slot = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            using var rr = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
            int quantity = rr.ReadInt32();
            bool occupied = rr.ReadBoolean();
            string? item = rr.ReadBoolean() ? rr.ReadString() : null;
            slots.Add(new EquippedSlot(slot, item, item is null ? 0 : quantity, item is not null && occupied));
        }
        return slots;
    }
}
