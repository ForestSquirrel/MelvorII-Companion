// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Saves;

/// <summary>One slayer master's state: the enemy to kill (null: no task), how many, how far along.</summary>
public sealed record SlayerTask(string MasterId, string? EnemyId, int Length, int Progress, bool Extended, bool AutoSlayer,
    IReadOnlyList<string> BlockedEnemies);

/// <summary>Active slayer tasks (entity MelvorBase:Slayer, component "Tasks"; FINDINGS.md §14).</summary>
public static class SlayerReader
{
    public const string SlayerEntity = "MelvorBase:Slayer";
    public const string ComponentId = "Tasks";

    /// <summary>
    /// SlayerTasksComponent.ReadFrom: count × { master, region ActiveSlayerMaster }, bool hasRecent, [recent master].
    /// ActiveSlayerMaster.ReadFrom: bool hasTask, [enemy], int length, int progress, bool extended, bool auto,
    /// count × { slot id, region { bool unlocked, bool hasBlocked, [enemy] } }.
    /// </summary>
    public static List<SlayerTask> ReadSlayerTasks(this SaveFile save)
    {
        var result = new List<SlayerTask>();
        if (!save.HasComponent(SlayerEntity, ComponentId)) return result;
        using var r = save.OpenComponent(SlayerEntity, ComponentId);
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string master = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            using var m = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
            string? enemy = m.ReadBoolean() ? m.ReadString() : null;
            int length = m.ReadInt32(), progress = m.ReadInt32();
            bool extended = m.ReadBoolean(), auto = m.ReadBoolean();
            var blocked = new List<string>();
            int slots = m.ReadInt32();
            for (int s = 0; s < slots; s++)
            {
                m.ReadString();
                byte[] slot = m.ReadBytes(m.ReadInt32());
                using var b = new BinaryReader(new MemoryStream(slot), Encoding.UTF8);
                b.ReadBoolean();
                if (b.ReadBoolean()) blocked.Add(b.ReadString());
            }
            result.Add(new SlayerTask(master, enemy, length, progress, extended, auto, blocked));
        }
        return result;
    }

    /// <summary>Enemy id → the masters whose current task it is (SlayerTasksComponent.HasTaskForEnemy).</summary>
    public static Dictionary<string, List<SlayerTask>> SlayerTaskEnemies(this IEnumerable<SlayerTask> tasks) =>
        tasks.Where(t => t.EnemyId is not null).GroupBy(t => t.EnemyId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
}
