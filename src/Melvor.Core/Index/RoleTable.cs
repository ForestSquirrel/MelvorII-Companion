// SPDX-License-Identifier: MIT
namespace Melvor.Core.Index;

/// <summary>Meaning of one edge pattern: its role and which object type the id refers to.</summary>
/// <remarks>
/// The target type must be explicit because ids repeat across types: the ArtisanRecipe and the Item
/// for a Stone Sword are both "MelvorBase:StoneSword".
/// </remarks>
public readonly record struct RoleEntry(EdgeRole Role, string TargetType, CostKind Cost = CostKind.PerAction);

/// <summary>How a consumed input relates to the action's output.</summary>
public enum CostKind
{
    /// <summary>Paid every time the action is done (ingredients, shop price, upgrade costs).</summary>
    PerAction,
    /// <summary>Paid once to unlock/build/buy (an animal, an enclosure, a plot, a quest step).</summary>
    OneTime,
    /// <summary>Ongoing feed/maintenance with no fixed ratio to the output (ranching food, treats).</summary>
    Upkeep,
    /// <summary>Optional fee for automating the action (Farming's farmhands are paid in Wine).</summary>
    Automation,
}

/// <summary>
/// Layer 2 of the reverse index: explicit semantics per edge pattern ("SourceType|Path", see
/// <see cref="RawEdge.Pattern"/>). New game content shows up as unclassified patterns in tests.
/// </summary>
public sealed class RoleTable(IReadOnlyDictionary<string, RoleEntry> entries)
{
    public IReadOnlyDictionary<string, RoleEntry> Entries { get; } = entries;

    public RoleEntry? Lookup(string pattern) => Entries.TryGetValue(pattern, out var e) ? e : null;

    public static RoleTable Default { get; } = new(RoleTableData.Entries);
}
