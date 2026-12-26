using System.Runtime.CompilerServices;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>A potential way to acquire an item, using the same stable key as the Planner.</summary>
public sealed record WorldItemSourceDto(string Key, string Name, string Kind, bool Available, string? Reason = null, string? ItemName = null);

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
        foreach (var (id, open) in planner.DropEnemies(item))
            choices.Add(new(WorldSources.Enemy(id), $"{EnemyRef(id).Name} · Combat", "enemy", open,
                open ? null : "No accessible area for this enemy."));
        return [.. choices.DistinctBy(x => x.Key).OrderByDescending(x => x.Available)
            .ThenBy(x => x.Kind == "enemy").ThenBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal)];
    }

    private IReadOnlyDictionary<string, WorldItemSourceDto>? CheckSources(WorldPlanRequestDto req, SaveFile save)
    {
        if (req.Sources is null) return null;
        var selected = new Dictionary<string, WorldItemSourceDto>(StringComparer.Ordinal);
        foreach (var (id, key) in req.Sources)
        {
            var source = ItemSources(id, save).FirstOrDefault(s => s.Key == key);
            if (source is null)
                throw new InvalidOperationException($"The chosen source is unavailable for {ItemName(id)}. Select another source or clear the choice.");
            selected[id] = source with { ItemName = ItemName(id) };
        }
        return selected;
    }
}
