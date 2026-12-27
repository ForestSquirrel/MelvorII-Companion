// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A crop requested on one plot. A null compost keeps the save's
/// preference. A named compost is required on new plantings.</summary>
public sealed record PlotChoice(string Item, string Recipe, string? Compost, string? CropName = null)
{
    public const string None = "none";

    // A plot already growing something else is not available. Never clear
    // it, charge for compost already applied or rewrite a ready yield.
    internal bool Accepts(FarmingPlotSave p) =>
        p.State == FarmingPlotSave.Empty || p.State != FarmingPlotSave.Locked && p.Recipe == Recipe;

    internal FarmingPlotSave ForPlanting(FarmingPlotSave p) => p with
    {
        Selected = Recipe,
        SelectedCompost = Compost == None ? null : Compost ?? p.SelectedCompost,
    };

    // The game attempts automation immediately on becoming empty. A manual
    // change to the selection has to happen before that harvest. No selection
    // change is needed for a manual planting, which gives its own instruction.
    internal PlotConfigured? BeforeHarvest(FarmingPlotSave p, FarmCycle cycle, Func<string, string> itemName, string plotName,
        Func<string, double> stock)
    {
        if (p.State == FarmingPlotSave.Empty || !p.AutoPlant && !p.AutoCompost) return null;
        // The regrow counter is decremented when the new crop becomes
        // ready. Only the final harvest can trigger another planting.
        int remaining = p.State switch
        {
            FarmingPlotSave.Growing => cycle.Regrows,
            FarmingPlotSave.Regrowing => p.RegrowsLeft - 1,
            _ => p.RegrowsLeft,
        };
        if (remaining > 0) return null;
        // A ready crop costs no more Wine to harvest by hand. Otherwise
        // Auto Harvest takes its payment before any empty-plot automation.
        int charges = p.State != FarmingPlotSave.Grown && p.AutoHarvest ? 2 : 1;
        if (!cycle.Automatable ||
            cycle.AutomationCost.Any(kv => stock(kv.Key) + 1e-9 < kv.Value * charges)) return null;
        var steps = new List<string>();
        var next = p;
        if (Compost == None && p.AutoCompost)
        {
            steps.Add("turn off Auto Compost");
            next = next with { AutoCompost = false };
        }
        if (Compost is not (null or None) && p.AutoPlant && (!p.AutoCompost || stock(Compost) < 1))
        {
            steps.Add("turn off Auto Plant");
            next = next with { AutoPlant = false };
        }
        if ((next.AutoPlant || next.AutoCompost) && p.Selected != Recipe)
        {
            steps.Add("select " + (CropName ?? itemName(Item)));
            next = next with { Selected = Recipe };
        }
        if (next.AutoCompost && Compost is not (null or None) && p.SelectedCompost != Compost)
        {
            steps.Add("select " + itemName(Compost));
            next = next with { SelectedCompost = Compost };
        }
        return steps.Count == 0 ? null : new(p.Plot, next, $"On {plotName}, {string.Join(" and ", steps)} before harvesting");
    }
}

internal sealed record PlotConfigured(string Plot, FarmingPlotSave Settings, string Label) : LaneEvent(Plot)
{
    public override EventKind Kind => EventKind.Decision;
}
