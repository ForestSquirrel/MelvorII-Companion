// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record SlotReduction(string Slot, int Before, int After, string? FixedItem, string Reason,
    IReadOnlyList<string?> Removed);

internal static class LoadoutReduction
{
    // Match guaranteed opening debuffs to non-consumable tools. Avoidance alone
    // doesn't prove the opportunity cost, so this is always an opt-in heuristic.
    internal static void SuggestCounters(PreparedOptimizerPool pool, PreparedFight fight,
        Dictionary<string, string?> pins, List<SlotReduction> changes)
    {
        var mods = CombatFight.FightModifiers(pool.Data, pool.CombatBase,
            new CombatLoadout(new Dictionary<string, string>(), null, null, [], null),
            fight.PrimaryEnemy, fight.PrimaryArea, resolveConditions: false);
        foreach (var effect in mods.CombatEffects)
        {
            var m = effect.Modifier;
            if (effect.Chance < 1 || effect.Unevaluated is not null || effect.Conditional is not null ||
                effect.Character != ModifierSet.ComponentKey(CombatFight.Entity, "Enemy") || ActionCtx.Str(m, "AppliesTo") != "Target" ||
                !m.TryGetProperty("Trigger", out var t) || ActionCtx.Str(t, "Type") != "MelvorBase:AtStartOfFight" ||
                !m.TryGetProperty("Effect", out var e) || ActionCtx.Str(e, "Type") != "MelvorBase:TurnCounting" ||
                !e.TryGetProperty("Data", out var d) || ActionCtx.Str(d, "Effect") is not { } id ||
                pool.Data.Get("TurnCountingEffect", id) is not { } debuff ||
                !debuff.Json.TryGetProperty("IsPositive", out var positive) || positive.ValueKind != JsonValueKind.False) continue;
            foreach (var slot in pool.RawSlots.Where(s => s.SlotId.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal)))
            {
                if (pins.ContainsKey(slot.SlotId)) continue;
                var candidates = slot.Pool.Where(item => !pool.ConsumableToolbelt.Contains(item) &&
                    pool.GetTbMods(item).Entries.Any(x => x.StatsType == "MelvorBase:CombatEffect" &&
                        x.Name == "AvoidanceChance" && x.Value >= 1 && x.Unevaluated is null && x.Conditional is null &&
                        x.Context.Contains("Effect=" + id))).Distinct().ToList();
                if (candidates.Count != 1 || pins.ContainsValue(candidates[0])) continue;
                pins[slot.SlotId] = candidates[0];
                changes.Add(new(slot.SlotId, slot.Pool.Count + 1, 1, candidates[0], $"soft · avoid {id}",
                    [.. slot.Pool.Except(candidates), null]));
                break;
            }
        }
    }
}
