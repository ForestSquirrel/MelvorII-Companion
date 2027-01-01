// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Find the best loadout for one enemy or dungeon. Scope "owned": items in the bank or worn (or in a saved
/// loadout); "reachable" ("If I farm a bit"): also items with a way to get them at your levels (a recipe
/// you can do, a drop from an area or dungeon you can enter, a shop purchase you can buy, a chest you can
/// get) whose ingredients you have or can get too, very rare drops (under 1 in 1,000) only with
/// <see cref="OptimizeRequest.IncludeRare"/>. Equip requirements always apply. Prayers and the imbuement:
/// "search" (best of the ones you unlocked), "keep" (the fighting setup's) or "none". Pinned keys:
/// equipment slots, "tb:" + combat toolbelt slot, "pr:" + prayer slot index, "imb" (a pinned prayer or imbuement is
/// kept while "search" finds the rest). <see cref="OptimizeRequest.Spell"/>: the only spell to use ("" = none).
/// </summary>
public sealed record OptimizeRequest(
    string Target, CombatRequest? Combat, string Scope, bool IncludeRare, Dictionary<string, string?>? Pinned,
    string? Stance, string? Style, Dictionary<string, string?>? Toolbelt, string Prayers = "search", string Imbuement = "search",
    bool NonConsumableToolbelt = false, string? Spell = null);

/// <summary>
/// The planner's loadout search settings (as in <see cref="OptimizeRequest"/>): prayers and the imbuement "search" (best of the
/// ones you unlocked) or "none"; NonConsumableToolbelt: only toolbelt items never used up. Always items you own.
/// </summary>
public sealed record PlanLoadoutDto(string Prayers = "search", string Imbuement = "search", bool NonConsumableToolbelt = false)
{
    public static readonly PlanLoadoutDto Default = new();

    /// <summary>Unknown modes read as "search".</summary>
    public PlanLoadoutDto Normalized() => this with { Prayers = Mode(Prayers), Imbuement = Mode(Imbuement) };

    /// <summary>For cache keys: searches with different settings differ.</summary>
    internal string Key => $"{Mode(Prayers)}/{Mode(Imbuement)}/{(NonConsumableToolbelt ? "nc" : "all")}";

    private static string Mode(string? m) => m == "none" ? "none" : "search";
}

public sealed record OptimizeCandidateDto(
    IReadOnlyDictionary<string, string> Equipment, IReadOnlyList<ObjectRefDto> Items, ObjectRefDto Stance, ObjectRefDto? Spell,
    IReadOnlyDictionary<string, string> Toolbelt, IReadOnlyList<ObjectRefDto> ToolbeltItems, IReadOnlyList<ObjectRefDto> Prayers, ObjectRefDto? Imbuement,
    double KillsPerHour, double DungeonsPerHour, double XpPerHour, double DamageTakenPerHour, double FoodPerHour, double AmmoPerHour,
    double DeathsPerHour, double PrayerPointsPerHour, IReadOnlyList<ItemRateDto> Used, IReadOnlyList<ObjectRefDto> NotOwned)
{
    public double RunesPerHour { get; init; }
    public double ConsumablesPerHour { get; init; }
}

public sealed record OptimizeResultDto(IReadOnlyList<OptimizeCandidateDto> Best, int Screened, int Simulated, double Ms, IReadOnlyList<string> Notes);

internal sealed partial class SimView
{
    public CalcView? Calc { get; set; }

    private readonly JobSlot<JobStatusDto<OptimizeResultDto>> _optimizing = new();

    private LoadoutCatalog Catalog => lk.Loadouts;

    // Keep hypothetical progress local to loadout searches. A missing bank already
    // makes every slot pool unrestricted and null Copies means unlimited stock.
    // The ranker still needs a player to check each spell against the proposed weapon.
    private readonly Lazy<PlayerState> _maxedPlayer = new(() => MaxedPlayer(lk.Data));

    internal static PlayerState MaxedPlayer(GameData data)
    {
        var xp = data.OfType("SkillNavigationOption").Select(s => ActionCtx.Str(s.Json, "Entity"))
            .OfType<string>().Concat(TrainableSkills).Distinct(StringComparer.Ordinal)
            .ToDictionary(id => id, _ => ExperienceTable.XpForLevel(ExperienceTable.SkillCap), StringComparer.Ordinal);
        // Include spells gated by kill counts. Never assume a staff is equipped.
        var stats = new AllStatistics(new Dictionary<string, double>(), new Dictionary<string, Dictionary<string, double>>
        {
            ["MelvorBase:CombatEnemyKilled"] = data.OfType("Enemy").ToDictionary(e => e.Id, _ => (double)int.MaxValue),
        });
        return new PlayerState(new PlayerStateParts(xp, stats, new Dictionary<string, int>(), new HashSet<string>(),
            new Dictionary<string, ConstellationNodes>(), new HashSet<string>(), new HashSet<string>(),
            new Dictionary<string, int>(), [], default, new Dictionary<string, QuestProgress>(), 0), data);
    }

    // One idle session per simulator. Taking it out while in use prevents a
    // cancelled job and its replacement from mutating the same projections.
    private sealed record SearchCache(SaveFile? Snapshot, string Key, EnemyLoadouts Search, PreparedOptimizerPool Pool);
    private SearchCache? _lastSearch;

    public OptimizeResultDto Optimize(OptimizeRequest req, CancellationToken cancel = default, Action<OptimizerProgress>? progress = null)
    {
        var clock = Stopwatch.StartNew();
        var t = Target(req.Target) ?? throw new InvalidOperationException("Pick an enemy or a dungeon.");
        cancel.ThrowIfCancellationRequested();
        var snapshot = save?.Current;
        var ctx = PrepareOptimizer(req, t.Enemy, t.Area);
        var notes = ctx.Notes;
        cancel.ThrowIfCancellationRequested();
        OptimizerResult result;
        if (t.IsDungeon)
            result = MultiLoadouts.Dungeon(ctx.Input, ctx.Player, Catalog, cancel, progress);
        else
        {
            string key = WorldFightSearch.GearKey(ctx.Input) + "|" + req.Scope + "|" + JsonSerializer.Serialize(req.Spell);
            var cached = Interlocked.Exchange(ref _lastSearch, null);
            if (cached is null || !ReferenceEquals(cached.Snapshot, snapshot) || cached.Key != key)
                cached = new(snapshot, key, new(ctx.Player, Catalog), PreparedOptimizerPool.Build(ctx.Input));
            result = cached.Search.Find(ctx.Input, cached.Pool, null, false, cancel, progress, alternatives: true);
            if (ReferenceEquals(save?.Current, snapshot)) Interlocked.CompareExchange(ref _lastSearch, cached, null);
        }
        notes.AddRange(result.Notes);
        var best = result.Best.Select(c => CandidateDto(c, ctx)).ToList();
        return new OptimizeResultDto(best, result.Screened, result.Simulated, clock.Elapsed.TotalMilliseconds, notes);
    }

    /// <summary>
    /// The planner's "find best loadout" for one enemy: items you own, slots you haven't unlocked kept empty, best by kills
    /// per hour (<paramref name="bigHitAt"/>: by hits per hour of at least that damage); <paramref name="style"/> / <paramref name="stance"/>:
    /// only that combat style or attack stance (null: any); <paramref name="exclude"/>: items it may not use (see <see cref="CombatOptimizer.Without"/>);
    /// <paramref name="settings"/>: the plan's loadout settings (null: defaults).
    /// The loadout and its simulated run (kills, drops, uses, XP per hour); null when nothing can fight it.
    /// </summary>
    internal (OptimizeCandidateDto Loadout, RunSummary Run)? BestLoadout(string enemyId, Action<OptimizerProgress>? progress, CancellationToken cancel,
        string? style = null, string? stance = null, int? bigHitAt = null, IReadOnlySet<string>? exclude = null, PlanLoadoutDto? settings = null)
    {
        if (Target(enemyId) is not { } target) return null;
        var search = new TaskSearch(this, target.Enemy, target.Area, settings ?? PlanLoadoutDto.Default);
        return search.Find(target.Enemy, target.Area, progress, cancel, style, stance, bigHitAt, exclude, exploreEvades: false).Best;
    }

    internal sealed record TaskGear((OptimizeCandidateDto Loadout, RunSummary Run)? Best,
        IReadOnlyDictionary<string, (OptimizeCandidateDto Loadout, RunSummary Run)?> Alternatives);

    // A boss deadline can reuse the measured finalists. Guild events can change who
    // makes the shortlist, so keep the simulations for a bounded set of recent fights.
    private readonly record struct TaskKey(string? Area, string Enemy, string Gear, string Excluded,
        string? Style, string? Stance, int MinPrayerCost);
    private readonly ConcurrentDictionary<TaskKey, IReadOnlyList<OptimizerCandidate>> _dungeonRuns = new();
    private readonly ConcurrentDictionary<TaskKey, CombatOptimizer.GuildSearch> _guildRuns = new();

    /// <summary>One plan's eligible gear. Each set of supply exclusions gets its own reusable pool.</summary>
    internal sealed class TaskSearch
    {
        private readonly SimView _view;
        private readonly PlayerState? _player;
        private readonly OptimizerContext _context;
        private readonly EnemyLoadouts? _ordinary;
        internal OptimizerInput Input => _context.Input;
        internal string? Warning { get; private set; }
        private readonly Dictionary<string, (OptimizerInput Input, PreparedOptimizerPool Pool)> _pools = new(StringComparer.Ordinal);
        private string? _key;
        internal string Key => _key ??= WorldFightSearch.GearKey(_context.Input);

        internal TaskSearch(SimView view, GameObject enemy, GameObject? area, PlanLoadoutDto settings,
            IReadOnlyDictionary<string, IReadOnlyList<string>>? tasks = null, WorldSnapshot? world = null,
            IReadOnlyDictionary<string, string?>? entryTools = null)
        {
            _view = view;
            var s = settings.Normalized();
            var pins = view.LockedSlotPins(world?.State(view.Data));
            if (entryTools is not null)
                foreach (var (slot, item) in entryTools)
                    if (!pins.TryAdd(slot, item)) throw new InvalidOperationException("The dungeon requires a tool in a locked slot.");
            _context = view.PrepareOptimizer(new OptimizeRequest(enemy.Id, null, "owned", false, pins, null, null, null,
                s.Prayers, s.Imbuement, s.NonConsumableToolbelt), enemy, area, world);
            if (world is null) _player = _context.Player;
            if (world is null) _ordinary = new(_context.Player, view.Catalog);
            if (tasks is not null)
                _context = _context with { Input = _context.Input with { SlayerTask = false, SlayerTargets = tasks } };
        }

        private (OptimizerInput Input, PreparedOptimizerPool Pool) Prepare(string key, IReadOnlySet<string>? exclude)
        {
            if (_pools.TryGetValue(key, out var prepared)) return prepared;
            var source = exclude is { Count: > 0 } ? CombatOptimizer.Without(_context.Input, exclude) : _context.Input;
            return _pools[key] = (source, PreparedOptimizerPool.Build(source));
        }

        internal (OptimizeCandidateDto Loadout, RunSummary Run)? WithoutPrayers(GameObject enemy, GameObject? area,
            OptimizeCandidateDto original, int? bigHitAt)
        {
            var (input, pool) = Prepare("", null);
            var gear = new CombatLoadout(original.Equipment, original.Stance.Id, original.Spell?.Id, [], input.Food,
                input.SlayerTask, input.SlayerTargets);
            return Gear(pool.Replay(enemy, area, gear, original.Toolbelt, original.Imbuement?.Id,
                bigHitAt, input.FinalKills, recordHits: true));
        }

        internal (OptimizeCandidateDto Loadout, RunSummary Run)? SinglePrayer(GameObject enemy, GameObject? area,
            OptimizeCandidateDto original, CancellationToken cancel)
        {
            var (input, pool) = Prepare("", null);
            var slot = input.Slots.FirstOrDefault(s => s.SlotId.StartsWith(CombatOptimizer.PrayerPrefix, StringComparison.Ordinal));
            if (slot is null || slot.Pool.Count == 0 || original.Prayers.Count > 0) return null;
            var fight = PreparedFight.Build(input.Data, enemy, area);
            var gear = new Dictionary<string, string>(original.Equipment);
            foreach (var (key, tool) in original.Toolbelt) gear[CombatOptimizer.ToolbeltPrefix + key] = tool;
            var choices = slot.Pool.Select(id => input.Data.Get("Prayer", id)).OfType<GameObject>()
                .GroupBy(PrayerRules.BaseCost).MinBy(g => g.Key);
            double Score(GameObject prayer)
            {
                cancel.ThrowIfCancellationRequested();
                gear[slot.SlotId] = prayer.Id;
                return CombatOptimizer.ScoreLoadout(pool, fight, new(gear, original.Stance.Id, original.Spell?.Id, 0),
                    null, input.SlayerTask, input.SlayerTargets, out _);
            }
            if (choices?.MaxBy(Score) is not { } best) return null;
            var pick = new LoadoutPick(original.Stance.Id, original.Spell?.Id, original.Equipment, original.Toolbelt,
                [best.Id], original.Imbuement?.Id, original.KillsPerHour);
            return Confirm(input with { Enemy = enemy, Area = area }, pick, cancel);
        }

        internal (OptimizeCandidateDto Loadout, RunSummary Run)? Confirm(OptimizerInput input, LoadoutPick pick, CancellationToken cancel)
        {
            var (_, pool) = Prepare("", null);
            return Gear(EnemyLoadouts.Confirm(input, pool, pick, cancel));
        }

        internal (OptimizeCandidateDto Loadout, RunSummary Run)? FoodAlternative(GameObject enemy, GameObject? area,
            OptimizeCandidateDto original, double foodPerCombatHour, CancellationToken cancel)
        {
            var (input, pool) = Prepare("", null);
            var basis = new LoadoutPick(original.Stance.Id, original.Spell?.Id, original.Equipment, original.Toolbelt,
                original.Prayers.Select(p => p.Id).ToArray(), original.Imbuement?.Id, original.KillsPerHour);
            if (_player is null || LightSearch.FoodAlternative(input with { Enemy = enemy, Area = area }, pool,
                _player, basis, foodPerCombatHour, cancel) is not { } pick) return null;
            return Confirm(input with { Enemy = enemy, Area = area }, pick, cancel);
        }

        internal TaskGear Find(GameObject enemy, GameObject? area, Action<OptimizerProgress>? progress, CancellationToken cancel,
            string? style, string? stance, int? bigHitAt, IReadOnlySet<string>? exclude, bool exploreEvades,
            int minPrayerCost = 0, bool spendPrayer = false, DungeonTarget? dungeon = null, string? guildMeasure = null)
        {
            cancel.ThrowIfCancellationRequested();
            string key = exclude is null ? "" : string.Join(",", exclude.Order(StringComparer.Ordinal));
            TaskKey? search = (dungeon is not null || guildMeasure is not null) && bigHitAt is null && !exploreEvades && !spendPrayer
                ? new(area?.Id, dungeon?.Boss ?? enemy.Id, Key, key, style, stance, minPrayerCost) : null;
            if (search is { } cached)
            {
                if (dungeon is not null && _view._dungeonRuns.TryGetValue(cached, out var runs))
                    return BossGear(dungeon, runs);
                if (guildMeasure is not null && _view._guildRuns.TryGetValue(cached, out var shared))
                    return GuildGear(guildMeasure, shared.For(guildMeasure, cancel, progress));
            }
            var prepared = Prepare(key, exclude);
            var input = prepared.Input;
            PreparedFight Fight() => PreparedFight.Build(input.Data, enemy, area);
            var options = new OptimizerSearchOptions(input.Pinned, input.Start, stance, style, input.SlayerTask, input.SlayerTargets,
                BigHitAt: bigHitAt, StartStance: input.StartStance, StartSpell: input.StartSpell, RecordHits: true, ExploreEvades: exploreEvades,
                MinPrayerCost: minPrayerCost, SpendPrayer: spendPrayer, GuildMeasure: guildMeasure);
            if (guildMeasure is not null && search is { } guildKey)
            {
                if (_view._guildRuns.Count >= 24) _view._guildRuns.Clear();
                var matching = _view._guildRuns.GetOrAdd(guildKey, _ => new(prepared.Pool, Fight(), options));
                return GuildGear(guildMeasure, matching.For(guildMeasure, cancel, progress));
            }
            var request = input with { Enemy = enemy, Area = area, Style = style, Stance = stance, BigHitAt = bigHitAt };
            bool ordinary = _ordinary is not null && dungeon is null && area?.Type != "Dungeon" &&
                guildMeasure is null && !exploreEvades && !spendPrayer && minPrayerCost == 0;
            var result = ordinary
                ? _ordinary!.Find(request, prepared.Pool, exclude, true, cancel, progress)
                : CombatOptimizer.Find(prepared.Pool, Fight(), options, cancel, progress);
            Warning = ordinary && result.Best.Count == 0 ? result.Notes.FirstOrDefault() : null;
            if (guildMeasure is not null) return GuildGear(guildMeasure, result);
            if (dungeon is not null)
            {
                if (search is { } id)
                {
                    if (_view._dungeonRuns.Count >= 64) _view._dungeonRuns.Clear();
                    _view._dungeonRuns[id] = result.Best;
                }
                return BossGear(dungeon, result.Best);
            }
            // Keep the ordinary winner unchanged and cache the other measures from this same search.
            // Damage and kills share a search. Threshold searches have their own cache key.
            var alternatives = new Dictionary<string, (OptimizeCandidateDto Loadout, RunSummary Run)?>(StringComparer.Ordinal);
            if (bigHitAt is not null) alternatives["hits"] = Gear(WorldFightSearch.Faster(result, "hits"));
            else
            {
                alternatives["kills"] = Gear(WorldFightSearch.Faster(result, "kills"));
                if (input.SlayerTargets?.ContainsKey(enemy.Id) == true)
                {
                    alternatives["slayerCoins"] = Gear(WorldFightSearch.Faster(result, "slayerCoins"));
                    alternatives["slayerXp"] = Gear(WorldFightSearch.Faster(result, "slayerXp"));
                }
                alternatives["damage"] = Gear(WorldFightSearch.Faster(result, "damage"));
                if (spendPrayer) alternatives["prayerPoints"] = Gear(WorldFightSearch.Faster(result, "prayerPoints"));
                if (exploreEvades) alternatives["evades"] = Gear(WorldFightSearch.Faster(result, "evades"));
            }
            if (ordinary && bigHitAt is null)
            {
                int i = 0;
                foreach (var other in EnemyLoadouts.Alternatives(result)) alternatives["near-" + i++] = Gear(other);
            }
            return new TaskGear(Gear(result.Best.FirstOrDefault()), alternatives);
        }

        private (OptimizeCandidateDto, RunSummary)? Gear(OptimizerCandidate? c) =>
            c is null ? null : (_view.CandidateDto(c, _context), c.Run);

        private TaskGear GuildGear(string measure, OptimizerResult result) => new(Gear(result.Best.FirstOrDefault()),
            new Dictionary<string, (OptimizeCandidateDto, RunSummary)?> { [measure] = Gear(WorldFightSearch.Faster(result, measure)) });

        private TaskGear BossGear(DungeonTarget dungeon, IReadOnlyList<OptimizerCandidate> runs)
        {
            // A faster clear can still miss the boss deadline. Compare
            // finalists by qualifying kills per hour of the entire run.
            double Rate(OptimizerCandidate c) => dungeon.Rate(c.Run.Dungeon);
            var first = runs.FirstOrDefault(c => Rate(c) > 0);
            var better = first is null ? null : runs
                .Where(c => c.Run.DeathsPerHour <= first.Run.DeathsPerHour && Rate(c) > Rate(first))
                .MaxBy(Rate);
            return new(Gear(first), new Dictionary<string, (OptimizeCandidateDto, RunSummary)?> { ["kills"] = Gear(better) });
        }
    }

    /// <summary>
    /// "Find the best loadout" as a background job (one at a time; a new one cancels the running one): screening is
    /// most of the work for a single enemy, simulating the finalists the rest.
    /// </summary>
    public JobStatusDto<OptimizeResultDto> StartOptimize(OptimizeRequest req)
    {
        if (Target(req.Target) is null) throw new InvalidOperationException("Pick an enemy or a dungeon.");
        var job = _optimizing.Start(new JobStatusDto<OptimizeResultDto>("", "starting", 0, 0, 0, 0, false, null, null), (job, cancel, report) =>
        {
            var r = Optimize(req, cancel, p => report(new JobStatusDto<OptimizeResultDto>(job.Id, p.Phase, p.Done, p.Total,
                OptimizeFraction(p), 0, false, null, null)));
            return new JobStatusDto<OptimizeResultDto>(job.Id, "done", 1, 1, 1, 0, true, null, r);
        });
        return OptimizeStatus(job.Id)!;
    }

    private static double OptimizeFraction(OptimizerProgress p)
    {
        double part = p.Total > 0 ? (double)p.Done / p.Total : 0;
        return p.Phase == "screening" ? 0.6 * part : 0.6 + 0.4 * part;
    }

    public JobStatusDto<OptimizeResultDto>? OptimizeStatus(string id) => _optimizing.Get(id) is { } job ? job.Status() : null;

    public bool CancelOptimize(string id) => _optimizing.Cancel(id);

    /// <summary>The loadout search's input for one fight, and what the result's DTOs need (owned items).</summary>
    private sealed record OptimizerContext(OptimizerInput Input, List<string> Notes, HashSet<string> Owned, bool NoSave,
        PlayerState Player);

    private OptimizeCandidateDto CandidateDto(OptimizerCandidate c, OptimizerContext ctx) =>
        CandidateDto(c, ctx.NoSave ? null : ctx.Owned);

    internal OptimizeCandidateDto CandidateDto(OptimizerCandidate c, IReadOnlySet<string>? owned = null) => new(
        c.Equipment, c.Equipment.Values.Select(Item).ToList(),
        lk.Ref("AttackStance", c.Stance) with { Icon = Data.Get("AttackStance", c.Stance)?.Icon },
        c.Spell is null ? null : lk.Ref("MagicSpell", c.Spell) with { Icon = Data.Get("MagicSpell", c.Spell)?.Icon },
        c.Toolbelt, c.Toolbelt.Values.Select(Item).ToList(),
        c.Prayers.Select(p => lk.Ref("Prayer", p) with { Icon = Data.Get("Prayer", p)?.Icon }).ToList(),
        c.Imbuement is null ? null : lk.Ref("Imbuement", c.Imbuement) with { Icon = Data.Get("Imbuement", c.Imbuement)?.Icon },
        c.Run.KillsPerHour, c.Run.DungeonsPerHour, c.Run.XpPerHour, c.Run.DamageTakenPerHour, c.Run.FoodPerHour, c.AmmoPerHour,
        c.Run.DeathsPerHour, c.Run.PrayerPointsPerHour,
        c.Run.UsedPerHour.Where(kv => Data.Get("Item", kv.Key) is not null).Select(kv => new ItemRateDto(Item(kv.Key), kv.Value, 1, 1, "used")).ToList(),
        owned is null ? [] : c.Equipment.Values.Concat(c.Toolbelt.Values).Where(id => !owned.Contains(id)).Select(Item).ToList())
    {
        RunesPerHour = c.Run.RunesPerHour,
        ConsumablesPerHour = c.Run.ConsumablesPerHour,
    };

    private OptimizerContext PrepareOptimizer(OptimizeRequest req, GameObject enemy, GameObject? area, WorldSnapshot? world = null)
    {
        var live = world is null ? combat.Resolve(req.Combat ?? new CombatRequest(null, null, null, null, null), req.Toolbelt) : null;
        var loadout = world?.ActiveLoadout(Data) ?? live!.Loadout;
        string? food = loadout.FoodId;
        var state = world?.State(Data) ?? State;
        var bank = world?.BankCounts() ?? Bank;
        var notes = new List<string>();

        // Owned: bank, worn, saved loadouts.
        var copies = new Dictionary<string, long>(StringComparer.Ordinal);
        // Projected banks have already set aside any protected copies.
        if (bank is not null)
            foreach (var (id, q) in bank)
                if (q > 0) copies[id] = q;
        if (world is not null)
        {
            foreach (var (id, count) in world.StoredGear) copies[id] = copies.GetValueOrDefault(id) + count;
            foreach (var slot in world.Worn.Values)
                if (slot is { Item: { } id, IsOccupied: false })
                    copies[id] = copies.GetValueOrDefault(id) + 1;
            foreach (var belt in world.Toolbelts.Values)
                foreach (var slot in belt.Values)
                    copies[slot.Item] = copies.GetValueOrDefault(slot.Item) + 1;
        }
        else if (save?.Current?.ReadEquipment() is { } eq)
        {
            foreach (var sl in eq.Slots) if (sl.ItemId is not null && !sl.IsOccupied) copies[sl.ItemId] = copies.GetValueOrDefault(sl.ItemId) + 1;
            foreach (var lo in eq.Loadouts.Values) foreach (var sl in lo) if (sl.ItemId is not null && !sl.IsOccupied) copies[sl.ItemId] = copies.GetValueOrDefault(sl.ItemId) + 1;
        }
        if (world is null && save?.Current?.ReadToolbelts() is { } allTb)
            foreach (var tbs in allTb.Values)
                foreach (var kv in tbs) copies[kv.Value.Item] = copies.GetValueOrDefault(kv.Value.Item) + Math.Max(kv.Value.Quantity, 1);
        var owned = copies.Keys.ToHashSet(StringComparer.Ordinal);
        bool noSave = bank is null;
        if (noSave) notes.Add("No save loaded. Searching at level 99 in every skill with all items unlocked and unlimited supplies.");
        var reach = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Allowed(string id) => noSave || owned.Contains(id) || (req.Scope == "reachable" && Reachable(id, 4, reach, req.IncludeRare));

        var slots = new List<OptimizerSlot>();
        var items = Data.OfType("Item").Select(i => (Item: i, Eq: i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
            && c.TryGetProperty("MelvorBase:Equipment", out var e) ? e : default)).Where(x => x.Eq.ValueKind == JsonValueKind.Object).ToList();
        foreach (var slot in Data.OfType("EquipmentSlot"))
        {
            string fits = ActionCtx.Str(slot.Json, "FitsType") ?? slot.Id;
            var pool = items.Where(x => ActionCtx.Str(x.Eq, "Type") == fits
                    && (state is null || !x.Eq.TryGetProperty("Requirements", out var rq) || rq.ValueKind != JsonValueKind.Array || state.AllMet(rq) != false)
                    && Allowed(x.Item.Id))
                .Select(x => x.Item.Id).ToList();
            slots.Add(new OptimizerSlot(slot.Id, fits, pool));
        }
        var start = new Dictionary<string, string>(loadout.Equipment, StringComparer.Ordinal);
        var pinned = new Dictionary<string, string?>(req.Pinned ?? [], StringComparer.Ordinal);

        // Combat toolbelt: every item that fits each slot (potions and tools are assumed not to run out).
        var savedTb = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (world is not null)
        {
            if (world.Toolbelts.TryGetValue(CombatFight.Entity, out var belt))
                foreach (var (slotId, tool) in belt) savedTb[slotId] = tool.Item;
        }
        else
            foreach (var (slotId, (item, _)) in save?.Current?.ReadToolbelts().GetValueOrDefault(CombatFight.Entity) ?? []) savedTb[slotId] = item;
        foreach (var (slotId, item) in req.Toolbelt ?? []) savedTb[slotId] = string.IsNullOrEmpty(item) ? null : item;
        foreach (var (slotId, slot) in ToolbeltSlots(CombatFight.Entity))
        {
            string? fits = ActionCtx.Str(slot.Json, "FitsType");
            var pool = Data.OfType("Item").Where(i => i.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == JsonValueKind.Object
                    && c.TryGetProperty("MelvorBase:Toolbelt", out var tb) && ActionCtx.Str(tb, "FitsInSlot") == fits
                    && (state is null || !tb.TryGetProperty("Requirements", out var rq) || rq.ValueKind != JsonValueKind.Array || state.AllMet(rq) != false)
                    && (Allowed(i.Id) || savedTb.ContainsValue(i.Id))
                    // "Non-consumable only": items with no ConsumesOn (never used up), e.g. Bruiser Belt.
                    && (!req.NonConsumableToolbelt || !tb.TryGetProperty("ConsumesOn", out var co) || co.ValueKind != JsonValueKind.Array || co.GetArrayLength() == 0))
                .Select(i => i.Id).ToList();
            slots.Add(new OptimizerSlot(CombatOptimizer.ToolbeltPrefix + slotId, fits ?? "", pool));
            if (savedTb.GetValueOrDefault(slotId) is { } cur && pool.Contains(cur)) start[CombatOptimizer.ToolbeltPrefix + slotId] = cur;
        }

        // Prayers per prayer slot you unlocked; the imbuements you unlocked.
        var prayerSlots = Data.OfType("PrayerSlot").Where(ps => ActionCtx.Str(ps.Json, "FitsType") == PrayerRules.Slot && PrayerRules.Unlocked(ps, state)).ToList();
        for (int i = 0; i < prayerSlots.Count; i++)
        {
            string key = $"{CombatOptimizer.PrayerPrefix}{i}";
            string? mine = i < loadout.Prayers.Count ? loadout.Prayers[i] : null;
            switch (req.Prayers)
            {
                case "keep": pinned[key] = mine; break;
                case "none": pinned[key] = null; break;
                default:
                    slots.Add(new OptimizerSlot(key, PrayerRules.Slot,
                        Data.OfType("Prayer").Where(pr => PrayerRules.BaseCost(pr) > 0 && PrayerRules.Unlocked(pr, state)).Select(pr => pr.Id).ToList()));
                    if (mine is not null) start[key] = mine;
                    break;
            }
        }
        bool Unlock(GameObject o) => state is null || !o.Json.TryGetProperty("UnlockRequirements", out var u) || u.ValueKind != JsonValueKind.Array || state.AllMet(u) != false;
        string? imbuement = world is null ? live!.Imbuement : world.Spell.Imbuement;
        switch (req.Imbuement)
        {
            case "keep": pinned[CombatOptimizer.ImbuementKey] = imbuement; break;
            case "none": pinned[CombatOptimizer.ImbuementKey] = null; break;
            default:
                slots.Add(new OptimizerSlot(CombatOptimizer.ImbuementKey, "Imbuement", Data.OfType("Imbuement").Where(Unlock).Select(x => x.Id).ToList()));
                if (imbuement is not null) start[CombatOptimizer.ImbuementKey] = imbuement;
                break;
        }

        // Spells you can cast (unlock requirements met).
        var spells = Data.OfType("MagicSpell").Where(Unlock).Select(s => s.Id).ToList();
        if (req.Spell is not null) spells = req.Spell.Length == 0 ? [] : [req.Spell];

        // Without gear and without the combat toolbelt: the search adds both.
        ModifierSet baseMods;
        if (world is null)
        {
            var emptyTb = ToolbeltSlots(CombatFight.Entity).ToDictionary(x => x.Id, _ => (string?)null);
            baseMods = PlayerModifiers.Build(Data, save?.Current,
                new Dictionary<string, IReadOnlyDictionary<string, string?>> { [CombatFight.Entity] = emptyTb }, new Dictionary<string, string>());
        }
        else
        {
            var inputs = world.ModifierInputs(Data, state);
            baseMods = PlayerModifiers.Build(Data, inputs with
            {
                Worn = new HashSet<string>(),
                Toolbelts = [.. inputs.Toolbelts.Where(t => t.Entity != CombatFight.Entity)],
            });
        }
        baseMods = SkillFood.With(baseMods, food is null ? null : Data.Get("Item", food), CombatFight.Entity);

        var input = new OptimizerInput(Data, world?.CombatLevels(Data) ?? live!.Levels, baseMods, enemy, area, slots,
            pinned, start, req.Stance, req.Style, food, spells,
            // "Items I have": as many copies as you own; items you'd still get: no limit.
            req.Scope == "owned" && !noSave ? copies : null, loadout.SlayerTask, loadout.SlayerTargets,
            StartStance: loadout.StanceId, StartSpell: loadout.SpellId, LockedSpell: req.Spell);
        return new OptimizerContext(input, notes, owned, noSave, state ?? _maxedPlayer.Value);
    }

    /// <summary>
    /// A way to get the item with your levels: an unlocked skill action, a drop in an area or dungeon you can
    /// enter, a shop purchase you can buy, a quest reward or a chest you could get (one level deep). Areas,
    /// actions and purchases behind quests count when <see cref="Unlocks"/> finds those quests completable
    /// from here; behind a quest you can't finish (a level you don't have), they don't.
    /// </summary>
    private bool Reachable(string id, int depth, Dictionary<string, bool> memo, bool includeRare)
    {
        if (memo.TryGetValue(id, out var known)) return known;
        memo[id] = false; // cycles
        var state = State;
        var unlocks = Unlocks;
        bool ok = false;
        foreach (var e in lk.Index.SourcesOf(id))
        {
            if (lk.Locations.UnavailableReason(e.SourceType, e.SourceId) is not null) continue;
            if (!includeRare && e.Chance is { } ch && ch < 0.001) continue;
            var src = Data.Get(e.SourceType, e.SourceId);
            switch (e.SourceType)
            {
                case "Enemy":
                    ok = unlocks is not null ? unlocks.Enemy(e.SourceId) != Access.Locked
                        : lk.Locations.AreasOf(e.SourceId).Any(a => a.Type != "Dungeon" && Unlocked(state, a));
                    break;
                case "Dungeon" or "CombatArea":
                    ok = src is not null && (unlocks is not null ? unlocks.Of(src) != Access.Locked : Unlocked(state, src));
                    break;
                case "Item":
                    // Opened from a chest (or similar): the chest must be reachable or owned.
                    ok = depth > 0 && (Bank?.GetValueOrDefault(e.SourceId) > 0 || Reachable(e.SourceId, depth - 1, memo, includeRare));
                    break;
                default:
                    var rate = Calc?.Rate(e.SourceType, e.SourceId);
                    if (unlocks?.Source(e, rate) is { } access) ok = access != Access.Locked;
                    else if (rate is not null) ok = rate.Unlocked;
                    else ok = src is not null && RequirementsMet(state, src);
                    // A recipe or purchase also needs its item inputs: owned, or gettable themselves.
                    if (ok)
                        foreach (var input in lk.Index.Outgoing(e.SourceId).Where(x => x.SourceType == e.SourceType && x.Role == Melvor.Core.Index.EdgeRole.Consumes
                                     && x.TargetType == "Item" && x.Cost != Melvor.Core.Index.CostKind.Automation))
                            if (!(Bank?.GetValueOrDefault(input.TargetId) > 0) && (depth <= 0 || !Reachable(input.TargetId, depth - 1, memo, includeRare)))
                            { ok = false; break; }
                    break;
            }
            if (ok) break;
        }
        memo[id] = ok;
        return ok;
    }

    private static bool RequirementsMet(Melvor.Core.Progress.PlayerState? state, GameObject o)
    {
        if (state is null) return true;
        foreach (var k in new[] { "UnlockRequirements", "Requirements", "BuyRequirements", "PurchaseRequirements" })
            if (o.Json.TryGetProperty(k, out var r) && r.ValueKind == JsonValueKind.Array && state.AllMet(r) == false) return false;
        return true;
    }
}
