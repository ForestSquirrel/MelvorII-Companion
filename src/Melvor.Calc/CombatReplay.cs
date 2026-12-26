namespace Melvor.Calc;

/// <summary>Inputs for a fresh tick simulation of a measured fight, kept separate from its drop probabilities.</summary>
public sealed class CombatReplay
{
    internal CombatReplay(CombatSetupInput input, double eventsPerHour) => (Input, EventsPerHour) = (input, eventsPerHour);

    internal CombatSetupInput Input { get; }
    internal double EventsPerHour { get; }
    internal string? Ammo { get; init; }
    internal int PrayerActivation { get; init; }
    internal IReadOnlyList<string> Charges { get; init; } = [];
    internal IReadOnlyList<CombatCost> Runes { get; init; } = [];
    internal IReadOnlyList<CombatCost> ImbuementRunes { get; init; } = [];

    // The world may pay for healing with another meal. Keep one substitution so Following
    // can reuse its last measurement. The optimizer's base can already include the old food.
    private volatile CombatSetupInput? _alternate;
    internal CombatSetupInput? WithFood(string? itemId)
    {
        if (itemId is null || itemId == Input.Food?.ItemId) return Input;
        if (_alternate is { } cached && cached.Food?.ItemId == itemId) return cached;
        if (Input.Data.Get("Item", itemId) is not { } item) return null;
        var without = Input.PlayerMods.Filter(e => e.Source.Kind != "Food", e => e.Source.Kind != "Food");
        var setup = Input with
        {
            PlayerMods = SkillFood.With(without, item, CombatFight.Entity),
            Food = new CombatFood(itemId, null, without),
            Loadout = Input.Loadout with { FoodId = itemId },
        };
        _alternate = setup;
        return setup;
    }
}
