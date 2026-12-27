// SPDX-License-Identifier: MIT
namespace Melvor.Calc.Planning;

/// <summary>
/// Merged mode ("Run shared steps first"): the items two or more goals make (their shared gathering and processing) are
/// planned once, up front, sized for all of them, as goals of their own ahead of the plan's; the goals then take them
/// from the bank. This changes the order (levels gained earlier can speed later steps, fewer switches back and forth),
/// not by itself the work: the Planner shows the merged total next to the plain one only when they differ.
/// </summary>
public static class PlanMerge
{
    /// <summary>Goal id prefix of a merged shared-item goal; the rest is the item id.</summary>
    public const string Prefix = "shared:";

    /// <summary>
    /// Goals to run first, from a plain plan of <paramref name="goals"/>: one per item made by two or more goal keys
    /// (<paramref name="goalKey"/>: goal id → its tab), for the quantity all of them make, inputs before what they go
    /// into; not a goal's own target item. Each counts the bank (<paramref name="bank"/>, the plan's start) and its
    /// inputs come from it, so an item made first feeds the next; each takes the source any goal picked for the item.
    /// Empty: nothing shared.
    /// </summary>
    public static IReadOnlyList<PlanGoal> SharedFirst(IReadOnlyList<PlanGoal> goals, PlanResult plain, Func<string, string> goalKey,
        IReadOnlyDictionary<string, double> bank)
    {
        var targets = goals.OfType<ItemGoal>().Select(g => g.ItemId).ToHashSet(StringComparer.Ordinal);
        // A goal with "count bank" off is planned as if the bank were empty: what is made first can't feed it.
        var fromScratch = goals.Where(g => !UsesBank(g)).Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        const string Skip = "\0scratch";
        var made = PlanDemand.Demand(plain.Steps, id => fromScratch.Contains(id) ? Skip : goalKey(id))
            .Select(l => (l.ItemId, Shares: l.PerGoal.Where(kv => kv.Key != Skip && kv.Value.Make > 1e-9).Select(kv => kv.Value.Make).ToList()))
            .Where(l => !targets.Contains(l.ItemId) && l.Shares.Count >= 2)
            .ToDictionary(l => l.ItemId, l => l.Shares.Sum(), StringComparer.Ordinal);
        if (made.Count == 0) return [];
        var order = PlanTracking.Nodes(plain.Steps).Select(n => n.ItemId).OfType<string>().Where(made.ContainsKey)
            .Distinct(StringComparer.Ordinal).ToList();
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var g in goals)
            foreach (var (item, source) in g.Sources ?? new Dictionary<string, string>())
                sources.TryAdd(item, source);
        return order.Select(item => (PlanGoal)(new ItemGoal(Prefix + item, item,
            Math.Max(0, bank.GetValueOrDefault(item)) + Math.Ceiling(made[item] - 1e-6), UseBank: true)
        {
            Sources = sources.Count > 0 ? sources : null,
        })).ToList();
    }

    private static bool UsesBank(PlanGoal g) => g switch
    {
        ItemGoal i => i.UseBank,
        SkillLevelGoal l => l.UseBank,
        ActionGoal a => a.UseBank,
        TechniqueGoal t => t.UseBank,
        _ => true,
    };
}
