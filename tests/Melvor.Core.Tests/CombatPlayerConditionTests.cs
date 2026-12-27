// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;

namespace Melvor.Core.Tests;

public class CombatPlayerConditionTests
{
    private static JsonElement Cond(string type, string component, string data) =>
        JsonDocument.Parse("{\"Type\":\"MelvorBase:" + type + "\",\"Data\":{\"Component\":{\"Entity\":\"MelvorBase:Combat\",\"Component\":\""
            + component + "\"},\"IsOr\":false" + data + "}}").RootElement;

    private static CombatLoadout Loadout(IReadOnlyList<string> prayers, string? spell = null) =>
        new(new Dictionary<string, string> { ["MelvorBase:Weapon"] = "MelvorBase:IronSword" }, "MelvorBase:Slash", spell, prayers, null);

    [GameDataFact]
    public void Area_conditions_match_the_fights_area_and_category()
    {
        var data = TestEnv.Data;
        var forest = data.Get("CombatArea", "MelvorBase:GolbinForest")!;     // CombatAreas
        var slime = data.Get("CombatArea", "MelvorBase:SlimeForest")!;       // SlayerZones
        var slayerZones = Cond("CombatInArea", "Areas", ",\"Area\":null,\"Category\":\"MelvorBase:SlayerZones\"");
        var l = Loadout([]);
        Assert.True(CombatFight.PlayerCondition(data, l, slayerZones, null, slime));
        Assert.False(CombatFight.PlayerCondition(data, l, slayerZones, null, forest));
        Assert.Null(CombatFight.PlayerCondition(data, l, slayerZones, null, null));
        var exact = Cond("CombatInArea", "Areas", ",\"Area\":\"MelvorBase:GolbinForest\",\"Category\":null");
        Assert.True(CombatFight.PlayerCondition(data, l, exact, null, forest));
        Assert.False(CombatFight.PlayerCondition(data, l, exact, null, slime));
    }

    [GameDataFact]
    public void Prayer_and_spell_conditions_follow_the_loadout()
    {
        var data = TestEnv.Data;
        var anyPrayer = Cond("PrayerActive", "Prayer", ",\"Prayer\":null");
        var guard = Cond("PrayerActive", "Prayer", ",\"Prayer\":\"MelvorBase:Guard\"");
        Assert.False(CombatFight.PlayerCondition(data, Loadout([]), anyPrayer));
        Assert.True(CombatFight.PlayerCondition(data, Loadout(["MelvorBase:Guard"]), anyPrayer));
        Assert.True(CombatFight.PlayerCondition(data, Loadout(["MelvorBase:Guard"]), guard));
        var gust = JsonDocument.Parse("{\"Type\":\"MelvorBase:UsingSpell\",\"Data\":{\"Component\":{\"Entity\":\"MelvorBase:Combat\",\"Component\":\"MagicSpells\"},\"IsOr\":false,\"Spell\":\"MelvorBase:Gust\"}}").RootElement;
        Assert.True(CombatFight.PlayerCondition(data, Loadout([], "MelvorBase:Gust"), gust));
        Assert.False(CombatFight.PlayerCondition(data, Loadout([]), gust));
    }

    [GameDataFact]
    public void Guild_area_bonus_counts_in_a_combat_area_only()
    {
        var data = TestEnv.Data;
        var mods = new ModifierSet();
        var bonus = data.Get("MasteryGuildBonus", "MelvorBase:AttackRank4")!;
        mods.Add(new ModifierSource("Guild", "Attack rank 4"), bonus.Json.GetProperty("Rewards").GetProperty("Bonuses"));
        var enemy = data.OfType("Enemy").First();
        double Evasion(GameObject? area)
        {
            var m = CombatFight.FightModifiers(data, mods, Loadout([]), enemy, area);
            return m.Query("MelvorBase:Character", "PercentEvasionRating", new HashSet<string> { ModifierSet.ComponentKey(CombatFight.Entity, "Enemy") }).Total;
        }
        // Attack rank 4: −10 % enemy evasion in combat areas and slayer zones, nothing in dungeons.
        Assert.Equal(-0.1, Evasion(data.Get("CombatArea", "MelvorBase:GolbinForest")), 9);
        Assert.Equal(-0.1, Evasion(data.Get("CombatArea", "MelvorBase:SlimeForest")), 9);
        Assert.Equal(0, Evasion(data.Get("Dungeon", "MelvorBase:HobgolbinCamp")), 9);
    }
}
