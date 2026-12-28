// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

internal sealed record GoalSources(IReadOnlyDictionary<string, string> Keys, IReadOnlyDictionary<string, PlotChoice>? Plots,
    IReadOnlyDictionary<string, WorldItemSourceDto> Selected, IReadOnlyDictionary<string, WorldItemSourceDto> Overrides);

/// <summary>One ordered objective. Item sources and fight supplies can override the list defaults.</summary>
public sealed record WorldSequenceGoalDto(string Mode, string? Skill = null, int? TargetLevel = null,
    string? Item = null, int? Quantity = null, IReadOnlyList<string>? Rows = null, int? Count = null, bool FromScratch = false,
    string? Technique = null, string? Text = null, IReadOnlyList<string>? TrainWith = null, TrainingSelection? TrainAt = null,
    IReadOnlyDictionary<string, string>? Hunting = null, string? Enemy = null, string? Measure = null,
    int? MinHit = null, string? Style = null, string? Stance = null, bool? FightSupplies = null,
    IReadOnlyDictionary<string, string>? Sources = null, IReadOnlyDictionary<string, WorldFarmChoiceDto>? Farming = null,
    IReadOnlyList<string>? Enemies = null, bool FastestXp = false, string? OpeningRow = null, string? RankId = null)
{
    internal GoalSources? Resolved { get; init; }

    internal WorldPlanRequestDto Request(WorldPlanRequestDto list) =>
        new(Mode, Mode == "technique" && Skill is null ? "agility" : Skill, TargetLevel, Luck: list.Luck, FreeInputs: list.FreeInputs, Item: Item, Quantity: Quantity,
            CombatSuppliers: list.CombatSuppliers, Count: Count, Rows: Rows, FromScratch: FromScratch, Loadout: list.Loadout,
            Whitelist: list.Whitelist, Blacklist: list.Blacklist, AlwaysBestLoadout: list.AlwaysBestLoadout, BestLoadout: list.BestLoadout,
            ProtectLocked: list.ProtectLocked, Keep: list.Keep, Sources: Resolved?.Keys ?? list.Sources,
            GatherPlanting: list.GatherPlanting, RepairPastures: list.RepairPastures, GatherUpkeep: list.GatherUpkeep, Technique: Technique,
            TrainWith: TrainWith, TrainAt: TrainAt, Hunting: Hunting, Enemy: Enemy, Enemies: Enemies, Measure: Measure, FastestXp: FastestXp,
            MinHit: MinHit, Style: Style, Stance: Stance, FightSupplies: FightSupplies ?? list.FightSupplies, QuickPlan: list.QuickPlan)
            { PlotOrders = Resolved is null ? list.PlotOrders : Resolved.Plots, Prices = list.Prices, OpeningRow = OpeningRow, RankId = RankId };
}

internal sealed partial class WorldView
{
    // Previewing later goals must never publish an intermediate tracker. Keep
    // only the first unfinished path for adoption after the search succeeds.
    private sealed record PlannedGoal(WorldPlanResultDto Result, GoalPath? Path = null, WorldSnapshot? SaleEnd = null,
        Func<bool>? StartHunt = null);

    private sealed record GoalPath(WorldSnapshot Start, WorldPlanRates Rates, IUpgradeSource Shop, string Key,
        WorldGoal Goal, int? Target, IActivityPolicy Policy, SearchOptions Options, SearchResult Search,
        IReadOnlyDictionary<string, Flow>? Held = null)
    {
        public WorldSnapshot After(WorldRun timeline)
        {
            // A from-scratch goal hid its starting supplies. Restore them
            // alongside everything the example actually earned on the way.
            if (Held is null) return timeline.End;
            var bank = timeline.End.Bank.ToBuilder();
            foreach (var (id, flow) in Held)
            {
                var current = bank.GetValueOrDefault(id);
                bank[id] = current with { Value = current.Value + flow.Value };
            }
            return timeline.End with { Bank = bank.ToImmutable() };
        }
    }

    private bool Activate(SaveFile save, PlannedGoal plan, CancellationToken cancel, GoalList? list = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (plan.StartHunt is not null) return plan.StartHunt();
        if (!plan.Result.Reached || plan.Result.Combat?.TrackingNote is not null || plan.Path is not { } p) return plan.Result.Tracking;
        return Follow(save, p.Start, p.Rates, p.Shop, p.Key, p.Goal, p.Target, p.Policy, p.Options,
            p.Search.Steps, cancel, p.Search.Tree, production: plan.Result.Production, setAside: p.Held, list: list, levelChoice: plan.Result.LevelChoice);
    }

    private sealed record GoalList(WorldPlanRequestDto Request, IReadOnlyList<WorldPartDto> Parts,
        int Index, bool Legacy, IReadOnlyDictionary<int, double> SaleStart,
        int Drift = 0, IReadOnlyDictionary<int, double>? Skipped = null)
    {
        private int SharedCount { get; } = Parts.TakeWhile(p => p.SharedFor is not null).Count();

        public string Description => Index < SharedCount
            ? $"Planned shared step {Index + 1} of {SharedCount} from this save."
            : $"Planned goal {Index + 1 - SharedCount} of {Parts.Count - SharedCount} from this save.";

        public int Sold(WorldSnapshot w, int index)
        {
            var entry = Request.Sequence![index];
            return (int)Math.Clamp(BankSale.Sold(w, entry.Item!) - SaleStart[index], 0, entry.Quantity!.Value);
        }

        public IEnumerable<WorldSequenceGoalDto> Following(WorldSnapshot w)
        {
            for (int i = Index + 1; i < Parts.Count; i++)
            {
                var step = Request.Sequence![i];
                if (step.Mode == "sell")
                {
                    int remaining = step.Quantity!.Value - Sold(w, i);
                    if (remaining == 0) continue;
                    step = step with { Quantity = remaining };
                }
                yield return step;
            }
        }

        // Absolute targets and sales can be met before their turn. Actions,
        // fights and new finds start counting on the first save of the goal.
        public int Next(WorldSnapshot w) => FirstUnmet(w, Index + 1);

        private int FirstUnmet(WorldSnapshot w, int start)
        {
            for (int i = start; i < Parts.Count; i++)
            {
                var part = Parts[i];
                if (part.Note is not null || part.Combat is not null || part.Quantity is not null) return i;
                if (part.Production is { } work)
                {
                    if (work.RankId is not null)
                    {
                        if (w.Guild[EntityOf(part.Skill)!].Points.Min < work.Target) return i;
                    }
                    else if (work.Sale is not null)
                    {
                        if (Sold(w, i) < work.Target) return i;
                    }
                    else if (work.Technique is { } technique)
                    {
                        if (Value(w.Techniques, technique.Id) < work.Target) return i;
                    }
                    else if (work.Item is null || work.FromScratch || w.OwnedStock(work.Item) < work.Target) return i;
                }
                else if (part.LevelChoice?.Group is { } group)
                {
                    if (group.Any(g => Value(w.Xp, LevelEntity(g.Key)!) < ExperienceTable.XpForLevel(part.TargetLevel))) return i;
                }
                else if (Value(w.Xp, LevelEntity(part.Skill)!) < ExperienceTable.XpForLevel(part.TargetLevel)) return i;
            }
            return Parts.Count;
        }

        // An order is a shortcut, never a player goal. If the player has
        // already made its products, replan the remaining goals from stock
        // instead of asking for the ingredients they may just have spent.
        public GoalList? SkipSupplies(WorldSnapshot w)
        {
            if (Index >= SharedCount) return null;
            int reached = FirstUnmet(w, SharedCount) - SharedCount;
            if (reached == 0 || !Parts.Skip(Index).Take(SharedCount - Index)
                    .Any(p => p.SharedFor!.Any(n => n <= reached))) return null;
            var skipped = new Dictionary<int, double>();
            for (int i = Index; i < SharedCount; i++)
            {
                var work = Parts[i].Production!;
                double owned = w.OwnedStock(work.Item!);
                if (owned < work.Target) skipped[i] = owned;
            }
            return skipped.Count == 0 ? null : this with { Index = SharedCount - 1, Skipped = skipped };
        }

        public WorldListProgressDto Progress(WorldSnapshot w, bool complete, WorldProductionDto? active, double? fightDone = null) =>
            new(complete ? Parts.Count : Index + 1, Parts.Select((part, i) =>
            {
                double Count(double target) => complete || i < Index ? target : i == Index ? fightDone ?? 0 : 0;
                if (part.Combat is { } fight)
                    return new WorldTrackedGoalDto(part.Skill, part.SkillName, 0, 0,
                        Combat: new(fight.Measure, fight.Count, Count(fight.Count)));
                if (part.Quantity is { } drops)
                    return new WorldTrackedGoalDto(part.Skill, part.SkillName, 0, 0, TargetDrops: drops, DropsDone: Count(drops));
                if (part.Note is not null)
                    return new WorldTrackedGoalDto(part.Skill, part.SkillName, 0, 0, Note: part.Note);
                if (part.Production is { } work)
                {
                    if (work.RankId is not null)
                        return new WorldTrackedGoalDto(part.Skill, part.SkillName, 0, 0,
                            work with { Done = w.Guild[EntityOf(part.Skill)!].Points.Min });
                    if (work.Technique is not null)
                        return new WorldTrackedGoalDto(part.Skill, part.SkillName, 0, 0, TechniqueProgress(work, w), part.SharedFor);
                    if (Skipped is not null && Skipped.TryGetValue(i, out var saved))
                        return new WorldTrackedGoalDto(part.Skill, part.SkillName, 0, 0, work with { Done = saved }, part.SharedFor, true);
                    double done = complete || i < Index ? work.Target
                        : work.Sale is not null ? Sold(w, i)
                        : work.Item is not null && !work.FromScratch ? Math.Min(work.Target, w.OwnedStock(work.Item)) : 0;
                    var progress = i == Index && active is not null ? active : work with { Done = done };
                    return new WorldTrackedGoalDto(part.Skill, part.SkillName, 0, 0, progress, part.SharedFor);
                }
                string entity = LevelEntity(part.Skill)!;
                var choice = part.LevelChoice?.At(w);
                return new WorldTrackedGoalDto(part.Skill, part.SkillName,
                    choice?.Group?.Min(g => g.Level) ?? ExperienceTable.LevelFromXp(Value(w.Xp, entity), Planner.LevelCap),
                    part.TargetLevel, LevelChoice: choice);
            }).ToArray(), complete || Index < SharedCount ? null : Parts[Index].Sources);
    }

    private JobStatusDto<WorldPlanResultDto> StartSequence(SaveFile save, WorldSnapshot world, WorldPlanRequestDto request,
        IReadOnlyDictionary<string, WorldItemSourceDto>? selected, Action<JobStatusDto<WorldPlanResultDto>, string?>? observe)
    {
        bool legacy = string.Equals(request.Mode, "goal", StringComparison.OrdinalIgnoreCase);
        if (request.SecondFight is not null || request.SecondTaskId is not null || request.TaskId is not null || request.MasterId is not null ||
            request.Enemy is not null || request.Kills is not null || request.Goals is not null || request.Hours is not null ||
            request.Count is not null || request.Item is not null || request.Quantity is not null || request.Measure is not null ||
            request.MinHit is not null || request.Style is not null || request.Stance is not null ||
            !legacy && (request.Rows is not null || request.FromScratch))
            throw new InvalidOperationException("Put each objective and its settings inside the goal list.");
        WorldSequenceGoalDto[] goals;
        if (legacy)
        {
            if (request.Sequence is not null || request.Skill is null || LevelEntity(request.Skill) is not { } e)
                throw new InvalidOperationException("Choose a skill for the first goal.");
            if (request.Then!.Any(g => g is null)) throw new InvalidOperationException("Choose a goal.");
            int from = (request.TrainWith ?? []).Select(k => LevelEntity(k)!).Prepend(e)
                .Min(id => ExperienceTable.LevelFromXp(Value(world.Xp, id), Planner.LevelCap));
            goals = [new("goal", request.Skill, Math.Clamp(request.TargetLevel ?? from + 1, 1, Planner.LevelCap),
                    Rows: request.Rows, FromScratch: request.FromScratch, TrainWith: request.TrainWith, TrainAt: request.TrainAt, Hunting: request.Hunting, FastestXp: request.FastestXp),
                .. request.Then!.Select(g => new WorldSequenceGoalDto("goal", g.Skill, Math.Clamp(g.Level, 1, Planner.LevelCap)))];
        }
        else
        {
            if (request.Sequence is not { Count: > 0 } entries || request.Then is { Count: > 0 } ||
                request.Skill is not null || request.TargetLevel is not null)
                throw new InvalidOperationException("Enter an ordered list of goals.");
            goals = [.. entries.Select(g => g is null ? throw new InvalidOperationException("Choose a goal.")
                : ResolveSources(g, request, save) with { Rows = g.Rows?.ToArray(), Text = g.Text?.Trim(), TrainWith = g.TrainWith?.ToArray(),
                    Enemies = g.Enemies?.ToArray(),
                    TrainAt = TrainingChoice(g.Skill, g.TrainAt), Hunting = HuntingChoice(g.Mode, g.Hunting) })];
        }
        if (request.MergeShared && goals.Length < 2)
            throw new InvalidOperationException("Add a second goal to group shared supplies.");
        foreach (var goal in goals)
        {
            if (goal.RankId is not null && goal.Mode != "guildrank")
                throw new InvalidOperationException("Choose a Guild rank goal to set a rank.");
            if (goal.OpeningRow is { } opening && (goal.Mode != "goal" || goal.Skill is null || !Keys.Contains(goal.Skill)
                || string.IsNullOrWhiteSpace(opening) || goal.Rows is { } rows && !rows.Contains(opening)))
                throw new InvalidOperationException("Choose an allowed starting activity for a non-combat level goal.");
            if (goal.Mode != "goal" && goal.FastestXp)
                throw new InvalidOperationException("Choose a skill level to rank activities by XP per hour.");
            if (goal.Mode != "goal" && (goal.TrainWith is not null || goal.TrainAt is not null))
                throw new InvalidOperationException("Choose a combat level goal for these training settings.");
            if (goal.Mode != "note" && goal.Text is not null)
                throw new InvalidOperationException("Use a checklist line for a reminder.");
            if (goal.Mode != "kills" && (goal.Enemy is not null || goal.Enemies is not null || goal.Measure is not null || goal.MinHit is not null ||
                goal.Style is not null || goal.Stance is not null))
                throw new InvalidOperationException("Choose an enemy goal to set combat restrictions.");
            switch (goal)
            {
                case { Mode: "sell", Skill: null, TargetLevel: null, Rows: null, Count: null, FromScratch: false,
                    Technique: null, FightSupplies: null, Hunting: null }:
                    ValidateProduction(goal.Request(request), true);
                    break;
                case { Mode: "sell" }:
                    throw new InvalidOperationException("Choose only the bank item and quantity to sell.");
                case { Mode: "kills", Skill: null, TargetLevel: null, Item: null, Quantity: null,
                    Rows: null, FromScratch: false, Technique: null }:
                    EnemyTarget(lk.Data, goal.Request(request));
                    break;
                case { Mode: "drops", Skill: null, TargetLevel: null, Rows: null, Count: null,
                    FromScratch: false, Technique: null }:
                    ValidateDrop(goal.Request(request), goal.Resolved?.Selected ?? selected);
                    break;
                case { Mode: "note", Skill: null, TargetLevel: null, Item: null, Quantity: null,
                    Rows: null, Count: null, FromScratch: false, Technique: null, Text.Length: > 0 }:
                    break;
                case { Mode: "note" }:
                    throw new InvalidOperationException("Enter just the text of the checklist line.");
                case { Mode: "goal", Skill: { } key, TargetLevel: >= 1 and <= Planner.LevelCap,
                    Item: null, Quantity: null, Count: null, Technique: null } when LevelEntity(key) is not null:
                    ValidateTraining(key, goal.Rows, goal.FromScratch, goal.TrainWith, goal.FastestXp);
                    break;
                case { Mode: "guildrank", Skill: { } skill, RankId: not null, TargetLevel: null, Item: null,
                    Quantity: null, Count: null, Rows: null, FromScratch: false, Technique: null } when Keys.Contains(skill):
                    RankInfo(world, goal.Request(request));
                    break;
                case { Mode: "technique" }:
                case { Mode: "actions", TargetLevel: null, Item: null, Quantity: null, Technique: null }:
                case { Mode: "item", TargetLevel: null, Skill: null, Rows: null, Count: null, Technique: null }:
                    ValidateProduction(goal.Request(request), goal.Mode == "item");
                    break;
                default:
                    throw new InvalidOperationException($"Choose a checklist line, sale, fight, combat drop, item, activity, Agility technique or skill level from 1 to {Planner.LevelCap}.");
            }
        }
        var req = request with { Mode = "sequence", Then = null, Sequence = goals, Rows = null, FromScratch = false, FastestXp = false, TrainWith = null, TrainAt = null, Hunting = null, Farming = null };
        req = req with { Loadout = SearchLoadout(req) };
        return _job.Start(new JobStatusDto<WorldPlanResultDto>("", "starting", 0, goals.Length, 0, 0, false, null, null),
            (_, cancel, report) =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var result = Sequence(save, world, req, goals, legacy, report, cancel);
                return new("", "done", goals.Length, goals.Length, 1, 0, true, null,
                    Identify(result, cancel) with { SearchMs = clock.Elapsed.TotalMilliseconds, ReservedBank = Reserved(world), Sources = selected });
            }, observe: observe).Status();
    }

    private PlannedGoal PlanPart(SaveFile save, WorldSnapshot w, WorldPlanRequestDto req,
        Action<JobStatusDto<WorldPlanResultDto>> report, CancellationToken cancel,
        IEnumerable<WorldSequenceGoalDto> following, IReadOnlyDictionary<string, Flow>? held = null)
    {
        if (req.Mode == "guildrank" && RankInfo(w, req) is { } rank && rank.Done >= rank.Target)
            return new(new WorldPlanResultDto(req.Mode, req.Skill, Skills.Name(EntityOf(req.Skill!)!), Skills.Icon(EntityOf(req.Skill!)!),
                null, null, null, 0, 0, 0, true, new WorldNextDto("done", "Rank already reached.", 0, ""),
                [], [], [], [], null, null, null, null, w.Time.ToString("o"), 0, 0, false, Production: rank));
        if (req.Technique is not null && CompletedTechnique(w, req) is { } done) return new(done);
        if (req.Mode == "sell") return SalePreview(w, req, 0, cancel);
        bool item = req.Mode == "item";
        if (item && !req.FromScratch && w.OwnedStock(req.Item!) >= req.Quantity!.Value)
            return new(NoItemRun(w, req, true, [], "You already have enough."));
        bool isFight = req.Mode == "kills";
        var rates = new WorldPlanRates(planner, req.RateSettings(), combatResupply: isFight && !req.FreeInputs, trainingAt: req.TrainAt) { Sources = req.Sources, Hunting = req.Hunting, Prices = req.Prices };
        rates.OnSave(w);
        rates.Training.Cancellation = cancel;
        rates.Training.FreeInputs = req.FreeInputs;
        rates.Training.Progress = (entity, phase, done, total) =>
            report(new("", "training-" + phase, done, total, 0, 0, false, null, null, TrainingSkill: Skills.Name(entity)));
        rates.LootProgress = (phase, done, total) => report(new("", phase == "fighting" ? phase : "loot-gear", done, total, 0, 0, false, null, null));
        if (isFight || req.Mode == "drops")
        {
            var fight = isFight ? new WorldGoal.Combat(EnemyTarget(lk.Data, req)) : null;
            if (fight is not null)
                rates.PrepareTask(w, fight.Target, (phase, done, total) => report(new("", phase, done, total, 0, 0, false, null, null)), cancel);
            return CombatGoal(w, rates, UpgradeSources(rates, forLevels: false, guild: true), req, fight, null, null, report, cancel);
        }
        // Keep the normal supply, activity and luck comparisons. Optional upgrade searches
        // can multiply the work for every possible source of every item in a list.
        IUpgradeSource shop = req.QuickPlan && !WorldCombat.IsTraining(req.Skill ?? "")
            ? new AnyUpgrades()
            : UpgradeSources(rates, forLevels: true, guild: true, level: req.Mode == "goal" ? req : null);
        return req.Mode == "goal" ? Goal(w, rates, shop, req, report, cancel)
            : Production(save, w, rates, shop, req, item, report, cancel, heldStock: held, following: following);
    }

    private sealed record Preview(WorldPlanResultDto Result, PlannedGoal? Active, GoalList List, string? Conflict);

    private static bool SameHunting(WorldSequenceGoalDto one, WorldSequenceGoalDto two) =>
        one.Hunting is null ? two.Hunting is null : two.Hunting is { } options &&
            one.Hunting.Count == options.Count && one.Hunting.All(p => p.Value == options.GetValueOrDefault(p.Key));

    private WorldPlanResultDto Sequence(SaveFile save, WorldSnapshot w, WorldPlanRequestDto req,
        WorldSequenceGoalDto[] goals, bool legacy, Action<JobStatusDto<WorldPlanResultDto>> report, CancellationToken cancel)
    {
        var demand = req.MergeShared ? new SharedSupplies(w,
            goals.Where(g => g.Item is not null).Select(g => g.Item!).ToHashSet(StringComparer.Ordinal)) : null;
        var chosen = PreviewList(save, w, req, goals, legacy, demand, [],
            p => report(demand is null ? p : p with { Fraction = p.Fraction / 2 }), cancel);
        var original = chosen.Result;
        int rollouts = original.Rollouts;
        WorldMergeDto? merge = null;
        if (demand is not null)
        {
            var orders = demand.Orders();
            if (!original.Reached || orders.Count == 0)
            {
                string reason = goals.FirstOrDefault(g => g.Mode is "sell" or "note")?.Mode switch
                {
                    _ when !original.Reached => "Resolve the blocked goal before grouping supplies.",
                    "sell" => "No shared ingredients are needed before the first sale.",
                    "note" => "No shared ingredients are needed before the first checklist line.",
                    _ => "The goals have no ingredients to make together.",
                };
                merge = new(false, original.BestHours, null, reason);
            }
            else
            {
                // Stockpiling a crafted ingredient can unlock an upgrade
                // that spends the stock a later goal needed. In that case
                // also try gathering just the raw ingredients together.
                var raw = demand.RawIngredients(orders);
                bool retry = raw.Count > 0 && raw.Count < orders.Count;
                void TryGroup(IReadOnlyList<SharedOrder> batch, double start, double span)
                {
                    WorldSequenceGoalDto[] grouped = [.. batch.Select(o =>
                        new WorldSequenceGoalDto("item", Item: o.Item, Quantity: o.Target, Hunting: goals[o.Goals[0] - 1].Hunting,
                            FightSupplies: goals[o.Goals[0] - 1].FightSupplies) { Resolved = goals[o.Goals[0] - 1].Resolved }), .. goals];
                    var attempt = PreviewList(save, w, req with { Sequence = grouped }, grouped, false, null, batch,
                        p => report(p with { Fraction = start + span * p.Fraction }), cancel);
                    rollouts += attempt.Result.Rollouts;
                    string? reason = attempt.Conflict ?? KeepOrder(original, attempt.Result);
                    if (reason is null || merge?.GroupedHours is null || attempt.Result.BestHours < merge.GroupedHours)
                        merge = new(reason is null, original.BestHours, attempt.Result.BestHours, reason);
                    if (reason is null) chosen = attempt;
                }
                TryGroup(orders, .5, retry ? .25 : .5);
                if (retry && merge is { Applied: false }) TryGroup(raw, .75, .25);
            }
        }
        // A later obstacle does not prevent following a reachable prefix.
        // Never publish the comparison's tracker, even briefly.
        cancel.ThrowIfCancellationRequested();
        // A later estimate-only fight cannot supply a save counter on handoff.
        // Leave the existing tracker in place for the whole preview.
        bool trackable = chosen.List.Parts.All(p => p.Combat?.TrackingNote is null);
        bool StartList() => trackable && chosen.Active is { } active && (chosen.List.Parts[chosen.List.Index] switch
        {
            { Note: not null } => InstallTracking(StartNote(save, w, chosen.List, Reserved(w), 0), save, cancel),
            { Production.Sale: not null, Reached: true } => InstallTracking(StartSale(save, w, chosen.List, Reserved(w), 0, cancel), save, cancel),
            _ => Activate(save, active, cancel, chosen.List),
        });
        var startingLevels = goals.Where(g => g.Mode == "goal")
            .SelectMany(g => (g.TrainWith ?? []).Prepend(g.Skill!)).Distinct(StringComparer.Ordinal)
            .ToDictionary(k => k, k => ExperienceTable.LevelFromXp(Value(w.Xp, LevelEntity(k)!), Planner.LevelCap), StringComparer.Ordinal);
        return CheckRoute(chosen.Result with
        {
            Rollouts = rollouts, Merge = merge,
            StartingLevels = startingLevels.Count == 0 ? null : startingLevels,
        }, w, LuckOf(req.Luck), cancel, StartList);
    }

    private static string? KeepOrder(WorldPlanResultDto original, WorldPlanResultDto grouped)
    {
        if (!grouped.Reached) return "The shared supplies cannot all be made in advance with this setup.";
        if (grouped.BestHours > original.BestHours + 1e-8) return "Grouping the supplies takes longer.";
        if (grouped.Shopping?.Any(line => line.Quantity >
            (original.Shopping?.FirstOrDefault(old => old.Item.Id == line.Item.Id)?.Quantity ?? 0)) == true)
            return "Grouping the supplies would require extra items from outside the plan.";
        return null;
    }

    // The total adds each goal's selected quantile. The timeline carries
    // one concrete outcome forward, so its clock can differ from the total.
    private Preview PreviewList(SaveFile save, WorldSnapshot w, WorldPlanRequestDto req, WorldSequenceGoalDto[] goals,
        bool legacy, SharedSupplies? demand, IReadOnlyList<SharedOrder> orders,
        Action<JobStatusDto<WorldPlanResultDto>> report, CancellationToken cancel)
    {
        var parts = new List<WorldPartDto>();
        var saleStarts = SaleStarts(w, goals);
        var stretches = new List<WorldStretchDto>();
        var passive = new List<WorldPassiveDto>();
        var why = new List<WorldChoiceDto>();
        WorldPlanResultDto? first = null;
        PlannedGoal? active = null;
        int index = 0, rollouts = 0;
        double at = 0, timelineAt = 0, median = 0;
        double? baseline = 0;
        WorldLootForecastDto? loot = null;
        bool forked = false, exact = true;
        string? conflict = null;
        string? blocked = null;
        for (int i = 0; i < goals.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (goals[i].Text is { } note)
            {
                // Manual steps may change the account. Don't move work past
                // one to the front of a list, or infer completion from a save.
                demand = null;
                parts.Add(new("note", "Checklist", null, 0, 0, at, blocked is null ? 0 : null, blocked is null ? 0 : null,
                    blocked is null, blocked is null ? null : "An earlier goal is out of reach.", Note: note));
                if (active is null && blocked is null)
                {
                    index = i;
                    active = NotePreview(w, note);
                    first ??= active.Result;
                }
                continue;
            }
            var step = goals[i].Request(req);
            if (blocked is not null)
            {
                parts.Add(NotRun(step, w, at) with { Sources = goals[i].Resolved?.Overrides });
                continue;
            }
            report(new("", orders.Count == 0 ? "sequence" : "grouping", i, goals.Length, (double)i / goals.Length, 0, false, null, null));
            var plan = PlanPart(save, w, step, p => report(p with
            {
                Fraction = (i + Math.Clamp(p.Fraction, 0, 1)) / goals.Length,
            }), cancel, goals.Skip(i + 1));
            var r = plan.Result;
            if (r.Passive is not null)
                passive.AddRange(r.Passive.Select(p => p with { GoalNumber = i + 1, FirstHours = p.FirstHours + timelineAt }));
            first ??= r;
            if (active is null && (plan.Path is not null || plan.SaleEnd is not null || !r.Reached))
            {
                index = i;
                active = plan;
            }
            string name = r.SkillName!;
            parts.Add(new(r.Skill ?? ProductGoal.Inventory, name, r.SkillIcon, r.FromLevel ?? 0, r.TargetLevel ?? 0,
                at, r.BestHours, r.BaselineHours, r.Reached, r.Reached ? null : r.OutOfReach, r.Production, r.Shopping,
                i < orders.Count ? orders[i].Goals : null, r.LevelChoice, Combat: r.Combat, Quantity: step.Mode == "drops" ? r.Quantity : null,
                Sources: goals[i].Resolved?.Overrides, Gold: r.Gold, Batching: r.Batching)
            {
                Ledger = r.Ledger, Confidence = r.Confidence,
                BestWays = r.BestWays.Count == 0 ? null : r.BestWays, Upgrades = r.Upgrades.Count == 0 ? null : r.Upgrades,
            });
            stretches.AddRange(r.Stretches.Select(s => s with
            {
                From = s.From + timelineAt, To = s.To + timelineAt, GoalNumber = i + 1,
            }));
            why.AddRange(r.Why.Select(choice => choice with { AtHours = choice.AtHours + timelineAt }));
            rollouts += r.Rollouts;
            baseline += r.BaselineHours;
            if (r.LootForecast is { } more)
            {
                double death = 1 - (1 - (loot?.DeathChance ?? 0)) * (1 - (more.DeathChance ?? 0));
                loot = new(more.Samples == 0 ? 0 : Math.Max(loot?.Samples ?? 0, more.Samples), null,
                    more.Approximate || loot?.Approximate == true, death > 0 ? death : null);
            }
            if (!r.Reached)
            {
                blocked = $"Goal {i + 1} ({name}) — {r.OutOfReach ?? "no route found"}";
                continue;
            }
            if (plan.SaleEnd is { } sold)
            {
                // Later ingredients may be paid for by this sale. Do not move them ahead of it.
                demand = null;
                w = sold;
                continue;
            }
            if (plan.Path is not { } path) continue;
            double hours = r.BestHours!.Value;
            at += hours;
            median += r.Confidence?.MedianHours ?? hours;
            forked |= r.Confidence?.Forked == true;
            exact &= r.Confidence is { Forked: false };
            var timeline = path.Search.Timeline;
            // Never make a grouped order under settings that change how
            // another consumer would fund the very same supply run.
            if (i < orders.Count)
            {
                var users = orders[i].Goals.Select(n => goals[orders.Count + n - 1]);
                if (timeline.Stretches.Any(s => s.Skill == "hunting" && s.Running) && users.Any(g => !SameHunting(goals[i], g)))
                    conflict = "The goals need different Hunting setups for these supplies.";
                if (timeline.Stretches.Any(s => s.EnemyId is not null && s.Running) &&
                    users.Any(g => (g.FightSupplies ?? req.FightSupplies) != step.FightSupplies))
                    conflict = "The goals use different fight supply settings for these supplies.";
                if (users.Any(g => !SameSources(step, g.Request(req), timeline)))
                    conflict = "The goals use different sources for these supplies.";
            }
            if (!step.FromScratch) demand?.Observe(i + 1, path.Key, path.Goal, timeline);
            timelineAt += timeline.Hours;
            w = path.After(timeline);
        }
        cancel.ThrowIfCancellationRequested();
        var opening = active?.Result ?? first!;
        req.Prices?.ApplyQuote(parts);
        var luck = LuckOf(req.Luck);
        bool reached = blocked is null;
        var confidence = reached && (exact || forked)
            ? new WorldConfidenceDto(luck.ToString(), LuckLabel(luck), at, median, forked ? [] : [new(at, 1)], forked)
                { Responses = opening.Confidence?.Responses ?? [] } : null;
        var result = first! with
        {
            Mode = legacy ? "goal" : "sequence", Reached = reached, OutOfReach = blocked,
            Next = opening.Next, BestWays = opening.BestWays, Upgrades = opening.Upgrades,
            Combat = null, Kills = null, Quantity = null, Batching = null, Ledger = null,
            BestHours = reached ? at : null, BaselineHours = baseline, SavedHours = reached ? Math.Max(0, (baseline ?? at) - at) : 0,
            Stretches = stretches, Why = why, Rollouts = rollouts, Confidence = confidence,
            LootForecast = loot, Parts = parts, Shopping = Shopping(parts), Gold = WorldGoldDto.Combine(parts),
            Passive = passive.Count > 0 ? passive : null,
        };
        return new(result, active, new(req, parts, index, legacy, saleStarts), conflict);
    }

    private WorldPartDto NotRun(WorldPlanRequestDto req, WorldSnapshot world, double at)
    {
        const string reason = "An earlier goal is out of reach.";
        if (req.Mode == "guildrank")
        {
            string entityId = EntityOf(req.Skill!)!;
            return new(req.Skill!, Skills.Name(entityId), Skills.Icon(entityId), 0, 0, at, null, null, false, reason, RankInfo(world, req));
        }
        if (req.Mode == "sell")
        {
            var item = lk.Ref("Item", req.Item!);
            return new("sell", item.Name, item.Icon, 0, 0, at, null, null, false, reason,
                new(item.Name, req.Quantity!.Value, 0, false, Item: item.Id, Sale: new(0, 0, false)));
        }
        if (req.Mode == "kills")
        {
            var fight = new WorldGoal.Combat(EnemyTarget(lk.Data, req));
            var combat = Describe(lk, fight);
            var enemy = combat.Enemies is null ? EnemyRef(fight.Target.Enemies.Single()) : null;
            return new(EnemyKey(fight.Target), enemy?.Name ?? combat.EnemyNames!, enemy?.Icon, 0, 0, at, null, null, false, reason, Combat: combat);
        }
        if (req.Mode == "drops")
        {
            var loot = lk.Ref("Item", req.Item!);
            return new(WorldCombat.DropPrefix + loot.Id, loot.Name, loot.Icon, 0, 0, at, null, null, false, reason, Quantity: req.Quantity);
        }
        if (req.Mode == "item")
        {
            var item = lk.Ref("Item", req.Item!);
            return new(ProductGoal.Inventory, item.Name, item.Icon, 0, 0, at, null, null, false, reason, ItemInfo(world, req));
        }
        var skill = req.Skill!;
        string entity = LevelEntity(skill)!;
        if (req.Mode == "technique")
            return new(skill, Skills.Name(entity), Skills.Icon(entity), 0, 0, at, null, null, false, reason, TechniqueInfo(world, req));
        if (req.Mode == "actions")
        {
            var rates = new WorldPlanRates(planner, req.RateSettings());
            var actions = RequestedActions(req);
            var info = ActionInfo(skill, actions, actions.Rows(rates.SavedRates, world, skill), req.FromScratch);
            return new(skill, Skills.Name(entity), Skills.Icon(entity), 0, 0, at, null, null, false, reason,
                info);
        }
        var choice = req.Rows is null && !req.FromScratch && !req.FastestXp && req.TrainWith is null && req.TrainAt is null
            ? null : LevelChoice(req, world, new WorldPlanRates(planner, req.RateSettings()));
        return new(skill, choice?.GroupName ?? Skills.Name(entity), Skills.Icon(entity),
            choice?.Group?.Min(g => g.Level) ?? ExperienceTable.LevelFromXp(Value(world.Xp, entity), Planner.LevelCap),
            req.TargetLevel!.Value, at, null, null, false, reason, LevelChoice: choice);
    }

    // If a later item has no source yet, keep its original counter and
    // starting stock. A later save may unlock it, or settle it outright.
    private sealed record PendingItem(ProductGoal Goal, double Found);

    private TrackedPlan? NextGoal(TrackedPlan previous, SaveFile save, WorldSnapshot w, int saves,
        IReadOnlyList<Interrupt> interrupts, GoalList? resume, CancellationToken cancel = default)
    {
        var list = resume ?? previous.List;
        if (list is null || resume is null && previous is Tracked { Tracker.Complete: false }) return null;
        var pending = resume is null ? (previous as Paused)?.Pending : null;
        double found = pending is { Goal.Gain: true } ? Math.Max(0, pending.Goal.Found(w) - pending.Found) : 0;
        bool retry = pending is not null && (pending.Goal.Gain ? found : pending.Goal.Owned(w)) < pending.Goal.Quantity;
        int i = retry ? list.Index : list.Next(w);
        if (i == list.Parts.Count) return null;
        var current = list with { Index = i, Drift = list.Drift + (previous is Tracked t ? t.Tracker.Drift.Count : 0) };
        if (list.Parts[i].Note is not null) return StartNote(save, w, current, previous.Reserve, saves);
        if (list.Parts[i].Production?.Sale is not null) return StartSale(save, w, current, previous.Reserve, saves, cancel);
        var step = list.Request.Sequence![i].Request(list.Request);
        if (!retry) found = 0;
        if (found > 0) step = step with { Quantity = step.Quantity - checked((int)found) };
        var plan = PlanPart(save, w, step, _ => { }, cancel, current.Following(w), retry ? previous.SetAside : null);
        if (plan.Path is not { } p || step.Mode == "item" && !plan.Result.Reached)
        {
            var item = new ProductGoal(step.Item!, list.Parts[i].Production!.Target, step.FromScratch);
            var info = plan.Result.Production! with { Target = item.Quantity, Done = item.Gain ? found : item.Owned(w) };
            var waiting = new Paused(previous.Character, w.Time)
            {
                Reserve = previous.Reserve, List = current,
                Pending = retry ? pending : new(item, item.Found(w)),
                SetAside = item.Gain ? retry ? previous.SetAside : w.Bank : null,
            };
            waiting.Status = new(true, ProductGoal.Inventory, info.Name, null, null, "waiting for source", null, null, null,
                w.Time.ToString("o"), [], true, !retry, plan.Result.OutOfReach, saves, current.Drift, driftLog)
            {
                ReservedBank = Reserved(w), Production = info, Sequence = current.Progress(w, false, info),
            };
            return waiting;
        }

        var tracker = CreateTracker(p.Rates, p.Shop, p.Key, p.Goal, p.Policy, p.Options);
        var report = tracker.Adopt(Observation.Of(save, p.Start, p.Rates, Keys), p.Search.Steps, p.Search.Tree) with
        {
            Replanned = true, Switched = true, Interrupts = interrupts,
            Why = current.Description,
        };
        p.Rates.Retain(p.Start);
        var next = new Tracked(tracker, p.Rates, p.Key, p.Target, previous.Character, w.Time, report.PlanHours)
        {
            Reserve = previous.Reserve, List = current, SetAside = p.Held, Product = p.Goal as ProductGoal, LevelChoice = plan.Result.LevelChoice,
            Production = found == 0 ? plan.Result.Production : plan.Result.Production! with
                { Target = list.Parts[i].Production!.Target, Done = found },
        };
        next.Status = StatusOf(next, report, saves, w, cancel);
        return next;
    }
}
