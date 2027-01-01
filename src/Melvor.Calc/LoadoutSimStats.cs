// SPDX-License-Identifier: MIT
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed partial class CombatEngine
{
    // Restricted to one fixed-loadout search trial. A new combination of
    // effects often changes one fighter's stats and leaves the other alone.
    private TrialStats? _trialStats;

    internal void ReuseTrialStats() => _trialStats = new TrialStats(this);

    private sealed class TrialStats(CombatEngine engine)
    {
        private sealed record Bonuses(string Name, ModifierSet Mods, bool Player, bool Enemy);
        private readonly Dictionary<(string Key, double Multiplier), Bonuses> _bonuses = [];
        private readonly Dictionary<(int Prefix, ModifierSet Next), int> _sequences = [];
        private readonly Dictionary<(string Stance, bool Fighting, bool Player, int Sequence), CombatantStats> _stats = [];
        private CombatantSetup? _player;
        internal readonly List<Effect> Active = [];
        internal readonly List<string> Names = [];
        internal string Name(Effect effect) => Get(effect).Name;

        // Intern ordered sequences, preserving both multiplicity and floating
        // point addition order. Zero represents no applicable effects.
        private int Append(int prefix, ModifierSet mods)
        {
            var key = (prefix, mods);
            if (!_sequences.TryGetValue(key, out int id)) _sequences[key] = id = _sequences.Count + 1;
            return id;
        }

        private Bonuses Get(Effect effect)
        {
            var key = (effect.Key, effect.ModMult);
            if (_bonuses.TryGetValue(key, out var value)) return value;
            var basis = engine._ctx.Base;
            var mods = new ModifierSet { LevelOf = basis.LevelOf, Guild = basis.Guild };
            AddEffectMods(mods, effect);
            // Inspect the resolved contexts. A modifier can affect either
            // fighter regardless of which one is carrying the effect.
            return _bonuses[key] = new($"{effect.Key}×{effect.ModMult}", mods,
                mods.Entries.Any(LoadoutStats.AffectsPlayer), mods.Entries.Any(LoadoutStats.AffectsEnemy));
        }

        internal (CombatantStats Player, CombatantStats Enemy) Compute(ModifierSet mods, List<Effect> effects)
        {
            if (_stats.Count > 1024 || _sequences.Count > 4096 || _bonuses.Count > 1024)
            {
                _stats.Clear();
                _sequences.Clear();
                _bonuses.Clear();
            }
            int player = 0, enemy = 0;
            foreach (var effect in effects)
            {
                var bonus = Get(effect);
                mods.AddEntries(bonus.Mods);
                if (bonus.Player) player = Append(player, bonus.Mods);
                if (bonus.Enemy) enemy = Append(enemy, bonus.Mods);
            }

            string stance = engine._enemyStance;
            bool fighting = engine._state == State.Fighting;
            _player ??= CombatFight.PlayerSetup(engine._data, engine._levels, engine._loadout, mods, engine.Darkness);
            var pSetup = _player with { Mods = mods };
            var eSetup = CombatFight.EnemySetup(engine._ctx.Enemy, stance, mods);
            if (!_stats.TryGetValue((stance, fighting, true, player), out var p))
                _stats[(stance, fighting, true, player)] = p = CombatModel.ComputeFast(engine._data, pSetup, stance);
            else p = p with { Setup = pSetup };
            if (!_stats.TryGetValue((stance, fighting, false, enemy), out var e))
                _stats[(stance, fighting, false, enemy)] = e = CombatModel.ComputeFast(engine._data, eSetup, pSetup.StanceId);
            else e = e with { Setup = eSetup };
            return (p, e);
        }
    }
}
