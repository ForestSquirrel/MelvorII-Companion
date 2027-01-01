// SPDX-License-Identifier: MIT
using Melvor.Core.Progress;

namespace Melvor.Calc;

public sealed partial class CombatEngine
{
    // Same weapon and stance throughout. Use relative changes to estimate
    // exposure. Actual food, procs and kill speed come from the replay.
    internal (double Time, double Damage)? FoodExposure()
    {
        var stats = BaseFightStats();
        if (DirectHits(stats).AutoMargin is not > 0 || stats.ImmuneE || stats.HitPE <= 0 ||
            stats.P.DarknessPenalty >= CombatModel.MaxDarkness) return null;
        double fight = DirectTime(stats, out _, out _);
        return (fight + _respawnMs, fight * stats.P.MaxHitpoints / Incoming(stats).SurvivalMs);
    }
}

public sealed partial class LightSearch
{
    // Challenge a priced winner at a given food cost,
    // leaving the weapon, ammo, spell and optional boosts fixed.
    public static LoadoutPick? FoodAlternative(OptimizerInput input, PreparedOptimizerPool pool,
        PlayerState player, LoadoutPick basis, double foodPerCombatHour, CancellationToken cancel)
    {
        (double Time, double Damage)? Evaluate(LoadoutPick p) =>
            new CombatEngine(CombatOptimizer.PickSetup(input, p), 1).FoodExposure();
        if (foodPerCombatHour <= 0 || Evaluate(basis) is not { Time: > 0, Damage: > 0 } initial) return null;

        var swaps = new List<(string Slot, string Item, LoadoutPick Pick)>();
        foreach (var slot in input.Slots)
        {
            string key = slot.SlotId;
            if (key is CombatOptimizer.WeaponSlotId or "MelvorBase:Ammo" or "MelvorBase:Offhand" ||
                input.Pinned.ContainsKey(key) || !basis.Equipment.ContainsKey(key)) continue;
            foreach (var id in slot.Pool)
            {
                if (basis.Equipment.Values.Contains(id) || pool.GetInfo(id) is not { Occupies.Count: 0 } ||
                    input.Copies?.GetValueOrDefault(id, 1) <= 0) continue;
                swaps.Add((key, id, basis with { Equipment = new Dictionary<string, string>(basis.Equipment) { [key] = id } }));
            }
        }

        double Score(LoadoutPick p)
        {
            if (!CombatOptimizer.SpellUnlocked(input, player, p) || Evaluate(p) is not { } exposure)
                return double.PositiveInfinity;
            return exposure.Time / initial.Time + foodPerCombatHour * exposure.Damage / initial.Damage;
        }
        var values = new double[swaps.Count];
        Parallel.For(0, swaps.Count, new ParallelOptions { CancellationToken = cancel }, i => values[i] = Score(swaps[i].Pick));
        var order = Enumerable.Range(0, swaps.Count).Where(i => values[i] < 1 + foodPerCombatHour)
            .OrderBy(i => values[i]).ToArray();
        if (order.Length == 0) return null;
        var single = swaps[order[0]].Pick;
        var gear = new Dictionary<string, string>(basis.Equipment);
        var changed = new HashSet<string>();
        foreach (var i in order)
        {
            var swap = swaps[i];
            if (!gear.ContainsValue(swap.Item) && changed.Add(swap.Slot)) gear[swap.Slot] = swap.Item;
        }
        var joint = basis with { Equipment = gear };
        return changed.Count > 1 && Score(joint) < values[order[0]] ? joint : single;
    }
}
