// SPDX-License-Identifier: MIT
using Melvor.Core.Progress;

namespace Melvor.Calc;

public sealed partial class CombatEngine
{
    // Keep the weapon and its special attacks fixed. Anchor the normal-hit
    // cost to the ranked outfit's fight time, then price only the difference
    // between outfits. A pilot still has to verify the predicted gain.
    internal (double Rate, double Scale, bool Safe) EffectValue(LoadoutPick pick, double scale = 0)
    {
        var s = BaseFightStats();
        var p = s.P;
        var e = s.E;
        if (pick.EstimatedKph <= 0 || s.ImmuneE || s.HitPE <= 0 || p.DarknessPenalty >= CombatModel.MaxDarkness) return default;
        double direct = DirectTime(s, out double hits, out double mean);
        if (!double.IsFinite(direct) || hits <= 0) return default;
        if (scale == 0) scale = Math.Max(p.AttackInterval, 3600000 / pick.EstimatedKph - _respawnMs) / direct;
        double fight = direct * scale;
        int Damage(double raw, double extraTaken = 0) => (int)Math.Max(1, (int)raw * (1 + p.PercentDamageDealt)
            * (1 + e.PercentDamageTaken + s.FromPE + extraTaken) * (1 - s.ResPE) - e.Armour);

        double bonus = 0;
        if (s.ReflectP > 0 && !s.ImmuneP && fight >= e.AttackInterval)
        {
            var incoming = Incoming(s);
            if (incoming.DamagePerHit > 0)
                bonus += incoming.HitsPerMs * Damage(incoming.DamagePerHit * s.ReflectP);
        }

        // Ward blocks ticks until it has lost one charge per landed hit.
        double window = fight * Math.Max(0, 1 - e.MaxWard / hits);
        var applications = new Dictionary<EffectDef, double>();
        foreach (var a in _p.Triggers)
        {
            var d = a.Effect.Def;
            var t = a.Trigger;
            if (!a.ToTarget || d.Kind != EffectKind.DamageOverTime || d.ProcInterval <= 0 ||
                window <= d.ProcInterval || d.Damage is not { OfOther: false, Type: "MaxHit" or "DamageDealt" } ||
                t.Kind is not (TriggerKind.OnAttack or TriggerKind.WhenAttacked) || t.WasHit != true) continue;
            bool outgoing = t.Kind == TriggerKind.OnAttack;
            if (!outgoing && s.ImmuneP) continue;
            double rate = TriggerRate(outgoing ? PlayerAttackTable : EnemyAttackTable,
                outgoing ? s.HitPE : s.HitEP, outgoing ? p.AttackInterval : e.AttackInterval,
                t.Attacks == 1, t.Hits == 1) * Math.Clamp(a.Chance, 0, 1)
                * Math.Clamp(1 - CombatModel.EffectStat(e, s.Mods, "AvoidanceChance", d.Id), 0, 1);
            applications[d] = applications.GetValueOrDefault(d) + a.Effect.StacksOrDefault * rate;
        }
        foreach (var (d, rate) in applications)
        {
            var f = d.Damage!;
            // Average over application time. Late applications lose the last
            // ticks, and a full stack cannot restart its timer.
            double ticks = Math.Min(d.ProcCount, Math.Floor(window / d.ProcInterval));
            ticks *= 1 - (ticks + 1) * d.ProcInterval / (2 * window);
            double load = rate * ticks * d.ProcInterval;
            double stacks = d.MaxStacks == 1 ? load / (1 + load) : Math.Min(d.MaxStacks, load);
            double raw = f.Percent * (f.Type == "MaxHit" ? p.MaxHit : mean);
            bonus += stacks * Damage(raw, CombatModel.EffectStat(e, s.Mods, "PercentDamageTaken", d.Id))
                / d.ProcInterval * (window / fight);
        }
        double adjusted = fight / (1 + bonus * fight / e.MaxHitpoints);
        return (3600000 / (_respawnMs + adjusted), scale, new ScreenedPick(pick, DirectHits(s)).Class == "auto");
    }

    private static double TriggerRate(IReadOnlyList<(AttackDef Attack, double Chance)> table,
        double hit, double interval, bool first, bool once)
    {
        double events = 0;
        foreach (var (attack, chance) in table)
        {
            double h = attack.IsAvoidable ? hit : 1;
            events += chance * (first ? h : once ? 1 - Math.Pow(1 - h, attack.TotalHits) : h * attack.TotalHits);
            interval += chance * (attack.Hits.Sum(g => g.Count * g.Interval) - (attack.Hits.LastOrDefault()?.Interval ?? 0));
        }
        return events / interval;
    }
}

public sealed partial class LightSearch
{
    internal static LoadoutPick? EffectChallenger(OptimizerInput input, PreparedOptimizerPool pool,
        PlayerState player, LoadoutPick basis, ParallelOptions parallel)
    {
        if (input.Objective is not null || basis.EstimatedKph <= 0) return null;
        var swaps = new List<(string Slot, string Item)>();
        foreach (var slot in input.Slots)
        {
            string key = slot.SlotId;
            if (key is CombatOptimizer.WeaponSlotId or "MelvorBase:Ammo" ||
                input.Pinned.ContainsKey(key) || !basis.Equipment.ContainsKey(key)) continue;
            foreach (var id in slot.Pool)
            {
                if (pool.GetInfo(id) is not { Occupies.Count: 0 } info || input.Copies?.GetValueOrDefault(id, 1) <= 0 ||
                    basis.Equipment.Values.Contains(id)) continue;
                if (info.Mods.Entries.Any(m => m.Name == "PercentAttackReflect") ||
                    info.Mods.CombatEffects.Any(m => m.Modifier.TryGetProperty("Effect", out var effect) &&
                        CombatDefs.Of(input.Data).Configured(effect)?.Def.Kind == EffectKind.DamageOverTime))
                    swaps.Add((key, id));
            }
        }
        if (swaps.Count == 0) return null;
        var reference = new CombatEngine(CombatOptimizer.PickSetup(input, basis), 1).EffectValue(basis);
        if (reference.Rate <= 0) return null;

        (LoadoutPick Pick, double Rate, bool Safe) Price(IEnumerable<(string Slot, string Item)> changes)
        {
            var gear = new Dictionary<string, string>(basis.Equipment);
            foreach (var (key, id) in changes) gear[key] = id;
            var pick = basis with { Equipment = gear };
            if (!CombatOptimizer.SpellUnlocked(input, player, pick)) return (pick, 0, false);
            var value = new CombatEngine(CombatOptimizer.PickSetup(input, pick), 1).EffectValue(pick, reference.Scale);
            return (pick with { EstimatedKph = basis.EstimatedKph * value.Rate / reference.Rate }, value.Rate, value.Safe);
        }

        var values = new (LoadoutPick Pick, double Rate, bool Safe)[swaps.Count];
        Parallel.For(0, swaps.Count, parallel, i => values[i] = Price([swaps[i]]));
        var gains = Enumerable.Range(0, swaps.Count).Where(i => values[i].Rate > reference.Rate)
            .OrderByDescending(i => values[i].Rate).ToArray();
        var best = gains.Select(i => values[i]).FirstOrDefault(v => v.Safe);
        var combined = gains.Select(i => swaps[i]).DistinctBy(x => x.Slot).DistinctBy(x => x.Item).ToArray();
        if (combined.Length > 1)
        {
            var joint = Price(combined);
            if (joint.Safe && joint.Rate > Math.Max(best.Rate, reference.Rate)) best = joint;
        }
        return best.Pick;
    }
}
