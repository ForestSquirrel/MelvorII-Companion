using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public class CombatCacheTests
{
    private static string Sig(params SlayerTask[] tasks)
    {
        var r = new CombatView.Resolved(new Dictionary<string, int>(), new CombatLoadout(new Dictionary<string, string>(), null, null, [], null), [],
            new ModifierSet(), new ModifierSet(), null, null, null)
        {
            SlayerTasks = tasks.GroupBy(t => t.EnemyId!).ToDictionary(g => g.Key, g => g.ToList()),
        };
        return CombatView.Signature(new CombatRequest(null, null, null, null, null), r, 0);
    }

    private static SlayerTask Task(string enemy, int progress, int length = 133) => new("MelvorBase:Hans", enemy, length, progress, false, false, []);

    [Fact]
    public void A_slayer_kill_keeps_the_all_enemies_result_cached()
    {
        // Every kill on task moves its count and the save is re-read every few seconds: that must not recompute every enemy.
        Assert.Equal(Sig(Task("MelvorBase:Wyvern", 71)), Sig(Task("MelvorBase:Wyvern", 72)));
        Assert.NotEqual(Sig(Task("MelvorBase:Wyvern", 72)), Sig(Task("MelvorBase:Wyvern", 133)));
        Assert.NotEqual(Sig(Task("MelvorBase:Wyvern", 0)), Sig(Task("MelvorBase:Drake", 0)));
        Assert.NotEqual(Sig(), Sig(Task("MelvorBase:Wyvern", 0)));
    }
}
