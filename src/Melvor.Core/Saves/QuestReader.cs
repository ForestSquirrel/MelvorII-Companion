// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Saves;

/// <summary>ActiveQuest.State: QuestCompleteCondition is met only at Claimed.</summary>
public enum QuestState { Unstarted, InProgress, Completed, Claimed }

/// <summary>ActiveQuestStep / ActiveQuestTask state.</summary>
public enum QuestStepState { Inactive, Active, Complete }

/// <summary>One quest's progress: its state, each step's state and each step's task states (by id).</summary>
public sealed record QuestProgress(
    QuestState State,
    IReadOnlyDictionary<string, QuestStepState> Steps,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, QuestStepState>> Tasks);

public static class QuestReader
{
    public const string Entity = "MelvorBase:Quests";
    public const string Component = "Quests";

    /// <summary>
    /// QuestsComponent.ReadFrom: count × { quest, region ActiveQuest }. ActiveQuest: int state,
    /// count × { step id, region { count × { task id, region ActiveQuestTask }, bool visible, int state } }.
    /// ActiveQuestTask ends with its int state (goals, visible, costs met, [goals confirmed] before it),
    /// so the task state is read as the region's last 4 bytes.
    /// </summary>
    public static Dictionary<string, QuestProgress> ReadQuests(this SaveFile save)
    {
        var result = new Dictionary<string, QuestProgress>(StringComparer.Ordinal);
        if (!save.HasComponent(Entity, Component)) return result;
        using var r = save.OpenComponent(Entity, Component);
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string quest = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            try { result[quest] = ReadQuest(region); }
            catch (EndOfStreamException) { /* unknown layout: leave this quest unread */ }
        }
        return result;
    }

    private static QuestProgress ReadQuest(byte[] region)
    {
        using var q = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
        var state = (QuestState)q.ReadInt32();
        var steps = new Dictionary<string, QuestStepState>(StringComparer.Ordinal);
        var tasks = new Dictionary<string, IReadOnlyDictionary<string, QuestStepState>>(StringComparer.Ordinal);
        int ns = q.ReadInt32();
        for (int s = 0; s < ns; s++)
        {
            string stepId = q.ReadString();
            byte[] stepRegion = q.ReadBytes(q.ReadInt32());
            using var st = new BinaryReader(new MemoryStream(stepRegion), Encoding.UTF8);
            var taskStates = new Dictionary<string, QuestStepState>(StringComparer.Ordinal);
            int nt = st.ReadInt32();
            for (int t = 0; t < nt; t++)
            {
                string taskId = st.ReadString();
                byte[] taskRegion = st.ReadBytes(st.ReadInt32());
                if (taskRegion.Length >= 4) taskStates[taskId] = (QuestStepState)BitConverter.ToInt32(taskRegion, taskRegion.Length - 4);
            }
            st.ReadBoolean(); // visible
            steps[stepId] = (QuestStepState)st.ReadInt32();
            tasks[stepId] = taskStates;
        }
        return new QuestProgress(state, steps, tasks);
    }
}
