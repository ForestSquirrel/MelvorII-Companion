// SPDX-License-Identifier: MIT

namespace Melvor.Calc;

public sealed partial class MultiLoadouts
{
    private int _pilots;

    // Rank complete outfits against the weighted waves before per-enemy cuts.
    // Preserve the original leaders and let complete dungeon runs break ties.
    private IEnumerable<Choice> DungeonFinalists(LoadoutPick[] proposed, List<EncounterPick> raw,
        Func<IEnumerable<LoadoutPick>, List<Choice>> rank)
    {
        // Combine also tries the unboosted basis. That basis must respect fixed buffs.
        var prayers = _input.Pinned.Where(k => k.Key.StartsWith(CombatOptimizer.PrayerPrefix, StringComparison.Ordinal))
            .Select(k => k.Value).OfType<string>().ToArray();
        var imb = _input.Pinned.GetValueOrDefault(CombatOptimizer.ImbuementKey);
        var shared = rank(raw.Select(p => new LoadoutPick(p.Stance, p.Spell, p.Equipment, p.Toolbelt, prayers, imb, 0)));
        var combined = rank(Combine(shared, proposed, rank));
        var trials = rank(proposed).Take(2).Concat(combined.Take(2))
            .Concat(combined.DistinctBy(c => Weapon(c.Pick)).Take(4))
            .DistinctBy(c => PickKey(c.Pick)).ToArray();
        trials = trials.Concat(trials.Take(2).SelectMany(c => UtilityChoices(c, true)))
            .DistinctBy(c => PickKey(c.Pick)).ToArray();

        Choice[] Round(Choice[] choices, int clears, int hours, int seed, int keep)
        {
            var runs = new RunSummary[choices.Length];
            Parallel.For(0, choices.Length, _parallel, i =>
                runs[i] = CombatFight.Summarize(CombatOptimizer.PickSetup(_input, choices[i].Pick),
                    clears, hours, seed, false, false, cancel: Cancel));
            _pilots += runs.Length;
            return choices.Select((c, i) => (c, run: runs[i]))
                .OrderByDescending(x => x.run.DungeonsPerHour > 0).ThenBy(x => x.run.DeathsPerHour > 0)
                .ThenByDescending(x => x.run.DungeonsPerHour).Take(keep).Select(x => x.c).ToArray();
        }

        var close = Round(trials, 4, 3, 71039, 4);
        var finalists = Round(close, 30, 15, 4979, 2);
        return finalists;
    }

    // Challenge the current belt one vacant utility slot at a time. Identical
    // slot pools only need one placement per tool. Keep the original in the race.
    private IEnumerable<Choice> UtilityChoices(Choice basis, bool consumables)
    {
        yield return basis;
        var pick = basis.Pick;
        var used = pick.Toolbelt.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var slot in _input.Slots)
        {
            if (slot.FitsType != "MelvorBase:CombatUtility" ||
                !slot.SlotId.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal) ||
                _input.Pinned.ContainsKey(slot.SlotId)) continue;
            var key = slot.SlotId[CombatOptimizer.ToolbeltPrefix.Length..];
            if (pick.Toolbelt.ContainsKey(key)) continue;
            foreach (var tool in slot.Pool)
            {
                if (!used.Add(tool) || (!consumables && _pool!.ConsumableToolbelt.Contains(tool)) ||
                    _input.Copies?.GetValueOrDefault(tool, 1) <= 0) continue;
                var belt = new Dictionary<string, string>(pick.Toolbelt) { [key] = tool };
                yield return basis with { Pick = pick with { Toolbelt = belt } };
            }
        }
    }

    private static string? Weapon(LoadoutPick p) => p.Equipment.GetValueOrDefault(CombatOptimizer.WeaponSlotId);
    private static string Belt(LoadoutPick p) => string.Join(',', p.Toolbelt.OrderBy(t => t.Key));

    private Choice[][] MasterShortlist(LoadoutPick[] proposed, List<EncounterPick> raw,
        Func<IEnumerable<LoadoutPick>, List<Choice>> rank)
    {
        var pool = _pool!;
        var groups = _groups!;
        string Style(LoadoutPick p) => pool.Meta.Stances[p.Stance].StyleId;
        var counters = new HashSet<string>();
        foreach (var t in _input.Mix!)
        {
            var changes = new List<SlotReduction>();
            LoadoutReduction.SuggestCounters(pool, PreparedFight.Build(_input.Data, t.Enemy, t.Area),
                new(_input.Pinned), changes);
            foreach (var change in changes)
                if (change.FixedItem is { } id) counters.Add(id);
        }
        var shared = rank(raw.Select(p => new LoadoutPick(p.Stance, p.Spell, p.Equipment, p.Toolbelt, [], null, 0)));
        proposed = proposed.Concat(Combine(shared, proposed, rank)).DistinctBy(PickKey).ToArray();

        // A prayer or consumable permission widens a group. Score each unique
        // proposal once and share it with every group that can equip it.
        IEnumerable<LoadoutPick> Variants(LoadoutPick p)
        {
            var free = p.Toolbelt.Where(t => !pool.ConsumableToolbelt.Contains(t.Value)).ToDictionary();
            yield return p;
            yield return p with { Prayers = [] };
            if (free.Count == p.Toolbelt.Count) yield break;
            yield return p with { Toolbelt = free };
            yield return p with { Prayers = [], Toolbelt = free };
        }

        var ranked = rank(proposed.SelectMany(Variants));
        return groups.Select(g =>
        {
            var allowed = ranked.Where(c => Style(c.Pick) == g.Style &&
                (g.Prayers || c.Pick.Prayers.Count == 0) &&
                (g.Consumables || !c.Pick.Toolbelt.Values.Any(pool.ConsumableToolbelt.Contains))).ToList();
            // The direct score misses several procs and area effects. Give
            // alternate weapons and tools a chance in the short simulation.
            var weapons = allowed.DistinctBy(c => Weapon(c.Pick)).Take(3).ToArray();
            var counterPairs = weapons.SelectMany(w => allowed.Where(c => Weapon(c.Pick) == Weapon(w.Pick) &&
                c.Pick.Toolbelt.Values.Any(counters.Contains)).DistinctBy(c => Belt(c.Pick)).Take(2));
            // The score can substantially underrate special attacks and area
            // counters. Drop secondary variations before losing either of those.
            return weapons.Concat(counterPairs).DistinctBy(c => PickKey(c.Pick)).ToArray();
        }).ToArray();
    }

    private IEnumerable<LoadoutPick> Combine(List<Choice> shared, LoadoutPick[] proposed,
        Func<IEnumerable<LoadoutPick>, List<Choice>> rank)
    {
        // Keep the entire gear block intact, including offhand, ammo, spell
        // and duplicate-slot constraints. Cross it with legal support options.
        foreach (var style in shared.GroupBy(c => _pool!.Meta.Stances[c.Pick.Stance].StyleId))
        {
            var leaders = style.Select(c => c.Pick);
            var gear = leaders.DistinctBy(Weapon).Take(3)
                .Concat(leaders.DistinctBy(p => (Weapon(p), p.Stance, p.Spell)).Take(5)).DistinctBy(PickKey).ToArray();
            var lead = gear[0];
            var belts = proposed.Concat(style.Select(c => c.Pick)).DistinctBy(Belt).ToList();
            foreach (var slot in _input.Slots.Where(s => s.FitsType == "MelvorBase:CombatUtility" &&
                s.SlotId.StartsWith(CombatOptimizer.ToolbeltPrefix, StringComparison.Ordinal) && !_input.Pinned.ContainsKey(s.SlotId)))
            {
                var id = slot.SlotId[CombatOptimizer.ToolbeltPrefix.Length..];
                foreach (var tool in slot.Pool.Where(tool => !lead.Toolbelt.Values.Contains(tool)))
                    belts.Add(lead with { Toolbelt = new Dictionary<string, string>(lead.Toolbelt) { [id] = tool } });
            }
            var ordered = rank(belts.Select(p => lead with { Toolbelt = p.Toolbelt })).Select(c => c.Pick).ToArray();
            var tools = ordered.Take(2)
                .Concat(ordered.Where(p => !p.Toolbelt.Values.Any(_pool!.ConsumableToolbelt.Contains)).Take(2))
                .Concat(style.Select(c => c.Pick)).DistinctBy(Belt).ToArray();
            foreach (var basis in gear)
            {
                var support = proposed.Where(p => p.Stance == basis.Stance && p.Spell == basis.Spell)
                    .DistinctBy(p => (p.Imbuement, string.Join(',', p.Prayers.Order()))).Take(3).Append(basis);
                foreach (var option in support)
                foreach (var tool in tools)
                    yield return basis with { Toolbelt = tool.Toolbelt, Prayers = option.Prayers, Imbuement = option.Imbuement };
            }
        }
    }

    // Permission groups can have identical winners. Replay each once, spreading
    // the work across enemies so even a single finalist can use multiple cores.
    private Outcome SharedFinals(List<Choice> finals)
    {
        var options = finals.Select(c => UtilityChoices(c, _groups![c.Group].Consumables).ToArray()).ToArray();
        var challenges = options.Where(g => g.Length > 1).ToArray();
        var runs = Pilots(challenges, 10);
        finals = options.Select(g => g.Length == 1 ? g[0] : Winner(g, runs)!).ToList();
        var mix = _input.Mix!;
        var (kills, hours) = MixBudget(_input);
        var batches = finals.GroupBy(c => (PickKey(c.Pick), string.Join(',', c.Pick.Prayers))).ToArray();
        var setups = batches.Select(b => CombatOptimizer.PickSetup(_input, b.First().Pick)).ToArray();
        var parts = batches.Select(_ => new RunSummary[mix.Count]).ToArray();
        Parallel.For(0, batches.Length * mix.Count, _parallel, index =>
        {
            int i = index / mix.Count, j = index % mix.Count;
            var t = mix[j];
            parts[i][j] = CombatFight.Summarize(setups[i] with { Enemy = t.Enemy, Area = t.Area }, kills, hours, 12345, false, false, cancel: Cancel);
        });
        var chosen = new OptimizerCandidate?[_groups!.Length];
        for (int i = 0; i < batches.Length; i++)
        {
            var run = CombatFight.MergeMix(parts[i]);
            if (run.CantAttack is not null) continue;
            var breakdown = mix.Select((t, j) => new MixPart(t.Enemy, t.Area, parts[i][j])).ToArray();
            foreach (var c in batches[i])
            {
                var p = c.Pick;
                double ammo = p.Equipment.Values.Where(id => _pool!.GetInfo(id)?.AmmoType is not null)
                    .Sum(id => run.UsedPerHour.GetValueOrDefault(id));
                chosen[c.Group] = new(p.Equipment, p.Toolbelt, p.Prayers, p.Imbuement, p.Stance, p.Spell,
                    run, c.Score, ammo, breakdown);
            }
        }
        return new(batches.Length + _pilots, Groups: chosen);
    }

    private Dictionary<string, RunSummary> Pilots(Choice[][] groups, int kills)
    {
        var trials = groups.SelectMany(g => g).DistinctBy(c => PickKey(c.Pick)).ToArray();
        var results = new RunSummary[trials.Length];
        Parallel.For(0, trials.Length, _parallel, i =>
        {
            var setup = CombatOptimizer.PickSetup(_input, trials[i].Pick);
            var parts = _input.Mix!.Select(t => CombatFight.Summarize(
                setup with { Enemy = t.Enemy, Area = t.Area }, kills, 0.75, 71039, false, false, cancel: Cancel)).ToList();
            results[i] = CombatFight.MergeMix(parts);
        });
        _pilots += trials.Length;
        return trials.Select((c, i) => (Key: PickKey(c.Pick), Run: results[i])).ToDictionary(t => t.Key, t => t.Run);
    }

    private Choice? Winner(Choice[] options, Dictionary<string, RunSummary> runs) =>
        options.Select(c => (Choice: c, Run: runs[PickKey(c.Pick)]))
            .OrderByDescending(x => x.Run.KillsPerHour > 0).ThenBy(x => x.Run.DeathsPerHour > 0)
            .ThenByDescending(x => _input.Objective!.Of(x.Run)).Select(x => x.Choice).FirstOrDefault();

    private IEnumerable<Choice> Race(Choice[][] groups)
    {
        var first = Pilots(groups, 3);
        double Score(RunSummary r) => _input.Objective!.Of(r);
        Choice[] Contenders(Choice[] group)
        {
            // Spend a second trial only on close calls among viable options.
            // Every contender in that group gets the same ten-kill replay.
            var viable = group.Select(c => (Choice: c, Run: first[PickKey(c.Pick)]))
                .Where(x => x.Run.KillsPerHour > 0 && x.Run.DeathsPerHour == 0).ToArray();
            if (viable.Length < 2) return [];
            double floor = 0.85 * viable.Max(x => Score(x.Run));
            var contenders = viable.Where(x => Score(x.Run) >= floor).Select(x => x.Choice).ToArray();
            return contenders.Length > 1 ? contenders : [];
        }
        var close = groups.Select(Contenders).ToArray();
        var second = Pilots(close, 10);
        for (int i = 0; i < groups.Length; i++)
        {
            bool recheck = close[i].Length > 0;
            var options = recheck ? close[i] : groups[i];
            var runs = recheck ? second : first;
            if (Winner(options, runs) is { } choice) yield return choice with { Group = i };
        }
    }
}
