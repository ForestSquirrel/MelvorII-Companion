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
    IReadOnlyList<MixFight>? Mix = null);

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
    IReadOnlyList<ScreenedLoadout>? ScreenTop = null);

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
public static class CombatOptimizer
{
    private const string Weapon = "MelvorBase:Weapon";
    public const string ToolbeltPrefix = "tb:", PrayerPrefix = "pr:", ImbuementKey = "imb";
    private static string? Group(string key) => key.StartsWith(PrayerPrefix) ? PrayerPrefix : key.StartsWith(ToolbeltPrefix) ? ToolbeltPrefix : null;
    private static bool IsGear(string key) => !key.StartsWith(ToolbeltPrefix) && !key.StartsWith(PrayerPrefix) && key != ImbuementKey;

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

    private sealed class ItemInfo
    {
        public required GameObject Item;
        public required ModifierSet Mods;
        public required IReadOnlyList<string> Occupies;
        public string? AmmoType, RequiredAmmo, WeaponType;
        public bool Special; // effects or attacks the formulas don't value
        /// <summary>Its special attacks: Σ chance, Σ chance × hits × NormalDamage %, Σ chance × hits × MaxHit %.</summary>
        public double SpChance, SpNormal, SpMax;
        public bool HasBonuses;
        public required Dictionary<string, double> Stats;
    }

    public static OptimizerResult Find(OptimizerInput input, CancellationToken cancel = default, Action<OptimizerProgress>? progress = null)
    {
        var data = input.Data;
        var notes = new List<string>();
        var info = new Dictionary<string, ItemInfo>(StringComparer.Ordinal);
        ItemInfo? Info(string id)
        {
            if (info.TryGetValue(id, out var x)) return x;
            if (data.Get("Item", id) is not { } it || !it.Json.TryGetProperty("Capabilities", out var c) || c.ValueKind != JsonValueKind.Object
                || !c.TryGetProperty("MelvorBase:Equipment", out var eq)) return null;
            var m = new ModifierSet();
            if (eq.TryGetProperty("Bonuses", out var b)) m.Add(new ModifierSource("Equipment", it.DisplayName ?? id), b);
            var stats = new Dictionary<string, double>(StringComparer.Ordinal);
            if (eq.TryGetProperty("Stats", out var st) && st.ValueKind == JsonValueKind.Object)
            {
                if (st.TryGetProperty("Stats", out var ss) && ss.ValueKind == JsonValueKind.Array)
                    foreach (var s in ss.EnumerateArray()) if (ActionCtx.Str(s, "Stat") is { } sid) stats[sid] = stats.GetValueOrDefault(sid) + ActionCtx.Num(s, "Value");
                foreach (var k in new[] { "PowerRatings", "ProtectionRatings" })
                    if (st.TryGetProperty(k, out var r) && r.ValueKind == JsonValueKind.Array)
                        foreach (var s in r.EnumerateArray()) stats[$"{k}:{ActionCtx.Str(s, "DamageType")}"] = ActionCtx.Num(s, "Value");
            }
            var w = c.TryGetProperty("MelvorBase:Weapon", out var wj) ? wj : default;
            var sp = SpecialAttacks(data, eq);
            x = new ItemInfo
            {
                Item = it, Mods = m, Stats = stats,
                Occupies = eq.TryGetProperty("OccupiesSlots", out var o) && o.ValueKind == JsonValueKind.Array ? o.EnumerateArray().Select(v => v.GetString()!).ToList() : [],
                AmmoType = ActionCtx.Str(eq, "AmmoType"),
                RequiredAmmo = w.ValueKind == JsonValueKind.Object ? ActionCtx.Str(w, "RequiredAmmoType") : null,
                WeaponType = w.ValueKind == JsonValueKind.Object ? ActionCtx.Str(w, "Type") : null,
                Special = m.CombatEffects.Count > 0 || (eq.TryGetProperty("Attacks", out var at) && at.ValueKind == JsonValueKind.Array && at.GetArrayLength() > 0),
                HasBonuses = m.Entries.Count > 0,
                SpChance = sp.Chance, SpNormal = sp.Normal, SpMax = sp.Max,
            };
            info[id] = x;
            return x;
        }
        // Toolbelt items: their bonuses; prayers: effects they apply (the formulas can't value those).
        var tbMods = new Dictionary<string, ModifierSet>(StringComparer.Ordinal);
        var special = new HashSet<string>(StringComparer.Ordinal);
        void Note(string key, string id)
        {
            if (IsGear(key)) { if (Info(id) is { Special: true }) special.Add(id); return; }
            if (key.StartsWith(ToolbeltPrefix) && !tbMods.ContainsKey(id))
            {
                var m = new ModifierSet();
                AddToolbelt(data, m, [id]);
                tbMods[id] = m;
                if (m.CombatEffects.Count > 0) special.Add(id);
            }
            if (key.StartsWith(PrayerPrefix) && data.Get("Prayer", id) is { } pr && pr.Json.TryGetProperty("Bonuses", out var pb)
                && pb.TryGetProperty("CombatEffect", out var ce) && ce.ValueKind == JsonValueKind.Array && ce.GetArrayLength() > 0) special.Add(id);
            if (key == ImbuementKey) special.Add(id);
        }
        foreach (var s in input.Slots) foreach (var id in s.Pool) Note(s.SlotId, id);
        foreach (var (k, id) in input.Start) Note(k, id);
        foreach (var (k, id) in input.Pinned) if (id is not null) Note(k, id);
        var setItems = data.OfType("EquipmentSetBonus").SelectMany(sb => sb.Json.TryGetProperty("Items", out var it) ? it.EnumerateArray().Select(v => v.GetString()) : [])
            .OfType<string>().ToHashSet();

        // Fights to screen: the enemy, or each distinct enemy of a dungeon with how often it comes up.
        bool mix = input.Mix is { Count: > 0 };
        bool dungeon = !mix && input.Area?.Type == "Dungeon";
        static int DarknessOf(GameObject? area) => area is not null ? (int)ActionCtx.Num(area.Json, "Darkness") : 0;
        var fights = new List<(GameObject Enemy, double Count, GameObject? Area, int Darkness)>();
        if (mix) fights = input.Mix!.Select(f => (f.Enemy, 1.0, f.Area, DarknessOf(f.Area))).ToList();
        else if (dungeon && input.Area!.Json.TryGetProperty("Enemies", out var waves))
        {
            var counts = new Dictionary<string, (GameObject E, double N)>(StringComparer.Ordinal);
            foreach (var wv in waves.EnumerateArray())
            {
                var table = wv.GetProperty("Enemies").EnumerateArray().Select(x => (E: data.Get("Enemy", ActionCtx.Str(x, "Enemy") ?? ""), W: ActionCtx.Num(x, "Weight"))).Where(x => x.E is not null).ToList();
                double tw = Math.Max(1e-9, table.Sum(x => x.W)), n = Math.Max(1, ActionCtx.Num(wv, "Count"));
                foreach (var (e, wt) in table) counts[e!.Id] = (e, counts.GetValueOrDefault(e.Id).N + n * wt / tw);
            }
            fights = counts.Values.Select(v => (v.E, v.N, (GameObject?)input.Area, DarknessOf(input.Area))).ToList();
        }
        else fights.Add((input.Enemy, 1, input.Area, DarknessOf(input.Area)));
        // The darkest fight (a mix's fights each have their own area).
        int darkness = fights.Max(f => f.Darkness);
        var areas = fights.Select(f => f.Area).Where(a => a is not null).Distinct().ToList();

        // Bonuses against or on combat effects (avoidance, duration…) and on the area effect: the screening formulas
        // can't value them, so items, toolbelt items and prayers with ones that matter in this fight (e.g. Desert Hat:
        // avoid Desert Heat, which the Desert passive of Desert Plains applies) are simulated as variants.
        var fightRefs = FightReferences(data, fights.Select(f => f.Enemy), mix ? null : input.Area,
            input.Start.Values.Concat(input.Pinned.Values.OfType<string>()));
        if (mix) foreach (var a in areas) fightRefs.UnionWith(FightReferences(data, [], a, []));
        bool areaEffect = areas.Any(a => a!.Json.TryGetProperty("Effect", out var aeff) && aeff.ValueKind == JsonValueKind.Object);
        bool Matters(ModifierSet m) => m.Entries.Any(e => e.StatsType switch
        {
            "MelvorBase:CombatEffect" => e.Context.FirstOrDefault(c => c.StartsWith("Effect=", StringComparison.Ordinal)) is not { } ef
                || fightRefs.Contains(ef["Effect=".Length..]),
            "MelvorBase:CombatAreas" => areaEffect,
            _ => false,
        });
        var relevant = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, x) in info) if (Matters(x.Mods)) relevant.Add(id);
        foreach (var (id, m) in tbMods) if (Matters(m)) relevant.Add(id);
        foreach (var s in input.Slots.Where(s => s.SlotId.StartsWith(PrayerPrefix)))
            foreach (var id in s.Pool)
                if (data.Get("Prayer", id) is { } pr && pr.Json.TryGetProperty("Bonuses", out var pb))
                {
                    var pm = new ModifierSet();
                    pm.Add(new ModifierSource("Prayer", pr.DisplayName ?? id), pb);
                    if (Matters(pm)) relevant.Add(id);
                }
        special.UnionWith(relevant);
        var spawnCtx = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Action") };

        // Weapons × stances to try.
        var weaponSlot = input.Slots.FirstOrDefault(s => s.SlotId == Weapon);
        var weapons = input.Pinned.TryGetValue(Weapon, out var pw) ? (pw is null ? new List<string?> { null } : [pw])
            : (weaponSlot?.Pool ?? []).Cast<string?>().Append(null).Distinct().ToList();
        var combos = new List<(string? Weapon, string Stance)>();
        foreach (var w in weapons)
        {
            var probe = new CombatLoadout(w is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [Weapon] = w }, null, null, [], null);
            foreach (var st in CombatFight.Stances(data, probe))
            {
                if (input.Stance is not null && st != input.Stance) continue;
                string style = data.Get("AttackStance", st) is { } so ? ActionCtx.Str(so.Json, "CombatStyle") ?? "" : "";
                if (input.Style is not null && style != input.Style) continue;
                if (input.Objective is { } obj && !obj.Allows(data, st)) continue;
                combos.Add((w, st));
            }
        }
        if (combos.Count == 0)
            return new OptimizerResult([], 0, 0, [input.Objective is { } o && o.StanceSkills.Any()
                ? $"No stance you can use trains all of {string.Join(", ", o.StanceSkills.Select(s => data.Get("EntityConfig", s)?.DisplayName ?? s))}."
                : "No weapon and stance fits the pins and the item choice."]);

        // Per slot: drop items another item beats on every stat (unless they have bonuses, effects, set membership).
        var pools = new Dictionary<string, List<string?>>(StringComparer.Ordinal);
        foreach (var s in input.Slots.Where(s => s.SlotId != Weapon))
        {
            if (input.Pinned.TryGetValue(s.SlotId, out var pin)) { pools[s.SlotId] = [pin]; continue; }
            if (!IsGear(s.SlotId)) { pools[s.SlotId] = [.. s.Pool.Distinct().Cast<string?>(), null]; continue; }
            var items = s.Pool.Where(id => Info(id) is not null).Distinct().ToList();
            var kept = items.Where(a =>
            {
                var ia = info[a];
                if (ia.Special || ia.HasBonuses || setItems.Contains(a) || ia.AmmoType is not null) return true;
                return !items.Any(b => b != a && Dominates(info[b], ia));
            }).Cast<string?>().ToList();
            kept.Add(null);
            pools[s.SlotId] = kept;
        }

        foreach (var (k, id) in input.Pinned) if (!pools.ContainsKey(k) && k != Weapon) pools[k] = [id];

        // Screening only needs combat stats: a much smaller modifier list, and one fight base per enemy (and imbuement state).
        // Training: XP and Slayer task bonuses too.
        var combatBase = input.BaseMods.Filter(e => e.IsGlobal || e.StatsType is "MelvorBase:Character" or "MelvorBase:Target"
            or "MelvorBase:CombatEffect" or "MelvorBase:CombatAction"
            || (input.Objective is not null && e.StatsType is "MelvorBase:Experience" or "MelvorBase:SlayerTasks" or "MelvorBase:Prayer"));
        var fightBases = new ConcurrentDictionary<string, ModifierSet>(StringComparer.Ordinal);
        int screened = 0;
        // Extra damage per second in the fight (damage over time, reflect) of each item, measured in this fight (see Calibrate); null: none.
        Dictionary<string, double>? dotPerSecond = null;
        var results = new ConcurrentBag<(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph, double Taken)>();
        int combosDone = 0;

        // A dark area (accuracy −5 % per point of darkness past light, gone at 20): one light source alone rarely changes a
        // thing (Dreary Barrens, 76: lantern + ring + jar before anything hits), so a climb from the current loadout stays in
        // the dark or settles for the first light it scrapes together. Each combo also climbs from the brightest item of every
        // slot, shedding the light it doesn't need while kills improve.
        static double LightOf(ModifierSet m) => m.Entries.Sum(e => e.Name == "FlatLight" ? e.Value : e.Name == "FlatDarkness" ? -e.Value : 0);
        Dictionary<string, string>? lightSeed = null;
        if (darkness > 0)
        {
            var seed = new Dictionary<string, string>(input.Start, StringComparer.Ordinal);
            var seedTb = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (slot, pool) in pools)
            {
                if (slot == Weapon || input.Pinned.ContainsKey(slot) || !(IsGear(slot) || slot.StartsWith(ToolbeltPrefix))) continue;
                string? brightest = null;
                double most = 0;
                foreach (var id in pool.OfType<string>())
                {
                    double light;
                    if (IsGear(slot))
                    {
                        var x = info[id];
                        if (x.AmmoType is not null || x.Occupies.Contains(Weapon)) continue;
                        light = LightOf(x.Mods);
                    }
                    else
                    {
                        if (seedTb.Contains(id) || !tbMods.TryGetValue(id, out var tm)) continue;
                        light = LightOf(tm);
                    }
                    if (light > most) { most = light; brightest = id; }
                }
                if (brightest is null) continue;
                seed[slot] = brightest;
                if (!IsGear(slot)) seedTb.Add(brightest);
            }
            if (!seed.OrderBy(kv => kv.Key).SequenceEqual(input.Start.OrderBy(kv => kv.Key))) lightSeed = seed;
        }

        progress?.Invoke(new OptimizerProgress("screening", 0, combos.Count));
        Parallel.ForEach(combos, new ParallelOptions { CancellationToken = cancel }, combo =>
        {
            try
            {
                ScreenCombo(combo);
                if (lightSeed is not null) ScreenCombo(combo, lightSeed);
            }
            finally { progress?.Invoke(new OptimizerProgress("screening", Interlocked.Increment(ref combosDone), combos.Count)); }
        });

        // One weapon × stance: from the current loadout (or <paramref name="from"/>), the other slots improved one at a time.
        void ScreenCombo((string? Weapon, string Stance) combo, Dictionary<string, string>? from = null,
            ConcurrentBag<(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph, double Taken)>? into = null)
        {
            var gear = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (slot, id) in from ?? input.Start)
                if (slot != Weapon && pools.TryGetValue(slot, out var p) && p.Contains(id)
                    && (!IsGear(slot) || input.Copies is not { } cp || gear.Values.Count(v => v == id) < cp.GetValueOrDefault(id, long.MaxValue))) gear[slot] = id;
            foreach (var (slot, id) in input.Pinned) { if (id is null) gear.Remove(slot); else gear[slot] = id; }
            foreach (var slot in gear.Keys.Where(k => Group(k) is not null).ToList())
                if (gear.Any(kv => kv.Key != slot && Group(kv.Key) == Group(slot) && kv.Value == gear[slot] && string.CompareOrdinal(kv.Key, slot) < 0)
                    && !input.Pinned.ContainsKey(slot)) gear.Remove(slot);
            if (combo.Weapon is { } wid) Place(gear, Weapon, wid); else gear.Remove(Weapon);
            var wi = combo.Weapon is null ? null : info[combo.Weapon];
            // Ammo: only of the weapon's type (none otherwise, unless pinned).
            List<string?> AllowedIn(string slot) => !IsGear(slot) ? pools[slot] : pools[slot].Where(id => id is null
                || info[id].AmmoType is not { } at || (wi?.RequiredAmmo == at) || input.Pinned.ContainsKey(slot)).ToList();
            foreach (var slot in gear.Keys.ToList())
                if (slot != Weapon && IsGear(slot) && gear.TryGetValue(slot, out var id) && info[id].AmmoType is { } at && wi?.RequiredAmmo != at && !input.Pinned.ContainsKey(slot)) gear.Remove(slot);
            if (wi?.RequiredAmmo is { } need && !GearOf(gear).Values.Any(id => info[id].AmmoType == need))
            {
                var ammoSlot = pools.Keys.Where(IsGear).FirstOrDefault(sl => pools[sl].Any(id => id is not null && info[id].AmmoType == need));
                if (ammoSlot is null) return; // can't fire this weapon
                gear[ammoSlot] = pools[ammoSlot].First(id => id is not null && info[id].AmmoType == need)!;
            }
            var blocked = wi?.Occupies ?? [];
            foreach (var b in blocked) gear.Remove(b);

            string? spell = null;
            bool magic = CombatFight.UsesSpells(data, new CombatLoadout(new Dictionary<string, string>(), combo.Stance, null, [], null));
            if (!magic) gear.Remove(ImbuementKey);
            var spells = SpellsFor(data, combo.Weapon, combo.Stance, input.Spells);
            double best = Score(gear, combo.Stance, spells.FirstOrDefault()).Kph;
            if (spells.Count > 0)
            {
                spell = spells[0];
                foreach (var sp in spells.Skip(1)) { double v = Score(gear, combo.Stance, sp).Kph; if (v > best) { best = v; spell = sp; } }
            }
            var cur = Score(gear, combo.Stance, spell);
            for (int pass = 0; pass < 2; pass++)
            {
                bool changed = false;
                foreach (var slot in pools.Keys)
                {
                    if (input.Pinned.ContainsKey(slot) || blocked.Contains(slot)) continue;
                    if (slot == ImbuementKey && !magic) continue;
                    foreach (var id in AllowedIn(slot))
                    {
                        gear.TryGetValue(slot, out var had);
                        if (id == had) continue;
                        // The same prayer or toolbelt item can't sit in two slots.
                        if (id is not null && Group(slot) is { } grp && gear.Any(kv => kv.Key != slot && kv.Key.StartsWith(grp) && kv.Value == id)) continue;
                        if (IsGear(slot))
                        {
                            if (wi?.RequiredAmmo is { } need2 && had is not null && info[had].AmmoType == need2 && (id is null || info[id].AmmoType != need2)) continue;
                            if (id is not null && info[id].Occupies.Contains(Weapon)) continue;
                            // Only as many of an item as you have (two rings need two).
                            if (id is not null && input.Copies is { } copies && GearOf(gear).Values.Count(v => v == id) >= copies.GetValueOrDefault(id, long.MaxValue)) continue;
                        }
                        var trial = new Dictionary<string, string>(gear);
                        if (id is null) trial.Remove(slot); else trial[slot] = id;
                        var v = Score(trial, combo.Stance, spell);
                        if (Better(v, cur)) { gear = trial; cur = v; changed = true; }
                    }
                }
                if (!changed) break;
            }
            (into ?? results).Add((gear, combo.Stance, spell, cur.Kph, cur.Taken));
        }

        double DotOf(IEnumerable<string> worn, IEnumerable<string> toolbelt)
        {
            if (dotPerSecond is null) return 0;
            double sum = 0;
            foreach (var id in worn) sum += dotPerSecond.GetValueOrDefault(id);
            foreach (var id in toolbelt) sum += dotPerSecond.GetValueOrDefault(id);
            return sum;
        }

        // Items whose damage the formulas can't see: combat effects (bleed, poison…), special attacks (their effects), reflect.
        bool DotSource(string key, string id)
        {
            static bool Reflects(ModifierSet m) => m.Entries.Any(e => e.Name.Contains("Reflect", StringComparison.Ordinal));
            if (key.StartsWith(ToolbeltPrefix)) return tbMods.TryGetValue(id, out var tm) && (tm.CombatEffects.Count > 0 || Reflects(tm));
            return IsGear(key) && info.TryGetValue(id, out var x) && (x.Mods.CombatEffects.Count > 0 || x.SpChance > 0 || Reflects(x.Mods));
        }

        // Extra damage per second of fighting of each damage-over-time / reflect item in this fight (CombatTally.DamageDealt, every
        // cause but the attacks), from short runs: each such weapon in its best screened loadout without the other such items;
        // every other such item added to the best screened loadout (so stripped), less that loadout's own.
        Dictionary<string, double>? Calibrate()
        {
            var phaseA = results.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).ToList();
            if (phaseA.Count == 0) return null;
            Dictionary<string, string> Strip(Dictionary<string, string> g) => g.Where(kv => kv.Key == Weapon || !DotSource(kv.Key, kv.Value))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            var top = phaseA[0];
            var refGear = Strip(top.Gear);
            var blocked = refGear.TryGetValue(Weapon, out var w0) && info.TryGetValue(w0, out var wi0) ? wi0.Occupies : [];
            var runs = new List<(string? Item, Dictionary<string, string> Gear, string Stance, string? Spell)> { (null, refGear, top.Stance, top.Spell) };
            var others = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (slot, pool) in pools)
            {
                if (input.Pinned.ContainsKey(slot) || blocked.Contains(slot) || slot == ImbuementKey || slot.StartsWith(PrayerPrefix)) continue;
                foreach (var id in pool.OfType<string>())
                {
                    if (!DotSource(slot, id) || (IsGear(slot) && info[id].AmmoType is not null) || !others.Add(id)) continue;
                    runs.Add((id, new Dictionary<string, string>(refGear, StringComparer.Ordinal) { [slot] = id }, top.Stance, top.Spell));
                }
            }
            double best = phaseA[0].Kph;
            foreach (var g in phaseA.Where(r => r.Gear.TryGetValue(Weapon, out var w) && DotSource(Weapon, w) && r.Kph >= 0.5 * best)
                         .GroupBy(r => r.Gear[Weapon]).Select(g => g.First()).Take(12))
                runs.Add((g.Gear[Weapon], Strip(g.Gear), g.Stance, g.Spell));
            if (runs.Count == 1) return null;
            var dot = new double?[runs.Count];
            Parallel.For(0, runs.Count, new ParallelOptions { CancellationToken = cancel }, i => dot[i] = CalibrationRun(runs[i].Gear, runs[i].Stance, runs[i].Spell));
            if (dot[0] is not { } refDot) return null;
            var map = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 1; i < runs.Count; i++)
                if (runs[i].Item is { } id && dot[i] is { } d)
                    map[id] = runs[i].Gear.GetValueOrDefault(Weapon) == id && !others.Contains(id) ? d : Math.Max(0, d - refDot);
            // The reference weapon itself, when it is such a weapon: its loadout's own.
            if (w0 is not null && DotSource(Weapon, w0) && !map.ContainsKey(w0)) map[w0] = refDot;
            return map.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }

        // A short run (300 kills, within 10 h): damage dealt by every cause but the attacks, per second of fighting (respawns
        // left out: damage over time ends with the enemy); null if it fails.
        double? CalibrationRun(Dictionary<string, string> g, string stance, string? spell)
        {
            try
            {
                var worn = GearOf(g);
                var tb = ToolbeltOf(g);
                var l = new CombatLoadout(worn, stance, spell, PrayersOf(g), input.Food, input.SlayerTask, input.SlayerTargets);
                var mods = new ModifierSet();
                mods.AddEntries(input.BaseMods);
                PlayerModifiers.AddEquipment(data, mods, worn.Values.ToHashSet());
                AddToolbelt(data, mods, tb.Values);
                var food = input.Food is null ? null : new CombatFood(input.Food, null, mods);
                var engine = new CombatEngine(new CombatSetupInput(data, input.Levels, l, mods, input.Enemy, input.Area, food, ImbOf(g), Toolbelt: tb), 777);
                engine.Run(e => e.Tally.Kills >= 300, (long)(10 * CombatEngine.TicksPerHour));
                var t = engine.Tally;
                if (t.FightTicks == 0 || t.Kills == 0) return null;
                return t.DamageDealt.Where(kv => kv.Key != "Attacks").Sum(kv => kv.Value) / (t.FightTicks / CombatEngine.TicksPerSecond);
            }
            catch (Exception) { return null; }
        }

        // Damage per attack turn vs a normal attack with the worn items' special attacks (a normal hit averages about (min+max)/2).
        double SpecialFactor(IEnumerable<string> worn, int minHit, int maxHit)
        {
            double chance = 0, normal = 0, max = 0;
            foreach (var id in worn) if (info.TryGetValue(id, out var x)) { chance += x.SpChance; normal += x.SpNormal; max += x.SpMax; }
            if (chance <= 0) return 1;
            double meanRoll = Math.Max(1, (minHit + maxHit) / 2.0);
            return Math.Max(0.05, 1 - chance + normal + max * maxHit / meanRoll);
        }

        // Kph 0: some fight can't be won (no hit chance, full darkness, or no damage through the enemy's defences). Dark: the
        // darkness left from the point where accuracy is gone (20) on, summed over those fights; it lets the search climb out of a dark area
        // one light source at a time (Dreary Barrens: 76 darkness takes a lantern, a ring and a jar before anything hits).
        (double Kph, double Taken, double Dark) Score(Dictionary<string, string> gear, string stance, string? spell)
        {
            Interlocked.Increment(ref screened);
            bool hopeless = false;
            double dark = 0;
            var worn = GearOf(gear);
            var l = new CombatLoadout(worn, stance, spell, PrayersOf(gear), input.Food, input.SlayerTask, input.SlayerTargets);
            string? imbId = ImbOf(gear);
            double cycle = 0, taken = 0, weightSum = 0, xp = 0, bigHits = 0;
            foreach (var (enemy, count, area, dk) in fights)
            {
                string imb = CombatFight.ActiveImbuement(data, l, imbId)?.Id ?? "";
                // Shared by every loadout with these prayers and imbuement: conditions stay open here and are settled for this loadout below
                // (settling them against whichever loadout built the entry made scores depend on thread timing).
                var fb = fightBases.GetOrAdd($"{enemy.Id}|{area?.Id}|{imb}|{string.Join(",", l.Prayers.Order())}",
                    _ => CombatFight.FightModifiers(data, combatBase, l, enemy, area, imbId, resolveConditions: false));
                var m = new ModifierSet();
                m.AddEntries(fb);
                foreach (var id in worn.Values) m.AddEntries(info[id].Mods);
                foreach (var id in ToolbeltOf(gear).Values) if (tbMods.TryGetValue(id, out var tm)) m.AddEntries(tm);
                AddSets(data, m, worn.Values.ToHashSet());
                // The gear's own conditions (stance, slot, slayer task, prayer, spell, area) settle against this loadout and enemy.
                m = m.ResolveConditions(c => CombatFight.PlayerCondition(data, l, c, enemy.Id, area));
                var probe = CombatFight.PlayerSetup(data, input.Levels, l, m, dk);
                string pStyle = data.Get("AttackStance", probe.StanceId) is { } ps ? ActionCtx.Str(ps.Json, "CombatStyle") ?? "" : "";
                var est = CombatFight.EnemyStances(enemy).MaxBy(x => x.Weight).Stance;
                string eStyle = data.Get("AttackStance", est) is { } es ? ActionCtx.Str(es.Json, "CombatStyle") ?? "" : "";
                CombatFight.AddMatchupModifiers(data, m, pStyle, eStyle, probe.ElementId, ActionCtx.Str(enemy.Json, "Element") ?? "MelvorBase:Neutral");
                var p = CombatModel.Compute(data, CombatFight.PlayerSetup(data, input.Levels, l, m, dk));
                var e = CombatModel.Compute(data, CombatFight.EnemySetup(enemy, est, m));
                double hit = CombatModel.Immune(p, e, m) ? 0 : CombatModel.HitChance(p, e, m);
                // Landed hits to kill through ward and armour (which breaks), and the gear's special attacks: damage per
                // turn vs a normal attack (NormalDamage hits scale the roll, MaxHit hits the max hit).
                double hits = CombatModel.LandedHitsToKill(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                    CombatModel.DamageFactor(p, e, m, p.Setup.DamageTypeId), e.Armour, e.MaxWard, e.MaxHitpoints, out double mean);
                double perTurn = SpecialFactor(worn.Values, p.MinHit, p.MaxHit);
                double attacks = 1e9;
                // At full darkness accuracy is floored at 1: a hit chance in name only (the runs never win a fight).
                bool blind = p.DarknessPenalty >= CombatModel.MaxDarkness;
                if (hit > 0 && mean > 0 && !double.IsInfinity(hits) && !blind)
                {
                    double turns = hits / (hit * perTurn);
                    // Damage over time and reflect: extra damage per second of fighting (it ticks with time, so a slower
                    // weapon gets more of it per turn), on top of the attacks' damage per turn.
                    double dot = DotOf(worn.Values, ToolbeltOf(gear).Values);
                    if (dot > 0) turns = e.MaxHitpoints / (e.MaxHitpoints / turns + dot * p.AttackInterval / 1000);
                    attacks = turns + 0.5;
                }
                else
                {
                    hopeless = true;
                    dark += Math.Max(0, p.DarknessPenalty - (CombatModel.MaxDarkness - 1));
                }
                double killSec = attacks * p.AttackInterval / 1000;
                double spawn = Math.Max(3000 * (1 + m.Query("MelvorBase:CombatAction", "PercentSpawnInterval", spawnCtx).Total)
                    + m.Query("MelvorBase:CombatAction", "FlatSpawnInterval", spawnCtx).Total, 250) / 1000;
                double q = CombatModel.Immune(e, p, m) ? 0 : CombatModel.HitChance(e, p, m);
                var (em, _) = CombatModel.HitDamage(e.MinHit, e.MaxHit, e.CritChance, e.CritMultiplier, p.DamageNegationChance,
                    CombatModel.DamageFactor(e, p, m, e.Setup.DamageTypeId), p.Armour);
                cycle += count * (killSec + spawn);
                taken += count * (killSec * 1000 / Math.Max(e.AttackInterval, 1)) * q * em;
                weightSum += count;
                if (input.Objective is { } obj && hit > 0 && mean > 0)
                    xp += count * TrainingXpPerKill(data, obj, m, l, enemy.Id, stance, pStyle, e, hit, mean);
                if (input.BigHitAt is { } big && hit > 0 && mean > 0 && e.MaxHitpoints >= big)
                {
                    // Hits of at least the threshold: the share of the damage roll that reaches it (HP left ignored).
                    var (_, dist) = CombatModel.HitDamage(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                        CombatModel.DamageFactor(p, e, m, p.Setup.DamageTypeId), e.Armour);
                    bigHits += count * (attacks - 0.5) * hit * dist.Where(x => x.Damage >= big).Sum(x => x.P);
                }
            }
            if (hopeless || cycle <= 0) return (0, 0, dark);
            if (input.Objective is not null) return (xp / cycle * 3600, taken / cycle * 3600, 0);
            if (input.BigHitAt is not null) return (bigHits / cycle * 3600, taken / cycle * 3600, 0);
            double perHour = 3600 / cycle * (dungeon ? 1 : weightSum);
            return (perHour, taken / cycle * 3600, 0);
        }

        // Damage over time and reflect: measured in this fight, then every screened loadout scored again and the best ones
        // improved again with it (only when simulating: screening-only callers keep the plain formulas).
        var screenedAll = results;
        if (input.Simulate && Calibrate() is { Count: > 0 } measured)
        {
            dotPerSecond = measured;
            var rescored = new ConcurrentBag<(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph, double Taken)>();
            foreach (var r in results) { var v = Score(r.Gear, r.Stance, r.Spell); rescored.Add((r.Gear, r.Stance, r.Spell, v.Kph, v.Taken)); }
            var again = rescored.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).Take(12)
                .Concat(rescored.Where(r => r.Kph > 0 && r.Gear.TryGetValue(Weapon, out var w) && measured.ContainsKey(w))
                    .GroupBy(r => r.Gear[Weapon]).Select(g => g.MaxBy(r => r.Kph)))
                .ToList();
            Parallel.ForEach(again, new ParallelOptions { CancellationToken = cancel },
                r => ScreenCombo((r.Gear.GetValueOrDefault(Weapon), r.Stance), r.Gear, rescored));
            screenedAll = rescored;
        }

        // Final: the best screened loadouts, plus variants with items the formulas can't value, simulated.
        var ranked = screenedAll.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).ThenBy(r => r.Taken).ToList();
        var finals = new List<(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Ring 1/ring 2 swapped is the same loadout.
        static string FinalKey(Dictionary<string, string> g, string st, string? sp) =>
            $"{st}|{sp}|{string.Join(",", g.Select(kv => (IsGear(kv.Key) ? "" : kv.Key[..Math.Min(3, kv.Key.Length)]) + kv.Value).Order(StringComparer.Ordinal))}";
        void AddFinal(Dictionary<string, string> g, string st, string? sp, double kph)
        {
            if (seen.Add(FinalKey(g, st, sp))) finals.Add((g, st, sp, kph));
        }

        // Start with the pins applied, as a finalist: null when there is no stance, or it doesn't fit the request.
        (Dictionary<string, string> Gear, string Stance, string? Spell)? CurrentLoadout()
        {
            if (input.StartStance is not { } stance) return null;
            var g = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (slot, id) in input.Start)
                if (input.Slots.FirstOrDefault(s => s.SlotId == slot) is { } sl && sl.Pool.Contains(id)) g[slot] = id;
            foreach (var (slot, id) in input.Pinned) { if (id is null) g.Remove(slot); else g[slot] = id; }
            g.TryGetValue(Weapon, out var w);
            if (!combos.Contains((w, stance))) return null; // not an allowed weapon × stance (pins, style, objective, the weapon's stances)
            if (w is not null && info.TryGetValue(w, out var wi)) foreach (var b in wi.Occupies) g.Remove(b);
            bool magic = CombatFight.UsesSpells(data, new CombatLoadout(new Dictionary<string, string>(), stance, null, [], null));
            if (!magic) g.Remove(ImbuementKey);
            var spells = SpellsFor(data, w, stance, input.Spells);
            string? spell = !magic ? null : input.StartSpell is { } sp && spells.Contains(sp) ? sp : spells.FirstOrDefault();
            return (g, stance, spell);
        }
        foreach (var r in ranked.Take(12)) AddFinal(r.Gear, r.Stance, r.Spell, r.Kph);
        // With damage over time measured, the plain formulas' best ones compete too: it is measured in one loadout, and how
        // much of it a loadout gets depends on how often it hits (stacks, refreshes) as well as on time.
        if (!ReferenceEquals(screenedAll, results))
            foreach (var r in results.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).ThenBy(r => r.Taken).Take(12))
                AddFinal(r.Gear, r.Stance, r.Spell, r.Kph);
        // Weapons with effects or special attacks (the formulas value their damage, not their effects): the best screened
        // loadout of each of the best few, since swapping the weapon into another loadout is no small change (stances, ammo,
        // the off-hand).
        foreach (var r in ranked.Where(r => r.Gear.TryGetValue(Weapon, out var w) && special.Contains(w))
                     .GroupBy(r => r.Gear[Weapon]).Select(g => g.First()).Take(6))
            AddFinal(r.Gear, r.Stance, r.Spell, r.Kph);
        // Fight-relevant ones first (e.g. avoiding the area's effect), so the cap never crowds them out.
        foreach (var firstPass in new[] { true, false })
        foreach (var r in ranked.Take(3))
        {
            var wi = r.Gear.TryGetValue(Weapon, out var w) ? info[w] : null;
            foreach (var (slot, pool) in pools)
            {
                if (input.Pinned.ContainsKey(slot) || (wi?.Occupies.Contains(slot) ?? false)) continue;
                foreach (var id in pool.OfType<string>().Where(id => (firstPass ? relevant.Contains(id) : special.Contains(id) && !relevant.Contains(id))
                    && (!IsGear(slot) || info[id].AmmoType is null)))
                {
                    if (finals.Count >= 45) break;
                    if (Group(slot) is { } grp && r.Gear.Any(kv => kv.Key != slot && kv.Key.StartsWith(grp) && kv.Value == id)) continue;
                    if (slot == ImbuementKey && !CombatFight.UsesSpells(data, new CombatLoadout(new Dictionary<string, string>(), r.Stance, null, [], null))) continue;
                    var g = new Dictionary<string, string>(r.Gear) { [slot] = id };
                    AddFinal(g, r.Stance, r.Spell, r.Kph);
                }
            }
        }

        // The current loadout: always a finalist (and run long), when it fits the stance, style and objective.
        string? currentKey = null;
        if (input.Simulate && CurrentLoadout() is { } cur)
        {
            currentKey = FinalKey(cur.Gear, cur.Stance, cur.Spell);
            AddFinal(cur.Gear, cur.Stance, cur.Spell, 0);
        }

        double screenBest = ranked.Count > 0 ? ranked[0].Kph : 0;
        if (!input.Simulate)
            return new OptimizerResult([], screened, 0, notes, screenBest,
                finals.Take(3).Select(f => new ScreenedLoadout(f.Gear, f.Stance, f.Spell, f.Kph)).ToList());

        // Short runs for every finalist, then long runs for the best of them and the current loadout.
        var sims = new ConcurrentBag<(OptimizerCandidate C, (Dictionary<string, string> Gear, string Stance, string? Spell, double Kph) F)>();
        int finalsDone = 0;
        int plannedLong = Math.Min(input.FinalTop, finals.Count) + (currentKey is null ? 0 : 1);
        int total = finals.Count + plannedLong;
        var po = new ParallelOptions { CancellationToken = cancel };
        progress?.Invoke(new OptimizerProgress("simulating", 0, total));
        Parallel.ForEach(finals, po, f =>
        {
            try { if (SimulateFinal((f.Gear, f.Stance, f.Spell, f.Kph)) is { } c) sims.Add((c, (f.Gear, f.Stance, f.Spell, f.Kph))); }
            finally { progress?.Invoke(new OptimizerProgress("simulating", Interlocked.Increment(ref finalsDone), total)); }
        });

        OptimizerCandidate? SimulateFinal((Dictionary<string, string> Gear, string Stance, string? Spell, double Kph) f, bool full = false)
        {
            var worn = GearOf(f.Gear);
            var tb = ToolbeltOf(f.Gear);
            var l = new CombatLoadout(worn, f.Stance, f.Spell, PrayersOf(f.Gear), input.Food, input.SlayerTask, input.SlayerTargets);
            var mods = new ModifierSet();
            mods.AddEntries(input.BaseMods);
            PlayerModifiers.AddEquipment(data, mods, worn.Values.ToHashSet());
            AddToolbelt(data, mods, tb.Values);
            var food = input.Food is null ? null : new CombatFood(input.Food, null, mods);
            try
            {
                // Short: 150 kills (20 dungeon runs) within 5 h; long: FinalKills (a tenth as many runs) within as many times 5 h.
                double scale = full ? Math.Max(1.0, input.FinalKills / 150.0) : 1;
                RunSummary run;
                List<MixPart>? parts = null;
                if (mix)
                {
                    // A mix: each fight in its own area, the kills shared out (at least 15 each), merged as one kill of each in turn.
                    long each = Math.Max(15, (long)Math.Ceiling(150 * scale / fights.Count));
                    parts = fights.Select(fi => new MixPart(fi.Enemy, fi.Area, CombatFight.Summarize(new CombatSetupInput(data, input.Levels, l, mods,
                        fi.Enemy, fi.Area, food, ImbOf(f.Gear), Toolbelt: tb, BigHitAt: input.BigHitAt), each, 5 * scale))).ToList();
                    run = CombatFight.MergeMix(parts.Select(x => x.Run).ToList());
                }
                else
                    run = CombatFight.Summarize(new CombatSetupInput(data, input.Levels, l, mods, input.Enemy, input.Area, food, ImbOf(f.Gear),
                            Toolbelt: tb, BigHitAt: input.BigHitAt),
                        (long)Math.Round((dungeon ? 20 : 150) * scale), 5 * scale);
                double ammo = worn.Values.Where(id => info[id].AmmoType is not null).Sum(id => run.UsedPerHour.GetValueOrDefault(id));
                if (run.CantAttack is null)
                    return new OptimizerCandidate(worn, tb, l.Prayers, CombatFight.ActiveImbuement(data, l, ImbOf(f.Gear))?.Id, f.Stance, f.Spell, run, f.Kph, ammo, parts);
            }
            catch (Exception) { }
            return null;
        }

        Comparison<OptimizerCandidate> order = input.Objective is { } objective ? (a, b) => CompareBy(r => objective.Of(r), a, b)
            : input.BigHitAt is not null ? (a, b) => CompareBy(r => r.BigHitsPerHour, a, b) : Compare;
        var simmed = sims.ToList();
        simmed.Sort((a, b) => order(a.C, b.C));
        var longList = simmed.Take(input.FinalTop).ToList();
        if (currentKey is not null && !longList.Any(x => FinalKey(x.F.Gear, x.F.Stance, x.F.Spell) == currentKey)
            && simmed.FirstOrDefault(x => FinalKey(x.F.Gear, x.F.Stance, x.F.Spell) == currentKey) is { C: not null } curSim)
            longList.Add(curSim);
        total = finals.Count + longList.Count;
        progress?.Invoke(new OptimizerProgress("simulating", finalsDone, total));
        // Long runs; a consumable toolbelt item (a potion) that doesn't pay is dropped, judged on long runs too: the search
        // otherwise keeps whatever it started from (the save's Ranged Potion in a melee loadout, where it does nothing but get used up).
        var longSims = new (OptimizerCandidate? C, bool Current)[longList.Count];
        Parallel.For(0, longList.Count, po, i =>
        {
            try
            {
                var f = longList[i].F;
                if (SimulateFinal(f, full: true) is { } c)
                {
                    var kept = DropIdleConsumables(c, f);
                    longSims[i] = (kept, currentKey is not null && ReferenceEquals(kept, c) && FinalKey(f.Gear, f.Stance, f.Spell) == currentKey);
                }
            }
            finally { progress?.Invoke(new OptimizerProgress("simulating", Interlocked.Increment(ref finalsDone), total)); }
        });
        var ranked2 = longSims.Where(x => x.C is not null).ToList();
        ranked2.Sort((a, b) => order(a.C!, b.C!));
        // Loadouts that never win a fight (0 kills: no hit chance, e.g. in the dark) are left out.
        var best = ranked2.Select(x => x.C!).Where(c => Measure(c) > 0).Take(8).ToList();
        if (best.Count == 0 && ranked2.Count > 0)
            notes.Add(ranked.Count == 0 && darkness > 0
                ? $"No loadout found can hit here: the area's darkness ({darkness}) leaves no accuracy without enough light."
                : "No loadout found wins a fight here: every one simulated died or got no kills.");
        if (best.Count > 0 && best[0].Run.DeathsPerHour > 0) notes.Add("Every loadout found dies in this fight (a single hit can kill between auto-eats).");
        if (ranked2.Count > 0 && ranked2[0].Current) notes.Add("Your current loadout is already the best one found.");
        return new OptimizerResult(best, screened, finals.Count + longList.Count, notes, screenBest);

        void Place(Dictionary<string, string> g, string slot, string id) => g[slot] = id;

        // Without each consumable toolbelt item the user didn't pin: kept only when it adds more than 1 % (kills, runs or the
        // training objective's XP) or saves a death.
        OptimizerCandidate DropIdleConsumables(OptimizerCandidate c, (Dictionary<string, string> Gear, string Stance, string? Spell, double Kph) f)
        {
            var gear = f.Gear;
            foreach (var key in gear.Keys.Where(k => k.StartsWith(ToolbeltPrefix) && !input.Pinned.ContainsKey(k) && Consumable(data, gear[k])).ToList())
            {
                var without = new Dictionary<string, string>(gear, StringComparer.Ordinal);
                without.Remove(key);
                if (SimulateFinal((without, f.Stance, f.Spell, f.Kph), full: true) is not { } bare) continue;
                double with = Measure(c), plain = Measure(bare);
                if (plain >= with * 0.99 && bare.Run.DeathsPerHour <= c.Run.DeathsPerHour) { c = bare; gear = without; }
            }
            return c;
        }

        double Measure(OptimizerCandidate c) => input.Objective is { } o ? o.Of(c.Run) : input.BigHitAt is not null ? c.Run.BigHitsPerHour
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
    private static bool Consumable(GameData data, string itemId) =>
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
    internal static double TrainingXpPerKill(GameData data, TrainingObjective obj, ModifierSet m, CombatLoadout l, string enemyId, string stance,
        string style, CombatantStats e, double hit, double meanDamage)
    {
        double total = 0;
        if (data.Get("AttackStance", stance) is { } so && so.Json.TryGetProperty("ExperienceGain", out var gains))
            foreach (var g in gains.EnumerateArray())
            {
                string? skill = g.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null;
                if (skill is null || !obj.Skills.Contains(skill)) continue;
                var ctx = new HashSet<string> { ModifierSet.ComponentKey(skill, "Experience") };
                var from = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "ExperienceGain"), $"CombatStyle={style}", $"AttackStance={stance}" };
                double pct = m.Query("MelvorBase:Experience", "PercentXPGained", ctx, from, "GlobalPercentXpGained").Total;
                total += (e.MaxHitpoints + 4.0 * e.BaseArmour + 50.0 * e.BaseMaxWard) * ActionCtx.Num(g, "ExperiencePerDamage") * (1 + pct);
            }
        if (obj.Skills.Contains(TrainingObjective.Slayer))
        {
            int baseHp = e.BaseMaxHitpoints > 0 ? e.BaseMaxHitpoints : e.MaxHitpoints;
            double doubling = Math.Clamp(m.Query("MelvorBase:SlayerTasks", "TaskDoublingChance",
                new HashSet<string> { ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Tasks") }).Total, 0, 1);
            var xpCtx = new HashSet<string> { ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Experience") };
            foreach (var master in l.SlayerMastersFor(enemyId))
            {
                var local = new HashSet<string> { ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Tasks") };
                if (master is not null) local.Add($"Master={master}");
                double flat = m.Query("MelvorBase:Experience", "FlatXPGained", xpCtx, local, "GlobalFlatXpGained").Total;
                double pct = m.Query("MelvorBase:Experience", "PercentXPGained", xpCtx, local, "GlobalPercentXpGained").Total;
                total += (baseHp / 8.0 + 4.0 + flat) * (1 + pct) * (1 + doubling);
            }
        }
        if (obj.Skills.Contains(TrainingObjective.Prayer) && l.Prayers.Count > 0)
        {
            double cost = l.Prayers.Sum(p => data.Get("Prayer", p) is { } pr && pr.Json.TryGetProperty("Cost", out var cj) ? ActionCtx.Num(cj, "Quantity") : 0);
            var ctx = new HashSet<string> { ModifierSet.ComponentKey(TrainingObjective.Prayer, "Experience") };
            var from = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Prayer") };
            double flat = m.Query("MelvorBase:Experience", "FlatXPGained", ctx, from, "GlobalFlatXpGained").Total;
            double pct = m.Query("MelvorBase:Experience", "PercentXPGained", ctx, from, "GlobalPercentXpGained").Total;
            double hits = e.MaxHitpoints / Math.Max(meanDamage, 1e-9);
            total += hits * (Math.Sqrt(3.0 + 0.2 * meanDamage * cost) + flat) * (1 + pct);
        }
        return total;
    }

    /// <summary>
    /// Equipment special attacks (Equipment.Attacks: Attack.Hits × damage formula): Σ chance, Σ chance × hits × NormalDamage %,
    /// Σ chance × hits × MaxHit %.
    /// </summary>
    private static (double Chance, double Normal, double Max) SpecialAttacks(GameData data, JsonElement equipment)
    {
        if (!equipment.TryGetProperty("Attacks", out var at) || at.ValueKind != JsonValueKind.Array) return (0, 0, 0);
        double chance = 0, normal = 0, max = 0;
        foreach (var a in at.EnumerateArray())
        {
            double c = ActionCtx.Num(a, "Chance");
            if (data.Get("Attack", ActionCtx.Str(a, "Attack") ?? "") is not { } atk || !atk.Json.TryGetProperty("Hits", out var hits)
                || hits.ValueKind != JsonValueKind.Array) continue;
            chance += c;
            foreach (var h in hits.EnumerateArray())
            {
                double count = Math.Max(1, ActionCtx.Num(h, "Count"));
                if (!h.TryGetProperty("Damage", out var dm) || dm.ValueKind != JsonValueKind.Array) continue;
                foreach (var d in dm.EnumerateArray())
                    if (d.TryGetProperty("Formula", out var f) && f.TryGetProperty("Data", out var fd))
                        switch (ActionCtx.Str(f, "Type"))
                        {
                            case "MelvorBase:NormalDamage": normal += c * count * ActionCtx.Num(fd, "Percent"); break;
                            case "MelvorBase:MaxHit": max += c * count * ActionCtx.Num(fd, "Percent"); break;
                        }
            }
        }
        return (chance, normal, max);
    }

    /// <summary>
    /// More kills (0.1 %), then less damage taken; between two loadouts that can't win, less darkness left (more light
    /// gets closer to hitting at all).
    /// </summary>
    private static bool Better((double Kph, double Taken, double Dark) a, (double Kph, double Taken, double Dark) b) =>
        a.Kph <= 0 && b.Kph <= 0 ? a.Dark < b.Dark
        : a.Kph > b.Kph * 1.001 || (a.Kph >= b.Kph * 0.999 && a.Taken < b.Taken - 1e-6);

    /// <summary>b at least as good as a on every stat (attack interval: lower is better).</summary>
    private static bool Dominates(ItemInfo b, ItemInfo a)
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

    private static void AddSets(GameData data, ModifierSet m, HashSet<string> worn)
    {
        foreach (var setBonus in data.OfType("EquipmentSetBonus"))
        {
            if (!setBonus.Json.TryGetProperty("Items", out var items) || !setBonus.Json.TryGetProperty("Bonuses", out var tiers)) continue;
            int count = items.EnumerateArray().Count(i => i.GetString() is { } s && worn.Contains(s));
            if (count == 0) continue;
            foreach (var tier in tiers.EnumerateArray())
                if (tier.TryGetProperty("ItemCount", out var ic) && count >= ic.GetInt32() && tier.TryGetProperty("Modifiers", out var mods))
                    m.Add(new ModifierSource("Equipment set", setBonus.DisplayName ?? setBonus.Id), mods);
        }
    }

    /// <summary>Usable spells for a magic weapon/stance: unlocked ones of the weapon's elements (empty for other styles).</summary>
    private static List<string> SpellsFor(GameData data, string? weapon, string stance, IReadOnlyList<string> usable)
    {
        if (!CombatFight.UsesSpells(data, new CombatLoadout(new Dictionary<string, string>(), stance, null, [], null))) return [];
        var w = data.Get("Item", weapon ?? CombatFight.DefaultWeapon);
        var elements = w is not null && w.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Weapon", out var wj)
            && wj.TryGetProperty("Elements", out var els) && els.ValueKind == JsonValueKind.Array ? els.EnumerateArray().Select(x => x.GetString()).ToHashSet() : [];
        return usable.Where(s => data.Get("MagicSpell", s) is { } sp && elements.Contains(ActionCtx.Str(sp.Json, "Element"))).ToList();
    }
}
