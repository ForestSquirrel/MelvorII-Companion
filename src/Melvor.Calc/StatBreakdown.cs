// SPDX-License-Identifier: MIT
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>One computed stat with its inputs: base value, modifier totals and where they came from.</summary>
public sealed record StatBreakdown(string Name, double Value, string Formula, IReadOnlyList<ModifierPart> Parts);

/// <summary>A modifier total feeding a stat ("PercentInterval −15%") and its entries.</summary>
public sealed record ModifierPart(string Stat, double Total, IReadOnlyList<ModifierEntry> Counted, IReadOnlyList<ModifierEntry> Skipped)
{
    public static ModifierPart From(string stat, ModifierTotal t) => new(stat, t.Total, t.Counted, t.Skipped);
}
