// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Shared_levels_validate_every_member_before_replacing_a_tracked_plan()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        Wait(w, w.Start(new("sequence", Sequence: [Note("Check ring")])));
        var pending = w.Track();
        foreach (var request in new WorldPlanRequestDto[]
        {
            new("goal", "attack", 80, TrainWith: []),
            new("goal", "mining", 80, TrainWith: ["defence"]),
            new("goal", "attack", 80, TrainWith: ["mining"]),
            new("goal", "attack", 80, TrainWith: ["enemy:fake"]),
            new("goal", "attack", 80, TrainWith: ["attack"]),
            new("goal", "attack", 80, TrainWith: ["strength", "strength"]),
            new("goal", "attack", 80, TrainWith: ["defence"], FromScratch: true),
            new("goal", "attack", 80, TrainWith: ["defence"], Rows: ["fight"]),
            new("goal", "attack", 80, TrainWith: ["prayer"], Loadout: new("none", "none", true)),
            new("advance", Hours: 2, TrainWith: ["strength"]),
            new("sequence", Sequence: [Note("Save"), Note("Check") with { TrainWith = ["defence"] }]),
            new("sequence", Sequence: [Note("Save"), Level("attack", 80) with { TrainWith = ["agility"] }]),
            new("sequence", Sequence: [Level("attack", 80) with { TrainWith = ["prayer"] }], Loadout: new("none", "none", true)),
        }) Assert.Throws<InvalidOperationException>(() => w.Start(request));
        Assert.Equal(pending, w.Track());
    }

    private static void TrainingSave(string path, SaveWatcher watch, Guid character, int hour, int attack,
        int strength, bool sword = true, bool locked = false)
    {
        var time = DateTime.UnixEpoch.AddYears(55).AddHours(hour);
        // The handoff runs a new search. Leave too little training for an
        // optional Astrology detour to pay off in either search budget.
        double Near(int level) => level == 60 ? ExperienceTable.XpForLevel(61) - 10 : ExperienceTable.XpForLevel(level);
        var xp = CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
            .ToDictionary(id => id, id => ("Experience", BitConverter.GetBytes(id switch
            {
                "MelvorBase:Attack" => Near(attack),
                "MelvorBase:Strength" => Near(strength),
                _ => ExperienceTable.XpForLevel(99),
            })));
        File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: time,
            extra: xp, bankItems: sword ? new Dictionary<string, int> { ["MelvorBase:IronSword"] = 1 } : null,
            locked: locked ? new HashSet<string> { "MelvorBase:IronSword" } : null));
        File.SetLastWriteTimeUtc(path, time);
        watch.Poll();
        Assert.Null(watch.Error);
    }

    [GameDataFact]
    public void Shared_combat_levels_remain_one_goal_until_every_member_reaches_it_in_the_save()
    {
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        var character = Guid.NewGuid();
        void Load(int hour, int attack, int strength) => TrainingSave(path, watch, character, hour, attack, strength);
        try
        {
            Load(0, 60, 60);
            var (view, _) = Setup(out _, source: watch);
            WorldTrackDto Next(int count)
            {
                Assert.True(SpinWait.SpinUntil(() => view.Track().Saves == count, TimeSpan.FromSeconds(40)));
                return view.Track();
            }
            string[] more = ["strength"];
            var goal = Level("attack", 61) with { TrainWith = more };
            var job = view.Start(new("sequence", FreeInputs: true, Sequence: [Note("First"), goal, Note("Last")],
                Loadout: new("none", "none", true)));
            more[0] = "magic";
            var plan = Wait(view, job);
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            var part = plan.Parts![1];
            Assert.Equal("Attack + Strength", part.SkillName);
            Assert.Equal(["attack", "strength"], part.LevelChoice!.Group!.Select(g => g.Key));
            Assert.Equal([60, 60], part.LevelChoice.Group!.Select(g => g.Level));
            Assert.Equal(2, plan.StartingLevels!.Count);
            Assert.Equal(60, plan.StartingLevels["attack"]);
            Assert.Equal(60, plan.StartingLevels["strength"]);
            Assert.True(part.Hours > 0);
            var fights = plan.Stretches.Where(s => s.Fight is not null).ToArray();
            Assert.NotEmpty(fights);
            // Slash gives 0.12 Attack and 0.28 Strength per damage. For
            // ten XP the switch to Stab cannot save a full minute.
            Assert.All(fights, f =>
            {
                Assert.NotEmpty(f.GroupRates!);
                Assert.Equal("MelvorBase:Slash", f.Fight!.Loadout!.Stance.Id);
            });
            foreach (var name in new[] { "Attack", "Strength" })
            {
                var trained = fights.SelectMany(s => s.GroupRates!).Where(r => r.Skill == name).ToArray();
                Assert.Equal(60, trained[0].FromLevel);
                Assert.Equal(61, trained[^1].ToLevel);
                foreach (var s in fights)
                {
                    double award = s.Fight!.Xp.Where(x => x.Skill.Name == name).Sum(x => x.Xp);
                    double rate = s.GroupRates!.SingleOrDefault(r => r.Skill == name)?.XpPerHour ?? 0;
                    Assert.Equal(award, (s.To - s.From) * rate, 6);
                }
                double expected = name == "Attack" ? 10 : 10 * 0.28 / 0.12;
                Assert.Equal(expected, fights.Sum(s => (s.To - s.From) * s.GroupRates!.Single(r => r.Skill == name).XpPerHour), 6);
            }
            var first = view.CompleteNote(view.Track().NoteId!.Value);
            Assert.Equal(2, first.Sequence!.Position);
            Assert.Equal(part.Hours!.Value, first.PlanHours!.Value, 8);
            Assert.Equal(part.SkillName, first.SkillName);
            Assert.NotNull(first.CombatFight);
            Load(1, 62, 60);
            var next = Next(1);
            Assert.Equal(2, next.Sequence!.Position);
            Assert.Equal([62, 60], next.LevelChoice!.Group!.Select(g => g.Level));
            Assert.Equal(60, next.Sequence.Goals[1].Level);
            Assert.True(next.PlanHours > 0);
            Assert.NotNull(next.CombatFight);
            Load(2, 62, 61);
            var last = Next(2);
            Assert.Equal(3, last.Sequence!.Position);
            Assert.Equal("Last", last.Next);
            Assert.Equal([62, 61], last.Sequence.Goals[1].LevelChoice!.Group!.Select(g => g.Level));
            var already = Wait(view, view.Start(new("goal", "attack", 61, TrainWith: ["strength"])));
            Assert.True(already.Reached);
            Assert.False(already.Tracking);
            Assert.Equal(0, already.BestHours);
            Assert.Empty(already.Stretches);
            Assert.Equal(last.NoteId, view.Track().NoteId);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Selected_training_checks_the_request_and_preserves_a_tracked_plan_when_blocked()
    {
        const string sword = "MelvorBase:IronSword";
        var spot = new TrainingSelection("MelvorBase:Golbin", "MelvorBase:Slash",
            new Dictionary<string, string> { ["MelvorBase:Weapon"] = sword }, new Dictionary<string, string>(), []);
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        try
        {
            TrainingSave(path, watch, Guid.NewGuid(), 0, 60, 60, locked: true);
            var (w, _) = Setup(out _, source: watch);
            Wait(w, w.Start(new("sequence", Sequence: [Note("Keep this reminder")])));
            var reminder = w.Track();
            foreach (var request in new WorldPlanRequestDto[]
            {
                new("goal", "mining", 80, TrainAt: spot),
                new("goal", "attack", 61, TrainAt: spot with { Stance = " " }),
                new("goal", "attack", 61, TrainAt: spot with { Equipment = null! }),
                new("goal", "attack", 61, TrainAt: spot with { Prayers = [null!] }),
                new("goal", "attack", 61, TrainAt: spot with { Toolbelt = new Dictionary<string, string> { [""] = sword } }),
                new("advance", Hours: 2, TrainAt: spot),
                new("sequence", Sequence: [Note("Wait") with { TrainAt = spot }]),
                new("sequence", Sequence: [Level("mining", 80) with { TrainAt = spot }]),
            }) Assert.Throws<InvalidOperationException>(() => w.Start(request));
            var pinned = new WorldPlanRequestDto("goal", "attack", 61, TrainAt: spot);
            foreach (var (request, why) in new[]
            {
                (pinned with { ProtectLocked = true }, "Iron Sword"),
                (pinned with { Blacklist = [sword] }, "excluded"),
                (pinned with { Keep = new Dictionary<string, long> { [sword] = 1 } }, "protected"),
                (pinned with { TrainAt = spot with { Stance = "MelvorBase:Block" } }, "Attack"),
                (pinned with { TrainAt = spot with { Enemy = "Test:Unknown" } }, "access"),
                (pinned with { TrainWith = ["defence"], TargetLevel = 100 }, "Defence"),
                (pinned with { TrainWith = ["slayer"], TargetLevel = 100 }, "Slayer assignment"),
                (pinned with { TrainWith = ["prayer"], TargetLevel = 100 }, "no active prayers"),
            })
            {
                var result = Wait(w, w.Start(request));
                Assert.False(result.Reached || result.Tracking);
                Assert.Contains(why, result.OutOfReach, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(reminder, w.Track());
            }
            var available = Wait(w, w.Start(pinned));
            Assert.True(available.Reached && available.Tracking, available.OutOfReach);
            Assert.Equal(sword, available.Stretches.First(s => s.Fight is not null).Fight!.Loadout!.Equipment["MelvorBase:Weapon"]);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void Selected_training_follows_the_original_choice_across_a_list_and_rechecks_lost_gear()
    {
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        var character = Guid.NewGuid();
        try
        {
            TrainingSave(path, watch, character, 0, 60, 60);
            var (w, _) = Setup(out _, source: watch);
            const string weapon = "MelvorBase:Weapon", sword = "MelvorBase:IronSword";
            var gear = new Dictionary<string, string> { [weapon] = sword };
            var spot = new TrainingSelection("MelvorBase:Golbin", "MelvorBase:Slash", gear, new Dictionary<string, string>(), []);
            var step = Level("attack", 61) with { TrainWith = ["strength"], TrainAt = spot };
            var job = w.Start(new("sequence", Sequence: [Note("Begin"), step, Note("Finish")], FreeInputs: true));
            gear[weapon] = "Test:Changed";
            var plan = Wait(w, job);
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            var part = plan.Parts![1];
            Assert.Contains("Golbin", part.LevelChoice!.Spot);
            Assert.Contains("Slash", part.LevelChoice.Spot);
            Assert.Contains("Iron Sword", part.LevelChoice.Spot);
            var fight = Assert.Single(plan.Stretches, s => s.Fight is not null).Fight!;
            Assert.Equal(sword, fight.Loadout!.Equipment[weapon]);
            Assert.Equal(spot.Stance, fight.Loadout.Stance.Id);
            var first = w.CompleteNote(w.Track().NoteId!.Value);
            Assert.Equal(part.LevelChoice.Spot, first.LevelChoice!.Spot);
            Assert.Equal(sword, first.CombatFight!.Loadout!.Equipment[weapon]);
            Assert.Equal(part.Hours!.Value, first.PlanHours!.Value, 8);

            WorldTrackDto Next(int count)
            {
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == count, TimeSpan.FromSeconds(25)));
                return w.Track();
            }
            TrainingSave(path, watch, character, 1, 62, 60, sword: false);
            var lost = Next(1);
            Assert.Equal(2, lost.Sequence!.Position);
            Assert.Null(lost.CombatFight);
            Assert.Null(lost.PlanHours);
            Assert.Equal(part.LevelChoice.Spot, lost.LevelChoice!.Spot);
            TrainingSave(path, watch, character, 2, 62, 60);
            var back = Next(2);
            Assert.Equal(2, back.Sequence!.Position);
            Assert.Equal(sword, back.CombatFight!.Loadout!.Equipment[weapon]);
            Assert.Equal(spot.Stance, back.CombatFight.Loadout.Stance.Id);
            Assert.True(back.PlanHours > 0);
            TrainingSave(path, watch, character, 3, 62, 61);
            var last = Next(3);
            Assert.Equal("Finish", last.Next);
            Assert.Equal(part.LevelChoice.Spot, last.Sequence!.Goals[1].LevelChoice!.Spot);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void A_short_magic_level_shops_for_a_cast_and_rechecks_the_bank_while_following()
    {
        const string air = "MelvorBase:AirRune", mind = "MelvorBase:MindRune", staff = "MelvorBase:AirStaff";
        var spot = new TrainingSelection("MelvorBase:MindGolbin", "MelvorBase:Offensive",
            new Dictionary<string, string> { ["MelvorBase:Weapon"] = staff }, new Dictionary<string, string>(), [],
            "MelvorBase:AirStrike");
        var character = Guid.NewGuid();
        string path = Path.GetTempFileName();
        using var watch = new SaveWatcher(() => path);
        void Load(int hour, int amount)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddHours(hour);
            var xp = CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
                .ToDictionary(id => id, id => ("Experience", BitConverter.GetBytes(
                    ExperienceTable.XpForLevel(99) - (id == "MelvorBase:Magic" ? 1 : 0))));
            File.WriteAllBytes(path, FormatTests.SyntheticSave(version: 34, character: character, timestamp: time,
                extra: xp, bankItems: new Dictionary<string, int> { [staff] = 1, [air] = amount, [mind] = 50 }));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 4);
            var (w, _) = Setup(out _, source: watch);
            var goal = new WorldPlanRequestDto("goal", "magic", 99, TrainAt: spot,
                Keep: new Dictionary<string, long> { [air] = 3 }, FightSupplies: false);
            var crafted = Wait(w, w.Start(goal with { FightSupplies = true }));
            Assert.True(crafted.Reached, crafted.OutOfReach);
            Assert.Empty(crafted.Shopping ?? []);
            Assert.Collection(crafted.Stretches,
                mine => Assert.Equal("MelvorBase:RuneEssence", mine.RowId),
                craft =>
                {
                    Assert.Equal(air, craft.RowId);
                    Assert.Equal(1, craft.Production!.Actions);
                },
                cast => Assert.Equal(2, Assert.Single(cast.Fight!.FirstAttack!, x => x.Item.Id == air).Quantity));
            var result = Wait(w, w.Start(goal));
            Assert.True(result.Reached && result.Tracking, result.OutOfReach);
            var fight = Assert.Single(result.Stretches, s => s.Fight is not null).Fight!;
            Assert.Equal(0, fight.Kills);
            Assert.Equal(2, Assert.Single(fight.FirstAttack!, x => x.Item.Id == air).Quantity);
            Assert.Equal(1, Assert.Single(fight.FirstAttack!, x => x.Item.Id == mind).Quantity);
            Assert.InRange(Assert.Single(fight.Supplies, x => x.Item.Id == air).Quantity, 0, 1);
            Assert.Equal(1, Assert.Single(result.Shopping!, x => x.Item.Id == air).Quantity);
            Assert.Equal(1, Assert.Single(w.Track().Shopping!, x => x.Item.Id == air).Quantity);
            Load(1, 5);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(25)));
            Assert.Empty(w.Track().Shopping ?? []);
            Assert.Equal(2, Assert.Single(w.Track().CombatFight!.FirstAttack!, x => x.Item.Id == air).Quantity);
            var free = Wait(w, w.Start(goal with { FreeInputs = true, FightSupplies = true }));
            Assert.True(free.Reached);
            Assert.Null(Assert.Single(free.Stretches, s => s.Fight is not null).Fight!.FirstAttack);
        }
        finally { File.Delete(path); }
    }
}
