// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Saves;

public static class WoodcuttingReader
{
    public const string WoodcuttingEntity = "MelvorBase:Woodcutting";

    /// <summary>
    /// Overgrowth stacks per tree: recipe id → (effect id → stacks left). WoodcuttingActionComponent.WriteTo:
    /// bool IsStarted, TickTimer { bool, int, int, int }, bool hasCutting [recipe], int trees × { recipe, region
    /// WoodcuttingTree { int health, int effects × { effect id, region ActiveOvergrowthEffect { int stacks } },
    /// bool hidden } }, bool showHidden. Trees without stacks are left out. A truncated layout yields what was read.
    /// </summary>
    public static Dictionary<string, Dictionary<string, int>> ReadOvergrowth(this SaveFile save)
    {
        var result = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        if (!save.HasComponent(WoodcuttingEntity, "Action")) return result;
        try
        {
            using var r = save.OpenComponent(WoodcuttingEntity, "Action");
            r.ReadBoolean();                                 // ActionComponent.IsStarted
            r.ReadBoolean(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); // ActionTimer
            if (r.ReadBoolean()) r.ReadString();             // tree being cut
            int trees = r.ReadInt32();
            for (int i = 0; i < trees; i++)
            {
                string recipe = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                using var t = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
                t.ReadInt32();                               // current health
                int effects = t.ReadInt32();
                for (int e = 0; e < effects; e++)
                {
                    string effect = t.ReadString();
                    byte[] er = t.ReadBytes(t.ReadInt32());
                    if (er.Length < 4) continue;
                    int stacks = BitConverter.ToInt32(er, 0);
                    if (stacks <= 0) continue;
                    if (!result.TryGetValue(recipe, out var map)) result[recipe] = map = new Dictionary<string, int>(StringComparer.Ordinal);
                    map[effect] = stacks;
                }
            }
        }
        catch (EndOfStreamException) { /* keep what was read */ }
        return result;
    }
}
