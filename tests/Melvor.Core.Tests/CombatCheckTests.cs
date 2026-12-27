// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Xunit;

namespace Melvor.Core.Tests;

public class CombatCheckTests
{
    private const string Combat = "MelvorBase:Combat", Hp = "MelvorBase:Hitpoints", Magic = "MelvorBase:Magic";
    private const string Enemy = "T:Golem", Key = WorldCombat.EnemyPrefix + Enemy;
    private static readonly DateTime Start = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static readonly ObservedFight Fight = new(new PlanRow(Key, "Golem", true, 0, 100, 10,
        new Dictionary<string, double> { ["ore"] = 20 }, new Dictionary<string, double> { ["rune"] = 30 })
    {
        EnemyId = Enemy,
        XpTo = new Dictionary<string, double> { [Magic] = 300 },
    }, "pie", 5, 0);

    private sealed class Rates : IWorldRates
    {
        public string? SkillEntity(string key) => WorldCombat.Entity(key);
        public int TechniqueCap(string t) => 1;
        public IReadOnlyList<PlanRow> Rows(WorldSnapshot w, string key) => key == Key || WorldCombat.DropOf(key) == "ore" ? [Fight.Row] :
            [Fight.Row with { RowId = "fight:" + Magic, XpPerHour = 300, XpTo = new Dictionary<string, double> { [Hp] = 100 } }];
    }

    private static Observation At(double hour, int kills, string enemy = Enemy, bool paused = false, double offline = 0)
    {
        var world = new WorldSnapshot
        {
            Time = Start.AddHours(hour),
            Xp = WorldSnapshot.Empty<Flow>().Add(Hp, new Flow(10 * kills)).Add(Magic, new Flow(30 * kills)),
            Bank = WorldSnapshot.Empty<Flow>().Add("rune", new Flow(1000 - 3 * kills)),
            Statistics = WorldSnapshot.Empty<double>()
                .Add(Combat + "OnlineTimeSpent", (hour - offline) * 3.6e6)
                .Add(Combat + "OfflineTimeSpent", offline * 3.6e6)
                .Add(Combat + "EnemyKilled|" + Enemy, 700 + kills)
                .Add(Combat + "ItemGained|ore", 100 + 2 * kills)
                .Add(Combat + "FoodItemEaten|pie", 33 + kills / 2)
                .Add(Combat + "ItemUsed|rune", 100 + 3 * kills),
        };
        return new Observation(world, Combat, WorldCombat.EnemyPrefix + enemy)
            { Combat = new CombatActivity("T:Area", enemy, null, paused) };
    }

    [GameDataFact]
    public void Replay_uses_the_active_prayer_including_a_buffered_previous_choice()
    {
        const string guard = "MelvorBase:Guard", strength = "MelvorBase:Strength", boost = "MelvorBase:Empowerment";
        var choices = new Dictionary<string, (string?, int, string?)>
        {
            ["one"] = (guard, 0, guard),
            ["two"] = (strength, 2, boost),
        };
        var save = SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave(prayers: choices)));
        var world = WorldSnapshot.FromSave(save, TestEnv.Data);
        Assert.Equal([guard, strength], world.Prayers.Values);
        Assert.Equal([boost], world.ActiveLoadout(TestEnv.Data).Prayers);
        choices["one"] = (guard, 1, guard);
        choices["two"] = (strength, 1, strength);
        var changed = SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave(prayers: choices)));
        var after = WorldSnapshot.FromSave(changed, TestEnv.Data);
        Assert.Equal(world.Prayers, after.Prayers);
        Assert.Equal([guard, strength], after.ActiveLoadout(TestEnv.Data).Prayers);
        Assert.NotEqual(world.Hash, after.Hash);
        Assert.NotEqual(CombatObservations.Setup(world), CombatObservations.Setup(after));
        Assert.NotEqual(DeclaredInputs.Key(world, [WorldInput.Prayers]), DeclaredInputs.Key(after, [WorldInput.Prayers]));
    }

    [Fact]
    public void Prayer_charges_are_checked_against_the_fights_consumption_even_if_the_wallet_grew()
    {
        Observation WithSpent(Observation observed, int spent, int stock) => observed with
        {
            World = observed.World with
            {
                Statistics = observed.World.Statistics.Add(Combat + "PrayerTotalCurrencyConsumed|" + PrayerRules.Points, spent),
                Currencies = observed.World.Currencies.Add(PrayerRules.Points, new Flow(stock)),
            },
        };
        var prayer = Fight with { Row = WorldCombat.WithPrayers(Fight.Row, new(14, 8, 1400, 800)) };
        var a = WithSpent(At(0, 0), 4000, 800);
        var b = WithSpent(At(1, 10), 4800, 1500);
        var paid = Assert.Single(CombatCheck.Of(a, b, prayer)!.Flows, f => f.Key == PrayerRules.Points);
        Assert.Equal(800, paid.Predicted);
        Assert.Equal(800, paid.Observed);
        Assert.True(paid.Within);
    }

    private static PlanTracker Tracker(int kills = 20, bool level = false, ObservedFight? actual = null) =>
        new(new Rates(), new AnyUpgrades(), level ? "magic" : Key,
            level ? new WorldGoal.Xp(Magic, 600) : new WorldGoal.Actions(kills), new FastestPolicy(),
            new TrackerOptions { Fight = (_, _) => actual ?? Fight });

    [Fact]
    public void Combat_loot_survives_spending_gaps_repeated_saves_and_changing_the_enemy()
    {
        var tracker = new PlanTracker(new Rates(), new AnyUpgrades(), WorldCombat.DropPrefix + "ore",
            new WorldGoal.Made("ore", 40), new RunnablePolicy(), new TrackerOptions { Fight = (_, _) => Fight });
        var initial = At(0, 0);
        Assert.Equal(2, tracker.Adopt(initial with { World = initial.World with
            { Bank = initial.World.Bank.Add("ore", new Flow(200)) } }, []).PlanHours, 6);
        Assert.Equal(0, tracker.DropsDone);
        Assert.Null(tracker.TargetKills);

        // All 200 previously owned and all 20 new ore have been spent.
        var spent = At(1, 10, offline: 0.9);
        var first = tracker.Observe(spent);
        Assert.True(first.Silent, string.Join(", ", first.Interrupts));
        Assert.Equal(20, tracker.DropsDone);
        Assert.Equal(1, first.PlanHours, 6);
        Assert.Equal(1, tracker.Observe(spent).PlanHours, 6);
        Assert.Equal(20, tracker.DropsDone);

        var other = At(1.5, 10, "T:Drake");
        var changed = tracker.Observe(other with { World = other.World with
        {
            Bank = other.World.Bank.Add("ore", new Flow(500)),
            Statistics = other.World.Statistics.SetItem(Combat + "ItemGained|ore", 125),
        } });
        Assert.True(changed.Replanned);
        Assert.Equal(25, tracker.DropsDone);
        Assert.Equal(0.75, changed.PlanHours, 6);
        Assert.False(tracker.Complete);

        var done = tracker.Observe(new Observation(At(2, 22).World, null, null));
        Assert.True(tracker.Complete);
        Assert.Equal(40, tracker.TargetDrops);
        Assert.Equal(40, tracker.DropsDone);
        Assert.Equal(0, done.PlanHours);
        Assert.Equal("done", done.Next);
        Assert.True(done.Has(InterruptKind.Milestone));
        Assert.False(done.Has(InterruptKind.Deviation));
        Assert.Equal(1, tracker.Searches);
    }

    [Fact]
    public void Bank_gains_from_other_skills_cannot_complete_a_combat_drop_goal()
    {
        var tracker = new PlanTracker(new Rates(), new AnyUpgrades(), WorldCombat.DropPrefix + "ore",
            new WorldGoal.Made("ore", 1), new RunnablePolicy());
        var start = At(0, 0).World;
        var w = start with { Statistics = start.Statistics.Remove(Combat + "ItemGained|ore") };
        tracker.Adopt(new Observation(w, null, null), []);
        var later = w with { Time = w.Time.AddMinutes(1), Bank = w.Bank.Add("ore", new Flow(1000)) };
        tracker.Observe(new Observation(later, "MelvorBase:Mining", "mine"));
        Assert.False(tracker.Complete);
        Assert.Equal(0, tracker.DropsDone);
        tracker.Observe(new Observation(later with { Time = later.Time.AddMinutes(1),
            Statistics = later.Statistics.Add(Combat + "ItemGained|ore", 1) }, null, null));
        Assert.True(tracker.Complete);
    }

    [Fact]
    public void The_first_save_is_the_kill_baseline_across_gaps_and_replanning()
    {
        var t = Tracker();
        Assert.Equal(2, t.Adopt(At(0, 0), []).PlanHours, 6);
        Assert.Equal(0, t.KillsDone);
        var first = t.Observe(At(1, 10, offline: 0.9));
        Assert.False(first.Replanned);
        Assert.True(first.Silent, string.Join(", ", first.Interrupts));
        Assert.Equal(1, first.PlanHours, 6);
        Assert.Equal(10, t.KillsDone);

        var away = At(2, 10, "T:Drake");
        var dev = t.Observe(away with { World = away.World with
            { Statistics = away.World.Statistics.Add(Combat + "EnemyKilled|T:Drake", 100) } });
        Assert.True(dev.Has(InterruptKind.Deviation));
        Assert.True(dev.Replanned);
        Assert.Equal(1, dev.PlanHours, 6);
        Assert.False(t.Observe(At(2.1, 10, "T:Drake")).Replanned);
        Assert.Equal(10, t.KillsDone);
        Assert.True(t.Observe(At(2.2, 12)).Has(InterruptKind.Milestone));
        Assert.Equal(12, t.KillsDone);
        var complete = t.Observe(new Observation(At(3.2, 22).World, null, null));
        Assert.True(t.Complete);
        Assert.Equal(t.TargetKills, t.KillsDone);
        Assert.Equal("done", complete.Next);
        Assert.Equal(0, complete.PlanHours);
        Assert.True(complete.Has(InterruptKind.Milestone));
        Assert.False(complete.Has(InterruptKind.Deviation));
        Assert.False(t.Observe(At(4, 25)).Has(InterruptKind.Milestone));
        Assert.Equal(1, t.Searches);
    }

    [Fact]
    public void Training_compares_the_enemy_and_the_skill_the_loadout_earns()
    {
        var t = Tracker(level: true);
        t.Start(At(0, 0));
        Assert.False(t.Observe(At(0.5, 5)).Has(InterruptKind.Deviation));
        Assert.True(t.Observe(At(1, 10, paused: true)).Replanned);
        Assert.False(t.Observe(At(1.1, 10, paused: true)).Replanned);
        Assert.True(t.Observe(At(1.2, 10, "T:Drake")).Replanned);
        Assert.True(t.Observe(At(1.3, 10)).Has(InterruptKind.Milestone));
        Assert.Equal("done", t.Observe(At(2.3, 20)).Next);
        Assert.True(t.Complete);
        Assert.Null(t.KillsDone);

        var wrong = Tracker(level: true, actual: Fight with { Row = Fight.Row with { XpTo = null } });
        wrong.Start(At(0, 0));
        var s = wrong.Observe(At(0.001, 0));
        Assert.Contains(s.Interrupts, i => i.Kind == InterruptKind.Deviation && i.What.Contains("no Magic XP", StringComparison.Ordinal));
    }

    [Fact]
    public void Checks_split_online_and_offline_time_and_use_counters_after_loot_is_spent()
    {
        var a = At(0, 0);
        var b = At(1, 10, offline: 0.75);
        var check = CombatCheck.Of(a, b, Fight)!;
        Assert.Equal(new TimeSpent(0.25, 0.75), check.Spent);
        Assert.All(check.Flows, f => Assert.True(f.Within));
        Assert.Contains(check.Flows, f => f.Section == "drop" && f.Observed == 20);
        Assert.Contains(check.Flows, f => f.Section == "used" && f.Observed == 30);
        Assert.Contains(check.Flows, f => f.Section == "food" && f.Observed == 5);
        Assert.Contains(check.Flows, f => f.Section == "xp" && f.Key == Magic && f.Observed == 300);
        var bad = b.World with
        {
            Xp = b.World.Xp.SetItem(Magic, new Flow(1)),
            Statistics = b.World.Statistics
                .SetItem(Combat + "OnlineTimeSpent", 3.6e6 * 5)
                .SetItem(Combat + "ItemGained|ore", 102)
                .SetItem(Combat + "ItemUsed|rune", 110)
                .SetItem(Combat + "FoodItemEaten|pie", 110),
        };
        var tracker = Tracker();
        tracker.Adopt(a, []);
        var report = tracker.Observe(b with { World = bad });
        Assert.True(report.Has(InterruptKind.Drift));
        Assert.Equal(["drop", "food", "kills", "used", "xp"], tracker.Drift.Select(d => d.Section).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Combat_gold_uses_the_loot_counter_even_when_the_wallet_falls_and_an_aurora_expires()
    {
        const string key = Combat + "CurrencyGained|" + UnitCosts.Gold;
        var a = At(0, 0);
        var b = At(1, 10, offline: 0.75);
        a = a with { World = a.World with
        {
            Statistics = a.World.Statistics.Add(key, 5000),
            Currencies = a.World.Currencies.Add(UnitCosts.Gold, 2000),
        } };
        b = b with { World = b.World with
        {
            Statistics = b.World.Statistics.Add(key, 5500).Add("MelvorBase:BankCurrencyFromSale|" + UnitCosts.Gold, 12345),
            Currencies = b.World.Currencies.Add(UnitCosts.Gold, 10),
        } };
        static ObservedFight WithGold(double rate) => Fight with
        {
            Row = Fight.Row with { Earns = new Dictionary<string, double> { [UnitCosts.Gold] = rate } },
        };
        var mixed = WithGold(800).UntilExpiry(.25, WithGold(400));
        var check = CombatCheck.Of(a, b, mixed)!;
        var coins = Assert.Single(check.Flows, f => f.Key == UnitCosts.Gold);
        Assert.Equal("currency", coins.Section);
        Assert.Equal(500, coins.Observed);
        Assert.True(coins.Within);
        var wrong = b with { World = b.World with { Statistics = b.World.Statistics.SetItem(key, 5100) } };
        Assert.False(Assert.Single(CombatCheck.Of(a, wrong, mixed)!.Flows, f => f.Key == UnitCosts.Gold).Within);
    }

    [Fact]
    public void Check_enemy_hp_and_evades_on_the_combat_clock_with_an_unfinished_kill()
    {
        var fight = Fight with { EnemyHpDamagePerHour = 2100, EvadesPerHour = 35 };
        var a = At(0, 0);
        var b = At(1, 10, offline: 0.9);
        const string damage = Combat + "DamageDealtToEnemy|" + Enemy, evades = Combat + "EvadedEnemy|" + Enemy;
        a = a with { World = a.World with { Statistics = a.World.Statistics.Add(damage, 500).Add(evades, 12) } };
        b = b with { World = b.World with { Statistics = b.World.Statistics.Add(damage, 2740).Add(evades, 49)
            .Add(Combat + "EnemyMissed|" + Enemy, 999).Add(Combat + "WardDamageDealtToEnemy|" + Enemy, 800) } };
        var checks = CombatCheck.Of(a, b, fight)!.Flows;
        Assert.Contains(checks, f => f.Section == "damage" && f.Predicted == 2100 && f.Observed == 2240 && f.Within);
        Assert.Contains(checks, f => f.Section == "evades" && f.Predicted == 35 && f.Observed == 37 && f.Within);

        var wrong = b with { World = b.World with { Statistics = b.World.Statistics.SetItem(damage, 4000).SetItem(evades, 25) } };
        var drift = CombatCheck.Of(a, wrong, fight)!.Flows.Where(f => !f.Within);
        Assert.Equal(["damage", "evades"], drift.Select(f => f.Section).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_combat_aurora_applies_only_for_the_boosted_part_of_an_offline_fight()
    {
        var start = At(0, 0);
        var bonus = new RareEventsState(Combat, "T:Aurora", true, 30, true, 3600, 3600);
        var boosted = Fight with
        {
            Row = Fight.Row with
            {
                ActionsPerHour = 20, XpPerHour = 200,
                XpTo = new Dictionary<string, double> { [Magic] = 600 },
                Costs = new Dictionary<string, double> { ["rune"] = 60 },
                Gives = new Dictionary<string, double> { ["ore"] = 40 },
            },
            FoodPerHour = 10,
        };
        var t = new PlanTracker(new Rates(), new AnyUpgrades(), Key, new WorldGoal.Actions(20), new FastestPolicy(),
            new TrackerOptions { Fight = (w, _) => w.Auroras.ContainsKey(Combat) ? boosted : Fight });
        t.Adopt(start with { World = start.World with { Auroras = start.World.Auroras.Add(Combat, bonus) } }, []);
        var r = t.Observe(At(1, 15, offline: 1));
        Assert.True(r.Silent, string.Join(", ", r.Interrupts));
        Assert.Contains(r.Interrupts, i => i.Key == Enemy && i.Predicted == 15);
        Assert.Contains(r.Interrupts, i => i.Key == Magic && i.Predicted == 450);
    }

    [Fact]
    public void Partial_fights_allow_one_kill_and_mixed_fights_are_not_attributed_to_one_enemy()
    {
        var a = At(0, 0);
        var b = At(0.001, 1);
        Assert.All(CombatCheck.Of(a, b, Fight)!.Flows, f => Assert.True(f.Within));
        Assert.Null(CombatCheck.Of(a, At(1, 10, "T:Drake"), Fight));
        Assert.Null(CombatCheck.Of(a, At(1, 10, paused: true), Fight));
        Assert.Null(CombatCheck.Of(a, b with { World = b.World with
            { Statistics = b.World.Statistics.Add(Combat + "EnemyKilled|T:Drake", 1) } }, Fight));
        var otherWeapon = b with { World = b.World with { Worn = b.World.Worn.Add("hand", new WornSlot("T:Staff", 1, false)) } };
        Assert.Null(CombatCheck.Of(a, otherWeapon, Fight));
        var t = Tracker();
        t.Start(a);
        Assert.True(t.Observe(otherWeapon).Replanned);
    }

    [Theory]
    [InlineData(false, 2, false, false)]
    [InlineData(true, 0, false, false)]
    [InlineData(true, 1, false, false)]
    [InlineData(true, 2, true, false)]
    [InlineData(true, 2, false, true)]
    public void Combat_selection_uses_component_ids_even_with_a_localized_header(bool started, int state, bool paused, bool dungeon)
    {
        static byte[] Bytes(Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) write(writer);
            return stream.ToArray();
        }
        var action = Bytes(w =>
        {
            w.Write(started); w.Write(false); w.Write(0); w.Write(25); w.Write(5); w.Write(state); w.Write(paused);
        });
        var areas = Bytes(w =>
        {
            w.Write(0); w.Write(0);
            w.Write(true); w.Write("T:Area");
            w.Write(!dungeon); if (!dungeon) w.Write(Enemy);
            w.Write(dungeon); if (dungeon) w.Write("T:Cave");
        });
        var combat = Bytes(w =>
        {
            w.Write(2);
            w.Write("Action"); w.Write(action.Length); w.Write(action);
            w.Write("Areas"); w.Write(areas.Length); w.Write(areas);
        });
        var save = SaveFile.Parse(Bytes(w =>
        {
            w.Write(34); w.Write(Guid.Empty.ToByteArray()); w.Write("Player"); w.Write("Standard"); w.Write(Start.ToBinary());
            w.Write("Kampf"); w.Write(""); w.Write("Steingolem"); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(1); w.Write(Combat); w.Write(combat.Length); w.Write(combat);
        }));
        var obs = Observation.Of(save, new WorldSnapshot(), new Rates(), []);
        if (!started || state == 0) Assert.Null(obs.Combat);
        else
        {
            Assert.Equal(Combat, obs.Entity);
            Assert.Equal(dungeon ? null : Key, obs.RowId);
            Assert.Equal(new CombatActivity("T:Area", dungeon ? null : Enemy, dungeon ? "T:Cave" : null, paused), obs.Combat);
        }
    }
}
