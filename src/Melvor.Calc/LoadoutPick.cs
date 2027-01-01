// SPDX-License-Identifier: MIT
using Melvor.Core.Progress;

namespace Melvor.Calc;

public sealed record LoadoutPick(string Stance, string? Spell, IReadOnlyDictionary<string, string> Equipment,
    IReadOnlyDictionary<string, string> Toolbelt, IReadOnlyList<string> Prayers, string? Imbuement, double EstimatedKph);

public static partial class CombatOptimizer
{
    internal static CombatSetupInput PickSetup(OptimizerInput input, LoadoutPick pick)
    {
        var mods = LoadoutModifiers(input.Data, input.BaseMods, pick.Equipment, pick.Toolbelt);
        var loadout = new CombatLoadout(pick.Equipment, pick.Stance, pick.Spell, pick.Prayers,
            input.Food, input.SlayerTask, input.SlayerTargets);
        var food = input.Food is null ? null : new CombatFood(input.Food, null, mods);
        return new CombatSetupInput(input.Data, input.Levels, loadout, mods, input.Enemy, input.Area,
            food, pick.Imbuement, Toolbelt: pick.Toolbelt, BigHitAt: input.BigHitAt);
    }

    internal static bool SpellUnlocked(OptimizerInput input, PlayerState player, LoadoutPick pick)
    {
        if (pick.Spell is null) return true;
        var spell = input.Data.Get("MagicSpell", pick.Spell);
        return spell is not null && (!spell.Json.TryGetProperty("UnlockRequirements", out var req) ||
            player.With(wornItems: pick.Equipment.Values.ToHashSet(), canEquip: _ => false).AllMet(req) == true);
    }
}
