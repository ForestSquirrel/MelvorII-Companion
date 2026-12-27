// SPDX-License-Identifier: MIT
using Melvor.Core.Progress;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>Ring Slot 2 and the combat utility slots are locked until the save unlocks them.</summary>
public class SlotUnlockTests
{
    [GameDataFact]
    public void A_fresh_save_has_ring_slot_2_and_both_utility_slots_locked()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var state = new PlayerState(GuildRankRequirementTests.Empty(), TestEnv.Data);
        string? Locked(string type, string id) => lk.SlotLocked(TestEnv.Data.Get(type, id)!, state);

        Assert.Contains("150", Locked("EquipmentSlot", "MelvorBase:RingSlot2"));
        Assert.NotNull(Locked("ToolbeltSlot", "MelvorBase:CombatUtility1"));
        Assert.NotNull(Locked("ToolbeltSlot", "MelvorBase:CombatUtility2"));
        Assert.Null(Locked("EquipmentSlot", "MelvorBase:RingSlot1"));
        Assert.Null(Locked("ToolbeltSlot", "MelvorBase:CombatPotion"));
        // No save: nothing is locked.
        Assert.Null(lk.SlotLocked(TestEnv.Data.Get("EquipmentSlot", "MelvorBase:RingSlot2")!, null));
    }
}
