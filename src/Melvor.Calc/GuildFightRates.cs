// SPDX-License-Identifier: MIT
namespace Melvor.Calc;

/// <summary>Guild event rates per hour. Stuns count applications. All other values count HP.</summary>
public readonly record struct GuildFightRates(double AutoEat, double Lifesteal, double Bleed, double Stuns, double Ward)
{
    public static bool Supports(string? measure) => measure is "autoEat" or "lifesteal" or "bleed" or "stuns" or "ward";

    public double Rate(string measure) => measure switch
    {
        "autoEat" => AutoEat,
        "lifesteal" => Lifesteal,
        "bleed" => Bleed,
        "stuns" => Stuns,
        "ward" => Ward,
        _ => 0,
    };
}
