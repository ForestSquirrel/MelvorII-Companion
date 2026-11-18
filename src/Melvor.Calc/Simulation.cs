using System.Diagnostics;
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Calc;

public enum StopKind { Hours, Level, Supplies, Event }

/// <summary>When to stop: after Value hours, at skill level Value, when supplies (food, traps, bait) run out, or when Target happened Value times.</summary>
public sealed record SimStop(StopKind Kind, double Value, string? Target = null);

/// <summary>Something notable during a run, at a simulated time.</summary>
public sealed record SimLogEntry(double Hours, string Kind, string Id, string Text);

public sealed record SimResult(
    double Hours, long Actions, double XpGained, int StartLevel, int EndLevel, string StopReason, bool HitCap,
    IReadOnlyDictionary<string, double> Gained, IReadOnlyDictionary<string, double> Spent,
    IReadOnlyDictionary<string, double> Counters, IReadOnlyDictionary<string, int> Occurrences, IReadOnlyList<SimLogEntry> Log);

/// <summary>Food for auto-eat: how many there are and what one does.</summary>
public sealed record SimFood(string ItemId, long Count, int HealPerFood, double Limit, double Preservation);

/// <summary>
/// A skill's timed rare event (RareEventsComponent: GlobalTimedEvents, e.g. Thieving Aurora): rolled
/// every 60 s while the action runs; while active (Charges timer firings) it gives its bonuses and no
/// new one can start.
/// </summary>
public sealed record SimAurora(string Id, string Name, double Chance, int Charges);

/// <summary>A toolbelt slot, for the item lost on death.</summary>
public sealed record SimToolbeltSlot(string SlotId, string? ItemId, int Quantity, bool CanEquipQuantity);

/// <summary>
/// Shared machinery of the skill simulators. The game runs at 60 ticks per second (Godot's default
/// physics rate; Constants.TickInterval) and each skill has one TickTimer: an interval becomes
/// round(ms / tick) ticks and the action happens when it runs out. Nothing else happens between
/// timer firings, so the simulators jump from firing to firing; the result is the same as stepping
/// every tick. Random rolls follow the game's order and formulas (RollChance = NextDouble &lt; p,
/// weighted tables = Next(total weight)).
/// </summary>
public abstract class SkillSim
{
    public const double TicksPerSecond = 60;
    protected const double TickMs = 1000 / TicksPerSecond;
    public const double MaxHours = 1_000_000;
    public static readonly TimeSpan MaxWallClock = TimeSpan.FromSeconds(20);

    protected readonly Random Rng;
    protected long Tick;
    protected long ActionCount;
    protected double Xp;
    private readonly double _startXp;
    protected int Level;
    private readonly int _startLevel;
    private readonly SimStop _stop;
    protected readonly Dictionary<string, double> GainedItems = new(StringComparer.Ordinal);
    protected readonly Dictionary<string, double> SpentItems = new(StringComparer.Ordinal);
    protected readonly Dictionary<string, double> Counters = new(StringComparer.Ordinal);
    protected readonly Dictionary<string, int> Occurrences = new(StringComparer.Ordinal);
    protected readonly List<SimLogEntry> Log = [];
    protected string? StopNow;

    private SimAurora? _aurora;
    private long _nextAuroraTick;
    private int _auroraCharges;
    /// <summary>The skill's aurora is active: stats include its bonuses.</summary>
    protected bool AuroraActive => _auroraCharges > 0;

    private IReadOnlyList<ToolUse> _tools = [];
    private readonly Dictionary<string, long> _toolLeft = new(StringComparer.Ordinal);
    private Action<string>? _toolDepleted;
    private Func<string, string> _toolName = id => id;

    /// <summary>
    /// Consumable toolbelt items (see <see cref="ToolUse"/>). When one runs out, <paramref name="depleted"/>
    /// is told the slot (so the stats lose its bonuses) and the stats are recomputed.
    /// </summary>
    public SkillSim WithTools(IReadOnlyList<ToolUse> tools, Action<string> depleted, Func<string, string> name)
    {
        _tools = tools;
        foreach (var t in tools) _toolLeft[t.SlotId] = t.Quantity;
        _toolDepleted = depleted;
        _toolName = name;
        return this;
    }

    /// <summary>A ConsumesOn trigger fired (success: the action's outcome, for success/fail-only triggers).</summary>
    protected void Trigger(string type, bool? success = null)
    {
        foreach (var t in _tools)
        {
            if (t.Trigger != type || (t.Success is { } want && want != success)) continue;
            if (_toolLeft.GetValueOrDefault(t.SlotId) <= 0) continue;
            if (!Roll(t.Chance) || Roll(t.Preservation)) continue;
            Spend(t.ItemId, 1);
            if (--_toolLeft[t.SlotId] == 0)
            {
                Occur(t.ItemId, "tool", $"Ran out of {_toolName(t.ItemId)}: its bonuses end", log: true);
                _toolDepleted?.Invoke(t.SlotId);
                OnStatsChanged();
            }
        }
    }

    /// <summary>Enables the timed rare event (null: requirements not met or none).</summary>
    public SkillSim WithAurora(SimAurora? aurora)
    {
        _aurora = aurora;
        return this;
    }

    /// <summary>The aurora started or ended, or a tool ran out: recompute stats.</summary>
    protected abstract void OnStatsChanged();

    private void AuroraTimer()
    {
        if (_aurora is null) return;
        long period = Ticks(60_000);
        while (_nextAuroraTick <= Tick)
        {
            if (_auroraCharges > 0)
            {
                // ConsumesOn RareEventTimerFired: one charge per firing.
                if (--_auroraCharges == 0)
                {
                    Log.Add(new SimLogEntry(_nextAuroraTick * TickMs / 3_600_000, "aurora", _aurora.Id, $"{_aurora.Name} ended"));
                    OnStatsChanged();
                }
            }
            else if (Roll(_aurora.Chance))
            {
                _auroraCharges = _aurora.Charges;
                Count("Auroras");
                Occurrences[_aurora.Id] = Occurrences.GetValueOrDefault(_aurora.Id) + 1;
                Log.Add(new SimLogEntry(_nextAuroraTick * TickMs / 3_600_000, "rare", _aurora.Id, $"{_aurora.Name} ({_aurora.Charges} min of bonuses)"));
                OnStatsChanged();
            }
            _nextAuroraTick += period;
        }
    }

    protected SkillSim(double startXp, SimStop stop, int? seed)
    {
        Rng = seed is { } s ? new Random(s) : new Random();
        Xp = _startXp = startXp;
        Level = _startLevel = ExperienceTable.LevelFromXp(startXp);
        _stop = stop;
    }

    protected double Hours => Tick * TickMs / 3_600_000;
    protected static long Ticks(double ms) => Math.Max(1, (long)Math.Round(ms / TickMs, MidpointRounding.ToEven));
    protected bool Roll(double chance) => Rng.NextDouble() < chance;
    protected int NextInclusive(int lo, int hi) => hi <= lo ? lo : Rng.Next(lo, hi + 1);
    protected double NextDouble(double lo, double hi) => lo + Rng.NextDouble() * (hi - lo);

    protected void Count(string key, double by = 1) => Counters[key] = Counters.GetValueOrDefault(key) + by;
    protected void Gain(string item, double qty) { if (qty > 0) GainedItems[item] = GainedItems.GetValueOrDefault(item) + qty; }
    protected void Spend(string item, double qty) { if (qty > 0) SpentItems[item] = SpentItems.GetValueOrDefault(item) + qty; }

    /// <summary>Something that can be a stop target happened (an item drop, a species, an event).</summary>
    protected void Occur(string id, string kind, string text, bool log)
    {
        int n = Occurrences[id] = Occurrences.GetValueOrDefault(id) + 1;
        // The first few of each kind of thing are logged; deaths and rare species every time.
        if (log && Log.Count < 2000 && (n <= 5 || kind is "death" or "species"))
            Log.Add(new SimLogEntry(Hours, kind, id, text));
    }

    /// <summary>Adds XP; returns true when the level changed (stats may need recomputing).</summary>
    protected bool AddXp(double xp)
    {
        Xp += xp;
        int l = ExperienceTable.LevelFromXp(Xp);
        if (l == Level) return false;
        for (int i = Level + 1; i <= l; i++) Log.Add(new SimLogEntry(Hours, "level", $"level-{i}", $"Level {i}"));
        Level = l;
        return true;
    }

    /// <summary>One timer firing; returns the ticks until the next one.</summary>
    protected abstract long Step();

    /// <summary>Supplies left for a "until supplies run out" stop (null: this skill has none).</summary>
    protected abstract bool SuppliesLeft { get; }

    /// <summary>Ticks until the first firing.</summary>
    protected abstract long Start();

    public SimResult Run()
    {
        var clock = Stopwatch.StartNew();
        _nextAuroraTick = Ticks(60_000);
        long next = Start();
        string reason;
        bool cap = false;
        while (true)
        {
            Tick += next;
            AuroraTimer();
            next = Step();
            ActionCount++;
            if (StopNow is not null) { reason = StopNow; break; }
            if (Done() is { } r) { reason = r; break; }
            if (Hours >= MaxHours) { reason = $"Stopped at the {MaxHours:N0} hour limit"; cap = true; break; }
            if ((ActionCount & 0xFFF) == 0 && clock.Elapsed > MaxWallClock)
            {
                reason = $"Stopped after {MaxWallClock.TotalSeconds:0} s of computing ({Hours:N0} hours simulated)";
                cap = true;
                break;
            }
        }
        return new SimResult(Hours, ActionCount, Xp - _startXp, _startLevel, Level, reason, cap,
            GainedItems, SpentItems, Counters, Occurrences, Log);
    }

    private string? Done() => _stop.Kind switch
    {
        StopKind.Hours when Hours >= _stop.Value => $"Simulated {_stop.Value:N0} hours",
        StopKind.Level when Level >= _stop.Value => $"Reached level {Level}",
        StopKind.Supplies when !SuppliesLeft => "Ran out of supplies",
        StopKind.Event when _stop.Target is { } t && Occurrences.GetValueOrDefault(t) >= _stop.Value => $"Reached {_stop.Value:N0} × target",
        _ => null,
    };

    protected static List<(string Item, int Min, int Max, int Weight)> DropTable(JsonElement j, string key) =>
        j.TryGetProperty(key, out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Select(x => (x.GetProperty("Item").GetString()!, (int)ActionCtx.Num(x, "MinQuantity"),
                (int)ActionCtx.Num(x, "MaxQuantity"), (int)ActionCtx.Num(x, "Weight"))).Where(x => x.Item4 > 0).ToList()
            : [];

    /// <summary>WeightedTable.RollForItem: Next(total weight), first entry whose running sum exceeds it.</summary>
    protected T RollWeighted<T>(IReadOnlyList<T> items, Func<T, double> weight)
    {
        int total = (int)items.Sum(weight);
        int roll = Rng.Next(Math.Max(1, total));
        double sum = 0;
        foreach (var i in items)
        {
            sum += weight(i);
            if (roll < sum) return i;
        }
        return items[^1];
    }
}

/// <summary>
/// Thieving, per ThievingActionComponent.ActionTimerFiredHandler: a stunned firing only ends the stun;
/// otherwise an attempt succeeds with the success chance. A failure rolls damage 1..Damage (unless
/// avoided; auto-eat may follow; at 0 HP the player dies, loses a random toolbelt slot's item and
/// thieving stops) and a stun unless avoided. A success rolls currency, common and rare loot, advances
/// a stage (two on a skip) and, past the last stage, rolls completion loot and gives the XP.
/// </summary>
public sealed class ThievingSim : SkillSim
{
    private readonly Func<int, bool, ThievingStats> _statsAt;
    private ThievingStats _s;
    private readonly List<(string Item, int Min, int Max, int Weight)> _common, _rare, _completion;
    private readonly Func<string, string> _name;
    private readonly SimFood? _food;
    private long _foodLeft;
    private readonly int _maxHp, _autoEatAt;
    private int _hp;
    private bool _stunned;
    private int _stage = 1;
    private readonly IReadOnlyList<SimToolbeltSlot> _toolbelt;

    public ThievingSim(GameObject recipe, Func<int, bool, ThievingStats> statsAt, double startXp, SurvivalInfo survival, SimFood? food,
        IReadOnlyList<SimToolbeltSlot> toolbelt, Func<string, string> name, SimStop stop, int? seed)
        : base(startXp, stop, seed)
    {
        _statsAt = statsAt;
        _s = statsAt(Level, false);
        _common = DropTable(recipe.Json, "CommonDropTable");
        _rare = DropTable(recipe.Json, "RareDropTable");
        _completion = DropTable(recipe.Json, "CompletionDropTable");
        _name = name;
        _food = food;
        _foodLeft = food?.Count ?? 0;
        _maxHp = survival.MaxHp;
        _autoEatAt = (int)Math.Round(survival.Threshold * survival.MaxHp, MidpointRounding.ToEven);
        _hp = _maxHp;
        _toolbelt = toolbelt;
    }

    protected override bool SuppliesLeft => _food is not null && _foodLeft > 0;
    protected override void OnStatsChanged() => _s = _statsAt(Level, AuroraActive);
    protected override long Start() => Ticks(_s.IntervalMs);

    protected override long Step()
    {
        if (_stunned)
        {
            _stunned = false;
            return Ticks(_s.IntervalMs);
        }
        Count("Attempts");
        bool success = Roll(_s.SuccessChance);
        Trigger("ThievingActionPerformed", success);
        if (!success)
        {
            Count("Failed attempts");
            int dmg = NextInclusive(1, Math.Max(1, _s.Damage));
            if (_s.Damage > 0 && !Roll(_s.DamageAvoid)) TakeDamage(dmg);
            if (StopNow is not null) return 1;
            if (!Roll(_s.StunAvoid))
            {
                _stunned = true;
                Count("Stuns");
                return Ticks(_s.StunMs);
            }
            Count("Stuns avoided");
            return Ticks(_s.IntervalMs);
        }

        Count("Successes");
        if (Roll(_s.CurrencyChance) && _s.CurrencyId is { } cur)
        {
            long q = _s.CurrencyMax <= _s.CurrencyMin ? _s.CurrencyMin : _s.CurrencyMin + (long)(Rng.NextDouble() * (_s.CurrencyMax - _s.CurrencyMin + 1));
            Gain(cur, q);
        }
        if (Roll(_s.CommonChance)) Drop(_common, "common", log: false);
        if (Roll(_s.RareChance)) Drop(_rare, "rare", log: true);
        _stage += Roll(_s.SkipStage) ? 2 : 1;
        if (_stage > _s.Stages)
        {
            Count("Completions");
            Drop(_completion, "completion", log: true);
            if (AddXp(_s.XpPerCompletion)) _s = _statsAt(Level, AuroraActive);
            Trigger("GainExperience");
            _stage = 1;
        }
        return Ticks(_s.IntervalMs);
    }

    private void Drop(List<(string Item, int Min, int Max, int Weight)> table, string kind, bool log)
    {
        if (table.Count == 0) return;
        var d = RollWeighted(table, x => x.Weight);
        int q = (int)Math.Floor(NextInclusive(d.Min, d.Max) * (1 + _s.Fortune / 100));
        if (Roll(_s.Doubling)) q *= 2;
        Gain(d.Item, q);
        Occur(d.Item, kind, $"{(kind == "rare" ? "Rare drop" : "Completion drop")}: {q} × {_name(d.Item)}", log);
    }

    private void TakeDamage(int dmg)
    {
        int dealt = Math.Min(dmg, _hp);
        _hp -= dealt;
        Count("Damage taken", dealt);
        if (_hp == 0)
        {
            Die();
            return;
        }
        // FoodComponent.AutoEat: at or below the threshold, eat enough to reach the limit.
        if (_food is null || _foodLeft <= 0 || _hp > _autoEatAt) return;
        int n = (int)Math.Max(1, Math.Floor((_food.Limit * _maxHp - _hp) / _food.HealPerFood));
        n = (int)Math.Min(n, _foodLeft);
        _hp = Math.Min(_maxHp, _hp + n * _food.HealPerFood);
        Count("Meals");
        if (!Roll(_food.Preservation))
        {
            _foodLeft -= n;
            Spend(_food.ItemId, n);
            Count("Food eaten", n);
        }
        else Count("Meals preserved");
    }

    /// <summary>ThievingActionComponent.HealthSelfCurrentChangedHandler at 0 HP.</summary>
    private void Die()
    {
        Count("Deaths");
        _hp = _maxHp;
        string lost = "nothing (empty slot)";
        if (_toolbelt.Count > 0)
        {
            var slot = _toolbelt[Rng.Next(0, _toolbelt.Count)];
            if (slot.ItemId is { } item)
            {
                int q = slot.CanEquipQuantity ? (int)Math.Max(slot.Quantity * 0.1, 1) : slot.Quantity;
                Spend(item, q);
                lost = $"{q} × {_name(item)}";
            }
        }
        Occur("death", "death", $"Died: lost {lost}; thieving stops", log: true);
        StopNow = "Died (thieving stops)";
    }
}

/// <summary>
/// Hunting, per HuntingActionComponent / ActiveHuntingAnimal: surveys until tracks are found (the 3rd
/// always finds them; each survey may give one survey product per hunt), tracking steps (a skip moves
/// two while more than one is left; journal XP per step), then trap attempts. The rare species is
/// rolled when trapping starts (once per hunt). An attempt spends a trap (unless preserved) and a bait;
/// a catch rolls size (journal level), products × size (doubled, ×2 for a rare species), species extras,
/// XP × size and journal XP. A miss stacks the trap's fail bonus and re-tracks the minimum steps unless
/// reattempted. Journal level-ups and running out of bait change the stats.
/// </summary>
public sealed class HuntingSim : SkillSim
{
    private enum State { Surveying, Tracking, Trapping }

    private readonly Func<int, int, bool, bool, HuntingStats> _statsAt;
    private HuntingStats _s;
    private readonly Func<string, string> _name;
    private readonly Func<string, (string Name, IReadOnlyList<(string Item, int Qty, double Chance, bool Collectable)> Extras)> _species;
    private readonly bool _discovered;
    private double _journalXp;
    private int _journalLevel, _journalCap;
    private long _traps, _bait;
    private State _state;
    private int _surveyFails, _requiredSteps, _step, _failCount;
    private bool _speciesSet, _allowSurvey = true;
    private string? _currentSpecies;

    public HuntingSim(Func<int, int, bool, bool, HuntingStats> statsAt, double startXp, double journalXp, long traps, long bait,
        Func<string, string> name, Func<string, (string, IReadOnlyList<(string, int, double, bool)>)> species, SimStop stop, int? seed)
        : base(startXp, stop, seed)
    {
        _statsAt = statsAt;
        _journalXp = journalXp;
        _traps = traps;
        _bait = bait;
        _s = statsAt(Level, MoreProgressReader.JournalLevel(journalXp), bait > 0, false);
        // The calculator caps the journal level (1 for animals not logged to the journal).
        _journalLevel = _s.JournalLevel;
        _usesBait = _s.BaitItem is not null;
        _journalCap = MoreProgressReader.JournalLevel(journalXp) > _s.JournalLevel ? _s.JournalLevel : MoreProgressReader.JournalLevelCap;
        _discovered = _s.Discovered;
        _name = name;
        _species = species;
    }

    protected override bool SuppliesLeft => (_s.Trapless || _traps > 0) && (!_usesBait || _bait > 0);
    private bool _usesBait;
    private void Restat() => _s = _statsAt(Level, _journalLevel, _usesBait && _bait > 0, AuroraActive);
    protected override void OnStatsChanged() => Restat();

    protected override long Start()
    {
        ResetTracking();
        _state = State.Surveying;
        return Ticks(_s.SurveyMs);
    }

    private void ResetTracking()
    {
        _failCount = 0;
        _surveyFails = 0;
        _currentSpecies = null;
        _speciesSet = false;
        _requiredSteps = _discovered ? NextInclusive(_s.StepsMin, _s.StepsMax) : _s.StepsMax * 4;
        _step = 0;
    }

    private void Refresh(bool levelChanged)
    {
        int jl = Math.Min(MoreProgressReader.JournalLevel(_journalXp), _journalCap);
        bool jlChanged = jl != _journalLevel;
        if (jlChanged)
        {
            _journalLevel = jl;
            Log.Add(new SimLogEntry(Hours, "journal", $"journal-{jl}", $"Journal level {jl}"));
        }
        if (levelChanged || jlChanged) Restat();
    }

    protected override long Step()
    {
        switch (_state)
        {
            case State.Surveying:
                Count("Surveys");
                if (_surveyFails >= 2 || Roll(_s.TrackChance)) { _state = State.Tracking; _step = 0; }
                else _surveyFails++;
                if (_allowSurvey)
                    foreach (var p in _s.SurveyProducts)
                        if (Roll(p.Chance))
                        {
                            double q = p.Quantity * (Roll(_s.Doubling) ? 2 : 1);
                            Gain(p.Item, (int)q);
                            _allowSurvey = false;
                        }
                break;
            case State.Tracking:
                Count("Tracking steps");
                if (_discovered) _journalXp += _s.JournalTrackXp;
                _step += _requiredSteps - _step > 1 && Roll(_s.SkipStep) ? 2 : 1;
                if (_step >= _requiredSteps) EnterTrapping();
                Refresh(false);
                break;
            case State.Trapping:
                Attempt();
                break;
        }
        if (StopNow is not null) return 1;
        if (_state == State.Surveying) return Ticks(_s.SurveyMs);
        return _step != _requiredSteps
            ? Ticks(NextDouble(_s.TrackMinMs, _s.TrackMaxMs))
            : Ticks(NextDouble(_s.TrapMinMs, _s.TrapMaxMs));
    }

    private void EnterTrapping()
    {
        _state = State.Trapping;
        if (!_speciesSet && _s.Species.Count > 0)
        {
            if (Roll(_s.RareSpeciesChance)) _currentSpecies = RollWeighted(_s.Species, x => x.Weight).Species;
            _speciesSet = true;
        }
    }

    private void Attempt()
    {
        if (!_s.Trapless && _traps <= 0) { StopNow = "Ran out of traps"; return; }
        Count("Trap attempts");
        int k = _failCount;
        if (!_s.Trapless && !Roll(Math.Clamp(_s.Preservation + k * _s.FailPreservation, 0, 1)))
        {
            _traps--;
            Spend(_s.TrapItem!, 1);
        }
        bool hadBait = false;
        if (_s.BaitItem is not null && _bait > 0)
        {
            _bait--;
            Spend(_s.BaitItem, 1);
            hadBait = true;
        }
        double p = Math.Clamp(_s.TrapBase + _s.TrapFlat + k * _s.FailFlat + _s.TrapBase * (_s.TrapIncreased + k * _s.FailIncreased), 0, 1);
        if (Roll(p)) Catch(k);
        else
        {
            Count("Missed attempts");
            _failCount++;
            if (!Roll(_s.Reattempt))
            {
                _requiredSteps += _s.StepsMin;
                _state = State.Tracking;
            }
        }
        // The bait's bonus stops when the last one is used.
        if (hadBait && _bait == 0) Restat();
    }

    private void Catch(int fails)
    {
        Count("Catches");
        if (_discovered) _journalXp += _s.JournalTrapXp;
        double l = _journalLevel / 100.0;
        double size = (NextDouble(0.5 + l, 1.3 + l) + NextDouble(0.5 + l, 1.3 + l)) / 2; // StatPercentage of size and weight
        double dbl = Math.Clamp(_s.Doubling + fails * _s.FailDoubling, 0, 1);
        foreach (var p in _s.Products)
            if (Roll(p.Chance))
            {
                double q = Math.Max(1, p.Quantity * size);
                if (Roll(dbl)) q *= 2;
                if (_currentSpecies is not null) q *= 2;
                Gain(p.Item, Math.Max(1, (int)Math.Floor(q)));
            }
        if (_currentSpecies is { } sp)
        {
            var (spName, extras) = _species(sp);
            Count("Rare species");
            Occur(sp, "species", $"Rare species: {spName}", log: true);
            foreach (var (item, qty, chance, collectable) in extras)
                if (Roll(chance))
                {
                    int q = qty * (Roll(dbl) ? 2 : 1);
                    Gain(item, q);
                    Occur(item, collectable ? "collectable" : "extra", $"{(collectable ? "Collectable" : "Extra")}: {q} × {_name(item)} ({spName})", log: true);
                }
        }
        bool lv = AddXp(_s.XpPerCatch * size);
        Trigger("GainExperience");
        _allowSurvey = true;
        ResetTracking();
        _state = State.Surveying;
        Refresh(lv);
    }
}

/// <summary>
/// Astrology, per AstrologyActionComponent.ActionTimerFiredHandler: each study gives knowledge and XP
/// and rolls every event the constellation has (with the global ones). Table events roll one entry of
/// their weighted list (observations, rare events); item events give base + uniform(0, level × scaling)
/// items, doubled by chance. A bonuses event (Blue/Blood Moon, Aurora) can't happen while one is
/// active; here its charges are assumed used up elsewhere, so it never blocks the next one.
/// </summary>
public sealed class AstrologySim : SkillSim
{
    private readonly Func<int, bool, AstrologyStats> _statsAt;
    private AstrologyStats _s;
    private readonly GameData _data;
    private readonly Func<string, bool> _requirementsMet;

    public AstrologySim(GameData data, Func<int, bool, AstrologyStats> statsAt, double startXp, Func<string, bool> requirementsMet, SimStop stop, int? seed)
        : base(startXp, stop, seed)
    {
        _data = data;
        _statsAt = statsAt;
        _s = statsAt(Level, false);
        _requirementsMet = requirementsMet;
    }

    protected override bool SuppliesLeft => true;
    protected override void OnStatsChanged() => _s = _statsAt(Level, AuroraActive);
    protected override long Start() => Ticks(_s.IntervalMs);

    protected override long Step()
    {
        Count("Studies");
        Count("Knowledge", _s.Knowledge);
        bool levelUp = AddXp(_s.Xp);
        Trigger("AstrologyConstellationStudied");
        Trigger("GainExperience");
        foreach (var e in _s.Events)
            if (e.RequirementsMet == true && Roll(e.Chance)) Execute(e.Id, 0);
        if (levelUp) _s = _statsAt(Level, AuroraActive);
        return Ticks(_s.IntervalMs);
    }

    private GameObject? Event(string id) => _data.Get("AstrologyItemEvent", id) ?? _data.Get("AstrologyTableEvent", id)
        ?? _data.Get("AstrologyObservationEvent", id) ?? _data.Get("AstrologyBonusesEvent", id);

    private void Execute(string id, int depth)
    {
        if (depth > 8 || Event(id) is not { } e || !_requirementsMet(id)) return;
        string name = e.DisplayName ?? id;
        switch (e.Type)
        {
            case "AstrologyTableEvent":
                if (e.Json.TryGetProperty("Events", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
                {
                    var entries = list.EnumerateArray().Select(x => (Id: ActionCtx.Str(x, "Event") ?? "", W: ActionCtx.Num(x, "Weight"))).ToList();
                    Execute(RollWeighted(entries, x => x.W).Id, depth + 1);
                }
                return;
            case "AstrologyItemEvent":
            {
                string item = ActionCtx.Str(e.Json, "Item") ?? "";
                int q = (int)ActionCtx.Num(e.Json, "BaseQuantity") + NextInclusive(0, Level * (int)ActionCtx.Num(e.Json, "LevelScalingQuantity"));
                if (Roll(_s.ItemDoubling)) q *= 2;
                Gain(item, q);
                Count("Sightings");
                Occur(id, "sighting", $"{name}: {q} × {_data.Get("Item", item)?.DisplayName ?? item}", log: true);
                return;
            }
            case "AstrologyBonusesEvent":
                Count("Rare events");
                Occur(id, "rare", $"Rare event: {name}", log: true);
                return;
            default:
                bool nothing = id.Contains("NothingObservation", StringComparison.Ordinal);
                Count(nothing ? "Silent observations" : "Observations");
                string text = ActionCtx.Str(e.Json, "Observation") ?? name;
                Occur(id, "observation", nothing ? text : $"Observation: {text}", log: !nothing);
                return;
        }
    }
}
