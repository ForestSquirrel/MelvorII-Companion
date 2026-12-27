// SPDX-License-Identifier: MIT
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string Regular = "MelvorBase:Geode", Scorched = "MelvorBase:ScorchedGeode", Dust = "MelvorBase:GeodeDust";

    [GameDataFact]
    public void An_item_goal_can_open_both_kinds_of_geode_and_preserves_locks_and_explicit_sources()
    {
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [Regular] = 1, [Scorched] = 1 },
            locked: new HashSet<string> { Scorched }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("item", Item: Dust, Quantity: 110);
        var result = Wait(w, w.Start(req));
        Assert.True(result.Reached && result.Tracking, result.OutOfReach);
        Assert.Equal(0, result.BestHours);
        Assert.Equal(2, result.Stretches.Count);
        Assert.All(result.Stretches, t =>
        {
            Assert.Equal("get", t.Kind);
            Assert.Equal(1, t.Production!.Actions);
            Assert.True(t.Production.Main && t.Production.Conversion);
        });
        Assert.Equal(110, result.Stretches.Sum(t => t.Production!.Products.Single(p => p.Item.Id == Dust).Quantity));
        Assert.Equal(0, w.Track().PlanHours);

        foreach (var constrained in new[]
        {
            req with { ProtectLocked = true },
            req with { Keep = new Dictionary<string, long> { [Scorched] = 1 } },
            req with { Sources = Via(Dust, "open:" + Regular) },
            req with { Blacklist = [Scorched] },
        })
        {
            var paid = Wait(w, w.Start(constrained));
            Assert.True(paid.BestHours > 0 || !paid.Reached, paid.OutOfReach);
            Assert.DoesNotContain(paid.Stretches, t => t.RowId == "open:" + Scorched);
        }
    }

    [GameDataFact]
    public void Equal_time_item_routes_choose_the_less_expensive_whole_batches_and_leave_stock_for_later_goals()
    {
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [Regular] = 15, [Scorched] = 2 }));
        var (w, _) = Setup(out _, source: watch);
        var small = Wait(w, w.Start(new("item", Item: Dust, Quantity: 10)));
        Assert.Equal("open:" + Regular, Assert.Single(small.Stretches).RowId);
        var large = Wait(w, w.Start(new("sequence", Sequence: [Have(Dust, 100), Have(Regular, 15)])));
        Assert.True(large.Reached && large.Tracking, large.OutOfReach);
        Assert.Equal("open:" + Scorched, Assert.Single(large.Stretches).RowId);
        Assert.Equal(0, large.Parts![1].Hours);
        Assert.Equal(15, large.Parts[1].Production!.Done);
    }

    [GameDataFact]
    public void Following_reprices_stored_recipes_on_handoff_and_rechecks_after_the_first_opening()
    {
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int regular, int scorched, int dust)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var bank = new Dictionary<string, int> { [Regular] = regular, [Scorched] = scorched, [Dust] = dust };
            File.WriteAllBytes(path, ListSave(95, bank, character: character, timestamp: time));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 15, 0, 0);
            var (w, _) = Setup(out _, source: watch);
            WorldTrackDto Seen(int count)
            {
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == count, TimeSpan.FromSeconds(20)));
                return w.Track();
            }

            var request = new WorldPlanRequestDto("sequence", Sequence: [Note("Check bank"), Have(Dust, 110), Have(Regular, 14)]);
            var preview = Wait(w, w.Start(request));
            Assert.True(preview.Reached && preview.Tracking);
            Assert.True(preview.Parts![2].Hours > 0);
            Load(1, 15, 1, 0);
            var resumed = w.CompleteNote(Seen(1).NoteId!.Value);
            Assert.Contains(resumed.Next, new[] { "Open Scorched Geode (1×)", "Open Geode (1×)" });
            Load(2, 14, 0, 110);
            Assert.Equal("complete", Seen(2).Status);

            Load(3, 1, 1, 0);
            var together = Wait(w, w.Start(new("item", Item: Dust, Quantity: 110)));
            Assert.True(together.Tracking && together.Reached);
            var opens = together.Stretches;
            Assert.Equal(2, opens.Count);
            bool usedSmall = opens[0].RowId == "open:" + Regular;
            Load(4, usedSmall ? 0 : 1, usedSmall ? 1 : 0, usedSmall ? 10 : 100);
            var halfway = Seen(1);
            Assert.Equal(usedSmall ? 10 : 100, halfway.Production!.Done);
            Assert.Equal(opens[1].Name, halfway.Next);
            Load(5, 0, 0, 110);
            Assert.Equal("complete", Seen(2).Status);
        }
        finally { File.Delete(path); }
    }
}
