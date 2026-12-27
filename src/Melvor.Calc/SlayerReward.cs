// SPDX-License-Identifier: MIT
using Melvor.Core.Modifiers;

namespace Melvor.Calc;

/// <summary>
/// One point of progress at a particular master, before the double-progress roll.
/// Shared by the tick simulator and the world model. A final doubled kill pays both awards.
/// </summary>
public sealed record SlayerReward(string Master, double Xp, long Coins, double DoubleChance = 0, double LengthModifier = 0)
{
    internal static SlayerReward For(ModifierSet mods, string? master, int baseMaxHp)
    {
        const string stats = "MelvorBase:SlayerTasks";
        var local = new HashSet<string> { ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Tasks") };
        if (master is not null) local.Add($"Master={master}");
        var xpCtx = new HashSet<string> { ModifierSet.ComponentKey(CombatEngine.SlayerEntity, "Experience") };
        var coinCtx = new HashSet<string>(local) { $"Currency={CombatEngine.SlayerCoins}" };
        double xpFlat = mods.Query("MelvorBase:Experience", "FlatXPGained", xpCtx, local, "GlobalFlatXpGained").Total;
        double xpPct = mods.Query("MelvorBase:Experience", "PercentXPGained", xpCtx, local, "GlobalPercentXpGained").Total;
        double coinPct = mods.Query(stats, "PercentRewardCurrency", coinCtx).Total;
        double coinFlat = mods.Query(stats, "FlatRewardCurrency", coinCtx).Total;
        return new SlayerReward(master ?? "", (baseMaxHp / 8.0 + 4.0 + xpFlat) * (1 + xpPct),
            Math.Max(1L, (long)(0.1 * Math.Pow(baseMaxHp, 1.15) * (1 + coinPct) + coinFlat)),
            Math.Clamp(mods.Query(stats, "TaskDoublingChance", local).Total, 0, 1),
            mods.Query(stats, "PercentTaskLength", local).Total);
    }
}
