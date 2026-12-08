using System.Text;

namespace Melvor.Core.Saves;

/// <summary>An animal in an enclosure (ActiveRanchingAnimal): its care state, current variant and age in ticks.</summary>
public sealed record RanchingAnimalSave(string Animal, bool Sick, double Hunger, double Safety, double Satisfaction, bool WantsPets,
    int PetCount, string? Variant, IReadOnlyList<string> TreatsGiven, double LifespanTicks, double VariantTicks);

/// <summary>A pasture (ranching land) the save holds: bought or not, its enclosure (when built), upgrades and animals.</summary>
public sealed record RanchingLandSave(string Land, bool Purchased, string? Enclosure, double Maintenance,
    IReadOnlyList<RanchingAnimalSave> Animals, IReadOnlyList<string> AutoBuy, IReadOnlyList<string> Upgrades);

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
        var result = new List<RanchingLandSave>();
        if (!save.HasComponent(RanchingEntity, ComponentId)) return result;
        try
        {
            using var r = save.OpenComponent(RanchingEntity, ComponentId);
            for (int t = 0; t < 4; t++) { r.ReadBoolean(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); }
            for (int t = 0; t < 9; t++) r.ReadBoolean();
            r.ReadInt64();
            int lands = r.ReadInt32();
            for (int i = 0; i < lands; i++)
            {
                string land = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                if (ReadLand(land, region) is { } l) result.Add(l);
            }
        }
        catch (EndOfStreamException) { /* keep what was read */ }
        return result;
    }

    private static RanchingLandSave? ReadLand(string land, byte[] region)
    {
        using var p = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
        try
        {
            bool purchased = p.ReadBoolean();
            if (!p.ReadBoolean()) return new RanchingLandSave(land, purchased, null, 0, [], [], []);
            string enclosure = p.ReadString();
            using var e = new BinaryReader(new MemoryStream(p.ReadBytes(p.ReadInt32())), Encoding.UTF8);
            SkipQueuedTimer(e);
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
            SkipQueuedTimer(e);
            var upgrades = new List<string>();
            int nu = e.ReadInt32();
            for (int i = 0; i < nu; i++) upgrades.Add(e.ReadString());
            return new RanchingLandSave(land, purchased, enclosure, maintenance, animals, autoBuy, upgrades);
        }
        catch (EndOfStreamException) { return null; }
    }

    private static void SkipQueuedTimer(BinaryReader r)
    {
        r.ReadBoolean();
        r.ReadInt32();
        r.ReadInt32();
        r.ReadInt64();
        r.ReadInt32();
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
        return new RanchingAnimalSave(animal, sick, hunger, safety, satisfaction, wantsPets, pets, variant, treats, life, variantTicks);
    }
}
