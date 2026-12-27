// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public static partial class CombatOptimizer
{
    /// <summary>
    /// One eligible pool and one fight. Only the Guild objective varies. Reuse identical gear
    /// simulations but choose the shortlist, finalists and dispensable supplies for each objective.
    /// </summary>
    public sealed class GuildSearch(PreparedOptimizerPool pool, PreparedFight fight, OptimizerSearchOptions options)
    {
        private readonly Variants _variants = new();

        public OptimizerResult For(string measure, CancellationToken cancel = default, Action<OptimizerProgress>? progress = null)
        {
            if (!GuildFightRates.Supports(measure)) throw new ArgumentOutOfRangeException(nameof(measure));
            return Find(pool, fight, options with { GuildMeasure = measure }, cancel, progress, _variants);
        }
    }

    // A kill-speed screen can miss an effect entirely or finish a fight before it ticks.
    // Try gear that can cause the requested event, then let the seeded fights rank it.
    private static IEnumerable<ScreenResult> GuildCandidates(string measure, IReadOnlyList<ScreenResult> ranked,
        PreparedOptimizerPool pool, Dictionary<string, List<string?>> pools, IReadOnlyDictionary<string, string?> pins)
    {
        if (ranked.Count == 0) yield break;
        var longer = ranked.Where(s => s.Taken > 0).OrderByDescending(s => s.Taken)
            .DistinctBy(s => s.Gear.GetValueOrDefault(Weapon)).Take(3).ToList();
        if (measure is "autoEat" or "lifesteal" or "bleed")
            foreach (var x in longer) yield return x;
        if (measure is "autoEat" or "ward") yield break;

        var defs = CombatDefs.Of(pool.Data);
        string effect = measure == "stuns" ? "MelvorBase:Stun" : "MelvorBase:Bleed";
        string player = ModifierSet.ComponentKey(CombatFight.Entity, "Player");
        var useful = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in pool.RawSlots)
        {
            if (pins.ContainsKey(slot.SlotId)) continue;
            foreach (string id in slot.Pool)
            {
                if (useful.Contains(id)) continue;
                if (IsGear(slot.SlotId) && pool.GetInfo(id) is { } info)
                {
                    if (Helps(info.Mods) || info.Special && AttackHelps(info)) useful.Add(id);
                }
                else if (slot.SlotId.StartsWith(ToolbeltPrefix, StringComparison.Ordinal) && Helps(pool.GetTbMods(id)))
                    useful.Add(id);
            }
        }
        if (useful.Count == 0) yield break;

        // Start from legal weapon/stance combinations, so a change of weapon keeps the
        // right ammo and occupied slots. Also try stacking compatible sources of an effect.
        var weapons = ranked.Where(r => r.Gear.TryGetValue(Weapon, out var w) && useful.Contains(w))
            .DistinctBy(r => r.Gear[Weapon]).Take(4);
        var seeds = ranked.Take(2).Concat(weapons).Concat(longer.Take(1)).Distinct();
        foreach (var seed in seeds)
        {
            yield return seed;
            var weapon = seed.Gear.TryGetValue(Weapon, out var w) ? pool.GetInfo(w) : null;
            var combined = new Dictionary<string, string>(seed.Gear, StringComparer.Ordinal);
            int added = 0;
            foreach (var (slot, choices) in pools)
            {
                if (pins.ContainsKey(slot) || (weapon?.Occupies.Contains(slot) ?? false)) continue;
                foreach (var id in choices)
                {
                    if (id is null || !useful.Contains(id) || seed.Gear.GetValueOrDefault(slot) == id) continue;
                    if (IsGear(slot) && (pool.GetInfo(id) is not { } item || item.AmmoType is not null || item.Occupies.Count > 0)) continue;
                    if (!CanWear(seed.Gear)) continue;
                    yield return seed with { Gear = new(seed.Gear, StringComparer.Ordinal) { [slot] = id } };
                    if (!useful.Contains(combined.GetValueOrDefault(slot) ?? "") && CanWear(combined))
                    {
                        combined[slot] = id;
                        added++;
                    }

                    bool CanWear(Dictionary<string, string> gear) => Group(slot) is { } group
                        ? !gear.Any(kv => Group(kv.Key) == group && kv.Value == id)
                        : pool.Copies is null || !OutOfCopies(gear, id, pool.Copies.GetValueOrDefault(id, long.MaxValue));
                }
            }
            if (added > 1) yield return seed with { Gear = combined };
        }

        bool Helps(ModifierSet mods) => measure == "lifesteal" && mods.Entries.Any(e => e.Value > 0 &&
                (e.Name == "EffectLifesteal" || e.Context.Contains("CombatStat=MelvorBase:Lifesteal")))
            || mods.CombatEffects.Any(e => e.Character == player && ActionCtx.Str(e.Modifier, "AppliesTo") != "Self"
                && e.Modifier.TryGetProperty("Effect", out var obj) && defs.Configured(obj)?.Def.Id == effect);

        bool AttackHelps(PreparedOptimizerPool.ItemInfo item)
        {
            var gear = item.Item.Json.GetProperty("Capabilities").GetProperty("MelvorBase:Equipment");
            if (!gear.TryGetProperty("Attacks", out var attacks) || attacks.ValueKind != JsonValueKind.Array) return false;
            foreach (var a in attacks.EnumerateArray())
                if (ActionCtx.Str(a, "Attack") is { } id && defs.Attack(id) is { } attack &&
                    attack.PreHit.Concat(attack.OnHit).Any(e => e.ToTarget && e.Effect.Def.Id == effect)) return true;
            return false;
        }
    }
}
