using System.Text.Json;
using Melvor.Core.Data;

namespace Melvor.Host;

/// <summary>
/// The Money making workspace: every unlocked way to make GP per hour, split into raw currency
/// (Thieving, combat drops) and selling (items × their shop price). Revenue only — nothing is
/// subtracted for what you spend or use along the way, and the bank is not required.
/// </summary>
internal sealed class MoneyView(Lookups lk)
{
    public CalcView? Calc { get; set; }
    public CombatView? Combat { get; set; }

    private GameData Data => lk.Data;
    private const string GoldPieces = "MelvorBase:GoldPieces";

    public MoneyDto Get()
    {
        var rows = new List<MoneyRowDto>();

        // Skilling calculators: raw currency (Thieving) and items × sell price.
        if (Calc is not null)
            foreach (var skill in Calc.List())
            {
                var table = Calc.Table(skill.Key, new Dictionary<string, string?>());
                if (table is null) continue;
                foreach (var r in table.Rows.Where(r => r.Unlocked))
                {
                    double raw = r.Values.TryGetValue("gp", out var gp) ? gp ?? 0 : 0;
                    double sell = r.Items.Sum(i => SellGp(i.Item.Id) * i.PerHour);
                    if (raw <= 0 && sell <= 0) continue;
                    rows.Add(new MoneyRowDto(r.Id, r.Name, r.Icon, skill.Name, r.Group, raw, sell));
                }
            }

        // Combat: the current loadout's GP and item drops per enemy.
        if (Combat is not null)
            try
            {
                var combat = Combat.Compute(new CombatRequest(null, null, null, null, null));
                foreach (var e in combat.Enemies)
                {
                    double raw = e.Values.TryGetValue("gp", out var gp) ? gp ?? 0 : 0;
                    double sell = e.Drops.Sum(d => SellGp(d.Item.Id) * d.PerHour);
                    if (raw <= 0 && sell <= 0) continue;
                    rows.Add(new MoneyRowDto(e.Id, e.Name, e.Icon, "Combat", e.Area, raw, sell));
                }
            }
            catch { /* combat needs a save; skip when there isn't one */ }

        return new MoneyDto(rows);
    }

    /// <summary>The GP a shop pays for one item (only Gold Pieces; other currencies don't count).</summary>
    private double SellGp(string itemId)
    {
        if (Data.Get("Item", itemId) is not { } item
            || !item.Json.TryGetProperty("SellsFor", out var p) || p.ValueKind != JsonValueKind.Object) return 0;
        if (!p.TryGetProperty("Currency", out var c) || c.GetString() != GoldPieces) return 0;
        return p.TryGetProperty("Quantity", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetDouble() : 0;
    }
}
