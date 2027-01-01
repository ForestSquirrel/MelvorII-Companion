// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Progress;

namespace Melvor.Calc;

// A single immutable planner snapshot. Reuse an identical trial on a supply
// retry, but only offer outfits in the current request's eligible shortlist.
public sealed partial class LightSearch(int pilotKills = 32)
{
    internal sealed record Measurement(int Pilots, int Finals, OptimizerCandidate[] Candidates);
    private sealed class Trial(LoadoutPick pick)
    {
        internal readonly LoadoutPick Pick = pick;
        internal RunSummary Short = null!;
        internal OptimizerCandidate? Candidate;
        internal bool Finished, Shortened, Extended;
        internal bool Survived => Short.KillsPerHour > 0 && Short.DeathsPerHour == 0;
    }

    private static string PickKey(LoadoutPick p) =>
        JsonSerializer.Serialize(new { p.Stance, p.Spell, p.Equipment, p.Toolbelt, p.Prayers, p.Imbuement });

    private readonly Dictionary<string, Trial> _recent = [];
    private (string Enemy, string? Area, int Kills, int Limit, int? BigHitAt) _target;
    internal PilotMatchup? Assessment { get; init; }
    internal ScreenedPick? Risk { get; private set; }

    internal static PilotMatchup Assess(OptimizerInput input, IReadOnlyList<LoadoutPick> picks) =>
        picks.Count == 0 ? new("unknown", null, null, null, null, true, 0, 0, null)
            : new CombatEngine(CombatOptimizer.PickSetup(input, picks[0]), 1).Matchup(picks[0]);

    internal Measurement Measure(OptimizerInput input, PreparedOptimizerPool pool, PlayerState player,
        IReadOnlyList<LoadoutPick> picks, int jobs, CancellationToken cancel = default, bool resources = true, bool alternatives = false)
    {
        var parallel = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = jobs };
        var matchup = Assessment ?? Assess(input, picks);
        if (resources)
        {
            var screened = Partition(input, pool, player, picks, parallel, matchup);
            Risk = screened.FirstOrDefault(p => p.Class == "manual") ?? screened.FirstOrDefault();
            picks = screened.Where(p => p.Class == "auto").Select(p => p.Pick).ToArray();
        }
        var budget = new PilotBudget(matchup, pilotKills);
        int limit = input.BigHitAt is null ? budget.Kills : 64;
        var target = (input.Enemy.Id, input.Area?.Id, input.FinalKills, limit, input.BigHitAt);
        if (_target != target || _recent.Count + picks.Count > 256) _recent.Clear();
        _target = target;
        var requested = new HashSet<Trial>();
        var confirmed = new List<Trial>();
        int pilots = 0, finals = 0;

        Trial[] Pilot(IEnumerable<LoadoutPick> proposals)
        {
            var batch = new List<Trial>();
            foreach (var p in proposals)
            {
                string key = PickKey(p);
                if (!_recent.TryGetValue(key, out var t)) _recent[key] = t = new(p);
                if (requested.Add(t)) batch.Add(t);
            }
            var pending = batch.Where(t => t.Short is null).ToArray();
            Parallel.ForEach(pending, parallel, t =>
            {
                var setup = CombatOptimizer.PickSetup(input, t.Pick);
                t.Short = CombatFight.Summarize(setup, limit, 3.0 * limit / 64, 71039, false,
                    input.BigHitAt is null, reuseStats: true, cancel: cancel);
            });
            pilots += pending.Length;
            return batch.ToArray();
        }

        void Confirm(IEnumerable<Trial> choices, bool shorten = false, bool extend = false)
        {
            var batch = choices.Where(t => t.Survived && (extend || !confirmed.Contains(t))).Distinct().ToArray();
            if (!extend) confirmed.AddRange(batch);
            // A supply retry can require more evidence for an earlier winner.
            var pending = batch.Where(t => !t.Finished || t.Shortened && !shorten || extend && !t.Extended).ToArray();
            finals += pending.Length;
            Parallel.ForEach(pending, parallel, t =>
            {
                var p = t.Pick;
                var gear = new CombatLoadout(p.Equipment, p.Stance, p.Spell, p.Prayers, input.Food, input.SlayerTask, input.SlayerTargets);
                // Stable kill times say little about the frequency of rare hits.
                var trial = input.BigHitAt is null ? new ConfirmationTrial(shorten) : null;
                int kills = extend ? 2 * input.FinalKills : input.FinalKills;
                var result = pool.Replay(input.Enemy, input.Area, gear, p.Toolbelt, p.Imbuement, input.BigHitAt, kills, true,
                    null, true, trial, cancel);
                t.Candidate = result?.Run.DeathsPerHour == 0 ? result : null;
                t.Shortened = trial?.Shortened == true;
                t.Extended = extend;
                t.Finished = true;
            });
        }

        Measurement Result(OptimizerCandidate? retrySeed = null)
        {
            var ordered = confirmed.Select(t => t.Candidate).OfType<OptimizerCandidate>()
                .OrderByDescending(c => ReferenceEquals(c, retrySeed) ? double.PositiveInfinity :
                    input.BigHitAt is null ? c.Run.KillsPerHour : c.Run.BigHitsPerHour).ToArray();
            return new(pilots, finals, ordered);
        }

        if (input.BigHitAt is not null)
        {
            // A short pilot can miss rare crits. Always confirm the analytical
            // leader as well as the two best observed qualifying hit rates.
            var safe = Pilot(picks).Where(t => t.Survived).ToArray();
            var leaders = safe.Where(t => t.Short.BigHitsPerHour > 0)
                .OrderByDescending(t => t.Short.BigHitsPerHour).Take(2);
            Confirm(leaders.Concat(safe.Take(1)));
            // Spend a second, longer run only on close contenders when
            // qualifying strikes occur less than once per kill.
            if (confirmed.MaxBy(t => t.Candidate?.Run.BigHitsPerHour ?? 0)?.Candidate?.Run is { } winner &&
                winner.BigHitsPerHour > 0 && winner.BigHitsPerHour < winner.KillsPerHour)
            {
                var contenders = confirmed.Where(t => t.Candidate?.Run.BigHitsPerHour >= .97 * winner.BigHitsPerHour).ToArray();
                if (contenders.Length > 1) Confirm(contenders, extend: true);
            }
            return Result();
        }

        var firstBatch = budget.First(picks);
        var challenger = budget.CheckEffects && firstBatch.Count > 0
            ? EffectChallenger(input, pool, player, firstBatch[0], parallel) : null;
        var initial = Pilot(challenger is null ? firstBatch : firstBatch.Append(challenger));
        if (firstBatch.Count < picks.Count && !initial.Any(t => t.Survived))
            initial = [.. initial, .. Pilot(picks)];
        var clean = initial.Where(t => t.Survived).OrderByDescending(t => t.Short.KillsPerHour).ToArray();
        // Decide shortening from the original pilot gap. ConfirmationTrial
        // still checks the actual outfit's hit margin.
        static string? Weapon(Trial t) => t.Pick.Equipment.GetValueOrDefault(CombatOptimizer.WeaponSlotId);
        var rival = clean.Length > 1 ? clean.Skip(1).FirstOrDefault(t => Weapon(t) != Weapon(clean[0])) : null;
        bool close = rival is not null && rival.Short.KillsPerHour >= .97 * clean[0].Short.KillsPerHour;
        bool shorten = !alternatives && !close && budget.AllowShortLeader;
        Confirm(clean.Take(1), shorten);
        // On a disappointing confirmation, try the projected leader or a close rival.
        // On death, try at most two other survivors.
        if (clean.Length > 0 && clean[0].Candidate is { } first)
        {
            // A noisy eight-kill pilot can put the projected leader outside the
            // tie window. Recheck it against the confirmed pace with 5% slack.
            if (budget.CheckProjection &&
                clean.MaxBy(t => t.Pick.EstimatedKph) is { } projected &&
                projected.Pick.EstimatedKph > clean[0].Pick.EstimatedKph &&
                projected.Short.KillsPerHour >= .95 * first.Run.KillsPerHour)
                Confirm([projected], shorten);
            else if (close && rival is not null
                && first.Run.KillsPerHour < rival.Short.KillsPerHour)
                Confirm([rival]);
        }
        else
        {
            Confirm(clean.Skip(1).DistinctBy(Weapon).Take(2));
        }
        // An eight-kill pilot is noisy. When only the stance changes, give the
        // better projected stance its own confirmation even if the global
        // analytical favourite was a different weapon.
        if (budget.CheckProjection && confirmed.MaxBy(t => t.Candidate?.Run.KillsPerHour ?? 0) is { Candidate: { } measured } lead)
        {
            var better = clean.Where(t => t.Pick.EstimatedKph > lead.Pick.EstimatedKph &&
                t.Pick.Stance != lead.Pick.Stance && SameLoadoutExceptStance(t.Pick, lead.Pick)).MaxBy(t => t.Pick.EstimatedKph);
            if (better is not null) Confirm([better], shorten);
            else if (clean.FirstOrDefault(t => !confirmed.Contains(t) && Weapon(t) != Weapon(lead) &&
                t.Short.KillsPerHour > measured.Run.KillsPerHour) is { } next)
                Confirm([next], shorten);
        }
        if (!resources) return Result();

        OptimizerCandidate? retrySeed = null;
        if (confirmed.Select(t => t.Candidate).OfType<OptimizerCandidate>().MaxBy(c => c.Run.KillsPerHour) is { } leader)
        {
            // A slower stance can avoid a whole chain of supplies. Compare
            // per kill and confirm a few alternatives on independent runs.
            var savers = new List<Trial>();
            if (alternatives)
            {
                // Use both short-run and analytical evidence. Rerank only by
                // measured results after all finalists have been confirmed.
                var competitive = clean.Where(t => t.Short.KillsPerHour >= .75 * leader.Run.KillsPerHour).ToArray();
                savers.AddRange(competitive.OrderByDescending(t => t.Short.KillsPerHour * t.Pick.EstimatedKph).Take(3));
                foreach (var group in competitive.GroupBy(t => pool.Meta.Stances[t.Pick.Stance].StyleId))
                    savers.Add(group.First());
                // A bolt, a rune and a potion aren't interchangeable. Let each
                // resource nominate a finalist. Confirm deduplicates the batch.
                void Save(double current, Func<RunSummary, double> rate)
                {
                    if (current <= 0 || competitive.MinBy(t => rate(t.Short) / t.Short.KillsPerHour) is not { } cheap) return;
                    if (rate(cheap.Short) / cheap.Short.KillsPerHour < current / leader.Run.KillsPerHour)
                        savers.Add(cheap);
                }
                Save(leader.AmmoPerHour, r => r.Replay?.Ammo is { } id ? r.UsedPerHour.GetValueOrDefault(id) : 0);
                Save(leader.Run.RunesPerHour, r => r.RunesPerHour);
                Save(leader.Run.ConsumablesPerHour, r => r.ConsumablesPerHour);
            }
            if (clean.Where(t => t.Short.UsedPerHour.Values.All(q => q <= 0))
                .MaxBy(t => t.Short.KillsPerHour) is { } free) savers.Add(free);
            if (leader.Run.FoodPerHour > 0 && clean.MinBy(t => t.Short.FoodPerHour / t.Short.KillsPerHour) is { } light)
                savers.Add(light);
            // A potion or casing makes even melee look consumable-heavy in
            // the pilot. Preserve the strongest competitive ammo-free weapon.
            if (leader.Spell is not null || leader.AmmoPerHour > 0)
            {
                var melee = picks.FirstOrDefault(p => p.Spell is null &&
                    !p.Equipment.Values.Any(id => pool.GetInfo(id)?.AmmoType is not null));
                if (melee is not null && melee.EstimatedKph >= .8 * picks[0].EstimatedKph)
                {
                    Pilot([melee]);
                    savers.Add(_recent[PickKey(melee)]);
                }
            }
            var basis = confirmed.First(t => t.Candidate == leader).Pick;
            var charges = new CombatEngine(CombatOptimizer.PickSetup(input, basis), 1).Replay(1).Charges.ToHashSet();
            var passive = basis with
            {
                Toolbelt = basis.Toolbelt.Where(t => input.Pinned.GetValueOrDefault("tb:" + t.Key) is not null ||
                    t.Key != "MelvorBase:CombatPotion" && !charges.Contains(t.Value)).ToDictionary(),
                Imbuement = input.Pinned.GetValueOrDefault("imb") is null ? null : basis.Imbuement,
            };
            Trial? PassivePilot(LoadoutPick pick)
            {
                if (new ScreenedPick(pick, new CombatEngine(CombatOptimizer.PickSetup(input, pick), 1).DirectHits()).Class != "auto")
                    return null;
                Pilot([pick]);
                return _recent[PickKey(pick)];
            }
            if (PassivePilot(passive) is { } stripped) savers.Add(stripped);
            Confirm(savers, shorten);

            // Keep the original retry trigger even if passive light wins
            // this pilot. A fully stocked tool can hide the search for
            // another weapon when the original utility runs out.
            var lit = CombatOptimizer.FillPassiveLight(input, pool, passive);
            if (lit.Toolbelt.Count > passive.Toolbelt.Count && PassivePilot(lit) is { } extra)
            {
                retrySeed = confirmed.Select(t => t.Candidate).OfType<OptimizerCandidate>().MaxBy(c => c.Run.KillsPerHour);
                Confirm([extra], shorten);
            }
        }
        return Result(retrySeed);
    }

    private static bool SameLoadoutExceptStance(LoadoutPick a, LoadoutPick b) =>
        a.Spell == b.Spell && a.Imbuement == b.Imbuement && a.Prayers.SequenceEqual(b.Prayers) &&
        a.Equipment.Count == b.Equipment.Count && a.Equipment.All(p => b.Equipment.GetValueOrDefault(p.Key) == p.Value) &&
        a.Toolbelt.Count == b.Toolbelt.Count && a.Toolbelt.All(p => b.Toolbelt.GetValueOrDefault(p.Key) == p.Value);

    private IEnumerable<LoadoutPick> Defensive(OptimizerInput input, PreparedOptimizerPool pool,
        PlayerState player, LoadoutPick basis, ParallelOptions parallel)
    {
        // Swap only already occupied, unpinned armour slots. Leave the
        // weapon, its occupied slots, ammunition and support intact.
        var swaps = new List<(string Slot, string Item, LoadoutPick Pick)>();
        foreach (var slot in input.Slots)
        {
            string key = slot.SlotId;
            if (key is not ("MelvorBase:Helmet" or "MelvorBase:RingSlot1" or "MelvorBase:Torso" or "MelvorBase:Cape")
                || input.Pinned.ContainsKey(key) || !basis.Equipment.ContainsKey(key)) continue;
            foreach (var item in slot.Pool)
            {
                if (basis.Equipment.Values.Contains(item) || pool.GetInfo(item) is not { Occupies.Count: 0 } ||
                    input.Copies?.GetValueOrDefault(item, 1) <= 0) continue;
                swaps.Add((key, item, basis with { Equipment = new Dictionary<string, string>(basis.Equipment) { [key] = item } }));
            }
        }
        (int Margin, double Kph) Value(LoadoutPick p) =>
            new CombatEngine(CombatOptimizer.PickSetup(input, p), 1).SwapValue();
        var basisValue = Value(basis);
        int original = basisValue.Margin;
        var values = new (int Margin, double Kph)[swaps.Count];
        Parallel.For(0, swaps.Count, parallel, i => values[i] = Value(swaps[i].Pick));
        var strongest = Enumerable.Range(0, swaps.Count).Where(i => values[i].Margin > original)
            .OrderByDescending(i => values[i].Margin).DistinctBy(i => swaps[i].Slot).Take(2).ToArray();
        int Efficient(int best)
        {
            if (original == int.MinValue || original > 0 || basisValue.Kph <= 0) return best;
            // Keep the slots and combined protection of Triage. Compare
            // singles by KPH sacrificed per useful HP, capped at +1 HP.
            // If one item clears the threshold, require that from its rival.
            double Cost(int i) => (basisValue.Kph - values[i].Kph) /
                (Math.Min(1, values[i].Margin) - (double)original);
            int choice = best;
            for (int i = 0; i < swaps.Count; i++)
            {
                if (swaps[i].Slot != swaps[best].Slot || values[i].Margin <= original ||
                    values[best].Margin > 0 && values[i].Margin <= 0 || Cost(i) >= Cost(choice)) continue;
                if (CombatOptimizer.SpellUnlocked(input, player, swaps[i].Pick)) choice = i;
            }
            return choice;
        }
        var upgrades = strongest.Select(i => swaps[i]).ToArray();
        var gear = new Dictionary<string, string>(basis.Equipment);
        foreach (int i in strongest)
        {
            var (slot, item, _) = swaps[i];
            var pick = swaps[Efficient(i)].Pick;
            if (CombatOptimizer.SpellUnlocked(input, player, pick)) yield return pick;
            if (!gear.Values.Contains(item)) gear[slot] = item;
        }
        if (upgrades.Length > 1)
        {
            var combined = basis with { Equipment = gear };
            if (CombatOptimizer.SpellUnlocked(input, player, combined)) yield return combined;
        }
    }
}
