// SPDX-License-Identifier: MIT
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class ExperienceTableTests
{
    /// <summary>The game's curve, summed directly (the reference the table must match).</summary>
    private static double Reference(int level)
    {
        double sum = 0;
        for (int i = 1; i < level; i++) sum += Math.Floor(i + 300 * Math.Pow(2, i / 7.0));
        return level < 1 ? 0 : Math.Floor(0.25 * sum);
    }

    [Fact]
    public void Table_matches_the_curve_and_levels_match_a_linear_scan()
    {
        for (int l = 0; l <= 250; l++) Assert.Equal(Reference(l), ExperienceTable.XpForLevel(l));
        Assert.Equal(83, ExperienceTable.XpForLevel(2));
        Assert.Equal(13_034_431, ExperienceTable.XpForLevel(99));
        var rng = new Random(7);
        foreach (int cap in new[] { 1, 2, 99, 120, 200, 230 })
            for (int k = 0; k < 2000; k++)
            {
                int near = rng.Next(1, Math.Min(cap, 199) + 2);
                double xp = k % 3 == 0 ? Reference(near) : k % 3 == 1 ? Reference(near) - 1e-6 : rng.NextDouble() * Reference(Math.Min(cap + 1, 230));
                int linear = 1;
                while (linear < cap && xp >= Reference(linear + 1)) linear++;
                Assert.Equal(linear, ExperienceTable.LevelFromXp(xp, cap));
            }
        Assert.Equal(1, ExperienceTable.LevelFromXp(-5));
    }
}
