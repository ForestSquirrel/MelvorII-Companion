// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Saves;

/// <summary>An animal in an enclosure (ActiveRanchingAnimal): its care state, current variant and age in ticks.</summary>
public sealed record RanchingAnimalSave(string Animal, bool Sick, double Hunger, double Safety, double Satisfaction, bool WantsPets,
    int PetCount, string? Variant, IReadOnlyList<string> TreatsGiven, double LifespanTicks, double VariantTicks)
{
    /// <summary>When the enclosure's minute timer uses the last lifespan tick.</summary>
    public DateTime? DiesAt { get; init; }

    /// <summary>When the child grows up (its adult variant is rolled): the save's time plus its variant ticks. Null once adult.</summary>
    public DateTime? GrowsAt { get; init; }

    /// <summary>When another pet can advance the Guild counter. A request already due is in WantsPets.</summary>
    public DateTime? WantsPetsAt { get; init; }
    public double PetTicks { get; init; }
}

/// <summary>
/// The four Ranching timers all pastures share (RanchingPassiveComponent): maintenance, food, products and treats, as the
/// clock time each next fires (null when stopped).
/// </summary>
public sealed record RanchingClockSave(DateTime? Maintenance, DateTime? Food, DateTime? Product, DateTime? Treat);

/// <summary>A pasture (ranching land) the save holds: bought or not, its enclosure (when built), upgrades and animals.</summary>
public sealed record RanchingLandSave(string Land, bool Purchased, string? Enclosure, double Maintenance,
    IReadOnlyList<RanchingAnimalSave> Animals, IReadOnlyList<string> AutoBuy, IReadOnlyList<string> Upgrades)
{
    /// <summary>First minute boundary after this save. Each enclosure has its own phase.</summary>
    public DateTime? AnimalTick { get; init; }
}

public static class RanchingReader
{
    public const string RanchingEntity = "MelvorBase:Ranching";
    public const string ComponentId = "Passive";

    /// <summary>
    /// RanchingPassiveComponent.WriteTo: 4 × TickTimer { bool, int state, int wait, int left } (maintenance, food, product,
    /// treat), 9 × bool (tutorials), TimerQueue { long }, int lands × { land id, region ActiveRanchingLand { bool purchased,
    /// bool hasEnclosure, [enclosure id, region ActiveRanchingEnclosure { QueuedTimer breed { bool, int, int, long, int },
    /// double maintenance, int animals × { animal id, region ActiveRanchingAnimal }, int × auto-buy animal id, QueuedTimer,
    /// int × upgrade id }] } }. Animal: bool sick, double hunger, safety, satisfaction, bool wants pets, int pet count,
    /// variant id, int × { bool given, treat item id }, double lifespan, variant, pet ticks. A truncated layout yields what was read.
    /// </summary>
    public static List<RanchingLandSave> ReadRanching(this SaveFile save)
    {
        var at = save.Header.UtcTimestamp;
        var result = new List<RanchingLandSave>();
        if (!save.HasComponent(RanchingEntity, ComponentId)) return result;
        try
        {
            using var r = save.OpenComponent(RanchingEntity, ComponentId);
            for (int t = 0; t < 4; t++) { r.ReadBoolean(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); }
            for (int t = 0; t < 9; t++) r.ReadBoolean();
            long tick = r.ReadInt64();
            int lands = r.ReadInt32();
            for (int i = 0; i < lands; i++)
            {
                string land = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                if (ReadLand(land, region, at, tick) is { } l) result.Add(l);
            }
        }
        catch (EndOfStreamException) { /* keep what was read */ }
        return result;
    }

    /// <summary>The four shared timers: each TickTimer { bool, int state (2 running), int wait ticks, int ticks left } at 60 ticks a second.</summary>
    public static RanchingClockSave? ReadRanchingClock(this SaveFile save)
    {
        if (!save.HasComponent(RanchingEntity, ComponentId)) return null;
        try
        {
            using var r = save.OpenComponent(RanchingEntity, ComponentId);
            var due = new DateTime?[4];
            for (int t = 0; t < 4; t++)
            {
                r.ReadBoolean();
                int state = r.ReadInt32();
                r.ReadInt32();
                int left = r.ReadInt32();
                due[t] = state == RunningState ? save.Header.UtcTimestamp.AddTicks(left * TimeSpan.TicksPerSecond / 60) : null;
            }
            return new RanchingClockSave(due[0], due[1], due[2], due[3]);
        }
        catch (EndOfStreamException) { return null; }
    }

    /// <summary>TickTimerState.Running.</summary>
    private const int RunningState = 2;

    private static RanchingLandSave? ReadLand(string land, byte[] region, DateTime at, long tick)
    {
        using var p = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
        try
        {
            bool purchased = p.ReadBoolean();
            if (!p.ReadBoolean()) return new RanchingLandSave(land, purchased, null, 0, [], [], []);
            string enclosure = p.ReadString();
            using var e = new BinaryReader(new MemoryStream(p.ReadBytes(p.ReadInt32())), Encoding.UTF8);
            ReadQueuedTimer(e); // breeding
            double maintenance = e.ReadDouble();
            var animals = new List<RanchingAnimalSave>();
            int n = e.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string animal = e.ReadString();
                animals.Add(ReadAnimal(animal, e.ReadBytes(e.ReadInt32())));
            }
            var autoBuy = new List<string>();
            int nb = e.ReadInt32();
            for (int i = 0; i < nb; i++) autoBuy.Add(e.ReadString());
            // TimerQueue.Tick increments CurrentTick before firing due
            // timers. The first minute is usually already partly elapsed.
            DateTime? first = ReadQueuedTimer(e) is { } scheduled
                ? at.AddTicks(Math.Max(1L, scheduled - tick) * TimeSpan.TicksPerSecond / 60) : null;
            DateTime? Due(double minutes) => minutes > 0 ? first?.AddMinutes(Math.Ceiling(minutes) - 1) : null;
            for (int i = 0; i < animals.Count; i++)
            {
                var a = animals[i];
                animals[i] = a with
                {
                    DiesAt = Due(a.LifespanTicks), GrowsAt = Due(a.VariantTicks),
                    WantsPetsAt = a.WantsPets ? null : Due(a.PetTicks),
                };
            }
            var upgrades = new List<string>();
            int nu = e.ReadInt32();
            for (int i = 0; i < nu; i++) upgrades.Add(e.ReadString());
            return new RanchingLandSave(land, purchased, enclosure, maintenance, animals, autoBuy, upgrades) { AnimalTick = first };
        }
        catch (EndOfStreamException) { return null; }
    }

    private static long? ReadQueuedTimer(BinaryReader r)
    {
        r.ReadBoolean();
        int state = r.ReadInt32();
        r.ReadInt32();
        long scheduled = r.ReadInt64();
        r.ReadInt32();
        return state == RunningState ? scheduled : null;
    }

    private static RanchingAnimalSave ReadAnimal(string animal, byte[] region)
    {
        using var a = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
        bool sick = a.ReadBoolean();
        double hunger = a.ReadDouble(), safety = a.ReadDouble(), satisfaction = a.ReadDouble();
        bool wantsPets = a.ReadBoolean();
        int pets = a.ReadInt32();
        string variant = a.ReadString();
        var treats = new List<string>();
        int nt = a.ReadInt32();
        for (int i = 0; i < nt; i++)
        {
            bool given = a.ReadBoolean();
            string item = a.ReadString();
            if (given) treats.Add(item);
        }
        double life = a.ReadDouble(), variantTicks = a.ReadDouble();
        // Some earlier and synthetic regions end at the variant timer.
        double petTicks = a.BaseStream.Position + sizeof(double) <= a.BaseStream.Length ? a.ReadDouble() : 0;
        return new RanchingAnimalSave(animal, sick, hunger, safety, satisfaction, wantsPets, pets, variant, treats, life, variantTicks)
            { PetTicks = petTicks };
    }
}
