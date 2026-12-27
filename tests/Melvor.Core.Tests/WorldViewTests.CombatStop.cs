// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private sealed class CombatSaves : IDisposable
    {
        private readonly Guid _character = Guid.NewGuid();
        private readonly string _path = Path.GetTempFileName();
        private readonly SaveWatcher _watch;
        public WorldView View { get; }

        public CombatSaves(int hp = 990)
        {
            _watch = new SaveWatcher(() => _path);
            Load(0, hp);
            View = Setup(out _, source: _watch).View;
        }

        public void Load(int minute, int hp, int deaths = 2)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var combat = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(),
                ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(hp); }),
                ["Statistics"] = FormatTests.Region(w =>
                {
                    w.Write(1); w.Write("MelvorBase:CombatPlayerDeaths"); w.Write(sizeof(double)); w.Write((double)deaths);
                    for (int i = 0; i < 7; i++) w.Write(0);
                }),
            };
            File.WriteAllBytes(_path, ListSave(99, new() { ["MelvorBase:IronArrows"] = 100_000 },
                character: _character, timestamp: time, combat: combat));
            File.SetLastWriteTimeUtc(_path, time);
            _watch.Poll();
            Assert.Null(_watch.Error);
        }

        public WorldTrackDto Seen(int saves)
        {
            Assert.True(SpinWait.SpinUntil(() => View.Track().Saves == saves, TimeSpan.FromSeconds(15)));
            return View.Track();
        }

        public void Dispose()
        {
            _watch.Dispose();
            File.Delete(_path);
        }
    }

    private const string Slime = "MelvorBase:RainbowSlime";
    private static WorldPlanRequestDto SlimeKills(int kills) => new("kills", Enemy: Slime, Kills: kills, Loadout: new("none"));

    [GameDataFact]
    public void No_survivors_stops_a_fight_and_a_list_before_replacing_the_previous_tracker()
    {
        using var saves = new CombatSaves();
        var view = saves.View;
        var safe = Wait(view, view.Start(SlimeKills(5)));
        Assert.True(safe.Reached && safe.Tracking, safe.OutOfReach);
        Assert.InRange(safe.CombatRisk!.Deaths, 1, safe.CombatRisk.Samples - 1);
        var previous = view.Track();
        foreach (var request in new[] { SlimeKills(100), new WorldPlanRequestDto("sequence", Loadout: new("none"),
            Sequence: [Note("Check supplies"), new("kills", Enemy: Slime, Count: 100), Note("Sell the loot")]) })
        {
            var plan = Wait(view, view.Start(request));
            var risk = Assert.IsType<CombatRisk>(plan.CombatRisk);
            Assert.Equal(risk.Samples, risk.Deaths);
            Assert.Contains("ended in death", plan.OutOfReach);
            Assert.False(plan.Reached);
            Assert.False(plan.Tracking);
            Assert.Null(plan.Next);
            Assert.Null(plan.BestHours);
            Assert.Empty(plan.Stretches);
            Assert.Equal(previous, view.Track());
        }
    }

    [GameDataFact]
    public void Following_stops_on_a_recorded_combat_death_even_at_full_health_until_replanned()
    {
        using var saves = new CombatSaves();
        var view = saves.View;
        var run = Wait(view, view.Start(SlimeKills(5)));
        Assert.True(run.Tracking);
        saves.Load(1, 695);
        Assert.True(saves.Seen(1).Tracking);
        saves.Load(2, 990, deaths: 3);
        var stopped = saves.Seen(2);
        Assert.False(stopped.Tracking);
        Assert.Equal("stopped", stopped.Status);
        Assert.Contains("recorded a combat death", stopped.Why);
        Assert.Null(stopped.Next);
        Assert.Null(stopped.CombatFight);
        Assert.Null(stopped.PlanHours);
        saves.Load(3, 990, deaths: 3);
        Assert.Equal(stopped, view.Track());
        Assert.True(Wait(view, view.Start(SlimeKills(5))).Tracking);
        saves.Load(4, 990, deaths: 3);
        Assert.True(saves.Seen(1).Tracking);
    }

    [GameDataFact]
    public void Following_stops_when_new_saved_health_leaves_no_survivors()
    {
        using var saves = new CombatSaves();
        var view = saves.View;
        Assert.True(Wait(view, view.Start(SlimeKills(5))).Tracking);
        saves.Load(1, 1);
        var stopped = saves.Seen(1);
        var risk = Assert.IsType<CombatRisk>(stopped.CombatRisk);
        Assert.Equal(1, risk.StartHp);
        Assert.Equal(risk.Samples, risk.Deaths);
        Assert.Equal("stopped", stopped.Status);
        Assert.Null(stopped.CombatStep);
        Assert.Null(stopped.Next);
        view.StopTracking();
        Assert.Equal("none", view.Track().Status);
    }
}
