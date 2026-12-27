// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Following_accepts_the_Ranger_promotion_from_hunting_for_hides_with_saved_gear()
    {
        const string ranged = "MelvorBase:Ranged", hide = "MelvorBase:MagicCowhide", food = "MelvorBase:Lasagna";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int lifetimeKills, int hides, bool fed)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var xp = BitConverter.GetBytes(ExperienceTable.XpForLevel(99));
            var stats = FormatTests.CombatStatistics(new Dictionary<string, double> { [hide] = hides },
                new Dictionary<string, IReadOnlyDictionary<string, double>>());
            var guild = FormatTests.Region(g =>
            {
                g.Write(false);
                g.Write(4);
                foreach (var (id, value) in new[] { (9, lifetimeKills), (11, 90), (12, 600), (13, 80) })
                {
                    bool done = id != 9 || lifetimeKills >= 100;
                    g.Write(ranged + "Task" + id);
                    var task = FormatTests.Region(t =>
                    {
                        t.Write(true); t.Write("0"); t.Write(10);
                        t.Write((double)value); t.Write(done); t.Write(!done); t.Write(false);
                    });
                    g.Write(task.Length);
                    g.Write(task);
                }
            });
            var parts = CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(t => t.Entity).Distinct()
                .ToDictionary(id => id, _ => (IReadOnlyDictionary<string, byte[]>)new Dictionary<string, byte[]> { ["Experience"] = xp });
            parts[ranged] = new Dictionary<string, byte[]> { ["Experience"] = xp, ["MasteryGuild"] = guild };
            parts["MelvorBase:Combat"] = new Dictionary<string, byte[]>
            {
                ["Equipment"] = SavedBow(), ["Statistics"] = stats,
                ["Player"] = FormatTests.Region(w => { w.Write(4); w.Write(990); }),
                ["Food"] = FormatTests.Region(w =>
                {
                    w.Write(fed);
                    if (fed) w.Write(food);
                    w.Write(0); w.Write(0); w.Write(false); w.Write(false); w.Write(0); w.Write(0);
                }),
            };
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: time,
                bankItems: fed ? new Dictionary<string, int> { [food] = 1000 } : [], components: parts));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 98, 0, fed: false);
            var (w, _) = Setup(out var planner, source: watch);
            Assert.Equal(98, w.CombatTasks().Single(t => t.Id == ranged + "Task10").Progress);
            var request = new WorldPlanRequestDto("drops", Item: hide, Quantity: 10);
            // Surviving the two kills before promotion is not enough to finish the hunt.
            var hungry = Wait(w, w.Start(request));
            Assert.True(hungry.CombatStopped && !hungry.Tracking);
            Assert.Equal(hungry.CombatRisk!.Samples, hungry.CombatRisk.Deaths);

            Load(1, 98, 0, fed: true);
            var result = Wait(w, w.Start(request));
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            Assert.Equal(0, result.CombatRisk!.Deaths);
            Assert.Equal(2, result.Stretches[0].Loot!.Kills, 8);
            Assert.Contains("Rank earned · Apprentice Ranger", result.Stretches[1].Name);
            Assert.Equal(result.Stretches[0].To, result.Stretches[1].From);
            Assert.True(result.Stretches[2].Loot!.Kills > 0);
            Assert.DoesNotContain(result.Stretches[0].Loot!.Supplies, p => p.Item.Id == food);
            var paid = Assert.Single(result.Stretches[2].Loot!.Supplies, p => p.Item.Id == food);

            // The seeded 300-kill measurement ends before Auto Eat. Continue
            // the same bow against Magic Cow through the actual order.
            var snap = WorldSnapshot.FromSave(watch.Current!, TestEnv.Data);
            var rates = new WorldPlanRates(planner, request.RateSettings());
            var raw = Assert.Single(rates.Rows(snap, WorldCombat.DropPrefix + hide));
            var engine = new Melvor.Calc.CombatEngine(raw.Replay!.Input, 12345, 990);
            engine.Run(e => e.Tally.Kills >= 300, (long)(10 * Melvor.Calc.CombatEngine.TicksPerHour));
            Assert.Equal(0, engine.Tally.FoodEaten);
            Assert.True(engine.CurrentHitpoints < engine.MaxHitpoints);
            engine.Run(e => e.Tally.Kills >= result.CombatRisk.Kills, (long)(10 * Melvor.Calc.CombatEngine.TicksPerHour));
            Assert.Equal(1, engine.Tally.FoodEaten);
            Assert.Equal(engine.Tally.FoodEaten, paid.Quantity, 8);

            Load(2, 100, 1, fed: true);
            var after = GroupReport(w, 1);
            Assert.Equal(1, after.DropsDone);
            Assert.Contains(after.Interrupts, i => i.Kind == "Milestone" && i.What.Contains("Apprentice Ranger"));
            Assert.DoesNotContain(after.Interrupts, i => i.Kind == "Deviation" && i.What.Contains("guild"));
            Assert.DoesNotContain(w.CombatTasks(), t => t.Id == ranged + "Task9");
            Assert.Equal(100, w.CombatTasks().Single(t => t.Id == ranged + "Task10").Progress);
        }
        finally { File.Delete(path); }
    }
}
