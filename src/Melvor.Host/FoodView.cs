namespace Melvor.Host;

/// <summary>
/// The Food workspace: every combat food ranked by HP restored per hour of making it from scratch — its whole production
/// chain at the save's levels (fish, then cook…), the same hours the Planner picks fight food by. Heal per item is
/// combat's, with the save's modifiers and food preservation (<see cref="CombatView.Foods"/>).
/// </summary>
internal sealed class FoodView(Lookups lk)
{
    public CombatView? Combat { get; set; }
    public CalcView? Calc { get; set; }
    public ItemView? Items { get; set; }

    public FoodListDto Get()
    {
        var foods = Combat?.Foods() ?? [];
        if (foods.Count == 0 || Items is null) return new FoodListDto([]);
        var hours = Items.UnitHoursFromScratch();
        var ways = Items.UnitWaysFromScratch();
        var rows = new List<FoodRowDto>();
        foreach (var f in foods)
        {
            double? h = hours.GetValueOrDefault(f.ItemId) is { } x && double.IsFinite(x) && x >= 0 ? x : null;
            var chain = h is null ? [] : Chain(f.ItemId, ways);
            rows.Add(new FoodRowDto(lk.Ref("Item", f.ItemId), f.Heal, f.Preservation, f.Hp, h, h is > 0 ? f.Hp / h : null, chain));
        }
        return new FoodListDto(rows);
    }

    /// <summary>The steps of the fastest way to make one item, raw materials first (an item met twice is one step).</summary>
    private List<FoodStepDto> Chain(string itemId, IReadOnlyDictionary<string, ItemView.UnitWay> ways)
    {
        var order = new List<string>();
        var qty = new Dictionary<string, double>(StringComparer.Ordinal);
        var onPath = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string id, double q, int depth)
        {
            if (depth > 12 || !ways.TryGetValue(id, out var way) || !onPath.Add(id)) return;
            try
            {
                foreach (var (input, perUnit) in way.Inputs) Visit(input, q * perUnit, depth + 1);
            }
            finally { onPath.Remove(id); }
            if (!qty.ContainsKey(id)) order.Add(id);
            qty[id] = qty.GetValueOrDefault(id) + q;
        }

        Visit(itemId, 1, 0);
        var steps = new List<FoodStepDto>();
        foreach (var id in order)
        {
            var way = ways[id];
            var group = lk.Skills.GroupOf(way.SourceType, way.SourceId);
            string action = way.Recipe?.Name ?? Calc?.Rate(way.SourceType, way.SourceId)?.Name ?? lk.NameOf(way.SourceType, way.SourceId);
            steps.Add(new FoodStepDto(lk.Ref("Item", id), group?.Name ?? way.SourceType, group?.Icon, action, qty[id], way.OwnHours * qty[id]));
        }
        return steps;
    }
}
