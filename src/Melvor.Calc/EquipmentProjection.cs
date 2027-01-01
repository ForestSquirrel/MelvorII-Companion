// SPDX-License-Identifier: MIT
using Melvor.Core.Modifiers;
using static Melvor.Calc.CombatOptimizer;

namespace Melvor.Calc;

/// <summary>Stat dimensions for one enemy and weapon family. Unknown effects remain
/// incomparable. Dominance here describes equipment stats, not simulated outcomes.</summary>
internal sealed class EquipmentProjection
{
    private readonly PreparedOptimizerPool _pool;
    private readonly OptimizerInput _input;
    private readonly PreparedFight _fight;
    private readonly Dictionary<string, List<string?>> _slots;
    private readonly CombatLoadout _context;
    private readonly WeaponFamily _family;
    private readonly CombatMeta.StanceDef _stance;
    private readonly HashSet<string> _damage, _higher, _unused;
    private readonly HashSet<string> _presence;
    private readonly Dictionary<string, Dictionary<string, double>> _projected = [];
    private readonly string _interval;
    internal bool UsesSpells { get; }

    internal EquipmentProjection(OptimizerInput input, PreparedOptimizerPool pool, PreparedFight fight,
        WeaponFamily family, Dictionary<string, List<string?>> slots, HashSet<string>? presence = null)
    {
        (_input, _pool, _fight, _slots) = (input, pool, fight, slots);
        var gear = new Dictionary<string, string>();
        if (slots[WeaponSlotId][0] is { } w) gear[WeaponSlotId] = w;
        _context = new(gear, input.Stance, null, [], null, input.SlayerTask, input.SlayerTargets);
        var meta = pool.Meta;
        _family = family;
        _stance = meta.Stances[input.Stance!];
        var style = meta.Styles[_stance.StyleId];
        UsesSpells = style.UsesSpells;
        _interval = style.AttackIntervalStat;
        _damage = [style.StrengthBonusStat, style.MaxHitStat, style.DamageBonusStat];
        _damage.Remove("");
        _higher = [.. _damage, _stance.AccuracyStat, style.ArmourStat, style.MaxWardStat, style.LifestealStat,
            "PowerRatings:" + family.Damage, "ProtectionRatings:" + fight.Slices[0].Base.DamageType];
        _unused = [.. meta.StanceList.SelectMany(s => new[] { s.AccuracyStat, s.EvasionStat }),
            .. meta.Styles.Values.SelectMany(s => new[] { s.StrengthBonusStat, s.MaxHitStat, s.DamageBonusStat }),
            .. meta.DamageTypeIds.SelectMany(id => new[] { "PowerRatings:" + id, "ProtectionRatings:" + id })];
        foreach (var (id, _) in fight.Slices[0].Base.Stances)
            if (meta.Stances.TryGetValue(id, out var enemy)) _higher.Add(enemy.EvasionStat);
            else _higher.UnionWith(meta.StanceList.Select(s => s.EvasionStat));
        _higher.Remove("");
        _unused.ExceptWith(_higher);

        _presence = presence ?? PresenceSlots(pool);
    }

    internal static HashSet<string> PresenceSlots(PreparedOptimizerPool pool)
    {
        var result = new HashSet<string>();
        // A bonus elsewhere can depend on whether a slot is occupied. Keep empty
        // and occupied alternatives separate, even when one has worse raw stats.
        var sources = pool.InfoCache.Values.OfType<PreparedOptimizerPool.ItemInfo>().Select(i => i.Mods)
            .Concat(pool.TbMods.Values).Concat(pool.PrayerMods.Values).Append(pool.BaseMods)
            .Concat(pool.Meta.SetBonuses.SelectMany(s => s.Tiers.Select(t => t.Mods)));
        foreach (var source in sources)
        foreach (var part in source.Entries.Select(e => e.Conditional).Concat(source.CombatEffects.Select(e => e.Conditional)))
            if (part is { Condition: var cond } && ActionCtx.Str(cond, "Type") == "MelvorBase:EquipmentSlotEquipped"
                && cond.TryGetProperty("Data", out var d) && ActionCtx.Str(d, "Slot") is { } slot)
                result.Add(slot);
        return result;
    }

    private bool Relevant(ModifierEntry m)
    {
        if (m.Conditional is { } c)
        {
            var condition = c.Condition;
            switch (ActionCtx.Str(condition, "Type"))
            {
                case "MelvorBase:CharacterUsingStance" or "MelvorBase:CharacterUsingCombatStyle"
                    or "MelvorBase:FightingSlayerTask" or "MelvorBase:CombatInArea":
                    if (CombatFight.PlayerCondition(_input.Data, _context, condition, _input.Enemy.Id, _input.Area) == false)
                        return false;
                    break;
                case "MelvorBase:EquipmentSlotEquipped":
                    if (condition.TryGetProperty("Data", out var d) && ActionCtx.Str(d, "Slot") is { } slot &&
                        _slots.TryGetValue(slot, out var choices) && choices.All(x => x is null)) return false;
                    break;
            }
        }
        if (m.IsGlobal || m.Unevaluated is not null || m.FromContext is not null) return true;
        if (m.StatsType == "MelvorBase:MagicSpell" && !UsesSpells) return false;
        if (m.StatsType == "MelvorBase:AmmoConsumption" && (_family.Required is null ||
            m.Context.Any(k => k.StartsWith("AmmoType=", StringComparison.Ordinal) && k != "AmmoType=" + _family.Required)))
            return false;
        if (m.StatsType == "MelvorBase:Character" && m.Context.Contains(ModifierSet.ComponentKey(CombatFight.Entity, "Player"))
            && m.Name is "FlatMinHit" or "FlatMaxHit" or "PercentMaxHit" or "PercentAccuracyRating"
            && m.Context.Any(k => (k.StartsWith("CombatStyle=", StringComparison.Ordinal) && k != "CombatStyle=" + _stance.StyleId)
                || (k.StartsWith("AttackStance=", StringComparison.Ordinal) && k != "AttackStance=" + _stance.Id))) return false;
        if (m.StatsType == "MelvorBase:Character" && m.Name == "FlatLight" && _fight.MaxDarkness == 0 &&
            !_pool.BaseMods.Entries.Any(e => e.Name == "FlatDarkness")) return false;
        if (m.StatsType == "MelvorBase:Character" && m.Name is "FlatCombatStatValue" or "PercentCombatStatValue"
            && m.Context.Any(k => k.StartsWith("CombatStat=", StringComparison.Ordinal) && _unused.Contains(k["CombatStat=".Length..])))
            return false;
        return true;
    }

    internal bool Relevant(ModifierSet mods) => mods.CombatEffects.Count != 0 || mods.Entries.Any(Relevant);

    private PreparedOptimizerPool.ItemInfo? Info(string slot, string? id) =>
        id is not null ? _pool.GetInfo(id) : slot == WeaponSlotId ? _pool.GetInfo(CombatFight.DefaultWeapon) : null;

    // Keep distinct modifiers as distinct Pareto axes. Only compare matching scopes
    // and known directions. Unknown interactions keep the whole item on the frontier.
    internal bool Comparable(string slot, string? id, bool resolveTask = false)
    {
        if (slot != WeaponSlotId && id is null) return true;
        if (Info(slot, id) is not { Special: false } info) return false;
        if (slot != WeaponSlotId && info.Occupies.Count != 0) return false;
        var eq = info.Item.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Equipment");
        if (eq.TryGetProperty("ConsumesOn", out var consume) && consume.ValueKind != System.Text.Json.JsonValueKind.Null) return false;
        var vector = new Dictionary<string, double>(info.Stats);
        foreach (var entry in info.Mods.Entries.Where(Relevant))
        {
            // Resolve only the assignment predicate, leaving scaling and unknown
            // conditions incomparable. Never require the item simply for being on task.
            var m = entry;
            if (resolveTask && m.Conditional is { } part &&
                ActionCtx.Str(part.Condition, "Type") == "MelvorBase:FightingSlayerTask" &&
                CombatFight.PlayerCondition(_input.Data, _context, part.Condition, _input.Enemy.Id, _input.Area) == true)
                m = entry with { Conditional = null, Unevaluated = part.IfMet };
            if (m.StatsType != "MelvorBase:Character" || m.IsGlobal || m.Unevaluated is not null ||
                m.FromContext is not null || m.Conditional is not null ||
                !m.Context.Contains(ModifierSet.ComponentKey(CombatFight.Entity, "Player"))) return false;
            int direction = m.Name switch
            {
                "FlatAttackInterval" or "PercentAttackInterval" => -1,
                "FlatLight" or "FlatMinHit" or "FlatMaxHit" or "PercentMaxHit" or "PercentAccuracyRating"
                    or "FlatProtectionRating" or "PercentProtectionRating" or "PercentEvasionRating" => 1,
                _ => 0,
            };
            if (direction == 0) return false;
            string key = m.Name + "|" + string.Join('|', m.Context.Order(StringComparer.Ordinal));
            _higher.Add(key);
            vector[key] = vector.GetValueOrDefault(key) + direction * m.Value;
        }
        _projected[info.Item.Id] = vector;
        return true;
    }

    internal bool Plain(string id) => _pool.GetInfo(id) is { } info && !Relevant(info.Mods);

    internal bool DamageBonus(string id) =>
        _pool.GetInfo(id) is { } info && _damage.Any(k => info.Stats.GetValueOrDefault(k) > 0);

    private static readonly Dictionary<string, double> Empty = [];

    internal bool Dominates(string slot, string? b, string? a)
    {
        if ((a is null || b is null) && _presence.Contains(slot)) return false;
        var left = Info(slot, b) is { } bi ? _projected[bi.Item.Id] : Empty;
        var right = Info(slot, a) is { } ai ? _projected[ai.Item.Id] : Empty;
        bool better = false;
        // Compare the union without allocating a temporary set per item pair.
        foreach (var (key, value) in left)
        {
            double diff = value - right.GetValueOrDefault(key);
            if (diff == 0 || _unused.Contains(key)) continue;
            if (Direction(key) * diff <= 0) return false;
            better = true;
        }
        foreach (var (key, value) in right)
        {
            if (value == 0 || left.ContainsKey(key) || _unused.Contains(key)) continue;
            if (Direction(key) * -value <= 0) return false;
            better = true;
        }
        return better;
    }

    internal bool Inert(string id) => _projected[id].All(p => p.Value == 0 || _unused.Contains(p.Key));

    internal bool PresenceMatters(string slot) => _presence.Contains(slot);
    internal Dictionary<string, double> Vector(string item) => _projected[item];

    internal bool Unused(string key) => _unused.Contains(key);
    internal int Direction(string key) => key == _interval ? -1 : _higher.Contains(key) ? 1 : 0;
}
