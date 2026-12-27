// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A tool on a skill's toolbelt slot.</summary>
public readonly record struct ToolSlot(string Item, int Quantity)
{
    /// <summary>Expected use toward the next charge. Saved quantities are always whole.</summary>
    public double PartialUse { get; init; }
}

/// <summary>A worn equipment slot (<see cref="EquippedSlot"/> without its slot id, which is the map key).</summary>
public readonly record struct WornSlot(string? Item, int Quantity, bool IsOccupied);

/// <summary>A hunting journal entry: discovered or not, and its XP.</summary>
public readonly record struct JournalEntry(bool Discovered, Flow Xp);

/// <summary>Hunting journal totals the game keeps beside the entries: rare species and collectables found.</summary>
public readonly record struct JournalCounts(int RareSpecies, int Collectables);

/// <summary>The selected combat spell, imbuement and spellbook.</summary>
public sealed record SpellChoice(string? Spell, string? Imbuement, string? Book);

/// <summary>
/// A skill's Mastery Guild standing, as a range when some task conditions are not read yet (a known-unknown,
/// EVENT_WORLD_MODEL §4.1): <see cref="Points"/> from <c>PointsMin</c> to <c>PointsMax</c>, the rank they give
/// from <see cref="RankMin"/> to <see cref="RankMax"/>. Rate functions use the lower end.
/// </summary>
public sealed record GuildRank(Interval Points, string? RankMin, string? RankMax, int TasksDone, int TasksUnknown,
    int TotalPoints = 0, IReadOnlyList<string>? UnknownConditions = null) : IKnownUnknown
{
    public bool IsExact => Points.IsExact && RankMin == RankMax;

    /// <summary>Narrows when the points range lies inside the earlier one and no task completed (done count unchanged).</summary>
    public bool Narrows(object before) => before is GuildRank b && Points.Within(b.Points) && TasksDone == b.TasksDone;

    public static GuildRank From(GuildStanding g) =>
        new(new Interval(g.PointsMin, g.PointsMax), g.RankMin, g.RankMax, g.TasksDone, g.TasksUnknown, g.TotalPoints, g.UnknownConditions);

    /// <summary>Back to the reader's form, for code that takes a <see cref="GuildStanding"/>.</summary>
    public GuildStanding ToStanding(string skill) =>
        new(skill, TotalPoints, (int)Points.Min, (int)Points.Max, RankMin, RankMax, TasksDone, TasksUnknown, UnknownConditions ?? []);
}

/// <summary>
/// The account at one moment: the dynamic properties of the world graph (EVENT_WORLD_MODEL §4.1), each section
/// a sorted persistent map so a changed copy (<c>with</c>) shares every untouched section with its parent. The
/// static structure (what exists, how it relates) stays in <see cref="GameData"/>.
/// <para>
/// Changing quantities (XP, bank, currencies, technique and journal XP) are <see cref="Flow"/>s relative to
/// <see cref="Time"/>. Two snapshots are <see cref="Equals(WorldSnapshot?)">equal</see> when they have the same
/// time and the same <see cref="Hash"/>; <see cref="SameState"/> ignores the time.
/// </para>
/// </summary>
public sealed record WorldSnapshot
{
    /// <summary>The moment the snapshot describes (UTC): the save's own timestamp, not the file's modified time.</summary>
    public DateTime Time { get; init; }

    /// <summary>Skill entity id → XP.</summary>
    public ImmutableSortedDictionary<string, Flow> Xp { get; init; } = Empty<Flow>();
    /// <summary>Item id → bank count (fractional for expected, not yet forked, drops).</summary>
    public ImmutableSortedDictionary<string, Flow> Bank { get; init; } = Empty<Flow>();
    /// <summary>Positive locked quantities on the save. The game still allows using them for ordinary activities.</summary>
    public ImmutableSortedDictionary<string, long> LockedBank { get; init; } = Empty<long>();
    /// <summary>Additional bank locks that will apply when an empty stack is refilled.</summary>
    public ImmutableSortedSet<string> EmptyBankLocks { get; init; } = ImmutableSortedSet.Create<string>(StringComparer.Ordinal);
    /// <summary>Physical bank units set aside for a plan. Only the remainder is in Bank for spending.</summary>
    public ImmutableSortedDictionary<string, long> ReservedBank { get; init; } = Empty<long>();
    /// <summary>Currency id → amount. The header also supplies gold and Slayer coins in older saves.</summary>
    public ImmutableSortedDictionary<string, Flow> Currencies { get; init; } = Empty<Flow>();

    /// <summary>Stock for an activity input. Prayer Points live only in the wallet.</summary>
    public double Stock(string id) => (id == PrayerRules.Points ? Currencies : Bank).GetValueOrDefault(id).Value;

    /// <summary>Stock goals count every copy, including the ones a plan must leave alone.</summary>
    public double OwnedStock(string id) => Stock(id) + ReservedBank.GetValueOrDefault(id);

    /// <summary>
    /// Apply a floor to physical bank stock before counting supplies already worn or
    /// on a toolbelt. A lock and a manual reserve can protect the same units.
    /// </summary>
    public WorldSnapshot ReserveStock(bool protectLocked, IReadOnlyDictionary<string, long>? keep)
    {
        if (ReservedBank.Count > 0) return WithAllStock().ReserveStock(protectLocked, keep);
        if ((!protectLocked || LockedBank.Count == 0) && keep is not { Count: > 0 }) return this;
        var held = (protectLocked ? LockedBank : Empty<long>()).ToBuilder();
        if (keep is not null)
            foreach (var (id, amount) in keep)
                if (amount > 0 && (!held.TryGetValue(id, out long covered) || amount > covered)) held[id] = amount;
        var free = Bank.ToBuilder();
        foreach (var id in held.Keys.ToArray())
        {
            var flow = Bank.GetValueOrDefault(id);
            long count = Math.Min(held[id], (long)flow.Value);
            if (count < 1) { held.Remove(id); continue; }
            held[id] = count;
            if (flow.Value == count && flow.Rate == 0) free.Remove(id);
            else free[id] = flow with { Value = flow.Value - count };
        }
        return held.Count == 0 ? this : this with { Bank = free.ToImmutable(), ReservedBank = held.ToImmutable() };
    }

    /// <summary>The game can consume locked supplies. Replay reads the entire observed stock.</summary>
    public WorldSnapshot WithAllStock()
    {
        if (ReservedBank.Count == 0) return this;
        var bank = Bank.ToBuilder();
        foreach (var (id, amount) in ReservedBank)
        {
            var flow = Bank.GetValueOrDefault(id);
            bank[id] = flow with { Value = flow.Value + amount };
        }
        return this with { Bank = bank.ToImmutable(), ReservedBank = Empty<long>() };
    }

    /// <summary>Items ever found.</summary>
    public ImmutableSortedSet<string> Found { get; init; } = ImmutableSortedSet.Create<string>(StringComparer.Ordinal);
    /// <summary>HP in the save. Used to replay the chosen fights, independent of long-run rates.</summary>
    public int? CurrentHitpoints { get; init; }
    /// <summary>Equipment slot id → what is worn.</summary>
    public ImmutableSortedDictionary<string, WornSlot> Worn { get; init; } = Empty<WornSlot>();
    /// <summary>Copies of equipment in other loadouts. Available to equip, outside the bank and currently worn set.</summary>
    public ImmutableSortedDictionary<string, int> StoredGear { get; init; } = Empty<int>();
    /// <summary>Skill entity id → toolbelt slot id → tool.</summary>
    public ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, ToolSlot>> Toolbelts { get; init; } = Empty<ImmutableSortedDictionary<string, ToolSlot>>();
    /// <summary>Shop purchase id → times bought.</summary>
    public ImmutableSortedDictionary<string, int> ShopPurchases { get; init; } = Empty<int>();
    /// <summary>Unlocked pets.</summary>
    public ImmutableSortedSet<string> Pets { get; init; } = ImmutableSortedSet.Create<string>(StringComparer.Ordinal);
    /// <summary>Constellation id → unlocked nodes and knowledge.</summary>
    public ImmutableSortedDictionary<string, ConstellationNodes> Astrology { get; init; } = Empty<ConstellationNodes>();
    /// <summary>Active and held Auroras, including the partial minute until the next charge.</summary>
    public ImmutableSortedDictionary<string, RareEventsState> Auroras { get; init; } = Empty<RareEventsState>();
    /// <summary>The lit Firemaking bonfire, if any.</summary>
    public string? Bonfire { get; init; }
    /// <summary>Skill entity id → Mastery Guild standing (a range when some conditions are not read).</summary>
    public ImmutableSortedDictionary<string, GuildRank> Guild { get; init; } = Empty<GuildRank>();
    /// <summary>Saved progress by globally unique mastery task id. Unstarted tasks have no entry.</summary>
    public ImmutableSortedDictionary<string, SavedMasteryTask> GuildTasks { get; init; } = Empty<SavedMasteryTask>();
    /// <summary>Agility technique id → XP.</summary>
    public ImmutableSortedDictionary<string, Flow> Techniques { get; init; } = Empty<Flow>();
    /// <summary>Agility shortcuts built, as "path/obstacle".</summary>
    public ImmutableSortedSet<string> AgilityShortcuts { get; init; } = ImmutableSortedSet.Create<string>(StringComparer.Ordinal);
    /// <summary>Hunting species id → journal entry.</summary>
    public ImmutableSortedDictionary<string, JournalEntry> Journal { get; init; } = Empty<JournalEntry>();
    /// <summary>Rare species and collectables found (hunting journal totals).</summary>
    public JournalCounts JournalCounts { get; init; }
    /// <summary>Farming plot id → its state (a lane).</summary>
    public ImmutableSortedDictionary<string, FarmingPlotSave> Plots { get; init; } = Empty<FarmingPlotSave>();
    public GrainMillSave? GrainMill { get; init; }
    /// <summary>Ranching land id → its pasture (a lane).</summary>
    public ImmutableSortedDictionary<string, RanchingLandSave> Pastures { get; init; } = Empty<RanchingLandSave>();
    /// <summary>The Ranching timers all pastures share (when each next fires), or null without Ranching.</summary>
    public RanchingClockSave? RanchClock { get; init; }
    /// <summary>Woodcutting recipe id → overgrowth effect id → stacks left.</summary>
    public ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, int>> Overgrowth { get; init; } = Empty<ImmutableSortedDictionary<string, int>>();
    /// <summary>Fishing spot id → priority fish.</summary>
    public ImmutableSortedDictionary<string, string> FishingPriorities { get; init; } = Empty<string>();
    /// <summary>Entity id (a skill, or combat) → selected food.</summary>
    public ImmutableSortedDictionary<string, string> Food { get; init; } = Empty<string>();
    /// <summary>Weapon type id → selected attack stance.</summary>
    public ImmutableSortedDictionary<string, string> Stances { get; init; } = Empty<string>();
    /// <summary>Prayer slot → selected prayer.</summary>
    public ImmutableSortedDictionary<string, string> Prayers { get; init; } = Empty<string>();
    /// <summary>Only present when an observed slot is inactive or still finishing a different prayer.</summary>
    public ImmutableSortedDictionary<string, string>? ActivePrayers { get; init; }
    /// <summary>The selected spell, imbuement and spellbook.</summary>
    public SpellChoice Spell { get; init; } = new(null, null, null);
    /// <summary>Slayer master id → its active task.</summary>
    public ImmutableSortedDictionary<string, SlayerTask> SlayerTasks { get; init; } = Empty<SlayerTask>();
    /// <summary>Quest id → progress (absent: unstarted).</summary>
    public ImmutableSortedDictionary<string, QuestProgress> Quests { get; init; } = Empty<QuestProgress>();
    /// <summary>
    /// Statistics: simple ones by id, keyed ones as "statistic|key" (kill counts per enemy, dungeon completions, …).
    /// </summary>
    public ImmutableSortedDictionary<string, double> Statistics { get; init; } = Empty<double>();
    /// <summary>Manual goals in a paired fight and partial kills awaiting Slayer credit. Empty on real saves.</summary>
    public ImmutableSortedDictionary<string, double> CombatProgress { get; init; } = Empty<double>();

    public static ImmutableSortedDictionary<string, T> Empty<T>() => EmptyMaps<T>.Value;

    private static class EmptyMaps<T>
    {
        public static readonly ImmutableSortedDictionary<string, T> Value = ImmutableSortedDictionary.Create<string, T>(StringComparer.Ordinal);
    }

    /// <summary>Separator between a keyed statistic's id and its key in <see cref="Statistics"/>.</summary>
    public const char StatisticKeySeparator = '|';

    /// <summary>
    /// Every section, in a fixed order, as (name, value in <paramref name="a"/>, value in <paramref name="b"/>): the
    /// one list hashing and diffing walk, so a new section is covered by both.
    /// </summary>
    internal static void Visit(WorldSnapshot a, WorldSnapshot b, ISectionVisitor v)
    {
        v.Map("xp", a.Xp, b.Xp);
        v.Map("bank", a.Bank, b.Bank);
        v.Map("lockedBank", a.LockedBank, b.LockedBank);
        if (a.EmptyBankLocks.Count > 0 || b.EmptyBankLocks.Count > 0)
            v.Set("emptyBankLocks", a.EmptyBankLocks, b.EmptyBankLocks);
        v.Map("reservedBank", a.ReservedBank, b.ReservedBank);
        v.Map("currency", a.Currencies, b.Currencies);
        v.Set("found", a.Found, b.Found);
        if (a.CurrentHitpoints is not null || b.CurrentHitpoints is not null)
            v.Value("hitpoints", a.CurrentHitpoints, b.CurrentHitpoints);
        v.Map("worn", a.Worn, b.Worn);
        v.Map("storedGear", a.StoredGear, b.StoredGear);
        v.Map("toolbelt", a.Toolbelts, b.Toolbelts);
        v.Map("shop", a.ShopPurchases, b.ShopPurchases);
        v.Set("pets", a.Pets, b.Pets);
        v.Map("astrology", a.Astrology, b.Astrology);
        v.Map("aurora", a.Auroras, b.Auroras);
        v.Value("bonfire", a.Bonfire, b.Bonfire);
        v.Map("guild", a.Guild, b.Guild);
        v.Map("guildtask", a.GuildTasks, b.GuildTasks);
        v.Map("technique", a.Techniques, b.Techniques);
        v.Set("shortcut", a.AgilityShortcuts, b.AgilityShortcuts);
        v.Map("journal", a.Journal, b.Journal);
        v.Value("journalcount", a.JournalCounts, b.JournalCounts);
        v.Map("plot", a.Plots, b.Plots);
        v.Value("mill", a.GrainMill, b.GrainMill);
        v.Map("pasture", a.Pastures, b.Pastures);
        v.Value("ranchclock", a.RanchClock, b.RanchClock);
        v.Map("overgrowth", a.Overgrowth, b.Overgrowth);
        v.Map("fishpriority", a.FishingPriorities, b.FishingPriorities);
        v.Map("food", a.Food, b.Food);
        v.Map("stance", a.Stances, b.Stances);
        v.Map("prayer", a.Prayers, b.Prayers);
        v.Map("activePrayer", a.ActivePrayers ?? a.Prayers, b.ActivePrayers ?? b.Prayers);
        v.Value("spell", a.Spell, b.Spell);
        v.Map("slayer", a.SlayerTasks, b.SlayerTasks);
        v.Map("quest", a.Quests, b.Quests);
        v.Map("stat", a.Statistics, b.Statistics);
        if (a.CombatProgress.Count > 0 || b.CombatProgress.Count > 0)
            v.Map("combatprogress", a.CombatProgress, b.CombatProgress);
    }

    /// <summary>
    /// Canonical hash of every property except <see cref="Time"/> (hex, 32 chars): equal for two states with the
    /// same properties after rounding to 12 significant digits. Section hashes are memoised per section instance,
    /// so a branch that changed one section re-hashes only that one.
    /// </summary>
    public string Hash
    {
        get
        {
            var h = new HashVisitor();
            Visit(this, this, h);
            return Convert.ToHexString(h.Finish(), 0, 16);
        }
    }

    /// <summary>Fast positive check for snapshots sharing immutable data. Separate copies can still have equal hashes.</summary>
    public bool SharesSections(WorldSnapshot other)
    {
        var visitor = new SharedSections();
        Visit(this, other, visitor);
        return visitor.Shared;
    }

    private sealed class SharedSections : ISectionVisitor
    {
        public bool Shared { get; private set; } = true;
        public void Map<T>(string name, ImmutableSortedDictionary<string, T> a, ImmutableSortedDictionary<string, T> b) =>
            Shared &= ReferenceEquals(a, b);
        public void Set(string name, ImmutableSortedSet<string> a, ImmutableSortedSet<string> b) =>
            Shared &= ReferenceEquals(a, b);
        public void Value<T>(string name, T a, T b) => Shared &= EqualityComparer<T>.Default.Equals(a, b);
    }

    /// <summary>Same properties (same <see cref="Hash"/>), whatever the time.</summary>
    public bool SameState(WorldSnapshot other) => Hash == other.Hash;

    public bool Equals(WorldSnapshot? other) =>
        other is not null && (ReferenceEquals(this, other) || (Time == other.Time && Hash == other.Hash));

    public override int GetHashCode() => HashCode.Combine(Time, Hash);

    public override string ToString() => $"WorldSnapshot {Time:O} {Hash}";

    /// <summary>The snapshot of a save at its own timestamp; every flow starts with rate 0.</summary>
    public static WorldSnapshot FromSave(SaveFile save, GameData data)
    {
        var tasks = MasteryGuild.ReadAllTasks(save);
        var guild = new MasteryGuild(data).Analyze(tasks, new PlayerState(save));
        var weaponTypes = data.OfType("WeaponType").Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        var stances = data.OfType("AttackStance").Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        var stats = save.ReadAllStatistics();
        var wallet = save.ReadWallet();
        var locks = new HashSet<string>(StringComparer.Ordinal);
        var bank = save.ReadBank(out var locked, lockedItems: locks);
        locks.ExceptWith(locked.Keys);
        var (selected, active) = save.ReadPrayerSlots();
        wallet.TryAdd("MelvorBase:GoldPieces", save.Header.GP);
        wallet.TryAdd("MelvorBase:SlayerCoins", save.Header.SlayerCoins);
        var spell = save.ReadSelectedSpell();
        var equipment = save.ReadEquipment();
        var food = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entity in save.Entities.Keys)
            if (save.ReadSelectedFood(entity) is { } f) food[entity] = f;

        return new WorldSnapshot
        {
            Time = save.Header.UtcTimestamp,
            Xp = Flows(save.ReadExperience()),
            Bank = Flows(bank.Select(kv => KeyValuePair.Create(kv.Key, (double)kv.Value))),
            LockedBank = Sorted(locked),
            EmptyBankLocks = locks.ToImmutableSortedSet(StringComparer.Ordinal),
            Currencies = Flows(wallet.Select(kv => KeyValuePair.Create(kv.Key, (double)kv.Value))),
            Found = save.ReadFoundItems().ToImmutableSortedSet(StringComparer.Ordinal),
            CurrentHitpoints = save.ReadCurrentHitpoints(),
            Worn = Sorted((equipment?.Slots ?? []).Select(s => KeyValuePair.Create(s.SlotId, new WornSlot(s.ItemId, s.Quantity, s.IsOccupied)))),
            StoredGear = Sorted((equipment?.Loadouts.Values.SelectMany(slots => slots) ?? [])
                .Where(s => s.ItemId is not null && !s.IsOccupied).GroupBy(s => s.ItemId!, StringComparer.Ordinal)
                .Select(g => KeyValuePair.Create(g.Key, g.Count()))),
            Toolbelts = Sorted(save.ReadToolbelts().Select(kv => KeyValuePair.Create(kv.Key,
                Sorted(kv.Value.Select(s => KeyValuePair.Create(s.Key, new ToolSlot(s.Value.Item, s.Value.Quantity))))))),
            ShopPurchases = Sorted(save.ReadShopPurchases()),
            Pets = save.ReadUnlockedPets().ToImmutableSortedSet(StringComparer.Ordinal),
            Astrology = Sorted(save.ReadAstrology()),
            Auroras = Sorted(save.ReadRareEvents().Where(e => e.EventId is not null).Select(e => KeyValuePair.Create(e.EntityId, e))),
            Bonfire = save.ReadActiveBonfire(),
            Guild = Sorted(guild.Select(g => KeyValuePair.Create(g.Skill, GuildRank.From(MasteryGuild.Standing(g))))),
            GuildTasks = Sorted(tasks.Values.SelectMany(t => t).Where(t => t.Value is { Progress: > 0 } or { GoalComplete: true } or { TriggerMet: true })),
            Techniques = Flows(save.ReadAgilityTechniques()),
            AgilityShortcuts = save.ReadAgilityShortcuts().Select(s => s.Path + "/" + s.Obstacle).ToImmutableSortedSet(StringComparer.Ordinal),
            Journal = Sorted(save.ReadHuntingJournal().Select(kv => KeyValuePair.Create(kv.Key, new JournalEntry(kv.Value.Discovered, kv.Value.Xp)))),
            JournalCounts = save.ReadHuntingJournalCounts() is var jc ? new JournalCounts(jc.RareSpecies, jc.Collectables) : default,
            Plots = Sorted(save.ReadFarmingPlots().Select(p => KeyValuePair.Create(p.Plot, p))),
            GrainMill = save.ReadGrainMill(),
            Pastures = Sorted(save.ReadRanching().Select(l => KeyValuePair.Create(l.Land, l))),
            RanchClock = save.ReadRanchingClock(),
            Overgrowth = Sorted(save.ReadOvergrowth().Select(kv => KeyValuePair.Create(kv.Key, Sorted(kv.Value)))),
            FishingPriorities = Sorted(save.ReadFishingPriorities()),
            Food = Sorted(food),
            Stances = Sorted(save.ReadSelectedStances(weaponTypes, stances)),
            Prayers = Sorted(selected),
            ActivePrayers = selected.Count == active.Count && selected.All(p => active.GetValueOrDefault(p.Key) == p.Value) ? null : Sorted(active),
            Spell = new SpellChoice(spell.Spell, spell.Imbuement, spell.Book),
            SlayerTasks = Sorted(save.ReadSlayerTasks().Select(t => KeyValuePair.Create(t.MasterId, t))),
            Quests = Sorted(save.ReadQuests()),
            Statistics = Sorted(stats.Simple.Concat(stats.Keyed.SelectMany(s =>
                s.Value.Select(kv => KeyValuePair.Create(s.Key + StatisticKeySeparator + kv.Key, kv.Value))))),
        };
    }

    private static ImmutableSortedDictionary<string, T> Sorted<T>(IEnumerable<KeyValuePair<string, T>> items)
    {
        var b = ImmutableSortedDictionary.CreateBuilder<string, T>(StringComparer.Ordinal);
        foreach (var kv in items) b[kv.Key] = kv.Value; // a repeated key keeps the last value, as the readers do
        return b.ToImmutable();
    }

    private static ImmutableSortedDictionary<string, Flow> Flows(IEnumerable<KeyValuePair<string, double>> items) =>
        Sorted(items.Select(kv => KeyValuePair.Create(kv.Key, new Flow(kv.Value))));

    /// <summary>Hashes the sections of the first snapshot in visiting order: name, then the section's own hash.</summary>
    private sealed class HashVisitor : ISectionVisitor
    {
        private readonly IncrementalHash _h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public void Map<T>(string name, ImmutableSortedDictionary<string, T> a, ImmutableSortedDictionary<string, T> b) => Add(name, a);
        public void Set(string name, ImmutableSortedSet<string> a, ImmutableSortedSet<string> b) => Add(name, a);
        public void Value<T>(string name, T a, T b) => Add(name, a);

        private void Add(string name, object? section)
        {
            _h.AppendData(Encoding.UTF8.GetBytes(name.Length.ToString(CultureInfo.InvariantCulture) + ":" + name));
            _h.AppendData(Canon.HashOf(section));
        }

        public byte[] Finish()
        {
            var r = _h.GetHashAndReset();
            _h.Dispose();
            return r;
        }
    }
}

/// <summary>Visits every section of two snapshots side by side (<see cref="WorldSnapshot.Visit"/>).</summary>
internal interface ISectionVisitor
{
    void Map<T>(string name, ImmutableSortedDictionary<string, T> a, ImmutableSortedDictionary<string, T> b);
    void Set(string name, ImmutableSortedSet<string> a, ImmutableSortedSet<string> b);
    void Value<T>(string name, T a, T b);
}
