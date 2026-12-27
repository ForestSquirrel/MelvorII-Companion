// SPDX-License-Identifier: MIT
namespace Melvor.Core.Saves;

/// <summary>
/// One skill entity's timed rare event state (component "RareEvents"; FINDINGS.md §13): the 60 s roll timer
/// and the active aurora, if any. The timer only runs while that skill is trained.
/// </summary>
/// <param name="EventId">Active RareBonusesEvent id (e.g. MelvorBase:WoodcuttingAurora), or null when none is active.</param>
/// <param name="ChargesLeft">Charges left on the active event (one is spent per timer fire, i.e. per 60 s of skilling).</param>
/// <param name="TimerRunning">TickTimer State == Running (the skill is being trained).</param>
/// <param name="TicksLeft">Ticks until the next timer fire (60 ticks per second).</param>
public sealed record RareEventsState(string EntityId, string? EventId, bool IsActivated, int ChargesLeft,
    bool TimerRunning, int WaitTicks, int TicksLeft);

public static class RareEventsReader
{
    public const string ComponentId = "RareEvents";
    private const int TickTimerRunning = 2; // TickTimerState: Stopped = 0, Paused = 1, Running = 2

    /// <summary>
    /// RareEventsComponent.ReadFrom per entity that has the component: TickTimer { bool AutoRestart, int State,
    /// int waitTicks, int ticksLeft }, bool hasActive, [event id string, region ActiveRareBonusesEvent
    /// { bool IsActivated, int ChargesLeft }].
    /// </summary>
    public static List<RareEventsState> ReadRareEvents(this SaveFile save)
    {
        var result = new List<RareEventsState>();
        foreach (var (entity, components) in save.Entities)
        {
            if (!components.ContainsKey(ComponentId)) continue;
            try
            {
                using var r = save.OpenComponent(entity, ComponentId);
                r.ReadBoolean();
                int state = r.ReadInt32(), wait = r.ReadInt32(), left = r.ReadInt32();
                string? id = null;
                bool activated = false;
                int charges = 0;
                if (r.ReadBoolean())
                {
                    id = r.ReadString();
                    int len = r.ReadInt32();
                    if (len >= 5) { activated = r.ReadBoolean(); charges = r.ReadInt32(); }
                }
                result.Add(new RareEventsState(entity, id, activated, charges, state == TickTimerRunning, wait, left));
            }
            catch (EndOfStreamException) { /* truncated component: skip this entity */ }
        }
        return result;
    }
}
