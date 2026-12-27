using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Calc.World;

/// <summary>
/// A route to the next Mastery Guild rank, using the save's remaining task counts. Only tasks for which
/// we can name a row and measure its progress are priced. Unread conditions never supply points.
/// </summary>
public sealed class GuildUpgrades(GameData data, IWorldRates rates, IReadOnlyDictionary<string, double?> unitHours,
    IReadOnlySet<string>? free = null, IReadOnlySet<string>? trainingRows = null, bool fastestXp = false,
    bool schedule = false, bool freeInputs = false) : IUpgradeSource
{
    private readonly MasteryGuild _guild = new(data);
    private readonly GuildRoute.Gains _gains = new();
    private readonly Dictionary<string, List<GameObject>> _ranks = new(StringComparer.Ordinal);

    // Prefer a fully priced order. An unpriced supply can still be tried
    // in the activity loop if no known route covers the remaining points.
    private sealed record TaskRun(GuildRoute.Task Task, double Hours, double Amount, (int Unpriced, double Hours) Price)
    {
        public PlanRow Row => Task.Row;
        public string? Item => Task.Work.Subject;
    }
    private sealed record Route((int Unpriced, double Hours) Price, TaskRun? Run, Route? Previous);

    private GameObject? Next(WorldSnapshot w, string entity)
    {
        if (WorldCombat.Key(entity) is not null || !w.Guild.TryGetValue(entity, out var g) || g.TotalPoints <= 0) return null;
        if (!_ranks.TryGetValue(entity, out var ranks))
        {
            if (data.Get(GameData.EntityConfigType, entity) is not { } config || !config.Json.TryGetProperty("MasteryGuildRanks", out var ids)) return null;
            _ranks[entity] = ranks = ids.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String ? i.GetString() : ActionCtx.Str(i, "Id"))
                .OfType<string>().Select(id => data.Get("MasteryGuildRank", id)).OfType<GameObject>()
                .OrderBy(r => ActionCtx.Num(r.Json, "PointPercentRequired")).ToList();
        }
        return ranks.FirstOrDefault(r => MasteryGuild.PointsForRank(data, r.Id, g.TotalPoints) > g.Points.Min);
    }

    public IEnumerable<string> Ids(WorldSnapshot world, string skillEntity) =>
        Next(world, skillEntity) is { } rank ? [$"guild:{rank.Id}"] : [];

    public IReadOnlyList<Upgrade> Available(WorldSnapshot world, string skillEntity)
    {
        if (Next(world, skillEntity) is not { } rank || rates.SkillKey(skillEntity) is not { } key) return [];
        var info = _guild.AnalyzeSkill(skillEntity, world.GuildTasks, world.State(data));
        var standing = world.Guild[skillEntity];
        if (info is null || info.TotalPoints != standing.TotalPoints || info.PointsMin < standing.Points.Min) return [];
        int target = MasteryGuild.PointsForRank(data, rank.Id, info.TotalPoints);
        int missing = Math.Max(0, target - info.PointsMin);
        // A rank detour can itself finish an item goal. Do not select work
        // whose main product has a different chosen source. Other outputs
        // still arrive as usual, including incidental gains toward a goal.
        var eligible = rates.Rows(world, key);
        if (fastestXp) eligible = Planner.PickFastest(eligible, trainingRows) is { } best ? [best] : [];
        var rows = eligible.Where(r => r.Unlocked && (trainingRows is null || trainingRows.Contains(r.RowId)) &&
            (rates.Sources is null || r.Gives.Count == 0 || rates.AllowsSource(r.Gives.MaxBy(p => p.Value).Key, key, r))).ToList();
        var route = Cheapest(world, info, rows, missing, key);
        if (route is null) return [];
        var runs = new List<TaskRun>();
        for (var link = route; link?.Run is { } run; link = link.Previous) runs.Add(run);
        runs.Reverse();

        // Different tasks can ask for the same row. The same actions count towards both.
        var work = runs.GroupBy(r => r.Row).Select(g => (Row: g.Key, Hours: g.Max(r => r.Hours))).ToList();
        var costs = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (row, hours) in work)
            foreach (var (item, quantity) in row.Costs)
                if (quantity > 0 && !freeInputs && free?.Contains(item) != true)
                    costs[item] = costs.GetValueOrDefault(item) + quantity * hours;

        var detail = runs.Count == 0 ? "requirements met" : string.Join(", ", runs.GroupBy(r => (r.Item, r.Row)).Select(group =>
        {
            var r = group.MaxBy(r => r.Amount)!;
            if (r.Task.Work.Measure == GuildMeasure.Products) return $"produce {r.Amount:N0} at {r.Row.Name}";
            if (r.Item is not { } item) return $"{r.Row.Name} ×{r.Amount:N0}";
            var name = data.Get("Item", item)?.DisplayName ?? item;
            return $"gain {r.Amount:N0} {name}" + (name == r.Row.Name ? "" : $" at {r.Row.Name}");
        }));
        string name = rank.DisplayName ?? rank.Id;
        var plan = new GuildRoute(data, _guild, skillEntity, $"guild:{rank.Id}", name, target, [.. runs.Select(r => r.Task)], _gains);

        // Project the whole route only for ranking offers. Level goals
        // charge actual supplies, actions and XP during the rollout.
        WorldSnapshot Complete(WorldSnapshot w)
        {
            var bank = w.Bank;
            double xp = w.Xp.GetValueOrDefault(skillEntity).Value;
            foreach (var (row, hours) in work)
            {
                xp += row.XpPerHour * hours;
                foreach (var (item, rate) in row.Gives)
                    if (rate > 0) bank = bank.SetItem(item, new Flow(bank.GetValueOrDefault(item).Value + rate * hours));
                w = plan.Credit(w, row, hours);
            }
            return plan.Refresh(w with { Bank = bank, Xp = w.Xp.SetItem(skillEntity, new Flow(xp)) });
        }

        // Re-evaluate conditions and linked progress with the real reader. Never promote on a possible upper bound.
        var u = new Upgrade(plan.Id, $"{name} (Mastery Guild) · {detail}", costs, Upgrades.NoCost)
        {
            WorkHours = work.Sum(r => r.Hours), Apply = Complete,
            Guild = schedule && work.Count > 0 ? plan : null,
        };
        return Complete(world).Guild[skillEntity].Points.Min >= target ? [u] : [];
    }

    // One entry per number of points still worth earning, taking each unfinished task at most once.
    private Route? Cheapest(WorldSnapshot w, MasteryGuildInfo g, List<PlanRow> rows, int need, string key)
    {
        var best = new Route?[need + 1];
        best[0] = new Route(default, null, null);
        if (need == 0) return best[0];
        foreach (var task in g.Tasks)
        {
            if (task.Complete != false || !task.TriggerMet || task.ConditionMet is null || task.BasePoints <= 0) continue;
            if (RunFor(w, g.Skill, key, task, rows) is not { } run) continue;
            for (int i = need - 1; i >= 0; i--)
            {
                if (best[i] is not { } prior) continue;
                int next = Math.Min(need, i + task.BasePoints);
                var price = (prior.Price.Unpriced + run.Price.Unpriced, prior.Price.Hours + run.Price.Hours);
                if (best[next] is null || price.CompareTo(best[next]!.Price) < 0) best[next] = new Route(price, run, prior);
            }
        }
        return best[need];
    }

    private TaskRun? RunFor(WorldSnapshot w, string entity, string key, MasteryTaskInfo task, List<PlanRow> rows)
    {
        if (data.Get("MasteryGuildTask", task.TaskId) is not { } t) return null;
        string? item = null, recipe = null;
        double amount;
        GuildWork work;
        if (task is { HasCondition: true, GoalComplete: true, ConditionMet: false, ConditionMax: { } max, ConditionProgress: { } had })
        {
            var condition = t.Json.GetProperty("ConditionGoal");
            if (ActionCtx.Str(condition, "Type") != "MelvorBase:ItemStatistic" || !condition.TryGetProperty("Data", out var d)
                || ActionCtx.Str(d, "Statistic") != entity + "ItemGained" || ActionCtx.Str(d, "Item") is not { } id) return null;
            item = id;
            amount = max - had;
            work = new GuildWork(task.TaskId, key, GuildMeasure.ItemGained, max)
            {
                Statistic = entity + "ItemGained" + WorldSnapshot.StatisticKeySeparator + id, Subject = id,
            };
        }
        else if (task is { GoalComplete: false, ConditionMet: true, GoalMax: { } total, GoalProgress: { } done })
        {
            var goal = t.Json.GetProperty("Goal");
            var type = ActionCtx.Str(goal, "Type");
            if (type is not ("MelvorBase:WoodcuttingCutTree" or "MelvorBase:FiremakingBurnRecipe"
                or "MelvorBase:FishingFishRecipe" or "MelvorBase:MiningMineRock" or "MelvorBase:ArtisanCreateRecipe" or "MelvorBase:CookRecipe")
                || !goal.TryGetProperty("Data", out var d) || ActionCtx.Str(d, "Recipe") is not { } id
                || d.TryGetProperty("Conditions", out var conditions) && conditions.ValueKind != JsonValueKind.Null) return null;
            recipe = id;
            amount = total - done;
            var measure = type switch
            {
                "MelvorBase:FishingFishRecipe" => GuildMeasure.Fish,
                "MelvorBase:CookRecipe" or "MelvorBase:ArtisanCreateRecipe"
                    when d.TryGetProperty("UseOutputQuantity", out var output) && output.ValueKind == JsonValueKind.True
                    => GuildMeasure.Products,
                _ => GuildMeasure.Action,
            };
            work = new GuildWork(task.TaskId, key, measure, total) { Counter = new GuildTaskCounter(task.TaskId, total) };
        }
        else return null;
        if (amount <= 0) return null;
        TaskRun? best = null;
        foreach (var row in rows)
        {
            if (recipe is not null && row.RowId != recipe) continue;
            double rate = work.Rate(row);
            if (rate <= 0) continue;
            if (item is not null && rates.Sources is not null && rates.SkillKey(entity) is { } skill &&
                !rates.AllowsSource(item, skill, row)) continue;
            double hours = amount / rate;
            if (row.ActionsPerHour > 0) hours = Math.Ceiling(hours * row.ActionsPerHour - 1e-10) / row.ActionsPerHour;
            int unpriced = 0;
            double price = hours;
            foreach (var (id, perHour) in row.Costs)
            {
                if (freeInputs || free?.Contains(id) == true) continue;
                double lack = row.InputBill(id, perHour, hours) - w.Stock(id);
                if (lack <= 1e-9) continue;
                if (unitHours.GetValueOrDefault(id) is not { } unit || !double.IsFinite(unit) || unit < 0)
                {
                    if (schedule) { unpriced++; continue; }
                    price = double.PositiveInfinity;
                    break;
                }
                price += unit * lack;
            }
            if (double.IsFinite(price) && (best is null || (unpriced, price).CompareTo(best.Price) < 0))
                best = new TaskRun(new GuildRoute.Task(row, work, work.Measure == GuildMeasure.ItemGained
                    ? task.ConditionProgress!.Value : task.GoalProgress!.Value), hours, amount, (unpriced, price));
        }
        return best;
    }
}
