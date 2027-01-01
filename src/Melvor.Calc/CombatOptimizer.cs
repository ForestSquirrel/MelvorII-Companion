// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// A slot to fill and what may go in it (already filtered by scope and requirements). Keys: equipment
/// slot ids, "tb:" + combat toolbelt slot (items), "pr:" + prayer slot (prayers), "imb" (imbuements).
/// </summary>
public sealed record OptimizerSlot(string SlotId, string FitsType, IReadOnlyList<string> Pool);

/// <summary>
/// What the loadout finder searches. <see cref="BaseMods"/>: the player's modifiers without any worn
/// gear and no combat toolbelt (food bonuses included). <see cref="Pinned"/>: slots fixed by the user
/// (null = keep empty), same keys as the slots. <see cref="Start"/>: the current choices, the starting point.
/// <see cref="SlayerTask"/>/<see cref="SlayerTargets"/>: as on <see cref="CombatLoadout"/> (slayer-task bonuses).
/// <see cref="BigHitAt"/>: rank by hits per hour that deal at least this much damage (a Strength "single hit" task)
/// instead of kills per hour. <see cref="StartStance"/>/<see cref="StartSpell"/>: the current loadout's stance and spell;
/// with a stance, the current loadout (<see cref="Start"/> with the pins applied) is always one of the finalists, so the
/// search never ranks what you wear below a lucky draw of something else. <see cref="FinalKills"/>: the long runs (kills;
/// dungeons: a tenth as many runs) that rank the best <see cref="FinalTop"/> short-run finalists and the current loadout.
/// <see cref="Mix"/>: instead of <see cref="Enemy"/>/<see cref="Area"/>, a mix of fights (each enemy in its own area) valued as
/// one kill of each in turn, as a Slayer master's tasks average out (<see cref="CombatFight.MergeMix"/>); Enemy/Area then
/// only name a representative fight (damage-over-time calibration).
/// </summary>
public sealed record OptimizerInput(
    GameData Data, IReadOnlyDictionary<string, int> Levels, ModifierSet BaseMods, GameObject Enemy, GameObject? Area,
    IReadOnlyList<OptimizerSlot> Slots, IReadOnlyDictionary<string, string?> Pinned, IReadOnlyDictionary<string, string> Start,
    string? Stance, string? Style, string? Food, IReadOnlyList<string> Spells,
    IReadOnlyDictionary<string, long>? Copies = null, bool SlayerTask = false, IReadOnlyDictionary<string, IReadOnlyList<string>>? SlayerTargets = null,
    TrainingObjective? Objective = null, bool Simulate = true, int? BigHitAt = null,
    string? StartStance = null, string? StartSpell = null, int FinalKills = 1500, int FinalTop = 8,
    IReadOnlyList<MixFight>? Mix = null, bool RecordHits = false, bool ExploreEvades = false, string? LockedSpell = null);

/// <summary>One fight of a <see cref="OptimizerInput.Mix"/>: an enemy in the area it is fought in.</summary>
public sealed record MixFight(GameObject Enemy, GameObject? Area);

/// <summary>
/// Rank loadouts by the XP per hour of these skills (summed) instead of kills per hour. Only stances that train every
/// targeted combat skill (Attack, Strength, Defence, Ranged, Magic) are tried; Hitpoints (every stance), Prayer (with
/// prayers on) and Slayer (on a task) don't restrict stances.
/// </summary>
public sealed record TrainingObjective(IReadOnlyList<string> Skills)
{
    public const string Hitpoints = "MelvorBase:Hitpoints", Prayer = "MelvorBase:Prayer", Slayer = "MelvorBase:Slayer";

    /// <summary>The targets a stance must give XP to.</summary>
    public IEnumerable<string> StanceSkills => Skills.Where(s => s is not (Hitpoints or Prayer or Slayer));

    /// <summary>The targets' XP per hour in a simulated run (prayer XP is tallied apart from the rest).</summary>
    public double Of(RunSummary r) => Skills.Sum(s => s == Prayer ? r.PrayerXpPerHour : r.XpBySkill.GetValueOrDefault(s));

    /// <summary>The skills a stance gives XP to (AttackStance.ExperienceGain).</summary>
    public static IReadOnlyList<string> StanceGains(GameData data, string stance) =>
        data.Get("AttackStance", stance) is { } so && so.Json.TryGetProperty("ExperienceGain", out var gains) && gains.ValueKind == JsonValueKind.Array
            ? gains.EnumerateArray().Select(g => g.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null).OfType<string>().ToList()
            : [];

    public bool Allows(GameData data, string stance)
    {
        var gains = StanceGains(data, stance);
        return StanceSkills.All(gains.Contains);
    }
}

/// <summary><see cref="Parts"/>: with a <see cref="OptimizerInput.Mix"/>, each fight's own run (<see cref="Run"/> merges them).</summary>
public sealed record OptimizerCandidate(IReadOnlyDictionary<string, string> Equipment, IReadOnlyDictionary<string, string> Toolbelt,
    IReadOnlyList<string> Prayers, string? Imbuement, string Stance, string? Spell, RunSummary Run, double ScreenKillsPerHour, double AmmoPerHour,
    IReadOnlyList<MixPart>? Parts = null);

/// <summary>One fight of a mix as simulated: the enemy, its area and its run.</summary>
public sealed record MixPart(GameObject Enemy, GameObject? Area, RunSummary Run);

/// <summary>
/// <see cref="ScreenBest"/>: the best screening value (kills per hour, or the objective's XP per hour), also without simulating.
/// <see cref="ScreenTop"/>: without simulating, the best screened loadouts.
/// </summary>
public sealed record OptimizerResult(IReadOnlyList<OptimizerCandidate> Best, int Screened, int Simulated, IReadOnlyList<string> Notes, double ScreenBest = 0,
    IReadOnlyList<ScreenedLoadout>? ScreenTop = null)
{
    /// <summary>Short trials included in Simulated.</summary>
    public int Pilots { get; init; }
    /// <summary>Additional full runs for evade goals. Kept out of the default gear ranking.</summary>
    public IReadOnlyList<OptimizerCandidate> EvadeCandidates { get; init; } = [];
}

/// <summary>The search's progress: Phase "screening" (weapon × stance combos done) or "simulating" (finalists done), Done of Total.</summary>
public sealed record OptimizerProgress(string Phase, int Done, int Total);

/// <summary>A loadout as screened: every slot key (equipment, "tb:", "pr:", "imb"), the stance and spell, its screening value.</summary>
public sealed record ScreenedLoadout(IReadOnlyDictionary<string, string> Slots, string Stance, string? Spell, double Value);

/// <summary>
/// "Find the best loadout": every allowed weapon × stance (× best spell), the other slots improved one at
/// a time with the exact formulas (kills or dungeon runs per hour, then damage taken), then the best
/// ones (and variants with effect or special-attack items, which the formulas can't value, and the current
/// loadout) simulated briefly with <see cref="CombatEngine"/> (150 kills: about ±5 %); the best of those and the
/// current loadout again for <see cref="OptimizerInput.FinalKills"/>, and ranked by the long runs: kills (dungeons)
/// per hour, then HP lost per hour, then ammo used per hour; loadouts that die come last. Ammo, runes and food are
/// assumed not to run out.
/// </summary>
public static partial class CombatOptimizer
{
    private sealed record ScreenResult(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph, double Taken);

    internal const string WeaponSlotId = "MelvorBase:Weapon";
    private const string Weapon = WeaponSlotId;
    public const string ToolbeltPrefix = "tb:", PrayerPrefix = "pr:", ImbuementKey = "imb";
    private static string? Group(string key) => key.StartsWith(PrayerPrefix) ? PrayerPrefix : key.StartsWith(ToolbeltPrefix) ? ToolbeltPrefix : null;
    internal static bool IsGearKey(string key) => !key.StartsWith(ToolbeltPrefix) && !key.StartsWith(PrayerPrefix) && key != ImbuementKey;
    private static bool IsGear(string key) => IsGearKey(key);

    // The slot search asks this for each candidate. Count the copies
    // directly instead of rebuilding the equipped-items dictionary.
    private static bool OutOfCopies(Dictionary<string, string> slots, string item, long copies)
    {
        if (copies <= 0) return true;
        if (copies > slots.Count) return false;
        foreach (var (slot, id) in slots)
            if (id == item && IsGear(slot) && --copies == 0) return true;
        return false;
    }

    private static Dictionary<string, string> GearOf(Dictionary<string, string> st) => st.Where(kv => IsGear(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
    private static List<string> PrayersOf(Dictionary<string, string> st) => st.Where(kv => kv.Key.StartsWith(PrayerPrefix)).OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
    private static string? ImbOf(Dictionary<string, string> st) => st.GetValueOrDefault(ImbuementKey);
    private static Dictionary<string, string> ToolbeltOf(Dictionary<string, string> st) =>
        st.Where(kv => kv.Key.StartsWith(ToolbeltPrefix)).ToDictionary(kv => kv.Key[ToolbeltPrefix.Length..], kv => kv.Value);

    private static readonly System.Text.RegularExpressions.Regex IdPattern = new(@"""([A-Za-z0-9_]+:[A-Za-z0-9_]+)""", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Ids the fight refers to (so the combat effects it can apply): the enemies, the area (and dungeon), their attacks
    /// and passives, and the given items (the player's gear, which applies effects of its own).
    /// </summary>
    public static HashSet<string> FightReferences(GameData data, IEnumerable<GameObject> enemies, GameObject? area, IEnumerable<string> items)
    {
        var refs = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<GameObject>();
        void Scan(GameObject? o, int depth)
        {
            if (o is null || !seen.Add(o)) return;
            foreach (System.Text.RegularExpressions.Match mt in IdPattern.Matches(o.Json.GetRawText()))
            {
                string id = mt.Groups[1].Value;
                refs.Add(id);
                if (depth > 0) { Scan(data.Get("Attack", id), depth - 1); Scan(data.Get("CombatPassive", id), depth - 1); }
            }
        }
        foreach (var e in enemies) Scan(e, 2);
        Scan(area, 2);
        foreach (var id in items) Scan(data.Get("Item", id), 1);
        return refs;
    }

    /// <summary>The combat toolbelt items' bonuses (as the save's toolbelt would add them).</summary>
    public static void AddToolbelt(GameData data, ModifierSet m, IEnumerable<string> items)
    {
        foreach (var id in items)
            if (data.Get("Item", id) is { } it && it.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
                && c.TryGetProperty("MelvorBase:Toolbelt", out var tb) && tb.TryGetProperty("Bonuses", out var b))
                m.Add(new ModifierSource("Combat toolbelt", it.DisplayName ?? id), b);
    }

    // The full simulator and a training replay must add the shortlisted items in the same order.
    internal static ModifierSet LoadoutModifiers(GameData data, ModifierSet basis, IReadOnlyDictionary<string, string> equipment,
        IReadOnlyDictionary<string, string> tools)
    {
        var mods = new ModifierSet();
        mods.AddEntries(basis);
        PlayerModifiers.AddEquipment(data, mods, equipment.Values.ToHashSet());
        AddToolbelt(data, mods, tools.Values);
        return mods;
    }

    // The full optimizer and the world model compare the same length of single-target fight.
    internal static RunSummary MeasureFinal(CombatSetupInput setup, int finalKills, bool recordHits, bool stopOnDeath = false,
        ConfirmationTrial? trial = null, CancellationToken cancel = default)
    {
        double scale = Math.Max(1, finalKills / 150.0);
        return CombatFight.Summarize(setup, (long)Math.Round((setup.Area?.Type == "Dungeon" ? 20 : 150) * scale),
            5 * scale, 12345, recordHits, stopOnDeath, trial, cancel: cancel);
    }

    private static readonly HashSet<string> SpawnCtx = [ModifierSet.ComponentKey(CombatFight.Entity, "Action")];
    private static readonly ModifierSet EmptyMods = new();

    // A single enemy at one projected character state. A shortage of runes
    // changes available spells and imbuements, but many weapon searches and
    // simulated finalists are still identical. Never share across characters.
    public sealed class SupplySearch
    {
        private readonly OptimizerInput _input;
        private readonly HashSet<string> _gear;
        private readonly Dictionary<string, Variants> _variants = new(StringComparer.Ordinal);

        internal SupplySearch(OptimizerInput input)
        {
            _input = input;
            _gear = input.Slots.Where(s => s.SlotId != ImbuementKey).SelectMany(s => s.Pool)
                .Concat(input.Start.Values).Concat(input.Pinned.Values.OfType<string>()).ToHashSet(StringComparer.Ordinal);
        }

        public OptimizerCandidate? Best(IReadOnlySet<string>? exclude, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var allowed = exclude is { Count: > 0 } ? Without(_input, exclude) : _input;
            // Group searches by changes to equipment, tools and pins. Without
            // can also remove spells and imbuements indirectly via their runes.
            // Spell selection and the imbuement pool are checked in ScreenCombo.
            string removed = exclude is null ? "" : string.Join('\0', _gear.Where(exclude.Contains).Order(StringComparer.Ordinal));
            Variants variants;
            lock (_variants)
            {
                if (!_variants.TryGetValue(removed, out var saved))
                {
                    if (_variants.Count >= 4) _variants.Remove(_variants.Keys.First());
                    _variants[removed] = saved = new();
                }
                variants = saved;
            }
            return Find(allowed, cancel, null, variants).Best.FirstOrDefault();
        }
    }

    private readonly record struct ScreenKey(string? Weapon, string Stance, string? Spell, string? Imbuements, bool StartsImbued);
    private readonly record struct FightKey(string Slots, string Stance, string? Spell, bool Full = false)
    {
        // Preserve slot identity and iteration order, including both rings.
        public static FightKey Of(Dictionary<string, string> g, string stance, string? spell, bool full = false) =>
            new(string.Join('\0', g.Select(p => p.Key + "\0" + p.Value)), stance, spell, full);
    }

    private sealed class Variants
    {
        public readonly ConcurrentDictionary<ScreenKey, ScreenResult> Screens = new();
        public readonly ConcurrentDictionary<FightKey, double> Calibration = new();
        public readonly ConcurrentDictionary<FightKey, OptimizerCandidate> Fights = new();
    }

    public static OptimizerResult Find(OptimizerInput input, CancellationToken cancel = default, Action<OptimizerProgress>? progress = null) =>
        Find(input, cancel, progress, null);

    private static OptimizerResult Find(OptimizerInput input, CancellationToken cancel, Action<OptimizerProgress>? progress, Variants? variants)
    {
        var pool = PreparedOptimizerPool.Build(input);
        var fight = PreparedFight.Build(input.Data, input.Enemy, input.Area, input.Mix);
        return Find(pool, fight, Options(input), cancel, progress, variants);
    }

    private static OptimizerSearchOptions Options(OptimizerInput input) =>
        new(input.Pinned, input.Start, input.Stance, input.Style,
            input.SlayerTask, input.SlayerTargets, input.Objective, input.Simulate, input.BigHitAt,
            input.StartStance, input.StartSpell, input.FinalKills, input.FinalTop, RecordHits: input.RecordHits, ExploreEvades: input.ExploreEvades);

    /// <summary>
    /// Fast probe evaluation of a single fixed loadout against a prepared fight using a shared player pool.
    /// Avoids rebuilding item info, dominance pruning, weapon×stance tables or parallel loops.
    /// </summary>
    public static double ScoreLoadout(PreparedOptimizerPool pool, PreparedFight fight, ScreenedLoadout loadout,
        TrainingObjective? objective, bool slayerTask, IReadOnlyDictionary<string, IReadOnlyList<string>>? slayerTargets,
        out int screened, bool splitPrayerHits = false)
    {
        screened = 0;
        var combatBase = objective is not null ? pool.TrainingCombatBase : pool.CombatBase;
        var fightBases = fight.FightBasesFor(combatBase);
        var gear = new Dictionary<string, string>(loadout.Slots, StringComparer.Ordinal);
        var (kph, _, _) = ScoreCore(pool, fight, combatBase, fightBases, gear, loadout.Stance, loadout.Spell,
            slayerTask, slayerTargets, objective, bigHitAt: null, dotPerSecond: null, ref screened, splitPrayerHits: splitPrayerHits);
        return kph;
    }

    // Before the last boost, zero qualifying hits can be a tie across
    // every choice. Prefer the largest potential hit below any positive rate.
    private static double BelowThreshold(int max, double factor) => -1 / (1 + max * factor);

    private static (double Kph, double Taken, double Dark) ScoreCore(
        PreparedOptimizerPool pool, PreparedFight fight, ModifierSet combatBase, ConcurrentDictionary<string, ModifierSet> fightBases,
        Dictionary<string, string> gear, string stance, string? spell,
        bool slayerTask, IReadOnlyDictionary<string, IReadOnlyList<string>>? slayerTargets,
        TrainingObjective? objective, int? bigHitAt, Dictionary<string, double>? dotPerSecond, ref int screened,
        bool evades = false, BoostBasis? boost = null, bool splitPrayerHits = false, HitBoost? hitBoost = null, EncounterScreen? screen = null)
    {
        Interlocked.Increment(ref screened);
        var data = pool.Data;
        var meta = pool.Meta;
        bool hopeless = false;
        double dark = 0;

        // Partition gear slots in a single pass (avoids 3 LINQ + ToDictionary allocations per call).
        var worn = boost?.Worn ?? new Dictionary<string, string>(gear.Count, StringComparer.Ordinal);
        List<string>? tbItems = null;
        List<string>? prayers = null;
        string? imbId = null;
        foreach (var (k, v) in gear)
        {
            if (IsGear(k))
            {
                if (boost is null) worn[k] = v;
            }
            else if (k.StartsWith(ToolbeltPrefix, StringComparison.Ordinal)) (tbItems ??= []).Add(v);
            else if (k.StartsWith(PrayerPrefix, StringComparison.Ordinal)) (prayers ??= []).Add(v);
            else if (k == ImbuementKey) imbId = v;
        }
        IReadOnlyList<string> prayerList;
        string prayersKey;
        if (prayers is null) { prayerList = []; prayersKey = ""; }
        else
        {
            if (prayers.Count > 1) prayers.Sort(StringComparer.Ordinal);
            prayerList = prayers;
            prayersKey = prayers.Count == 1 ? prayers[0] : string.Join(",", prayers);
        }

        var l = new CombatLoadout(worn, stance, spell, prayerList, pool.Food, slayerTask, slayerTargets);
        string imb = imbId is null ? "" : CombatFight.ActiveImbuement(data, l, imbId)?.Id ?? "";
        // Player base gear/spell stats do not vary across enemies in a dungeon or Slayer mix: compute once.
        var basePlayerSetup = boost?.Player ?? pool.Queue?.Basis(l) ?? CombatFight.PlayerSetup(data, pool.Levels, l, EmptyMods, 0);
        string pStyle = meta.Stances.TryGetValue(basePlayerSetup.StanceId, out var psDef) ? psDef.StyleId : "";
        double dot = 0;
        if (dotPerSecond is not null)
        {
            foreach (var id in worn.Values) dot += dotPerSecond.GetValueOrDefault(id);
            if (tbItems is not null) foreach (var id in tbItems) dot += dotPerSecond.GetValueOrDefault(id);
        }

        double cycle = 0, taken = 0, weightSum = 0, xp = 0, bigHits = 0, misses = 0;
        foreach (var slice in fight.Slices)
        {
            var enemy = slice.Enemy;
            var area = slice.Area;
            var fb = fightBases.GetOrAdd($"{enemy.Id}|{area?.Id}|{imb}|{prayersKey}",
                _ => CombatFight.FightModifiers(data, combatBase, l, enemy, area, imbId, resolveConditions: false));
            var m = new ModifierSet();
            Func<JsonElement, bool?> cond = c => CombatFight.PlayerCondition(data, l, c, enemy.Id, area);
            if (boost is null) m.AddEntriesResolved(fb, cond);
            else boost.AddBase(m, fb, cond);
            foreach (var id in worn.Values)
                if (pool.GetInfo(id) is { } xi) m.AddEntriesResolved(xi.Mods, cond);
            if (tbItems is not null)
                foreach (var id in tbItems) m.AddEntriesResolved(pool.GetTbMods(id), cond);
            AddSetsResolved(pool, m, worn, cond);
            CombatFight.AddMatchupModifiers(data, m, pStyle, slice.DominantStyle, basePlayerSetup.ElementId, slice.Base.Element);
            var pSetup = basePlayerSetup with { AreaDarkness = slice.Darkness, Mods = m };
            var p = pool.Queue?.Compute(pSetup, slice.DominantStance, slice.Base.DamageType) ?? CombatModel.ComputeFast(data, pSetup, onlyEvasionStance: slice.DominantStance, onlyPowerType: pSetup.DamageTypeId, onlyProtectionType: slice.Base.DamageType);
            var eSetup = CombatFight.EnemySetup(enemy, slice.DominantStance, m);
            var e = pool.Queue?.Compute(eSetup, pSetup.StanceId, pSetup.DamageTypeId)
                ?? boost?.Enemy.Compute(eSetup, pSetup.StanceId, pSetup.DamageTypeId)
                ?? CombatModel.ComputeFast(data, eSetup, onlyEvasionStance: pSetup.StanceId, onlyPowerType: slice.Base.DamageType, onlyProtectionType: pSetup.DamageTypeId);
            double hit = CombatModel.Immune(p, e, m) ? 0 : CombatModel.HitChance(p, e, m);
            double hits = CombatModel.LandedHitsToKill(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                CombatModel.DamageFactor(p, e, m, p.Setup.DamageTypeId), e.Armour, e.MaxWard, e.MaxHitpoints, out double mean);
            double perTurn = SpecialFactor(pool, worn.Values, p.MinHit, p.MaxHit, out double strikes);
            double attacks = 1e9;
            bool blind = p.DarknessPenalty >= CombatModel.MaxDarkness;
            if (hit > 0 && mean > 0 && !double.IsInfinity(hits) && !blind)
            {
                double turns = hits / (hit * perTurn);
                if (dot > 0) turns = e.MaxHitpoints / (e.MaxHitpoints / turns + dot * p.AttackInterval / 1000);
                attacks = turns + 0.5;
            }
            else
            {
                hopeless = true;
                dark += Math.Max(0, p.DarknessPenalty - (CombatModel.MaxDarkness - 1));
            }
            double killSec = screen is not null && hit > 0 && !blind
                ? screen.BoostedSeconds(worn, spell, p, e, m, hit)
                : attacks * p.AttackInterval / 1000;
            double spawn = Math.Max(3000 * (1 + m.QueryTotal("MelvorBase:CombatAction", "PercentSpawnInterval", SpawnCtx))
                + m.QueryTotal("MelvorBase:CombatAction", "FlatSpawnInterval", SpawnCtx), 250) / 1000;
            double q = CombatModel.Immune(e, p, m) ? 0 : CombatModel.HitChance(e, p, m);
            double em = CombatModel.MeanHitDamage(e.MinHit, e.MaxHit, e.CritChance, e.CritMultiplier, p.DamageNegationChance,
                CombatModel.DamageFactor(e, p, m, e.Setup.DamageTypeId), p.Armour);
            double count = slice.Count;
            cycle += count * (killSec + spawn);
            taken += count * (killSec * 1000 / Math.Max(e.AttackInterval, 1)) * q * em;
            weightSum += count;
            // A screening estimate only. A slower kill can leave more time for incoming attacks
            // between spawns. The final rates always come from misses in the seeded engine.
            if (evades) misses += count * (killSec * 1000 / Math.Max(e.AttackInterval, 1)) * (1 - q);
            if (objective is not null && hit > 0 && mean > 0)
            {
                // Prayer XP is nonlinear per landed hit. Two 60% hits earn XP twice.
                // The kill clock above still uses the total damage per turn.
                double meanStrike = splitPrayerHits && strikes > 1 ? mean * perTurn / strikes : mean;
                xp += count * TrainingXpPerKill(data, objective, m, l, enemy.Id, stance, pStyle, e, hit, meanStrike);
            }
            if (hitBoost is not null && hopeless) return (double.NegativeInfinity, 0, dark);
            if (bigHitAt is { } big && hit > 0 && mean > 0 && e.MaxHitpoints >= big)
            {
                if (hitBoost is not null)
                {
                    double factor = CombatModel.DamageFactor(p, e, m, p.Setup.DamageTypeId);
                    hitBoost.Peak = p.MaxHit * factor;
                    hitBoost.Accuracy = hit;
                    double chance = CombatModel.ChanceAtLeast(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier,
                        e.DamageNegationChance, factor, e.Armour, big);
                    if (chance == 0) return (BelowThreshold(p.MaxHit, factor), taken / cycle * 3600, 0);
                    bigHits += count * (attacks - 0.5) * hit * chance;
                    continue;
                }
                var (_, dist) = CombatModel.HitDamage(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                    CombatModel.DamageFactor(p, e, m, p.Setup.DamageTypeId), e.Armour);
                bigHits += count * (attacks - 0.5) * hit * dist.Where(x => x.Damage >= big).Sum(x => x.P);
            }
        }
        if (hopeless || cycle <= 0) return (0, 0, dark);
        if (evades) return (misses / cycle * 3600, taken / cycle * 3600, 0);
        if (objective is not null) return (xp / cycle * 3600, taken / cycle * 3600, 0);
        if (bigHitAt is not null) return (bigHits / cycle * 3600, taken / cycle * 3600, 0);
        double perHour = 3600 / cycle * (fight.IsDungeon ? 1 : weightSum);
        return (perHour, taken / cycle * 3600, 0);
    }

    private static double SpecialFactor(PreparedOptimizerPool pool, IEnumerable<string> worn, int minHit, int maxHit, out double strikes)
    {
        double chance = 0, normal = 0, max = 0;
        strikes = 1;
        foreach (var id in worn)
            if (pool.GetInfo(id) is { } x)
            {
                chance += x.SpChance;
                normal += x.SpNormal;
                max += x.SpMax;
                strikes += x.ExtraHits;
            }
        if (chance <= 0) return 1;
        double meanRoll = Math.Max(1, (minHit + maxHit) / 2.0);
        return Math.Max(0.05, 1 - chance + normal + max * maxHit / meanRoll);
    }

    public static OptimizerResult Find(PreparedOptimizerPool pool, PreparedFight fight, OptimizerSearchOptions opts,
        CancellationToken cancel = default, Action<OptimizerProgress>? progress = null) =>
        Find(pool, fight, opts, cancel, progress, null);

    private static OptimizerResult Find(PreparedOptimizerPool pool, PreparedFight fight, OptimizerSearchOptions opts,
        CancellationToken cancel, Action<OptimizerProgress>? progress, Variants? variants)
    {
        var data = pool.Data;
        var originalPins = opts.Pinned;
        var meta = pool.Meta;
        var notes = new List<string>();
        bool mix = fight.IsMix;
        bool dungeon = fight.IsDungeon;
        int darkness = fight.MaxDarkness;

        // Effective start (excluding consumables when requested).
        var start = opts.ExcludeConsumableToolbelt
            ? opts.Start.Where(kv => !(kv.Key.StartsWith(ToolbeltPrefix, StringComparison.Ordinal) && pool.ConsumableToolbelt.Contains(kv.Value)))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)
            : opts.Start;

        // Fight references: precomputed for the enemy/area/mix, plus any start/pinned items.
        var extraItems = start.Values.Concat(opts.Pinned.Values.OfType<string>()).ToList();
        var fightRefs = extraItems.Count == 0
            ? fight.BaseFightRefs
            : new HashSet<string>(fight.BaseFightRefs, StringComparer.Ordinal);
        if (extraItems.Count > 0)
            fightRefs.UnionWith(FightReferences(data, [], null, extraItems));

        bool areaEffect = fight.HasAreaEffect;
        bool Matters(ModifierSet m) => m.Entries.Any(e => e.StatsType switch
        {
            "MelvorBase:CombatEffect" => e.Context.FirstOrDefault(c => c.StartsWith("Effect=", StringComparison.Ordinal)) is not { } ef
                || fightRefs.Contains(ef["Effect=".Length..]),
            "MelvorBase:CombatAreas" => areaEffect,
            _ => false,
        });
        var relevant = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, m) in pool.EffectModifierSources)
            if (Matters(m)) relevant.Add(id);
        var special = new HashSet<string>(pool.BaseSpecial, StringComparer.Ordinal);
        special.UnionWith(relevant);

        // Weapons × stances to try (filtered from precomputed table).
        bool weaponPinned = opts.Pinned.TryGetValue(Weapon, out var pinnedWeapon);
        var combos = new List<(string? Weapon, string Stance, bool UsesSpells, IReadOnlyList<string> Spells)>();
        bool FilterStance(string st, string style) =>
            (opts.Stance is null || st == opts.Stance)
            && (opts.Style is null || style == opts.Style)
            && (opts.Objective is not { } obj || obj.Allows(data, st));

        if (weaponPinned)
        {
            var matched = pool.WeaponStances.Where(ws => ws.Weapon == pinnedWeapon).ToList();
            if (matched.Count == 0)
            {
                if (pinnedWeapon is not null) pool.GetInfo(pinnedWeapon);
                var probe = new CombatLoadout(pinnedWeapon is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [Weapon] = pinnedWeapon }, null, null, [], null);
                foreach (var st in CombatFight.Stances(data, probe))
                {
                    string style = meta.Stances.TryGetValue(st, out var sd) ? sd.StyleId : "";
                    if (!FilterStance(st, style)) continue;
                    bool usesSpells = meta.Styles.TryGetValue(style, out var stObj) && stObj.UsesSpells;
                    combos.Add((pinnedWeapon, st, usesSpells, usesSpells ? SpellsFor(data, pinnedWeapon, st, pool.Spells) : []));
                }
            }
            else
            {
                foreach (var ws in matched)
                    if (FilterStance(ws.Stance, ws.Style)) combos.Add((ws.Weapon, ws.Stance, ws.UsesSpells, ws.Spells));
            }
        }
        else
        {
            foreach (var ws in pool.WeaponStances)
                if (FilterStance(ws.Stance, ws.Style)) combos.Add((ws.Weapon, ws.Stance, ws.UsesSpells, ws.Spells));
        }

        if (combos.Count == 0)
            return new OptimizerResult([], 0, 0, [opts.Objective is { } o && o.StanceSkills.Any()
                ? $"No stance you can use trains all of {string.Join(", ", o.StanceSkills.Select(s => data.Get("EntityConfig", s)?.DisplayName ?? s))}."
                : "No weapon and stance fits the pins and the item choice."]);

        // Per-slot pools: reuse dominance-pruned gear pools from pool, apply pins and consumable filter.
        var pools = new Dictionary<string, List<string?>>(pool.RawSlots.Count, StringComparer.Ordinal);
        foreach (var s in pool.RawSlots)
        {
            if (s.SlotId == Weapon) continue;
            if (opts.Pinned.TryGetValue(s.SlotId, out var pin)) { pools[s.SlotId] = [pin]; continue; }
            if (IsGear(s.SlotId))
            {
                pools[s.SlotId] = pool.PrunedGearPools.TryGetValue(s.SlotId, out var pruned) ? pruned : [null];
                continue;
            }
            if (opts.ExcludeConsumableToolbelt && s.SlotId.StartsWith(ToolbeltPrefix, StringComparison.Ordinal))
                pools[s.SlotId] = [.. s.Pool.Where(id => !pool.ConsumableToolbelt.Contains(id)).Distinct(StringComparer.Ordinal).Cast<string?>(), null];
            else
                pools[s.SlotId] = [.. s.Pool.Distinct(StringComparer.Ordinal).Cast<string?>(), null];
        }
        foreach (var (k, id) in opts.Pinned) if (!pools.ContainsKey(k) && k != Weapon) pools[k] = [id];

        var prayers = opts.MinPrayerCost > 0 ? new PrayerChoices(data, pools, opts.MinPrayerCost) : null;
        if (prayers is { Starts.Count: 0 })
            return new OptimizerResult([], 0, 0, ["No allowed prayers reach the required base cost."], 0);

        var combatBase = opts.Objective is not null ? pool.TrainingCombatBase : pool.CombatBase;
        var fightBases = fight.FightBasesFor(combatBase);
        int screened = 0;
        Dictionary<string, double>? dotPerSecond = null;
        int combosDone = 0;
        var imbuementPool = pools.GetValueOrDefault(ImbuementKey);
        var imbuements = variants is not null && imbuementPool is not null ? string.Join('\0', imbuementPool) : null;
        bool startsImbued = start.TryGetValue(ImbuementKey, out var initial) && imbuementPool?.Contains(initial) == true;

        static double LightOf(ModifierSet m) => m.Entries.Sum(e => e.Name == "FlatLight" ? e.Value : e.Name == "FlatDarkness" ? -e.Value : 0);
        Dictionary<string, string>? lightSeed = null;
        if (darkness > 0)
        {
            var seed = new Dictionary<string, string>(start, StringComparer.Ordinal);
            var seedTb = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (slot, slotPool) in pools)
            {
                if (slot == Weapon || opts.Pinned.ContainsKey(slot) || !(IsGear(slot) || slot.StartsWith(ToolbeltPrefix))) continue;
                string? brightest = null;
                double most = 0;
                foreach (var id in slotPool.OfType<string>())
                {
                    double light;
                    if (IsGear(slot))
                    {
                        var x = pool.GetInfo(id);
                        if (x is null || x.AmmoType is not null || x.Occupies.Contains(Weapon)) continue;
                        light = LightOf(x.Mods);
                    }
                    else
                    {
                        if (seedTb.Contains(id)) continue;
                        light = LightOf(pool.GetTbMods(id));
                    }
                    if (light > most) { most = light; brightest = id; }
                }
                if (brightest is null) continue;
                seed[slot] = brightest;
                if (!IsGear(slot)) seedTb.Add(brightest);
            }
            if (!seed.OrderBy(kv => kv.Key).SequenceEqual(start.OrderBy(kv => kv.Key))) lightSeed = seed;
        }

        var po = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = opts.MaxParallelism ?? -1 };
        progress?.Invoke(new OptimizerProgress("screening", 0, combos.Count));
        // A tie on kills, damage taken and ammo can still change the stance, XP and supplies in a plan.
        // Keep the search order through each parallel stage so worker timing cannot break a tie.
        int seeds = lightSeed is null ? 1 : 2;
        var screenedCombos = new ScreenResult?[combos.Count * seeds];
        void ScreenAt(int i)
        {
            try
            {
                screenedCombos[i * seeds] = ScreenCombo(combos[i]);
                if (lightSeed is not null) screenedCombos[i * seeds + 1] = ScreenCombo(combos[i], lightSeed);
            }
            finally { progress?.Invoke(new OptimizerProgress("screening", Interlocked.Increment(ref combosDone), combos.Count)); }
        }
        if (po.MaxDegreeOfParallelism == 1)
        {
            for (int i = 0; i < combos.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                ScreenAt(i);
            }
        }
        else Parallel.For(0, combos.Count, po, ScreenAt);
        var results = screenedCombos.OfType<ScreenResult>().ToList();

        (double Kph, double Taken, double Dark) Score(Dictionary<string, string> gear, string stance, string? spell, bool evades = false) =>
            ScoreCore(pool, fight, combatBase, fightBases, gear, stance, spell,
                opts.SlayerTask, opts.SlayerTargets, opts.Objective, opts.BigHitAt, dotPerSecond, ref screened, evades);

        ScreenResult? ScreenCombo((string? Weapon, string Stance, bool UsesSpells, IReadOnlyList<string> Spells) combo,
            Dictionary<string, string>? from = null, bool evades = false)
        {
            var gear = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (slot, id) in from ?? start)
                if (slot != Weapon && pools.TryGetValue(slot, out var p) && p.Contains(id)
                    && (!IsGear(slot) || pool.Copies is not { } cp || gear.Values.Count(v => v == id) < cp.GetValueOrDefault(id, long.MaxValue))) gear[slot] = id;
            foreach (var (slot, id) in opts.Pinned) { if (id is null) gear.Remove(slot); else gear[slot] = id; }
            foreach (var slot in gear.Keys.Where(k => Group(k) is not null).ToList())
                if (gear.Any(kv => kv.Key != slot && Group(kv.Key) == Group(slot) && kv.Value == gear[slot] && string.CompareOrdinal(kv.Key, slot) < 0)
                    && !opts.Pinned.ContainsKey(slot)) gear.Remove(slot);
            if (combo.Weapon is { } wid) Place(gear, Weapon, wid); else gear.Remove(Weapon);
            var wi = combo.Weapon is null ? null : pool.GetInfo(combo.Weapon);
            List<string?> AllowedIn(string slot) => !IsGear(slot) ? pools[slot] : pools[slot].Where(id => id is null
                || pool.GetInfo(id)?.AmmoType is not { } at || (wi?.RequiredAmmo == at) || opts.Pinned.ContainsKey(slot)).ToList();
            foreach (var slot in gear.Keys.ToList())
                if (slot != Weapon && IsGear(slot) && gear.TryGetValue(slot, out var id) && pool.GetInfo(id)?.AmmoType is { } at && wi?.RequiredAmmo != at && !opts.Pinned.ContainsKey(slot)) gear.Remove(slot);
            if (wi?.RequiredAmmo is { } need && !GearOf(gear).Values.Any(id => pool.GetInfo(id)?.AmmoType == need))
            {
                var ammoSlot = pools.Keys.Where(IsGear).FirstOrDefault(sl => pools[sl].Any(id => id is not null && pool.GetInfo(id)?.AmmoType == need));
                if (ammoSlot is null) return null;
                gear[ammoSlot] = pools[ammoSlot].First(id => id is not null && pool.GetInfo(id)?.AmmoType == need)!;
            }
            var blocked = wi?.Occupies ?? [];
            foreach (var b in blocked) gear.Remove(b);
            if (prayers is not null && !prayers.Meets(gear)) prayers.Apply(gear, prayers.Starts[0]);

            string? spell = null;
            bool magic = combo.UsesSpells;
            if (!magic) gear.Remove(ImbuementKey);
            var spells = combo.Spells;
            double best = Score(gear, combo.Stance, spells.Count > 0 ? spells[0] : null, evades).Kph;
            if (spells.Count > 0)
            {
                spell = spells[0];
                for (int si = 1; si < spells.Count; si++) { double v = Score(gear, combo.Stance, spells[si], evades).Kph; if (v > best) { best = v; spell = spells[si]; } }
            }
            // Spell selection above uses the current pool. Once selected,
            // the first pass only needs that spell and any eligible imbuements.
            // Recompute seeded improvements after recalibrating damage.
            var screens = from is null && dotPerSecond is null && !evades ? variants?.Screens : null;
            var key = new ScreenKey(combo.Weapon, combo.Stance, spell, magic ? imbuements : null, startsImbued);
            if (screens is not null && screens.TryGetValue(key, out var previous)) return previous;
            var cur = Score(gear, combo.Stance, spell, evades);
            for (int pass = 0; pass < 2; pass++)
            {
                bool changed = false;
                foreach (var slot in pools.Keys)
                {
                    if (opts.Pinned.ContainsKey(slot) || blocked.Contains(slot)) continue;
                    if (slot == ImbuementKey && !magic) continue;
                    foreach (var id in AllowedIn(slot))
                    {
                        gear.TryGetValue(slot, out var had);
                        if (id == had) continue;
                        if (id is not null && Group(slot) is { } grp && gear.Any(kv => kv.Key != slot && kv.Key.StartsWith(grp) && kv.Value == id)) continue;
                        if (IsGear(slot))
                        {
                            if (wi?.RequiredAmmo is { } need2 && had is not null && pool.GetInfo(had)?.AmmoType == need2 && (id is null || pool.GetInfo(id)?.AmmoType != need2)) continue;
                            if (id is not null && (pool.GetInfo(id)?.Occupies.Contains(Weapon) ?? false)) continue;
                            if (id is not null && pool.Copies is { } copies && OutOfCopies(gear, id, copies.GetValueOrDefault(id, long.MaxValue))) continue;
                        }
                        var trial = new Dictionary<string, string>(gear);
                        if (id is null) trial.Remove(slot); else trial[slot] = id;
                        if (prayers is not null && slot.StartsWith(PrayerPrefix, StringComparison.Ordinal) && !prayers.Meets(trial)) continue;
                        var v = Score(trial, combo.Stance, spell, evades);
                        if (Better(v, cur)) { gear = trial; cur = v; changed = true; }
                    }
                }
                if (!changed) break;
            }
            var result = new ScreenResult(gear, combo.Stance, spell, cur.Kph, cur.Taken);
            screens?.TryAdd(key, result);
            return result;
        }

        // Items whose damage the formulas can't see: combat effects (bleed, poison…), special attacks (their effects), reflect.
        bool DotSource(string key, string id)
        {
            static bool Reflects(ModifierSet m) => m.Entries.Any(e => e.Name.Contains("Reflect", StringComparison.Ordinal));
            if (key.StartsWith(ToolbeltPrefix)) return pool.GetTbMods(id) is { } tm && (tm.CombatEffects.Count > 0 || Reflects(tm));
            return IsGear(key) && pool.GetInfo(id) is { } x && (x.Mods.CombatEffects.Count > 0 || x.SpChance > 0 || Reflects(x.Mods));
        }

        Dictionary<string, double>? Calibrate()
        {
            var phaseA = results.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).ToList();
            if (phaseA.Count == 0) return null;
            Dictionary<string, string> Strip(Dictionary<string, string> g) => g.Where(kv => kv.Key == Weapon || !DotSource(kv.Key, kv.Value))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            var top = phaseA[0];
            var refGear = Strip(top.Gear);
            var blocked = refGear.TryGetValue(Weapon, out var w0) && pool.GetInfo(w0) is { } wi0 ? wi0.Occupies : [];
            var runs = new List<(string? Item, Dictionary<string, string> Gear, string Stance, string? Spell)> { (null, refGear, top.Stance, top.Spell) };
            var others = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (slot, slotPool) in pools)
            {
                if (opts.Pinned.ContainsKey(slot) || blocked.Contains(slot) || slot == ImbuementKey || slot.StartsWith(PrayerPrefix)) continue;
                foreach (var id in slotPool.OfType<string>())
                {
                    if (!DotSource(slot, id) || (IsGear(slot) && pool.GetInfo(id)?.AmmoType is not null) || !others.Add(id)) continue;
                    runs.Add((id, new Dictionary<string, string>(refGear, StringComparer.Ordinal) { [slot] = id }, top.Stance, top.Spell));
                }
            }
            double bestKph = phaseA[0].Kph;
            foreach (var g in phaseA.Where(r => r.Gear.TryGetValue(Weapon, out var w) && DotSource(Weapon, w) && r.Kph >= 0.5 * bestKph)
                         .GroupBy(r => r.Gear[Weapon]).Select(g => g.First()).Take(12))
                runs.Add((g.Gear[Weapon], Strip(g.Gear), g.Stance, g.Spell));
            if (runs.Count == 1) return null;
            var dot = new double?[runs.Count];
            Parallel.For(0, runs.Count, po, i => dot[i] = CalibrationRun(runs[i].Gear, runs[i].Stance, runs[i].Spell));
            if (dot[0] is not { } refDot) return null;
            var map = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 1; i < runs.Count; i++)
                if (runs[i].Item is { } id && dot[i] is { } d)
                    map[id] = runs[i].Gear.GetValueOrDefault(Weapon) == id && !others.Contains(id) ? d : Math.Max(0, d - refDot);
            if (w0 is not null && DotSource(Weapon, w0) && !map.ContainsKey(w0)) map[w0] = refDot;
            return map.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }

        double? CalibrationRun(Dictionary<string, string> g, string stance, string? spell)
        {
            var key = variants is null ? default : FightKey.Of(g, stance, spell);
            if (variants is not null && variants.Calibration.TryGetValue(key, out var known)) return known;
            try
            {
                var worn = GearOf(g);
                var tb = ToolbeltOf(g);
                var l = new CombatLoadout(worn, stance, spell, PrayersOf(g), pool.Food, opts.SlayerTask, opts.SlayerTargets);
                var mods = new ModifierSet();
                mods.AddEntries(pool.BaseMods);
                PlayerModifiers.AddEquipment(data, mods, worn.Values.ToHashSet());
                AddToolbelt(data, mods, tb.Values);
                var food = pool.Food is null ? null : new CombatFood(pool.Food, null, mods);
                var engine = new CombatEngine(new CombatSetupInput(data, pool.Levels, l, mods, fight.PrimaryEnemy, fight.PrimaryArea, food, ImbOf(g), Toolbelt: tb), 777);
                engine.Run(e => e.Tally.Kills >= 300, (long)(10 * CombatEngine.TicksPerHour));
                var t = engine.Tally;
                if (t.FightTicks == 0 || t.Kills == 0) return null;
                double rate = t.DamageDealt.Where(kv => kv.Key != "Attacks").Sum(kv => kv.Value) / (t.FightTicks / CombatEngine.TicksPerSecond);
                variants?.Calibration.TryAdd(key, rate);
                return rate;
            }
            catch (Exception) { return null; }
        }

        // Damage over time and reflect: measured in this fight, then every screened loadout scored again and the best ones
        // improved again with it (only when simulating: screening-only callers keep the plain formulas).
        var screenedAll = results;
        if (opts.Simulate && Calibrate() is { Count: > 0 } measured)
        {
            dotPerSecond = measured;
            var rescored = new List<ScreenResult>(results.Count);
            foreach (var r in results)
            {
                var v = Score(r.Gear, r.Stance, r.Spell);
                rescored.Add(r with { Kph = v.Kph, Taken = v.Taken });
            }
            var again = rescored.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).Take(12)
                .Concat(rescored.Where(r => r.Kph > 0 && r.Gear.TryGetValue(Weapon, out var w) && measured.ContainsKey(w))
                    .GroupBy(r => r.Gear[Weapon]).Select(g => g.MaxBy(r => r.Kph)!))
                .ToList();
            var comboLookup = combos.ToDictionary(c => (c.Weapon ?? "", c.Stance));
            var improved = new ScreenResult?[again.Count];
            Parallel.For(0, again.Count, po, i =>
            {
                var r = again[i];
                string? rw = r.Gear.GetValueOrDefault(Weapon);
                if (comboLookup.TryGetValue((rw ?? "", r.Stance), out var cb))
                    improved[i] = ScreenCombo(cb, r.Gear);
            });
            rescored.AddRange(improved.OfType<ScreenResult>());
            screenedAll = rescored;
        }

        // Final: the best screened loadouts, plus variants with items the formulas can't value, simulated.
        var ranked = screenedAll.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).ThenBy(r => r.Taken).ToList();
        var finals = new List<(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        static string FinalKey(Dictionary<string, string> g, string st, string? sp) =>
            $"{st}|{sp}|{string.Join(",", g.Select(kv => (IsGear(kv.Key) ? "" : kv.Key[..Math.Min(3, kv.Key.Length)]) + kv.Value).Order(StringComparer.Ordinal))}";
        void AddFinal(Dictionary<string, string> g, string st, string? sp, double kph)
        {
            if (prayers is not null && !prayers.Meets(g)) return;
            if (seen.Add(FinalKey(g, st, sp))) finals.Add((g, st, sp, kph));
        }

        (Dictionary<string, string> Gear, string Stance, string? Spell)? CurrentLoadout()
        {
            if (opts.StartStance is not { } stance) return null;
            var g = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (slot, id) in start)
                if (pool.SlotById.TryGetValue(slot, out var sl) && sl.Pool.Contains(id)) g[slot] = id;
            foreach (var (slot, id) in originalPins) { if (id is null) g.Remove(slot); else g[slot] = id; }
            g.TryGetValue(Weapon, out var w);
            var matched = combos.FirstOrDefault(c => c.Weapon == w && c.Stance == stance);
            if (matched.Stance is null) return null;
            if (w is not null && pool.GetInfo(w) is { } wi) foreach (var b in wi.Occupies) g.Remove(b);
            if (!matched.UsesSpells) g.Remove(ImbuementKey);
            var spells = matched.Spells;
            string? spell = !matched.UsesSpells ? null : opts.StartSpell is { } sp && spells.Contains(sp) ? sp : spells.FirstOrDefault();
            return (g, stance, spell);
        }
        foreach (var r in ranked.Take(12)) AddFinal(r.Gear, r.Stance, r.Spell, r.Kph);
        if (!ReferenceEquals(screenedAll, results))
            foreach (var r in results.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).ThenBy(r => r.Taken).Take(12))
                AddFinal(r.Gear, r.Stance, r.Spell, r.Kph);
        foreach (var r in ranked.Where(r => r.Gear.TryGetValue(Weapon, out var w) && special.Contains(w))
                     .GroupBy(r => r.Gear[Weapon]).Select(g => g.First()).Take(6))
            AddFinal(r.Gear, r.Stance, r.Spell, r.Kph);
        foreach (var firstPass in new[] { true, false })
        foreach (var r in ranked.Take(3))
        {
            var wi = r.Gear.TryGetValue(Weapon, out var w) ? pool.GetInfo(w) : null;
            foreach (var (slot, slotPool) in pools)
            {
                if (opts.Pinned.ContainsKey(slot) || (wi?.Occupies.Contains(slot) ?? false)) continue;
                foreach (var id in slotPool.OfType<string>().Where(id => (firstPass ? relevant.Contains(id) : special.Contains(id) && !relevant.Contains(id))
                    && (!IsGear(slot) || pool.GetInfo(id)?.AmmoType is null)))
                {
                    if (finals.Count >= 45) break;
                    if (Group(slot) is { } grp && r.Gear.Any(kv => kv.Key != slot && kv.Key.StartsWith(grp) && kv.Value == id)) continue;
                    if (slot == ImbuementKey && !(meta.Stances.TryGetValue(r.Stance, out var stDef) && meta.Styles.TryGetValue(stDef.StyleId, out var sty) && sty.UsesSpells)) continue;
                    var g = new Dictionary<string, string>(r.Gear) { [slot] = id };
                    AddFinal(g, r.Stance, r.Spell, r.Kph);
                }
            }
        }

        string? currentKey = null;
        if (opts.Simulate && CurrentLoadout() is { } cur)
        {
            currentKey = FinalKey(cur.Gear, cur.Stance, cur.Spell);
            AddFinal(cur.Gear, cur.Stance, cur.Spell, 0);
        }

        double screenBest = ranked.Count > 0 ? ranked[0].Kph : 0;
        if (!opts.Simulate)
            return new OptimizerResult([], screened, 0, notes, screenBest,
                finals.Take(3).Select(f => new ScreenedLoadout(f.Gear, f.Stance, f.Spell, f.Kph)).ToList());

        // A fast kill can give the enemy no attack turns at all. Try both turn directions
        // on the leading weapon/stance pairs, then rank them by actual base points credited.
        if (prayers is not null && opts.SpendPrayer)
            foreach (var seed in ranked.DistinctBy(r => (r.Gear.GetValueOrDefault(Weapon), r.Stance)).Take(4))
                foreach (var choice in prayers.Starts)
                {
                    var gear = new Dictionary<string, string>(seed.Gear, StringComparer.Ordinal);
                    prayers.Apply(gear, choice);
                    AddFinal(gear, seed.Stance, seed.Spell, Score(gear, seed.Stance, seed.Spell).Kph);
                }

        if (opts.GuildMeasure is { } measure)
            foreach (var r in GuildCandidates(measure, ranked, pool, pools, opts.Pinned))
                AddFinal(r.Gear, r.Stance, r.Spell, Score(r.Gear, r.Stance, r.Spell).Kph);

        // Keep the ordinary shortlist and its order intact. Only an evade search spends time
        // improving gear for incoming misses, starting with promising weapon/stance pairs.
        int ordinaryFinals = finals.Count;
        bool explore = opts.ExploreEvades && opts.Objective is null && opts.BigHitAt is null && !dungeon && !mix;
        if (explore)
        {
            var seedsForEvades = ranked.DistinctBy(r => (r.Gear.GetValueOrDefault(Weapon), r.Stance))
                .OrderByDescending(r => Score(r.Gear, r.Stance, r.Spell, evades: true).Kph)
                .Take(4).ToList();
            var improved = new ScreenResult?[seedsForEvades.Count];
            Parallel.For(0, improved.Length, po, i =>
            {
                var seed = seedsForEvades[i];
                var combo = combos.First(c => c.Weapon == seed.Gear.GetValueOrDefault(Weapon) && c.Stance == seed.Stance);
                improved[i] = ScreenCombo(combo, seed.Gear, evades: true);
            });
            foreach (var r in improved.OfType<ScreenResult>().Where(r => r.Kph > 0))
                AddFinal(r.Gear, r.Stance, r.Spell, Score(r.Gear, r.Stance, r.Spell).Kph);
        }

        var sims = new OptimizerCandidate?[finals.Count];
        int finalsDone = 0;
        int plannedLong = Math.Min(opts.FinalTop, finals.Count) + (currentKey is null ? 0 : 1);
        int total = finals.Count + plannedLong;
        progress?.Invoke(new OptimizerProgress("simulating", 0, total));
        Parallel.For(0, finals.Count, po, i =>
        {
            try { sims[i] = SimulateFinal(finals[i]); }
            finally { progress?.Invoke(new OptimizerProgress("simulating", Interlocked.Increment(ref finalsDone), total)); }
        });

        OptimizerCandidate? SimulateFinal((Dictionary<string, string> Gear, string Stance, string? Spell, double Kph) f,
            bool full = false)
        {
            var key = variants is null ? default : FightKey.Of(f.Gear, f.Stance, f.Spell, full);
            if (variants is not null && variants.Fights.TryGetValue(key, out var known))
                return known with { ScreenKillsPerHour = f.Kph };
            var worn = GearOf(f.Gear);
            var tb = ToolbeltOf(f.Gear);
            var l = new CombatLoadout(worn, f.Stance, f.Spell, PrayersOf(f.Gear), pool.Food, opts.SlayerTask, opts.SlayerTargets);
            var mods = LoadoutModifiers(data, pool.BaseMods, worn, tb);
            var food = pool.Food is null ? null : new CombatFood(pool.Food, null, mods);
            try
            {
                RunSummary run;
                List<MixPart>? parts = null;
                if (mix)
                {
                    double scale = full ? Math.Max(1.0, opts.FinalKills / 150.0) : 1;
                    long each = Math.Max(15, (long)Math.Ceiling(150 * scale / fight.Slices.Count));
                    parts = fight.Slices.Select(fi => new MixPart(fi.Enemy, fi.Area, CombatFight.Summarize(new CombatSetupInput(data, pool.Levels, l, mods,
                        fi.Enemy, fi.Area, food, ImbOf(f.Gear), Toolbelt: tb, BigHitAt: opts.BigHitAt), each, 5 * scale))).ToList();
                    run = CombatFight.MergeMix(parts.Select(x => x.Run).ToList());
                }
                else
                    run = MeasureFinal(new CombatSetupInput(data, pool.Levels, l, mods, fight.PrimaryEnemy, fight.PrimaryArea, food, ImbOf(f.Gear),
                        Toolbelt: tb, BigHitAt: opts.BigHitAt), full ? opts.FinalKills : 150, full && opts.RecordHits);
                double ammo = worn.Values.Where(id => pool.GetInfo(id)?.AmmoType is not null).Sum(id => run.UsedPerHour.GetValueOrDefault(id));
                if (run.CantAttack is not null) return null;
                var candidate = new OptimizerCandidate(worn, tb, l.Prayers, CombatFight.ActiveImbuement(data, l, ImbOf(f.Gear))?.Id,
                    f.Stance, f.Spell, run, f.Kph, ammo, parts);
                variants?.Fights.TryAdd(key, candidate);
                return candidate;
            }
            catch (Exception) { }
            return null;
        }

        static double PrayerRate(RunSummary r) => r.KillsPerHour > 0 ? r.Prayer.CreditPerHour : 0;
        double EventRate(RunSummary r) => r.KillsPerHour > 0 ? r.Guild.Rate(opts.GuildMeasure!) : 0;
        Comparison<OptimizerCandidate> order = opts.GuildMeasure is not null ? (a, b) => CompareBy(EventRate, a, b)
            : opts.SpendPrayer ? (a, b) => CompareBy(PrayerRate, a, b)
            : opts.Objective is { } objective ? (a, b) => CompareBy(r => objective.Of(r), a, b)
            : opts.BigHitAt is not null ? (a, b) => CompareBy(r => r.BigHitsPerHour, a, b) : Compare;
        var comparer = Comparer<OptimizerCandidate>.Create(order);
        var simmed = Enumerable.Range(0, ordinaryFinals).Where(i => sims[i] is not null)
            .Select(i => (C: sims[i]!, F: finals[i])).OrderBy(x => x.C, comparer).ToList();
        var longList = simmed.Take(opts.FinalTop).ToList();
        if (currentKey is not null && !longList.Any(x => FinalKey(x.F.Gear, x.F.Stance, x.F.Spell) == currentKey)
            && simmed.FirstOrDefault(x => FinalKey(x.F.Gear, x.F.Stance, x.F.Spell) == currentKey) is { C: not null } curSim)
            longList.Add(curSim);
        int ordinaryLong = longList.Count;
        if (explore)
        {
            var top = Enumerable.Range(0, sims.Length)
                .Where(i => sims[i] is { Run.KillsPerHour: > 0, Run.EvadesPerHour: > 0 })
                .OrderBy(i => sims[i]!.Run.DeathsPerHour > 0)
                .ThenByDescending(i => sims[i]!.Run.EvadesPerHour).Take(3);
            foreach (int i in top)
                if (!longList.Any(x => ReferenceEquals(x.C, sims[i]))) longList.Add((sims[i]!, finals[i]));
        }
        total = finals.Count + longList.Count;
        progress?.Invoke(new OptimizerProgress("simulating", finalsDone, total));
        var longSims = new (OptimizerCandidate? C, bool Current)[longList.Count];
        Parallel.For(0, longList.Count, po, i =>
        {
            try
            {
                var f = longList[i].F;
                if (SimulateFinal(f, full: true) is { } c)
                {
                    var kept = DropIdleConsumables(c, f, i >= ordinaryLong);
                    longSims[i] = (kept, currentKey is not null && ReferenceEquals(kept, c) && FinalKey(f.Gear, f.Stance, f.Spell) == currentKey);
                }
            }
            finally { progress?.Invoke(new OptimizerProgress("simulating", Interlocked.Increment(ref finalsDone), total)); }
        });
        var ranked2 = longSims.Take(ordinaryLong).Where(x => x.C is not null).OrderBy(x => x.C!, comparer).ToList();
        var best = ranked2.Select(x => x.C!).Where(c => Measure(c) > 0).Take(8).ToList();
        if (best.Count == 0 && ranked2.Count > 0)
            notes.Add(opts.GuildMeasure is not null && ranked2.Any(x => x.C!.Run.KillsPerHour > 0)
                ? "No winning loadout earned progress on this Guild task."
                : ranked.Count == 0 && darkness > 0
                ? $"No loadout found can hit here: the area's darkness ({darkness}) leaves no accuracy without enough light."
                : "No loadout found wins a fight here: every one simulated died or got no kills.");
        if (best.Count > 0 && best[0].Run.DeathsPerHour > 0) notes.Add("Every loadout found dies in this fight (a single hit can kill between auto-eats).");
        if (ranked2.Count > 0 && ranked2[0].Current) notes.Add("Your current loadout is already the best one found.");
        return new OptimizerResult(best, screened, finals.Count + longList.Count, notes, screenBest)
        {
            EvadeCandidates = [.. longSims.Skip(ordinaryLong).Select(x => x.C).OfType<OptimizerCandidate>()
                .Where(c => c.Run.KillsPerHour > 0 && c.Run.EvadesPerHour > 0)],
        };

        void Place(Dictionary<string, string> g, string slot, string id) => g[slot] = id;

        OptimizerCandidate DropIdleConsumables(OptimizerCandidate c, (Dictionary<string, string> Gear, string Stance, string? Spell, double Kph) f, bool evades)
        {
            var gear = f.Gear;
            foreach (var key in gear.Keys.Where(k => k.StartsWith(ToolbeltPrefix) && !opts.Pinned.ContainsKey(k) && IsConsumableToolbelt(data, gear[k])).ToList())
            {
                var without = new Dictionary<string, string>(gear, StringComparer.Ordinal);
                without.Remove(key);
                if (SimulateFinal((without, f.Stance, f.Spell, f.Kph), full: true) is not { } bare) continue;
                if (evades && !(bare.Run.KillsPerHour > 0)) continue;
                double with = evades ? c.Run.EvadesPerHour : Measure(c);
                double plain = evades ? bare.Run.EvadesPerHour : Measure(bare);
                if (plain >= with * 0.99 && bare.Run.DeathsPerHour <= c.Run.DeathsPerHour) { c = bare; gear = without; }
            }
            return c;
        }

        double Measure(OptimizerCandidate c) => opts.GuildMeasure is not null ? EventRate(c.Run)
            : opts.SpendPrayer ? PrayerRate(c.Run)
            : opts.Objective is { } o ? o.Of(c.Run) : opts.BigHitAt is not null ? c.Run.BigHitsPerHour
            : dungeon ? c.Run.DungeonsPerHour : c.Run.KillsPerHour;
    }

    /// <summary>
    /// The search without these items: gone from every slot's pool (ammo, toolbelt potions…) and the starting loadout, and no
    /// spell or imbuement whose runes include one. A pin to one of them is dropped (the slot is searched instead).
    /// </summary>
    public static OptimizerInput Without(OptimizerInput input, IReadOnlySet<string> items)
    {
        if (items.Count == 0) return input;
        var data = input.Data;
        bool UsesRune(string type, string id) => data.Get(type, id) is { } o && o.Json.TryGetProperty("RuneCosts", out var rc)
            && rc.ValueKind == JsonValueKind.Array && rc.EnumerateArray().Any(x => ActionCtx.Str(x, "Item") is { } r && items.Contains(r));
        var slots = input.Slots.Select(sl => sl with
        {
            Pool = sl.Pool.Where(id => !items.Contains(id) && !(sl.SlotId == ImbuementKey && UsesRune("Imbuement", id))).ToList(),
        }).ToList();
        return input with
        {
            Slots = slots,
            Start = input.Start.Where(kv => !items.Contains(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            Pinned = input.Pinned.Where(kv => kv.Value is null || !items.Contains(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            Spells = input.Spells.Where(sp => !UsesRune("MagicSpell", sp)).ToList(),
        };
    }

    /// <summary>A toolbelt item that is used up (ConsumesOn triggers): potions, not belts.</summary>
    internal static bool IsConsumableToolbelt(GameData data, string itemId) =>
        data.Get("Item", itemId) is { } it && it.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
        && c.TryGetProperty("MelvorBase:Toolbelt", out var tb) && tb.TryGetProperty("ConsumesOn", out var on) && on.ValueKind == JsonValueKind.Array && on.GetArrayLength() > 0;

    /// <summary>No kills (never wins a fight) last, then deaths; kills (or runs) per hour first; within 1 % the lower HP lost per hour; then the lower ammo use.</summary>
    private static int Compare(OptimizerCandidate a, OptimizerCandidate b)
    {
        double ra = a.Run.DungeonsPerHour > 0 || b.Run.DungeonsPerHour > 0 ? a.Run.DungeonsPerHour : a.Run.KillsPerHour;
        double rb = a.Run.DungeonsPerHour > 0 || b.Run.DungeonsPerHour > 0 ? b.Run.DungeonsPerHour : b.Run.KillsPerHour;
        // One that never wins a fight is no loadout: it can't die either (the fight never ends), so it would rank first.
        int z = (rb > 0).CompareTo(ra > 0);
        if (z != 0) return z;
        int d = (a.Run.DeathsPerHour > 0).CompareTo(b.Run.DeathsPerHour > 0);
        if (d != 0) return d;
        if (Math.Abs(ra - rb) > 0.01 * Math.Max(ra, rb)) return rb.CompareTo(ra);
        double ta = a.Run.DamageTakenPerHour, tb = b.Run.DamageTakenPerHour;
        if (Math.Abs(ta - tb) > 0.01 * Math.Max(ta, tb) + 1) return ta.CompareTo(tb);
        if (a.AmmoPerHour != b.AmmoPerHour) return a.AmmoPerHour.CompareTo(b.AmmoPerHour);
        return rb.CompareTo(ra);
    }

    /// <summary>
    /// Training (the targets' XP) or big hits: none of the measure (never wins a fight) last, then deaths; then the measure
    /// per hour (within 1 %), HP lost per hour, ammo.
    /// </summary>
    private static int CompareBy(Func<RunSummary, double> measure, OptimizerCandidate a, OptimizerCandidate b)
    {
        double ra = measure(a.Run), rb = measure(b.Run);
        int z = (rb > 0).CompareTo(ra > 0);
        if (z != 0) return z;
        int d = (a.Run.DeathsPerHour > 0).CompareTo(b.Run.DeathsPerHour > 0);
        if (d != 0) return d;
        if (Math.Abs(ra - rb) > 0.01 * Math.Max(ra, rb)) return rb.CompareTo(ra);
        double ta = a.Run.DamageTakenPerHour, tb = b.Run.DamageTakenPerHour;
        if (Math.Abs(ta - tb) > 0.01 * Math.Max(ta, tb) + 1) return ta.CompareTo(tb);
        if (a.AmmoPerHour != b.AmmoPerHour) return a.AmmoPerHour.CompareTo(b.AmmoPerHour);
        return rb.CompareTo(ra);
    }

    /// <summary>
    /// The objective's XP from one kill, by the formulas the engine uses: per damage (the enemy's HP) and the kill bonus
    /// (4 × base armour + 50 × base ward) × the stance's XP per damage (CombatExperienceStats); Slayer per task kill
    /// (base max HP ÷ 8 + 4, doubled on a TaskDoublingChance roll, per master with it as a task); Prayer per damaging
    /// hit √(3 + 0.2 × damage × prayer cost), with prayers on.
    /// </summary>
    private static readonly HashSet<string> SlayerTasksCtx = [ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Tasks")];
    private static readonly HashSet<string> SlayerXpCtx = [ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Experience")];
    private static readonly HashSet<string> PrayerXpCtx = [ModifierSet.ComponentKey(TrainingObjective.Prayer, "Experience")];
    private static readonly HashSet<string> PrayerFromCtx = [ModifierSet.ComponentKey(CombatFight.Entity, "Prayer")];
    private static readonly ConcurrentDictionary<string, HashSet<string>> SkillXpCtxCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<(string Style, string Stance), HashSet<string>> CombatXpFromCache = new();
    private static readonly ConcurrentDictionary<string, HashSet<string>> SlayerMasterFromCache = new(StringComparer.Ordinal);

    internal static double TrainingXpPerKill(GameData data, TrainingObjective obj, ModifierSet m, CombatLoadout l, string enemyId, string stance,
        string style, CombatantStats e, double hit, double meanDamage)
    {
        double total = 0;
        var meta = CombatMeta.Of(data);
        if (meta.Stances.TryGetValue(stance, out var stDef))
        {
            var from = CombatXpFromCache.GetOrAdd((style, stance), static k =>
                [ModifierSet.ComponentKey(CombatFight.Entity, "ExperienceGain"), $"CombatStyle={k.Style}", $"AttackStance={k.Stance}"]);
            double baseDmg = e.MaxHitpoints + 4.0 * e.BaseArmour + 50.0 * e.BaseMaxWard;
            foreach (var (skill, xpPerDmg) in stDef.XpGains)
            {
                if (!obj.Skills.Contains(skill)) continue;
                var ctx = SkillXpCtxCache.GetOrAdd(skill, static sk => [ModifierSet.ComponentKey(sk, "Experience")]);
                double pct = m.QueryTotal("MelvorBase:Experience", "PercentXPGained", ctx, from, "GlobalPercentXpGained");
                total += baseDmg * xpPerDmg * (1 + pct);
            }
        }
        if (obj.Skills.Contains(TrainingObjective.Slayer))
        {
            int baseHp = e.BaseMaxHitpoints > 0 ? e.BaseMaxHitpoints : e.MaxHitpoints;
            double doubling = Math.Clamp(m.QueryTotal("MelvorBase:SlayerTasks", "TaskDoublingChance", SlayerTasksCtx), 0, 1);
            foreach (var master in l.SlayerMastersFor(enemyId))
            {
                var local = master is null ? SlayerTasksCtx
                    : SlayerMasterFromCache.GetOrAdd(master, static ms => [ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Tasks"), $"Master={ms}"]);
                double flat = m.QueryTotal("MelvorBase:Experience", "FlatXPGained", SlayerXpCtx, local, "GlobalFlatXpGained");
                double pct = m.QueryTotal("MelvorBase:Experience", "PercentXPGained", SlayerXpCtx, local, "GlobalPercentXpGained");
                total += (baseHp / 8.0 + 4.0 + flat) * (1 + pct) * (1 + doubling);
            }
        }
        if (obj.Skills.Contains(TrainingObjective.Prayer) && l.Prayers.Count > 0)
        {
            double cost = l.Prayers.Sum(p => data.Get("Prayer", p) is { } pr && pr.Json.TryGetProperty("Cost", out var cj) ? ActionCtx.Num(cj, "Quantity") : 0);
            double flat = m.QueryTotal("MelvorBase:Experience", "FlatXPGained", PrayerXpCtx, PrayerFromCtx, "GlobalFlatXpGained");
            double pct = m.QueryTotal("MelvorBase:Experience", "PercentXPGained", PrayerXpCtx, PrayerFromCtx, "GlobalPercentXpGained");
            double hits = e.MaxHitpoints / Math.Max(meanDamage, 1e-9);
            total += hits * (Math.Sqrt(3.0 + 0.2 * meanDamage * cost) + flat) * (1 + pct);
        }
        return total;
    }

    /// <summary>
    /// Equipment special attacks (Equipment.Attacks: Attack.Hits × damage formula): Σ chance, Σ chance × hits × NormalDamage %,
    /// Σ chance × hits × MaxHit %.
    /// </summary>
    internal static (double Chance, double Normal, double Max, double ExtraHits) SpecialAttacks(GameData data, JsonElement equipment)
    {
        if (!equipment.TryGetProperty("Attacks", out var at) || at.ValueKind != JsonValueKind.Array) return (0, 0, 0, 0);
        double chance = 0, normal = 0, max = 0, extraHits = 0;
        foreach (var a in at.EnumerateArray())
        {
            double c = ActionCtx.Num(a, "Chance");
            if (data.Get("Attack", ActionCtx.Str(a, "Attack") ?? "") is not { } atk || !atk.Json.TryGetProperty("Hits", out var hits)
                || hits.ValueKind != JsonValueKind.Array) continue;
            chance += c;
            double strikes = 0;
            foreach (var h in hits.EnumerateArray())
            {
                double count = Math.Max(1, ActionCtx.Num(h, "Count"));
                strikes += count;
                if (!h.TryGetProperty("Damage", out var dm) || dm.ValueKind != JsonValueKind.Array) continue;
                foreach (var d in dm.EnumerateArray())
                    if (d.TryGetProperty("Formula", out var f) && f.TryGetProperty("Data", out var fd))
                        switch (ActionCtx.Str(f, "Type"))
                        {
                            case "MelvorBase:NormalDamage": normal += c * count * ActionCtx.Num(fd, "Percent"); break;
                            case "MelvorBase:MaxHit": max += c * count * ActionCtx.Num(fd, "Percent"); break;
                        }
            }
            extraHits += c * Math.Max(0, strikes - 1);
        }
        return (chance, normal, max, extraHits);
    }

    /// <summary>
    /// More kills (0.1 %), then less damage taken; between two loadouts that can't win, less darkness left (more light
    /// gets closer to hitting at all).
    /// </summary>
    private static bool Better((double Kph, double Taken, double Dark) a, (double Kph, double Taken, double Dark) b) =>
        a.Kph <= 0 && b.Kph <= 0 ? a.Dark < b.Dark
        : a.Kph > b.Kph * 1.001 || (a.Kph >= b.Kph * 0.999 && a.Taken < b.Taken - 1e-6);

    /// <summary>b at least as good as a on every stat (attack interval: lower is better).</summary>
    internal static bool Dominates(PreparedOptimizerPool.ItemInfo b, PreparedOptimizerPool.ItemInfo a)
    {
        if (b.Special || b.Occupies.Count != a.Occupies.Count) return false;
        bool strictly = false;
        foreach (var k in a.Stats.Keys.Union(b.Stats.Keys))
        {
            double va = a.Stats.GetValueOrDefault(k), vb = b.Stats.GetValueOrDefault(k);
            bool lowerBetter = k.Contains("Interval", StringComparison.OrdinalIgnoreCase);
            if (lowerBetter ? vb > va : vb < va) return false;
            if (vb != va) strictly = true;
        }
        return strictly;
    }

    private static void AddSetsResolved(PreparedOptimizerPool pool, ModifierSet m, IReadOnlyDictionary<string, string> worn, Func<JsonElement, bool?> cond)
    {
        if (pool.PossibleSets.Length == 0) return;
        bool any = false;
        foreach (var id in worn.Values) if (pool.Meta.AllSetItems.Contains(id)) { any = true; break; }
        if (!any) return;
        foreach (var setBonus in pool.PossibleSets)
        {
            int count = 0;
            // Distinct worn item ids matching this set (same semantics as worn.Values.ToHashSet()).
            HashSet<string>? matched = null;
            foreach (var id in worn.Values)
                if (setBonus.Items.Contains(id))
                {
                    if (matched is null) { matched = new HashSet<string>(StringComparer.Ordinal) { id }; count = 1; }
                    else if (matched.Add(id)) count++;
                }
            if (count == 0) continue;
            foreach (var (itemCount, mods) in setBonus.Tiers)
                if (count >= itemCount) m.AddEntriesResolved(mods, cond);
        }
    }

    /// <summary>Usable spells for a magic weapon/stance: unlocked ones of the weapon's elements (empty for other styles).</summary>
    internal static List<string> SpellsFor(GameData data, string? weapon, string stance, IReadOnlyList<string> usable)
    {
        if (!CombatFight.UsesSpells(data, new CombatLoadout(new Dictionary<string, string>(), stance, null, [], null))) return [];
        var w = data.Get("Item", weapon ?? CombatFight.DefaultWeapon);
        var elements = w is not null && w.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Weapon", out var wj)
            && wj.TryGetProperty("Elements", out var els) && els.ValueKind == JsonValueKind.Array ? els.EnumerateArray().Select(x => x.GetString()).ToHashSet() : [];
        return usable.Where(s => data.Get("MagicSpell", s) is { } sp && elements.Contains(ActionCtx.Str(sp.Json, "Element"))).ToList();
    }
}
