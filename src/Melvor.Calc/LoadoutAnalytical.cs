// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Melvor.Core.Progress;
using Melvor.Core.Data;

namespace Melvor.Calc;

public sealed record AnalyticalRanking(double SetupMs, double EquipmentMs, double OptionalMs,
    int Outfits, int Profiles, int Representatives, IReadOnlyList<LoadoutPick> Picks)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal int TaskCuts { get; init; }
    public int IrrelevantCuts { get; init; }
    public bool ReusedEquipment { get; init; }
    public QueueStats? Cache { get; init; }
    public SurvivalReview? Survival { get; init; }
}

public static partial class CombatOptimizer
{
    // A speed heuristic within a compatibility group. Preserve the best of every
    // changing stat (including light) and fill the remaining places with balanced
    // outfits. The ordinary Pareto and supply searches keep their full frontiers.
    private sealed partial class AttackProjection
    {
        private static IEnumerable<Row> RateRepresentatives(List<Row> rows)
        {
            var extremes = new HashSet<int>();
            var scores = new double[rows.Count];
            for (int j = 0; j < rows[0].Stats.Length; j++)
            {
                double min = rows[0].Stats[j], max = min;
                int best = 0;
                for (int i = 1; i < rows.Count; i++)
                {
                    double value = rows[i].Stats[j];
                    if (value > max) (max, best) = (value, i);
                    min = Math.Min(min, value);
                }
                if (max == min) continue;
                extremes.Add(best);
                for (int i = 0; i < rows.Count; i++) scores[i] += (rows[i].Stats[j] - min) / (max - min);
            }
            foreach (int i in extremes) scores[i] = double.PositiveInfinity;
            return Enumerable.Range(0, rows.Count).OrderByDescending(i => scores[i])
                .Take(Math.Max(12, extremes.Count)).Select(i => rows[i]);
        }
    }

    // One screen per stance. Only the immutable save and encounter data are shared.
    private sealed partial class EncounterScreen
    {
        internal bool RateOnly { get; }
        internal List<EncounterPick>? MixCandidates { get; init; }
        internal EncounterScreen(EncounterScreen source, double floor)
        {
            RateOnly = true;
            _input = source._input;
            _pool = source._pool;
            _darkness = source._darkness;
            _legal = source._legal;
            _attackItems = source._attackItems;
            Tools = source.Tools;
            Basis = source.Basis;
            Spells = source.Spells;
            Rank = new RankingStats(1, floor);
        }

        // Unlocks were evaluated separately for every weapon. Among plain damage
        // spells prefer maximum hit per element, retaining every special attack.
        internal void PreferStrongSpells(IReadOnlySet<string>? excluded)
        {
            // Rebuilding spell unlocks per weapon must not reintroduce a spell
            // that a planner supply retry excluded for its rune requirements.
            if (excluded is { Count: > 0 })
            {
                var all = _input.Data.OfType("MagicSpell").Select(sp => sp.Id).ToArray();
                var allowed = Without(_input with { Spells = all }, excluded).Spells.ToHashSet();
                foreach (var spells in _legal.Values) spells.IntersectWith(allowed);
            }
            var simple = _input.Data.OfType("MagicSpell")
                .Where(sp => ActionCtx.Str(sp.Json, "AttackOverride") is null)
                .Select(sp => (sp.Id, Element: ActionCtx.Str(sp.Json, "Element"), Stats: sp.Json.GetProperty("Stats")))
                .Where(s => s.Stats.GetProperty("PowerRatings").GetArrayLength() == 0 &&
                    s.Stats.GetProperty("ProtectionRatings").GetArrayLength() == 0 &&
                    s.Stats.GetProperty("Stats").GetArrayLength() == 1 &&
                    ActionCtx.Str(s.Stats.GetProperty("Stats")[0], "Stat") == "MelvorBase:SpellMaxHit")
                .Select(s => (s.Id, s.Element, Max: ActionCtx.Num(s.Stats.GetProperty("Stats")[0], "Value"))).ToArray();
            foreach (var allowed in _legal.Values)
                foreach (var group in simple.Where(s => allowed.Contains(s.Id)).GroupBy(s => s.Element))
                {
                    double max = group.Max(x => x.Max);
                    foreach (var s in group.Where(x => x.Max < max)) allowed.Remove(s.Id);
                }
        }

        // With no starting tools, each alternative adds one item. Two utility
        // slots can offer the same item. The direct score only reads tool IDs
        // and stats, so preserve the first placement and the empty baseline.
        // Effect-only additions tie the baseline here. Keep all replacements
        // when starting with tools, since removing a modifier can matter too.
        internal Dictionary<string, string>[] ScoringBelts()
        {
            if (Tools.Count != 0) return [Tools, .. _alternatives];
            var seen = new HashSet<string>();
            var result = new List<Dictionary<string, string>> { Tools };
            foreach (var belt in _alternatives)
            {
                var item = belt.Values.Single();
                if (seen.Add(item) && _pool.GetTbMods(item).Entries.Any(e =>
                    e.StatsType is CombatModel.CharacterStats or CombatModel.TargetStats ||
                    e.StatsType == "MelvorBase:CombatAction" && e.Name is "FlatSpawnInterval" or "PercentSpawnInterval"))
                    result.Add(belt);
            }
            return result.ToArray();
        }
    }

    /// <summary>One game-data instance. Rank and update sequentially using immutable snapshots.
    /// No inventory information is written to the game-data catalog.</summary>
    public sealed class RankSession(OptimizerInput snapshot, PlayerState player, LoadoutCatalog? catalog = null)
    {
        private readonly SessionState _state = new();
        public IReadOnlySet<string>? ExcludedSupplies { get; init; }
        public bool CacheStats { get; init; }
        public bool ResetStatsPerTarget { get; init; }
        internal bool Focused { get; init; }

        /// <summary>Supply the latest input on demand. No ranking or preparation runs here.
        /// Intermediate snapshots may be skipped. Never retain player-specific scores or unlocks.</summary>
        public void UpdateSnapshot(OptimizerInput next, PlayerState nextPlayer)
        {
            if (!ReferenceEquals(snapshot.Data, next.Data))
                throw new ArgumentException("Create a new session when game data changes.");
            snapshot = next;
            player = nextPlayer;
            _state.Pool = null;
            _state.Unlocks = null;
        }

        private SessionState Begin()
        {
            _state.Excluded = ExcludedSupplies;
            _state.CacheStats = CacheStats;
            if (ResetStatsPerTarget && _state.Pool is { } pool) pool.Queue = null;
            return _state;
        }

        public AnalyticalRanking Rank(GameObject enemy, GameObject? area, int jobs, double minimumKph = 0,
            bool boosts = true, SurvivalMode survival = SurvivalMode.Off) =>
            RankCore(snapshot with { Enemy = enemy, Area = area }, player, jobs, minimumKph, boosts, catalog, survival, Begin());

        // Keep the stance leaders below the top ten. Test the leading imbued
        // spell again without its extra rune cost. Replay decides the KPH band.
        public AnalyticalRanking PlannerPicks(GameObject enemy, GameObject? area, int jobs, CancellationToken cancel = default)
        {
            var ranking = Propose(enemy, area, jobs, null, cancel: cancel);
            if (snapshot.Pinned.ContainsKey(ImbuementKey)) return ranking;
            if (ranking.Picks.FirstOrDefault(p => p.Imbuement is not null) is not { } imbued) return ranking;
            return ranking with { Picks = [.. ranking.Picks, imbued with { Imbuement = null }] };
        }

        // Generate proposals only. The caller must score a shared loadout over
        // all waves or assignments, or by the training skill actually requested.
        internal AnalyticalRanking Propose(GameObject enemy, GameObject? area, int jobs, TrainingObjective? objective,
            List<EncounterPick>? mixCandidates = null, CancellationToken cancel = default) =>
            RankCore(snapshot with { Enemy = enemy, Area = area }, player, jobs, 0, true, catalog, SurvivalMode.Off,
                Begin(), proposals: true, objective: objective, focused: Focused, mixCandidates: mixCandidates, cancel: cancel);
    }

    private sealed class SessionState
    {
        internal IReadOnlySet<string>? Excluded;
        internal bool CacheStats;
        internal PreparedOptimizerPool? Pool;
        internal EncounterScreen? Unlocks;
        internal readonly record struct ApparelContext(string Area, bool? Slayer, bool Dark, string Stances);
        internal sealed class EquipmentPlans(ApparelContext context, int count)
        {
            internal ApparelContext Context { get; } = context;
            internal bool NeedsReduction;
            internal readonly AttackProjection.ApparelPlan[][] ByStance = new AttackProjection.ApparelPlan[count][];
        }

        private readonly Dictionary<(string Evasion, string Damage, ApparelContext Context), EquipmentPlans> _plans = [];
        private System.Text.Json.JsonElement[]? _conditions;

        internal HashSet<string>? Presence;
        private GearKey? _key;

        // Only equipment domains and their outfits survive a snapshot change.
        // Match ordered choices exactly (order breaks ties). Additional copies above
        // the number of compatible slots cannot change either Spare or Fits.
        private sealed record GearKey(string? Stance, string? Style, bool Darkness,
            (string Slot, string? Item, long Copies)[] Choices, KeyValuePair<string, string?>[] Pins,
            string[] Spells, string[] Areas, HashSet<string> Presence)
        {
            // The same ordered branch can still admit different outfits when a
            // second copy becomes available. Compare non-default budgets before
            // allowing any old branch to supply its assembled gear.
            internal bool CanShareOutfits(GearKey other) =>
                Areas.SequenceEqual(other.Areas) && SpecialCopies().SequenceEqual(other.SpecialCopies());

            private IEnumerable<(string Slot, string? Item, long Copies)> SpecialCopies() =>
                Choices.Where(c => c.Item is not null && c.Copies != 1);

            internal bool Matches(GearKey other) =>
                Stance == other.Stance && Style == other.Style && Darkness == other.Darkness &&
                Choices.SequenceEqual(other.Choices) && Pins.SequenceEqual(other.Pins) &&
                Spells.SequenceEqual(other.Spells) && Areas.SequenceEqual(other.Areas) &&
                Presence.SetEquals(other.Presence);
        }

        internal void Validate(OptimizerInput input, PreparedOptimizerPool pool)
        {
            pool.GetInfo(CombatFight.DefaultWeapon);
            Presence = EquipmentProjection.PresenceSlots(pool);
            var pins = input.Pinned.Where(p => IsGearKey(p.Key)).ToArray();
            var capacity = input.Slots.SelectMany(s => s.Pool.Distinct().Select(id => (s.SlotId, Id: id)))
                .Concat(pins.Where(p => p.Value is not null).Select(p => (p.Key, Id: p.Value!)))
                .Distinct().CountBy(pair => pair.Id).ToDictionary();
            // Even if all compatible slots take the same item, only scarce
            // stacks can conflict. Recompute this bound with every snapshot.
            if (input.Copies is not null)
                pool.Uncontested = capacity.Where(x => input.Copies.GetValueOrDefault(x.Key) >= x.Value)
                    .Select(x => x.Key).ToHashSet();
            var choices = new List<(string, string?, long)>();
            long Copies(string id) => Math.Min(capacity[id], input.Copies?.GetValueOrDefault(id) ?? long.MaxValue);
            foreach (var slot in input.Slots.Where(s => IsGearKey(s.SlotId)))
            {
                choices.Add((slot.SlotId, null, 0));
                foreach (var id in slot.Pool) choices.Add((slot.SlotId, id, Copies(id)));
            }
            foreach (var (slot, id) in pins)
                if (id is not null) choices.Add((slot, id, Copies(id)));

            _conditions = pool.InfoCache.Values.OfType<PreparedOptimizerPool.ItemInfo>().Select(i => i.Mods)
                .Concat(pool.Meta.SetBonuses.SelectMany(s => s.Tiers.Select(t => t.Mods)))
                .SelectMany(m => m.Entries).Where(m => m.Conditional is not null)
                .Select(m => m.Conditional!.Condition)
                .Where(c => ActionCtx.Str(c, "Type") == "MelvorBase:CombatInArea")
                .DistinctBy(c => c.GetRawText()).OrderBy(c => c.GetRawText(), StringComparer.Ordinal).ToArray();
            var key = new GearKey(input.Stance, input.Style, input.BaseMods.Entries.Any(e => e.Name == "FlatDarkness"),
                choices.ToArray(), pins, input.Spells.ToArray(), _conditions.Select(c => c.GetRawText()).ToArray(), Presence);
            if (_key is not null && !_key.Matches(key))
            {
                if (!_key.CanShareOutfits(key)) _plans.Clear();
                else
                    // Recompute legality and dominance on demand. Only the exact
                    // matches in Prepare may reuse the previous snapshot's work.
                    foreach (var plans in _plans.Values) plans.NeedsReduction = true;
            }
            _key = key;
        }

        // EquipmentProjection only reads the enemy evasion axis, damage type,
        // darkness and the truth of area/slayer conditions. Scores, toolbelt,
        // combat effects and the survival screen are calculated for each enemy.
        internal EquipmentPlans? Plans(OptimizerInput input, PreparedFight fight,
            CombatMeta.StanceDef[] stances, out bool reused)
        {
            reused = false;
            var slice = fight.Slices[0];
            if (!Pool!.Meta.Stances.TryGetValue(slice.DominantStance, out var enemy))
                return null;

            var context = new CombatLoadout(new Dictionary<string, string>(), null, null, [], null,
                input.SlayerTask, input.SlayerTargets);
            var area = string.Concat(_conditions!.Select(c =>
                CombatFight.PlayerCondition(input.Data, context, c, input.Enemy.Id, input.Area) == false ? '0' : '1'));
            var apparel = new ApparelContext(area, context.OnSlayerTask(input.Enemy.Id), fight.MaxDarkness > 0,
                string.Join('\0', stances.Select(s => s.Id)));
            var key = (enemy.EvasionStat, slice.Base.DamageType, apparel);
            if (_plans.TryGetValue(key, out var found))
            {
                reused = !found.NeedsReduction;
                return found;
            }
            // Bound memory if a game update introduces many combinations.
            if (_plans.Count >= 24) _plans.Remove(_plans.Keys.First());
            return _plans[key] = new EquipmentPlans(apparel, stances.Length);
        }

        // Evasion and incoming damage influence dominance. After reduction, share
        // identical branches across enemies. Each worker owns a single stance
        // index and the dictionary stays fixed until all workers have finished.
        internal AttackProjection.ApparelPlan Prepare(EquipmentPlans plans, int stance, int index, EquipmentBranch branch)
        {
            foreach (var other in _plans.Values)
            {
                if (other.Context != plans.Context || other.ByStance[stance] is not { } prior) continue;
                if (index < prior.Length && prior[index].Matches(branch)) return prior[index];
            }
            return new(branch with { Cuts = [] });
        }
    }

    /// <summary>Rank equipment analytically before simulation and survival checks.</summary>
    public static AnalyticalRanking RankEncounter(OptimizerInput input, PlayerState player, int jobs,
        double minimumKph = 0, bool boosts = true, LoadoutCatalog? catalog = null,
        SurvivalMode survival = SurvivalMode.Off) =>
        RankCore(input, player, jobs, minimumKph, boosts, catalog, survival, null);

    private static AnalyticalRanking RankCore(OptimizerInput input, PlayerState player, int jobs,
        double minimumKph, bool boosts, LoadoutCatalog? catalog, SurvivalMode survival, SessionState? state, bool proposals = false, TrainingObjective? objective = null, bool focused = false,
        List<EncounterPick>? mixCandidates = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (input.Objective is not null || input.BigHitAt is not null && !proposals || input.ExploreEvades)
            throw new ArgumentException("Training and hit objectives are unsupported for equipment analysis.");
        if (input.Mix is not null || (!proposals && input.Area?.Type == "Dungeon") || CombatFight.EnemyStances(input.Enemy).Count != 1)
            throw new ArgumentException("Choose a single enemy with one attack stance.");
        if (jobs < 1) throw new ArgumentOutOfRangeException(nameof(jobs));
        if (!double.IsFinite(minimumKph) || minimumKph < 0) throw new ArgumentOutOfRangeException(nameof(minimumKph));
        var timer = Stopwatch.StartNew();
        var pool = state?.Pool ?? new PreparedOptimizerPool(input, catalog);
        if (state?.CacheStats == true) (pool.Queue ??= new LoadoutStats(pool)).Begin();
        // One dungeon wave in its own area, preserving darkness and conditions.
        var fight = PreparedFight.Build(input.Data, input.Enemy, input.Area,
            proposals && input.Area?.Type == "Dungeon" ? [new MixFight(input.Enemy, input.Area)] : null);
        var source = new EncounterScreen(input, player, pool, fight, false, keepCounters: true, unlocks: state?.Unlocks, catalog: catalog);
        input = input with { Spells = source.Spells, Simulate = false };
        if (state?.Unlocks is null)
        {
            source.PreferStrongSpells(state?.Excluded);
            state?.Validate(input, pool);
        }
        if (state is not null)
        {
            state.Pool = pool;
            state.Unlocks ??= source;
        }
        var options = new ParallelOptions { MaxDegreeOfParallelism = jobs, CancellationToken = cancel };
        var stances = pool.Meta.StanceList.Where(s => (input.Stance is null || input.Stance == s.Id) &&
            (input.Style is null || input.Style == s.StyleId) && objective?.Allows(input.Data, s.Id) != false)
            .OrderByDescending(s => pool.Meta.Styles[s.StyleId].UsesSpells).ToArray();
        var perStance = new EncounterPick[stances.Length][];
        var mix = mixCandidates is null ? null : new List<EncounterPick>[stances.Length];
        bool reused = false;
        var plans = state?.Plans(input, fight, stances, out reused);
        bool filter = focused || input.Stance is not null || input.Style is not null;
        bool onTask = new CombatLoadout(new Dictionary<string, string>(), null, null, [], null,
            input.SlayerTask, input.SlayerTargets).OnSlayerTask(input.Enemy.Id) == true;
        bool task = filter && onTask;
        bool TaskGear(string? id) => id is not null && pool.GetInfo(id)?.Mods.Entries.Any(m =>
            m.Conditional is { } part && ActionCtx.Str(part.Condition, "Type") == "MelvorBase:FightingSlayerTask") == true;
        int outfits = 0, profiles = 0, taskCuts = 0, irrelevant = 0;
        double setupMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        Parallel.For(0, stances.Length, options, index =>
        {
            var st = stances[index];
            var screen = new EncounterScreen(source, minimumKph)
            {
                MixCandidates = mix is null ? null : mix[index] = [],
            };
            var projection = new AttackProjection(pool, fight.Slices[0], input, st, new(), screen);
            if (!reused || plans?.ByStance[index] is not { } branches)
            {
                // Slot compatibility is independent of the hit threshold.
                var scoped = input with { Stance = st.Id, BigHitAt = null };
                // The offensive catalog ignores defence. For constrained requests
                // compare full vectors here so a useful defensive tradeoff survives.
                var domains = InspectPools(filter ? scoped : catalog?.Reduce(scoped) ?? scoped, pool, fight,
                    false, false, distinguishAmmo: true, presence: state?.Presence, resolveTask: task, filterUnused: filter);
                if (filter)
                    Interlocked.Add(ref irrelevant, domains.Branches.Sum(b => b.Cuts.Count(c => c.Reason == "unused for stance")));
                if (task)
                    Interlocked.Add(ref taskCuts, domains.Branches.Sum(b => b.Cuts.Count(c =>
                        c.Reason == "Pareto" && (TaskGear(c.Item) || TaskGear(c.ReplacedBy)))));
                branches = domains.Branches.Where(b => b.Conflict is null)
                    .Select((b, i) => plans is null ? new AttackProjection.ApparelPlan(b)
                        : state!.Prepare(plans, index, i, b)).ToArray();
                if (plans is not null) plans.ByStance[index] = branches;
            }
            foreach (var plan in branches) projection.Add(plan.Branch, plans is null ? null : plan);
            perStance[index] = screen.TakeRanked();
            Interlocked.Add(ref outfits, projection.Result().Evaluated);
            Interlocked.Add(ref profiles, screen.ProfileCount);
        });
        if (plans is not null) plans.NeedsReduction = false;
        if (mix is not null) foreach (var list in mix) mixCandidates!.AddRange(list);
        var ranked = perStance.SelectMany(s => s).OrderByDescending(x => x.Priority).ThenByDescending(x => x.InitialKph).ToArray();
        // Keep stance leaders in contention even when a style starts below the requested floor.
        // Keep a neutral weapon in contention when a conditional bonus wins
        // locally, and a task weapon when the neutral one wins.
        var candidates = ranked.Take(10).Union(ranked.DistinctBy(x => (x.Stance, Task: task && TaskGear(x.Weapon)))).ToArray();
        double gearMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var slots = input.Slots.Where(s => !input.Pinned.ContainsKey(s.SlotId)).ToArray();
        var prayerSlots = slots.Where(s => boosts && s.SlotId.StartsWith(PrayerPrefix, StringComparison.Ordinal)).ToArray();
        var imbuements = slots.Where(s => boosts && s.SlotId == ImbuementKey).SelectMany(s => s.Pool).Distinct().ToArray();
        var belts = source.ScoringBelts();
        var fixedPrayers = input.Pinned.Where(k => k.Key.StartsWith(PrayerPrefix, StringComparison.Ordinal) &&
            k.Value is not null).ToDictionary(k => k.Key, k => k.Value!);
        var prayerIds = prayerSlots.SelectMany(s => s.Pool).Except(fixedPrayers.Values).ToArray();
        var potions = slots.Where(s => boosts && s.SlotId == ToolbeltPrefix + PotionSlot).SelectMany(s => s.Pool)
            .Where(id => state?.Excluded?.Contains(id) != true && (input.Copies?.GetValueOrDefault(id, 1) ?? 1) > 0)
            .Distinct().ToArray();
        var stanceStats = pool.Meta.StanceList.SelectMany(s =>
            new[] { "CombatStat=" + s.AccuracyStat, "CombatStat=" + s.EvasionStat }).ToHashSet();
        // Even a purely defensive prayer can earn XP on every hit.
        var prayerObjective = objective?.Skills.Contains(TrainingObjective.Prayer) == true ? objective : null;
        var relevantByStance = candidates.DistinctBy(p => p.Stance).ToDictionary(p => p.Stance, p =>
        {
            var stance = pool.Meta.Stances[p.Stance];
            return (Prayers: prayerObjective is not null ? prayerIds.ToHashSet() : prayerIds.Where(id => pool.PrayerMods.TryGetValue(id, out var mods) &&
                    CanRaiseDirectRate(mods, stance, stanceStats, onTask)).ToHashSet(),
                Potions: potions.Where(id => CanRaiseDirectRate(pool.GetTbMods(id), stance, stanceStats, onTask)).ToArray());
        });
        bool reuseBoosts = pool.Queue is null && fight.Slices is [_] && BoostBasis.CanReuse(pool.CombatBase);
        var picks = new LoadoutPick[candidates.Length];
        var hitRates = input.BigHitAt is null ? null : new double[candidates.Length];
        var hitAlternates = input.BigHitAt is null ? null : new LoadoutPick?[candidates.Length];
        Parallel.For(0, candidates.Length, options, i =>
        {
            var pick = candidates[i];
            var screen = source.Armour > 0 && source.Ward == 0 && input.BigHitAt is null && objective is null
                ? new EncounterScreen(source, 0) : null;
            var boost = reuseBoosts ? new BoostBasis(pool, pick) : null;
            var gear = boost is null ? new Dictionary<string, string>(pick.Equipment) : new();
            foreach (var (slot, id) in fixedPrayers) gear[slot] = id;
            var bases = fight.FightBasesFor(pool.CombatBase);
            int count = 0;
            double initial = 0, best = double.NegativeInfinity, accuracy = 0;
            CombatantStats? enemy = null;
            var chosen = pick.Toolbelt;
            var hitBoost = input.BigHitAt is null ? null : new HitBoost();
            double Rate() => ScoreCore(pool, fight, pool.CombatBase, bases, gear, pick.Stance, pick.Spell,
                input.SlayerTask, input.SlayerTargets, null, input.BigHitAt, null, ref count, boost: boost,
                hitBoost: hitBoost, screen: screen).Kph;
            void TryBelt(IReadOnlyDictionary<string, string> belt)
            {
                foreach (var (slot, item) in belt) gear[ToolbeltPrefix + slot] = item;
                double rate = Rate();
                foreach (var slot in belt.Keys) gear.Remove(ToolbeltPrefix + slot);
                if (ReferenceEquals(belt, source.Tools)) initial = rate;
                if (rate > best || rate == best && rate < 0 && hitBoost?.Accuracy > accuracy)
                    (best, chosen, enemy, accuracy) = (rate, belt, boost?.Enemy.Value, hitBoost?.Accuracy ?? 0);
            }
            foreach (var belt in belts) TryBelt(belt);
            // Two small damage bonuses can put a crit over the threshold.
            // Only extend the leading belt into a free, unpinned utility slot.
            if (hitBoost is not null && chosen.Count > source.Tools.Count)
            {
                var leading = chosen;
                foreach (var slot in slots.Where(s => s.FitsType == "MelvorBase:CombatUtility" &&
                    s.SlotId.StartsWith(ToolbeltPrefix, StringComparison.Ordinal)))
                {
                    var key = slot.SlotId[ToolbeltPrefix.Length..];
                    if (leading.ContainsKey(key)) continue;
                    foreach (var item in slot.Pool)
                        if (!leading.Values.Contains(item))
                            TryBelt(new Dictionary<string, string>(leading) { [key] = item });
                }
            }
            // Hold the utility slots fixed. Score against the resolved enemy
            // (including armour and ward), and spend nothing on a tie.
            var (relevant, choices) = relevantByStance[pick.Stance];
            if (choices.Length > 0)
            {
                foreach (var (slot, item) in chosen) gear[ToolbeltPrefix + slot] = item;
                string? potion = null;
                foreach (var id in choices)
                {
                    if (ReducesAbsentDefence(pool.GetTbMods(id), enemy)) continue;
                    gear[ToolbeltPrefix + PotionSlot] = id;
                    double rate = Rate();
                    if (rate > best) (best, potion) = (rate, id);
                }
                if (potion is not null) chosen = new Dictionary<string, string>(chosen) { [PotionSlot] = potion };
            }
            pick = pick with { Toolbelt = chosen };
            var singles = RankPrayerSets(input, pick, pool, fight, prayerSlots, relevant,
                limit: 1, boost: boost, fixedPrayers: fixedPrayers, objective: prayerObjective, screen: screen);
            var subset = prayerSlots.SelectMany(s => singles.Select(x => x.Prayers[0]).Where(s.Pool.Contains).Take(4)).ToHashSet();
            if (hitBoost is not null)
                foreach (var single in singles.OrderByDescending(s => s.Peak).Take(prayerSlots.Length))
                    subset.Add(single.Prayers[0]);
            var sets = RankPrayerSets(input, pick, pool, fight, prayerSlots, subset,
                singles: singles, boost: boost, fixedPrayers: fixedPrayers, objective: prayerObjective, screen: screen);
            var top = sets.FirstOrDefault();
            string[] prayers = [.. fixedPrayers.Values];
            if (top is not null && (prayerObjective is not null || top.Score > best))
            {
                prayers = [.. prayers, .. top.Prayers];
                // Only apply a KPH multiplier when both scores have the same units.
                if (prayerObjective is null) best = top.Score;
            }
            var loadout = new CombatLoadout(pick.Equipment, pick.Stance, pick.Spell, prayers, input.Food,
                input.SlayerTask, input.SlayerTargets);
            // Use proc chance only as a preference. Direct damage does not credit effect uptime.
            var imb = imbuements.Select(id => CombatFight.ActiveImbuement(input.Data, loadout, id))
                .Where(x => x is not null).Select(x => x!)
                .OrderByDescending(x => x.Json.GetProperty("Bonuses").TryGetProperty("CombatEffect", out var effects)
                    ? effects.EnumerateArray().Sum(e => ActionCtx.Num(e, "Chance")) : 0).FirstOrDefault();
            // Against armour the boost pass already includes specials and hit spacing.
            // Elsewhere apply its relative change to the original gear estimate.
            if (hitRates is not null) hitRates[i] = best;
            double estimate = screen is not null ? best
                : hitRates is null && initial > 0 ? pick.InitialKph * best / initial : pick.InitialKph;
            picks[i] = new(pick.Stance, pick.Spell, new Dictionary<string, string>(pick.Equipment), chosen, prayers, input.Pinned.GetValueOrDefault(ImbuementKey, imb?.Id), estimate);
            // More frequent crits and a higher maximum hit can trade places
            // once special attacks and enemy effects enter the simulation.
            if (hitAlternates is not null && top is not null && sets.MaxBy(s => s.Peak) is { } alt && alt.Peak > top.Peak)
                hitAlternates[i] = picks[i] with { Prayers = [.. fixedPrayers.Values, .. alt.Prayers] };
        });
        var order = hitRates is null
            ? picks.OrderByDescending(x => x.EstimatedKph).Take(proposals ? picks.Length : 10).ToArray()
            : Enumerable.Range(0, picks.Length).OrderByDescending(i => hitRates[i]).Select(i => picks[i])
                .Concat(hitAlternates!.OfType<LoadoutPick>()).ToArray();
        var result = new AnalyticalRanking(setupMs, gearMs, timer.Elapsed.TotalMilliseconds, outfits, profiles, ranked.Length, order)
            { Cache = pool.Queue?.Counts, ReusedEquipment = reused, TaskCuts = taskCuts, IrrelevantCuts = irrelevant };
        if (survival == SurvivalMode.Off) return result;
        return result with { Survival = ReviewSurvival(input, order, options, survival) };
    }
}
