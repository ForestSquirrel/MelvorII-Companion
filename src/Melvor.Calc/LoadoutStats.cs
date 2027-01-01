// SPDX-License-Identifier: MIT
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record QueueStats(int GearHits, int PlayerHits, int EnemyHits, int AcrossTargets, int Computed);

// One pool, one immutable player snapshot. Direct-mapped slots bound retention.
// Races can evict an entry, but reads see only complete immutable values.
internal sealed class LoadoutStats(PreparedOptimizerPool pool)
{
    private sealed record Gear(string? Stance, string? Spell, KeyValuePair<string, string>[] Items, CombatantSetup Setup);
    private sealed record Stats(int Target, string Evasion, string Protection, ModifierEntry[] Bonuses, CombatantStats Value);
    private readonly Gear?[] _gear = new Gear[1024];
    private readonly Stats?[] _players = new Stats[4096], _enemies = new Stats[256];
    private static readonly ModifierSet Empty = new();
    private static readonly string Player = ModifierSet.ComponentKey(CombatFight.Entity, "Player");
    private static readonly string Enemy = ModifierSet.ComponentKey(CombatFight.Entity, "Enemy");
    private int _target, _gearHits, _playerHits, _enemyHits, _across, _computed;

    internal void Begin()
    {
        _target++;
        _gearHits = _playerHits = _enemyHits = _across = _computed = 0;
    }

    internal QueueStats Counts => new(_gearHits, _playerHits, _enemyHits, _across, _computed);

    // PlayerSetup sums items in enumeration order and applies the stance and spell.
    // Prayers and tools are resolved separately in the current modifier set.
    internal CombatantSetup Basis(CombatLoadout loadout)
    {
        var hash = new HashCode();
        hash.Add(loadout.StanceId);
        hash.Add(loadout.SpellId);
        foreach (var item in loadout.Equipment) hash.Add(item.Value);
        ref var slot = ref _gear[hash.ToHashCode() & (_gear.Length - 1)];
        var entry = Volatile.Read(ref slot);
        if (entry is not null && entry.Stance == loadout.StanceId && entry.Spell == loadout.SpellId &&
            entry.Items.SequenceEqual(loadout.Equipment))
        {
            Interlocked.Increment(ref _gearHits);
            return entry.Setup;
        }
        var setup = CombatFight.PlayerSetup(pool.Data, pool.Levels, loadout, Empty, 0);
        Volatile.Write(ref slot, new Gear(loadout.StanceId, loadout.SpellId, loadout.Equipment.ToArray(), setup));
        return setup;
    }

    // ComputeFast reads local Character stats only. Preserve every potentially
    // applicable entry in order, even when two bonuses have the same stat name.
    // Target modifiers, damage, survival and the objective still use this fight.
    internal CombatantStats Compute(CombatantSetup setup, string evasion, string protection)
    {
        bool player = setup.Component == "Player";
        var entries = setup.Mods.Entries;
        string opposite = player ? Enemy : Player;
        var hash = new HashCode();
        hash.Add(setup.BaseStats);
        hash.Add(setup.StanceId);
        hash.Add(setup.AreaDarkness);
        hash.Add(evasion);
        hash.Add(protection);
        int count = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            var m = entries[i];
            if (!Included(m, opposite)) continue;
            count++;
            hash.Add(m.Name);
            hash.Add(m.Value);
            hash.Add(m.Context.Count);
        }
        var table = player ? _players : _enemies;
        ref var slot = ref table[hash.ToHashCode() & (table.Length - 1)];
        var prior = Volatile.Read(ref slot);
        if (prior is not null && prior.Evasion == evasion && prior.Protection == protection &&
            prior.Value.Setup == (setup with { Mods = Empty }) && count == prior.Bonuses.Length &&
            Matches(entries, prior.Bonuses, opposite))
        {
            if (player) Interlocked.Increment(ref _playerHits);
            else Interlocked.Increment(ref _enemyHits);
            if (prior.Target != _target) Interlocked.Increment(ref _across);
            return prior.Value with { Setup = setup };
        }
        Interlocked.Increment(ref _computed);
        var stats = CombatModel.ComputeFast(pool.Data, setup, evasion, setup.DamageTypeId, protection);
        // Keep only the relevant bonuses. Never retain the whole fight's modifiers.
        var value = stats with { Setup = setup with { Mods = Empty } };
        Volatile.Write(ref slot, new Stats(_target, evasion, protection, entries.Where(m => Included(m, opposite)).ToArray(), value));
        return stats;
    }

    internal static bool AffectsPlayer(ModifierEntry m) => Included(m, Enemy);
    internal static bool AffectsEnemy(ModifierEntry m) => Included(m, Player);

    private static bool Included(ModifierEntry m, string opposite) =>
        m.StatsType == CombatModel.CharacterStats && !m.IsGlobal && m.Unevaluated is null &&
        m.FromContext is null && !m.Context.Contains(opposite);

    private static bool Matches(IReadOnlyList<ModifierEntry> entries, ModifierEntry[] bonuses, string opposite)
    {
        int j = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            var m = entries[i];
            if (!Included(m, opposite)) continue;
            if (j == bonuses.Length) return false;
            var b = bonuses[j++];
            if (!ReferenceEquals(b, m) && (b.Name != m.Name || b.Value != m.Value || !b.Context.SetEquals(m.Context)))
                return false;
        }
        return j == bonuses.Length;
    }

    // One sequential scorer, typically many player changes against the same
    // opponent. Compare the last value directly without hashing or sharing it.
    internal sealed class LastEnemy(PreparedOptimizerPool pool)
    {
        private Stats? _last;
        internal CombatantStats? Value => _last?.Value;

        internal CombatantStats Compute(CombatantSetup setup, string evasion, string protection)
        {
            var entries = setup.Mods.Entries;
            var key = setup with { Mods = Empty };
            if (_last is { } prior && prior.Evasion == evasion && prior.Protection == protection &&
                prior.Value.Setup == key && Matches(entries, prior.Bonuses, Player))
                return prior.Value with { Setup = setup };

            var stats = CombatModel.ComputeFast(pool.Data, setup, evasion, setup.DamageTypeId, protection);
            _last = new Stats(0, evasion, protection, entries.Where(m => Included(m, Player)).ToArray(), stats with { Setup = key });
            return stats;
        }
    }
}
