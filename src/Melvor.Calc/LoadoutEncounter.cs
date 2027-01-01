// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Calc;

public sealed record EncounterPick(string Stance, string? Weapon, string? Spell,
    IReadOnlyDictionary<string, string> Equipment, IReadOnlyDictionary<string, string> Toolbelt,
    double InitialKph, double HitsPerTurn, double ArmourBreakChance, double? MeasuredKph = null,
    long? Kills = null, double? DeathsPerHour = null, double? FoodPerHour = null, IReadOnlyDictionary<string, double>? UsedPerHour = null)
{
    internal double Priority { get; init; } = InitialKph;
}

public static partial class CombatOptimizer
{
    private sealed partial class EncounterScreen
    {
        private readonly OptimizerInput _input;
        private readonly PreparedOptimizerPool _pool;
        private readonly int _darkness;
        private readonly Dictionary<string, HashSet<string>> _legal = new();
        private readonly List<Dictionary<string, string>> _alternatives = [];
        private readonly Dictionary<(string?, string?), EncounterPick> _best = new();
        private readonly Dictionary<StrikeKey, StrikeTable> _tables = new();
        private readonly Dictionary<(DamageProfile, StrikeTable), (double Hits, double Breaks, double Qualifying)> _profiles = new();
        private readonly HashSet<string> _attackItems = [];
        internal RankingStats? Rank { get; init; }
        internal readonly bool FixedOrder;
        internal readonly ModifierSet Basis = new();
        internal readonly Dictionary<string, string> Tools;
        internal readonly string[] Spells;
        internal int PartialRows, PartialDark, IllegalSpells, Armour, Ward;
        internal int ProfileCount => _profiles.Count;

        internal EncounterScreen(OptimizerInput input, PlayerState player, PreparedOptimizerPool pool,
            PreparedFight fight, bool fixedOrder, bool keepCounters = false, EncounterScreen? unlocks = null, LoadoutCatalog? catalog = null)
        {
            _input = input;
            _pool = pool;
            _darkness = fight.MaxDarkness;
            FixedOrder = fixedOrder;
            if (unlocks is not null)
            {
                _legal = unlocks._legal;
                Spells = unlocks.Spells;
                _attackItems = unlocks._attackItems;
            }
            else
            {
                var magic = input.Data.OfType("MagicSpell").Where(sp => input.LockedSpell is null || sp.Id == input.LockedSpell).ToArray();
                var weapons = pool.RawSlots.Where(s => s.SlotId == Weapon).SelectMany(s => s.Pool)
                    .Append(input.Pinned.GetValueOrDefault(Weapon) ?? "").Append("").Distinct();
                HashSet<string>? common = null;
                foreach (var weapon in weapons)
                {
                    bool shared = catalog?.CheckWeapon(weapon) == false;
                    if (shared && common is not null)
                    {
                        _legal[weapon] = new(common);
                        continue;
                    }
                    var proposed = player.With(wornItems: weapon == "" ? new HashSet<string>() : new HashSet<string> { weapon },
                        canEquip: _ => false);
                    _legal[weapon] = magic.Where(sp => !sp.Json.TryGetProperty("UnlockRequirements", out var req) ||
                        proposed.AllMet(req) == true).Select(sp => sp.Id).ToHashSet();
                    if (shared) common = _legal[weapon];
                }
                Spells = _legal.Values.SelectMany(s => s).Distinct().ToArray();
                foreach (var id in pool.RawSlots.Where(s => IsGearKey(s.SlotId)).SelectMany(s => s.Pool)
                             .Concat(input.Pinned.Where(k => IsGearKey(k.Key)).Select(k => k.Value).OfType<string>()).Distinct())
                    if (pool.GetInfo(id)?.Item.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Equipment")
                        .TryGetProperty("Attacks", out var attacks) == true && attacks.ValueKind == System.Text.Json.JsonValueKind.Array
                        && attacks.GetArrayLength() > 0) _attackItems.Add(id);
            }

            var pins = new Dictionary<string, string?>(input.Pinned);
            LoadoutReduction.SuggestCounters(pool, fight, pins, []);
            Tools = pins.Where(k => k.Key.StartsWith(ToolbeltPrefix, StringComparison.Ordinal) && k.Value is not null)
                .ToDictionary(k => k.Key[ToolbeltPrefix.Length..], k => k.Value!);
            var slots = pool.RawSlots.Where(s => s.FitsType == "MelvorBase:CombatUtility" && s.SlotId.StartsWith(ToolbeltPrefix, StringComparison.Ordinal)
                && !input.Pinned.ContainsKey(s.SlotId) && (!keepCounters || !pins.ContainsKey(s.SlotId))).ToArray();
            if (fight.MaxDarkness > 0)
                foreach (var slot in slots)
                {
                    var key = slot.SlotId[ToolbeltPrefix.Length..];
                    if (Tools.ContainsKey(key)) continue;
                    var item = slot.Pool.Where(id => !Tools.ContainsValue(id))
                        .Select(id => (Id: id, Light: Brightness(pool.GetTbMods(id))))
                        .Where(x => x.Light > 0).DefaultIfEmpty().MaxBy(x => x.Light);
                    if (item.Id is not null) Tools[key] = item.Id;
                }
            Basis.AddEntries(input.BaseMods);
            AddToolbelt(input.Data, Basis, Tools.Values);
            var refs = FightReferences(input.Data, [input.Enemy], input.Area, []);
            // The simulation path can challenge every suggested counter. The direct
            // model cannot score the avoided debuff, so it keeps these slots fixed.
            foreach (var slot in slots)
            {
                string key = slot.SlotId[ToolbeltPrefix.Length..];
                foreach (var item in slot.Pool.Distinct().Cast<string?>().Prepend(null))
                {
                    if (item == Tools.GetValueOrDefault(key) || item is not null && Tools.ContainsValue(item)) continue;
                    if (item is not null)
                    {
                        var mods = pool.GetTbMods(item);
                        if (mods.CombatEffects.Count == 0 && mods.Entries.All(e =>
                            e.Name == "FlatLight" && fight.MaxDarkness == 0 ||
                            e.Name == "AvoidanceChance" && e.Context.Any(c => c.StartsWith("Effect=", StringComparison.Ordinal)
                                && !refs.Contains(c["Effect=".Length..])))) continue;
                    }
                    var belt = new Dictionary<string, string>(Tools);
                    if (item is null) belt.Remove(key); else belt[key] = item;
                    _alternatives.Add(belt);
                }
            }
            var slice = fight.Slices[0];
            var enemy = CombatModel.Compute(input.Data, CombatFight.EnemySetup(input.Enemy, slice.DominantStance, Basis));
            Armour = enemy.Armour;
            Ward = enemy.MaxWard;
        }

        internal bool Allows(string? weapon, string spell)
        {
            if (_legal[weapon ?? ""].Contains(spell)) return true;
            IllegalSpells++;
            return false;
        }

        private double Brightness(ModifierSet mods) => MaxLight(mods, _darkness);

        internal double Light(string id) => Brightness(_pool.GetInfo(id)!.Mods);

        // The engine merges identical specials, normalizes probabilities and applies
        // spell overrides. Cache that table independently of offensive stat rolls.
        private sealed record StrikeTable(IReadOnlyList<(AttackDef Attack, double Chance)> Attacks,
            double Hits, double Delay);
        private readonly record struct StrikeKey(string? SpellAttack, string? First, string? Second, string? Many);

        // A spell override replaces equipment attacks. Most other outfits have at
        // most two attack sources. Avoid sorting and joining their IDs for every
        // row, retaining duplicate items and an order-independent key.
        private StrikeKey KeyFor(Dictionary<string, string> gear, string? spell)
        {
            if (spell is not null && _input.Data.Get("MagicSpell", spell) is { } sp &&
                ActionCtx.Str(sp.Json, "AttackOverride") is { } id)
                return new(id, null, null, null);

            string? first = null, second = null;
            foreach (var item in gear.Values)
            {
                if (!_attackItems.Contains(item)) continue;
                if (first is null) first = item;
                else if (second is null) second = item;
                else return new(null, null, null, string.Join('|', gear.Values.Where(_attackItems.Contains).Order(StringComparer.Ordinal)));
            }
            if (second is not null && string.CompareOrdinal(first, second) > 0) (first, second) = (second, first);
            return new(null, first, second, null);
        }

        private StrikeTable Strikes(Dictionary<string, string> gear, string? spell, string stance)
        {
            var key = KeyFor(gear, spell);
            if (_tables.TryGetValue(key, out var table)) return table;
            var loadout = new CombatLoadout(gear, stance, spell, [], null, _input.SlayerTask, _input.SlayerTargets);
            var attacks = CombatEngine.PlayerTable(_input.Data, loadout);
            double hits = attacks.Sum(a => a.Chance * a.Attack.TotalHits);
            double delay = attacks.Sum(a => a.Chance * (a.Attack.Hits.Sum(h => h.Count * h.Interval)
                - (a.Attack.Hits.LastOrDefault()?.Interval ?? 0)));
            return _tables[key] = new(attacks, hits, delay);
        }

        private (double Hits, double Breaks, double Qualifying) Estimate(DamageProfile d, StrikeTable table)
        {
            if (_profiles.TryGetValue((d, table), out var cached)) return cached;
            double on = 0, off = 0, breaks = 0, qualifying = 0;
            foreach (var (attack, probability) in table.Attacks)
            foreach (var group in attack.Hits)
            {
                // Approximate unsupported formulas as a normal strike for ranking.
                // Full combat handles their conditions, effects and ordering.
                int lo = d.Min, hi = d.Max;
                if (group.Damage is [{ OfOther: false, Type: "NormalDamage" or "MaxHit" } f])
                {
                    lo = (int)((f.Type == "MaxHit" ? d.Max : d.Min) * f.Percent);
                    hi = (int)(d.Max * f.Percent);
                }
                var mean = CombatModel.StrikeMeans(lo, hi, d.Crit, d.Multiplier, d.Negation, d.Factor, d.Armour);
                double weight = probability * group.Count / table.Hits;
                on += weight * mean.On;
                off += weight * mean.Off;
                breaks += weight * mean.Breaks;
                if (_input.BigHitAt is { } minimum && d.Hp >= minimum)
                {
                    // A multi-hit attack must qualify one strike at a time.
                    qualifying += weight * CombatModel.ChanceAtLeast(lo, hi, d.Crit, d.Multiplier,
                        d.Negation, d.Factor, d.Armour, minimum);
                }
            }
            // A breaking strike still pays armour. Through the first break we expect
            // 1 / breaks hits at the armoured mean, not a free unarmoured last hit.
            // Cap that phase at death, then allow half a hit for overkill.
            double hits;
            if (d.Armour > 0 && d.Ward == 0 && on > 0 && breaks > 0)
            {
                double protectedHits = Math.Min(d.Hp / on, 1 / breaks);
                hits = protectedHits + Math.Max(0, d.Hp - protectedHits * on) / off;
                hits += Math.Min(.5, Math.Max(0, hits - 1));
            }
            else hits = CombatModel.ExpectedHits(on, off, breaks, d.Armour, d.Ward, d.Hp);
            return _profiles[(d, table)] = (hits, breaks, qualifying);
        }

        // Stop counting opportunities once the enemy has less than the
        // threshold left. Retain a leader even before boosts can qualify it.
        private double Priority(DamageProfile profile, double kph, double hits, double qualifying)
        {
            if (_input.BigHitAt is not { } minimum) return kph;
            return qualifying > 0
                ? kph * qualifying * Math.Max(1, hits * (profile.Hp - minimum + 1) / profile.Hp)
                : BelowThreshold(profile.Max, profile.Factor);
        }

        private static double SpawnTime(ModifierSet mods) => Math.Max(250, (int)(3000 * (1 +
            mods.QueryTotal("MelvorBase:CombatAction", "PercentSpawnInterval", SpawnCtx)) +
            mods.QueryTotal("MelvorBase:CombatAction", "FlatSpawnInterval", SpawnCtx)));

        // A prayer can push an attack over the armour break threshold. Use
        // the actual special attack mix and hit spacing at the boosted stats.
        internal double BoostedSeconds(Dictionary<string, string> gear, string? spell, CombatantStats p,
            CombatantStats e, ModifierSet mods, double chance)
        {
            var profile = new DamageProfile(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                CombatModel.DamageFactor(p, e, mods, p.Setup.DamageTypeId), e.Armour, e.MaxWard, e.MaxHitpoints);
            var table = Strikes(gear, spell, p.Setup.StanceId);
            if (table.Hits <= 0) return double.PositiveInfinity;
            var (hits, _, _) = Estimate(profile, table);
            return Math.Max(1, hits / (chance * table.Hits)) * (p.AttackInterval + table.Delay) / 1000;
        }

        internal void Consider(Dictionary<string, string> gear, string? spell, string stance, DamageProfile profile,
            double chance, double interval, ModifierSet mods)
        {
            var table = Strikes(gear, spell, stance);
            if (table.Hits <= 0) return;
            var (hits, breaks, qualifying) = Estimate(profile, table);
            double turns = Math.Max(1, hits / (chance * table.Hits));
            double spawn = SpawnTime(mods);
            double kph = 3600000 / (turns * (interval + table.Delay) + spawn);
            var weapon = gear.GetValueOrDefault(Weapon);
            if (!(kph > 0)) return;
            double priority = Priority(profile, kph, hits, qualifying);
            bool leads = !_best.TryGetValue((weapon, spell), out var old) || old.Priority < priority ||
                old.Priority == priority && old.InitialKph < kph;
            if (!leads && MixCandidates is null) return;
            var pick = new EncounterPick(stance, weapon, spell, gear, Tools, kph, table.Hits, breaks) { Priority = priority };
            // A compromise across a master's areas can lose to a different outfit
            // on every individual enemy. Preserve it until the whole mix is scored.
            MixCandidates?.Add(pick);
            if (leads) _best[(weapon, spell)] = pick;
        }

        internal EncounterPick[] TakeRanked()
        {
            var ranked = _best.Values.OrderByDescending(x => x.Priority).ThenByDescending(x => x.InitialKph).ToArray();
            _best.Clear();
            return ranked;
        }

    }
}
