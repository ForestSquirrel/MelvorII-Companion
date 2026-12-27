// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Text;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// A combat level plan starts with the same six simulated targets as the Planner. Retain
/// several enemies, not just the first winner. Levels change their relative value even
/// when no new equipment opens. Recheck candidates with the same long seeded combat run.
/// </summary>
internal sealed class WorldTraining(SimView sim, GameData data, PlanLoadoutDto? settings, WorldTraining.Library library)
{
    internal sealed class Library
    {
        private readonly Dictionary<string, IReadOnlyList<TrainingSpot>> _searches = new(StringComparer.Ordinal);
        private readonly Queue<string> _order = [];

        // Only share complete optimizer outputs. A cancelled search cannot poison the next job.
        internal IReadOnlyList<TrainingSpot> Find(string key, Func<IReadOnlyList<TrainingSpot>> build)
        {
            lock (_searches) if (_searches.TryGetValue(key, out var saved)) return saved;
            var result = build();
            lock (_searches)
            {
                if (_searches.TryGetValue(key, out var existing)) return existing;
                if (_order.Count >= 256) _searches.Remove(_order.Dequeue());
                _order.Enqueue(key);
                _searches.Add(key, result);
            }
            return result;
        }
    }

    private sealed record Study(int Level, string Gear, string Access, IReadOnlyList<TrainingSpot> Finalists,
        IReadOnlyDictionary<string, string> Targets)
    {
        internal readonly Dictionary<string, IReadOnlyList<TrainingSpot>> Refreshes = new(StringComparer.Ordinal);
        internal TrainingSpot? OpeningStock { get; set; }
    }

    // One measurement per distinct set of levels, modifiers, eligible gear and targets.
    // Levels alone never invalidate the gear shortlist, but always invalidate its rates.
    private sealed record Measurement(IReadOnlyList<TrainingSpot> Candidates)
    {
        internal readonly Dictionary<string, IReadOnlyList<TrainingSpot>> Extras = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, PlanRow> Rows = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, Study> _studies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Measurement> _measured = new(StringComparer.Ordinal);
    private WorldSnapshot? _origin;
    internal Action<string, string, int, int>? Progress { get; set; }
    internal CancellationToken Cancellation { get; set; }
    internal bool FreeInputs { get; set; }
    internal GuildProgress? GuildProgress { get; set; }
    internal TrainingSelection? Selection { get; init; }
    private readonly Dictionary<string, IReadOnlyList<PlanRow>> _selected = new(StringComparer.Ordinal);
    internal PlanLists Lists { get; init; } = PlanLists.None;

    internal void OnSave(WorldSnapshot world)
    {
        _origin = world;
        _prepared.Clear();
        _selected.Clear();
        _supplies.Clear();
        if (_measured.Count > 128) _measured.Clear();
    }

    // Only the optimizer sees the starting copies of spent consumables. A fight in
    // the event loop still needs to pay for every reload from the projected bank.
    // Do not turn the mean flow of a rare drop into an owned equipment unlock.
    private WorldSnapshot Inventory(WorldSnapshot w)
    {
        _origin ??= w;
        if (ReferenceEquals(w.Bank, _origin.Bank)) return w;
        var bank = w.Bank;
        foreach (var (id, flow) in w.Bank)
            if (flow.Rate != 0)
            {
                if (_origin.Bank.TryGetValue(id, out var original)) bank = bank.SetItem(id, original);
                else bank = bank.Remove(id);
            }
        return w with { Bank = bank };
    }

    // Ownership is relevant to the optimizer only up to the number of copies it can
    // equip. Enemy and slot access have already passed the snapshot's requirements.
    private static string GearKey(TrainingInput input, WorldSnapshot w)
    {
        var t = input.Template;
        var inventory = t.Slots.SelectMany(s => s.Pool).GroupBy(x => x, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => $"{g.Key}={Math.Min(g.Count(), t.Copies?.GetValueOrDefault(g.Key) ?? 0)}");
        var signature = string.Join("|", string.Join(";", t.Slots.Select(s => s.SlotId + "=" + string.Join(",", s.Pool))),
            string.Join(",", inventory), string.Join(",", t.Pinned), string.Join(",", t.Spells),
            string.Join(",", t.Start), t.StartSpell, t.StartStance, t.Food,
            string.Join(";", w.Toolbelts.Select(b => b.Key + "=" + string.Join(",", b.Value.Values.Select(v => v.Item)))),
            DeclaredInputs.Key(w, [WorldInput.Pets, WorldInput.ShopPurchases, WorldInput.Astrology, WorldInput.Guild, WorldInput.Bonfire]));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)), 0, 16);
    }

    // Completing a task changes that enemy's on-task bonuses, drops and credit.
    // It does not change fights against unrelated enemies.
    private static string FightKey(TrainingInput input, TrainingTarget target) =>
        string.Join("/", target.Enemy.Id, target.Area?.Id,
            string.Join(",", input.Template.SlayerTargets?.GetValueOrDefault(target.Enemy.Id) ?? []));

    private IReadOnlyList<TrainingSpot> FindAll(TrainingInput input, string key) =>
        library.Find("all|" + key, () => CombatTrainer.Run(input with { Top = input.Simulate },
            p => Progress?.Invoke(input.Objective.Skills[0], p.Phase, p.Done, p.Total), Cancellation).Spots);

    // A few active targets are enough for alternating rune shortages.
    private readonly Dictionary<string, CombatOptimizer.SupplySearch> _supplies = new(StringComparer.Ordinal);

    private IReadOnlyList<TrainingSpot> FindOne(TrainingInput input, string key, TrainingTarget target, IReadOnlySet<string>? exclude = null)
    {
        // Supplying a fight often levels a gathering skill. Reuse an expensive single-enemy
        // search only when its filtered gear, modifiers, combat levels and settings agree.
        var request = exclude is null ? input : input with { Template = CombatOptimizer.Without(input.Template, exclude) };
        string pool = WorldFightSearch.GearKey(request.Template);
        return library.Find($"one|{key}|{pool}", () =>
        {
            Cancellation.ThrowIfCancellationRequested();
            Progress?.Invoke(input.Objective.Skills[0], "equipment", 0, 1);
            string basis = key + "|" + (exclude is null ? pool : WorldFightSearch.GearKey(input.Template));
            if (!_supplies.TryGetValue(basis, out var variants))
            {
                if (_supplies.Count >= 4) _supplies.Remove(_supplies.Keys.First());
                _supplies[basis] = variants = CombatTrainer.ForSupplies(input, target);
            }
            var best = variants.Best(exclude, Cancellation);
            return best is null ? [] : [new TrainingSpot(target, best, null, input.Objective.Of(best.Run), 0)];
        });
    }

    // Every supply break rechecks the bank, even when the eligible equipment,
    // enemies and combat modifiers are unchanged. Cache only the optimizer input.
    // RunnablePolicy and Stocked below still use the current costs and quantities.
    private static readonly WorldInput[] PreparationInputs =
    [
        .. DeclaredInputs.Player, WorldInput.StoredGear, WorldInput.Food, WorldInput.Stances,
        WorldInput.Prayers, WorldInput.Spell, WorldInput.SlayerTasks,
    ];
    private Dictionary<string, int>? _equipment;
    private readonly Dictionary<(string Entity, string State, string Copies), Preparation> _prepared = [];
    internal sealed record Preparation(TrainingInput Input, string Gear, string Access, int Level, string Key);

    internal Preparation Prepare(WorldSnapshot w, string entity) => Prepare(w, [entity]);

    private Preparation Prepare(WorldSnapshot w, IReadOnlyList<string> skills)
    {
        string objective = string.Join("+", skills);
        // Only equipment and toolbelt items can appear in the optimizer's owned
        // slots. Include whole copies of each. A second ring may fill another slot.
        _equipment ??= data.OfType("Item").Where(item =>
            item.Json.TryGetProperty("Capabilities", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object &&
            (c.TryGetProperty("MelvorBase:Equipment", out _) || c.TryGetProperty("MelvorBase:Toolbelt", out _)))
            .Select((item, index) => (item.Id, index)).ToDictionary(x => x.Id, x => x.index, StringComparer.Ordinal);
        var projected = Inventory(w);
        var copies = new StringBuilder();
        foreach (var (id, flow) in projected.Bank)
            if (flow.Value >= 1 && _equipment.TryGetValue(id, out int index))
                copies.Append(index).Append('=').Append((long)flow.Value).Append(';');
        // Counters can change on every kill. Only a new rank or a crossed
        // requirement should change the key for an otherwise identical fight.
        var inputs = GuildProgress?.ForRates(w) ?? w;
        var signature = (objective, DeclaredInputs.Key(inputs, PreparationInputs), copies.ToString());
        if (_prepared.TryGetValue(signature, out var prepared)) return prepared;

        // Search preferences apply only to automatic choices. The fixed fight
        // still needs owned, unlocked equipment and must obey the item lists.
        var input = sim.TrainingAt(projected, skills, Selection is null ? settings : null);
        input = input with { Template = input.Template with { RecordHits = true } };
        if (Lists.Banned.Count > 0) input = input with { Template = CombatOptimizer.Without(input.Template, Lists.Banned) };
        // A list's Slayer leg can exhaust every known assignment. Simulate all its
        // distinct enemies once to avoid another full search for each permutation.
        if (skills.Contains(TrainingObjective.Slayer)) input = input with { Simulate = input.Targets.Count };
        string gear = GearKey(input, inputs);
        string access = gear + "|" + string.Join(";", input.Targets.Select(t => FightKey(input, t)));
        var state = projected.State(data);
        int level = skills.Min(s => state.Level(s));
        // A supply skill can level without changing the combat calculation.
        // Match every measured input, including side levels and modifiers.
        string measurement = WorldFightSearch.GearKey(input.Template);
        if (_prepared.Count >= 24) _prepared.Remove(_prepared.Keys.First());
        return _prepared[signature] = new Preparation(input, gear, access, level, $"{objective}|{access}|{measurement}");
    }

    internal IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string entity, IReadOnlyList<PlanFood> foods,
        string? enemy = null, OptimizerCandidate? current = null, IReadOnlyList<string>? together = null)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (Selection is { } selected)
        {
            // A saved choice supplies identifiers only. Recheck the stance,
            // ownership, locked slots, assignments and combat rates at each
            // decision. An unavailable setup must never trigger a replacement.
            var skills = together ?? [entity];
            if (!new TrainingObjective(skills).Allows(data, selected.Stance)) return [];
            var prepared = Prepare(w, skills);
            if (_selected.TryGetValue(prepared.Key, out var saved)) return saved;
            if (_selected.Count >= 128) _selected.Remove(_selected.Keys.First());
            var measuredSpot = CombatTrainer.Selected(prepared.Input, selected, Cancellation);
            return _selected[prepared.Key] = measuredSpot is not null &&
                WorldCombat.TrainingRow(data, measuredSpot, entity, foods) is { } trained ? [trained] : [];
        }
        var (input, gear, access, level, key) = together is null ? Prepare(w, entity) : Prepare(w, together);
        string objective = together is null ? entity : string.Join("+", together);
        if (input.Targets.Count == 0) return [];
        if (!_studies.TryGetValue(objective, out var study))
        {
            var first = FindAll(input, key);
            _studies[objective] = study = new Study(level, gear, access, first,
                input.Targets.ToDictionary(t => t.Enemy.Id, t => FightKey(input, t), StringComparer.Ordinal));
            _measured[key] = new Measurement(first);
            if (!FreeInputs && first.Count > 0) study.OpeningStock = Stocked(_measured[key], first[0]);
        }
        if (!_measured.TryGetValue(key, out var measured))
        {
            Progress?.Invoke(entity, "rechecking", level, 0);
            var replay = CombatTrainer.Replay(input, study.Finalists, Cancellation).ToList();
            var decision = new Measurement(replay);
            if (replay.Count == 0) replay.AddRange(FindAll(input, key));
            else if (access != study.Access || level / 5 != study.Level / 5 || replay[0].Target.Enemy.Id != study.Finalists[0].Target.Enemy.Id)
            {
                int leaders = level / 5 != study.Level / 5 ? 2 : 1;
                foreach (var leader in replay.Take(leaders).Select(s => s.Target).ToArray())
                {
                    // Every Slayer target already got its own search. Completing an unrelated
                    // assignment does not change this target's modifiers or equipment choices.
                    if (input.Objective.Skills.Contains(TrainingObjective.Slayer) && gear == study.Gear && level / 5 == study.Level / 5 &&
                        study.Targets.GetValueOrDefault(leader.Enemy.Id) == FightKey(input, leader)) continue;
                    replay.AddRange(Optimize(decision, leader));
                }
                var opened = input.Targets.Where(t => !study.Targets.ContainsKey(t.Enemy.Id)).ToList();
                if (opened.Count > 0)
                {
                    string name = "opened|" + string.Join(";", opened.Select(t => FightKey(input, t)));
                    replay.AddRange(Refresh(decision, name, () => FindAll(input with { Targets = opened }, name + "|" + key)));
                }
            }
            if (study.OpeningStock is { } opening)
                replay.AddRange(CombatTrainer.Replay(input, [opening], Cancellation));
            if (_measured.Count >= 256) _measured.Remove(_measured.Keys.First());
            _measured[key] = measured = decision;
        }

        // Retain a previous setup even after its opponent drops out of the shortlist.
        // In particular, a level-up while offline cannot change the player's equipment.
        var spots = measured.Candidates.ToList();
        string? heldKey = null;
        if (current is not null && input.Targets.FirstOrDefault(t => t.Enemy.Id == enemy) is { } target)
        {
            var held = new TrainingSpot(target, current, null, 0, 0);
            heldKey = WorldCombat.TrainingKey(held);
            if (spots.All(s => WorldCombat.TrainingKey(s) != heldKey))
            {
                if (!measured.Extras.TryGetValue(heldKey, out var kept))
                    measured.Extras[heldKey] = kept = CombatTrainer.Replay(input, [held], Cancellation);
                spots.AddRange(kept);
            }
        }
        if (spots.Count == 0) return [];
        var best = spots.OrderBy(s => s.Best.Run.DeathsPerHour > 0).ThenByDescending(s => s.XpPerHour).First();
        if (!FreeInputs)
        {
            var stocked = Stocked(measured, best);
            if (stocked is not null) spots.Add(stocked);
            // A setup selected for XP/h can spend much longer earning Prayer Points
            // than it gains in combat. Re-simulate the leaders with prayers disabled,
            // including the change in incoming damage and ammo use. Prayer XP itself
            // requires an active prayer.
            if (!input.Objective.Skills.Contains(TrainingObjective.Prayer))
            {
                WithoutPrayers(best);
                if (stocked is not null) WithoutPrayers(stocked);
            }
        }
        var viable = spots.Where(f => f.XpPerHour > 0 && f.Best.Run.KillsPerHour > 0)
            .DistinctBy(WorldCombat.TrainingKey).OrderByDescending(f => f.XpPerHour).ToList();
        if (viable.Any(s => s.Best.Run.DeathsPerHour == 0))
            viable.RemoveAll(s => s.Best.Run.DeathsPerHour > 0 && WorldCombat.TrainingKey(s) != heldKey);
        var rows = new List<PlanRow>(viable.Count);
        foreach (var f in viable)
        {
            string setup = WorldCombat.TrainingKey(f);
            if (!measured.Rows.TryGetValue(setup, out var row))
            {
                if (WorldCombat.TrainingRow(data, f, entity, foods) is not { } found) continue;
                measured.Rows[setup] = row = found;
            }
            rows.Add(row);
        }
        return rows;

        void WithoutPrayers(TrainingSpot spot)
        {
            var prayer = spot.Best.Run.Prayer;
            if (prayer.ActivationCost <= 0) return;
            // A late level can last many hours. Keep a measured alternative
            // while a refill could still be needed before that level.
            double wallet = w.Stock(PrayerRules.Points);
            if (wallet >= prayer.ActivationCost)
            {
                if (prayer.SpentPerHour <= 0) return;
                double xp = w.Xp.GetValueOrDefault(entity).Value;
                int next = ExperienceTable.SkillLevel(xp) + 1;
                double rate = spot.Best.Run.XpBySkill.GetValueOrDefault(entity);
                if (rate > 0 && next <= ExperienceTable.SkillCap &&
                    wallet >= prayer.SpentPerHour * Math.Max(1, (ExperienceTable.XpForLevel(next) - xp) / rate)) return;
            }
            var bare = spot with { Best = spot.Best with { Prayers = [] } };
            string key = WorldCombat.TrainingKey(bare);
            if (!measured.Extras.TryGetValue(key, out var alternatives))
                measured.Extras[key] = alternatives = CombatTrainer.Replay(input, [bare], Cancellation);
            spots.AddRange(alternatives);
        }

        IReadOnlyList<TrainingSpot> Optimize(Measurement m, TrainingTarget t, IReadOnlySet<string>? exclude = null)
        {
            string fight = FightKey(input, t);
            string name = exclude is null ? fight : fight + "|" + string.Join(",", exclude.Order(StringComparer.Ordinal));
            return Refresh(m, name, () => FindOne(input, $"{objective}|{fight}", t, exclude));
        }

        // A five-level boundary widens the search to two leaders. Refresh
        // them at the actual training level, so a supplier earning unrelated
        // Guild points cannot decide when we try a better weapon.
        IReadOnlyList<TrainingSpot> Refresh(Measurement m, string name, Func<IReadOnlyList<TrainingSpot>> search)
        {
            if (m.Extras.TryGetValue(name, out var exact)) return exact;
            string group = $"{gear}|{level}|{name}";
            if (study.Refreshes.TryGetValue(group, out var old))
                return m.Extras[name] = CombatTrainer.Replay(input, old, Cancellation);
            var fresh = search();
            if (study.Refreshes.Count >= 64) study.Refreshes.Remove(study.Refreshes.Keys.First());
            return m.Extras[name] = study.Refreshes[group] = fresh;
        }

        // Stocks can change between two decisions at the very same level. Check the
        // bank again for each successive candidate, including its own requirements.
        TrainingSpot? Stocked(Measurement m, TrainingSpot spot)
        {
            var exclude = new HashSet<string>(StringComparer.Ordinal);
            for (int round = 0; round < 3; round++)
            {
                int before = exclude.Count;
                foreach (var (item, use) in spot.Best.Run.UsedPerHour)
                    if (use > 0 && double.IsFinite(use) && data.Get("Item", item) is not null &&
                        !Lists.Free.Contains(item) && w.Bank.GetValueOrDefault(item).Value < use)
                        exclude.Add(item);
                // Preservation can leave the hourly estimate below the first
                // cast, or remove the item from measured spending altogether.
                if (spot.Best.Run.Replay?.FirstAttack is { } first)
                    foreach (var (item, need) in first)
                        if (!Lists.Free.Contains(item) && w.Stock(item) + 1e-9 < need) exclude.Add(item);
                if (exclude.Count == before) return before == 0 ? null : spot;
                if (Optimize(m, spot.Target, exclude).FirstOrDefault() is not { } next) break;
                spot = next;
            }
            return null;
        }
    }

    private readonly Dictionary<string, IReadOnlyList<string>> _compatible = new(StringComparer.Ordinal);

    // Include the first unfinished skill and as many other targets as a stance
    // permits. When one finishes, reconsider which skills can now train together.
    internal IReadOnlyList<string> Compatible(IReadOnlyList<string> pending)
    {
        if (pending.Count == 1) return pending;
        string key = string.Join("+", pending);
        if (_compatible.TryGetValue(key, out var cached)) return cached;
        var stances = new TrainingObjective(pending).StanceSkills.ToHashSet(StringComparer.Ordinal);
        return _compatible[key] = data.OfType("AttackStance").Select(s => TrainingObjective.StanceGains(data, s.Id))
            .Select(gains => pending.Where(s => !stances.Contains(s) || gains.Contains(s)).ToList())
            .Where(group => group.Count > 0 && group[0] == pending[0])
            .MaxBy(group => group.Count) ?? [pending[0]];
    }

    internal IReadOnlyList<PlanRow> SharedRows(WorldSnapshot w, string primary, IReadOnlyList<string> pending,
        IReadOnlyList<PlanFood> foods, string? enemy, OptimizerCandidate? current)
    {
        string focus = pending[0];
        var together = Selection is null ? Compatible(pending) : pending;
        var rows = Rows(w, focus, foods, enemy, current, together);
        if (Selection is null && rows.Count == 0 && together.Count > 1)
            rows = Rows(w, focus, foods, enemy, current);
        var result = rows.Select(r => Attribute(r, focus)).ToList();

        // A projected stance change cannot happen offline. Replay the old setup
        // even when it contributes no XP to the new focus. The online policy
        // will only choose a fight that advances that focus.
        if (Selection is null && current is not null && enemy is not null &&
            !result.Any(r => r.EnemyId == enemy && r.Variant == WorldCombat.TrainingSetup(enemy, r.FightArea, current)))
        {
            var input = Prepare(w, TrainingObjective.Hitpoints).Input;
            if (input.Targets.FirstOrDefault(t => t.Enemy.Id == enemy) is { } target &&
                CombatTrainer.Replay(input, [new TrainingSpot(target, current, null, 0, 0)], Cancellation).FirstOrDefault() is { } held &&
                WorldCombat.TrainingRow(data, held, TrainingObjective.Hitpoints, foods) is { } previous)
                result.Add(Attribute(previous, TrainingObjective.Hitpoints));
        }
        return result;

        PlanRow Attribute(PlanRow row, string source)
        {
            if (source == primary) return row;
            var side = (row.XpTo ?? new Dictionary<string, double>()).ToDictionary();
            side.Remove(primary, out double own);
            side[source] = row.XpPerHour;
            return row with { RowId = "fight:" + primary, XpPerHour = own, XpTo = side };
        }
    }
}
