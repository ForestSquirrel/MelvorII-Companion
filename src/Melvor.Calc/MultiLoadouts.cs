// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Melvor.Core.Progress;

namespace Melvor.Calc;

/// <summary>One search over dungeon waves, a Slayer assignment pool or a set of training spots.
/// Keep proposals local to each fight and measure the final builds against the full objective.</summary>
public sealed partial class MultiLoadouts
{
    private readonly PlayerState _player;
    private readonly LoadoutCatalog _catalog;
    private readonly OptimizerInput _input;
    private readonly ParallelOptions _parallel;
    private IReadOnlySet<string>? ExcludedSupplies { get; init; }
    private CancellationToken Cancel => _parallel.CancellationToken;

    private readonly (string Style, bool Prayers, bool Consumables)[]? _groups;

    private MultiLoadouts(OptimizerInput input, PlayerState player, LoadoutCatalog catalog, CancellationToken cancel,
        (string Style, bool Prayers, bool Consumables)[]? groups = null)
    {
        (_input, _player, _catalog, _groups) = (input, player, catalog, groups);
        _parallel = new ParallelOptions { CancellationToken = cancel };
    }

    public static OptimizerResult Dungeon(OptimizerInput input, PlayerState player, LoadoutCatalog catalog,
        CancellationToken cancel, Action<OptimizerProgress>? progress) =>
        new MultiLoadouts(input, player, catalog, cancel).Run(progress).Dungeon!;

    public static TrainingResult Train(TrainingInput input, PlayerState player, LoadoutCatalog catalog,
        CancellationToken cancel, Action<TrainingProgress>? progress, IReadOnlySet<string>? exclude = null)
    {
        if (exclude is { Count: > 0 })
            input = input with { Template = CombatOptimizer.Without(input.Template, exclude) };
        var search = new MultiLoadouts(input.Template, player, catalog, cancel) { ExcludedSupplies = exclude };
        return search.Run(training: progress, train: input).Training!;
    }

    public static OptimizerCandidate?[] Slayer(OptimizerInput input, (string Style, bool Prayers, bool Consumables)[] groups,
        PlayerState player, LoadoutCatalog catalog, CancellationToken cancel) =>
        new MultiLoadouts(input, player, catalog, cancel, groups).Run().Groups!;

    private sealed record Outcome(int Simulated, OptimizerResult? Dungeon = null, TrainingResult? Training = null,
        OptimizerCandidate?[]? Groups = null);

    private static (long Kills, double Hours) MixBudget(OptimizerInput input)
    {
        double scale = Math.Max(1, input.FinalKills / 150.0);
        return (Math.Max(15, (long)Math.Ceiling(150 * scale / input.Mix!.Count)), 5 * scale);
    }

    private PreparedOptimizerPool? _pool;
    private sealed record Choice(LoadoutPick Pick, double Score, OptimizerInput Input, int Group = 0);

    private Outcome Run(Action<OptimizerProgress>? progress = null, Action<TrainingProgress>? training = null, TrainingInput? train = null)
    {
        Cancel.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        int screened = 0;
        var objective = train?.Objective ?? _input.Objective;
        var template = _input with { Mix = null, Objective = null, Simulate = false };
        // The simulator assumes one eligible master. A planner with real tasks
        // must preserve every active master on a shared assignment.
        if (train is not null && train.Objective.Skills.Contains(TrainingObjective.Slayer))
            template = template with
            {
                SlayerTask = false,
                SlayerTargets = train.UseAssignments ? template.SlayerTargets : train.Targets
                    .Where(t => t.Masters.Count > 0).ToDictionary(t => t.Enemy.Id, t => (IReadOnlyList<string>)[t.Masters[0]]),
            };
        if (train is not null) template = CombatOptimizer.RestrictWeapons(template, train?.Objective);
        var session = new CombatOptimizer.RankSession(template, _player, _catalog) { Focused = train is not null, ExcludedSupplies = ExcludedSupplies };
        _pool ??= new PreparedOptimizerPool(template, _catalog);
        int jobs = Environment.ProcessorCount;
        var raw = new List<EncounterPick>();
        IReadOnlyList<LoadoutPick> Propose(OptimizerInput input)
        {
            var result = session.Propose(input.Enemy, input.Area, jobs, train?.Objective, train is null ? raw : null, Cancel);
            screened += result.Outfits;
            return result.Picks;
        }

        // Every score below uses the app's objective. A shared pick must face the
        // entire mix, with the original area for each enemy and the same gear.
        List<Choice> Score(OptimizerInput target, PreparedFight fight, IEnumerable<LoadoutPick> picks, int group = 0)
        {
            var unique = picks.DistinctBy(PickKey).ToArray();
            var values = new double[unique.Length];
            Parallel.For(0, unique.Length, _parallel, i =>
            {
                var p = unique[i];
                var slots = new Dictionary<string, string>(p.Equipment);
                foreach (var (slot, item) in p.Toolbelt) slots[CombatOptimizer.ToolbeltPrefix + slot] = item;
                for (int j = 0; j < p.Prayers.Count; j++) slots[CombatOptimizer.PrayerPrefix + j] = p.Prayers[j];
                if (p.Imbuement is not null) slots[CombatOptimizer.ImbuementKey] = p.Imbuement;
                values[i] = CombatOptimizer.ScoreLoadout(_pool, fight, new(slots, p.Stance, p.Spell, 0),
                    objective, target.SlayerTask, target.SlayerTargets, out _, splitPrayerHits: true);
            });
            return unique.Select((p, i) => new Choice(p, values[i], target, group))
                .Where(c => c.Score > 0).OrderByDescending(c => c.Score).ToList();
        }

        var finals = new List<Choice>();
        if (train is not null)
        {
            var contenders = new List<List<Choice>>();
            int done = 0;
            foreach (var t in train.Targets)
            {
                Cancel.ThrowIfCancellationRequested();
                training?.Invoke(new("screening", done++, train.Targets.Count, []));
                var input = template with { Enemy = t.Enemy, Area = t.Area };
                var fight = PreparedFight.Build(input.Data, t.Enemy, t.Area);
                var scored = Score(input, fight, Propose(input));
                if (scored.Count > 0) contenders.Add(scored);
            }
            // Keep the runner-up for each selected spot without spending two enemy slots on it.
            finals = contenders.OrderByDescending(list => list[0].Score).Take(train.Simulate)
                .SelectMany(list => list.Take(2)).ToList();
            training?.Invoke(new("simulating", 0, finals.Count, []));
        }
        else
        {
            var fight = PreparedFight.Build(_input.Data, _input.Enemy, _input.Area, _input.Mix);
            var proposed = fight.Slices.SelectMany((s, i) =>
            {
                Cancel.ThrowIfCancellationRequested();
                progress?.Invoke(new("screening", i, fight.Slices.Count));
                return Propose(template with { Enemy = s.Enemy, Area = s.Area });
            })
                .DistinctBy(PickKey).ToArray();
            if (_groups is null)
                finals.AddRange(DungeonFinalists(proposed, raw, picks => Score(_input, fight, picks)));
            else
            {
                List<Choice> Rank(IEnumerable<LoadoutPick> picks) => Score(_input, fight, picks);
                var trials = MasterShortlist(proposed, raw, Rank);
                return SharedFinals(Race(trials).ToList());
            }
        }

        // Apply the same full-length seeded runs as the production finalists.
        var results = new OptimizerCandidate?[finals.Count];
        progress?.Invoke(new("simulating", 0, finals.Count));
        Parallel.For(0, finals.Count, _parallel, i =>
        {
            var c = finals[i];
            var p = c.Pick;
            var input = c.Input;
            var gear = new CombatLoadout(p.Equipment, p.Stance, p.Spell, p.Prayers, input.Food, input.SlayerTask, input.SlayerTargets);
            results[i] = _pool.Replay(input.Enemy, input.Area, gear, p.Toolbelt, p.Imbuement, null, input.FinalKills, input.RecordHits, null, cancel: Cancel);
        });
        Cancel.ThrowIfCancellationRequested();
        var notes = new List<string>();
        if (train is null)
        {
            var best = results.OfType<OptimizerCandidate>().Where(c => c.Run.DungeonsPerHour > 0)
                .OrderBy(c => c.Run.DeathsPerHour > 0).ThenByDescending(c => c.Run.DungeonsPerHour).ToArray();
            if (best.Length == 0) notes.Add("No loadout could clear this dungeon.");
            else if (best[0].Run.DeathsPerHour > 0) notes.Add("Every loadout found dies during the dungeon simulation.");
            progress?.Invoke(new("simulating", finals.Count, finals.Count));
            return new(finals.Count + _pilots, Dungeon: new(best, screened, finals.Count + _pilots, notes) { Pilots = _pilots });
        }

        var targets = train.Targets.ToDictionary(t => t.Enemy.Id);
        var spots = new List<TrainingSpot>();
        foreach (var group in finals.Select((choice, i) => (choice, result: results[i])).GroupBy(x => x.choice.Input.Enemy.Id))
        {
            var ranked = group.Select(x => x.result).OfType<OptimizerCandidate>()
                .Where(c => train.Objective.Of(c.Run) > 0)
                .OrderBy(c => c.Run.DeathsPerHour > 0).ThenByDescending(c => train.Objective.Of(c.Run)).ToArray();
            if (ranked.Length > 0)
                spots.Add(new(targets[group.Key], ranked[0], ranked.ElementAtOrDefault(1),
                    train.Objective.Of(ranked[0].Run), group.First().choice.Score));
        }
        var top = spots.OrderBy(s => s.Best.Run.DeathsPerHour > 0).ThenByDescending(s => s.XpPerHour).Take(train.Top).ToArray();
        if (targets.Count == 0) notes.Add("No unlocked enemy to fight.");
        else if (top.Length == 0) notes.Add("No loadout could train the selected skills.");
        else if (top[0].Best.Run.DeathsPerHour > 0) notes.Add("Every spot found dies (a single hit can kill between auto-eats).");
        training?.Invoke(new("done", finals.Count, finals.Count, top));
        return new(finals.Count, Training: new(top, targets.Count, 0, screened, finals.Count, clock.Elapsed.TotalMilliseconds, notes));
    }

    private static string PickKey(LoadoutPick pick) => string.Join('|', pick.Stance, pick.Spell, pick.Imbuement,
        string.Join(',', pick.Prayers.Order()), string.Join(',', pick.Equipment.OrderBy(x => x.Key)),
        string.Join(',', pick.Toolbelt.OrderBy(x => x.Key)));
}
