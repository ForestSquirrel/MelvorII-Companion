// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record WorldFarmChoiceDto(IReadOnlyList<string> Plots, string? Compost = null);

public sealed record WorldPlotDto(string Id, string Name, bool Available, string State, string? Applied, string? Selected);

public sealed record WorldFarmMenuDto(string Recipe, int Level, IReadOnlyList<WorldPlotDto> Plots,
    IReadOnlyList<PlanQuantityDto> Composts, string? Category = null);

internal sealed partial class WorldView
{
    // One harvestable recipe per product in the pinned data. Flowers are
    // bonus providers with a placeholder product, never a source of logs.
    private void PlotSources(List<WorldItemSourceDto> choices, WorldSnapshot w, GameObject recipe)
    {
        if (ActionCtx.Str(recipe.Json, "Category") is not { } category) return;
        var plots = new List<WorldPlotDto>();
        bool saved = false;
        foreach (var obj in lk.Data.OfType("FarmingPlot"))
        {
            if (ActionCtx.Str(obj.Json, "Category") != category ||
                !w.Plots.TryGetValue(obj.Id, out var p) || p.State == FarmingPlotSave.Locked) continue;
            bool empty = p.State == FarmingPlotSave.Empty;
            bool same = p.Recipe == recipe.Id;
            saved |= empty ? p.Selected == recipe.Id : same;
            string state = empty ? "Empty" : p.Recipe is not null
                ? lk.NameOf("FarmingRecipe", p.Recipe) + (p.State == FarmingPlotSave.Grown ? " ready" : " growing")
                : "Occupied";
            plots.Add(new(obj.Id, lk.NameOf("FarmingPlot", obj.Id), empty || same, state,
                p.Compost is { } current ? ItemName(current) : null,
                p.SelectedCompost is { } selected ? ItemName(selected) : null));
        }
        // The player must have the whole transaction before preservation.
        // Applied and selected compost are separate from recipe ingredients.
        var cycle = plots.Count == 0 ? null : new WorldFarmRates(lk, calc).Cycle(w, plots[0].Id, recipe.Id, null);
        var planting = cycle is null ? null : planner.Quantities(cycle.Required);
        choices.Add(new(SavedSupplies.Plots, "Saved plots · Farming", "farm", saved,
            saved ? null : "Select this crop on an empty unlocked plot or finish the current crop first.", Planting: planting));

        bool supports = lk.Data.Get("FarmingCategory", category) is { } cat &&
            cat.Json.TryGetProperty("CanCompost", out var flag) && flag.ValueKind == JsonValueKind.True;
        int level = ActionCtx.LevelRequired(recipe, Farming.Entity);
        var menu = new WorldFarmMenuDto(recipe.Id, level, plots, supports
            ? [.. Farming.Composts(lk.Data).Select(i => new PlanQuantityDto(lk.Ref("Item", i.Id), w.Stock(i.Id)))] : [], category);
        string? reason = plots.Count == 0 ? $"Unlock a {lk.NameOf("FarmingCategory", category)} plot."
            : !plots.Any(p => p.Available) ? "Finish a current crop to free a plot."
            : ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(Farming.Entity).Value) < level ? $"Requires Farming {level}."
            : null;
        choices.Add(new(SavedSupplies.ChosenPlots, "Choose plots · Farming", "farm", reason is null, reason, Farm: menu, Planting: planting));
    }

    // Validate and copy at the request boundary. Only immutable plot orders
    // reach the worker and subsequent replans, even for an ordered goal list.
    private WorldItemSourceDto ChoosePlots(string item, WorldItemSourceDto source, WorldFarmChoiceDto? request,
        Dictionary<string, PlotChoice> orders)
    {
        var menu = source.Farm!;
        if (request?.Plots is not { Count: > 0 } ids)
            throw new InvalidOperationException($"Choose at least one plot for {ItemName(item)}.");
        if (request.Compost is { } compost && (menu.Composts.Count == 0 ||
            compost != PlotChoice.None && !menu.Composts.Any(c => c.Item.Id == compost)))
            throw new InvalidOperationException($"Choose a valid compost for {ItemName(item)}.");
        var choice = new PlotChoice(item, menu.Recipe, request.Compost, lk.NameOf("FarmingRecipe", menu.Recipe));
        var names = new List<string>();
        bool any = false;
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id) || menu.Plots.FirstOrDefault(p => p.Id == id) is not { } plot)
                throw new InvalidOperationException($"Choose an unlocked plot that can grow {ItemName(item)}.");
            if (!orders.TryAdd(id, choice))
                throw new InvalidOperationException($"Choose {plot.Name} only once. A plot can grow one planned crop.");
            names.Add(plot.Name);
            any |= plot.Available;
        }
        string setup = request.Compost switch
        {
            PlotChoice.None => " · no new compost",
            null => menu.Composts.Count > 0 ? " · saved compost" : "",
            _ => " · " + ItemName(request.Compost),
        };
        return source with
        {
            Name = "Farming · " + string.Join(", ", names) + setup, Farm = null,
            Available = source.Available && any,
            Reason = any ? source.Reason : "Finish the crop on a chosen plot first.",
        };
    }
}
