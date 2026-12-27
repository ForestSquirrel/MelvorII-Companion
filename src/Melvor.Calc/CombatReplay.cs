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

    // A turn checks ammo and the spell before preservation, then pays
    // for the imbuement from the remaining bank. A shared rune must cover
    // both costs so this setup keeps its bonuses even on an unlucky cast.
    private volatile IReadOnlyDictionary<string, double>? _firstAttack;
    public IReadOnlyDictionary<string, double>? FirstAttack
    {
        get
        {
            if (_firstAttack is { } ready) return ready;
            if (Ammo is null && Runes.Count == 0 && ImbuementRunes.Count == 0) return null;
            var inputs = new Dictionary<string, double>(StringComparer.Ordinal);
            if (Ammo is { } ammo) inputs[ammo] = 1;
            foreach (var cost in Runes.Concat(ImbuementRunes))
                if (cost.Quantity > 0) inputs[cost.ItemId] = inputs.GetValueOrDefault(cost.ItemId) + cost.Quantity;
            return _firstAttack = inputs;
        }
    }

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
