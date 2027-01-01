// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public static partial class CombatOptimizer
{
    private const string PotionSlot = "MelvorBase:CombatPotion";

    // Only the direct KPH pass uses this filter. Keep defensive options and
    // effect-only bonuses available for survival checks and simulation.
    private static bool CanRaiseDirectRate(ModifierSet mods, CombatMeta.StanceDef stance,
        HashSet<string> stanceStats, bool onTask)
    {
        foreach (var m in mods.Entries)
        {
            if (!onTask && m.Conditional is { } c && ActionCtx.Str(c.Condition, "Type") == "MelvorBase:FightingSlayerTask") continue;
            if (m.IsGlobal) return true;
            if (m.Name is "AvoidanceChance" or "FlatPrayerCost" or "NoDeathPenalty" or "PercentAttackReflect") continue;
            if (m.StatsType != CombatModel.CharacterStats ||
                !m.Context.Contains(ModifierSet.ComponentKey(CombatFight.Entity, "Player"))) return true;
            if (m.Name is "FlatProtectionRating" or "PercentEvasionRating") continue;
            if (m.Name is "FlatMinHit" or "FlatMaxHit" or "PercentMaxHit" or "PercentAccuracyRating" or "FlatPowerRating"
                && m.Context.Any(k => k.StartsWith("CombatStyle=", StringComparison.Ordinal) && k != "CombatStyle=" + stance.StyleId
                    || k.StartsWith("AttackStance=", StringComparison.Ordinal) && k != "AttackStance=" + stance.Id)) continue;
            if (m.Name == "FlatCombatStatValue" && stanceStats.Overlaps(m.Context) &&
                !m.Context.Contains("CombatStat=" + stance.AccuracyStat)) continue;
            return true;
        }
        return false;
    }

    // Test the enemy after area and gear modifiers. Only skip a pure reduction
    // of an absent stat. Mixed bonuses still get a full rate comparison.
    private static bool ReducesAbsentDefence(ModifierSet mods, CombatantStats? enemy)
    {
        if (enemy is null || mods.Entries is not [{ Name: "FlatCombatStatValue", Value: < 0 } m] ||
            !m.Context.Contains(ModifierSet.ComponentKey(CombatFight.Entity, "Enemy"))) return false;
        return enemy.MaxWard == 0 && m.Context.Contains("CombatStat=MelvorBase:MaximumWard") ||
            enemy.Armour == 0 && m.Context.Contains("CombatStat=MelvorBase:Armour");
    }

    // Owned by one proposal throughout its tool and prayer passes. Neither
    // changes the equipment, stance or spell used by PlayerSetup.
    private sealed class BoostBasis(PreparedOptimizerPool pool, EncounterPick pick)
    {
        // ScoreCore reads these slots here. The mutable search dictionaries
        // only need to hold toolbelt and prayer choices when using this basis.
        internal readonly Dictionary<string, string> Worn = new(pick.Equipment);
        internal readonly LoadoutStats.LastEnemy Enemy = new(pool);
        internal readonly CombatantSetup Player = CombatFight.PlayerSetup(pool.Data, pool.Levels,
            new CombatLoadout(pick.Equipment, pick.Stance, pick.Spell, [], pool.Food), EmptyMods, 0);

        private ModifierSet? _resolved;

        internal void AddBase(ModifierSet target, ModifierSet fightBase, Func<JsonElement, bool?> condition)
        {
            // FightModifiers copies CombatBase first, then appends prayers, passives
            // and area effects. Always take that suffix from the current fight.
            if (_resolved is null)
            {
                _resolved = new ModifierSet();
                _resolved.AddEntriesResolved(pool.CombatBase, condition);
            }
            target.AddRange(_resolved.Entries);
            target.AddEntriesResolved(fightBase, condition, pool.CombatBase.Entries.Count);
        }

        internal static bool CanReuse(ModifierSet basis) => basis.Entries.All(e =>
            e.Conditional is not { } c || ActionCtx.Str(c.Condition, "Type") is
                "MelvorBase:EquipmentSlotEquipped" or "MelvorBase:CharacterUsingStance" or
                "MelvorBase:CharacterUsingCombatStyle" or "MelvorBase:FightingSlayerTask" or
                "MelvorBase:CombatInArea" or "MelvorBase:UsingSpell");
    }

    private sealed class HitBoost { internal double Peak, Accuracy; }
    private sealed record PrayerEstimate(string[] Prayers, double Score, double Taken, double Peak);

    // Score the whole set at once. In particular accuracy, power and attack speed can
    // complement one another even when neither prayer ranks highly in isolation.
    private static PrayerEstimate[] RankPrayerSets(OptimizerInput input, EncounterPick pick,
        PreparedOptimizerPool pool, PreparedFight fight, OptimizerSlot[] slots, HashSet<string> relevant, int limit = int.MaxValue,
        PrayerEstimate[]? singles = null, BoostBasis? boost = null, Dictionary<string, string>? fixedPrayers = null,
        TrainingObjective? objective = null, EncounterScreen? screen = null)
    {
        if (relevant.Count == 0) return [];
        var gear = boost is null ? new Dictionary<string, string>(pick.Equipment) : new();
        foreach (var (slot, item) in pick.Toolbelt) gear[ToolbeltPrefix + slot] = item;
        if (fixedPrayers is not null)
            foreach (var (slot, id) in fixedPrayers) gear[slot] = id;
        var fightBases = fight.FightBasesFor(pool.CombatBase);
        var candidates = slots.Select(s => s.Pool.Where(relevant.Contains).Distinct().ToArray()).ToArray();
        var selected = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var estimates = new List<PrayerEstimate>();
        var hitBoost = input.BigHitAt is null ? null : new HitBoost();
        int screened = 0;
        void Visit(int slot)
        {
            if (slot == slots.Length || selected.Count == limit)
            {
                if (selected.Count == 0 || !seen.Add(string.Join('\0', selected.Order(StringComparer.Ordinal)))) return;
                // Reuse the first pass in place so equal scores keep their traversal order.
                if (selected.Count == 1 && singles is not null &&
                    Array.Find(singles, x => x.Prayers[0] == selected[0]) is { } single)
                {
                    estimates.Add(single);
                    return;
                }
                if (hitBoost is not null) hitBoost.Peak = 0;
                var score = ScoreCore(pool, fight, pool.CombatBase, fightBases, gear, pick.Stance, pick.Spell,
                    input.SlayerTask, input.SlayerTargets, objective, input.BigHitAt, null, ref screened,
                    boost: boost, splitPrayerHits: objective is not null, hitBoost: hitBoost, screen: screen);
                estimates.Add(new(selected.ToArray(), score.Kph, score.Taken, hitBoost?.Peak ?? 0));
                return;
            }
            Visit(slot + 1);
            foreach (var id in candidates[slot])
            {
                if (selected.Contains(id)) continue;
                gear.Add(slots[slot].SlotId, id);
                selected.Add(id);
                Visit(slot + 1);
                selected.RemoveAt(selected.Count - 1);
                gear.Remove(slots[slot].SlotId);
            }
        }
        Visit(0);
        return estimates.OrderByDescending(x => x.Score).ThenBy(x => x.Taken).ThenBy(x => x.Prayers.Length).ToArray();
    }
}
