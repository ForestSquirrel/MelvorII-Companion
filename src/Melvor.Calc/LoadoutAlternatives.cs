// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

public sealed record AttackSupply(string Item, int Required, double Preservation, double ExpectedPerKill);
public sealed record AttackAlternative(IReadOnlyDictionary<string, string> Equipment, string? Spell,
    double Seconds, double Attacks, IReadOnlyList<AttackSupply> Supplies);
public sealed record StanceAlternatives(string Stance, string Style, double? OptimisticSeconds, int Evaluated, int TooDark,
    IReadOnlyList<AttackAlternative> Frontier)
{
    public AttackAlternative? Fastest => Frontier.FirstOrDefault();
}
public sealed record StyleAlternative(string Style, string Stance, double Seconds, double OptimisticSeconds,
    double GapSeconds, bool OverlapsLeader, IReadOnlyList<AttackSupply> Supplies);
public sealed record LoadoutAlternatives(IReadOnlyList<StyleAlternative> Styles, IReadOnlyList<StanceAlternatives> Stances,
    IReadOnlyDictionary<string, int[]> PlannerFrontier, int DamageProfiles);

public static partial class CombatOptimizer
{
    /// <summary>Single-target basic attacks only. Keep separate supply frontiers for every
    /// stance. The optimistic projections are diagnostics, never constraints on the real solver.</summary>
    public static LoadoutAlternatives InspectAlternatives(OptimizerInput input)
    {
        if (input.Mix is not null || input.Area?.Type == "Dungeon" || CombatFight.EnemyStances(input.Enemy).Count != 1)
            throw new ArgumentException("Choose a single enemy with one attack stance.");
        var pool = PreparedOptimizerPool.Build(input);
        var fight = PreparedFight.Build(input.Data, input.Enemy, input.Area);
        var results = new List<StanceAlternatives>();
        var profiles = new Dictionary<DamageProfile, double>();
        foreach (var stance in pool.Meta.StanceList)
        {
            var domains = InspectPools(input with { Stance = stance.Id }, pool, fight, false, false, distinguishAmmo: true);
            var analysis = new AttackProjection(pool, fight.Slices[0], input, stance, profiles);
            foreach (var branch in domains.Branches.Where(b => b.Conflict is null)) analysis.Add(branch);
            if (domains.Branches.Any(b => b.Conflict is null)) results.Add(analysis.Result());
        }

        var ranked = results.Where(s => s.Fastest is not null).OrderBy(s => s.Fastest!.Seconds).ToList();
        var styles = ranked.GroupBy(s => s.Style).Select(group =>
        {
            var best = group.First();
            var winner = best.Fastest!;
            double optimistic = group.Min(s => s.OptimisticSeconds!.Value);
            double lead = ranked[0].Fastest!.Seconds;
            return new StyleAlternative(group.Key, best.Stance, winner.Seconds, optimistic,
                winner.Seconds - lead, optimistic <= lead, winner.Supplies);
        }).ToArray();
        // An unconstrained kill goal can compare across stances. A training goal can
        // still read the complete frontier for the stance it needs.
        var points = results.SelectMany(s => s.Frontier.Select((point, index) => (s.Stance, index, point)))
            .OrderBy(x => x.point.Seconds);
        var planner = new List<(string Stance, int Index, AttackAlternative Point)>();
        foreach (var (stance, index, point) in points)
        {
            if (planner.Any(x => NoWorse(x.Point, point))) continue;
            planner.RemoveAll(x => NoWorse(point, x.Point));
            planner.Add((stance, index, point));
        }
        return new(styles, results, planner.GroupBy(p => p.Stance).ToDictionary(g => g.Key, g => g.Select(x => x.Index).ToArray()), profiles.Count);
    }

    // Requiring a different stack, or more units up front, is itself a trade-off.
    private static bool NoWorse(AttackAlternative a, AttackAlternative b) =>
        a.Seconds <= b.Seconds && a.Supplies.All(x => b.Supplies.Any(y => x.Item == y.Item &&
            x.Required <= y.Required && x.ExpectedPerKill <= y.ExpectedPerKill));

    // Stance, hit chance, attack speed and supply costs do not affect the landed hit
    // distribution. Share the integral across every matching profile for this enemy.
    private readonly record struct DamageProfile(int Min, int Max, double Crit, double Multiplier, double Negation,
        double Factor, int Armour, int Ward, int Hp);

    // A stripped utility can leave a dark fight with a free slot. Keep
    // counters, pinned empty slots and the current search exclusions intact.
    internal static LoadoutPick FillPassiveLight(OptimizerInput input, PreparedOptimizerPool pool, LoadoutPick pick)
    {
        int darkness = input.Area is null ? 0 : (int)ActionCtx.Num(input.Area.Json, "Darkness");
        if (darkness <= 0) return pick;
        var tools = new Dictionary<string, string>(pick.Toolbelt);
        foreach (var slot in pool.RawSlots)
        {
            if (slot.FitsType != "MelvorBase:CombatUtility" || !slot.SlotId.StartsWith(ToolbeltPrefix, StringComparison.Ordinal)
                || input.Pinned.ContainsKey(slot.SlotId)) continue;
            var key = slot.SlotId[ToolbeltPrefix.Length..];
            if (tools.ContainsKey(key)) continue;
            var item = slot.Pool.Where(id => !tools.ContainsValue(id) && !IsConsumableToolbelt(input.Data, id))
                .Select(id => (Id: id, Light: MaxLight(pool.GetTbMods(id), darkness)))
                .Where(x => x.Light > 0).DefaultIfEmpty().MaxBy(x => x.Light);
            if (item.Id is not null) tools[key] = item.Id;
        }
        return pick with { Toolbelt = tools };
    }

    private static double MaxLight(ModifierSet mods, int darkness) => mods.Entries.Sum(e => e.Name switch
    {
        "FlatLight" => Math.Max(0, e.Value),
        "FlatDarkness" => Math.Max(0, -e.Value),
        "PercentDarkness" => Math.Max(0, -darkness * e.Value),
        _ => 0,
    });

    private sealed partial class AttackProjection(PreparedOptimizerPool pool, PreparedFight.FightSlice fight,
        OptimizerInput input, CombatMeta.StanceDef stance, Dictionary<DamageProfile, double> profiles, EncounterScreen? screen = null)
    {
        private readonly LoadoutStats.LastEnemy _enemy = new(pool);
        private readonly ModifierSet _basis = (screen?.Basis ?? input.BaseMods).Filter(e => e.IsGlobal || e.StatsType is
            "MelvorBase:Character" or "MelvorBase:Target" or "MelvorBase:CombatAreas" or
            "MelvorBase:AmmoConsumption" or "MelvorBase:MagicSpell" or "MelvorBase:CombatAction", _ => false);
        private readonly List<AttackAlternative> _frontier = [];
        private int _evaluated, _tooDark;
        private double _optimistic = double.PositiveInfinity;

        internal StanceAlternatives Result() => new(stance.Id, stance.StyleId,
            double.IsFinite(_optimistic) ? _optimistic : null, _evaluated, _tooDark, _frontier.OrderBy(a => a.Seconds).ToArray());

        internal void Add(EquipmentBranch branch, ApparelPlan? plan = null)
        {
            var style = pool.Meta.Styles[stance.StyleId];
            double? threshold = LightThreshold();
            // Without a cutoff only the presence of darkness changes the light axis.
            // A cutoff also depends on area, passive and toolbelt light.
            var variant = plan?.ForLight(threshold is null ? 0 : fight.Darkness, threshold);
            // The plan already distinguishes stance, gear availability, area and task
            // conditions. Spell unlocks, attack profiles and scores remain live.
            string?[] Spells(Dictionary<string, string> core) =>
                screen is not null && style.UsesSpells
                    ? branch.Spells.Where(s => screen.Allows(core.GetValueOrDefault(Weapon), s)).ToArray()
                    : branch.Spells.Cast<string?>().DefaultIfEmpty().ToArray();
            if (variant?.Groups is { } groups)
            {
                foreach (var group in groups)
                    RankOutfits(group.Core, group.Outfits, Spells(group.Core), branch.RequiredAmmo);
                return;
            }
            var light = threshold is double cutoff ? LightConstraint(branch, cutoff) : null;
            string[] axes = [stance.AccuracyStat, style.StrengthBonusStat, style.MaxHitStat,
                style.DamageBonusStat, "PowerRatings:" + branch.DamageType, style.AttackIntervalStat];
            var remaining = branch.Choices.Where(kv => kv.Key != Weapon && kv.Value.Count > 1 &&
                !kv.Value.Any(id => id is not null && pool.GetInfo(id)?.AmmoType is not null)).ToArray();
            var cores = branch.Choices.Except(remaining).ToArray();
            if (screen is { FixedOrder: false } && light is not null)
                remaining = remaining.OrderByDescending(s => s.Value.OfType<string>()
                    .Select(screen.Light).DefaultIfEmpty().Max()).ToArray();
            var apparel = variant?.Rows ?? Apparel(remaining, axes, branch, cores, light);
            List<OutfitGroup>? prepared = plan is not null && screen?.Rank is not null ? [] : null;
            int retained = 0;
            var relaxed = screen is null ? Relax(remaining, axes, branch) : null;
            foreach (var core in Combinations(cores, 0, new()))
            {
                if (!Fits(core)) continue;
                if (branch.RequiredAmmo is { } type && !core.Values.Any(id => pool.GetInfo(id)?.AmmoType == type)) continue;
                var spells = Spells(core);
                if (spells.Length == 0)
                {
                    prepared = null;
                    continue;
                }
                List<(Dictionary<string, string> Gear, Row Row)>? candidates =
                    screen?.Rank is not null && (prepared is not null || apparel.Count > 1) ? new(apparel.Count) : null;
                foreach (var row in apparel)
                {
                    var gear = new Dictionary<string, string>(core);
                    foreach (var (slot, item) in row.Gear) gear.Add(slot, item);
                    if (light is not null && !light(gear, null))
                    {
                        _tooDark += spells.Length;
                        continue;
                    }
                    if (!Fits(gear)) continue;
                    if (candidates is not null) candidates.Add((gear, row));
                    else foreach (var spell in spells) Measure(gear, spell, branch.RequiredAmmo, null);
                }
                if (candidates is not null)
                {
                    var outfits = PrepareOutfits(core, candidates);
                    // Do not retain an unbounded product of cores and apparel.
                    retained += 1 + outfits.Count;
                    if (retained > 1024) prepared = null;
                    prepared?.Add(new(core, outfits));
                    RankOutfits(core, outfits, spells, branch.RequiredAmmo);
                }
                if (relaxed is not null && remaining.Length > 0)
                    foreach (var spell in spells) Measure(core, spell, branch.RequiredAmmo, relaxed);
            }
            if (variant is not null)
            {
                variant.Groups = prepared;
                variant.Rows = prepared is null ? apparel : null;
            }
        }

        // A weapon and outfit must be able to see the target even with the most
        // favorable spell. Overcount conditional, element and matchup bonuses. Leave
        // variable area effects to the full stat calculation.
        private delegate bool CanSee(Dictionary<string, string> gear, LightSuffix? suffix);
        private sealed record LightSuffix(double Light, HashSet<string> Possible);
        private double? LightThreshold()
        {
            if (fight.Darkness < CombatModel.MaxDarkness || input.Area?.Json.TryGetProperty("Effect", out var effect) == true &&
                effect.ValueKind == JsonValueKind.Object) return null;
            double Light(ModifierSet mods) => MaxLight(mods, fight.Darkness);
            var basis = CombatFight.FightModifiers(input.Data, _basis, _context, input.Enemy, input.Area, resolveConditions: false);
            double required = fight.Darkness - CombatModel.MaxDarkness - Light(basis)
                - pool.Meta.TriangleBonuses.Values.Sum(Light) - pool.Meta.ElementalBonuses.Values.Sum(Light);
            return required < 0 ? null : required;
        }

        private CanSee LightConstraint(EquipmentBranch branch, double required)
        {
            double Light(ModifierSet mods) => MaxLight(mods, fight.Darkness);
            var items = branch.Choices.Values.SelectMany(c => c).OfType<string>().Distinct()
                .ToDictionary(id => id, id => Light(pool.GetInfo(id)!.Mods));
            var sets = pool.Meta.SetBonuses.SelectMany(s => s.Tiers.Select(t =>
                (s.Items, Count: t.Item1, Light: Light(t.Mods)))).Where(t => t.Light > 0).ToArray();
            return (gear, suffix) =>
            {
                double light = suffix?.Light ?? 0;
                foreach (var id in gear.Values) light += items[id];
                if (light > required) return true;
                foreach (var set in sets)
                    if (gear.Values.Count(set.Items.Contains) + (suffix?.Possible.Count(set.Items.Contains) ?? 0) >= set.Count)
                        light += set.Light;
                return light > required;
            };
        }

        private bool Fits(Dictionary<string, string> gear)
        {
            foreach (var id in gear.Values)
            {
                var occupied = pool.GetInfo(id)!.Occupies;
                for (int i = 0; i < occupied.Count; i++)
                    if (gear.ContainsKey(occupied[i])) return false;
                if (pool.EnoughForAllSlots(id)) continue;
                long left = pool.Copies!.GetValueOrDefault(id);
                foreach (var other in gear.Values)
                    if (other == id && --left < 0) return false;
            }
            return true;
        }

        private static IEnumerable<Dictionary<string, string>> Combinations(
            KeyValuePair<string, List<string?>>[] slots, int index, Dictionary<string, string> gear)
        {
            if (index == slots.Length) { yield return new(gear); yield break; }
            var (key, choices) = slots[index];
            foreach (var item in choices)
            {
                if (item is not null) gear[key] = item;
                foreach (var result in Combinations(slots, index + 1, gear)) yield return result;
                gear.Remove(key);
            }
        }

        internal sealed record OutfitGroup(Dictionary<string, string> Core, List<Outfit> Outfits);

        internal sealed class ApparelVariant(int darkness, double? threshold)
        {
            internal readonly (int Darkness, double? Threshold) Key = (darkness, threshold);
            internal List<Row>? Rows;
            internal List<OutfitGroup>? Groups;
        }

        internal sealed class ApparelPlan(EquipmentBranch branch)
        {
            internal EquipmentBranch Branch { get; } = branch;
            // A shared branch can alternate between several light requirements.
            // Keep the last three exact variants, never scores or player modifiers.
            private readonly List<ApparelVariant> _variants = [];

            internal ApparelVariant ForLight(int darkness, double? threshold)
            {
                for (int i = 0; i < _variants.Count; i++)
                {
                    var existing = _variants[i];
                    if (existing.Key != (darkness, threshold)) continue;
                    if (i != 0)
                    {
                        _variants.RemoveAt(i);
                        _variants.Insert(0, existing);
                    }
                    return existing;
                }
                if (_variants.Count == 3) _variants.RemoveAt(2);
                var variant = new ApparelVariant(darkness, threshold);
                _variants.Insert(0, variant);
                return variant;
            }

            internal bool Matches(EquipmentBranch other) =>
                Branch.RequiredAmmo == other.RequiredAmmo && Branch.DamageType == other.DamageType &&
                Branch.Spells.SequenceEqual(other.Spells) && Branch.Sets.SequenceEqual(other.Sets) &&
                Branch.Choices.Count == other.Choices.Count && Branch.Choices.Zip(other.Choices)
                    .All(pair => pair.First.Key == pair.Second.Key && pair.First.Value.SequenceEqual(pair.Second.Value));
        }

        internal sealed record Row(Dictionary<string, string> Gear, double[] Stats);
        // Combine raw offensive stats jointly, keeping one representative per non-dominated
        // vector. Shared items must remain distinguishable until their final possible slot.
        private List<Row> Apparel(KeyValuePair<string, List<string?>>[] slots, string[] axes, EquipmentBranch branch,
            KeyValuePair<string, List<string?>>[] cores, CanSee? light)
        {
            var tiers = pool.PossibleSets.SelectMany(set => set.Tiers
                .Where(t => branch.Sets.Contains($"{set.Id}/{t.Item1}"))
                .Select(t => (set.Items, Count: t.Item1))).ToArray();
            // With the full catalogue, scanning every piece of every set for
            // every partial outfit dominates the search. Index memberships once.
            var membership = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int j = 0; j < tiers.Length; j++)
                foreach (var piece in tiers[j].Items)
                {
                    if (!membership.TryGetValue(piece, out var indicesForPiece)) membership[piece] = indicesForPiece = [];
                    indicesForPiece.Add(j);
                }
            var distinctPieces = new HashSet<string>(StringComparer.Ordinal);
            var counts = new int[tiers.Length];
            var code = new char[tiers.Length];

            string SetKey(Dictionary<string, string> gear, int[] possible)
            {
                distinctPieces.Clear();
                Array.Clear(counts);
                foreach (var piece in gear.Values)
                    if (membership.TryGetValue(piece, out var memberships) && distinctPieces.Add(piece))
                        foreach (int j in memberships) counts[j]++;

                // One code unit per tier. Zero merges unreachable paths, one
                // means complete, and larger values preserve the remaining need.
                for (int j = 0; j < tiers.Length; j++)
                {
                    int need = Math.Max(0, tiers[j].Count - counts[j]);
                    code[j] = need > possible[j] ? '\0' : checked((char)(need + 1));
                }
                return new string(code);
            }
            var coreItems = cores.SelectMany(s => s.Value).OfType<string>().ToHashSet();
            var occupied = branch.Choices.Values.SelectMany(x => x).OfType<string>()
                .SelectMany(id => pool.GetInfo(id)!.Occupies).ToHashSet();
            // Different scoped bonuses cannot be traded one-for-one. Track them on
            // separate axes, including preservation and flat costs for attack supplies.
            var indices = new Dictionary<string, int>();
            var effects = new Dictionary<string, List<(int Index, double Value)>>();
            foreach (var id in slots.SelectMany(s => s.Value).OfType<string>().Distinct())
            {
                effects[id] = [];
                var info = pool.GetInfo(id)!;
                for (int j = 0; j < axes.Length; j++)
                    if (info.Stats.TryGetValue(axes[j], out var amount) && amount != 0)
                        effects[id].Add((j, j == axes.Length - 1 ? -amount : amount));
                foreach (var e in info.Mods.Entries)
                {
                    if (!Possible(e)) continue;
                    // Resource-only tradeoffs remain in the supply frontier. In the
                    // analytical race every candidate has unlimited supplies.
                    if (screen is { RateOnly: true } &&
                        e.Name is "FlatRuneCost" or "RunePreservationChance" or "AmmoPreservationChance") continue;
                    if (e.Context.Any(k => k.StartsWith("CombatStyle=", StringComparison.Ordinal) && k != "CombatStyle=" + stance.StyleId ||
                        k.StartsWith("AttackStance=", StringComparison.Ordinal) && k != "AttackStance=" + stance.Id ||
                        k.StartsWith("CombatStat=", StringComparison.Ordinal) && !axes.Contains(k["CombatStat=".Length..]))) continue;
                    int direction = e.Name switch
                    {
                        "FlatAttackInterval" or "PercentAttackInterval" or "FlatRuneCost" => -1,
                        "FlatLight" when fight.Darkness > 0 => 1,
                        "RunePreservationChance" when pool.Meta.Styles[stance.StyleId].UsesSpells => 1,
                        "AmmoPreservationChance" when branch.RequiredAmmo is not null => 1,
                        "FlatCombatLevel" or "FlatCombatStatValue" or "PercentCombatStatValue" or "FlatMaxHit" or "PercentMaxHit"
                            or "FlatMinHit" or "PercentAccuracyRating" or "FlatPowerRating" or "PercentPowerRating"
                            or "FlatHitChance" or "FlatCriticalHitChance" or "FlatCriticalHitMultiplier" or "PercentDamageDealt" => 1,
                        _ => 0,
                    };
                    if (direction == 0) continue;
                    if (e.Context.Contains("CombatStat=" + axes[^1])) direction = -direction;
                    string axis = e.Name + "|" + string.Join('|', e.Context.Order(StringComparer.Ordinal)) +
                        "|" + e.Conditional?.Condition.GetRawText();
                    if (!indices.TryGetValue(axis, out int index)) indices[axis] = index = axes.Length + indices.Count;
                    effects[id].Add((index, direction * e.Value));
                }
            }
            // The core can occupy slots entirely outside this apparel search.
            // Only keep occupancy in the signature if a variable slot can interact.
            bool trackOccupancy = occupied.Count != 0 && (slots.Any(s => occupied.Contains(s.Key))
                || effects.Keys.Any(id => pool.GetInfo(id)!.Occupies.Count != 0));
            var prefixItems = new HashSet<string>();
            List<Row> rows = [new(new(), new double[axes.Length + indices.Count])];
            for (int i = 0; i < slots.Length; i++)
            {
                var (key, choices) = slots[i];
                var shared = slots.Skip(i + 1).SelectMany(s => s.Value).OfType<string>().ToHashSet();
                shared.UnionWith(coreItems);
                prefixItems.UnionWith(choices.OfType<string>());
                bool trackShared = shared.Overlaps(prefixItems);
                // Give each unassigned slot its brightest item, including the weapon.
                // Grant every still-reachable set even if those choices conflict.
                LightSuffix? suffix = screen is { FixedOrder: false } && light is not null
                    ? new(slots.Skip(i + 1).Concat(cores).Sum(slot => slot.Value.OfType<string>()
                        .Select(screen.Light).DefaultIfEmpty().Max()), shared) : null;
                var possible = tiers.Select(t => shared.Count(t.Items.Contains)).ToArray();
                var groups = new Dictionary<string, List<Row>>();
                // Reuse scratch space across siblings. Only surviving rows own
                // a new dictionary and vector, including when both ring slots vary.
                var stats = new double[axes.Length + indices.Count];
                bool changesSet = choices.OfType<string>().Any(membership.ContainsKey);
                foreach (var row in rows)
                {
                    var gear = new Dictionary<string, string>(row.Gear);
                    var fixedSet = tiers.Length == 0 ? "" : changesSet ? null : SetKey(gear, possible);
                    foreach (var item in choices)
                    {
                        if (screen is not null) screen.PartialRows++;
                        gear.Remove(key);
                        row.Stats.CopyTo(stats, 0);
                        if (item is not null)
                        {
                            if (trackOccupancy && (pool.GetInfo(item)!.Occupies.Any(gear.ContainsKey) ||
                                occupied.Contains(key) && gear.Values.Any(id => pool.GetInfo(id)!.Occupies.Contains(key)))) continue;
                            if (!pool.EnoughForAllSlots(item) && gear.Values.Count(id => id == item) >= pool.Copies!.GetValueOrDefault(item)) continue;
                            gear.Add(key, item);
                            foreach (var (index, value) in effects[item]) stats[index] += value;
                        }
                        if (suffix is not null && !light!(gear, suffix))
                        {
                            screen!.PartialDark++;
                            continue;
                        }
                        string signature = trackShared
                            ? string.Join('|', gear.Values.Where(shared.Contains).Order(StringComparer.Ordinal)) : "";
                        if (trackOccupancy)
                        {
                            signature += "#" + string.Join('|', gear.Keys.Where(occupied.Contains));
                            signature += "#" + string.Join('|', gear.Values.SelectMany(id => pool.GetInfo(id)!.Occupies));
                        }
                        signature += fixedSet ?? SetKey(gear, possible);
                        if (!groups.TryGetValue(signature, out var group)) groups[signature] = group = [];
                        if (Dominated(group, stats)) continue;
                        for (int j = group.Count - 1; j >= 0; j--)
                            if (Covers(stats, group[j].Stats)) group.RemoveAt(j);
                        group.Add(new(new(gear), (double[])stats.Clone()));
                    }
                }
                rows = groups.Values.SelectMany(g => screen is { RateOnly: true } && g.Count > 12
                    ? RateRepresentatives(g) : g).ToList();
            }
            return rows;

            static bool Dominated(List<Row> group, double[] stats)
            {
                foreach (var row in group)
                    if (Covers(row.Stats, stats)) return true;
                return false;
            }

            static bool Covers(double[] a, double[] b)
            {
                for (int i = 0; i < a.Length; i++) if (a[i] < b[i]) return false;
                return true;
            }
        }

        private readonly CombatLoadout _context = new(new Dictionary<string, string>(), stance.Id, null, [], null,
            input.SlayerTask, input.SlayerTargets);

        private bool Possible(ModifierEntry entry) => entry.Conditional is not { } c ||
            ActionCtx.Str(c.Condition, "Type") is not ("MelvorBase:FightingSlayerTask" or "MelvorBase:CombatInArea") ||
            CombatFight.PlayerCondition(input.Data, _context, c.Condition, input.Enemy.Id, input.Area) != false;

        private sealed record Relaxation(Dictionary<string, double> Stats, List<ModifierEntry> Bonuses);
        // Let each slot simultaneously supply its best value on each axis. Include beneficial
        // offensive modifiers and reachable sets even if they are mutually exclusive.
        private Relaxation Relax(KeyValuePair<string, List<string?>>[] slots, string[] axes, EquipmentBranch branch)
        {
            var stats = new Dictionary<string, double>();
            var bonuses = new List<ModifierEntry>();
            foreach (var (_, choices) in slots)
            {
                var items = choices.OfType<string>().Select(id => pool.GetInfo(id)!).ToList();
                foreach (string key in axes.Distinct().Where(k => k.Length > 0))
                {
                    var values = items.Select(x => x.Stats.GetValueOrDefault(key)).Append(0);
                    stats[key] = stats.GetValueOrDefault(key) + (key == axes[^1] ? values.Min() : values.Max());
                }
                foreach (var item in items) AddBonuses(item.Mods);
            }
            foreach (var set in pool.Meta.SetBonuses)
            foreach (var (count, mods) in set.Tiers)
                if (branch.Sets.Contains($"{set.Id}/{count}")) AddBonuses(mods);
            return new(stats, bonuses);

            void AddBonuses(ModifierSet mods)
            {
                foreach (var entry in mods.Entries)
                {
                    if (!Possible(entry) || !entry.Context.Contains(ModifierSet.ComponentKey(CombatFight.Entity, "Player"))) continue;
                    if (entry.Name is "FlatAttackInterval" or "PercentAttackInterval" or "FlatDarkness"
                        ? entry.Value >= 0 : entry.Value <= 0) continue;
                    bonuses.Add(entry.Conditional is { } c ? entry with { Conditional = null, Unevaluated = c.IfMet } : entry);
                }
            }
        }

        private ModifierSet? _passives;

        private ModifierSet OutfitModifiers(Dictionary<string, string> gear, CombatLoadout loadout, Relaxation? relaxed)
        {
            Func<JsonElement, bool?> condition = c =>
                CombatFight.PlayerCondition(input.Data, loadout, c, input.Enemy.Id, input.Area);

            // Direct ranking needs only active stat entries. Without a variable
            // area effect, the passive suffix is identical for every outfit.
            // Resolve its conditions per loadout and preserve summation order.
            var basis = new ModifierSet();
            if (screen is { RateOnly: true } && relaxed is null &&
                !(input.Area?.Json.TryGetProperty("Effect", out var effect) == true &&
                    effect.ValueKind == JsonValueKind.Object))
            {
                _passives ??= CombatFight.FightModifiers(input.Data, EmptyMods, _context, input.Enemy, input.Area,
                    resolveConditions: false);
                basis.AddEntriesResolved(_basis, condition);
                foreach (var id in gear.Values.Distinct()) basis.AddEntriesResolved(pool.GetInfo(id)!.Mods, condition);
                AddSetsResolved(pool, basis, gear, condition);
                basis.AddEntriesResolved(_passives, condition);
                return basis;
            }

            basis.AddEntries(_basis);
            foreach (var id in gear.Values.Distinct()) basis.AddEntries(pool.GetInfo(id)!.Mods);
            if (relaxed is null) AddSetsResolved(pool, basis, gear, condition);
            else basis.AddRange(relaxed.Bonuses);
            return CombatFight.FightModifiers(input.Data, basis, loadout, input.Enemy, input.Area);
        }

        private (CombatantStats Player, CombatantStats Enemy, ModifierSet Mods) Prepare(
            Dictionary<string, string> gear, string? spell, Relaxation? relaxed)
        {
            var loadout = new CombatLoadout(gear, stance.Id, spell, [], null, input.SlayerTask, input.SlayerTargets);
            var mods = OutfitModifiers(gear, loadout, relaxed);
            var setup = pool.Queue is { } cache
                ? cache.Basis(loadout) with { Mods = mods, AreaDarkness = fight.Darkness }
                : CombatFight.PlayerSetup(input.Data, input.Levels, loadout, mods, fight.Darkness);
            if (relaxed is not null)
            {
                var stats = new Dictionary<string, double>(setup.BaseStats);
                var power = new Dictionary<string, int>(setup.PowerRatings);
                foreach (var (key, value) in relaxed.Stats)
                    if (key == "PowerRatings:" + setup.DamageTypeId)
                        power[setup.DamageTypeId] = power.GetValueOrDefault(setup.DamageTypeId) + (int)value;
                    else stats[key] = stats.GetValueOrDefault(key) + value;
                setup = setup with { BaseStats = stats, PowerRatings = power };
            }
            CombatFight.AddMatchupModifiers(input.Data, mods, stance.StyleId, fight.DominantStyle, setup.ElementId, fight.Base.Element);
            var p = pool.Queue?.Compute(setup, fight.DominantStance, fight.Base.DamageType)
                ?? CombatModel.ComputeFast(input.Data, setup, fight.DominantStance, setup.DamageTypeId, fight.Base.DamageType);
            var enemySetup = CombatFight.EnemySetup(input.Enemy, fight.DominantStance, mods);
            var e = pool.Queue?.Compute(enemySetup, stance.Id, setup.DamageTypeId)
                ?? _enemy.Compute(enemySetup, stance.Id, setup.DamageTypeId);
            return (p, e, mods);
        }

        private void Measure(Dictionary<string, string> gear, string? spell, string? ammoType, Relaxation? relaxed)
        {
            var (p, e, mods) = Prepare(gear, spell, relaxed);
            if (relaxed is null) _evaluated++;
            if (CombatModel.Immune(p, e, mods) || p.DarknessPenalty >= CombatModel.MaxDarkness) return;
            double chance = CombatModel.HitChance(p, e, mods);
            if (chance <= 0) return;
            var profile = new DamageProfile(p.MinHit, p.MaxHit, p.CritChance, p.CritMultiplier, e.DamageNegationChance,
                CombatModel.DamageFactor(p, e, mods, p.Setup.DamageTypeId), e.Armour, e.MaxWard, e.MaxHitpoints);
            if (screen is not null)
            {
                screen.Consider(gear, spell, stance.Id, profile, chance, p.AttackInterval, mods);
                return;
            }
            if (!profiles.TryGetValue(profile, out double hits))
                profiles[profile] = hits = CombatModel.LandedHitsToKill(profile.Min, profile.Max, profile.Crit, profile.Multiplier,
                    profile.Negation, profile.Factor, profile.Armour, profile.Ward, profile.Hp, out _);
            double attacks = Math.Max(1, hits) / chance;
            double seconds = attacks * p.AttackInterval / 1000;
            if (!double.IsFinite(seconds)) return;
            _optimistic = Math.Min(_optimistic, seconds);
            if (relaxed is not null) return;

            var costs = new List<AttackSupply>();
            if (ammoType is not null)
            {
                string ammo = gear.Values.First(id => pool.GetInfo(id)?.AmmoType == ammoType);
                double preserve = CombatEngine.AmmoPreservation(ammoType, mods);
                costs.Add(new(ammo, 1, preserve, attacks * (1 - preserve)));
            }
            if (spell is not null && input.Data.Get("MagicSpell", spell) is { } magic)
            {
                var runes = new List<CombatCost>();
                double preserve = CombatEngine.SpellCosts(magic, mods, runes);
                foreach (var (item, qty) in runes) costs.Add(new(item, qty, preserve, attacks * qty * (1 - preserve)));
            }
            var point = new AttackAlternative(gear, spell, seconds, attacks, costs);
            if (_frontier.Any(other => NoWorse(other, point))) return;
            _frontier.RemoveAll(other => NoWorse(point, other));
            _frontier.Add(point);
        }
    }
}
