using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// Combat skills as world-model skills: a goal of Attack, Strength, Defence, Hitpoints, Ranged, Magic, Prayer or Slayer
/// trains at the best training spot (<see cref="IPlanRates.CombatXpPerHour"/>, searched once from the save's levels and
/// gear, as today's planner does), a row that gives XP to every skill the fight trains (<see cref="PlanRow.XpTo"/>), its
/// drops to the bank, takes its ammo, runes and potions, and eats food the loop picks (<see cref="PlanRow.Eats"/>).
/// </summary>
public static class WorldCombat
{
    /// <summary>The row variant of the same enemy with a loadout whose consumables the bank has.</summary>
    public const string Stocked = "stocked";

    public static readonly IReadOnlyList<(string Key, string Entity)> Skills =
    [
        ("attack", "MelvorBase:Attack"), ("strength", "MelvorBase:Strength"), ("defence", "MelvorBase:Defence"),
        ("hitpoints", "MelvorBase:Hitpoints"), ("ranged", "MelvorBase:Ranged"), ("magic", "MelvorBase:Magic"),
        ("prayer", "MelvorBase:Prayer"), ("slayer", "MelvorBase:Slayer"),
    ];

    public static string? Entity(string key) => Skills.FirstOrDefault(s => s.Key == key).Entity;

    public static string? Key(string entity) => Skills.FirstOrDefault(s => s.Entity == entity).Key;

    /// <summary>The training rows for one combat skill: the best spot, and the same enemy with what the bank has.</summary>
    public static IReadOnlyList<PlanRow> Rows(IPlanRates rates, string entity, IReadOnlyDictionary<string, double> xp)
    {
        if (rates.CombatXpPerHour([entity], xp, null, CancellationToken.None) is not { } spot) return [];
        var rows = new List<PlanRow>();
        if (Row(spot, entity, null) is { } plain) rows.Add(plain);
        if (spot.Stocked is { } stocked && Row(stocked, entity, Stocked) is { } alt) rows.Add(alt);
        return rows;
    }

    private static PlanRow? Row(PlanCombatSpot spot, string entity, string? variant)
    {
        double own = spot.XpPerHour.GetValueOrDefault(entity);
        if (!(own > 0)) return null;
        var others = spot.XpPerHour.Where(kv => kv.Key != entity && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        string name = (spot.Enemy ?? "Training spot") + (variant == Stocked ? " (with the bank's supplies)" : "");
        return new PlanRow("fight:" + entity, name, true, 0, own, 0,
            spot.Gives ?? new Dictionary<string, double>(), spot.Costs ?? new Dictionary<string, double>(), variant)
        {
            XpTo = others,
            Eats = spot.FoodHp is { PerHour: > 0 } f ? f : null,
        };
    }
}
