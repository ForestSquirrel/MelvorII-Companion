// SPDX-License-Identifier: MIT
using System.Collections.Immutable;
using System.Text;

namespace Melvor.Core.Saves;

/// <summary>
/// A farming plot's state (FarmingPlotState) and, when planted, the recipe and its timer (60 ticks a second). The
/// plot's settings (watered, automation, selected recipe and compost) and, for a grown or regrowing plant, the regrows
/// left and the product waiting to be harvested.
/// </summary>
public sealed record FarmingPlotSave(string Plot, int State, string? Recipe, int WaitTicks, long TicksLeft)
{
    public const int Locked = 0, Empty = 1, Growing = 2, Grown = 3, Regrowing = 4, ProvidingBonus = 5;

    public bool Watered { get; init; }
    public bool AutoPlant { get; init; }
    public bool AutoHarvest { get; init; }
    public bool AutoCompost { get; init; }
    public bool AutoWater { get; init; }
    /// <summary>The recipe the plot plants next (by hand or auto-plant).</summary>
    public string? Selected { get; init; }
    public string? SelectedCompost { get; init; }
    /// <summary>The compost on the plot now.</summary>
    public string? Compost { get; init; }
    /// <summary>Regrows left after the harvest (Grown) or after the regrow in progress (Regrowing); -1 otherwise.</summary>
    public int RegrowsLeft { get; init; } = -1;
    /// <summary>A grown plot's product waiting for the harvest (before the doubling roll).</summary>
    public string? Product { get; init; }
    public int ProductQuantity { get; init; }
    /// <summary>When the plot's running timer fires (save time + ticks left); null when nothing is timed or it is paused.</summary>
    public DateTime? Due { get; init; }
}

/// <summary>Ingredients already deposited in the mill are separate from bank stock. A stopped mill has no due time.</summary>
public sealed record GrainMillSave(string? Recipe, DateTime? Due, ImmutableSortedDictionary<string, long> Storage);

public static class FarmingReader
{
    public const string FarmingEntity = "MelvorBase:Farming";
    public const string ComponentId = "Passive";

    public static GrainMillSave? ReadGrainMill(this SaveFile save)
    {
        if (!save.HasComponent(FarmingEntity, "GrainMill") || !save.HasComponent(FarmingEntity, "GrainMillInventory"))
            return null;
        try
        {
            using var r = save.OpenComponent(FarmingEntity, "GrainMill");
            bool active = r.ReadBoolean();
            r.ReadBoolean(); // TickTimer.AutoRestart
            bool running = r.ReadInt32() == 2;
            r.ReadInt32(); // full interval in ticks
            long left = Math.Max(0, r.ReadInt32());
            string? recipe = r.ReadBoolean() ? r.ReadString() : null;
            // Legacy ReadyToCollect follows. It isn't mill storage or a new batch.
            using var inventory = save.OpenComponent(FarmingEntity, "GrainMillInventory");
            var storage = new Dictionary<string, long>(StringComparer.Ordinal);
            BankReader.ReadStacks(inventory, save.Version, storage);
            DateTime? due = active && running && recipe is not null
                ? save.Header.UtcTimestamp.AddTicks(left * TimeSpan.TicksPerSecond / 60) : null;
            return new(recipe, due, storage.ToImmutableSortedDictionary(StringComparer.Ordinal));
        }
        catch (EndOfStreamException) { return null; }
    }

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
                var read = ReadPlot(plot, region, now, out bool running);
                if (running) read = read with { Due = save.Header.UtcTimestamp.AddTicks(read.TicksLeft * TimeSpan.TicksPerSecond / 60) };
                result.Add(read);
            }
        }
        catch (EndOfStreamException) { /* keep what was read */ }
        return result;
    }

    private static FarmingPlotSave ReadPlot(string plot, byte[] region, long now, out bool running)
    {
        running = false;
        using var p = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
        try
        {
            bool watered = p.ReadBoolean(), autoPlant = p.ReadBoolean(), autoHarvest = p.ReadBoolean(), autoCompost = p.ReadBoolean(), autoWater = p.ReadBoolean();
            string? selected = p.ReadBoolean() ? p.ReadString() : null;
            string? selectedCompost = p.ReadBoolean() ? p.ReadString() : null;
            string? compost = p.ReadBoolean() ? p.ReadString() : null;
            int state = p.ReadInt32();
            FarmingPlotSave With(FarmingPlotSave x) => x with
            {
                Watered = watered, AutoPlant = autoPlant, AutoHarvest = autoHarvest, AutoCompost = autoCompost, AutoWater = autoWater,
                Selected = selected, SelectedCompost = selectedCompost, Compost = compost,
            };
            if (state is not (FarmingPlotSave.Growing or FarmingPlotSave.Regrowing or FarmingPlotSave.ProvidingBonus or FarmingPlotSave.Grown))
                return With(new FarmingPlotSave(plot, state, null, 0, 0));
            string recipe = p.ReadString();
            if (state == FarmingPlotSave.Grown)
            {
                // GrownState: recipe, ItemQuantity { int quantity, item id }, int regrows remaining.
                int qty = p.ReadInt32();
                string item = p.ReadString();
                int regrows = p.ReadInt32();
                return With(new FarmingPlotSave(plot, state, recipe, 0, 0)) with { Product = item, ProductQuantity = qty, RegrowsLeft = regrows };
            }
            p.ReadBoolean();
            int timerState = p.ReadInt32();
            int wait = p.ReadInt32();
            long scheduled = p.ReadInt64();
            int paused = p.ReadInt32();
            running = timerState == 2;
            long left = running ? Math.Max(0, scheduled - now) : paused;
            var read = With(new FarmingPlotSave(plot, state, recipe, wait, left));
            // RegrowingState writes the regrows remaining after its timer.
            if (state == FarmingPlotSave.Regrowing) read = read with { RegrowsLeft = p.ReadInt32() };
            return read;
        }
        catch (EndOfStreamException) { return new FarmingPlotSave(plot, -1, null, 0, 0); }
    }
}
