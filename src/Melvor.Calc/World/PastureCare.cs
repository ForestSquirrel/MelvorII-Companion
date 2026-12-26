using Melvor.Calc.Planning;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

public sealed partial class SavedSupplies
{
    /// <summary>Suggest online repairs at the game's maintenance warning.</summary>
    public bool RepairPastures { get; init; }

    private EnclosureRepair? Quote(RanchingLandSave land) =>
        RepairPastures && land.Purchased && land.Enclosure is not null &&
        land.Animals.Count > 0 && land.Maintenance < .75 ? ranch.Repair(land) : null;

    // Repair one land at a time. A product order should never spend
    // the last log on an enclosure unrelated to that product. For XP,
    // all occupied enclosures with a production timer contribute.
    internal EnclosureRepair? NextRepair(LaneView view, string? item = null)
    {
        if (!RepairPastures || !view.Online || view.World.RanchClock?.Product is not { } tick) return null;
        var paid = Funded(view.World);
        foreach (var (id, land) in _herd.InOrder(paid))
        {
            if (land.Maintenance >= .75 || !land.Animals.Any(a =>
                (item is null || Producer(paid, id, a, item) is not null) &&
                (a.DiesAt is null || a.DiesAt >= tick || land.AutoBuy.Contains(a.Animal)))) continue;
            if (Quote(land) is { } repair && RanchLane.CanPay(paid, repair.Items, repair.Currencies)) return repair;
        }
        return null;
    }

    /// <summary>Absolute goals before this run, including stock already spent or protected.</summary>
    public Stuck? RepairShortfall(WorldSnapshot start, WorldSnapshot end, string item)
    {
        if (!RepairPastures || sources.GetValueOrDefault(item) != Pastures) return null;
        var paid = Funded(end);
        foreach (var (id, land) in _herd.InOrder(paid))
        {
            if (land.Maintenance > 0 || !land.Animals.Any(a => Producer(paid, id, a, item) is not null) ||
                Quote(land) is not { } repair) continue;
            List<string> missing = [];
            Dictionary<string, double> targets = [];
            bool excluded = false;
            foreach (var (key, cost) in repair.Items)
            {
                if (lists.Banned.Contains(key))
                {
                    excluded = true;
                    missing.Add($"{itemName(key)} is excluded");
                    continue;
                }
                double gap = Math.Ceiling(cost - paid.Stock(key) - 1e-9);
                if (gap <= 0) continue;
                missing.Add($"{gap:N0} × {itemName(key)}");
                targets[key] = Math.Ceiling(start.OwnedStock(key)) + gap;
            }
            foreach (var (key, cost) in repair.Currencies)
            {
                double gap = cost - paid.Currencies.GetValueOrDefault(key).Value;
                if (gap > 0) missing.Add($"{gap:N0} {(key == UnitCosts.Gold ? "GP" : itemName(key))}");
            }
            if (missing.Count > 0)
                return new Stuck($"{repair.Label}. Missing supplies · {string.Join(", ", missing)}.")
                    { StockTargets = !excluded && targets.Count > 0 ? targets : null };
        }
        return null;
    }
}
