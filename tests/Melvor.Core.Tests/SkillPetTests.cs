// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class SkillPetTests
{
    [Fact]
    public void The_XP_budget_is_conservative_for_whole_variable_and_fractional_awards()
    {
        var pet = new SkillPet("pet", "entity", 13_034_431);
        Assert.Equal(0, pet.ChanceAtXp(0));
        Assert.Equal(1, pet.MissAtXp(0));
        Assert.Equal(1 - Math.Exp(-1), pet.ChanceAtXp(pet.ScaleFactor), 12);
        Assert.Equal(1, pet.ChanceAtXp(1e12));
        Assert.Equal(23_886_657, pet.AdditionalXp(.84));
        foreach (var luck in Enum.GetValues<LuckLevel>())
        {
            double q = luck.Quantile(), xp = pet.AdditionalXp(q);
            Assert.True(pet.ChanceAtXp(xp - 1) < q);
            Assert.True(pet.ChanceAtXp(xp) >= q);
            Assert.Equal(1, pet.MissAtXp(xp) + pet.ChanceAtXp(xp), 14);
            // Multiply misses exactly as the game's independent XP changes, with a final partial award.
            double missed = 1, total = 0;
            while (total < xp)
            {
                double award = Math.Min(xp - total, 75.5 + total % 350);
                missed *= 1 - award / pet.ScaleFactor;
                total += award;
            }
            Assert.InRange(1 - missed, pet.ChanceAtXp(xp), q + .00001);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => pet.AdditionalXp(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => pet.AdditionalXp(0));
    }

    [Fact]
    public void Ignore_other_events_extra_requirements_and_invalid_scales()
    {
        const string rule = """
            {"Trigger":{"Type":"MelvorBase:ChancePerExperience","Data":{"Component":{"Entity":"skill","Component":"Experience"},"ScaleFactor":100,"Chance":null,"Conditions":null}},"Goal":null}
            """;
        static SkillPet? Read(string json) => SkillPet.From(new GameObject("pet", "Pet", JsonSerializer.Deserialize<JsonElement>(json)));
        Assert.Equal(new SkillPet("pet", "skill", 100), Read(rule));
        Assert.Null(Read(rule.Replace("ChancePerExperience", "OtherTrigger")));
        Assert.Null(Read(rule.Replace("\"Experience\"", "\"Journal\"")));
        Assert.Null(Read(rule.Replace("100", "0")));
        Assert.Null(Read(rule.Replace("100", "-1")));
        Assert.Null(Read(rule.Replace("\"Conditions\":null", "\"Conditions\":[{}]")));
        Assert.Null(Read(rule.Replace("\"Chance\":null", "\"Chance\":0.5")));
        Assert.Null(Read(rule.Replace("\"Goal\":null", "\"Goal\":{}")));
    }

    [GameDataFact]
    public void Each_Guild_pet_uses_its_own_trigger_and_only_its_saved_unlock()
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var tasks = new WorldSkillTasks(lk, new CalcView(lk, null),
            new MasteryView(lk, null, new EnemyView(lk, new ItemView(lk, null))));
        var world = new WorldSnapshot { Time = DateTime.UnixEpoch };
        var ids = new HashSet<string>();
        var pets = lk.Data.OfType("Pet").ToDictionary(p => p.Id, p => SkillPet.From(p));
        Assert.Equal(36, pets.Count);
        Assert.All(pets.Values, p => Assert.NotNull(p));
        foreach (var (key, entity) in CalcView.SkillKeys.Concat(WorldCombat.Skills))
        {
            var task = Assert.Single(MasteryView.Ids(lk.Data.Get(GameData.EntityConfigType, entity)!, "MasteryGuildTasks")
                .Select(id => lk.Data.Get("MasteryGuildTask", id)!), t =>
                    t.Json.TryGetProperty("ConditionGoal", out var c) && ActionCtx.Str(c, "Type") == "MelvorBase:PetUnlocked");
            Assert.True(tasks.Supports(task.Id));
            var req = new WorldPlanRequestDto("skilltask", TaskId: task.Id);
            string id = task.Json.GetProperty("ConditionGoal").GetProperty("Data").GetProperty("Pet").GetString()!;
            Assert.True(ids.Add(id));
            double xp = ExperienceTable.XpForLevel(120) + .25;
            var missing = world with { Xp = world.Xp.Add(entity, new Flow(xp)), Pets = world.Pets.Add("other") };
            var pet = tasks.Resolve(missing, req);
            Assert.Equal(id, pet.Info.Pet!.Id);
            Assert.Equal(pets[id], pet.Work!.Pet);
            Assert.Equal(entity, pet.Work.Pet!.Entity);
            Assert.Equal(0, pet.Info.Progress);
            var expected = key is "magic" or "ranged" or "hitpoints" or "slayer"
                ? new PlanLoadoutDto("none", "search", true) : null;
            Assert.Equal(expected, pet.Info.PaidLoadout);
            Assert.Equal(expected, WorldView.SearchLoadout(req, pet.Info));
            Assert.Null(WorldView.SearchLoadout(req with { FreeInputs = true }, pet.Info));
            if (pet.Info.Combat)
            {
                var manual = req with { Loadout = new PlanLoadoutDto(Imbuement: "none") };
                Assert.Equal(manual.Loadout, WorldView.SearchLoadout(manual, pet.Info));
                if (key == "prayer")
                    Assert.Throws<InvalidOperationException>(() => WorldView.SearchLoadout(req with { Loadout = new("none") }, pet.Info));
            }
            Assert.Equal(1, pet.Work.Left(missing));
            foreach (var luck in Enum.GetValues<LuckLevel>())
            {
                double target = xp + Math.Ceiling(-Math.Log(1 - luck.Quantile()) * 13_034_431);
                var goal = pet.Goal(missing, "master", luck);
                if (key is "ranching" or "farming")
                {
                    var passive = Assert.IsType<PassiveTraining>(goal);
                    Assert.True(pet.Info.PassiveTraining);
                    Assert.Equal(entity, passive.Entity);
                    Assert.Equal(target, passive.Target(missing, luck));
                    Assert.Throws<InvalidOperationException>(() => tasks.Resolve(missing, req with { MasterId = "master" }));
                }
                else if (key == "slayer")
                {
                    var slayer = Assert.IsType<SlayerGoal>(goal);
                    Assert.Equal("master", slayer.Master);
                    Assert.Equal(target, slayer.Target);
                }
                else
                {
                    var skill = Assert.IsType<WorldGoal.Xp>(goal);
                    Assert.Equal(entity, skill.Skill);
                    Assert.Equal(target, skill.Total);
                    Assert.Throws<InvalidOperationException>(() => tasks.Resolve(missing, req with { MasterId = "master" }));
                }
            }
            var unlocked = world with { Pets = world.Pets.Add(id) };
            Assert.Equal(1, tasks.Resolve(unlocked, req).Info.Progress);
            Assert.Equal(0, pet.Work.Left(unlocked));
        }
        Assert.Equal(25, ids.Count);
    }
}
