// SPDX-License-Identifier: MIT
using System.Runtime.CompilerServices;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>A potential way to acquire an item, using the same stable key as the Planner.</summary>
public sealed record WorldItemSourceDto(string Key, string Name, string Kind, bool Available, string? Reason = null,
    string? ItemName = null, WorldFarmMenuDto? Farm = null, IReadOnlyList<PlanQuantityDto>? Planting = null,
    IReadOnlyList<PlanQuantityDto>? Feed = null, IReadOnlyList<PlanQuantityDto>? Repairs = null);

internal sealed partial class WorldView
{
    // The picker issues one request per item. Share its skill tables and
    // recipe cache only within one save, separate from a running plan's
    // changing gear, stock, item restrictions and source choices.
    private sealed record SourceMenu(WorldSnapshot World, WorldPlanRates Rates)
    {
        public Dictionary<string, IReadOnlyList<WorldItemSourceDto>> Items { get; } = new(StringComparer.Ordinal);
    }

    private readonly ConditionalWeakTable<SaveFile, SourceMenu> _sourceMenus = new();

    public IReadOnlyList<WorldItemSourceDto> ItemSources(string item) => ItemSources(item, Current);

    private IReadOnlyList<WorldItemSourceDto> ItemSources(string item, SaveFile save)
    {
        if (string.IsNullOrWhiteSpace(item) || lk.Data.Get("Item", item) is null)
            throw new InvalidOperationException("Choose a known item to see its sources.");
        var menu = _sourceMenus.GetValue(save, s => new(Now(s), new WorldPlanRates(planner, new PlanRequestDto([]))));
        lock (menu)
        {
            if (menu.Items.TryGetValue(item, out var cached)) return cached;
            return menu.Items[item] = SourceOptions(item, menu.World, menu.Rates);
        }
    }

    // Combat options use the game's drop tables without running a simulation.
    private IReadOnlyList<WorldItemSourceDto> SourceOptions(string item, WorldSnapshot world, WorldPlanRates rates)
    {
        var choices = new List<WorldItemSourceDto>();
        foreach (var skill in Keys)
        {
            var rows = rates.Rows(world, skill).Where(row => row.Gives.GetValueOrDefault(item) > 0);
            foreach (var group in rows.GroupBy(row => row.RowId))
            {
                var row = group.FirstOrDefault(r => r.Unlocked) ?? group.First();
                choices.Add(new(WorldSources.Row(skill, row.RowId), SourceLabel(skill, row.Name), "row",
                    row.Unlocked, row.Unlocked ? null : Locked(row)));
            }
        }
        foreach (var r in rates.Recipes(item, world))
            choices.Add(new(r.Key, r.Name, r.Kind, r.Available, r.Why));
        var producers = lk.Index.SourcesOf(item).ToList();
        foreach (var plant in producers.Where(e => e.SourceType == "FarmingRecipe"))
            if (lk.Data.Get("FarmingRecipe", plant.SourceId) is { } recipe && !Farming.IsFlower(recipe))
                PlotSources(choices, world, recipe);
        if (lk.Data.OfType("GrainMillRecipe").Any(r => ActionCtx.Str(r.Json.GetProperty("Product"), "Item") == item))
        {
            string label = "Grain Mill · Farming";
            bool running = false;
            if (world.GrainMill is { Due: not null, Recipe: { } recipeId } mill &&
                lk.Data.Get("GrainMillRecipe", recipeId) is { } recipe && Farming.Mill(recipe, calc.Modifiers(world)) is { } batch &&
                batch.Product == item && batch.Batches(mill.Storage) is > 0 and var count)
            {
                running = true;
                label += $" · {count * batch.Quantity:N0} available from storage";
            }
            choices.Add(new(SavedSupplies.Mill, label, "mill", running,
                running ? null : "Load the Grain Mill and start a recipe for this item."));
        }
        var animals = producers.Where(e => e.SourceType == "RanchingAnimal").Select(e => e.SourceId).ToHashSet(StringComparer.Ordinal);
        if (animals.Count > 0)
        {
            bool stocked = world.RanchClock?.Product is not null && world.Pastures.Values.Any(p =>
                p.Enclosure is not null && p.Animals.Any(a => animals.Contains(a.Animal)));
            var (feed, repairs) = SavedLanes(rates, new("item", RepairPastures: true)).PastureCosts(world, item);
            choices.Add(new(SavedSupplies.Pastures, "Saved pastures · Ranching", "ranch", stocked,
                stocked ? null : "No active pasture has these animals.",
                Feed: feed.Count > 0 ? planner.Quantities(feed) : null,
                Repairs: repairs.Count > 0 ? planner.Quantities(repairs) : null));
        }
        foreach (var (id, open) in planner.DropEnemies(item))
            choices.Add(new(WorldSources.Enemy(id), $"{EnemyRef(id).Name} · Combat", "enemy", open,
                open ? null : "No accessible area for this enemy."));
        return [.. choices.DistinctBy(x => x.Key).OrderByDescending(x => x.Available)
            .ThenBy(x => x.Kind == "enemy").ThenBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal),
            new(Planner.BuySource, "Get outside the plan · shopping list", WorldSources.Outside, true)];
    }

    // Count only receipts on the chosen example, never the alternative
    // openings or other sampled branches. Read the full run even when the
    // timeline is shortened for display, e.g. for long Slayer forecasts.
    private IReadOnlyList<PlanShoppingDto>? Shopping(WorldRun? run, WorldPlanRates rates)
    {
        if (run is null || !rates.MayShop) return null;
        var amounts = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var e in run.Events)
            if (e.Event is Converted { Id: Planner.BuySource } receipt)
                amounts[receipt.Item] = amounts.GetValueOrDefault(receipt.Item) + receipt.Uses;
        if (amounts.Count == 0) return null;
        return [.. planner.Quantities(amounts).Select(line =>
        {
            double? unit = rates.ReplacementHours.GetValueOrDefault(line.Item.Id);
            return new PlanShoppingDto(line.Item, line.Quantity, unit, line.Quantity * unit);
        })];
    }

    private static IReadOnlyList<PlanShoppingDto>? Shopping(IReadOnlyList<WorldPartDto> parts)
    {
        if (!parts.Any(p => p.Shopping is not null)) return null;
        return [.. parts.SelectMany(p => p.Shopping ?? []).GroupBy(p => p.Item.Id).Select(g =>
        {
            var line = g.First();
            double total = g.Sum(p => p.Quantity);
            return line with { Quantity = total, Hours = total * line.UnitHours };
        }).OrderByDescending(p => p.Quantity)];
    }

    // A Guild task fixes the producer. Keep the player's choices for all
    // inputs. Automatic Farming may only use matching or empty plots that
    // are not already promised to another crop.
    private WorldPlanRequestDto PassiveSources(WorldPlanRequestDto req, SaveFile save, WorldSkillTaskDto task)
    {
        string id = task.PassiveItem!.Id;
        bool farming = task.Key == "farming";
        if (req.Sources?.GetValueOrDefault(id) is { } selected)
        {
            if (farming ? !SavedSupplies.IsPlotSource(selected) : selected != SavedSupplies.Pastures)
                throw new InvalidOperationException($"Only {task.Skill.Name} earns credit for this task. Change the source of {task.PassiveItem.Name} or use Automatic.");
            return req;
        }
        if (req.Farming?.ContainsKey(id) == true)
            throw new InvalidOperationException("Use Choose plots for each item with custom Farming settings.");
        Dictionary<string, string> sources = req.Sources is null ? new(StringComparer.Ordinal) : new(req.Sources, StringComparer.Ordinal);
        sources[id] = farming ? SavedSupplies.Plots : SavedSupplies.Pastures;
        if (farming && ItemSources(id, save).FirstOrDefault(s => s.Key == SavedSupplies.ChosenPlots)?.Farm is { } menu)
        {
            Dictionary<string, WorldFarmChoiceDto> choices = req.Farming is null ? new(StringComparer.Ordinal) : new(req.Farming, StringComparer.Ordinal);
            var used = choices.Values.SelectMany(c => c?.Plots ?? []).ToHashSet(StringComparer.Ordinal);
            var plots = menu.Plots.Where(p => p.Available && !used.Contains(p.Id)).Select(p => p.Id).ToList();
            if (plots.Count > 0)
            {
                sources[id] = SavedSupplies.ChosenPlots;
                choices[id] = new(plots);
                return req with { Sources = sources, Farming = choices };
            }
        }
        return req with { Sources = sources };
    }

    private IReadOnlyDictionary<string, WorldItemSourceDto>? CheckSources(WorldPlanRequestDto req, SaveFile save,
        out IReadOnlyDictionary<string, PlotChoice>? plots)
    {
        plots = null;
        if (req.Farming?.Keys.Any(id => req.Sources?.GetValueOrDefault(id) != SavedSupplies.ChosenPlots) == true)
            throw new InvalidOperationException("Use Choose plots for each item with custom Farming settings.");
        if (req.Sources is null) return null;
        var selected = new Dictionary<string, WorldItemSourceDto>(StringComparer.Ordinal);
        var orders = new Dictionary<string, PlotChoice>(StringComparer.Ordinal);
        foreach (var (id, key) in req.Sources)
        {
            var source = ItemSources(id, save).FirstOrDefault(s => s.Key == key);
            if (source is null)
                throw new InvalidOperationException($"The chosen source is unavailable for {ItemName(id)}. Select another source or clear the choice.");
            if (key == SavedSupplies.ChosenPlots) source = ChoosePlots(id, source, req.Farming?.GetValueOrDefault(id), orders);
            selected[id] = source with { ItemName = ItemName(id), Planting = null, Feed = null, Repairs = null };
        }
        if (orders.Count > 0) plots = orders;
        return selected;
    }

    // Resolve each goal once, before replacing a running plan. Every later
    // save and every shared-supply attempt uses the same keys and plot orders.
    private WorldSequenceGoalDto ResolveSources(WorldSequenceGoalDto goal, WorldPlanRequestDto list, SaveFile save)
    {
        if (goal.Sources is not { Count: > 0 } changes)
        {
            if (goal.Farming?.Count > 0) throw new InvalidOperationException("Choose plots for this goal before setting its Farming options.");
            return goal;
        }
        if (goal.Mode == "note") throw new InvalidOperationException("A checklist line cannot choose item sources.");
        if (goal.Mode == "sell") throw new InvalidOperationException("Add an item goal before the sale to choose a source.");
        var keys = list.Sources?.ToDictionary(StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
        var farms = list.Farming?.ToDictionary(StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
        var overrides = new Dictionary<string, WorldItemSourceDto>(StringComparer.Ordinal);
        foreach (var (item, key) in changes)
        {
            farms.Remove(item);
            if (key == "auto")
            {
                _ = ItemSources(item, save);
                keys.Remove(item);
                overrides[item] = new(key, "Automatic", key, true, ItemName: ItemName(item));
            }
            else keys[item] = key;
        }
        if (goal.Farming is not null)
            foreach (var (item, farm) in goal.Farming)
            {
                if (changes.GetValueOrDefault(item) != SavedSupplies.ChosenPlots)
                    throw new InvalidOperationException("Use Choose plots for each item with custom Farming settings.");
                farms[item] = farm;
            }
        var selected = CheckSources(list with { Sources = keys, Farming = farms }, save, out var plots)!;
        foreach (var item in changes.Keys)
            if (selected.TryGetValue(item, out var via)) overrides[item] = via;
        return goal with { Resolved = new(keys, plots, selected, overrides) };
    }

    // Different choices for unrelated items do not prevent sharing.
    // Include the ingredients of a batch, e.g. the ore used for a bar.
    private static bool SameSources(WorldPlanRequestDto batch, WorldPlanRequestDto consumer, WorldRun run)
    {
        if (ReferenceEquals(batch.Sources, consumer.Sources)) return true;
        bool Same(string item)
        {
            string? source = batch.Sources?.GetValueOrDefault(item);
            if (source != consumer.Sources?.GetValueOrDefault(item)) return false;
            if (source != SavedSupplies.ChosenPlots) return true;
            static IEnumerable<KeyValuePair<string, PlotChoice>> Plots(WorldPlanRequestDto r, string id) =>
                r.PlotOrders!.Where(p => p.Value.Item == id).OrderBy(p => p.Key, StringComparer.Ordinal);
            return Plots(batch, item).SequenceEqual(Plots(consumer, item));
        }
        if (!Same(batch.Item!)) return false;
        foreach (var s in run.Stretches)
            if (s.SupplyItem is { } id && !Same(id) || !s.Costs.Keys.All(Same)) return false;
        foreach (var e in run.Events)
        {
            if (e.Event is Converted c && (!Same(c.Item) || c.Costs?.Keys.All(Same) == false)) return false;
            if (e.Supply is { } p && (!p.Gives.Keys.All(Same) || !p.Costs.Keys.All(Same))) return false;
        }
        return true;
    }
}
