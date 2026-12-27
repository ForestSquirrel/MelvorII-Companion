// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class ObservedAuroraTests
{
    private const string Skill = Mining.Entity;
    private static readonly RareEventsState Active = new(Skill, "MelvorBase:MiningAurora", true, 153, true, 3600, 2370);
    private static readonly WorldSnapshot Start = new()
    {
        Time = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc),
        Auroras = WorldSnapshot.Empty<RareEventsState>().Add(Skill, Active),
    };

    private sealed class Rates(bool observe = false) : IWorldRates
    {
        public string SkillEntity(string key) => Skill;
        public int TechniqueCap(string id) => 1;
        public IWorldRates ForObservation(string entity, HuntingActivity? hunting = null) => new Rates(true);
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key)
        {
            double xp = observe && ObservedAurora.From(w, Skill) is not null ? 200 : 100;
            return [new PlanRow("mine", "Mine", true, 1, xp, 100, new Dictionary<string, double>(), new Dictionary<string, double>())];
        }
    }

    private static ProgressCheck Replay(WorldSnapshot first, double offline, double online, double xp)
    {
        // Only training time spends charges. The player can leave the game idle for the rest of the day.
        var to = first with
        {
            Time = first.Time.AddDays(1),
            Xp = first.Xp.Add(Skill, new Flow(xp)),
            Statistics = WorldSnapshot.Empty<double>().Add(Skill + "OnlineTimeSpent", online * 3.6e6)
                .Add(Skill + "OfflineTimeSpent", offline * 3.6e6),
        };
        return ProgressCheck.Of(first, to, new Rates(), "mining", "mine", null)!;
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(2, 4)]
    [InlineData(0, 6)]
    public void The_bonus_expires_after_the_partial_charge_and_the_remaining_full_charges(double offline, double online)
    {
        const double active = 9159.5 / 3600;
        var check = Replay(Start, offline, online, 600 + active * 100);
        var expiry = Assert.Single(check.Run.Events, e => e.Touched.Contains(WorldInput.Auroras));
        Assert.Equal(active, expiry.Hours, 9);
        Assert.Equal(EventKind.RateChange, expiry.Event.Kind);
        Assert.Equal(600 + active * 100, check.Flows.Single().Predicted, 8);
        Assert.Empty(check.Run.End.Auroras);
        Assert.Equal(Active, Start.Auroras[Skill]);
        Assert.Equal(100, new Rates().Rows(Start, "mining")[0].XpPerHour);
    }

    [Fact]
    public void A_held_or_paused_event_never_activates_and_idle_time_does_not_spend_charges()
    {
        var held = Start with { Auroras = Start.Auroras.SetItem(Skill, Active with { IsActivated = false }) };
        Assert.Null(ObservedAurora.From(held, Skill));
        Assert.Null(ObservedAurora.From(Start, "MelvorBase:Fishing"));
        Assert.Equal(400, Replay(held, 4, 0, 400).Flows.Single().Predicted, 8);
        Assert.Equal(200, Replay(Start, 1, 0, 200).Flows.Single().Predicted, 8);
        Assert.NotEqual(Start.Hash, held.Hash);
    }

    [GameDataFact]
    public void Mining_aurora_changes_interval_xp_and_yield_without_mutating_the_base_modifiers()
    {
        var data = TestEnv.Data;
        var ev = AuroraRules.For(data, Skill)!;
        Assert.Equal(Active.EventId, ev.Id);
        var recipe = data.Get("MiningRecipe", "MelvorBase:PureEssence")!;
        var mods = new ModifierSet();
        var plain = Mining.Calculate(data, recipe, mods, 89);
        var active = Mining.Calculate(data, recipe, AuroraRules.Apply(ev, mods), 89);
        Assert.Equal(Math.Floor(0.97 * plain.IntervalMs), active.IntervalMs);
        Assert.Equal(plain.XpPerRock * 1.03, active.XpPerRock, 8);
        Assert.Equal(plain.OrePerRock * 1.02, active.OrePerRock, 8);
        Assert.Empty(mods.Entries);
    }
}
