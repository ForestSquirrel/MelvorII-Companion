// SPDX-License-Identifier: MIT
using System.Globalization;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// The save's pastures as the Planner rates them: each kind of animal on a pasture with the save's care (hunger, safety,
/// satisfaction, treats given; averaged over that kind), one Ranching calculator row per animal, times how many there are.
/// </summary>
internal static class RanchPastures
{
    /// <summary>The Ranching calculator's options for one kind of animal on a pasture: the save's care, averaged.</summary>
    public static Dictionary<string, string> AnimalOptions(IReadOnlyList<RanchingAnimalSave> group)
    {
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        return new Dictionary<string, string>
        {
            ["treats"] = ((int)Math.Round(group.Average(a => a.TreatsGiven.Count))).ToString(CultureInfo.InvariantCulture),
            ["hunger"] = F(group.Average(a => a.Hunger)), ["safety"] = F(group.Average(a => a.Safety)),
            ["satisfaction"] = F(group.Average(a => a.Satisfaction)),
        };
    }

    /// <summary>The pastures that hold animals in an enclosure.</summary>
    public static IReadOnlyList<RanchingLandSave> Lands(SaveFile? save) =>
        save?.ReadRanching().Where(l => l.Enclosure is not null && l.Animals.Count > 0).ToList() ?? [];

    /// <summary>Items per hour from every pasture together (item id → per hour), at the save's levels.</summary>
    public static Dictionary<string, double> GivesPerHour(CalcView calc, SaveFile? save, PlayerState? state)
    {
        var gives = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var land in Lands(save))
            foreach (var kind in land.Animals.GroupBy(a => a.Animal, StringComparer.Ordinal))
            {
                var opts = AnimalOptions(kind.ToList()).ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.Ordinal);
                if (calc.Table("ranching", opts, state)?.Rows.FirstOrDefault(r => r.Id == kind.Key) is not { } row) continue;
                int n = kind.Count();
                foreach (var i in row.Items.Where(i => i.Item.Type == "Item" && i.PerHour > 0))
                    gives[i.Item.Id] = gives.GetValueOrDefault(i.Item.Id) + i.PerHour * n;
            }
        return gives;
    }
}
