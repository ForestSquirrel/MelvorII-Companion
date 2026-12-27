// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>Equipment slots (from data), worn gear and loadouts (from the save), and every equippable item.</summary>
internal sealed class EquipmentView(Lookups lk, ItemView items, SaveWatcher? save)
{
    private IReadOnlyList<SlotDto>? _slots;

    /// <summary>For the save's unlocks (which slots are still locked).</summary>
    public Unlocks? Unlocks { get; set; }
    private IReadOnlyList<(string ItemId, string Type, List<string> Occupies, IReadOnlyList<StatDto> Stats)>? _equippable;

    private IReadOnlyList<SlotDto> Slots() => _slots ??= lk.Data.OfType("EquipmentSlot").Select(s =>
    {
        var j = s.Json;
        string fits = j.TryGetProperty("FitsType", out var f) && f.GetString() is { } x ? x : s.Id;
        int gx = 0, gy = 0;
        if (j.TryGetProperty("GridPosition", out var g) && g.ValueKind == JsonValueKind.Object)
        {
            gx = g.TryGetProperty("X", out var vx) ? vx.GetInt32() : 0;
            gy = g.TryGetProperty("Y", out var vy) ? vy.GetInt32() : 0;
        }
        return new SlotDto(s.Id, s.DisplayName ?? s.Id, fits, gx, gy);
    }).ToList();

    private IReadOnlyList<(string ItemId, string Type, List<string> Occupies, IReadOnlyList<StatDto> Stats)> Equippable() => _equippable ??= lk.Data.OfType("Item")
        .Select(i => (Item: i, Eq: i.Json.TryGetProperty("Capabilities", out var c) && c.TryGetProperty("MelvorBase:Equipment", out var eq) ? eq : default))
        .Where(x => x.Eq.ValueKind == JsonValueKind.Object)
        .Select(x =>
        {
            string type = x.Eq.TryGetProperty("Type", out var t) && t.GetString() is { } s ? s : "";
            var occ = x.Eq.TryGetProperty("OccupiesSlots", out var o) && o.ValueKind == JsonValueKind.Array
                ? o.EnumerateArray().Select(v => v.GetString()).OfType<string>().ToList() : [];
            var stats = x.Eq.TryGetProperty("Stats", out var sb) ? lk.Stats(sb) : [];
            return (x.Item.Id, type, occ, stats);
        }).ToList();

    private List<EquippedDto> Equipped(IEnumerable<EquippedSlot> slots) => slots
        .Where(s => s.ItemId is not null && lk.Data.Get("Item", s.ItemId) is not null)
        .Select(s => new EquippedDto(s.SlotId, items.Summary(lk.Data.Get("Item", s.ItemId!)!), s.Quantity, s.IsOccupied))
        .ToList();

    public EquipmentStateDto State()
    {
        var eq = save?.Current?.ReadEquipment();
        var state = Unlocks?.Current?.State;
        return new EquipmentStateDto(
            Slots().Select(s => lk.Data.Get("EquipmentSlot", s.Id) is { } o && lk.SlotLocked(o, state) is { } why ? s with { Locked = why } : s).ToList(),
            eq is null ? [] : Equipped(eq.Slots),
            Equippable().Select(e => new EquippableDto(items.Summary(lk.Data.Get("Item", e.ItemId)!), e.Type, e.Occupies, e.Stats)).ToList(),
            eq is null ? new Dictionary<string, IReadOnlyList<EquippedDto>>()
                : eq.Loadouts.ToDictionary(kv => lk.NameOf(kv.Key), kv => (IReadOnlyList<EquippedDto>)Equipped(kv.Value)));
    }
}
