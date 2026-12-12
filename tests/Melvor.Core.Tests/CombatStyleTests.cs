using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>The save's combat style for the top bar cat (GET /api/status combatStyle).</summary>
public class CombatStyleTests
{
    // The style comes from the equipped weapon's stance; any save has one (unarmed fights in a melee stance).
    [SaveFact]
    public void Live_save_has_a_combat_style_and_it_is_cached_per_read()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        using var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        var items = new ItemView(lk, watch);
        var combat = new CombatView(lk, new EnemyView(lk, items), watch);
        string? style = combat.CurrentStyle();
        Assert.Contains(style, new[] { "Melee", "Ranged", "Magic" });
        Assert.Same(style, combat.CurrentStyle());
    }

    [GameDataFact]
    public void No_save_gives_no_style()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var items = new ItemView(lk, null);
        Assert.Null(new CombatView(lk, new EnemyView(lk, items), null).CurrentStyle());
    }
}
