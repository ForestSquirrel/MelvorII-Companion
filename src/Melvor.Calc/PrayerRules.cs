// SPDX-License-Identifier: MIT
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Calc;

/// <summary>One active prayer charges on attack turns of exactly one combatant.</summary>
internal readonly record struct PrayerCharge(int Base, int Cost, bool OnPlayerTurn, double Preservation);

/// <summary>Active base cost, funding for one charge of each prayer, and measured rates.
/// SpendPrayerCurrency goals count base points even when the wallet charge is preserved.</summary>
public readonly record struct PrayerUsage(int BaseCost, int ActivationCost, double CreditPerHour, double SpentPerHour);

public static class PrayerRules
{
    public const string Points = "MelvorBase:PrayerPoints";
    public const string Slot = "MelvorBase:CombatPrayer";

    /// <summary>ItemBuryingStats.GetRewardPerBury truncates each item before multiplying by the stack.</summary>
    public static long BuryReward(GameObject item, ModifierSet mods)
    {
        if (!item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != System.Text.Json.JsonValueKind.Object
            || !caps.TryGetProperty("MelvorBase:Bury", out var bury) || !bury.TryGetProperty("CurrencyGain", out var gain)
            || ActionCtx.Str(gain, "Currency") != Points) return 0;
        var context = new HashSet<string>(StringComparer.Ordinal)
            { ModifierSet.ComponentKey("MelvorBase:Bank", "ItemBurying"), $"Item={item.Id}" };
        double Stat(string name) => mods.QueryTotal("MelvorBase:ItemBurying", name, context);
        return Math.Max(0, (long)(ActionCtx.Num(gain, "Quantity") * (1 + Stat("PercentReward")) + Stat("FlatReward")));
    }

    public static bool Unlocked(GameObject obj, PlayerState? state) =>
        state is null || !obj.Json.TryGetProperty("UnlockRequirements", out var req)
        || req.ValueKind != System.Text.Json.JsonValueKind.Array || state.AllMet(req) == true;

    public static int MaxBaseCost(GameData data, PlayerState state)
    {
        int slots = data.OfType("PrayerSlot").Count(p => ActionCtx.Str(p.Json, "FitsType") == Slot && Unlocked(p, state));
        return data.OfType("Prayer").Where(p => Unlocked(p, state)).Select(BaseCost).OrderDescending().Take(slots).Sum();
    }

    public static int BaseCost(GameObject prayer) =>
        ActionCtx.Str(prayer.Json, "FitsInSlot") == Slot
        && prayer.Json.TryGetProperty("Cost", out var cost) && ActionCtx.Str(cost, "Currency") == Points
        && prayer.Json.TryGetProperty("ConsumesOn", out var on) && ActionCtx.Str(on, "Type") == "MelvorBase:AttackTurn"
        && on.TryGetProperty("Data", out var data) && data.TryGetProperty("Character", out var character)
        && ActionCtx.Str(character, "Entity") == CombatFight.Entity && ActionCtx.Str(character, "Component") is "Player" or "Enemy"
        ? (int)ActionCtx.Num(cost, "Quantity") : 0;

    // PrayerStats.GetLocalContext/ModifyCost. Apply the percent before the flat modifier,
    // truncate once, then keep a minimum cost of one, including for a one-point prayer.
    internal static PrayerCharge Charge(GameObject prayer, ModifierSet mods)
    {
        int amount = BaseCost(prayer);
        if (amount <= 0) return default;
        var context = new HashSet<string>(StringComparer.Ordinal)
        {
            ModifierSet.ComponentKey(CombatFight.Entity, "Prayer"), $"Currency={Points}",
            $"SlotType={Slot}", $"Prayer={prayer.Id}",
        };
        double Stat(string name) => mods.QueryTotal("MelvorBase:Prayer", name, context);
        int cost = Math.Max(1, (int)(amount * (1 + Stat("PercentPrayerCost")) + Stat("FlatPrayerCost")));
        return new(amount, cost, CombatFight.PrayerOnPlayerTurn(prayer), Math.Clamp(Stat("CostPreservationChance"), 0, 1));
    }
}
