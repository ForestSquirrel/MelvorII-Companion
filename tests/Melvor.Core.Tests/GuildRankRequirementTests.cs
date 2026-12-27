// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class GuildRankRequirementTests
{
    private static JsonElement Rank(string skill, string rank) => JsonDocument.Parse(
        "{\"Type\":\"MelvorBase:MasteryGuildRank\",\"Data\":{\"Component\":{\"Entity\":\"" + skill
        + "\",\"Component\":\"MasteryGuild\"},\"Rank\":\"" + rank + "\",\"IsOr\":false}}").RootElement;

    private static readonly JsonElement Shortcuts2 = JsonDocument.Parse("""
        {"Type":"MelvorBase:AgilityShortcutsCreated","Data":{"Component":{"Entity":"MelvorBase:Agility","Component":"Action"},"Count":2,"IsOr":false}}
        """).RootElement;

    /// <summary>A save with a header and no entities: no guild progress, no shortcuts.</summary>
    internal static SaveFile Empty()
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(33);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write(""); w.Write(""); w.Write(""); w.Write("");
            w.Write(0); w.Write(0L); w.Write(0L); w.Write(false);
            w.Write(0);
            w.Write(new byte[16]);
        }
        return SaveFile.Parse(ms.ToArray());
    }

    [Fact]
    public void Without_game_data_a_rank_is_unknown()
    {
        Assert.Null(new PlayerState(Empty()).Check(Rank("MelvorBase:Astrology", "MelvorBase:SkilledAstrologer")));
    }

    [Fact]
    public void Shortcuts_created_count_from_the_save()
    {
        var state = new PlayerState(Empty());
        Assert.Equal(0, state.AgilityShortcuts);
        Assert.False(state.Check(Shortcuts2));
        Assert.Equal((0.0, 2.0), state.Progress(Shortcuts2));
    }

    [GameDataFact]
    public void Ranks_compare_guild_points_with_the_rank_threshold()
    {
        var state = new PlayerState(Empty(), TestEnv.Data);
        // No points: the first rank (0 %) is reached, the next ones aren't.
        Assert.True(state.Check(Rank("MelvorBase:Astrology", "MelvorBase:AstrologyInitiate")));
        Assert.False(state.Check(Rank("MelvorBase:Astrology", "MelvorBase:SkilledAstrologer")));
        var total = state.Guild!["MelvorBase:Astrology"].TotalPoints;
        Assert.Equal((0.0, Math.Ceiling(total * 0.2)), state.Progress(Rank("MelvorBase:Astrology", "MelvorBase:SkilledAstrologer")));
    }

    [SaveFact]
    public void Every_rank_requirement_in_the_data_is_decided_for_the_live_save()
    {
        var state = new PlayerState(SaveFile.Load(TestEnv.NewestSave!), TestEnv.Data);
        int checkedCount = 0;
        foreach (var type in new[] { "MasteryGuildBonus", "ShopPurchase", "ToolbeltSlot", "RareBonusesEvent", "SlayerMaster", "ArtisanRecipe" })
            foreach (var o in TestEnv.Data.OfType(type))
                foreach (var key in new[] { "Requirements", "UnlockRequirements" })
                    if (o.Json.TryGetProperty(key, out var reqs) && reqs.ValueKind == JsonValueKind.Array)
                        foreach (var r in reqs.EnumerateArray().Where(r => r.GetProperty("Type").GetString() == "MelvorBase:MasteryGuildRank"))
                        {
                            Assert.NotNull(state.Check(r));
                            checkedCount++;
                        }
        Assert.True(checkedCount > 200);
    }
}
