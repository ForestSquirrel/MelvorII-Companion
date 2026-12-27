// SPDX-License-Identifier: MIT
using System.Text;

namespace Melvor.Core.Saves;

/// <summary>Skill XP/levels, shop purchases and toolbelts from the save.</summary>
public static class ProgressReader
{
    public const string ShopEntity = "MelvorBase:Shop";

    /// <summary>Entity id → XP (ExperienceComponent / BaseExperience.ReadFrom: a double).</summary>
    public static Dictionary<string, double> ReadExperience(this SaveFile save)
    {
        var xp = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (entity, comps) in save.Entities)
            if (comps.TryGetValue("Experience", out var bytes) && bytes.Length >= 8)
                xp[entity] = Math.Max(0, BitConverter.ToDouble(bytes, 0));
        return xp;
    }

    /// <summary>ShopComponent.ReadFrom: settings, then count × { int quantity, string purchase }.</summary>
    public static Dictionary<string, int> ReadShopPurchases(this SaveFile save)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!save.HasComponent(ShopEntity, "Shop")) return result;
        using var r = save.OpenComponent(ShopEntity, "Shop");
        r.ReadBoolean(); r.ReadBoolean(); r.ReadBoolean(); // show purchased, show locked, hold to buy
        r.ReadInt32(); r.ReadInt32();                       // custom quantity, purchase mode
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            int quantity = r.ReadInt32();
            result[r.ReadString()] = quantity;
        }
        return result;
    }

    /// <summary>
    /// Entity id → toolbelt slot id → (item, quantity). ToolbeltComponent.ReadFrom:
    /// count × { slotId, region { int quantity, bool hasItem, [string item] } }, then loadouts.
    /// </summary>
    public static Dictionary<string, Dictionary<string, (string Item, int Quantity)>> ReadToolbelts(this SaveFile save)
    {
        var result = new Dictionary<string, Dictionary<string, (string, int)>>(StringComparer.Ordinal);
        foreach (var (entity, comps) in save.Entities)
        {
            if (!comps.ContainsKey("Toolbelt")) continue;
            using var r = save.OpenComponent(entity, "Toolbelt");
            var slots = new Dictionary<string, (string, int)>(StringComparer.Ordinal);
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string slot = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                using var rr = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
                int quantity = rr.ReadInt32();
                if (rr.ReadBoolean()) slots[slot] = (rr.ReadString(), quantity);
            }
            result[entity] = slots;
        }
        return result;
    }
}

/// <summary>Unlocked astrology nodes of one constellation.</summary>
public sealed record ConstellationNodes(IReadOnlyList<string> Minor, IReadOnlyList<string> Major, double Knowledge = 0);

/// <summary>ActiveHuntingAnimal and the component's automatic trap replacement switch.</summary>
public sealed record HuntingActivity(string Animal, string? Trap, bool UseBait, bool Trapless, bool AutoSwap);

public static class MoreProgressReader
{
    /// <summary>
    /// HuntingActionComponent.ReadFrom stores a separate setup per animal. The selected animal
    /// can differ from the one already being hunted. An idle component has no replay activity.
    /// </summary>
    public static HuntingActivity? ReadHuntingActivity(this SaveFile save)
    {
        const string entity = "MelvorBase:Hunting";
        if (!save.HasComponent(entity, "Action")) return null;
        using var r = save.OpenComponent(entity, "Action");
        if (!r.ReadBoolean()) return null; // ActionComponent.IsStarted
        r.ReadBoolean(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); // TickTimer
        int count = r.ReadInt32();
        var animals = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string id = r.ReadString();
            animals[id] = r.ReadBytes(r.ReadInt32());
        }
        r.ReadBoolean(); // allow surveying products
        if (r.ReadBoolean()) r.ReadString(); // selected
        if (!r.ReadBoolean()) return null;
        string current = r.ReadString();
        if (!animals.TryGetValue(current, out var bytes)) return null;
        if (r.ReadBoolean()) r.ReadString(); // location
        const int baitConsumedVersion = 15, traplessVersion = 16; // Alpha0_8_3, Alpha0_9_0
        bool swap = save.Version < traplessVersion || r.ReadBoolean();
        using var animal = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
        animal.ReadInt32(); animal.ReadInt32(); animal.ReadInt32(); // tracks, current step, required steps
        string? trap = animal.ReadBoolean() ? animal.ReadString() : null;
        animal.ReadBoolean(); // species set
        if (animal.ReadBoolean()) animal.ReadString();
        animal.ReadInt32(); // HuntState
        bool bait = animal.ReadBoolean();
        animal.ReadInt32(); // survey failures
        if (save.Version >= baitConsumedVersion) animal.ReadBoolean();
        if (save.Version >= traplessVersion) animal.ReadInt32(); // trap failures
        return new HuntingActivity(current, trap, bait, save.Version >= traplessVersion && animal.ReadBoolean(), swap);
    }

    /// <summary>Unlocked pets: every skill's Pets component, count × { pet, region { bool unlocked, … } }.</summary>
    public static HashSet<string> ReadUnlockedPets(this SaveFile save)
    {
        var pets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entity, comps) in save.Entities)
        {
            if (!comps.ContainsKey("Pets")) continue;
            using var r = save.OpenComponent(entity, "Pets");
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string pet = r.ReadString();
                byte[] region = r.ReadBytes(r.ReadInt32());
                if (region.Length > 0 && region[0] != 0) pets.Add(pet);
            }
        }
        return pets;
    }

    /// <summary>
    /// AstrologyActionComponent.ReadFrom: bool started, TickTimer (bool, int, int, int), bool, bool,
    /// count × { constellation, region { double knowledge, minor count × node, major count × node } }.
    /// </summary>
    public static Dictionary<string, ConstellationNodes> ReadAstrology(this SaveFile save)
    {
        var result = new Dictionary<string, ConstellationNodes>(StringComparer.Ordinal);
        if (!save.HasComponent("MelvorBase:Astrology", "Action")) return result;
        using var r = save.OpenComponent("MelvorBase:Astrology", "Action");
        r.ReadBoolean();
        r.ReadBoolean(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32();
        r.ReadBoolean(); r.ReadBoolean();
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string constellation = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            using var c = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
            double knowledge = c.ReadDouble();
            var minor = Enumerable.Range(0, c.ReadInt32()).Select(_ => c.ReadString()).ToList();
            var major = Enumerable.Range(0, c.ReadInt32()).Select(_ => c.ReadString()).ToList();
            result[constellation] = new ConstellationNodes(minor, major, knowledge);
        }
        return result;
    }

    /// <summary>
    /// Hunting journal: animal → (discovered, journal XP). HuntingJournalComponent.ReadFrom:
    /// count × { animal, region { bool discovered, double xp, [int if &lt; Alpha0_11_1], … } }.
    /// </summary>
    public static Dictionary<string, (bool Discovered, double Xp)> ReadHuntingJournal(this SaveFile save)
    {
        var result = new Dictionary<string, (bool, double)>(StringComparer.Ordinal);
        if (!save.HasComponent("MelvorBase:Hunting", "Journal")) return result;
        using var r = save.OpenComponent("MelvorBase:Hunting", "Journal");
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string animal = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            if (region.Length >= 9) result[animal] = (region[0] != 0, Math.Max(0, BitConverter.ToDouble(region, 1)));
        }
        return result;
    }

    /// <summary>A skill's selected food (FoodComponent.ReadFrom: bool selected, [item id], …), or null.</summary>
    public static string? ReadSelectedFood(this SaveFile save, string entity)
    {
        if (!save.HasComponent(entity, "Food")) return null;
        using var r = save.OpenComponent(entity, "Food");
        return r.ReadBoolean() ? r.ReadString() : null;
    }

    /// <summary>
    /// Selected attack stance per weapon type (PlayerComponent: GlobalHealth region, CharacterComponent
    /// state, then count × (weapon type, stance)). The character state before it has no fixed size, so
    /// the list is found by scanning for a count followed by that many known (weapon type, stance) ids.
    /// </summary>
    public static Dictionary<string, string> ReadSelectedStances(this SaveFile save, ISet<string> weaponTypes, ISet<string> stances)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!save.HasComponent("MelvorBase:Combat", "Player")) return result;
        byte[] bytes;
        using (var r = save.OpenComponent("MelvorBase:Combat", "Player")) bytes = r.ReadBytes((int)(r.BaseStream.Length - r.BaseStream.Position));
        for (int start = 0; start + 4 < bytes.Length; start++)
        {
            int n = BitConverter.ToInt32(bytes, start);
            if (n < 1 || n > 32) continue;
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            int pos = start + 4;
            bool ok = true;
            for (int i = 0; i < n && ok; i++)
            {
                if (!TryString(bytes, ref pos, out var wt) || !weaponTypes.Contains(wt)) { ok = false; break; }
                if (!TryString(bytes, ref pos, out var st) || !stances.Contains(st)) { ok = false; break; }
                found[wt] = st;
            }
            if (ok && found.Count == n) return found;
        }
        return result;
    }

    /// <summary>BinaryReader.ReadString format: 7-bit encoded length, UTF-8 bytes.</summary>
    private static bool TryString(byte[] b, ref int pos, out string value)
    {
        value = "";
        int len = 0, shift = 0, p = pos;
        while (p < b.Length && shift < 35)
        {
            byte x = b[p++];
            len |= (x & 0x7F) << shift;
            shift += 7;
            if ((x & 0x80) == 0) break;
        }
        if (len <= 0 || len > 200 || p + len > b.Length) return false;
        value = Encoding.UTF8.GetString(b, p, len);
        if (!value.StartsWith("MelvorBase:", StringComparison.Ordinal)) return false;
        pos = p + len;
        return true;
    }

    /// <summary>MagicSpellsComponent: [selected spell], [imbuement], [spell book] (each a bool + id).</summary>
    public static (string? Spell, string? Imbuement, string? Book) ReadSelectedSpell(this SaveFile save)
    {
        if (!save.HasComponent("MelvorBase:Combat", "MagicSpells")) return (null, null, null);
        using var r = save.OpenComponent("MelvorBase:Combat", "MagicSpells");
        string? spell = r.ReadBoolean() ? r.ReadString() : null;
        string? imbuement = r.ReadBoolean() ? r.ReadString() : null;
        string? book = r.ReadBoolean() ? r.ReadString() : null;
        return (spell, imbuement, book);
    }

    public static Dictionary<string, string> ReadSelectedPrayers(this SaveFile save) => save.ReadPrayerSlots().Selected;

    /// <summary>ActivePrayerSlot records the selection separately from the paid prayer in effect.
    /// An inactive slot can still have a selection. A buffered slot can finish a previous prayer.</summary>
    public static (Dictionary<string, string> Selected, Dictionary<string, string> Active) ReadPrayerSlots(this SaveFile save)
    {
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        var active = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!save.HasComponent("MelvorBase:Combat", "Prayer")) return (selected, active);
        using var r = save.OpenComponent("MelvorBase:Combat", "Prayer");
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string slot = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            using var c = new BinaryReader(new MemoryStream(region), Encoding.UTF8);
            if (region.Length > 0 && c.ReadBoolean()) selected[slot] = c.ReadString();
            if (c.BaseStream.Position < region.Length && c.ReadBoolean())
            {
                int state = c.ReadInt32();
                string prayer = c.ReadString();
                if (state is 1 or 2) active[slot] = prayer; // Unbuffered or Buffered.
            }
        }
        return (selected, active);
    }

    /// <summary>The two counters written after the journal entries: unique rare species and collectables found.</summary>
    public static (int RareSpecies, int Collectables) ReadHuntingJournalCounts(this SaveFile save)
    {
        if (!save.HasComponent("MelvorBase:Hunting", "Journal")) return (0, 0);
        using var r = save.OpenComponent("MelvorBase:Hunting", "Journal");
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++) { r.ReadString(); r.ReadBytes(r.ReadInt32()); }
        return (r.ReadInt32(), r.ReadInt32());
    }

    /// <summary>Agility technique → XP. AgilityTechniquesComponent: count × { technique, region { double xp, … } }.</summary>
    public static Dictionary<string, double> ReadAgilityTechniques(this SaveFile save)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!save.HasComponent("MelvorBase:Agility", "Techniques")) return result;
        using var r = save.OpenComponent("MelvorBase:Agility", "Techniques");
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            string technique = r.ReadString();
            byte[] region = r.ReadBytes(r.ReadInt32());
            if (region.Length >= 8) result[technique] = Math.Max(0, BitConverter.ToDouble(region, 0));
        }
        return result;
    }

    /// <summary>
    /// The agility course + path currently being run, read from the save's Agility Action component
    /// (AgilityActionComponent.ReadFrom, after ActionComponent's IsStarted bool): bool hasLocation
    /// [AgilityLocation], bool hasCourse [AgilityCourse, bool hasPath [AgilityCoursePath]], then the
    /// per-course state and the action timer. The save header's ActiveActionName is only the course
    /// (CurrentDescription = the course), so the exact path has to come from here.
    /// </summary>
    public static (string? Course, string? Path) ReadAgilityCurrentPath(this SaveFile save)
    {
        if (!save.HasComponent("MelvorBase:Agility", "Action")) return (null, null);
        using var r = save.OpenComponent("MelvorBase:Agility", "Action");
        r.ReadBoolean();                       // ActionComponent.IsStarted
        if (r.ReadBoolean()) r.ReadString();   // selected location (has + id)
        if (!r.ReadBoolean()) return (null, null); // no current course → idle
        string? course = r.ReadString();
        string? path = r.ReadBoolean() ? r.ReadString() : null;
        return (course, path);
    }

    /// <summary>
    /// Obstacles with a shortcut created, as (path, obstacle) ids. Shortcuts are per obstacle of a path
    /// (ActiveAgilityObstacle._shortcutCreated). AgilityActionComponent.WriteTo, after the current
    /// location/course/path (see <see cref="ReadAgilityCurrentPath"/>): int courses × { course, region:
    /// ActiveAgilityCourse { int paths × { path, region: ActiveAgilityCoursePath { bool IsActive,
    /// bool hasCurrent [obstacle], int obstacles × { obstacle, region: { bool shortcutCreated } }, ulong tick } },
    /// bool hasSelected [path] } }, then the action timer. A truncated or unexpected layout yields what was read so far.
    /// </summary>
    public static HashSet<(string Path, string Obstacle)> ReadAgilityShortcuts(this SaveFile save)
    {
        var result = new HashSet<(string Path, string Obstacle)>();
        if (!save.HasComponent("MelvorBase:Agility", "Action")) return result;
        try
        {
            using var r = save.OpenComponent("MelvorBase:Agility", "Action");
            r.ReadBoolean();                                   // ActionComponent.IsStarted
            if (r.ReadBoolean()) r.ReadString();               // selected location
            if (r.ReadBoolean())                               // current course
            {
                r.ReadString();
                if (r.ReadBoolean()) r.ReadString();           // current path
            }
            int courses = r.ReadInt32();
            for (int c = 0; c < courses; c++)
            {
                r.ReadString();                                // course id
                using var cr = new BinaryReader(new MemoryStream(r.ReadBytes(r.ReadInt32())));
                int paths = cr.ReadInt32();
                for (int p = 0; p < paths; p++)
                {
                    string path = cr.ReadString();
                    using var pr = new BinaryReader(new MemoryStream(cr.ReadBytes(cr.ReadInt32())));
                    pr.ReadBoolean();                          // IsActive
                    if (pr.ReadBoolean()) pr.ReadString();     // current obstacle
                    int obstacles = pr.ReadInt32();
                    for (int o = 0; o < obstacles; o++)
                    {
                        string obstacle = pr.ReadString();
                        byte[] region = pr.ReadBytes(pr.ReadInt32());
                        if (region.Length >= 1 && region[0] != 0) result.Add((path, obstacle));
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentOutOfRangeException) { }
        return result;
    }

    /// <summary>Agility technique level curve (AgilityTechniqueExperienceTable), capped by the technique's LevelCap.</summary>
    public static int TechniqueLevel(double xp, int cap)
    {
        if (xp <= 0) return 1;
        int l = 1;
        while (l < cap && TechniqueXpFor(l + 1) <= xp) l++;
        return l;
    }

    /// <summary>Technique XP needed for a technique level (AgilityTechniqueExperienceTable).</summary>
    public static double TechniqueXpFor(int level) => level < 1 ? 0
        : Math.Floor(1.0 / 6 * (Math.Pow(level, 2) - level + 600 * ((Math.Pow(2, level / 3.25) - Math.Pow(2, 1260.0 / 4095)) / (Math.Pow(2, 1260.0 / 4095) - 1))));

    /// <summary>Journal level cap (HuntingAnimalJournalEntry._levelCap; 1 for animals not logged to the journal).</summary>
    public const int JournalLevelCap = 25;

    /// <summary>Hunting journal level curve (HuntingAnimalExperienceTable), capped.</summary>
    public static int JournalLevel(double xp, int cap = JournalLevelCap)
    {
        int l = 1;
        while (l < cap && JournalXpFor(l + 1) <= xp) l++;
        return l;
    }

    /// <summary>Journal XP needed for a journal level.</summary>
    public static double JournalXpFor(int level) => level < 2 ? 0
        : Math.Floor(1.0 / 12 * (Math.Pow(level, 2) - level + 100 * ((Math.Pow(2, level / 3.5) - Math.Pow(2, 1.0 / 7)) / (Math.Pow(2, 1.0 / 7) - 1))));

    /// <summary>
    /// The burning bonfire, if any: Firemaking "Bonfire" = FillableTimer (int max, int left, bool paused),
    /// bool hasBonfire, [id], bool active. Counts only with time left and active (LoadBonuses).
    /// </summary>
    public static string? ReadActiveBonfire(this SaveFile save)
    {
        if (!save.HasComponent("MelvorBase:Firemaking", "Bonfire")) return null;
        using var r = save.OpenComponent("MelvorBase:Firemaking", "Bonfire");
        r.ReadInt32();
        int ticksLeft = r.ReadInt32();
        r.ReadBoolean();
        string? bonfire = r.ReadBoolean() ? r.ReadString() : null;
        bool active = r.ReadBoolean();
        return bonfire is not null && ticksLeft > 0 && active ? bonfire : null;
    }
}

/// <summary>The game's standard XP curve (StandardExperienceTable.Default: 0.25, 300, 2^(1/7)).</summary>
public static class ExperienceTable
{
    /// <summary>ExperienceComponent caps skill effects at 99. XP and virtual level goals can continue beyond it.</summary>
    public const int SkillCap = 99;

    /// <summary>The companion supports XP targets through this virtual level.</summary>
    public const int VirtualCap = 120;

    /// <summary>The in-game level used by requirements, modifiers and combat stats.</summary>
    public static int SkillLevel(double xp) => LevelFromXp(xp, SkillCap);

    /// <summary>Read precomputed levels without a lock. Above this range the locked list grows.</summary>
    private const int Precomputed = 200;
    private static readonly double[] Table = Build(Precomputed);
    private static readonly List<double> Cache = [.. Table];
    private static double s_sum = SumTo(Precomputed);

    private static double[] Build(int levels)
    {
        var t = new double[levels];
        double sum = 0;
        for (int i = 1; i < levels; i++)
        {
            sum += Math.Floor(i + 300 * Math.Pow(2, i / 7.0));
            t[i] = Math.Floor(0.25 * sum);
        }
        return t;
    }

    private static double SumTo(int levels)
    {
        double sum = 0;
        for (int i = 1; i < levels; i++) sum += Math.Floor(i + 300 * Math.Pow(2, i / 7.0));
        return sum;
    }

    public static double XpForLevel(int level)
    {
        if (level < 1) return 0;
        if (level <= Precomputed) return Table[level - 1];
        lock (Cache)
        {
            for (int i = Cache.Count; i < level; i++)
            {
                s_sum += Math.Floor(i + 300 * Math.Pow(2, i / 7.0));
                Cache.Add(Math.Floor(0.25 * s_sum));
            }
            return Cache[level - 1];
        }
    }

    /// <summary>The level of an XP total (at most <paramref name="cap"/>): the highest level whose threshold it reaches.</summary>
    public static int LevelFromXp(double xp, int cap = VirtualCap)
    {
        if (cap > Precomputed)
        {
            int level = 1;
            while (level < cap && xp >= XpForLevel(level + 1)) level++;
            return level;
        }
        // Binary search: the largest level L ≤ cap with Table[L - 1] ≤ xp (level 1 at least).
        int lo = 1, hi = Math.Max(1, cap);
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (xp >= Table[mid - 1]) lo = mid; else hi = mid - 1;
        }
        return lo;
    }
}
