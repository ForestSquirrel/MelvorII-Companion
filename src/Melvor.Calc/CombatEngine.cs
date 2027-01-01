// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Calc;

/// <summary>Food for a combat run: how many (null: unlimited) and the modifiers without it (when it runs out).</summary>
public sealed record CombatFood(string ItemId, long? Count, ModifierSet ModsWithout);

/// <summary>Rune or ammo use per attack turn / attack.</summary>
public sealed record CombatCost(string ItemId, int Quantity);

/// <summary>
/// Everything one combat run needs. <see cref="PlayerMods"/>: the player's modifiers (food bonuses included).
/// A Dungeon as <see cref="Area"/> fights its waves in order (Enemy is ignored). <see cref="Supplies"/>:
/// runes, ammo and equipped combat potions on hand (null: unlimited). <see cref="Toolbelt"/>: the combat
/// toolbelt (slot → item) whose consumables are spent by their ConsumesOn triggers (as are worn stackable
/// items such as lit lanterns); their bonuses must already be in <see cref="PlayerMods"/>.
/// </summary>
public sealed record CombatSetupInput(
    GameData Data, IReadOnlyDictionary<string, int> Levels, CombatLoadout Loadout, ModifierSet PlayerMods,
    GameObject Enemy, GameObject? Area, CombatFood? Food, string? ImbuementId = null,
    IReadOnlyDictionary<string, long>? Supplies = null, IReadOnlyDictionary<string, string>? Toolbelt = null,
    IReadOnlyDictionary<string, int>? SlayerKillsLeft = null, int? BigHitAt = null);

/// <summary>Totals of a combat run (counts, damage by cause, resources, XP, drops, effect uptime).</summary>
public sealed class CombatTally
{
    public long Ticks, FightTicks, Kills, Deaths, Events, Dungeons;
    public long PlayerTurns, PlayerAttacks, PlayerHits, EnemyTurns, EnemyAttacks, EnemyHits, PlayerStunnedTurns, EnemyStunnedTurns;
    public double FoodEaten, FoodHealed, PrayerPoints, PrayerXp;
    public long PrayerBasePoints;
    /// <summary>Slayer task progress made (kills on a task, 2 on a doubling roll).</summary>
    public long SlayerTaskKills;
    /// <summary>
    /// Damage the player dealt in one go of at least <see cref="CombatSetupInput.BigHitAt"/> (what the enemy lost, so capped
    /// by its HP left), as SingleHitDamageGoal counts them; 0 when no threshold is set.
    /// </summary>
    public long BigHits;
    // Only requested for the final loadouts of combat tasks. One roll may clear several thresholds.
    internal Dictionary<int, long>? HitsByDamage;
    internal List<(string Enemy, long Ticks)>? BossKills;
    /// <summary>Player-sourced loss of enemy HP, including effects and reflect. Ward damage is a separate event.</summary>
    public long EnemyHpDamage;
    // Mastery Guild events require the player as source and the enemy as target.
    internal long EnemyWardReduction, EnemyBleedDamage, EnemyStuns, StolenHp;
    internal GuildFightRates GuildRates(double hours) => new(FoodHealed / hours, StolenHp / hours,
        EnemyBleedDamage / hours, EnemyStuns / hours, EnemyWardReduction / hours);
    public readonly Dictionary<string, double> DamageDealt = new(StringComparer.Ordinal);
    public readonly Dictionary<string, double> DamageTaken = new(StringComparer.Ordinal);
    public readonly Dictionary<string, double> Healed = new(StringComparer.Ordinal);
    public readonly Dictionary<string, double> Xp = new(StringComparer.Ordinal);
    public readonly Dictionary<string, double> Drops = new(StringComparer.Ordinal);
    /// <summary>
    /// What the rolls in <see cref="Drops"/> are worth on average (each roll's chance × mean quantity × doubling): no luck in
    /// it, so a short run's rate of a rare drop is its drop rate, not the few it happened to roll (see <see cref="RunSummary.DropsPerHour"/>).
    /// </summary>
    public readonly Dictionary<string, double> ExpectedDrops = new(StringComparer.Ordinal);
    /// <summary>How many kills dropped each item (not the quantity).</summary>
    public readonly Dictionary<string, long> DropEvents = new(StringComparer.Ordinal);
    public readonly Dictionary<string, double> Used = new(StringComparer.Ordinal);
    /// <summary>When (hours) each limited item ran out: food, potions, runes, ammo. Their rates are per hour they lasted.</summary>
    public readonly Dictionary<string, double> RanOut = new(StringComparer.Ordinal);
    /// <summary>Effect applications: "player:MelvorBase:Bleed" = on the player.</summary>
    public readonly Dictionary<string, long> Applied = new(StringComparer.Ordinal);
    /// <summary>Ticks each effect was active, same keys.</summary>
    public readonly Dictionary<string, long> Uptime = new(StringComparer.Ordinal);
    public readonly Dictionary<string, long> EnemyAttackUse = new(StringComparer.Ordinal);
    public readonly Dictionary<string, long> PlayerAttackUse = new(StringComparer.Ordinal);
    public int MaxHitTaken;
    public double Hours => Ticks / CombatEngine.TicksPerHour;

    internal string? OutOfSuppliesHint(CombatEngine e) => e.OutOfSupplies ? e.OutOfSuppliesReason : null;

    internal static void Add(Dictionary<string, double> totals, string key, double amount)
    {
        if (amount == 0) return;
        ref double value = ref CollectionsMarshal.GetValueRefOrAddDefault(totals, key, out _);
        value += amount;
    }

    internal static void Count(Dictionary<string, long> totals, string key, long amount = 1)
    {
        ref long value = ref CollectionsMarshal.GetValueRefOrAddDefault(totals, key, out _);
        value += amount;
    }
}

/// <summary>
/// The game's combat loop, tick by tick (CombatEntity.Tick: effects, player, enemy, death checks, then
/// the spawn/fight state machine), ported from the 0.11.6 code:
/// <list type="bullet">
/// <item>Turns (CharacterComponent.TurnAction): an attack turn waits the attack interval, then does each
/// hit of the rolled attack Interval ms apart; a stun replaces the turn (its own interval, then the
/// stun ends); turn-ending fires TurnEnded, which effects count.</item>
/// <item>Hits (PerformAttack): pre-hit effects, the hit roll, damage formulas, crit, negation, damage
/// modifiers, ward (−% while it lasts, 1 point per hit) and armour (until a hit at least as big
/// breaks it), lifesteal, reflect, on-hit effects, then the Attacked/Defended events (triggers,
/// charging and counting effects, XP, ammo).</item>
/// <item>Effects (ActiveCombatEffect types): DoTs on their own timers, turn-counted, stacking,
/// end-of-turn damage/healing, random magnitude, attack charging and counting, stuns with their
/// removal effects, avoidance (immunity), ward blocking negative effects.</item>
/// <item>Auto-eat (FoodComponent.AutoEat) when a hit leaves HP at or under the threshold; death at 0.</item>
/// </list>
/// The loop jumps straight to the next timer that runs out; nothing happens in between, so this is
/// the same as stepping every tick.
/// </summary>
public sealed partial class CombatEngine
{
    public const double TicksPerSecond = 60;
    public const double TickMs = 1000 / TicksPerSecond;
    public const double TicksPerHour = TicksPerSecond * 3600;
    private static int Ticks(double ms) => Math.Max(1, (int)Math.Round(ms / TickMs));

    private enum TurnKind { Idle, Attack, Stunned }
    private enum State { Idle, Spawning, Fighting }

    private sealed class Turn(TurnKind kind)
    {
        public readonly TurnKind Kind = kind;
        public AttackDef? Attack;
        public EffectDef? StunEffect;
        public int StunTurns;
        public int HitIndex, HitCount, TotalAttacks, TotalHits, HitTicks;
        public bool IsExecuting, IsFinished, IsExited;
        public int Priority => Kind switch { TurnKind.Idle => 0, TurnKind.Stunned => 1, _ => 2 };
    }

    // The game snapshots the active effects separately for each fighter.
    // Turn and attack handlers can also unsubscribe or add another handler.
    // Keep the membership of the current event fixed, but let a nested or
    // later event see changes immediately. The Effect instances stay live.
    private sealed class EffectList
    {
        private readonly List<Effect> _items = [];
        private Effect[]? _snapshot = [];
        public Effect[] Snapshot => _snapshot ??= _items.ToArray();

        public void Add(Effect effect)
        {
            _items.Add(effect);
            _snapshot = null;
        }

        public bool Remove(Effect effect)
        {
            if (!_items.Remove(effect)) return false;
            _snapshot = null;
            return true;
        }

        public void Clear()
        {
            _items.Clear();
            _snapshot = [];
        }

        public Effect? Find(EffectDef def)
        {
            foreach (var e in _items)
                if (e.Def == def) return e;
            return null;
        }
    }

    private sealed class Fighter(bool isPlayer)
    {
        public readonly bool IsPlayer = isPlayer;
        public string Side => IsPlayer ? "player" : "enemy";
        public Fighter Other = null!;
        public int Hp, Ward;
        public bool ArmourBroken, IsDying, IsAttacking, HasTarget;
        public Turn Current = new(TurnKind.Idle);
        public Turn? Next;
        public int TurnTicks;
        public int LastAttackDamage;
        public readonly EffectList Effects = new();
        public readonly EffectList TurnEndedSubs = new(), FightEndedSubs = new(), AttackedSubs = new(), DefendedSubs = new();
        public List<(AttackDef Attack, double Chance)> Attacks = [];
        public EffectApplier[] Triggers = [];
        public string DamageType = "MelvorBase:Normal";
    }

    private sealed class Effect(EffectDef def, Fighter target, Fighter source)
    {
        public readonly EffectDef Def = def;
        public readonly Fighter Target = target, Source = source;
        public int Stacks, TurnsLeft, Procs, ProcTicks, DamagePerProc, AttacksLeft;
        public bool AppliedDuringTurn, Active = true;
        public double ModMult; // > 0: its modifiers are on
        public string DamageType = "MelvorBase:Normal";
        public readonly string Key = $"{target.Side}:{def.Id}";
    }

    /// <summary>Stats for one combination of active effect modifiers (cached: effects come and go often).</summary>
    private sealed class StatState
    {
        public required ModifierSet Mods;
        public required CombatantStats P, E;
        public double HitPE, HitEP, ResPE, ResEP, ResPP, ResEE, FromPE, FromEP, FromAtkPE, FromAtkEP, ReflectP, ReflectE, DoubleWardP, DoubleWardE;
        public bool ImmuneE, ImmuneP; // E immune to P's attacks / P immune to E's
        public readonly Dictionary<(bool Player, string Stat, string Effect), double> EffectStats = new();
    }

    /// <summary>What changes with the enemy: its stances, attacks, and the fight modifiers with its passives.</summary>
    private sealed class EnemyCtx
    {
        public required GameObject Enemy;
        public required IReadOnlyList<(string Stance, double Weight)> Stances;
        public required List<(AttackDef, double)> Attacks;
        public required string DamageType, Element;
        public required ModifierSet Base;
        public required EffectApplier[] PlayerTriggers, EnemyTriggers;
    }

    private readonly Dictionary<string, EnemyCtx> _ctxs = new(StringComparer.Ordinal);
    private EnemyCtx _ctx = null!;
    private bool _foodGone, _imbuementGone;
    private readonly GameObject? _dungeon;
    private readonly List<List<(GameObject Enemy, double Weight)>> _waves = [];
    private int _progress;
    private readonly Dictionary<string, long>? _supply;
    private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);
    private readonly GameData _data;
    private readonly CombatDefs _defs;
    private readonly CombatSetupInput _in;

    /// <summary>
    /// The loadout the fight's conditions see: the input's, minus the save's slayer tasks once they are done (the game
    /// gives the master a new random task, so "on a Slayer task" bonuses on this enemy end).
    /// </summary>
    private CombatLoadout _loadout;
    private readonly Random _rng;
    private readonly Fighter _p = new(true), _e = new(false);
    private readonly Fighter[] _fighters;
    private readonly List<Fighter> _effectOrder = [];
    private readonly Dictionary<(string Enemy, string Stance, bool Fighting, string Effects), StatState> _cache = new();
    private StatState _s = null!;
    private bool _dirty = true;
    private readonly string _playerStyle, _playerElement;
    private readonly Dictionary<string, int> _levels;
    private Dictionary<string, double>? _xpNow;
    private readonly Dictionary<string, string> _levelOfSkill = new(StringComparer.Ordinal);
    private State _state = State.Idle;
    private int _spawnTicks;
    private bool _spawnNextQueued;
    private string _enemyStance = "MelvorBase:Stab";
    private long _foodLeft;
    private readonly (int Heal, double Limit, double Preservation, double Threshold)? _food;
    private readonly List<PrayerCharge> _prayers = [];
    private readonly int _prayerBaseCost, _prayerActivationCost;
    private readonly double _prayerXpFlat, _prayerXpPct;

    internal PrayerUsage PrayerRates(double hours) =>
        new(_prayerBaseCost, _prayerActivationCost, Tally.PrayerBasePoints / hours, Tally.PrayerPoints / hours);
    /// <summary>
    /// A combat consumable: a toolbelt item (ActiveToolbeltSlot) or a worn stackable item (ActiveEquipmentSlot) spent
    /// by one of its ConsumesOn triggers: each activation, if its Conditions hold, rolls Chance then the slot's
    /// preservation, and spends one; at 0 it comes off and its bonuses end.
    /// </summary>
    private sealed record Consumable(string ItemId, bool Worn, string Trigger, double Chance, double Preservation, JsonElement Data);
    private readonly List<Consumable> _consumables = [];
    private GameObject? _enemyObj;
    /// <summary>Toolbelt items used up: their bonuses are gone (ActiveToolbeltSlot unequips at quantity 0).</summary>
    private readonly HashSet<string> _toolsGone = new(StringComparer.Ordinal);
    private readonly List<CombatCost> _runes = [], _imbuementRunes = [];
    private readonly double _runePreservation;
    private readonly (string Item, double Preservation)? _ammo;
    private readonly bool _usesSpells;
    private readonly List<(string Skill, double PerDamage, double Pct)> _xp = [];
    private readonly double _itemDoubling, _buriableDoubling, _currencyDoubling;
    private CombatDeathPenalty? _penalty;
    internal CombatChances Chances => new(Tally.Deaths / Math.Max(1e-9, Tally.Hours),
        Math.Clamp(_itemDoubling, 0, 1), Math.Clamp(_buriableDoubling, 0, 1), _dropsLoot)
    {
        Penalty = Tally.Deaths > 0 ? _penalty ??= CombatFight.DeathPenalty(_data, _loadout, _ctx.Base) : null,
    };
    private readonly Dictionary<(string? Master, int Hp), SlayerReward> _slayerRewards = [];
    // Only named assignments can be advanced by the world model. The simulator also has an unlimited toggle.
    internal IReadOnlyList<SlayerReward> SlayerRewards => _slayerRewards.Count == 0 ? [] :
        [.. _slayerRewards.Values.Where(r => r.Master.Length > 0)];
    /// <summary>Kills left on each master's task (the save's tasks end; absent: no end).</summary>
    private readonly Dictionary<string, int> _slayerLeft;
    private readonly bool _dropsLoot;
    private readonly int _respawnMs;
    private long _spawnTick;
    public CombatTally Tally { get; } = new();
    public List<SimLogEntry> Log { get; } = [];

    /// <summary>For tests: the loadout the fight's conditions see now, and the current enemy's fight modifiers.</summary>
    internal CombatLoadout FightLoadout => _loadout;
    internal ModifierSet FightMods => _ctx.Base;
    /// <summary>Bonuses with a condition the engine doesn't evaluate (left out).</summary>
    public IReadOnlyCollection<string> Skipped => _skipped;
    public bool OutOfFood => _food is not null && _foodLeft <= 0;
    public bool OutOfSupplies { get; private set; }
    /// <summary>Why the player can no longer attack (no ammo, out of runes).</summary>
    public string? OutOfSuppliesReason { get; private set; }
    public long Tick { get; private set; }
    internal int CurrentHitpoints => _p.Hp;
    internal int MaxHitpoints => _s.P.MaxHitpoints;
    internal CombatReplay Replay(double hours) => new(_in, Tally.Events / hours)
    {
        Ammo = _ammo?.Item, Runes = _runes, ImbuementRunes = _imbuementRunes,
        FirstMeal = FirstMeal(hours),
        PrayerActivation = _prayerActivationCost,
        Charges = _consumables.Count == 0 ? [] : [.. _consumables.Select(c => c.ItemId).Distinct(StringComparer.Ordinal)],
    };

    private CombatReplay.DelayedMeal? FirstMeal(double hours)
    {
        if (_food is not { } food || _in.Food is not { Count: null } meal || !(hours > 0) ||
            Tally.FoodHealed > 0 || Tally.FoodEaten > 0 || Tally.Deaths > 0 || CurrentHitpoints >= MaxHitpoints) return null;
        int threshold = (int)Math.Round(food.Threshold * MaxHitpoints);
        int count = Math.Max(1, (int)Math.Floor((food.Limit * MaxHitpoints - threshold) / food.Heal));
        return new(meal.ItemId, (MaxHitpoints - CurrentHitpoints) / hours, MaxHitpoints, threshold,
            count * food.Heal, food.Heal / (1 - Math.Min(food.Preservation, 0.95)));
    }
    private CombatSupplyTrace? _trace;

    // Changing fights can reduce the maximum. A larger maximum does not heal the player.
    internal CombatEngine(CombatSetupInput input, int seed, int hitpoints) : this(input, seed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(hitpoints, 1);
        _p.Hp = Math.Min(hitpoints, MaxHitpoints);
    }

    public CombatEngine(CombatSetupInput input, int? seed)
    {
        _in = input;
        _loadout = input.Loadout;
        _data = input.Data;
        _defs = CombatDefs.Of(_data);
        _rng = seed is { } s ? new Random(s) : new Random();
        _p.Other = _e; _e.Other = _p;
        _fighters = [_p, _e];
        _levels = new Dictionary<string, int>(input.Levels, StringComparer.Ordinal);
        foreach (var lvl in _data.OfType("CombatLevel"))
            if (lvl.Json.TryGetProperty("Component", out var lc) && ActionCtx.Str(lc, "Entity") is { } skillEntity) _levelOfSkill[skillEntity] = lvl.Id;
        _supply = input.Supplies is null ? null : new Dictionary<string, long>(input.Supplies, StringComparer.Ordinal);
        if (input.Area is { } ar && ar.Type == "Dungeon")
        {
            _dungeon = ar;
            if (ar.Json.TryGetProperty("Enemies", out var waves) && waves.ValueKind == JsonValueKind.Array)
                foreach (var wv in waves.EnumerateArray())
                {
                    var table = wv.TryGetProperty("Enemies", out var we) && we.ValueKind == JsonValueKind.Array
                        ? we.EnumerateArray().Select(x => (E: _data.Get("Enemy", ActionCtx.Str(x, "Enemy") ?? ""), W: ActionCtx.Num(x, "Weight")))
                            .Where(x => x.E is not null).Select(x => (x.E!, x.W)).ToList() : [];
                    for (int i = 0, n = Math.Max(1, (int)ActionCtx.Num(wv, "Count")); i < n && table.Count > 0; i++) _waves.Add(table);
                }
        }
        SwitchEnemy(_waves.Count > 0 ? _waves[0][0].Enemy : input.Enemy);
        _enemyStance = _ctx.Stances[0].Stance;
        var probe = CombatFight.PlayerSetup(_data, _levels, input.Loadout, _ctx.Base, 0);
        _playerStyle = _data.Get("AttackStance", probe.StanceId) is { } pst ? ActionCtx.Str(pst.Json, "CombatStyle") ?? "" : "";
        _playerElement = probe.ElementId;

        // Attack tables (NormalizeAttackChances: the default attack fills the rest, else normalised).
        _p.Attacks = PlayerTable(_data, _in.Loadout);
        var weapon = _data.Get("Item", input.Loadout.Equipment.GetValueOrDefault("MelvorBase:Weapon") ?? CombatFight.DefaultWeapon);
        var wcap = weapon is not null && weapon.Json.TryGetProperty("Capabilities", out var wc) && wc.ValueKind == JsonValueKind.Object
            && wc.TryGetProperty("MelvorBase:Weapon", out var w) ? w : default;
        if (wcap.ValueKind == JsonValueKind.Object && ActionCtx.Str(wcap, "DamageType") is { } pdt) _p.DamageType = pdt;

        var mods = _ctx.Base;
        var all = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Action") };
        _respawnMs = Math.Max((int)(3000 * (1 + mods.Query("MelvorBase:CombatAction", "PercentSpawnInterval", all).Total)
            + mods.Query("MelvorBase:CombatAction", "FlatSpawnInterval", all).Total), 250);

        // Food.
        if (input.Food is { } f && _data.Get("Item", f.ItemId) is { } food)
        {
            var (heal, limit, pres) = SurvivalInfo.FoodStats(input.PlayerMods, CombatFight.Entity, food);
            double threshold = SurvivalInfo.For(input.PlayerMods, CombatFight.Entity, 1, f.ItemId).Threshold;
            _food = (heal, limit, pres, threshold);
            _foodLeft = f.Count ?? long.MaxValue;
        }

        // Prayers: cost per attack turn of the player or the enemy (ConsumesOn AttackTurn).
        foreach (var pid in input.Loadout.Prayers)
            if (_data.Get("Prayer", pid) is { } pr && PrayerRules.Charge(pr, mods) is { Base: > 0 } charge)
            {
                _prayers.Add(charge);
                _prayerBaseCost += charge.Base;
                _prayerActivationCost += charge.Cost;
            }
        // Prayer XP (PrayerExperienceStats → ExperienceStats): the Prayer skill's XP, from the combat prayer component.
        var prayerXpCtx = new HashSet<string> { ModifierSet.ComponentKey("MelvorBase:Prayer", "Experience") };
        var prayerXpFrom = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Prayer") };
        _prayerXpFlat = mods.Query("MelvorBase:Experience", "FlatXPGained", prayerXpCtx, prayerXpFrom, "GlobalFlatXpGained").Total;
        _prayerXpPct = mods.Query("MelvorBase:Experience", "PercentXPGained", prayerXpCtx, prayerXpFrom, "GlobalPercentXpGained").Total;

        // Combat consumables (Toolbelt / Equipment capability ConsumesOn). Preservation comes from the toolbelt or
        // equipment stats, which the combat modifier set leaves out: the player's own set has them.
        var holders = (input.Toolbelt ?? new Dictionary<string, string>()).Select(kv => (Slot: kv.Key, Item: kv.Value, Worn: false))
            .Concat(input.Loadout.Equipment.Select(kv => (Slot: kv.Key, Item: kv.Value, Worn: true)));
        foreach (var (slotId, itemId, worn) in holders)
        {
            if (_data.Get("Item", itemId)?.Json is not { } ij || !ij.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object
                || !caps.TryGetProperty(worn ? "MelvorBase:Equipment" : "MelvorBase:Toolbelt", out var cap) || cap.ValueKind != JsonValueKind.Object) continue;
            if (!(cap.TryGetProperty("CanEquipQuantity", out var cq) && cq.ValueKind == JsonValueKind.True)) continue;
            if (!cap.TryGetProperty("ConsumesOn", out var triggers) || triggers.ValueKind != JsonValueKind.Array) continue;
            double pres = worn
                ? Math.Clamp(input.PlayerMods.Query("MelvorBase:Equipment", "PreservationChance",
                    new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Equipment"), $"Slot={slotId}", $"Item={itemId}" }).Total, 0, 1)
                : ToolbeltUse.Preservation(_data, input.PlayerMods, CombatFight.Entity, slotId, itemId);
            foreach (var t in triggers.EnumerateArray())
            {
                if (!t.TryGetProperty("Data", out var d) || d.ValueKind != JsonValueKind.Object) continue;
                if (!(d.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object && ActionCtx.Str(c, "Entity") == CombatFight.Entity)) continue;
                double chance = d.TryGetProperty("Chance", out var ch) && ch.ValueKind == JsonValueKind.Number ? ch.GetDouble() : 1;
                _consumables.Add(new Consumable(itemId, worn, (ActionCtx.Str(t, "Type") ?? "").Replace("MelvorBase:", ""), Math.Clamp(chance, 0, 1), pres, d.Clone()));
            }
        }

        // Spell runes (per attack turn), imbuement runes (per attack turn), ammo (per attack).
        string style = _data.Get("AttackStance", input.Loadout.StanceId ?? "")?.Json is { } sj ? ActionCtx.Str(sj, "CombatStyle") ?? "" : "";
        _usesSpells = _data.Get("CombatStyle", style)?.Json is { } styj && styj.TryGetProperty("UsesSpells", out var us) && us.ValueKind == JsonValueKind.True;
        if (_usesSpells && input.Loadout.SpellId is { } sid && _data.Get("MagicSpell", sid) is { } spell)
            _runePreservation = SpellCosts(spell, mods, _runes);
        if (CombatFight.ActiveImbuement(_data, input.Loadout, input.ImbuementId) is { } imb)
            foreach (var (item, qty) in Costs(imb.Json, "RuneCosts")) _imbuementRunes.Add(new CombatCost(item, qty));
        if (wcap.ValueKind == JsonValueKind.Object && ActionCtx.Str(wcap, "RequiredAmmoType") is { } ammoType)
        {
            string? ammo = input.Loadout.Equipment.Values.FirstOrDefault(id => _data.Get("Item", id)?.Json is { } ij
                && ij.TryGetProperty("Capabilities", out var ic) && ic.ValueKind == JsonValueKind.Object
                && ic.TryGetProperty("MelvorBase:Equipment", out var eq) && ActionCtx.Str(eq, "AmmoType") == ammoType);
            if (ammo is not null)
            {
                _ammo = (ammo, AmmoPreservation(ammoType, mods));
                // The game unequips the last arrow when the stack reaches zero.
                // A saved loadout alone cannot supply the first shot.
                if (_supply is not null && _supply.GetValueOrDefault(ammo) <= 0)
                    NoSupplies($"Out of {_data.Get("Item", ammo)?.DisplayName ?? ammo}");
            }
            else { OutOfSupplies = true; OutOfSuppliesReason = "No ammo for this weapon"; }
        }

        // XP per damage by skill, with XP modifiers (CombatExperienceStats).
        if (_data.Get("AttackStance", input.Loadout.StanceId ?? "") is { } so && so.Json.TryGetProperty("ExperienceGain", out var gains))
            foreach (var g in gains.EnumerateArray())
            {
                string? skill = g.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null;
                if (skill is null) continue;
                var ctx = new HashSet<string> { ModifierSet.ComponentKey(skill, "Experience") };
                var from = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "ExperienceGain"), $"CombatStyle={style}", $"AttackStance={so.Id}" };
                _xp.Add((skill, ActionCtx.Num(g, "ExperiencePerDamage"), mods.Query("MelvorBase:Experience", "PercentXPGained", ctx, from, "GlobalPercentXpGained").Total));
            }

        // Slayer tasks (SlayerTasksStats): the full player set, as the combat set leaves out SlayerTasks stats.
        _slayerLeft = new Dictionary<string, int>(input.SlayerKillsLeft ?? new Dictionary<string, int>(), StringComparer.Ordinal);

        var lootCtx = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Loot") };
        _itemDoubling = mods.Query("MelvorBase:CombatLoot", "ItemDoublingChance", lootCtx).Total;
        _buriableDoubling = mods.Query("MelvorBase:CombatLoot", "BuriableDoublingChance", lootCtx).Total;
        _currencyDoubling = mods.Query("MelvorBase:CombatLoot", "CurrencyDoublingChance", lootCtx).Total;
        // Dungeon enemies drop nothing (Dungeon.EnemiesDropLoot); the dungeon's rewards come on completion.
        _dropsLoot = _dungeon is null && (input.Area is null || !(input.Area.Json.TryGetProperty("EnemiesDropLoot", out var edl) && edl.ValueKind == JsonValueKind.False));

        Refresh();
        _p.Hp = _s.P.MaxHitpoints;
    }

    internal static double AmmoPreservation(string ammoType, ModifierSet mods)
    {
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Player"), $"AmmoType={ammoType}" };
        return Math.Clamp(mods.QueryTotal("MelvorBase:AmmoConsumption", "AmmoPreservationChance", ctx), 0, 1);
    }

    internal static double SpellCosts(GameObject spell, ModifierSet mods, List<CombatCost> runes)
    {
        var ctx = new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "MagicSpells"), $"Spell={spell.Id}" };
        if (ActionCtx.Str(spell.Json, "Element") is { } element) ctx.Add($"Element={element}");
        foreach (var (item, qty) in Costs(spell.Json, "RuneCosts"))
        {
            int n = qty + (int)mods.QueryTotal("MelvorBase:MagicSpell", "FlatRuneCost", new HashSet<string>(ctx) { $"Rune={item}" });
            if (n > 0) runes.Add(new CombatCost(item, n));
        }
        return Math.Clamp(mods.QueryTotal("MelvorBase:MagicSpell", "RunePreservationChance", ctx), 0, 1);
    }

    private static IEnumerable<(string Item, int Qty)> Costs(JsonElement j, string key) =>
        j.TryGetProperty(key, out var rc) && rc.ValueKind == JsonValueKind.Array
            ? rc.EnumerateArray().Select(x => (ActionCtx.Str(x, "Item") ?? "", (int)ActionCtx.Num(x, "Quantity"))).Where(x => x.Item2 > 0 && x.Item1 != "")
            : [];

    /// <summary>The player's attacks: the spell's attack override, else every worn item's attacks (EquipmentComponent.GetAllAttacks).</summary>
    internal static List<(AttackDef Attack, double Chance)> PlayerTable(GameData data, CombatLoadout loadout)
    {
        if (CombatFight.UsesSpells(data, loadout) && loadout.SpellId is { } sid && data.Get("MagicSpell", sid) is { } sp && ActionCtx.Str(sp.Json, "AttackOverride") is { } ov)
            return AttackTable(CombatDefs.Of(data), [(ov, 1)]);
        var list = new List<(string, double)>();
        foreach (var id in loadout.Equipment.Values)
            if (data.Get("Item", id)?.Json is { } ij && ij.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
                && c.TryGetProperty("MelvorBase:Equipment", out var eq) && eq.TryGetProperty("Attacks", out var at) && at.ValueKind == JsonValueKind.Array)
                foreach (var a in at.EnumerateArray()) list.Add((ActionCtx.Str(a, "Attack") ?? "", ActionCtx.Num(a, "Chance")));
        return AttackTable(CombatDefs.Of(data), list);
    }

    private static List<(AttackDef, double)> AttackTable(CombatDefs defs, List<(string Id, double Chance)> raw)
    {
        var merged = new List<(AttackDef A, double C)>();
        foreach (var (id, c) in raw)
            if (defs.Attack(id) is { } a)
            {
                int i = merged.FindIndex(x => x.A == a);
                if (i >= 0) merged[i] = (a, merged[i].C + c); else merged.Add((a, c));
            }
        double total = merged.Sum(x => x.C);
        if (total < 1)
        {
            var normal = defs.Attack("MelvorBase:Normal")!;
            return [(normal, 1 - total), .. merged];
        }
        return merged.Select(x => (x.A, x.C / total)).ToList();
    }

    /// <summary>The enemy's context (built once per enemy kind).</summary>
    private EnemyCtx Ctx(GameObject enemy)
    {
        if (_ctxs.TryGetValue(enemy.Id, out var c)) return c;
        var mods = BaseMods(_foodGone && _in.Food is { } f ? f.ModsWithout : _in.PlayerMods, enemy);
        var skipped = new List<string>();
        var appliers = _defs.Appliers(mods, skipped);
        foreach (var x in skipped) _skipped.Add(x);
        c = new EnemyCtx
        {
            Enemy = enemy, Stances = CombatFight.EnemyStances(enemy), Base = mods,
            Attacks = AttackTable(_defs, enemy.Json.TryGetProperty("Attacks", out var ea) && ea.ValueKind == JsonValueKind.Array
                ? ea.EnumerateArray().Select(x => (ActionCtx.Str(x, "Attack") ?? "", ActionCtx.Num(x, "Chance"))).ToList() : []),
            DamageType = ActionCtx.Str(enemy.Json, "DamageType") ?? "MelvorBase:Normal",
            Element = ActionCtx.Str(enemy.Json, "Element") ?? "MelvorBase:Neutral",
            PlayerTriggers = appliers.Where(a => a.OnPlayer).ToArray(), EnemyTriggers = appliers.Where(a => !a.OnPlayer).ToArray(),
        };
        _ctxs[enemy.Id] = c;
        return c;
    }

    private void SwitchEnemy(GameObject enemy)
    {
        _enemyObj = enemy;
        _ctx = Ctx(enemy);
        _e.Attacks = _ctx.Attacks;
        _e.DamageType = _ctx.DamageType;
        _p.Triggers = _ctx.PlayerTriggers;
        _e.Triggers = _ctx.EnemyTriggers;
        Dirty();
    }

    /// <summary>Something changed the player's own modifiers (food or imbuement gone): rebuild every enemy context.</summary>
    private void RebuildContexts()
    {
        var enemy = _ctx.Enemy;
        _trialStats = null;
        _ctxs.Clear();
        _cache.Clear();
        SwitchEnemy(enemy);
    }

    /// <summary>The fight's modifiers without the triangle/elements (those apply while fighting), combat stats only.</summary>
    private ModifierSet BaseMods(ModifierSet playerMods, GameObject enemy)
    {
        var m = CombatFight.FightModifiers(_data, playerMods, _loadout, enemy, _in.Area, _imbuementGone ? null : _in.ImbuementId);
        if (_toolsGone.Count > 0)
        {
            // A used-up toolbelt or worn item's bonuses (PlayerModifiers names them "Combat toolbelt: <item>" / "Equipment: <item>").
            string kind = $"{Skills.Name(CombatFight.Entity)} toolbelt";
            var names = _toolsGone.Select(id => _data.Get("Item", id)?.DisplayName ?? id).ToHashSet(StringComparer.Ordinal);
            bool Gone(ModifierSource s) => (s.Kind == kind || s.Kind == "Equipment") && names.Contains(s.Name);
            m = m.Filter(e => !Gone(e.Source), e => !Gone(e.Source));
        }
        return m.Filter(e => e.IsGlobal || e.StatsType is "MelvorBase:Character" or "MelvorBase:Target" or "MelvorBase:CombatEffect"
            or "MelvorBase:CombatAction" or "MelvorBase:CombatFood" or "MelvorBase:CombatLoot" or "MelvorBase:AmmoConsumption"
            or "MelvorBase:MagicSpell" or "MelvorBase:Prayer" or "MelvorBase:Experience");
    }

    // ---------------------------------------------------------------- stats

    private void Dirty() => _dirty = true;

    private void Refresh()
    {
        if (!_dirty) return;
        _dirty = false;
        var parts = _trialStats?.Names;
        var active = _trialStats?.Active;
        parts?.Clear();
        active?.Clear();
        foreach (var f in _fighters)
            foreach (var e in f.Effects.Snapshot)
                if (e.ModMult > 0 && e.Def.Modifiers is not null)
                {
                    (parts ??= []).Add(_trialStats?.Name(e) ?? $"{e.Key}×{e.ModMult}");
                    active?.Add(e);
                }
        parts?.Sort(StringComparer.Ordinal);
        var key = (_ctx.Enemy.Id, _enemyStance, _state == State.Fighting, parts is null ? "" : string.Join(",", parts));
        if (!_cache.TryGetValue(key, out var st))
        {
            // Keep the original iteration order when building a new state.
            st = Build(active ?? (parts is null ? [] : [.. _p.Effects.Snapshot.Concat(_e.Effects.Snapshot).Where(e => e.ModMult > 0 && e.Def.Modifiers is not null)]));
            if (_cache.Count > 20_000) _cache.Clear();
            _cache[key] = st;
        }
        int oldMaxP = _s?.P.MaxHitpoints ?? 0, oldMaxE = _s?.E.MaxHitpoints ?? 0;
        _s = st;
        // Max HP / ward going down clamps the current value (CharacterHealth.MaxStatValueChangedHandler).
        if (oldMaxP != st.P.MaxHitpoints) _p.Hp = Math.Min(_p.Hp, st.P.MaxHitpoints);
        if (oldMaxE != st.E.MaxHitpoints) _e.Hp = Math.Min(_e.Hp, st.E.MaxHitpoints);
        _p.Ward = Math.Min(_p.Ward, st.P.MaxWard);
        _e.Ward = Math.Min(_e.Ward, st.E.MaxWard);
    }

    private static void AddEffectMods(ModifierSet mods, Effect e) =>
        mods.Add(new ModifierSource("Effect", $"{e.Def.Name} on {(e.Target.IsPlayer ? "you" : "the enemy")}"), e.Def.Modifiers!.Value, e.ModMult,
            new Dictionary<string, string> { ["Component"] = ModifierSet.ComponentKey(CombatFight.Entity, e.Target.IsPlayer ? "Player" : "Enemy") });

    private StatState Build(List<Effect> effects)
    {
        var mods = new ModifierSet();
        mods.AddEntries(_ctx.Base);
        string enemyStyle = EnemyStyle();
        if (_state == State.Fighting)
            CombatFight.AddMatchupModifiers(_data, mods, _playerStyle, enemyStyle, _playerElement, _ctx.Element);
        CombatantStats p, en;
        if (_trialStats is not null)
            (p, en) = _trialStats.Compute(mods, effects);
        else
        {
            foreach (var e in effects) AddEffectMods(mods, e);
            var pSetup = CombatFight.PlayerSetup(_data, _levels, _loadout, mods, Darkness);
            p = CombatModel.ComputeFast(_data, pSetup, onlyEvasionStance: _enemyStance);
            en = CombatModel.ComputeFast(_data, CombatFight.EnemySetup(_ctx.Enemy, _enemyStance, mods), onlyEvasionStance: pSetup.StanceId);
        }
        string dp = _p.DamageType, de = _e.DamageType;
        return new StatState
        {
            Mods = mods, P = p, E = en,
            HitPE = CombatModel.HitChance(p, en, mods), HitEP = CombatModel.HitChance(en, p, mods),
            ImmuneE = CombatModel.Immune(p, en, mods), ImmuneP = CombatModel.Immune(en, p, mods),
            ResPE = CombatModel.Resistance(p, en, mods, dp), ResEP = CombatModel.Resistance(en, p, mods, de),
            ResPP = CombatModel.Resistance(p, p, mods, dp), ResEE = CombatModel.Resistance(en, en, mods, de),
            FromPE = CombatModel.TakenFrom(p, en, mods), FromEP = CombatModel.TakenFrom(en, p, mods),
            FromAtkPE = CombatModel.TakenFromAttacks(p, en, mods), FromAtkEP = CombatModel.TakenFromAttacks(en, p, mods),
            ReflectP = CombatModel.Stat(p, mods, "PercentAttackReflect"), ReflectE = CombatModel.Stat(en, mods, "PercentAttackReflect"),
            DoubleWardP = CombatModel.Stat(p, mods, "DoubleWardDamageChance"), DoubleWardE = CombatModel.Stat(en, mods, "DoubleWardDamageChance"),
        };
    }

    private int Darkness => _in.Area is not null ? (int)ActionCtx.Num(_in.Area.Json, "Darkness") : 0;

    private CombatantStats S(Fighter f) { Refresh(); return f.IsPlayer ? _s.P : _s.E; }

    private double EffectStat(Fighter f, string name, string effectId)
    {
        Refresh();
        var k = (f.IsPlayer, name, effectId);
        if (!_s.EffectStats.TryGetValue(k, out var v)) _s.EffectStats[k] = v = CombatModel.EffectStat(S(f), _s.Mods, name, effectId);
        return v;
    }

    // ---------------------------------------------------------------- RNG

    private bool Roll(double p) => p > 0 && (p >= 1 || _rng.NextDouble() < p);
    private int Inclusive(int lo, int hi) => hi <= lo ? lo : _rng.Next(lo, hi + 1);

    private int RollFormula(DamageFormula f, Fighter who)
    {
        var s = S(who);
        return f.Type switch
        {
            "NormalDamage" => Inclusive((int)(s.MinHit * f.Percent), (int)(s.MaxHit * f.Percent)),
            "MaxHit" => (int)(s.MaxHit * f.Percent),
            "MaxHitpoints" => (int)(s.MaxHitpoints * f.Percent),
            "CurrentHitpoints" => (int)(who.Hp * f.Percent),
            "DamageDealt" => (int)(who.LastAttackDamage * f.Percent),
            "Fixed" => f.Min,
            "FixedRange" => Inclusive(f.Min, f.Max),
            _ => (int)(s.MaxHit * f.Percent),
        };
    }

    // ---------------------------------------------------------------- the loop

    /// <summary>Starts combat (StartSpawning) and runs until <paramref name="stop"/> says so (checked after every event).</summary>
    public void Run(Func<CombatEngine, bool> stop, long maxTicks) => Run(stop, maxTicks, false);

    /// <summary>A timed replay cannot count an attack after the player would have switched activities.</summary>
    internal void RunUntilDeath(long maxTicks, long maxEvents, CancellationToken cancel, long? kills = null) =>
        ReplayUntil(maxTicks, maxEvents, cancel, kills, stopOnDeath: true);

    /// <summary>Track payments through the entire fight, with the same immediate restarts as the rate run.</summary>
    internal CombatSupplyTrace RunForSupplies(long maxTicks, long maxEvents, CancellationToken cancel, long? kills,
        CombatDropTarget? drop = null)
    {
        var trace = _trace = new();
        try { ReplayUntil(maxTicks, maxEvents, cancel, kills, stopOnDeath: false, drop); }
        finally { _trace = null; }
        trace.Ticks = Tick;
        trace.Kills = Tally.Kills;
        trace.Died = Tally.Deaths != 0;
        if (_prayerActivationCost > 0) trace.Keep(PrayerRules.Points, Tally.PrayerPoints, _prayerActivationCost);
        foreach (var c in _consumables)
        {
            // Some triggers only spend an item (e.g. Warped Cacti Water). They
            // need enough for the final payment, without a spare for bonuses.
            bool keep = c.Worn || _data.Get("Item", c.ItemId)?.Json is { } itemJson
                && itemJson.GetProperty("Capabilities").GetProperty("MelvorBase:Toolbelt").TryGetProperty("Bonuses", out var bonus)
                && bonus.ValueKind == JsonValueKind.Object
                && bonus.EnumerateObject().Any(x => x.Value.ValueKind == JsonValueKind.Array && x.Value.GetArrayLength() > 0);
            trace.Keep(c.ItemId, Tally.Used.GetValueOrDefault(c.ItemId), keep ? 1 : 0, equip: true);
        }
        if (_in.Food is { } meal && _data.Get("Item", meal.ItemId) is { } item && SkillFood.AffectsSkill(item, CombatFight.Entity))
            trace.Keep(meal.ItemId, Tally.FoodEaten, 1);
        return trace;
    }

    private void ReplayUntil(long maxTicks, long maxEvents, CancellationToken cancel, long? kills, bool stopOnDeath,
        CombatDropTarget? drop = null)
    {
        long checkedKills = 0;
        Run(e =>
        {
            if ((e.Tally.Events & 1023) == 0) cancel.ThrowIfCancellationRequested();
            if (stopOnDeath && e.Tally.Deaths != 0 || e.Tally.Kills >= kills || e.Tally.Events >= maxEvents || e.OutOfSupplies) return true;
            if (drop is not { } target || e.Tally.Kills == checkedKills) return false;
            checkedKills = e.Tally.Kills;
            return target.Reached(e.Tally);
        }, kills is null && drop is null ? maxTicks : long.MaxValue, true);
    }

    private void Run(Func<CombatEngine, bool> stop, long maxTicks, bool exact)
    {
        if (_state == State.Idle) StartSpawning();
        while (Tick < maxTicks && !stop(this))
        {
            long dt = NextEvent();
            if (exact && dt > maxTicks - Tick)
            {
                Advance(maxTicks - Tick);
                break;
            }
            if (dt > 1) Advance(dt - 1);
            DoTick();
            Tally.Events++;
        }
    }

    private long NextEvent()
    {
        long m = long.MaxValue;
        void T(int t) { if (t > 0 && t < m) m = t; }
        foreach (var f in _fighters)
        {
            T(f.TurnTicks);
            if (f.Current.IsExecuting) T(f.Current.HitTicks);
            foreach (var e in f.Effects.Snapshot) T(e.ProcTicks);
        }
        T(_spawnTicks);
        return m == long.MaxValue ? 1 : m;
    }

    private void Advance(long n)
    {
        foreach (var f in _fighters)
        {
            if (f.TurnTicks > 0) f.TurnTicks -= (int)n;
            if (f.Current.IsExecuting && f.Current.HitTicks > 0) f.Current.HitTicks -= (int)n;
            foreach (var e in f.Effects.Snapshot)
            {
                if (e.ProcTicks > 0) e.ProcTicks -= (int)n;
                CombatTally.Count(Tally.Uptime, e.Key, n);
            }
        }
        if (_spawnTicks > 0) _spawnTicks -= (int)n;
        Tick += n;
        Tally.Ticks += n;
        if (_state == State.Fighting) Tally.FightTicks += n;
    }

    private void DoTick()
    {
        foreach (var f in _fighters)
            foreach (var e in f.Effects.Snapshot) CombatTally.Count(Tally.Uptime, e.Key);
        // CombatEffectsComponent.Tick: every active effect's timer, per character in first-use order.
        // The list only grows. A fighter first seen during this tick waits until the next one.
        for (int i = 0, count = _effectOrder.Count; i < count; i++)
            foreach (var e in _effectOrder[i].Effects.Snapshot)
                if (e.Active && e.ProcTicks > 0 && --e.ProcTicks == 0) DotFired(e);
        FighterTick(_p);
        FighterTick(_e);
        DeathTick(_p);
        DeathTick(_e);
        // CombatActionComponent.OnTick: the spawn timer, then the queued next spawn.
        if (_spawnTicks > 0 && --_spawnTicks == 0 && _state == State.Spawning) StartFighting();
        if (_spawnNextQueued)
        {
            if (_state == State.Fighting) { CleanupFighting(); StartSpawning(); }
            _spawnNextQueued = false;
        }
        Tick++;
        Tally.Ticks++;
        if (_state == State.Fighting) Tally.FightTicks++;
    }

    private void FighterTick(Fighter f)
    {
        if (f.TurnTicks > 0 && --f.TurnTicks == 0) Execute(f, f.Current);
        var t = f.Current;
        if (t.IsExecuting && t.HitTicks > 0 && --t.HitTicks == 0) AttackStep(f, t);
    }

    private void StartSpawning()
    {
        // CombatAreasComponent.MoveNextEnemy: a dungeon's next wave (completing it when all were fought).
        if (_dungeon is not null && _waves.Count > 0)
        {
            if (_progress == _waves.Count) { _progress = 0; DungeonCompleted(); }
            var table = _waves[_progress++];
            var pick = table.Count == 1 ? table[0].Enemy : RollWeighted(table);
            if (pick != _ctx.Enemy) SwitchEnemy(pick);
        }
        // EnemyComponent.Spawn sets SpawnTick before the spawn timer starts.
        _spawnTick = Tick;
        // EnemyComponent.Spawn: passives, a weighted stance roll, full HP and ward, armour back.
        _enemyStance = RollStance();
        _state = State.Spawning;
        Dirty();
        _e.Hp = S(_e).MaxHitpoints;
        _e.Ward = S(_e).MaxWard;
        _e.ArmourBroken = false;
        _e.LastAttackDamage = 0;
        _spawnTicks = Ticks(_respawnMs);
    }

    private string RollStance()
    {
        var st = _ctx.Stances;
        if (st.Count == 1) return st[0].Stance;
        int total = (int)st.Sum(s => s.Weight);
        int roll = _rng.Next(Math.Max(1, total));
        double sum = 0;
        foreach (var (s, w) in st) { sum += w; if (roll < sum) return s; }
        return st[^1].Stance;
    }

    private GameObject RollWeighted(List<(GameObject Enemy, double Weight)> table)
    {
        int total = (int)table.Sum(x => x.Weight);
        int roll = _rng.Next(Math.Max(1, total));
        double sum = 0;
        foreach (var (e, w) in table) { sum += w; if (roll < sum) return e; }
        return table[^1].Enemy;
    }

    private void DungeonCompleted()
    {
        Tally.Dungeons++;
        if (Tally.Dungeons <= 3) Log.Add(new SimLogEntry(Tally.Hours, "dungeon", _dungeon!.Id, $"{_dungeon.DisplayName} completed ({Tally.Dungeons})"));
        RollDrops(_dungeon!, "Rewards");
    }

    private void StartFighting()
    {
        // Player.StartFighting(Enemy); Enemy.StartFighting(Player); then the state (and triangle) change.
        _p.HasTarget = true;
        StartAttackTurn(_p);
        _p.Ward = S(_p).MaxWard;
        _p.ArmourBroken = false;
        FireTriggers(_p, TriggerKind.AtStartOfFight);
        Consume("CharacterFightStarted");
        _e.HasTarget = true;
        StartAttackTurn(_e);
        FireTriggers(_e, TriggerKind.AtStartOfFight);
        _state = State.Fighting;
        Dirty();
    }

    private void CleanupFighting()
    {
        StopFighting(_p);
        StopFighting(_e);
        ClearEffects(_e);
    }

    private void StopFighting(Fighter f)
    {
        f.HasTarget = false;
        SetNewTurn(f, new Turn(TurnKind.Idle));
        f.LastAttackDamage = 0;
        foreach (var e in f.FightEndedSubs.Snapshot) Remove(e);
    }

    private void DeathTick(Fighter f)
    {
        if (!f.IsDying) return;
        ClearEffects(f);
        FireTriggers(f, TriggerKind.OnDeath);
        f.IsDying = false;
        if (f.IsPlayer)
        {
            Tally.Deaths++;
            Log.Add(new SimLogEntry(Tally.Hours, "death", "death", $"Died (kill {Tally.Kills:N0})"));
            _p.Hp = S(_p).MaxHitpoints; // PlayerComponent.OnDeath
            _progress = 0; // combat stops: the dungeon starts over
            // The game stops combat; the run starts it again (the death penalty isn't simulated).
            if (_state == State.Fighting) CleanupFighting();
            StartSpawning();
        }
        else
        {
            // EnemyComponent.OnDeath → Killed (XP, loot) even if the player died this tick; the next spawn only while fighting.
            Killed();
            if (_state == State.Fighting) _spawnNextQueued = true;
        }
    }

    // A single enemy always has the same base armour and ward. The
    // training planner needs the part of its XP that arrives on death.
    internal Dictionary<string, double>? XpOnKill { get; private set; }

    private void Killed()
    {
        Tally.Kills++;
        if (_dungeon is not null && _progress == _waves.Count && _state == State.Fighting)
            Tally.BossKills?.Add((_ctx.Enemy.Id, Tick - _spawnTick));
        Consume("EnemyKilled");
        var e = S(_e);
        double bonus = 4.0 * e.BaseArmour + 50.0 * e.BaseMaxWard;
        foreach (var (skill, per, pct) in _xp)
        {
            double xp = per * bonus * (1 + pct);
            if (Tally.Kills == 1 && _dungeon is null && xp > 0)
                CombatTally.Add(XpOnKill ??= new(StringComparer.Ordinal), skill, xp);
            AddXp(skill, xp);
        }
        SlayerTaskKill(e.BaseMaxHitpoints);
        if (_dropsLoot) RollDrops(_ctx.Enemy, "Drops");
    }

    public const string SlayerEntity = "MelvorBase:Slayer";
    public const string SlayerCoins = "MelvorBase:SlayerCoins";

    /// <summary>
    /// ActiveSlayerMaster.ProgressTask, for each task on the killed enemy: progress 1 (2 on a TaskDoublingChance roll,
    /// which doubles the XP and coins too); XP = ExperienceStats of (base max HP ÷ 8 + 4); coins (SlayerTasksStats.RewardCurrency)
    /// = max(1, ⌊0.1 × base max HP^1.15 × (1 + %) + flat⌋).
    /// </summary>
    private void SlayerTaskKill(int baseMaxHp)
    {
        bool finished = false;
        foreach (var master in _in.Loadout.SlayerMastersFor(_ctx.Enemy.Id))
        {
            int left = master is not null && _slayerLeft.TryGetValue(master, out int l) ? l : int.MaxValue;
            if (left <= 0) continue;
            if (!_slayerRewards.TryGetValue((master, baseMaxHp), out var reward))
                _slayerRewards[(master, baseMaxHp)] = reward = SlayerReward.For(_in.PlayerMods, master, baseMaxHp);
            int times = Roll(reward.DoubleChance) ? 2 : 1;
            AddXp(SlayerEntity, times * reward.Xp);
            long coins = reward.Coins * times;
            CombatTally.Add(Tally.Drops, SlayerCoins, coins);
            CombatTally.Add(Tally.ExpectedDrops, SlayerCoins, coins);
            Tally.SlayerTaskKills += times;
            if (master is not null && left != int.MaxValue)
            {
                _slayerLeft[master] = left - times;
                if (left - times <= 0)
                {
                    finished = true;
                    Log.Add(new SimLogEntry(Tally.Hours, "level", SlayerEntity,
                        $"Slayer task done ({_data.Get("SlayerMaster", master)?.DisplayName ?? master}): no more Slayer XP from this enemy"));
                }
            }
        }
        if (finished) EndSlayerTask(_ctx.Enemy.Id);
    }

    /// <summary>
    /// Every save task on this enemy is done (none with the "Slayer task" toggle, whose tasks never end): it is no
    /// longer a task, so "on a Slayer task" bonuses stop (FightingSlayerTaskCondition) and the fight is rebuilt.
    /// </summary>
    private void EndSlayerTask(string enemyId)
    {
        if (_loadout.SlayerTask || _loadout.SlayerTargets is not { } targets || !targets.TryGetValue(enemyId, out var masters)) return;
        if (masters.Any(m => !_slayerLeft.TryGetValue(m, out int left) || left > 0)) return;
        _loadout = _loadout with { SlayerTargets = targets.Where(kv => kv.Key != enemyId).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal) };
        Log.Add(new SimLogEntry(Tally.Hours, "level", SlayerEntity, "No Slayer task on this enemy any more: \"on a Slayer task\" bonuses end"));
        RebuildContexts();
    }

    /// <summary>
    /// Tracks levels from these starting XP values: a combat level going up changes the player's stats
    /// (as in game, from the next stat read). Without it levels stay as given.
    /// </summary>
    public CombatEngine WithProgress(IReadOnlyDictionary<string, double> startXp)
    {
        _xpNow = new Dictionary<string, double>(startXp, StringComparer.Ordinal);
        return this;
    }

    public int LevelOf(string skill) => ExperienceTable.SkillLevel(XpOf(skill));

    /// <summary>The skill's XP now (with <see cref="WithProgress"/>; 0 without).</summary>
    public double XpOf(string skill) => _xpNow?.GetValueOrDefault(skill) ?? 0;

    private void AddXp(string skill, double amount, bool countInTotal = true)
    {
        if (countInTotal) CombatTally.Add(Tally.Xp, skill, amount);
        if (_xpNow is null) return;
        double before = _xpNow.GetValueOrDefault(skill);
        int l0 = ExperienceTable.LevelFromXp(before);
        _xpNow[skill] = before + amount;
        int l1 = ExperienceTable.LevelFromXp(before + amount);
        if (l1 == l0) return;
        string label = l1 > ExperienceTable.SkillCap ? "virtual level" : "level";
        Log.Add(new SimLogEntry(Tally.Hours, "level", skill, $"{skill.Replace("MelvorBase:", "")} {label} {l1}"));
        if (l0 < ExperienceTable.SkillCap && _levelOfSkill.TryGetValue(skill, out var lvlId))
        {
            _levels[lvlId] = Math.Min(l1, ExperienceTable.SkillCap);
            _trialStats = null;
            _cache.Clear();
            Dirty();
        }
    }

    // Each run pays one enemy's loot or the dungeon's rewards. Reuse
    // the parsed table across kills and changes of wave or equipment.
    private CombatLootTable? _loot;

    /// <summary>CombatLootComponent.ProvideDrops (enemy drops or a dungeon's rewards).</summary>
    private void RollDrops(GameObject source, string property)
    {
        if (!ReferenceEquals(_loot?.Source, source))
        {
            if (!source.Json.TryGetProperty(property, out var drops) || drops.ValueKind != JsonValueKind.Object) return;
            _loot = new CombatLootTable(_data, source, drops, _itemDoubling, _buriableDoubling, _currencyDoubling);
        }
        foreach (var (id, amount) in _loot.Expected) CombatTally.Add(Tally.ExpectedDrops, id, amount);

        // A single item double applies to the whole kill. The extra roll
        // for burying applies separately to each stack, in table order.
        bool doubling = Roll(_itemDoubling);
        void Item(CombatLootTable.Stack stack)
        {
            if (stack.Id is not { } id) return;
            int qty = Inclusive(stack.Min, stack.Max);
            if (doubling) qty *= 2;
            if (stack.Buriable && Roll(_buriableDoubling)) qty *= 2;
            CombatTally.Add(Tally.Drops, id, qty);
            CombatTally.Count(Tally.DropEvents, id);
        }
        foreach (var stack in _loot.Items) Item(stack);
        foreach (var table in _loot.Tables)
        {
            if (!Roll(table.Chance) || table.Choices is null) continue;
            int roll = _rng.Next(table.Total);
            foreach (var choice in table.Choices)
            {
                if (roll >= choice.Cumulative) continue;
                Item(choice.Item);
                if (choice.Rare && choice.Item.Id is { } id && Tally.Drops.GetValueOrDefault(id) <= 2)
                    Log.Add(new SimLogEntry(Tally.Hours, "drop", id, $"Rare drop (kill {Tally.Kills:N0})"));
                break;
            }
        }
        foreach (var stack in _loot.Currencies)
        {
            if (stack.Id is not { } id) continue;
            long q = Inclusive(stack.Min, stack.Max);
            if (Roll(_currencyDoubling)) q *= 2;
            CombatTally.Add(Tally.Drops, id, q);
            CombatTally.Count(Tally.DropEvents, id);
        }
    }

    // ---------------------------------------------------------------- turns

    private void StartAttackTurn(Fighter f)
    {
        var a = RollAttack(f);
        SetNewTurn(f, new Turn(TurnKind.Attack) { Attack = a });
    }

    private AttackDef RollAttack(Fighter f)
    {
        double r = _rng.NextDouble(), sum = 0;
        foreach (var (a, c) in f.Attacks) { sum += c; if (r < sum) return a; }
        return f.Attacks[0].Attack;
    }

    private void Stun(Fighter f, EffectDef effect, int turns)
    {
        f.Current.IsFinished = f.Current.IsFinished || f.Current.IsExecuting; // TurnAction.OnStun
        SetNewTurn(f, new Turn(TurnKind.Stunned) { StunEffect = effect, StunTurns = turns });
    }

    private void Interrupt(Fighter f)
    {
        if (f.Next is not null) return;
        var t = f.Current;
        switch (t.Kind)
        {
            case TurnKind.Attack: FinishInto(f, t, t.IsExecuting, null, 0); break;
            case TurnKind.Stunned: FinishInto(f, t, t.IsExecuting, t.StunEffect, t.StunTurns); break;
        }
    }

    /// <summary>TurnAction.StartAttackTurn / ContinueStun: unless already left, mark finished and move on.</summary>
    private void FinishInto(Fighter f, Turn t, bool finished, EffectDef? stun, int turns)
    {
        if (t.IsExited) return;
        t.IsFinished = finished;
        if (stun is null) StartAttackTurn(f); else Stun(f, stun, turns);
    }

    private void SetNewTurn(Fighter f, Turn a)
    {
        if (f.Next is null)
        {
            f.Next = a;
            var cur = f.Current;
            cur.HitTicks = 0;
            cur.IsExecuting = false;
            cur.IsExited = true;
            if (cur.IsFinished) TurnEnded(f, cur);
            var next = f.Next;
            f.TurnTicks = next.Kind == TurnKind.Idle ? 0 : Ticks(S(f).AttackInterval);
            f.Current = next;
            f.Next = null;
        }
        else if (a.Priority < f.Next.Priority) f.Next = a;
    }

    private void Execute(Fighter f, Turn t)
    {
        t.IsExecuting = true;
        switch (t.Kind)
        {
            case TurnKind.Attack: AttackStep(f, t); break;
            case TurnKind.Stunned:
                if (f.IsPlayer) Tally.PlayerStunnedTurns++; else Tally.EnemyStunnedTurns++;
                int n = t.StunTurns - 1;
                if (n <= 0) FinishInto(f, t, true, null, 0); else FinishInto(f, t, true, t.StunEffect, n);
                break;
        }
    }

    private void AttackStep(Fighter f, Turn t)
    {
        var a = t.Attack!;
        if (!CanAttack(f, t.TotalAttacks)) { FinishInto(f, t, true, null, 0); return; }
        if (t.TotalAttacks == 0) AttackTurnStarted(f, a);
        bool hit = PerformAttack(f, a, t.HitIndex, t.TotalAttacks, t.TotalHits);
        t.HitCount++;
        t.TotalAttacks++;
        if (hit) t.TotalHits++;
        if (t.HitCount >= a.Hits[t.HitIndex].Count) { t.HitIndex++; t.HitCount = 0; }
        if (t.HitIndex >= a.Hits.Count) FinishInto(f, t, true, null, 0);
        else t.HitTicks = Ticks(a.Hits[t.HitIndex].Interval);
    }

    private bool CanAttack(Fighter f, int totalAttacks)
    {
        if (!f.IsPlayer) return true;
        if (OutOfSupplies) return false;
        if (_trace is not null && _ammo is { } ammo) _trace.Check(Tally, ammo.Item, 1);
        if (totalAttacks == 0 && _usesSpells && _runes.Count > 0)
        {
            // MagicSpellsComponent.TryConsumeAttackRuneCosts: no cast without every rune.
            _trace?.Runes(Tally, _runes);
            if (_supply is not null && _runes.Any(r => _supply.GetValueOrDefault(r.ItemId) < r.Quantity))
            {
                NoSupplies($"Out of {string.Join(", ", _runes.Where(r => _supply.GetValueOrDefault(r.ItemId) < r.Quantity).Select(r => _data.Get("Item", r.ItemId)?.DisplayName ?? r.ItemId))}");
                return false;
            }
            if (!Roll(_runePreservation)) foreach (var r in _runes) Use(r.ItemId, r.Quantity);
        }
        return true;
    }

    private void AttackTurnStarted(Fighter f, AttackDef a)
    {
        if (f.IsPlayer)
        {
            Tally.PlayerTurns++;
            CombatTally.Count(Tally.PlayerAttackUse, a.Id);
            if (_imbuementRunes.Count > 0 && !_imbuementGone)
            {
                _trace?.Runes(Tally, _imbuementRunes);
                if (_supply is not null && _imbuementRunes.Any(r => _supply.GetValueOrDefault(r.ItemId) < r.Quantity))
                {
                    // Can't afford it: the imbuement's bonuses end (MagicSpellsComponent.UnbufferImbuement).
                    _imbuementGone = true;
                    Log.Add(new SimLogEntry(Tally.Hours, "supplies", "imbuement", "Out of runes for the imbuement: its bonuses end"));
                    RebuildContexts();
                }
                else if (!Roll(_runePreservation)) foreach (var r in _imbuementRunes) Use(r.ItemId, r.Quantity);
            }
        }
        else
        {
            Tally.EnemyTurns++;
            CombatTally.Count(Tally.EnemyAttackUse, a.Id);
        }
        foreach (var prayer in _prayers)
        {
            if (prayer.OnPlayerTurn != f.IsPlayer) continue;
            Tally.PrayerBasePoints += prayer.Base;
            if (!Roll(prayer.Preservation)) Tally.PrayerPoints += prayer.Cost;
        }
    }

    private bool PerformAttack(Fighter f, AttackDef a, int hitIndex, int totalAttacks, int totalHits)
    {
        if (!f.HasTarget) return false;
        f.IsAttacking = true;
        var d = f.Other;
        foreach (var pre in a.PreHit) ApplyAttackEffect(f, pre, d);
        var hitDef = a.Hits[hitIndex];
        bool immune = f.IsPlayer ? Imm(_s.ImmuneE) : Imm(_s.ImmuneP);
        bool hit = !immune && (!a.IsAvoidable || Roll(f.IsPlayer ? Hc(true) : Hc(false)));
        int health = 0;
        if (f.IsPlayer) Tally.PlayerAttacks++; else Tally.EnemyAttacks++;
        if (hit)
        {
            if (f.IsPlayer) Tally.PlayerHits++; else Tally.EnemyHits++;
            int dmg = 0;
            foreach (var df in hitDef.Damage) dmg += RollFormula(df, df.OfOther ? d : f);
            var fs = S(f);
            if (Roll(fs.CritChance)) dmg = (int)(dmg * fs.CritMultiplier);
            if (Roll(S(d).DamageNegationChance)) dmg = 0;
            if (dmg > 0)
            {
                int modified = ModifyAttackDamage(f, d, dmg);
                health = Damage(d, modified, f, "Attacks");
                Reflect(d, f, health);
                if (d.Ward > 0)
                {
                    int w = Roll(f.IsPlayer ? _s.DoubleWardP : _s.DoubleWardE) ? 2 : 1;
                    d.Ward = Math.Max(0, d.Ward - w);
                }
                var ds = S(d);
                if ((ds.BaseArmour > 0 || ds.Armour > 0) && modified >= ds.Armour) d.ArmourBroken = true;
            }
            f.LastAttackDamage = health;
            foreach (var on in a.OnHit) ApplyAttackEffect(f, on, d);
            totalHits++;
        }
        else f.LastAttackDamage = 0;
        totalAttacks++;
        Attacked(f, hit, totalAttacks, totalHits, health);
        Defended(d, hit, totalAttacks, totalHits);
        if (f.IsPlayer) Consume("CharacterAttacked", hit, totalAttacks, totalHits);
        else if (d.IsPlayer) Consume("CharacterDefended", hit, totalAttacks, totalHits);
        if (f.IsPlayer && _ammo is { } ammo && !Roll(ammo.Preservation))
        {
            Use(ammo.Item, 1);
            if (_supply is not null && _supply.GetValueOrDefault(ammo.Item) <= 0) NoSupplies($"Out of {_data.Get("Item", ammo.Item)?.DisplayName ?? ammo.Item}");
        }
        f.IsAttacking = false;
        return hit;
    }

    private void Use(string item, int qty)
    {
        CombatTally.Add(Tally.Used, item, qty);
        if (_supply is null) return;
        _supply[item] = _supply.GetValueOrDefault(item) - qty;
        if (_supply[item] <= 0) Tally.RanOut.TryAdd(item, Tally.Hours);
    }

    private void NoSupplies(string why)
    {
        if (OutOfSupplies) return;
        OutOfSupplies = true;
        OutOfSuppliesReason = why;
        Log.Add(new SimLogEntry(Tally.Hours, "supplies", "supplies", why + ": you can't attack"));
    }

    /// <summary>Runes and ammo left (null: unlimited).</summary>
    public IReadOnlyDictionary<string, long>? SuppliesLeft => _supply;

    private bool Imm(bool v) { Refresh(); return v; }
    private double Hc(bool player) { Refresh(); return player ? _s.HitPE : _s.HitEP; }

    /// <summary>CharacterComponent.ModifyAttackDamage, step by step as the game rounds it.</summary>
    private int ModifyAttackDamage(Fighter f, Fighter d, int damage)
    {
        var fs = S(f); var ds = S(d);
        double num = damage * (1.0 + fs.PercentDamageDealt);
        double taken = ds.PercentDamageTaken + (f.IsPlayer ? _s.FromPE + _s.FromAtkPE : _s.FromEP + _s.FromAtkEP);
        num *= 1.0 + taken;
        num *= 1.0 - (f.IsPlayer ? _s.ResPE : _s.ResEP);
        if (ds.MaxWard > 0) num = ApplyWard(num, d.Ward, ds.MaxWard, f.IsPlayer ? Tally : null);
        if (!d.ArmourBroken) num -= ds.Armour;
        return (int)Math.Max(num, 1.0);
    }

    // ModifiedDamage.WardReduction truncates the difference before armour and the HP cap.
    internal static double ApplyWard(double damage, int ward, int max, CombatTally? player)
    {
        double remaining = damage * (1.0 - (double)ward / max);
        if (player is not null) player.EnemyWardReduction += (int)(damage - remaining);
        return remaining;
    }

    /// <summary>CharacterComponent.ModifyEffectDamage (no ward reduction; resistance only against the source's target).</summary>
    private int ModifyEffectDamage(Fighter source, Fighter target, int damage, string effectId)
    {
        var ss = S(source); var ts = S(target);
        bool self = source == target, hasStats = self || (source.HasTarget && source.Other == target);
        double num = damage * (1.0 + ss.PercentDamageDealt);
        double taken = ts.PercentDamageTaken + EffectStat(target, "PercentDamageTaken", effectId);
        if (hasStats && !self) taken += source.IsPlayer ? _s.FromPE : _s.FromEP;
        else if (self) taken += CombatModel.TakenFrom(ss, ss, _s.Mods);
        num *= 1.0 + taken;
        if (hasStats) num *= 1.0 - (self ? (source.IsPlayer ? _s.ResPP : _s.ResEE) : source.IsPlayer ? _s.ResPE : _s.ResEP);
        if (!target.ArmourBroken) num -= ts.Armour;
        return (int)Math.Max(num, 1.0);
    }

    /// <summary>CharacterHealth.Damage, then auto-eat or death, then the source's lifesteal.</summary>
    private int Damage(Fighter target, int amount, Fighter source, string cause)
    {
        int num = Math.Min(amount, target.Hp);
        int old = target.Hp;
        target.Hp -= num;
        if (target.IsPlayer)
        {
            CombatTally.Add(Tally.DamageTaken, cause, num);
            if (cause == "Attacks" && num > Tally.MaxHitTaken) Tally.MaxHitTaken = num;
        }
        else
        {
            CombatTally.Add(Tally.DamageDealt, cause, num);
            if (source.IsPlayer)
            {
                Tally.EnemyHpDamage += num;
                if (_in.BigHitAt is { } big && num >= big) Tally.BigHits++;
                if (Tally.HitsByDamage is { } hits && num > 0) hits[num] = hits.GetValueOrDefault(num) + 1;
            }
        }
        if (target.Hp != old)
        {
            if (target.IsPlayer && target.Hp != 0) AutoEat();
            if (target.Hp == 0) target.IsDying = true;
        }
        if (source.HasTarget && source.Other == target) Lifesteal(source, num);
        return num;
    }

    private int Heal(Fighter f, int amount, string cause)
    {
        int max = S(f).MaxHitpoints;
        amount = Math.Max(0, Math.Min(amount, max - f.Hp));
        f.Hp += amount;
        if (f.IsPlayer) CombatTally.Add(Tally.Healed, cause, amount);
        return amount;
    }

    private void Lifesteal(Fighter f, int dealt)
    {
        double ls = S(f).Lifesteal;
        if (ls <= 0 || f.Hp <= 0) return;
        int restored = Heal(f, Math.Max((int)(dealt * ls), 1), "Lifesteal");
        if (f.IsPlayer) Tally.StolenHp += restored;
    }

    private void Reflect(Fighter defender, Fighter attacker, int health)
    {
        if (health == 0) return;
        double r = defender.IsPlayer ? _s.ReflectP : _s.ReflectE;
        if (r <= 0) return;
        int dmg = (int)(health * r);
        var ds = S(defender); var asx = S(attacker);
        double num = dmg * (1.0 + ds.PercentDamageDealt);
        double taken = asx.PercentDamageTaken + (defender.HasTarget ? (defender.IsPlayer ? _s.FromPE : _s.FromEP) : 0);
        num *= 1.0 + taken;
        if (defender.HasTarget) num *= 1.0 - (defender.IsPlayer ? _s.ResPE : _s.ResEP);
        if (!attacker.ArmourBroken) num -= asx.Armour;
        int val = Math.Min(Math.Max((int)num, 1), attacker.Hp - 1);
        if (val > 0) Damage(attacker, val, defender, "Reflect");
    }

    private void AutoEat()
    {
        if (_food is not { } fd) return;
        int max = S(_p).MaxHitpoints;
        if (_p.Hp > Math.Round(fd.Threshold * max)) return;
        if (_foodLeft <= 0) return;
        int n = (int)Math.Max(1, Math.Floor((fd.Limit * max - _p.Hp) / fd.Heal));
        n = (int)Math.Min(n, _foodLeft);
        if (_trace is not null && _in.Food is { } meal) _trace.Check(Tally, meal.ItemId, n, food: true);
        Tally.FoodHealed += Heal(_p, n * fd.Heal, "Food");
        Consume("FoodEaten");
        if (!Roll(fd.Preservation))
        {
            _foodLeft -= n;
            Tally.FoodEaten += n;
            if (_foodLeft <= 0 && _in.Food is { } f)
            {
                // The food's own bonuses end with the last one (FoodComponent.InventoryItemQuantityChangedHandler).
                Log.Add(new SimLogEntry(Tally.Hours, "food", f.ItemId, "Ran out of food"));
                Tally.RanOut.TryAdd(f.ItemId, Tally.Hours);
                _foodGone = true;
                RebuildContexts();
            }
        }
        foreach (var a in _p.Triggers)
            if (a.Trigger.Kind == TriggerKind.FoodEaten && (a.Trigger.AutoEat ?? true)) Activate(_p, a);
    }

    // ---------------------------------------------------------------- events, triggers

    private void TurnEnded(Fighter f, Turn _)
    {
        foreach (var e in f.TurnEndedSubs.Snapshot) EffectTurnEnded(e);
        if (f.IsPlayer) Consume("CharacterTurnEnded");
    }

    /// <summary>
    /// The player's consumables whose trigger fired (AttackedTrigger / DefendedTrigger filters: WasHit, TotalAttackCount,
    /// TotalHitCount, TotalMissCount; EnemyKilledTrigger: Enemy), when their Conditions hold: chance, then preservation,
    /// spends one; at 0 the item comes off and its bonuses end (ActiveToolbeltSlot / ActiveEquipmentSlot).
    /// </summary>
    private void Consume(string trigger, bool hit = false, int attacks = 0, int hits = 0)
    {
        if (_consumables.Count == 0) return;
        bool gone = false;
        foreach (var c in _consumables)
        {
            if (c.Trigger != trigger || _toolsGone.Contains(c.ItemId)) continue;
            var d = c.Data;
            int? Int(string k) => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            if (trigger is "CharacterAttacked" or "CharacterDefended")
            {
                bool? wasHit = d.TryGetProperty("WasHit", out var wh) && wh.ValueKind is JsonValueKind.True or JsonValueKind.False ? wh.GetBoolean() : null;
                if ((wasHit is { } w && w != hit) || (Int("TotalAttackCount") is { } ta && ta != attacks)
                    || (Int("TotalHitCount") is { } th && th != hits) || (Int("TotalMissCount") is { } tm && tm != attacks - hits)) continue;
            }
            if (trigger == "EnemyKilled" && ActionCtx.Str(d, "Enemy") is { } want && want != _enemyObj?.Id) continue;
            if (!ConsumeConditionsMet(d)) continue;
            if (!Roll(c.Chance)) continue;
            _trace?.Check(Tally, c.ItemId, 1);
            if (Roll(c.Preservation)) continue;
            Use(c.ItemId, 1);
            if (_supply is not null && _supply.GetValueOrDefault(c.ItemId) <= 0)
            {
                _toolsGone.Add(c.ItemId);
                Log.Add(new SimLogEntry(Tally.Hours, "supplies", c.ItemId, $"Ran out of {_data.Get("Item", c.ItemId)?.DisplayName ?? c.ItemId}: its bonuses end"));
                gone = true;
            }
        }
        if (gone) RebuildContexts();
    }

    /// <summary>
    /// A trigger's Conditions (ConditionGroup: IsOr entries join the previous one in an any-of group). Player-side
    /// conditions settle from the loadout and fight (<see cref="CombatFight.PlayerCondition"/>). CharacterHasWard
    /// (HasWardCondition) is ported as the game has it: with neither MinWard nor MaxWard it is always met (its
    /// "max ward &gt; 0" branch is unreachable), else the character's BaseMaxWard must be within them. Unknown: not met.
    /// </summary>
    private bool ConsumeConditionsMet(JsonElement d)
    {
        if (!d.TryGetProperty("Conditions", out var conds) || conds.ValueKind != JsonValueKind.Array || conds.GetArrayLength() == 0) return true;
        var groups = new List<bool>();
        foreach (var cond in conds.EnumerateArray())
        {
            var cd = cond.TryGetProperty("Data", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;
            bool isOr = cd.ValueKind == JsonValueKind.Object && cd.TryGetProperty("IsOr", out var io) && io.ValueKind == JsonValueKind.True;
            bool met = ConsumeCondition(cond, cd);
            if (isOr && groups.Count > 0) groups[^1] |= met;
            else groups.Add(met);
        }
        return groups.All(g => g);
    }

    private bool ConsumeCondition(JsonElement cond, JsonElement cd)
    {
        if ((ActionCtx.Str(cond, "Type") ?? "") == "MelvorBase:CharacterHasWard")
        {
            double? Num(string k) => cd.ValueKind == JsonValueKind.Object && cd.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            double? min = Num("MinWard"), max = Num("MaxWard");
            if (min is null && max is null) return true;
            bool enemy = cd.TryGetProperty("Component", out var c) && c.ValueKind == JsonValueKind.Object && ActionCtx.Str(c, "Component") == "Enemy";
            double ward = S(enemy ? _e : _p).BaseMaxWard;
            return (min is null || ward >= min) && (max is null || ward <= max);
        }
        // UsingCombatStyleCondition on the enemy: its current stance's style (0.11.9 evasion charms: consumed when
        // defending against that style).
        if ((ActionCtx.Str(cond, "Type") ?? "") == "MelvorBase:CharacterUsingCombatStyle"
            && cd.ValueKind == JsonValueKind.Object && cd.TryGetProperty("Component", out var sc) && sc.ValueKind == JsonValueKind.Object
            && ActionCtx.Str(sc, "Component") == "Enemy" && ActionCtx.Str(cd, "Style") is { } enemyWants)
            return EnemyStyle() == enemyWants;
        return CombatFight.PlayerCondition(_data, _loadout, cond, _enemyObj?.Id, _in.Area) == true;
    }

    private string EnemyStyle() =>
        _data.Get("AttackStance", _enemyStance) is { } es ? ActionCtx.Str(es.Json, "CombatStyle") ?? "" : "";

    private void Attacked(Fighter f, bool hit, int attacks, int hits, int health)
    {
        foreach (var a in f.Triggers)
            if (a.Trigger.Kind == TriggerKind.OnAttack && a.Trigger.Matches(hit, attacks, hits)) Activate(f, a);
        foreach (var e in f.AttackedSubs.Snapshot) EffectAttacked(e, hit);
        if (f.IsPlayer && hit && health > 0)
        {
            foreach (var (skill, per, pct) in _xp) AddXp(skill, per * (1 + pct) * health);
            if (_prayers.Count > 0)
            {
                double px = (Math.Sqrt(3.0 + 0.2 * health * _prayerBaseCost) + _prayerXpFlat) * (1 + _prayerXpPct);
                Tally.PrayerXp += px;
                AddXp("MelvorBase:Prayer", px, countInTotal: false);
            }
        }
    }

    private void Defended(Fighter d, bool hit, int attacks, int hits)
    {
        foreach (var a in d.Triggers)
            if (a.Trigger.Kind == TriggerKind.WhenAttacked && a.Trigger.Matches(hit, attacks, hits)) Activate(d, a);
        foreach (var e in d.DefendedSubs.Snapshot) EffectDefended(e);
    }

    private void FireTriggers(Fighter f, TriggerKind kind)
    {
        foreach (var a in f.Triggers) if (a.Trigger.Kind == kind) Activate(f, a);
    }

    /// <summary>ActiveCombatEffectModifier.TriggerActivatedHandler.</summary>
    private void Activate(Fighter f, EffectApplier a)
    {
        if (!Roll(a.Chance)) return;
        if (a.ToTarget) { if (f.HasTarget) ApplyEffect(a.Effect, f.Other, f); }
        else ApplyEffect(a.Effect, f, f);
    }

    private void ApplyAttackEffect(Fighter f, AttackEffectDef e, Fighter defender)
    {
        if (Roll(e.Chance)) ApplyEffect(e.Effect, e.ToTarget ? defender : f, f);
    }

    // ---------------------------------------------------------------- effects

    /// <summary>CombatEffectsComponent.ApplyEffect.</summary>
    private void ApplyEffect(ConfiguredEffect c, Fighter target, Fighter source)
    {
        var def = c.Def;
        if ((!def.IsPositive && target.Ward > 0) || (source.HasTarget && source.Other == target && (source.IsPlayer ? Imm(_s.ImmuneE) : Imm(_s.ImmuneP))))
            return;
        var existing = target.Effects.Find(def);
        if (existing is not null)
        {
            if (!Roll(EffectStat(target, "AvoidanceChance", def.Id))) Reapply(existing, c);
            return;
        }
        if (Roll(EffectStat(target, "AvoidanceChance", def.Id))) return;
        var e = new Effect(def, target, source);
        if (!_effectOrder.Contains(target)) _effectOrder.Add(target);
        CombatTally.Count(Tally.Applied, e.Key);
        // ConfiguredStunEffect.ReapplyEffect returns false. Sleep shares the effect kind but has a different ID.
        if (source.IsPlayer && !target.IsPlayer && def.Id == "MelvorBase:Stun") Tally.EnemyStuns++;
        OnApplied(e, c);
        target.Effects.Add(e);
    }

    private void SetMods(Effect e, double mult)
    {
        if (e.Def.Modifiers is null || e.ModMult == mult) return;
        e.ModMult = mult;
        Dirty();
    }

    private int RollEffect(Effect e, DamageFormula f) => RollFormula(f, f.OfOther ? e.Target : e.Source);

    private void OnApplied(Effect e, ConfiguredEffect c)
    {
        var d = e.Def;
        var t = e.Target;
        switch (d.Kind)
        {
            case EffectKind.DamageOverTime:
                e.Stacks = Math.Min(c.StacksOrDefault, d.MaxStacks);
                e.DamageType = e.Source.DamageType;
                e.ProcTicks = Ticks(d.ProcInterval);
                SetMods(e, e.Stacks);
                if (d.ShouldInterruptTurn) Interrupt(t);
                e.DamagePerProc = Math.Max(d.Damage is { } df ? RollEffect(e, df) : 0, 1) * e.Stacks;
                break;
            case EffectKind.Stun:
                e.TurnsLeft = c.TurnsOrDefault;
                e.AppliedDuringTurn = t.Current.IsExecuting;
                SetMods(e, 1);
                t.TurnEndedSubs.Add(e); t.FightEndedSubs.Add(e);
                Stun(t, d, e.TurnsLeft);
                break;
            case EffectKind.TurnCounting:
                e.TurnsLeft = c.TurnsOrDefault;
                e.AppliedDuringTurn = t.Current.IsExecuting;
                SetMods(e, 1);
                t.TurnEndedSubs.Add(e); t.FightEndedSubs.Add(e);
                break;
            case EffectKind.Stacking:
                e.Stacks = Math.Min(c.StacksOrDefault, d.MaxStacks);
                t.FightEndedSubs.Add(e);
                SetMods(e, e.Stacks);
                break;
            case EffectKind.EndOfTurnDamage:
                e.DamageType = e.Source.DamageType;
                t.TurnEndedSubs.Add(e); t.FightEndedSubs.Add(e);
                break;
            case EffectKind.EndOfTurnHealing:
                t.TurnEndedSubs.Add(e); t.FightEndedSubs.Add(e);
                break;
            case EffectKind.RandomMagnitude:
                e.TurnsLeft = c.TurnsOrDefault;
                e.Stacks = Inclusive(c.MinStacks ?? d.DefaultMinStacks, c.MaxStacks ?? d.DefaultMaxStacks);
                e.AppliedDuringTurn = t.Current.IsExecuting;
                SetMods(e, e.Stacks);
                t.TurnEndedSubs.Add(e); t.FightEndedSubs.Add(e);
                break;
            case EffectKind.AttackCharging:
                e.Stacks = Math.Min(c.StacksOrDefault, d.StacksRequired);
                t.FightEndedSubs.Add(e); t.AttackedSubs.Add(e);
                if (e.Stacks >= d.StacksRequired) { SetMods(e, 1); e.AppliedDuringTurn = t.IsAttacking; }
                break;
            case EffectKind.AttackCounting:
                e.AttacksLeft = c.Attacks ?? d.DefaultAttacks;
                e.AppliedDuringTurn = t.Other.IsAttacking && t.HasTarget;
                SetMods(e, 1);
                t.DefendedSubs.Add(e); t.FightEndedSubs.Add(e);
                break;
        }
    }

    private void Reapply(Effect e, ConfiguredEffect c)
    {
        var d = e.Def;
        switch (d.Kind)
        {
            case EffectKind.DamageOverTime when e.Stacks < d.MaxStacks:
            {
                int add = Math.Min(d.MaxStacks - e.Stacks, c.StacksOrDefault);
                e.Stacks += add;
                e.DamagePerProc += Math.Max(d.Damage is { } df ? RollEffect(e, df) : 0, 1) * add;
                SetMods(e, e.Stacks);
                break;
            }
            case EffectKind.Stacking when e.Stacks < d.MaxStacks:
                e.Stacks += Math.Min(d.MaxStacks - e.Stacks, c.StacksOrDefault);
                SetMods(e, e.Stacks);
                break;
            case EffectKind.AttackCharging when e.Stacks < d.StacksRequired:
                e.Stacks += Math.Min(d.StacksRequired - e.Stacks, c.StacksOrDefault);
                if (e.Stacks >= d.StacksRequired) { SetMods(e, 1); e.AppliedDuringTurn = e.Target.IsAttacking; }
                break;
        }
    }

    private void Remove(Effect e)
    {
        if (!e.Target.Effects.Remove(e)) return;
        OnRemoval(e);
    }

    private void OnRemoval(Effect e)
    {
        e.Active = false;
        e.ProcTicks = 0;
        SetMods(e, 0);
        var t = e.Target;
        t.TurnEndedSubs.Remove(e); t.FightEndedSubs.Remove(e); t.AttackedSubs.Remove(e); t.DefendedSubs.Remove(e);
    }

    private void ClearEffects(Fighter f)
    {
        foreach (var e in f.Effects.Snapshot) OnRemoval(e);
        f.Effects.Clear();
    }

    private void DotFired(Effect e)
    {
        EffectDamage(e, e.DamagePerProc);
        e.Procs++;
        if (e.Procs >= e.Def.ProcCount) Remove(e);
        else e.ProcTicks = Ticks(e.Def.ProcInterval);
    }

    /// <summary>ActiveCombatEffect.Damage: not through ward; effect lifesteal for the source.</summary>
    private void EffectDamage(Effect e, int damage)
    {
        var t = e.Target;
        if (t.Ward > 0) return;
        int mod = ModifyEffectDamage(e.Source, t, damage, e.Def.Id);
        int dealt = Damage(t, mod, e.Source, e.Def.Name);
        bool fromPlayer = e.Source.IsPlayer && !t.IsPlayer;
        if (fromPlayer && e.Def.Id == "MelvorBase:Bleed") Tally.EnemyBleedDamage += dealt;
        double ls = EffectStat(e.Source, "EffectLifesteal", e.Def.Id);
        if (ls > 0 && e.Source.Hp > 0)
        {
            int restored = Heal(e.Source, Math.Max((int)(dealt * ls), 1), "Effect lifesteal");
            if (fromPlayer) Tally.StolenHp += restored;
        }
    }

    private void EffectTurnEnded(Effect e)
    {
        var d = e.Def;
        switch (d.Kind)
        {
            case EffectKind.Stun or EffectKind.TurnCounting or EffectKind.RandomMagnitude:
                if (e.AppliedDuringTurn) { e.AppliedDuringTurn = false; return; }
                if (--e.TurnsLeft <= 0)
                {
                    if (d.Kind != EffectKind.RandomMagnitude && d.RemovalEffect is { } r) ApplyEffect(r, e.Target, e.Target);
                    Remove(e);
                }
                break;
            case EffectKind.EndOfTurnDamage:
                if (d.Damage is { } df) EffectDamage(e, RollEffect(e, df));
                break;
            case EffectKind.EndOfTurnHealing:
                if (d.Damage is { } hf) Heal(e.Target, RollEffect(e, hf), d.Name);
                break;
        }
    }

    private void EffectAttacked(Effect e, bool hit)
    {
        // AttackCharging: the charged bonus lasts for one attack.
        if (e.Stacks >= e.Def.StacksRequired)
        {
            if (e.AppliedDuringTurn) e.AppliedDuringTurn = false;
            else Remove(e);
        }
        else if (e.Def.RemoveOnMiss && !hit) Remove(e);
    }

    private void EffectDefended(Effect e)
    {
        if (e.AppliedDuringTurn) { e.AppliedDuringTurn = false; return; }
        if (--e.AttacksLeft <= 0) Remove(e);
    }

    // ---------------------------------------------------------------- results

    /// <summary>The player's and enemy's stats outside effects, while fighting.</summary>
    public (CombatantStats Player, CombatantStats Enemy) FightStats()
    {
        var st = BaseFightStats();
        return (st.P, st.E);
    }

    private StatState BaseFightStats(List<Effect>? effects = null)
    {
        var keep = _state;
        _state = State.Fighting;
        try { return Build(effects ?? []); }
        finally
        {
            _state = keep;
            Dirty();
        }
    }

    public IReadOnlyList<EffectApplier> Appliers => [.. _p.Triggers, .. _e.Triggers];
    public IReadOnlyList<(AttackDef Attack, double Chance)> PlayerAttackTable => _p.Attacks;
    public IReadOnlyList<(AttackDef Attack, double Chance)> EnemyAttackTable => _e.Attacks;
    public long FoodLeft => _foodLeft;
    /// <summary>The fight's modifiers (no triangle, no effects).</summary>
    public ModifierSet BaseModifiers => _ctx.Base;
}
