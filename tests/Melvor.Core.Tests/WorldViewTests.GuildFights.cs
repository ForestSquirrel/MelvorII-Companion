using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Following_accepts_the_Ranger_promotion_from_hunting_for_hides_with_saved_gear()
    {
        const string ranged = "MelvorBase:Ranged", hide = "MelvorBase:MagicCowhide";
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int lifetimeKills, int hides)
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
            };
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: time,
                bankItems: new Dictionary<string, int>(), components: parts));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 98, 0);
            var (w, _) = Setup(out _, source: watch);
            Assert.Equal(98, w.CombatTasks().Single(t => t.Id == ranged + "Task10").Progress);
            var result = Wait(w, w.Start(new("drops", Item: hide, Quantity: 10)));
            Assert.True(result.Tracking && result.Reached, result.OutOfReach);
            Assert.Equal(2, result.Stretches[0].Loot!.Kills, 8);
            Assert.Contains("Rank earned · Apprentice Ranger", result.Stretches[1].Name);
            Assert.Equal(result.Stretches[0].To, result.Stretches[1].From);
            Assert.True(result.Stretches[2].Loot!.Kills > 0);
            Load(1, 100, 1);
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
