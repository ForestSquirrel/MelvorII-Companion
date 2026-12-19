using System.Text.Json;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

/// <summary>World model Phase 2: the calculators read their side inputs from a snapshot, so a changed snapshot is a what-if.</summary>
public class WorldRatesTests
{
    private static (CalcView Calc, SaveWatcher Watch) Setup()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var watch = new SaveWatcher(() => TestEnv.NewestSave, TimeSpan.FromHours(1));
        watch.Poll();
        return (new CalcView(lk, watch), watch);
    }

    private static readonly Dictionary<string, string?> None = [];

    [SaveFact]
    public void The_live_snapshot_passed_explicitly_gives_the_same_tables()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            foreach (var (key, _) in CalcView.SkillKeys)
                Assert.Equal(JsonSerializer.Serialize(calc.Table(key, None)), JsonSerializer.Serialize(calc.Table(key, None, world: live)));
        }
        finally { watch.Dispose(); }
    }

    [SaveFact]
    public void Levels_in_a_what_if_snapshot_change_the_table()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            const string wc = "MelvorBase:Woodcutting";
            double xp99 = ExperienceTable.XpForLevel(99);
            var what = live with { Xp = live.Xp.SetItem(wc, new Flow(xp99)) };
            var t = calc.Table("woodcutting", None, world: what)!;
            Assert.Equal(99, t.Level);
            Assert.All(t.Rows.Where(r => r.LevelRequired <= 99 && r.Requirement is null), r => Assert.True(r.Unlocked, r.Name));
            Assert.Equal(ExperienceTable.LevelFromXp(live.Xp.GetValueOrDefault(wc).Value), calc.Table("woodcutting", None)!.Level); // live unchanged
        }
        finally { watch.Dispose(); }
    }

    [SaveFact]
    public void A_tool_added_in_a_snapshot_matches_the_toolbelt_option()
    {
        var (calc, watch) = Setup();
        try
        {
            var live = calc.Live!;
            const string entity = "MelvorBase:Woodcutting";
            // A woodcutting row's numbers with an empty probe slot either way: snapshot path vs the UI's "tb:" option path.
            var viaOption = calc.Table("woodcutting", new Dictionary<string, string?> { ["tb:WmProbe"] = "none" })!;
            var viaWorld = calc.Table("woodcutting", None, world: live.WithToolbelt(entity, new Dictionary<string, string?> { ["WmProbe"] = null }))!;
            Assert.Equal(viaOption.Rows.Select(r => (r.Id, r.Values.GetValueOrDefault("xp"))), viaWorld.Rows.Select(r => (r.Id, r.Values.GetValueOrDefault("xp"))));
        }
        finally { watch.Dispose(); }
    }
}
