using System.Collections.Concurrent;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>An equipment slot and the items allowed in it (already filtered by scope and equip requirements).</summary>
public sealed record OptimizerSlot(string SlotId, string FitsType, IReadOnlyList<string> Pool);

/// <summary>
/// What the loadout finder searches. <see cref="BaseMods"/>: the player's modifiers without any worn
/// gear (food bonuses included). <see cref="Pinned"/>: slots fixed by the user (null = keep empty).
/// <see cref="Start"/>: the current gear, the search's starting point.
/// </summary>
public sealed record OptimizerInput(
    GameData Data, IReadOnlyDictionary<string, int> Levels, ModifierSet BaseMods, GameObject Enemy, GameObject? Area,
    IReadOnlyList<OptimizerSlot> Slots, IReadOnlyDictionary<string, string?> Pinned, IReadOnlyDictionary<string, string> Start,
    string? Stance, string? Style, IReadOnlyList<string> Prayers, string? Imbuement, string? Food, IReadOnlyList<string> Spells,
    IReadOnlyDictionary<string, long>? Copies = null);

public sealed record OptimizerCandidate(IReadOnlyDictionary<string, string> Equipment, string Stance, string? Spell, RunSummary Run,
    double ScreenKillsPerHour, double AmmoPerHour);

public sealed record OptimizerResult(IReadOnlyList<OptimizerCandidate> Best, int Screened, int Simulated, IReadOnlyList<string> Notes);

/// <summary>
/// "Find the best loadout": every allowed weapon × stance (× best spell), the other slots improved one at
/// a time with the exact formulas (kills or dungeon runs per hour, then damage taken), then the best
/// ones (and variants with effect or special-attack items, which the formulas can't value) simulated
/// with <see cref="CombatEngine"/> and ranked: kills (dungeons) per hour, then HP lost per hour, then
/// ammo used per hour; loadouts that die come last. Ammo, runes and food are assumed not to run out.
/// </summary>
public static class CombatOptimizer
{
    private const string Weapon = "MelvorBase:Weapon";

    private sealed class ItemInfo
    {
        public required GameObject Item;
        public required ModifierSet Mods;
        public required IReadOnlyList<string> Occupies;
        public string? AmmoType, RequiredAmmo, WeaponType;
        public bool Special; // effects or attacks the formulas don't value
        public required Dictionary<string, double> Stats;
    }

    public static OptimizerResult Find(OptimizerInput input, CancellationToken cancel = default)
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
            x = new ItemInfo
            {
                Item = it, Mods = m, Stats = stats,
                Occupies = eq.TryGetProperty("OccupiesSlots", out var o) && o.ValueKind == JsonValueKind.Array ? o.EnumerateArray().Select(v => v.GetString()!).ToList() : [],
                AmmoType = ActionCtx.Str(eq, "AmmoType"),
                RequiredAmmo = w.ValueKind == JsonValueKind.Object ? ActionCtx.Str(w, "RequiredAmmoType") : null,
                WeaponType = w.ValueKind == JsonValueKind.Object ? ActionCtx.Str(w, "Type") : null,
                Special = m.CombatEffects.Count > 0 || m.Entries.Count > 0 || (eq.TryGetProperty("Attacks", out var at) && at.ValueKind == JsonValueKind.Array && at.GetArrayLength() > 0),
            };
            info[id] = x;
            return x;
        }
        foreach (var s in input.Slots) foreach (var id in s.Pool) Info(id);
        foreach (var id in input.Start.Values) Info(id);
        foreach (var id in input.Pinned.Values.OfType<string>()) Info(id);
        var setItems = data.OfType("EquipmentSetBonus").SelectMany(sb => sb.Json.TryGetProperty("Items", out var it) ? it.EnumerateArray().Select(v => v.GetString()) : [])
            .OfType<string>().ToHashSet();

        // Fights to screen: the enemy, or each distinct enemy of a dungeon with how often it comes up.
        bool dungeon = input.Area?.Type == "Dungeon";
        var fights = new List<(GameObject Enemy, double Count)>();
        if (dungeon && input.Area!.Json.TryGetProperty("Enemies", out var waves))
        {
            var counts = new Dictionary<string, (GameObject E, double N)>(StringComparer.Ordinal);
            foreach (var wv in waves.EnumerateArray())
            {
                var table = wv.GetProperty("Enemies").EnumerateArray().Select(x => (E: data.Get("Enemy", ActionCtx.Str(x, "Enemy") ?? ""), W: ActionCtx.Num(x, "Weight"))).Where(x => x.E is not null).ToList();
                double tw = Math.Max(1e-9, table.Sum(x => x.W)), n = Math.Max(1, ActionCtx.Num(wv, "Count"));
                foreach (var (e, wt) in table) counts[e!.Id] = (e, counts.GetValueOrDefault(e.Id).N + n * wt / tw);
            }
            fights = counts.Values.Select(v => (v.E, v.N)).ToList();
        }
        else fights.Add((input.Enemy, 1));
        int darkness = input.Area is not null ? (int)ActionCtx.Num(input.Area.Json, "Darkness") : 0;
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
                combos.Add((w, st));
            }
        }
        if (combos.Count == 0) return new OptimizerResult([], 0, 0, ["No weapon and stance fits the pins and the item choice."]);

        // Per slot: drop items another item beats on every stat (unless they have bonuses, effects, set membership).
        var pools = new Dictionary<string, List<string?>>(StringComparer.Ordinal);
        foreach (var s in input.Slots.Where(s => s.SlotId != Weapon))
        {
            if (input.Pinned.TryGetValue(s.SlotId, out var pin)) { pools[s.SlotId] = [pin]; continue; }
            var items = s.Pool.Where(id => Info(id) is not null).Distinct().ToList();
            var kept = items.Where(a =>
            {
                var ia = info[a];
                if (ia.Special || setItems.Contains(a) || ia.AmmoType is not null) return true;
                return !items.Any(b => b != a && Dominates(info[b], ia));
            }).Cast<string?>().ToList();
            kept.Add(null);
            pools[s.SlotId] = kept;
        }

        // Screening only needs combat stats: a much smaller modifier list, and one fight base per enemy (and imbuement state).
        var combatBase = input.BaseMods.Filter(e => e.IsGlobal || e.StatsType is "MelvorBase:Character" or "MelvorBase:Target"
            or "MelvorBase:CombatEffect" or "MelvorBase:CombatAction");
        var fightBases = new ConcurrentDictionary<string, ModifierSet>(StringComparer.Ordinal);
        int screened = 0;
        var results = new ConcurrentBag<(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph, double Taken)>();
        Parallel.ForEach(combos, new ParallelOptions { CancellationToken = cancel }, combo =>
        {
            var gear = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (slot, id) in input.Start)
                if (slot != Weapon && pools.TryGetValue(slot, out var p) && p.Contains(id)
                    && (input.Copies is not { } cp || gear.Values.Count(v => v == id) < cp.GetValueOrDefault(id, long.MaxValue))) gear[slot] = id;
            foreach (var (slot, id) in input.Pinned) { if (id is null) gear.Remove(slot); else gear[slot] = id; }
            if (combo.Weapon is { } wid) Place(gear, Weapon, wid); else gear.Remove(Weapon);
            var wi = combo.Weapon is null ? null : info[combo.Weapon];
            // Ammo: only of the weapon's type (none otherwise, unless pinned).
            List<string?> AllowedIn(string slot) => pools[slot].Where(id => id is null
                || info[id].AmmoType is not { } at || (wi?.RequiredAmmo == at) || input.Pinned.ContainsKey(slot)).ToList();
            foreach (var slot in gear.Keys.ToList())
                if (slot != Weapon && gear.TryGetValue(slot, out var id) && info[id].AmmoType is { } at && wi?.RequiredAmmo != at && !input.Pinned.ContainsKey(slot)) gear.Remove(slot);
            if (wi?.RequiredAmmo is { } need && !gear.Values.Any(id => info[id].AmmoType == need))
            {
                var ammoSlot = pools.Keys.FirstOrDefault(sl => pools[sl].Any(id => id is not null && info[id].AmmoType == need));
                if (ammoSlot is null) return; // can't fire this weapon
                gear[ammoSlot] = pools[ammoSlot].First(id => id is not null && info[id].AmmoType == need)!;
            }
            var blocked = wi?.Occupies ?? [];
            foreach (var b in blocked) gear.Remove(b);

            string? spell = null;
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
                    foreach (var id in AllowedIn(slot))
                    {
                        gear.TryGetValue(slot, out var had);
                        if (id == had) continue;
                        if (wi?.RequiredAmmo is { } need2 && had is not null && info[had].AmmoType == need2 && (id is null || info[id].AmmoType != need2)) continue;
                        if (id is not null && info[id].Occupies.Contains(Weapon)) continue;
                        // Only as many of an item as you have (two rings need two).
                        if (id is not null && input.Copies is { } copies && gear.Values.Count(v => v == id) >= copies.GetValueOrDefault(id, long.MaxValue)) continue;
                        var trial = new Dictionary<string, string>(gear);
                        if (id is null) trial.Remove(slot); else trial[slot] = id;
                        var v = Score(trial, combo.Stance, spell);
                        if (Better(v, cur)) { gear = trial; cur = v; changed = true; }
                    }
                }
                if (!changed) break;
            }
            results.Add((gear, combo.Stance, spell, cur.Kph, cur.Taken));
        });

        (double Kph, double Taken) Score(Dictionary<string, string> gear, string stance, string? spell)
        {
            Interlocked.Increment(ref screened);
            var l = new CombatLoadout(gear, stance, spell, input.Prayers, input.Food);
            double cycle = 0, taken = 0, weightSum = 0;
            foreach (var (enemy, count) in fights)
            {
                string imb = CombatFight.ActiveImbuement(data, l, input.Imbuement)?.Id ?? "";
                var fb = fightBases.GetOrAdd($"{enemy.Id}|{imb}", _ => CombatFight.FightModifiers(data, combatBase, l, enemy, input.Area, input.Imbuement));
                var m = new ModifierSet();
                m.AddEntries(fb);
                foreach (var id in gear.Values) m.AddEntries(info[id].Mods);
                AddSets(data, m, gear.Values.ToHashSet());
                var probe = CombatFight.PlayerSetup(data, input.Levels, l, m, darkness);
                string pStyle = data.Get("AttackStance", probe.StanceId) is { } ps ? ActionCtx.Str(ps.Json, "CombatStyle") ?? "" : "";
                var est = CombatFight.EnemyStances(enemy).MaxBy(x => x.Weight).Stance;
                string eStyle = data.Get("AttackStance", est) is { } es ? ActionCtx.Str(es.Json, "CombatStyle") ?? "" : "";
                CombatFight.AddMatchupModifiers(data, m, pStyle, eStyle, probe.ElementId, ActionCtx.Str(enemy.Json, "Element") ?? "MelvorBase:Neutral");
                var p = CombatModel.Compute(data, CombatFight.PlayerSetup(data, input.Levels, l, m, darkness));
                var e = CombatModel.Compute(data, CombatFight.EnemySetup(enemy, est, m));
                double hit = CombatModel.Immune(p, e, m) ? 0 : CombatModel.HitChance(p, e, m);
                var (mean, _) = CombatModel.HitDamage(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                    CombatModel.DamageFactor(p, e, m, p.Setup.DamageTypeId), e.Armour);
                double attacks = hit > 0 && mean > 0 ? e.MaxHitpoints / (hit * mean) + 0.5 : 1e9;
                double killSec = attacks * p.AttackInterval / 1000;
                double spawn = Math.Max(3000 * (1 + m.Query("MelvorBase:CombatAction", "PercentSpawnInterval", spawnCtx).Total)
                    + m.Query("MelvorBase:CombatAction", "FlatSpawnInterval", spawnCtx).Total, 250) / 1000;
                double q = CombatModel.Immune(e, p, m) ? 0 : CombatModel.HitChance(e, p, m);
                var (em, _) = CombatModel.HitDamage(e.MinHit, e.MaxHit, e.CritChance, e.CritMultiplier, p.DamageNegationChance,
                    CombatModel.DamageFactor(e, p, m, e.Setup.DamageTypeId), p.Armour);
                cycle += count * (killSec + spawn);
                taken += count * (killSec * 1000 / Math.Max(e.AttackInterval, 1)) * q * em;
                weightSum += count;
            }
            if (cycle <= 0) return (0, 0);
            double perHour = 3600 / cycle * (dungeon ? 1 : weightSum);
            return (perHour, taken / cycle * 3600);
        }

        // Final: the best screened loadouts, plus variants with items the formulas can't value, simulated.
        var ranked = results.Where(r => r.Kph > 0).OrderByDescending(r => r.Kph).ThenBy(r => r.Taken).ToList();
        var finals = new List<(Dictionary<string, string> Gear, string Stance, string? Spell, double Kph)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void AddFinal(Dictionary<string, string> g, string st, string? sp, double kph)
        {
            string key = $"{st}|{sp}|{string.Join(",", g.Values.Order(StringComparer.Ordinal))}"; // ring 1/ring 2 swapped is the same
            if (seen.Add(key)) finals.Add((g, st, sp, kph));
        }
        foreach (var r in ranked.Take(12)) AddFinal(r.Gear, r.Stance, r.Spell, r.Kph);
        foreach (var r in ranked.Take(3))
        {
            var wi = r.Gear.TryGetValue(Weapon, out var w) ? info[w] : null;
            foreach (var (slot, pool) in pools)
            {
                if (input.Pinned.ContainsKey(slot) || (wi?.Occupies.Contains(slot) ?? false)) continue;
                foreach (var id in pool.OfType<string>().Where(id => info[id].Special && info[id].AmmoType is null))
                {
                    if (finals.Count >= 45) break;
                    var g = new Dictionary<string, string>(r.Gear) { [slot] = id };
                    AddFinal(g, r.Stance, r.Spell, r.Kph);
                }
            }
        }

        var sims = new ConcurrentBag<OptimizerCandidate>();
        Parallel.ForEach(finals, new ParallelOptions { CancellationToken = cancel }, f =>
        {
            var l = new CombatLoadout(f.Gear, f.Stance, f.Spell, input.Prayers, input.Food);
            var mods = new ModifierSet();
            mods.AddEntries(input.BaseMods);
            PlayerModifiers.AddEquipment(data, mods, f.Gear.Values.ToHashSet());
            var food = input.Food is null ? null : new CombatFood(input.Food, null, mods);
            try
            {
                var run = CombatFight.Summarize(new CombatSetupInput(data, input.Levels, l, mods, input.Enemy, input.Area, food, input.Imbuement),
                    dungeon ? 20 : 150, 5);
                double ammo = f.Gear.Values.Where(id => info[id].AmmoType is not null).Sum(id => run.UsedPerHour.GetValueOrDefault(id));
                if (run.CantAttack is null) sims.Add(new OptimizerCandidate(f.Gear, f.Stance, f.Spell, run, f.Kph, ammo));
            }
            catch (Exception) { }
        });

        var best = sims.ToList();
        best.Sort(Compare);
        if (best.Count > 0 && best[0].Run.DeathsPerHour > 0) notes.Add("Every loadout found dies in this fight (a single hit can kill between auto-eats).");
        return new OptimizerResult(best.Take(8).ToList(), screened, finals.Count, notes);

        void Place(Dictionary<string, string> g, string slot, string id) => g[slot] = id;
    }

    /// <summary>Kills (or runs) per hour first; within 1 % the lower HP lost per hour; then the lower ammo use. Deaths last.</summary>
    private static int Compare(OptimizerCandidate a, OptimizerCandidate b)
    {
        int d = (a.Run.DeathsPerHour > 0).CompareTo(b.Run.DeathsPerHour > 0);
        if (d != 0) return d;
        double ra = a.Run.DungeonsPerHour > 0 || b.Run.DungeonsPerHour > 0 ? a.Run.DungeonsPerHour : a.Run.KillsPerHour;
        double rb = a.Run.DungeonsPerHour > 0 || b.Run.DungeonsPerHour > 0 ? b.Run.DungeonsPerHour : b.Run.KillsPerHour;
        if (Math.Abs(ra - rb) > 0.01 * Math.Max(ra, rb)) return rb.CompareTo(ra);
        double ta = a.Run.DamageTakenPerHour, tb = b.Run.DamageTakenPerHour;
        if (Math.Abs(ta - tb) > 0.01 * Math.Max(ta, tb) + 1) return ta.CompareTo(tb);
        if (a.AmmoPerHour != b.AmmoPerHour) return a.AmmoPerHour.CompareTo(b.AmmoPerHour);
        return rb.CompareTo(ra);
    }

    private static bool Better((double Kph, double Taken) a, (double Kph, double Taken) b) =>
        a.Kph > b.Kph * 1.001 || (a.Kph >= b.Kph * 0.999 && a.Taken < b.Taken - 1e-6);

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
