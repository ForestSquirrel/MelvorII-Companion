// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public class TrainingJobTests
{
    private sealed record Status(int N);

    [Fact]
    public async Task Job_reports_progress_and_finishes()
    {
        var slot = new JobSlot<Status>();
        using var go = new ManualResetEventSlim();
        var job = slot.Start(new Status(0), (_, _, report) => { report(new Status(1)); go.Wait(5000); return new Status(2); });
        Assert.Same(job, slot.Get(job.Id));
        go.Set();
        await job.Task!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(job.Finished);
        Assert.Null(job.Error);
        Assert.Equal(2, job.Latest!.N);
    }

    [Fact]
    public async Task Cancel_stops_the_job_and_a_new_start_replaces_it()
    {
        var slot = new JobSlot<Status>();
        Status Loop(CancellationToken c) { while (true) { c.ThrowIfCancellationRequested(); Thread.Sleep(5); } }
        var first = slot.Start(new Status(0), (_, c, _) => Loop(c));
        var second = slot.Start(new Status(0), (_, c, _) => Loop(c));
        await first.Task!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Cancelled.", first.Error);
        Assert.Null(slot.Get(first.Id));
        Assert.False(slot.Cancel(first.Id));
        Assert.True(slot.Cancel(second.Id));
        await second.Task!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(second.Finished);
        Assert.Equal("Cancelled.", second.Error);
    }

    [Fact]
    public async Task Failure_is_reported()
    {
        var slot = new JobSlot<Status>();
        var job = slot.Start(new Status(0), (_, _, _) => throw new InvalidDataException("boom"));
        await job.Task!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("boom", job.Error);
    }
}

public class CombatTrainingTests
{
    private static Dictionary<string, int> Levels(int level) => TestEnv.Data.OfType("CombatLevel").ToDictionary(l => l.Id, _ => level);

    [GameDataFact]
    public void Slayer_masters_read_from_game_data()
    {
        var masters = new SlayerMasters(TestEnv.Data);
        Assert.Equal(10, masters.All.Count);
        Assert.Equal(0, masters.All.Single(m => m.Id == "MelvorBase:Kuren").RequiredSlayerLevel);
        Assert.Equal(15, masters.All.Single(m => m.Id == "MelvorBase:Kuren").BaseTaskLength);
        Assert.Equal(95, masters.All.Single(m => m.Id == "MelvorBase:Zaos").RequiredSlayerLevel);
        Assert.Contains(masters.MastersFor("MelvorBase:Golbin"), m => m.Id == "MelvorBase:Kuren");
        Assert.Contains(masters.MastersFor("MelvorBase:MagicCow"), m => m.Id == "MelvorBase:Kuren");
    }

    [GameDataFact]
    public void Objective_keeps_only_stances_that_train_the_skills()
    {
        var data = TestEnv.Data;
        IEnumerable<string> Allowed(params string[] skills) =>
            data.OfType("AttackStance").Where(s => new TrainingObjective(skills).Allows(data, s.Id)).Select(s => s.Id[(s.Id.IndexOf(':') + 1)..]).Order();
        Assert.Equal(["Block", "Defensive", "LongRange"], Allowed("MelvorBase:Defence"));
        Assert.Equal(["Slash"], Allowed("MelvorBase:Attack", "MelvorBase:Strength"));
        Assert.Equal(["Block", "Defensive", "LongRange"], Allowed(TrainingObjective.Slayer, "MelvorBase:Defence"));
        Assert.Equal(9, Allowed(TrainingObjective.Slayer).Count());
        Assert.Empty(Allowed("MelvorBase:Attack", "MelvorBase:Magic"));
    }

    private static OptimizerInput Template(GameObject enemy, GameObject? area) =>
        new(TestEnv.Data, Levels(60), new ModifierSet(), enemy, area,
            [new OptimizerSlot("MelvorBase:Weapon", "MelvorBase:Weapon", ["MelvorBase:IronSword", "MelvorBase:CopperSword", "MelvorBase:Iron2HSword"])],
            new Dictionary<string, string?>(), new Dictionary<string, string>(), null, null, null, []);

    [GameDataFact]
    public void Optimizer_reports_screening_then_simulating_progress()
    {
        var data = TestEnv.Data;
        var steps = new System.Collections.Concurrent.ConcurrentQueue<OptimizerProgress>();
        var r = CombatOptimizer.Find(Template(data.Get("Enemy", "MelvorBase:Hobgolbin")!, data.Get("CombatArea", "MelvorBase:GolbinForest")),
            progress: steps.Enqueue);
        Assert.NotEmpty(r.Best);
        var screening = steps.Where(p => p.Phase == "screening").ToList();
        var simulating = steps.Where(p => p.Phase == "simulating").ToList();
        Assert.Equal(0, screening[0].Done);
        Assert.Contains(screening, p => p.Done == p.Total && p.Total > 0);
        Assert.Contains(simulating, p => p.Done == r.Simulated && p.Total == r.Simulated);
        Assert.True(steps.ToList().FindLastIndex(p => p.Phase == "screening") < steps.ToList().FindIndex(p => p.Phase == "simulating"));
    }

    private static string FirstStance(string? weapon) => CombatFight.Stances(TestEnv.Data,
        new CombatLoadout(weapon is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["MelvorBase:Weapon"] = weapon }, null, null, [], null))[0];

    // The current loadout always gets a long run, even when the short runs leave it out of the best few.
    [GameDataFact]
    public void Current_loadout_is_always_run_long()
    {
        var data = TestEnv.Data;
        const string copper = "MelvorBase:CopperSword";
        var input = Template(data.Get("Enemy", "MelvorBase:Hobgolbin")!, data.Get("CombatArea", "MelvorBase:GolbinForest")) with
        {
            Start = new Dictionary<string, string> { ["MelvorBase:Weapon"] = copper },
            StartStance = FirstStance(copper),
            FinalTop = 1,
            FinalKills = 300,
        };
        var r = CombatOptimizer.Find(input);
        Assert.Equal(2, r.Best.Count); // the best short run and the current loadout
        Assert.Contains(r.Best, c => c.Equipment.GetValueOrDefault("MelvorBase:Weapon") == copper && c.Stance == input.StartStance);
        // Ranked on the long runs: at least FinalKills kills each.
        Assert.All(r.Best, c => Assert.True(c.Run.KillsPerHour * c.Run.Hours >= 299, $"{c.Run.KillsPerHour * c.Run.Hours} kills"));
    }

    [GameDataFact]
    public void Current_loadout_that_wins_is_named()
    {
        var data = TestEnv.Data;
        const string iron = "MelvorBase:IronSword";
        string stance = FirstStance(iron);
        var input = Template(data.Get("Enemy", "MelvorBase:Hobgolbin")!, data.Get("CombatArea", "MelvorBase:GolbinForest")) with
        {
            Slots = [new OptimizerSlot("MelvorBase:Weapon", "MelvorBase:Weapon", [iron])],
            Pinned = new Dictionary<string, string?> { ["MelvorBase:Weapon"] = iron },
            Stance = stance, Start = new Dictionary<string, string> { ["MelvorBase:Weapon"] = iron }, StartStance = stance, FinalKills = 300,
        };
        var r = CombatOptimizer.Find(input);
        Assert.Single(r.Best);
        Assert.Contains("Your current loadout is already the best one found.", r.Notes);
    }

    // A current stance the request excludes (style, stance, objective) doesn't make the current loadout a finalist.
    [GameDataFact]
    public void Current_loadout_outside_the_request_is_left_out()
    {
        var data = TestEnv.Data;
        const string iron = "MelvorBase:IronSword";
        var stances = CombatFight.Stances(data, new CombatLoadout(new Dictionary<string, string> { ["MelvorBase:Weapon"] = iron }, null, null, [], null));
        var input = Template(data.Get("Enemy", "MelvorBase:Hobgolbin")!, data.Get("CombatArea", "MelvorBase:GolbinForest")) with
        {
            Stance = stances[0], Start = new Dictionary<string, string> { ["MelvorBase:Weapon"] = iron }, StartStance = stances[1], FinalKills = 300,
        };
        var r = CombatOptimizer.Find(input);
        Assert.All(r.Best, c => Assert.Equal(stances[0], c.Stance));
    }

    [GameDataFact]
    public void Defence_training_picks_a_defence_stance_and_ranks_by_defence_xp()
    {
        var data = TestEnv.Data;
        var enemy = data.Get("Enemy", "MelvorBase:Hobgolbin")!;
        var obj = new TrainingObjective(["MelvorBase:Defence"]);
        var r = CombatOptimizer.Find(Template(enemy, data.Get("CombatArea", "MelvorBase:GolbinForest")) with { Objective = obj });
        Assert.NotEmpty(r.Best);
        Assert.All(r.Best, c => Assert.Equal("MelvorBase:Block", c.Stance));
        Assert.True(r.Best[0].Run.XpBySkill.GetValueOrDefault("MelvorBase:Defence") > 0);
        var nonDying = r.Best.Where(c => c.Run.DeathsPerHour == 0).Select(c => obj.Of(c.Run)).ToList();
        for (int i = 1; i < nonDying.Count; i++) Assert.True(nonDying[i] <= nonDying[i - 1] * 1.01);
        Assert.True(r.ScreenBest > 0);

        var screenOnly = CombatOptimizer.Find(Template(enemy, null) with { Objective = obj, Simulate = false });
        Assert.Empty(screenOnly.Best);
        Assert.True(screenOnly.ScreenBest > 0);
    }

    [GameDataFact]
    public void Slayer_training_only_uses_the_masters_enemies_and_reports_progress()
    {
        var data = TestEnv.Data;
        var masters = new SlayerMasters(data);
        var kuren = masters.All.Single(m => m.Id == "MelvorBase:Kuren");
        var targets = kuren.Areas.Select(a => data.Get("CombatArea", a)!)
            .SelectMany(a => a.Json.GetProperty("Enemies").EnumerateArray().Select(e => (Enemy: data.Get("Enemy", e.GetString()!)!, Area: a)))
            .Select(x => new TrainingTarget(x.Enemy, x.Area, [kuren.Id])).ToList();
        var obj = new TrainingObjective([TrainingObjective.Slayer]);
        var phases = new List<string>();
        var r = CombatTrainer.Run(new TrainingInput(Template(targets[0].Enemy, targets[0].Area), obj, targets, Simulate: 3, Top: 3),
            p => { lock (phases) phases.Add(p.Phase); });
        Assert.NotEmpty(r.Spots);
        Assert.True(r.Spots.Count <= 3);
        Assert.Contains("screening", phases);
        Assert.Contains("simulating", phases);
        Assert.Equal("done", phases[^1]);
        var ids = targets.Select(t => t.Enemy.Id).ToHashSet();
        foreach (var s in r.Spots)
        {
            Assert.Contains(s.Target.Enemy.Id, ids);
            Assert.True(s.Best.Run.XpBySkill.GetValueOrDefault(TrainingObjective.Slayer) > 0);
        }
        for (int i = 1; i < r.Spots.Count; i++)
            if (r.Spots[i].Best.Run.DeathsPerHour == 0) Assert.True(r.Spots[i].XpPerHour <= r.Spots[i - 1].XpPerHour);
    }

    [GameDataFact]
    public void Bound_is_lower_for_weak_enemies()
    {
        var data = TestEnv.Data;
        var obj = new TrainingObjective(["MelvorBase:Attack"]);
        var stances = data.OfType("AttackStance").Where(s => obj.Allows(data, s.Id)).Select(s => s.Id).ToList();
        double weak = CombatTrainer.Bound(data, obj, stances, new TrainingTarget(data.Get("Enemy", "MelvorBase:Golbin")!, null, []), 3);
        double strong = CombatTrainer.Bound(data, obj, stances, new TrainingTarget(data.Get("Enemy", "MelvorBase:Hobgolbin")!, null, []), 3);
        Assert.True(weak > 0 && weak < strong);
        Assert.True(double.IsPositiveInfinity(CombatTrainer.Bound(data, new TrainingObjective([TrainingObjective.Prayer]), stances,
            new TrainingTarget(data.Get("Enemy", "MelvorBase:Golbin")!, null, []), 3)));
    }

    [GameDataFact]
    public void Cancelled_search_throws()
    {
        var data = TestEnv.Data;
        var enemy = data.Get("Enemy", "MelvorBase:Golbin")!;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => CombatTrainer.Run(
            new TrainingInput(Template(enemy, null), new TrainingObjective(["MelvorBase:Attack"]), [new TrainingTarget(enemy, null, [])]), null, cts.Token));
    }

    [GameDataFact]
    public void Replaying_a_training_setup_reproduces_the_finder_and_uses_projected_levels()
    {
        var data = TestEnv.Data;
        var enemy = data.Get("Enemy", "MelvorBase:Hobgolbin")!;
        var target = new TrainingTarget(enemy, data.Get("CombatArea", "MelvorBase:GolbinForest"), []);
        var template = Template(enemy, target.Area) with { FinalKills = 300 };
        var input = new TrainingInput(template, new TrainingObjective(["MelvorBase:Defence"]), [target]);
        var first = Assert.Single(CombatTrainer.Run(input).Spots);
        var again = Assert.Single(CombatTrainer.Replay(input, [first]));
        Assert.Equal(first.XpPerHour, again.XpPerHour);
        Assert.Equal(first.Best.Run.KillsPerHour, again.Best.Run.KillsPerHour);
        var trained = WorldCombat.TrainingRow(data, again, "MelvorBase:Defence", [])!;
        Assert.True(again.Best.Run.DropsPerHour[UnitCosts.Gold] > 0);
        Assert.Equal(again.Best.Run.DropsPerHour[UnitCosts.Gold], trained.Earns![UnitCosts.Gold]);
        Assert.DoesNotContain(UnitCosts.Gold, trained.Gives.Keys);
        Assert.Equal(first.Best.Run.UsedPerHour, again.Best.Run.UsedPerHour);
        Assert.Equal(first.Best.Run.XpBySkill, again.Best.Run.XpBySkill);
        Assert.Equal(first.Best.AmmoPerHour, again.Best.AmmoPerHour);
        var higher = input with { Template = template with { Levels = Levels(80) } };
        var later = Assert.Single(CombatTrainer.Replay(higher, [first]));
        Assert.NotEqual(first.XpPerHour, later.XpPerHour);
        Assert.Equal(WorldCombat.TrainingKey(first), WorldCombat.TrainingKey(later));
        // The unrestricted search at 80 finds a slower, surviving sword. Compare
        // the replay to the same gear, then check the safety ranking separately.
        var fixedGear = higher.Template with
        {
            Pinned = first.Best.Equipment.ToDictionary(kv => kv.Key, kv => (string?)kv.Value),
            Stance = first.Best.Stance,
        };
        var exact = Assert.Single(CombatTrainer.Run(higher with { Template = fixedGear }).Spots);
        Assert.Equal(WorldCombat.TrainingKey(exact), WorldCombat.TrainingKey(later));
        Assert.Equal(exact.XpPerHour, later.XpPerHour);
        Assert.Equal(exact.Best.Run.DeathsPerHour, later.Best.Run.DeathsPerHour);
        var safer = Assert.Single(CombatTrainer.Run(higher).Spots);
        Assert.True(safer.Best.Run.DeathsPerHour < later.Best.Run.DeathsPerHour);
        Assert.True(safer.XpPerHour < later.XpPerHour);
        var ranked = CombatTrainer.Replay(higher, [first, safer]);
        Assert.Equal(WorldCombat.TrainingKey(safer), WorldCombat.TrainingKey(ranked[0]));
        Assert.Equal(safer.XpPerHour, ranked[0].XpPerHour);
        Assert.Empty(CombatTrainer.Replay(input with { Targets = [] }, [first]));
        Assert.Empty(CombatTrainer.Replay(input with { Objective = new TrainingObjective(["MelvorBase:Magic"]) }, [first]));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => CombatTrainer.Replay(input, [first], cts.Token));
    }

    [GameDataFact]
    public void Replaying_checks_owned_copies_pinned_slots_spells_and_prayers()
    {
        var template = Template(TestEnv.Data.Get("Enemy", "MelvorBase:Golbin")!, null);
        const string item = "Test:Ring";
        var rings = new[] { new OptimizerSlot("ring1", "ring", [item]), new OptimizerSlot("ring2", "ring", [item]) };
        var two = template with { Slots = rings, Copies = new Dictionary<string, long> { [item] = 2 } };
        var gear = new Dictionary<string, string> { ["ring1"] = item, ["ring2"] = item };
        var empty = new Dictionary<string, double>();
        var run = new RunSummary(0, 0, 0, empty, 0, 0, 0, 0, empty, empty, empty, 0, null);
        var setup = new OptimizerCandidate(gear, new Dictionary<string, string>(), [], null, "MelvorBase:Block", null, run, 0, 0);
        Assert.True(CombatTrainer.Eligible(two, setup));
        Assert.True(CombatTrainer.Eligible(two with { Style = "MelvorBase:Melee", Stance = setup.Stance }, setup));
        Assert.False(CombatTrainer.Eligible(two with { Style = "MelvorBase:Magic" }, setup));
        Assert.False(CombatTrainer.Eligible(two with { Stance = "MelvorBase:Stab" }, setup));
        Assert.False(CombatTrainer.Eligible(two with { Copies = new Dictionary<string, long> { [item] = 1 } }, setup));
        Assert.False(CombatTrainer.Eligible(two with { Pinned = new Dictionary<string, string?> { ["ring2"] = null } }, setup));
        Assert.False(CombatTrainer.Eligible(two, setup with { Spell = "Test:Spell" }));
        Assert.False(CombatTrainer.Eligible(two, setup with { Prayers = ["Test:Prayer"] }));
        Assert.False(CombatTrainer.Eligible(two, setup with { Imbuement = "Test:Imbuement" }));
        Assert.False(CombatTrainer.Eligible(two, setup with { Toolbelt = new Dictionary<string, string> { ["slot"] = item } }));
    }

    [GameDataFact]
    public void Repeated_supply_searches_match_independent_fights_as_spells_and_items_change()
    {
        var data = TestEnv.Data;
        var enemy = data.Get("Enemy", "MelvorBase:Hobgolbin")!;
        var target = new TrainingTarget(enemy, data.Get("CombatArea", "MelvorBase:GolbinForest"), []);
        const string fire = "MelvorBase:FireWand", air = "MelvorBase:AirWand", weapon = "MelvorBase:Weapon";
        var tpl = Template(enemy, target.Area) with
        {
            FinalKills = 300,
            Slots = [
                new(weapon, weapon, [air, fire, "MelvorBase:IronSword"]),
                new(CombatOptimizer.ImbuementKey, "imb", ["MelvorBase:BurnI", "MelvorBase:ScorchI"]),
            ],
            Spells = ["MelvorBase:AirStrike", "MelvorBase:FireStrike", "MelvorBase:AirBolt", "MelvorBase:FireBolt"],
        };
        var training = new TrainingInput(tpl, new TrainingObjective(["MelvorBase:Magic"]), [target]);
        var search = CombatTrainer.ForSupplies(training, target);
        var first = search.Best(null, default);
        Assert.NotNull(first);
        Assert.NotNull(first.Spell);
        var opts = new System.Text.Json.JsonSerializerOptions
        {
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };
        string Dump(OptimizerCandidate? c) => System.Text.Json.JsonSerializer.Serialize(c, opts);
        foreach (HashSet<string> missing in new HashSet<string>[]
        {
            ["MelvorBase:MindRune"], ["MelvorBase:ChaosRune"], ["MelvorBase:BodyRune"],
            ["MelvorBase:AirRune"], ["MelvorBase:FireRune"], [fire], [air], [fire, air],
            ["MelvorBase:ChaosRune", "MelvorBase:BodyRune"], [],
        })
        {
            var restricted = training with { Template = CombatOptimizer.Without(tpl, missing) };
            var expected = CombatTrainer.Best(restricted, target, default);
            var actual = search.Best(missing, default);
            Assert.Equal(Dump(expected), Dump(actual));
        }
        Assert.Throws<OperationCanceledException>(() => search.Best(null, new CancellationToken(true)));
        Assert.Same(first.Run, search.Best(null, default)!.Run);
    }

    [GameDataFact]
    public void Tracking_hit_thresholds_preserves_finalists_and_replayed_rates()
    {
        const string skill = "MelvorBase:Defence";
        var data = TestEnv.Data;
        var enemy = data.Get("Enemy", "MelvorBase:Hobgolbin")!;
        var target = new TrainingTarget(enemy, data.Get("CombatArea", "MelvorBase:GolbinForest"), []);
        var template = Template(enemy, target.Area) with { FinalKills = 300 };
        var input = new TrainingInput(template, new TrainingObjective([skill]), [target]);
        var first = Assert.Single(CombatTrainer.Run(input).Spots);
        Assert.Null(first.Best.Run.HitRates);
        var measuring = input with { Template = input.Template with { RecordHits = true } };
        var found = Assert.Single(CombatTrainer.Run(measuring).Spots);
        var replay = Assert.Single(CombatTrainer.Replay(measuring, [first]));
        var supplied = CombatTrainer.ForSupplies(measuring, target).Best(null, default)!;
        foreach (var spot in new[] { found, replay, found with { Best = supplied } })
        {
            Assert.Equal(WorldCombat.TrainingKey(first), WorldCombat.TrainingKey(spot));
            var run = spot.Best.Run;
            Assert.Equal(first.Best.Run.KillsPerHour, run.KillsPerHour);
            Assert.Equal(first.Best.Run.DeathsPerHour, run.DeathsPerHour);
            Assert.Equal(first.Best.Run.XpBySkill, run.XpBySkill);
            Assert.Equal(first.Best.Run.UsedPerHour, run.UsedPerHour);
            var row = WorldCombat.TrainingRow(data, spot, skill, [])!;
            var hits = Assert.IsType<CombatHitRates>(row.FightConfig!.HitRates);
            Assert.True(hits.AtLeast(1) > 0);
            Assert.Equal(found.Best.Run.HitRates!.AtLeast(1), hits.AtLeast(1));
            Assert.Equal(found.Best.Run.HitRates.AtLeast(10), hits.AtLeast(10));
        }
    }
}
