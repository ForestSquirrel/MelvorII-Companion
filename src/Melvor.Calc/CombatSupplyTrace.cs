// SPDX-License-Identifier: MIT
namespace Melvor.Calc;

/// <summary>New combat drops count even if spent on a later attack.</summary>
internal readonly record struct CombatDropTarget(string Item, int Quantity, int MaxStack)
{
    internal long MinimumKills => 1L + (Quantity - 1) / MaxStack;
    internal bool Reached(CombatTally tally) => tally.Drops.GetValueOrDefault(Item) >= Quantity;
}

/// <summary>
/// Minimum stock needed to make every payment on a single simulated path. A preserved
/// attack still needs its full cost on hand. Only loot already in the bank can be used.
/// </summary>
internal sealed class CombatSupplyTrace
{
    internal readonly record struct Need(long Gross, long Net, int Reserve = 0, bool Equip = false);
    private readonly Dictionary<string, Need> _peak = new(StringComparer.Ordinal);

    internal long Ticks { get; set; }
    internal long Kills { get; set; }
    internal bool Died { get; set; }
    internal Need For(string id) => _peak.GetValueOrDefault(id);

    internal void Runes(CombatTally tally, List<CombatCost> runes)
    {
        foreach (var r in runes) Check(tally, r.ItemId, r.Quantity);
    }

    internal void Check(CombatTally tally, string id, int quantity, bool food = false)
    {
        long required = (long)(food ? tally.FoodEaten : tally.Used.GetValueOrDefault(id)) + quantity;
        var peak = For(id);
        _peak[id] = new(Math.Max(peak.Gross, required), Math.Max(peak.Net, required - (long)tally.Drops.GetValueOrDefault(id)));
    }

    // Keep an active charge through the end of the fight. An equipped consumable
    // does not refill itself from bank drops. Prayer Points come from the wallet.
    internal void Keep(string id, double spent, int reserve, bool equip = false)
    {
        long amount = (long)spent + reserve;
        var peak = For(id);
        _peak[id] = new(Math.Max(peak.Gross, amount), Math.Max(equip ? peak.Gross : peak.Net, amount), reserve, equip);
    }
}
