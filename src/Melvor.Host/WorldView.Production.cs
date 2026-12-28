// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>Pet odds given a fixed XP budget. Time and supply forecasts refer to earning this XP.</summary>
public sealed record WorldPetDto(double Chance, double AdditionalXp, double ScaleFactor, PlanLoadoutDto? Loadout);

/// <summary>Shown levels for a technique goal. Its production target and progress are absolute technique XP.</summary>
public sealed record WorldTechniqueDto(string Id, int Level, int TargetLevel, int Cap);

public sealed record WorldRankCreditDto(string TaskId, string Label, int Points);

/// <summary>A named activity, technique or item goal, including progress since its first save.</summary>
public sealed record WorldProductionDto(string Name, double Target, double Done, bool FromScratch,
    string? TrackingNote = null, bool Uncertain = false, string? Item = null, WorldSkillTaskDto? Guild = null, WorldPetDto? Pet = null,
    WorldPassiveXpDto? PassiveXp = null, WorldTechniqueDto? Technique = null, WorldSaleDto? Sale = null, string? RankId = null);

public sealed record WorldHuntStepDto(double FromXp, double ToXp, int FromLevel, int ToLevel, int Tracks, int Attempts,
    ObjectRefDto? Trap, long RequiredTraps, ObjectRefDto? Found, bool Training);

/// <summary>Totals for a stretch. Includes skilling inputs and products at their expected rates.</summary>
public sealed record WorldProductionStepDto(double Actions, bool Main, IReadOnlyList<PlanQuantityDto> Supplies,
    IReadOnlyList<PlanQuantityDto> Products, bool Conversion = false, ObjectRefDto? RolledItem = null, double? TaskProgress = null,
    IReadOnlyList<PlanQuantityDto>? TechniqueCredit = null, StudyKnowledge? Knowledge = null, double? ObservationChance = null,
    WorldHuntStepDto? Hunt = null, IReadOnlyList<PlanQuantityDto>? RequiredIngredients = null, string? GuildRank = null);

internal sealed partial class WorldView
{
    private void ValidateProduction(WorldPlanRequestDto req, bool item)
    {
        if (req.SecondTaskId is not null || req.SecondFight is not null || req.Then is { Count: > 0 })
            throw new InvalidOperationException("Use an ordered list to combine activities, techniques and items.");
        if (req.Mode == "technique")
        {
            int cap = string.IsNullOrWhiteSpace(req.Technique) ? 0 : TechniqueCap(req.Technique);
            if (req.Skill != "agility" || cap <= 0)
                throw new InvalidOperationException("Choose a known Agility technique.");
            if (req.TargetLevel is not >= 1 || req.TargetLevel > cap)
                throw new InvalidOperationException($"Choose a technique level between 1 and {cap}.");
            if (req.Item is not null || req.Quantity is not null || req.Count is not null || req.Rows is not null ||
                req.Enemy is not null || req.Kills is not null || req.TaskId is not null || req.Goals is not null || req.Hours is not null ||
                req.Measure is not null || req.Style is not null || req.Stance is not null || req.MinHit is not null)
                throw new InvalidOperationException("Choose a technique and its target level only.");
            return;
        }
        if (item)
        {
            if (string.IsNullOrWhiteSpace(req.Item) || lk.Data.Get("Item", req.Item) is null)
                throw new InvalidOperationException("Choose a known item.");
            if (req.Quantity is not >= 1) throw new InvalidOperationException("Enter a positive quantity.");
            return;
        }
        if (req.Skill is null || !Keys.Contains(req.Skill)) throw new InvalidOperationException("Choose a skilling activity.");
        if (req.Count is not >= 1) throw new InvalidOperationException("Enter a positive number of actions.");
        if (req.Rows is not { Count: > 0 } || req.Rows.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("Choose at least one action.");
    }

    private int TechniqueCap(string id) => lk.Data.Get("AgilityTechnique", id) is { } technique
        ? (int)ActionCtx.Num(technique.Json, "LevelCap") : 0;

    private static WorldProductionDto TechniqueProgress(WorldProductionDto info, WorldSnapshot w)
    {
        var t = info.Technique!;
        double xp = Value(w.Techniques, t.Id);
        return info with { Done = xp, Technique = t with { Level = MoreProgressReader.TechniqueLevel(xp, t.Cap) } };
    }

    private WorldProductionDto TechniqueInfo(WorldSnapshot w, WorldPlanRequestDto req)
    {
        string id = req.Technique!;
        int target = req.TargetLevel!.Value;
        return TechniqueProgress(new(lk.Ref("AgilityTechnique", id).Name, MoreProgressReader.TechniqueXpFor(target),
            0, req.FromScratch, Technique: new(id, 1, target, TechniqueCap(id))), w);
    }

    // A rerun after completion must not replace the plan already being followed.
    private WorldPlanResultDto? CompletedTechnique(WorldSnapshot w, WorldPlanRequestDto req)
    {
        var info = TechniqueInfo(w, req);
        if (info.Done < info.Target) return null;
        string skill = EntityOf("agility")!;
        return new("technique", "agility", Skills.Name(skill), Skills.Icon(skill), null, null, null,
            0, 0, 0, true, new("done", $"Already at {info.Name} level {info.Technique!.Level}", 0, ""),
            [], [], [], [], null, null, null, null, w.Time.ToString("o"), 0, 0, false, Production: info);
    }

    private static WorldGoal.Actions RequestedActions(WorldPlanRequestDto req) =>
        new(req.Count!.Value) { RowIds = req.Rows!.ToHashSet(StringComparer.Ordinal) };

    private static WorldProductionDto ActionInfo(string key, WorldGoal.Actions actions, IReadOnlyList<PlanRow> choices, bool scratch)
    {
        var names = choices.DistinctBy(r => r.RowId).Select(r => r.Name).ToList();
        if (names.Count != actions.RowIds!.Count)
            throw new InvalidOperationException($"One or more actions are missing from {Skills.Name(EntityOf(key)!)}. Choose again.");
        return new(string.Join(" / ", names), actions.Count, 0, scratch, ActionProgress.TrackingNote(key));
    }

    // From scratch sets the starting stock aside. Later saves may fund the rest of the
    // plan with newly gathered supplies. Equipped tools and currency stay available.
    internal static WorldSnapshot Available(WorldSnapshot world, IReadOnlyDictionary<string, Flow>? held)
    {
        if (held is null) return world;
        var bank = world.Bank.ToBuilder();
        foreach (var (item, q) in held)
        {
            if (!bank.TryGetValue(item, out var current)) continue;
            if (current.Value <= q.Value) bank.Remove(item);
            else bank[item] = new Flow(current.Value - q.Value);
        }
        return world with { Bank = bank.ToImmutable() };
    }

    private sealed record Source(string Key, WorldGoal Goal, IReadOnlyList<PlanRow> Rows, PlanRecipe? Recipe = null);
    private sealed record Route(Source Source, IUpgradeSource Upgrades, ProductionPolicy Policy, SearchOptions Options,
        SearchResult Search, IReadOnlyList<Alternative> Alternatives, string? Blocked);

    private WorldProductionDto ItemInfo(WorldSnapshot world, WorldPlanRequestDto req) =>
        new(ItemName(req.Item!), req.Quantity!.Value, req.FromScratch ? 0 : world.OwnedStock(req.Item!),
            req.FromScratch, Item: req.Item);

    private WorldPlanResultDto NoItemRun(WorldSnapshot world, WorldPlanRequestDto req, bool done, List<WorldAltDto> ways, string why)
    {
        var item = lk.Ref("Item", req.Item!);
        return new WorldPlanResultDto("item", null, item.Name, item.Icon, null, null, null, done ? 0 : null, done ? 0 : null,
            0, done, done ? new WorldNextDto("done", why, 0, "") : null, [], [], ways, [], done ? null : why, null,
            null, null, world.Time.ToString("o"), 0, 0, false, Production: ItemInfo(world, req));
    }

    // A stock target can reuse copies held for a later sale. Once sold,
    // those copies cannot also cover a subsequent sale or inventory goal.
    private Dictionary<string, double> LaterStock(WorldSnapshot w, WorldPlanRequestDto req, IEnumerable<WorldSequenceGoalDto> following)
    {
        var needed = new Dictionary<string, double>(StringComparer.Ordinal);
        var sold = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var goal in following)
        {
            if (goal.Mode == "note") break;
            if (goal.Item is not { } id || goal.Quantity is not { } count || goal.FromScratch || goal.Mode is not ("item" or "sell"))
                continue;
            double target = sold.GetValueOrDefault(id) + count;
            if (goal.Mode == "sell")
            {
                sold[id] = target;
                target += Math.Max(w.ReservedBank.GetValueOrDefault(id), req.Keep?.GetValueOrDefault(id) ?? 0);
                target += WorldSims.EquippedSupplies(lk.Data, w).Where(s => s.Item == id).Sum(s => (long)s.Quantity);
            }
            needed[id] = Math.Min(w.OwnedStock(id), Math.Max(target, needed.GetValueOrDefault(id)));
        }
        return needed;
    }

    private WorldProductionDto RankInfo(WorldSnapshot world, WorldPlanRequestDto req)
    {
        string entity = EntityOf(req.Skill!)!;
        var rank = MasteryGuild.OrderedRanks(lk.Data, entity).FirstOrDefault(r => r.Id == req.RankId);
        if (rank is null || !world.Guild.TryGetValue(entity, out var standing))
            throw new InvalidOperationException("Choose a Mastery Guild rank for the selected skill.");
        return new(rank.DisplayName ?? rank.Id, MasteryGuild.PointsForRank(lk.Data, rank.Id, standing.TotalPoints),
            standing.Points.Min, false, RankId: rank.Id);
    }

    private PlannedGoal Production(SaveFile save, WorldSnapshot world, WorldPlanRates rates, IUpgradeSource shop,
        WorldPlanRequestDto req, bool item, Action<JobStatusDto<WorldPlanResultDto>> report, CancellationToken cancel, SkillTask? task = null,
        IReadOnlyDictionary<string, Flow>? heldStock = null, IEnumerable<WorldSequenceGoalDto>? following = null)
    {
        var held = req.FromScratch ? heldStock ?? world.Bank : null;
        if (held is not null) rates.SetAside = new(world, Available(world, held));
        var sources = new List<Source>();
        var ways = new List<WorldAltDto>();
        WorldProductionDto info;
        if (req.Mode == "guildrank")
        {
            string keyId = req.Skill!;
            info = RankInfo(world, req);
            var rank = new GuildRankGoal(EntityOf(keyId)!, info.RankId!, (int)info.Target);
            sources.Add(new Source(keyId, rank, rank.Rows(rates, world, keyId)));
        }
        else if (task is not null && !item)
        {
            info = TaskInfo(task);
            var objective = task.Goal(world);
            if (objective is StudyGoal study)
                return new(StudyPlan(save, world, rates, req, task, study, cancel));
            if (objective is HuntingGoal hunt)
                return HuntPlan(save, world, rates, req, task, hunt, report, cancel);
            if (objective is RanchGoal ranch)
                return new(RanchPlan(save, world, rates, req, task, ranch, cancel));
            if (objective is PassiveTraining training)
                return new(PassivePlan(save, world, rates, req, task, training, cancel));
            var rows = objective.Rows(rates, world, task.Info.Key);
            if (rows.Count == 0) return new(NoTaskRun(world, task, false, "No activity for this skill can currently earn credit."));
            sources.Add(new Source(task.Info.Key, objective, rows));
        }
        else if (item)
        {
            info = task is null ? ItemInfo(world, req) : TaskInfo(task);
            var product = task?.Info.PassiveItem is not null ? (ProductGoal)task.Goal(world)
                : new ProductGoal(req.Item!, info.Target, info.FromScratch) { Equip = task?.Equipment?.Target };
            if (rates.Lists.Banned.Contains(product.Item))
            {
                string why = $"{lk.Ref("Item", product.Item).Name} is excluded. Remove it from the item list to plan this goal.";
                return new(task is null ? NoItemRun(world, req, false, ways, why) : NoTaskRun(world, task, false, why));
            }
            if (product.Equip is { } equip && equip.Ready(world))
                return new(ReadyToEquip(save, world, rates, req, task!, product, equip, cancel));
            string? source = rates.Sources?.GetValueOrDefault(product.Item);
            if (SavedSupplies.IsSource(source))
                sources.Add(new Source(ProductGoal.Inventory, product with { Recipe = source }, []));
            bool outside = rates.GetOutside(product.Item) || SavedSupplies.IsSource(source);
            List<string> keys = outside ? [] : Keys;
            if (!outside && req.CombatSuppliers && planner.CombatDropItems.Contains(product.Item))
                keys.Add(WorldCombat.DropPrefix + product.Item);
            foreach (var k in keys)
            {
                cancel.ThrowIfCancellationRequested();
                var rows = product.Rows(rates, world, k);
                if (rows.Count == 0) continue;
                // A gear change can unlock the only source (e.g. the Mage Tower).
                // Give those rows the same first-move search as a named activity.
                int level = ExperienceTable.SkillLevel(world.Xp.GetValueOrDefault(rates.SkillEntity(k)!).Value);
                if (rows.Any(r => r.Unlocked || r.LevelRequired <= level && r.Requirement is not null))
                    sources.Add(new Source(k, product, rows));
                else
                {
                    var first = rows.MinBy(r => r.LevelRequired)!;
                    ways.Add(new WorldAltDto("row", first.RowId, SourceLabel(k, first.Name), null, null, null,
                        Locked(first)));
                }
            }
            foreach (var r in rates.SelectedRecipes(product.Item, world))
                if (r.Available) sources.Add(new Source(ProductGoal.Inventory, product with { Recipe = r.Key }, [], r));
                else ways.Add(new WorldAltDto("row", r.Key, r.Name, null, null, null, r.Why));
            if (sources.Count == 0)
            {
                string why = rates.Sources?.ContainsKey(product.Item) == true
                    ? ways.FirstOrDefault()?.Reason ?? $"The chosen source cannot supply {ItemName(product.Item)}. Check the source, item lists and combat settings."
                    : ExcludedSupplies(rates, world, product, keys) ?? NoSource(product.Item, req.CombatSuppliers, world, ways);
                return new(task is null ? NoItemRun(world, req, false, ways, why)
                    : NoTaskRun(world, task, false, why) with { BestWays = ways });
            }
        }
        else if (req.Technique is { } technique)
        {
            info = TechniqueInfo(world, req);
            var objective = new WorldGoal.Technique(technique, info.Target);
            sources.Add(new Source("agility", objective, objective.Rows(rates, world, "agility")));
        }
        else
        {
            string k = req.Skill!;
            var actions = RequestedActions(req);
            var rows = actions.Rows(rates, world, k);
            // An excluded activity is still a valid selection. Keep the requested
            // names and let the other selected rows contribute to the count.
            var choices = rates.Lists.Banned.Count == 0 && !(k == "hunting" && rates.CompareTraps)
                ? rows : actions.Rows(rates.SavedRates, world, k);
            info = ActionInfo(k, actions, choices, req.FromScratch);
            sources.Add(new Source(k, actions, rows));
        }

        // Resolve current equipment and available calculator rows before setting aside
        // supplies. Each competing source starts from exactly the same inventory.
        world = rates.SetAside?.Supplies ?? world;
        var opts = Options(rates, req, TimeSpan.FromSeconds(3));
        opts = opts with
        {
            // A time-only detour to a permanent chest key can itself need
            // the very half-key being sought. Keep all item costs visible.
            StockedUpgradesOnly = true,
            Loop = opts.Loop with { WholeActions = true },
            Odds = !req.FreeInputs || item && req.CombatSuppliers ? new SimOdds(lk.Data) : null,
            Fork = new ForkOptions { Cancellation = cancel },
        };
        var routes = new List<Route>();
        foreach (var source in sources)
        {
            cancel.ThrowIfCancellationRequested();
            report(new("", "searching", routes.Count, sources.Count, (double)routes.Count / sources.Count, 0, false, null, null));
            routes.Add(TrySource(source, world, rates, shop, opts, cancel));
        }
        var later = item && following is not null ? LaterStock(world, req, following) : null;
        // Two different stacks can cover an order even when neither
        // could pay for the whole thing. Keep the individual alternatives.
        if (item && !req.FreeInputs && sources.Count(t => t.Recipe is not null) > 1)
        {
            var combined = (ProductGoal)sources.First(t => t.Recipe is not null).Goal with
                { Recipe = ProductGoal.CombinedRecipes, LaterStock = later };
            var candidate = TrySource(new(ProductGoal.Inventory, combined, []), world, rates, shop, opts, cancel);
            if (candidate.Search.BestScore == 0 &&
                candidate.Search.Timeline.Events.Select(e => e.Event).OfType<Converted>().Select(c => c.Id).Distinct().Skip(1).Any())
                routes.Add(candidate);
        }
        report(new("", "alternatives", 2, 3, 2 / 3.0, 0, false, null, null));
        bool compareCosts = routes.Count(r => r.Search.BestScore == 0) > 1;
        var winner = routes.OrderBy(r => r.Search.BestScore).ThenByDescending(r => r.Search.Tree?.ReachedChance ?? 0)
            .ThenBy(r => later is not null && r.Search.BestScore == 0
                ? later.Sum(p => Math.Max(0, p.Value - r.Search.Timeline.End.OwnedStock(p.Key)) / Math.Max(1, p.Value)) : 0)
            .ThenBy(r => compareCosts && r.Search.BestScore == 0
                ? RecipeCost.Total(r.Search.Timeline, opts.Loop.ReplacementHours, opts.Loop.IsFree) : default)
            .ThenBy(r => r.Search.Timeline.Stretches.Count).First();
        var key = winner.Source.Key;
        var goal = winner.Source.Goal;
        var (s, selected) = SupplyBatches.Compare(winner.Search, world, rates, winner.Upgrades, key, goal, winner.Policy, winner.Options);
        double best = s.BestScore;
        bool reached = double.IsFinite(best);
        foreach (var route in routes)
        {
            WorldAltDto WithSource(WorldAltDto option)
            {
                if (option.Hours is null || route.Source.Goal is not ProductGoal product) return option;
                var row = route.Source.Rows.FirstOrDefault(r => r.RowId == option.Id);
                string? source = row?.EnemyId is { } enemy ? WorldSources.Enemy(enemy)
                    : row is not null ? WorldSources.Row(route.Source.Key, row.RowId)
                    : product.Recipe == ProductGoal.CombinedRecipes ? null : product.Recipe;
                return option with { SourceKey = source };
            }
            if (item) ways.Add(WithSource(SourceTime(route, best)));
            foreach (var alt in Alts(route.Alternatives, best, "row"))
                ways.Add(item ? WithSource(alt with { Name = SourceLabel(route.Source.Key, alt.Name) }) : alt);
        }
        ways = [.. ways.OrderBy(a => a.Hours ?? double.MaxValue).DistinctBy(a => (a.Id, a.Name))];
        var timeline = s.Timeline;
        bool incomplete = s.Tree is { LootIncomplete: true };
        var name = task?.Info.PassiveItem is not null ? task.Info.Skill : item ? lk.Ref("Item", req.Item!) : null;
        double baseline = routes.Min(r => r.Search.BaselineScore);
        string? blocked = !reached && item && routes.Count > 1 ? NoSource(req.Item!, req.CombatSuppliers) : winner.Blocked;
        cancel.ThrowIfCancellationRequested();
        var path = new GoalPath(world, rates, winner.Upgrades, key, goal, null, winner.Policy, selected, s, held);
        var steps = incomplete ? [] : Stretches(timeline, key, production: goal);
        if (reached && task?.Equipment is { Target: var target })
            steps.Add(EquipmentStep(target, timeline.End, timeline.Hours));
        string mode = goal is GuildRankGoal ? "guildrank" : task is not null ? "skilltask" : item ? "item" : info.Technique is not null ? "technique" : "actions";
        var result = new WorldPlanResultDto(mode, key, name?.Name ?? Skills.Name(EntityOf(key)!),
            item ? name!.Icon : Skills.Icon(EntityOf(key)!), null, null, null, double.IsFinite(baseline) ? baseline : null,
            reached ? best : null, reached && double.IsFinite(baseline) ? Math.Max(0, baseline - best) : 0, reached,
            reached ? NextOf(timeline, key, production: goal) : null, steps, incomplete ? [] : Why(s.Choices),
            ways, Alts(winner.Alternatives, best, "buy", s.Choices), blocked,
            reached && s.Tree is { LootSamples: > 1 } ? Confidence(s.Tree, opts.Luck, best) : null,
            null, null, world.Time.ToString("o"), 0, routes.Sum(r => r.Search.Evaluated) + s.Evaluated - winner.Search.Evaluated, false, Production: info, LootForecast: LootOutlook(s),
            Shopping: incomplete ? null : Shopping(timeline, rates), Passive: incomplete ? null : Passive(timeline, rates),
            Gold: incomplete ? null : rates.Gold(timeline)) { Batching = s.Batching, Ledger = incomplete ? null : Ledger(timeline, held) };
        if (!reached && !incomplete && goal is ProductGoal productGoal &&
            opts.Loop.Passive?.RepairShortfall(world, s.Best.End, productGoal.Item)?.StockTargets is { } targets)
            result = req.FromScratch
                ? result with { OutOfReach = $"{blocked} Turn off Start from scratch to use bank stock for repairs." }
                : result with { StockTargets = planner.Quantities(targets) };
        return new(result, path);
    }

    private PlannedGoal HuntPlan(SaveFile save, WorldSnapshot world, WorldPlanRates rates, WorldPlanRequestDto req,
        SkillTask task, HuntingGoal goal, Action<JobStatusDto<WorldPlanResultDto>> report, CancellationToken cancel)
    {
        // A named species has a long tail and a single inexpensive wait.
        // Longer routes include repeated hunts and whole supply chains.
        double remaining = goal.Target.Left(world);
        int samples = goal.Target.Measure switch
        {
            GuildMeasure.NamedSpecies => 1024,
            GuildMeasure.JournalLevels => remaining <= 8 ? 256 : 128,
            _ => remaining <= 8 ? 512 : 256,
        };
        var opts = Options(rates, req, TimeSpan.FromSeconds(3)) with
        {
            Odds = req.FreeInputs ? null : new SimOdds(lk.Data),
            Fork = new ForkOptions { Cancellation = cancel, HuntingSamples = samples },
        };
        var routes = HuntingForecast.Solve(world, rates, goal, opts, (done, total) =>
            report(new("", "hunting", done, total, (double)done / total, 0, false, null, null)));
        cancel.ThrowIfCancellationRequested();
        var run = routes.Example;
        var forecast = routes.Incomplete ? new WorldLootForecastDto(0, null, false, null)
            : new WorldLootForecastDto(samples, routes.ReachedChance, false, run.LootDeathChance());
        if (!routes.Reached)
        {
            string why = routes.Incomplete ? LootLimit : routes.ReachedChance > 0
                ? $"Only {routes.ReachedChance:P1} of the sampled routes finished with these supplies."
                : (run.Events.LastOrDefault()?.Event as Stuck)?.Why ?? "No available hunt advances the journal.";
            return new(NoTaskRun(world, task, false, why) with { Rollouts = routes.Incomplete ? routes.ExampleIndex + 1 : samples, LootForecast = forecast });
        }
        var confidence = new WorldConfidenceDto(opts.Luck.ToString(), LuckLabel(opts.Luck), routes.Hours,
            routes.HoursAt(.5), [.. new[] { 1.0, 1.1, 1.25, 1.5 }
                .Select(f => new WorldChanceDto(routes.Hours * f, routes.ChanceBy(routes.Hours * f)))], true);
        var result = NoTaskRun(world, task, true, "") with
        {
            BaselineHours = null, BestHours = routes.Hours, Confidence = confidence,
            Next = NextOf(run, task.Info.Key, production: goal), Stretches = Stretches(run, task.Info.Key, production: goal),
            Rollouts = samples, LootForecast = forecast, Shopping = Shopping(run, rates), Passive = Passive(run, rates), Gold = rates.Gold(run),
            Ledger = Ledger(run),
        };
        return new(result, StartHunt: () => Follow(save, world, rates, new AnyUpgrades(), task.Info.Key, goal, null,
            new ProductionPolicy(), opts, [], cancel, forecast: routes, production: TaskInfo(task)));
    }

    private WorldPlanResultDto StudyPlan(SaveFile save, WorldSnapshot world, WorldPlanRates rates, WorldPlanRequestDto req,
        SkillTask task, StudyGoal goal, CancellationToken cancel)
    {
        var opts = Options(rates, req, TimeSpan.FromSeconds(3));
        var (run, wait) = goal.Forecast(world, opts.Luck, cancel);
        if (!run.Reached)
            return NoTaskRun(world, task, false, (run.Events.LastOrDefault()?.Event as Stuck)?.Why ?? "No study route available.");
        var confidence = wait is null ? null : new WorldConfidenceDto(opts.Luck.ToString(), LuckLabel(opts.Luck), run.Hours,
            wait.Hours(wait.StudiesAt(0.5)), [.. new[] { 1.0, 1.1, 1.25, 1.5 }
                .Select(f => new WorldChanceDto(run.Hours * f, wait.ChanceBy(run.Hours * f)))], true);
        bool tracking = Follow(save, world, rates, new AnyUpgrades(), task.Info.Key, goal, null,
            new ProductionPolicy(), opts, [], cancel, production: TaskInfo(task), initialRun: run);
        return NoTaskRun(world, task, true, "") with
        {
            BaselineHours = null, BestHours = run.Hours, Tracking = tracking, Confidence = confidence,
            Next = NextOf(run, task.Info.Key, production: goal),
            Stretches = Stretches(run, task.Info.Key, production: goal), Ledger = Ledger(run),
        };
    }

    private static WorldStretchDto EquipmentStep(GuildEquipment target, WorldSnapshot w, double at) =>
        new(at, at, "equip", target.Item, target.Instruction(w), 0, 0, 0, true);

    private WorldPlanResultDto ReadyToEquip(SaveFile save, WorldSnapshot world, WorldPlanRates rates, WorldPlanRequestDto req,
        SkillTask task, ProductGoal goal, GuildEquipment target, CancellationToken cancel)
    {
        var opts = Options(rates, req, TimeSpan.FromSeconds(3));
        bool following = Follow(save, world, rates, new AnyUpgrades(), ProductGoal.Inventory, goal, null,
            new ProductionPolicy(opts.Loop.IsFree, goal), opts, [], cancel, production: TaskInfo(task));
        return NoTaskRun(world, task, true, "") with
        {
            Skill = ProductGoal.Inventory, SkillName = target.Name, SkillIcon = task.Info.EquipItem!.Icon,
            Next = new WorldNextDto("equip", target.Label, 0, "Following checks the next save for the equip action."),
            Stretches = [EquipmentStep(target, world, 0)], Tracking = following,
        };
    }

    private Route TrySource(Source source, WorldSnapshot w, WorldPlanRates rates, IUpgradeSource shop,
        SearchOptions opts, CancellationToken cancel)
    {
        var (key, goal, rows, recipe) = source;
        bool saved = goal is ProductGoal p && SavedSupplies.IsSource(p.Recipe);
        bool inventory = key == ProductGoal.Inventory;
        if (inventory || WorldCombat.DropOf(key) is not null) shop = new AnyUpgrades();
        if (inventory) opts = opts with { MaxDepth = 0 };
        if (saved)
        {
            // Search and replay need only the timeline at the chosen luck.
            // Combat gear searches and their mutable caches stay serial.
            int workers = opts.Loop.CombatSuppliers ? 1 : Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
            opts = opts with { Fork = opts.Fork with { StopOnLootLimit = true, SupplyExample = opts.Luck, SupplyWorkers = workers } };
        }
        if (key == WorldSims.Thieving && goal is ProductGoal && opts.Odds is null)
            opts = opts with { Odds = new SimOdds(lk.Data) };
        bool compareGear = rates.SearchLoot && WorldCombat.DropOf(key) is not null;
        if (compareGear) opts = opts with { TopRows = Math.Max(opts.TopRows, rows.Count) };
        // Rank choices depend on every remaining task. Re-evaluate the
        // marginal cost per point instead of forcing an opening activity.
        // Sampling supply drops alone cannot give a finish probability
        // for the rank. Use expected rates throughout this goal.
        if (goal is GuildRankGoal) opts = opts with { MaxDepth = 0, Odds = null };
        var policy = new ProductionPolicy(opts.Loop.IsFree, goal as ProductGoal, goal.Work, goal as WorldGoal.Technique,
            goal as GuildRankGoal, opts.Loop.GuildProgress);
        var s = HorizonSearch.Solve(w, rates, shop, key, goal, policy, opts);
        cancel.ThrowIfCancellationRequested();
        var alts = inventory || goal is GuildRankGoal ? [] : HorizonSearch.Alternatives(w, rates, shop, key, goal, policy, opts, compareGear ? rows.Count : 12);
        (s, alts) = HorizonSearch.CompareLoot(s, alts, w, rates, shop, key, goal, policy, opts);
        if (compareGear) alts = WithGear(alts, rows);
        string? blocked = double.IsFinite(s.BestScore) ? null
            : goal is GuildRankGoal rank ? $"Projected {rank.Points(s.Timeline.End)}/{rank.Target} Guild points. No further supported tasks can be planned with this setup. Check supplies, unlocks and remaining tasks in the Guild."
            : s.Tree is { LootIncomplete: true } ? LootLimit
            : s.Tree is { ReachedChance: > 0 } partial ? $"Only {partial.ReachedChance:P1} of routes finish with these supplies."
            : saved ? opts.Loop.Passive!.Shortfall(((ProductGoal)goal).Item, s.Best.End)
            : recipe is not null ? MissingRecipe(recipe, s.Best.End, rates, opts.Loop.IsFree)
            : rows.Count == 0 ? "Every selected action uses or produces an excluded item. Check the item lists."
            : rows.All(r => !r.Unlocked) ? Locked(rows.MinBy(r => r.LevelRequired)!)
            : goal.Work is { } work && !rows.Any(r => r.Unlocked && work.Rate(r) > 0) ?
                $"The available activities earn no {work.Measure switch { GuildMeasure.Preserved => "preservation", GuildMeasure.Instant => "instant cut", GuildMeasure.Skipped => "step skip", _ => "task" }} credit with this setup."
            : Missing(rows, s.Best, rates, opts.Loop.IsFree, actions: goal as WorldGoal.Actions, passive: opts.Loop.Passive);
        return new Route(source, shop, policy, opts, s, alts, blocked);
    }

    private static string Locked(PlanRow row) => row.Requirement is { } req
        ? $"{row.Name} requires {req}." : $"{row.Name} is locked. Check level {row.LevelRequired} and requirements.";

    private string PassiveShortfall(string item, IWorldRates rates) =>
        SavedSupplies.Shortfall(rates.Sources?.GetValueOrDefault(item), ItemName(item));

    private string? PlotHint(IReadOnlyList<string> items, WorldSnapshot w, IWorldRates rates)
    {
        string? blocked = null;
        foreach (var item in items)
        {
            if (rates.Sources?.ContainsKey(item) == true) continue;
            foreach (var source in lk.Index.SourcesOf(item))
            {
                if (source.SourceType != "FarmingRecipe" || lk.Data.Get("FarmingRecipe", source.SourceId) is not { } recipe ||
                    Farming.IsFlower(recipe)) continue;
                var plots = new List<WorldItemSourceDto>();
                PlotSources(plots, w, recipe);
                if (plots.FirstOrDefault(p => p.Key == SavedSupplies.ChosenPlots) is not { } option) continue;
                if (option.Available)
                    return $"For {ItemName(item)}, open Item sources, select Choose plots and assign a plot. Turn on Gather missing planting supplies if needed.";
                blocked ??= $"To grow {ItemName(item)}, check Farming. {option.Reason}";
            }
        }
        return blocked;
    }

    private string Missing(IReadOnlyList<PlanRow> rows, WorldRun run, IWorldRates rates,
        Func<string, bool>? free, bool whole = true, WorldGoal.Actions? actions = null, SavedSupplies? passive = null,
        bool suggestCombat = false)
    {
        var blockers = (run.Events.LastOrDefault()?.Event as Stuck)?.UnavailableIngredients;
        var inputs = blockers ?? rows.Where(r => r.Unlocked).SelectMany(r => r.Costs.Where(kv =>
                free?.Invoke(kv.Key) != true && !EventLoop.HasInput(run.End, r, kv.Key, kv.Value, whole)).Select(kv => kv.Key)
                .Append(EventLoop.MissingMeal(r, run.End, free))
                .Append(EventLoop.MissingPrayer(r, run.End, free) ? PrayerRules.Points : null)).OfType<string>()
            .Distinct().Take(4).ToList();
        if (inputs.Count == 0) return run.Events.Select(e => e.Event).OfType<Stuck>().LastOrDefault()?.Why
            ?? "The plan could not supply enough materials.";
        if (inputs.FirstOrDefault(id => SavedSupplies.IsSource(rates.Sources?.GetValueOrDefault(id))) is { } saved)
            return passive?.Shortfall(saved, run.End, explainPlanting: blockers is not null) ?? PassiveShortfall(saved, rates);

        // Full-batch pricing can reject a route before the first purchase, even
        // when the wallet covers many uses. Quote the cheapest remaining order
        // at the displayed rates, in whole purchases after using bank stock.
        double Order(string id, double perPurchase)
        {
            if (actions is null || perPurchase <= 0) return 0;
            double left = actions.Count - run.Stretches.Sum(s => s.TaskProgress ??
                (s.RowId is { } row && actions.RowIds?.Contains(row) == true ? s.Actions : 0));
            double need = double.PositiveInfinity;
            foreach (var row in rows.Where(r => r.Unlocked && r.ActionsPerHour > 0))
            {
                double rate = actions.Work?.Rate(row) ?? row.ActionsPerHour;
                if (rate <= 0) continue;
                double hours = Math.Ceiling(left / rate * row.ActionsPerHour - 1e-9) / row.ActionsPerHour;
                need = Math.Min(need, row.InputBill(id, hours));
            }
            return double.IsFinite(need) ? Math.Ceiling((need - run.End.Stock(id)) / perPurchase - 1e-10) : 0;
        }

        string Explain(string id)
        {
            string name = ItemName(id);
            if (rows.Count == 1 && rows[0].Replay?.FirstAttack?.GetValueOrDefault(id) is > 0 and var minimum &&
                run.End.Stock(id) + 1e-9 < minimum)
                name += $" ({minimum:N0} needed for the first attack, {Math.Floor(run.End.Stock(id) + 1e-9):N0} available)";
            foreach (var shop in rates.SelectedRecipes(id, run.End).Where(r => r.Available && r.Kind == PlanRecipe.Shop && r.MaxUses is not <= 0))
            {
                double order = Order(id, shop.Gives.GetValueOrDefault(id));
                foreach (var (currency, cost) in shop.Currencies)
                {
                    if (cost <= 0) continue;
                    double balance = Value(run.End.Currencies, currency);
                    string unit = lk.Ref("Currency", currency).Name;
                    if (order > 1 && cost * order > balance)
                        return $"{name} (about {order:N0} purchases at {cost:N0} {unit} each, {balance:N0} left, enough for {Math.Floor(balance / cost):N0})";
                    if (cost > balance) return $"{name} (one purchase needs {cost:N0} {unit}, {balance:N0} left)";
                }
            }
            return name;
        }

        var message = blockers is null
            ? $"This route runs short of materials. Check {string.Join(", ", inputs.Select(Explain))}."
            : blockers.Count == 1 ? $"This route cannot supply {Explain(blockers[0])}."
            : $"The available recipes need ingredients this route cannot supply, including {string.Join(", ", blockers.Take(5).Select(Explain))}.";
        if (blockers is not null && PlotHint(blockers, run.End, rates) is { } hint)
            message += " " + hint;
        if (suggestCombat && inputs.Any(id => rates.Sources?.ContainsKey(id) != true && planner.CombatDropItems.Contains(id)))
            message += " Turn on Fight for supplies to include combat drops.";
        return message;
    }

    private string MissingRecipe(PlanRecipe recipe, WorldSnapshot w, IWorldRates rates, Func<string, bool>? free)
    {
        foreach (var (id, price) in recipe.Currencies)
            if (Value(w.Currencies, id) + 1e-9 < price)
                return $"{recipe.Name} needs {price:N0} {lk.NameOf("Currency", id)} per use. You have {Value(w.Currencies, id):N0} left.";
        var shortfalls = recipe.Costs.Where(kv => free?.Invoke(kv.Key) != true && w.Stock(kv.Key) + 1e-9 < kv.Value)
            .Take(4).Select(kv => Explain(kv.Key)).ToList();
        return shortfalls.Count > 0 ? $"This step still needs {string.Join(", ", shortfalls)}."
            : "Check required items, currency and purchase limits.";

        string Explain(string id)
        {
            string name = ItemName(id);
            var sources = lk.Index.SourcesOf(id).ToList();
            if (sources.Count > 0 && sources.All(e => e.SourceType == "Dungeon"))
                return $"{name} (dungeon reward from {lk.NameOf("Dungeon", sources[0].SourceId)}, dungeon runs are not planned yet)";
            if (sources.Any(e => e.SourceType == "ThievingRecipe"))
            {
                var thieves = new ProductGoal(id, 1).Rows(rates, w, WorldSims.Thieving);
                if (thieves.All(r => !r.Unlocked) && thieves.MinBy(r => r.LevelRequired) is { } first)
                    return $"{name} ({first.Name} needs {first.Requirement ?? $"Thieving {first.LevelRequired}"})";
            }
            return name;
        }
    }

    // Only scan unfiltered sources if nothing remains. An exclusion is
    // actionable even when there is a separate combat or level requirement.
    private string? ExcludedSupplies(WorldPlanRates rates, WorldSnapshot w, ProductGoal goal, IEnumerable<string> keys)
    {
        if (rates.Lists.Banned.Count == 0) return null;
        var excluded = keys.SelectMany(k => goal.Rows(rates.SavedRates, w, k))
            .Where(r => r.Unlocked).SelectMany(r => r.Costs.Keys.Append(r.Meal?.Item))
            .Concat(rates.SavedRates.Recipes(goal.Item, w).Where(r => r.Available).SelectMany(r => r.Costs.Keys))
            .OfType<string>().Where(rates.Lists.Banned.Contains).Distinct().Take(4).Select(ItemName).ToList();
        return excluded.Count == 0 ? null
            : $"No selected source supplies enough {ItemName(goal.Item)}. Check the excluded items ({string.Join(", ", excluded)}).";
    }

    private string NoSource(string item, bool combat, WorldSnapshot? world = null, List<WorldAltDto>? ways = null)
    {
        if (!combat && planner.CombatDropItems.Contains(item)) return "No selected source supplies enough. Include combat or try Combat drops.";
        if (world is not null && ways is not null)
        {
            // Only explain access here when the source search found no playable rows.
            if (combat)
            {
                var state = world.State(lk.Data);
                foreach (var id in lk.Index.SourcesOf(item).Where(e => e.SourceType == "Enemy").Select(e => e.SourceId).Distinct())
                {
                    var areas = lk.Locations.LootAreasOf(id);
                    if (areas.Count == 0) continue;
                    string name = lk.NameOf("Enemy", id);
                    string reason = areas.Any(a => QuestPlanner.ObjectDoable(a, state))
                        ? $"No {ItemName(item)} from {name} with the current combat setup. Check your gear and attack style."
                        : lk.Skills.DescribeRequirements(areas[0]) is { } need
                            ? $"{name} in {areas[0].DisplayName} requires {need}." : $"No accessible area for {name}.";
                    ways.Add(new WorldAltDto("row", WorldCombat.EnemyPrefix + id, name + " · Combat", null, null, null, reason));
                }
            }
            var reasons = ways.Select(w => w.Reason).OfType<string>().Distinct().Take(2).ToList();
            if (reasons.Count > 0) return string.Join(" ", reasons);
        }
        return "No available activity, purchase, container or upgrade supplies enough. Check Item sources for saved plots and pastures.";
    }

    private static string SourceLabel(string key, string name) =>
        $"{name} · {(WorldCombat.DropOf(key) is not null ? "Combat" : Skills.Name(EntityOf(key)!))}";

    private WorldAltDto SourceTime(Route route, double best)
    {
        var (key, _, rows, recipe) = route.Source;
        if (route.Source.Goal is ProductGoal { Recipe: ProductGoal.CombinedRecipes })
            return new WorldAltDto("row", ProductGoal.CombinedRecipes, "Combine banked supplies", 0, 0, null, null);
        if (route.Source.Goal is ProductGoal p && SavedSupplies.IsSource(p.Recipe))
        {
            double hours = route.Search.BestScore;
            string passiveLabel = p.Recipe switch
            {
                SavedSupplies.ChosenPlots => "Chosen plots · Farming",
                SavedSupplies.Plots => "Saved plots · Farming",
                _ => "Saved pastures · Ranching",
            };
            return new WorldAltDto("row", p.Recipe!, passiveLabel,
                double.IsFinite(hours) ? hours : null, double.IsFinite(hours) ? hours - best : null, null, route.Blocked);
        }
        var step = route.Search.Timeline.Stretches.FirstOrDefault(x => x.Skill == key && x.Running
            && route.Source.Goal is ProductGoal p && (x.RolledItem == p.Item || x.Gives.GetValueOrDefault(p.Item) > 0));
        string activity = step?.Name ?? rows.FirstOrDefault()?.Name ?? "";
        if (step?.FightLoadout is { } config && planner.FightLoadout(config) is { } gear)
            activity += " · " + FightSetup(gear);
        string label = recipe?.Name ?? SourceLabel(key, activity);
        double h = route.Search.BestScore;
        return new WorldAltDto("row", recipe?.Key ?? step?.RowId ?? rows[0].RowId, label, double.IsFinite(h) ? h : null,
            double.IsFinite(h) && double.IsFinite(best) ? h - best : null, null, route.Blocked) { Variant = step?.Variant };
    }

    private static WorldProductionDto? Progress(Tracked t, WorldSnapshot w) => t.Production is not { } p ? null
        : p.RankId is not null ? p with { Done = w.Guild[EntityOf(t.Skill)!].Points.Min }
        : p.Technique is not null ? TechniqueProgress(p, w)
        : p.Guild is { } task && t.Tracker.GuildDone is { } done ? p with
        {
            Done = done, Guild = task with { Progress = done, LargestHerd = WorldHerd.Largest(w, task) }, Pet = done >= p.Target ? null : p.Pet,
            PassiveXp = task.PassiveTraining && done < p.Target && t.Tracker.Run is { } run ? PassiveXp(run, p) : null,
        }
        : t.Tracker.Actions is { } a ? p with { Done = a.Done, Uncertain = a.Uncertain }
        : p with { Done = t.Tracker.ProductDone is { } doneNow ? doneNow + (p.FromScratch ? p.Done : 0) : p.Done };

    private IReadOnlyList<PlanQuantityDto>? Ingredients(WorldStretch s)
    {
        if (s.Ingredients is not { Count: > 0 } bill ||
            !bill.Any(p => p.Value > s.Costs.GetValueOrDefault(p.Key) + 1e-9)) return null;
        return planner.Quantities(bill.ToDictionary(p => p.Key, p => Math.Ceiling(p.Value - 1e-9), StringComparer.Ordinal));
    }

    private WorldProductionStepDto ProductionStep(WorldStretch s, string key, WorldGoal goal) =>
        new(s.Actions, goal is GuildRankGoal ? s.Skill == key
            : goal.Work is not null ? goal is NodeGoal || s.ObservationChance > 0 || s.TaskProgress > 0 || s.Skill == key && goal is ProductGoal g && s.RolledItem == g.Item
            : goal is ProductGoal p ? s.RolledItem == p.Item || s.Gives.GetValueOrDefault(p.Item) > 0
            : goal is WorldGoal.Technique t ? s.TechniqueCredit?.GetValueOrDefault(t.Id) > 0
            : goal is WorldGoal.Xp xp ? s.Skill == key && s.ForUpgrade is null && s.SupplyItem is null &&
                (xp.RowIds is null || xp.RowIds.Contains(s.RowId!))
            : s.Skill == key && goal is WorldGoal.Actions { RowIds: { } rows } && rows.Contains(s.RowId!),
            planner.Quantities(s.Costs), planner.Quantities(s.Gives), RequiredIngredients: Ingredients(s),
            GuildRank: s.SupplyItem is null && s.ForUpgrade is { } upgrade && upgrade.StartsWith("guild:", StringComparison.Ordinal)
                ? lk.NameOf("MasteryGuildRank", upgrade["guild:".Length..]) : null,
            RolledItem: s.RolledItem is { } id ? lk.Ref("Item", id) : null, TaskProgress: s.TaskProgress, Knowledge: s.Knowledge, ObservationChance: s.ObservationChance,
            TechniqueCredit: s.TechniqueCredit is { Count: > 0 } earned
                ? [.. earned.Select(kv => new PlanQuantityDto(lk.Ref("AgilityTechnique", kv.Key), kv.Value))] : null,
            Hunt: s.Hunt is { } h ? new WorldHuntStepDto(h.FromXp, h.ToXp, h.FromLevel, h.ToLevel, h.Tracks, h.Attempts,
                h.Trap is null ? null : lk.Ref("Item", h.Trap), h.RequiredTraps,
                h.Found is null ? null : lk.Ref(goal.Work?.Measure == GuildMeasure.Collectables ? "Item" : "HuntingAnimalSpecies", h.Found),
                h.Training) : null);

    private WorldProductionStepDto ConversionStep(Converted c, WorldGoal goal) =>
        new(c.Uses, goal is ProductGoal { Work: null } p && c.Gives?.GetValueOrDefault(p.Item) > 0,
            [.. planner.Quantities(c.Costs!), .. planner.Quantities(c.Currencies!)], planner.Quantities(c.Gives!), true);

    public IReadOnlyList<WorldSkillTaskDto> SkillTasks() => skillTasks.Unfinished(Now(),
        new WorldPlanRates(planner, new PlanRequestDto([])), new WorldPlanRates(planner, new PlanRequestDto([]), preferredBait: true));

    public MasteryDto WithTaskLinks(MasteryDto detail) => detail with
    {
        Tasks = [.. detail.Tasks.Select(t => t.State == "Complete" ? t : t with
        {
            WorldMode = t.HasEnemies && tasks.Supports(t.Id) ? "task" : skillTasks.Supports(t.Id) ? "skilltask" : null,
        })],
    };

    private static WorldProductionDto TaskInfo(SkillTask task, LuckLevel? luck = null, PlanLoadoutDto? loadout = null) =>
        new(task.Info.Label, task.Info.Max, task.Info.Progress, false, Guild: task.Info,
            Pet: task.Work?.Pet is { } pet && luck is { } level
                ? new WorldPetDto(level.Quantile(), pet.AdditionalXp(level.Quantile()), pet.ScaleFactor, loadout) : null);

    private static WorldPlanResultDto NoTaskRun(WorldSnapshot world, SkillTask task, bool done, string why) =>
        new("skilltask", task.Info.Key, task.Info.Skill.Name, task.Info.Skill.Icon, null, null, null, done ? 0 : null, done ? 0 : null,
            0, done, done ? new WorldNextDto("done", why, 0, "") : null, [], [], [], [], done ? null : why, null,
            null, null, world.Time.ToString("o"), 0, 0, false, Production: TaskInfo(task));
}
