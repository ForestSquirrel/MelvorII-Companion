// SPDX-License-Identifier: MIT
using System.Numerics;
using static Melvor.Calc.CombatOptimizer;

namespace Melvor.Calc;

public sealed record PoolCut(int Pass, string Slot, string? Item, string Reason, string? ReplacedBy = null);
public sealed record EquipmentBranch(string? RequiredAmmo, IReadOnlyList<string> Blocked, string DamageType,
    IReadOnlyList<string> Spells, string Before, string Compatible, string After, IReadOnlyDictionary<string, List<string?>> Choices,
    IReadOnlyList<string> Sets, IReadOnlyList<PoolCut> Cuts, string? Conflict, SetFrontier? Joint);
public sealed record LoadoutFrontier(string Before, string Compatible, string After, IReadOnlyList<EquipmentBranch> Branches,
    IReadOnlyList<SlotReduction> ToolbeltLocks);

/// <summary>Inspect the equipment domains before any scoring. Work from raw owned slots,
/// since the shared optimizer pool has already pruned some items without checking copies.</summary>
public static partial class CombatOptimizer
{
    /// <summary>Filter before preparing the player and checking weapon-dependent
    /// spell unlocks. A skill may have stances in several combat styles.</summary>
    public static OptimizerInput RestrictWeapons(OptimizerInput input, TrainingObjective? objective = null)
    {
        if (input.Stance is null && input.Style is null && objective?.StanceSkills.Any() != true) return input;
        var meta = CombatMeta.Of(input.Data);
        var allowed = meta.StanceList.Where(s => (input.Stance is null || s.Id == input.Stance) &&
            (input.Style is null || s.StyleId == input.Style) && objective?.Allows(input.Data, s.Id) != false)
            .Select(s => s.Id).ToHashSet();
        if (allowed.Count == 0) throw new ArgumentException("No stance matches this style and training request.");
        bool Fits(string? id)
        {
            var worn = new Dictionary<string, string>();
            if (id is not null) worn[WeaponSlotId] = id;
            return CombatFight.Stances(input.Data, new(worn, null, null, [], null)).Any(allowed.Contains);
        }
        if (input.Pinned.TryGetValue(WeaponSlotId, out var pin) && !Fits(pin))
            throw new ArgumentException("The pinned weapon cannot use the requested stance or style.");
        return input with { Slots = input.Slots.Select(s => s.SlotId == WeaponSlotId
            ? s with { Pool = s.Pool.Where(Fits).ToArray() } : s).ToArray() };
    }

    public static LoadoutFrontier InspectPools(OptimizerInput input, bool softLocks = false, bool joint = false)
        => InspectPools(input, PreparedOptimizerPool.Build(input), PreparedFight.Build(input.Data, input.Enemy, input.Area),
            softLocks, joint, distinguishAmmo: false);

    private static LoadoutFrontier InspectPools(OptimizerInput input, PreparedOptimizerPool pool, PreparedFight fight,
        bool softLocks, bool joint, bool distinguishAmmo, HashSet<string>? presence = null, bool resolveTask = false, bool filterUnused = false)
    {
        if (input.Mix is not null || fight.IsDungeon || input.Stance is null ||
            input.Objective is not null || input.BigHitAt is not null || input.ExploreEvades)
            throw new ArgumentException("Choose one enemy and stance for equipment analysis.");
        if (!pool.Meta.Stances.TryGetValue(input.Stance, out var stance) || !pool.Meta.Styles.ContainsKey(stance.StyleId))
            throw new ArgumentException($"Unknown attack stance '{input.Stance}'.");
        var tools = new List<SlotReduction>();
        if (softLocks) LoadoutReduction.SuggestCounters(pool, fight, new(input.Pinned), tools);
        var slots = input.Slots.Where(s => IsGearKey(s.SlotId)).ToDictionary(s => s.SlotId,
            s => s.Pool.Distinct().Cast<string?>().Append(null).ToList());
        foreach (var (slot, pin) in input.Pinned.Where(p => IsGearKey(p.Key))) slots[slot] = [pin];
        slots.TryAdd(WeaponSlotId, [null]);

        // Split only on properties that change the feasible domains or damage context.
        var branches = new List<EquipmentBranch>();
        foreach (var family in slots[WeaponSlotId].Select(id => (Id: id, Options: pool.WeaponOptions(id)))
            .Where(w => w.Options.Stances.Contains(stance.Id)).GroupBy(w => w.Options.Family, w => w.Id))
        {
            var choices = slots.ToDictionary(x => x.Key, x => new List<string?>(x.Value));
            choices[WeaponSlotId] = [.. family];
            branches.Add(new EquipmentDomains(input, pool, fight, family.Key, choices, presence).Reduce(softLocks, joint, distinguishAmmo, resolveTask, filterUnused));
        }
        string Sum(Func<EquipmentBranch, string> select) =>
            branches.Aggregate(BigInteger.Zero, (n, b) => n + BigInteger.Parse(select(b))).ToString();
        return new(Sum(b => b.Before), Sum(b => b.Compatible), Sum(b => b.After), branches, tools);
    }
}

internal sealed record WeaponFamily(string? Required, string? SelfAmmo, string Occupied, string Damage, string Elements);

internal sealed class EquipmentDomains(OptimizerInput input, PreparedOptimizerPool pool, PreparedFight fight,
    WeaponFamily family, Dictionary<string, List<string?>> slots, HashSet<string>? presence)
{
    private readonly List<PoolCut> _cuts = [];
    private readonly string[] _blocked = family.Occupied.Split(',', StringSplitOptions.RemoveEmptyEntries);
    private int _pass;

    private BigInteger Product() => slots.Values.Aggregate(BigInteger.One, (n, choices) => n * choices.Count);

    private void Remove(string slot, string? id, string reason, string? replacement = null)
    {
        if (slots[slot].Remove(id)) _cuts.Add(new(_pass, slot, id, reason, replacement));
    }

    internal EquipmentBranch Reduce(bool softLocks, bool joint, bool distinguishAmmo, bool resolveTask, bool filterUnused)
    {
        var before = Product().ToString();
        string compatible = "0";
        var spells = SpellsFor(input.Data, slots[WeaponSlotId][0], input.Stance!, input.Spells);
        var active = new List<string>();
        var tiers = new List<(CombatMeta.SetBonusDef Set, int Count)>();
        EquipmentBranch Result(string? conflict = null, SetFrontier? sets = null)
        {
            BigInteger after = conflict is null ? Product() : 0;
            if (sets is not null) after = after / sets.Before * sets.Rows.Length;
            return new(family.Required, _blocked, family.Damage, spells, before, compatible,
                after.ToString(), slots, active, _cuts, conflict, sets);
        }

        var stats = new EquipmentProjection(input, pool, fight, family, slots, presence);
        if (stats.UsesSpells && spells.Count == 0) return Result("No usable spell for this weapon family.");
        var need = family.Required == family.SelfAmmo ? null : family.Required;
        foreach (var (slot, choices) in slots)
        {
            foreach (var id in choices.OfType<string>().Where(id => Copies(id) <= 0).ToArray())
                Remove(slot, id, "no copies");
            if (slot == WeaponSlotId) continue;
            foreach (var id in choices.OfType<string>().ToArray())
            {
                if (_blocked.Contains(slot)) Remove(slot, id, "occupied by weapon");
                else if (pool.GetInfo(id)?.AmmoType is { } type && type != need) Remove(slot, id, "incompatible ammo");
            }
        }

        // Every changing pass removes at least one choice. Recompute support from the
        // surviving domains so a forced item can invalidate a set in another slot.
        int last;
        do
        {
            last = _cuts.Count;
            _pass++;
            if (need is not null)
            {
                bool Fits(string? id) => id is not null && pool.GetInfo(id)?.AmmoType == need;
                var sources = slots.Where(s => s.Key != WeaponSlotId && s.Value.Any(Fits)).ToList();
                if (sources.Count == 0) return Result($"No compatible {need}.");
                if (sources.Count == 1)
                    foreach (var id in sources[0].Value.Where(id => !Fits(id)).ToArray())
                        Remove(sources[0].Key, id, "required ammo");
            }

            var fixedItems = slots.Values.Where(d => d.Count == 1).Select(d => d[0]).OfType<string>().CountBy(id => id).ToDictionary();
            foreach (var (id, count) in fixedItems)
            {
                if (count > Copies(id)) return Result($"Insufficient copies of {id}.");
                if (count == Copies(id))
                    foreach (var slot in slots.Where(x => x.Value.Count > 1).Select(x => x.Key))
                        Remove(slot, id, "all copies reserved");
            }
            if (slots.FirstOrDefault(x => x.Value.Count == 0).Key is { } empty) return Result($"No choice for {empty}.");
            if (_pass == 1) compatible = Product().ToString();

            active.Clear();
            tiers.Clear();
            var protectedItems = new HashSet<string>();
            foreach (var set in pool.PossibleSets)
            {
                foreach (var (count, mods) in set.Tiers)
                {
                    if (!stats.Relevant(mods) || !Reachable(set.Items, count)) continue;
                    active.Add($"{set.Id}/{count}");
                    tiers.Add((set, count));
                    protectedItems.UnionWith(set.Items);
                }
            }

            foreach (var (slot, choices) in slots.Where(x => x.Value.Count > 1))
            {
                // Different ammunition (including thrown weapons) draws on different bank stacks.
                var comparable = choices.Where(id => !protectedItems.Contains(id ?? "") &&
                    !(distinguishAmmo && id is not null && pool.GetInfo(id)?.AmmoType is not null) &&
                    stats.Comparable(slot, id, resolveTask)).ToList();
                // Only discard an inert item if the empty slot is still feasible.
                // Set members, consumables, special effects and unknown axes stay.
                if (filterUnused && slot != WeaponSlotId && comparable.Contains(null) && !stats.PresenceMatters(slot))
                {
                    foreach (var id in comparable.OfType<string>().Where(stats.Inert).ToArray())
                    {
                        Remove(slot, id, "unused for stance");
                        comparable.Remove(id);
                    }
                }
                foreach (var a in comparable)
                    foreach (var b in comparable)
                    {
                        if (a == b || !choices.Contains(b) || !Spare(slot, b)) continue;
                        if (!stats.Dominates(slot, b, a)) continue;
                        Remove(slot, a, "Pareto", b);
                        break;
                    }
                if (softLocks && slot != WeaponSlotId && choices.Count > 1 && choices.All(comparable.Contains)
                    && choices.OfType<string>().All(stats.Plain))
                {
                    var offensive = choices.OfType<string>().Where(stats.DamageBonus).ToList();
                    if (offensive.Count == 1 && Spare(slot, offensive[0]))
                        foreach (var a in choices.Where(id => id != offensive[0]).ToArray())
                            Remove(slot, a, "soft · only damage bonus", offensive[0]);
                }
            }
        } while (last != _cuts.Count);
        return Result(sets: joint ? SetFrontier.Build(slots, stats, tiers) : null);
    }

    private long Copies(string id) => pool.Copies?.GetValueOrDefault(id, 0) ?? long.MaxValue;

    // A replacement must remain possible even when every other compatible slot uses it.
    private bool Spare(string slot, string? id) => id is null || pool.EnoughForAllSlots(id) ||
        Copies(id) > slots.Count(s => s.Key != slot && s.Value.Contains(id));

    // Count distinct pieces in distinct slots, including pinned pieces. A repeated
    // ring cannot satisfy two tiers even if two copies are available.
    private bool Reachable(HashSet<string> set, int count)
    {
        var candidates = slots.Values.Select(d => d.OfType<string>().Where(set.Contains).ToList())
            .Where(d => d.Count > 0).ToList();
        var used = new HashSet<string>();
        bool Match(int start)
        {
            if (used.Count >= count) return true;
            for (int i = start; i <= candidates.Count - (count - used.Count); i++)
                foreach (var id in candidates[i])
                {
                    if (!used.Add(id)) continue;
                    if (Match(i + 1)) return true;
                    used.Remove(id);
                }
            return false;
        }
        return Match(0);
    }
}
