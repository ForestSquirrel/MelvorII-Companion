using System.Text;

namespace Melvor.Core.Saves;

/// <summary>A farming plot's state (FarmingPlotState) and, when planted, the recipe and its timer.</summary>
public sealed record FarmingPlotSave(string Plot, int State, string? Recipe, int WaitTicks, long TicksLeft)
{
    public const int Locked = 0, Empty = 1, Growing = 2, Grown = 3, Regrowing = 4, ProvidingBonus = 5;
}

public static class FarmingReader
{
    public const string FarmingEntity = "MelvorBase:Farming";
    public const string ComponentId = "Passive";

    /// <summary>
    /// FarmingPassiveComponent.WriteTo: bool hasCategory [category id], TimerQueue { long CurrentTick }, int plots ×
    /// { plot id, region ActiveFarmingPlot { 5 × bool (watered, auto plant/harvest/compost/water), bool [selected
    /// recipe], bool [selected compost], bool [current compost], int state, state data } }. Growing, Regrowing and
    /// ProvidingBonus write { recipe id, QueuedTimer { bool, int state, int waitTicks, long scheduledTick, int
    /// pausedTicksLeft } }; Grown writes the recipe first too. Ticks left = scheduled − current (running) or the
    /// paused count. A truncated layout yields what was read.
    /// </summary>
    public static List<FarmingPlotSave> ReadFarmingPlots(this SaveFile save)
    {
        var result = new List<FarmingPlotSave>();
        if (!save.HasComponent(FarmingEntity, ComponentId)) return result;
        try
        {
            using var r = save.OpenComponent(FarmingEntity, ComponentId);
            if (r.ReadBoolean()) r.ReadString();
            long now = r.ReadInt64();
            int plots = r.ReadInt32();
            for (int i = 0; i < plots; i++)
            {
                string plot = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                result.Add(ReadPlot(plot, region, now));
            }
        }
        catch (EndOfStreamException) { /* keep what was read */ }
        return result;
    }

    private static FarmingPlotSave ReadPlot(string plot, byte[] region, long now)
    {
        using var p = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
        try
        {
            for (int k = 0; k < 5; k++) p.ReadBoolean();
            for (int k = 0; k < 3; k++) if (p.ReadBoolean()) p.ReadString();
            int state = p.ReadInt32();
            if (state is not (FarmingPlotSave.Growing or FarmingPlotSave.Regrowing or FarmingPlotSave.ProvidingBonus or FarmingPlotSave.Grown))
                return new FarmingPlotSave(plot, state, null, 0, 0);
            string recipe = p.ReadString();
            if (state == FarmingPlotSave.Grown) return new FarmingPlotSave(plot, state, recipe, 0, 0);
            p.ReadBoolean();
            int timerState = p.ReadInt32();
            int wait = p.ReadInt32();
            long scheduled = p.ReadInt64();
            int paused = p.ReadInt32();
            long left = timerState == 2 ? Math.Max(0, scheduled - now) : paused;
            return new FarmingPlotSave(plot, state, recipe, wait, left);
        }
        catch (EndOfStreamException) { return new FarmingPlotSave(plot, -1, null, 0, 0); }
    }
}
