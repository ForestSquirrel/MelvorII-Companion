// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Calc;

/// <summary>
/// Per-skill auroras (RareBonusesEvent in EntityConfig.GlobalTimedEvents; FINDINGS.md §13): which one a skill has, whether
/// its requirements are met, and what the simulators roll. The calculators don't add aurora bonuses, by design.
/// </summary>
public static class AuroraRules
{
    /// <summary>The skill's aurora (first RareBonusesEvent in its GlobalTimedEvents), or null.</summary>
    public static GameObject? For(GameData data, string entity) =>
        data.Get(GameData.EntityConfigType, entity) is { } cfg && cfg.Json.TryGetProperty("GlobalTimedEvents", out var ge) && ge.ValueKind == JsonValueKind.Array
            ? ge.EnumerateArray().Select(x => ActionCtx.Str(x, "Id")).OfType<string>().Select(id => data.Get("RareBonusesEvent", id)).FirstOrDefault(e => e is not null)
            : null;

    /// <summary>All of the event's requirements met (Mastery Guild ranks from <paramref name="guild"/>, the rest from the state).</summary>
    public static bool RequirementsMet(GameData data, GameObject ev, IReadOnlyList<GuildStanding> guild, PlayerState? state) =>
        !ev.Json.TryGetProperty("Requirements", out var reqs) || reqs.ValueKind != JsonValueKind.Array
        || reqs.EnumerateArray().All(r => RequirementMet(data, r, guild, state));

    /// <summary>A requirement, including Mastery Guild ranks (lowest rank the guild standing is sure of).</summary>
    public static bool RequirementMet(GameData data, JsonElement r, IReadOnlyList<GuildStanding> guild, PlayerState? state)
    {
        if (ActionCtx.Str(r, "Type") == "MelvorBase:MasteryGuildRank" && r.TryGetProperty("Data", out var d))
        {
            string? rank = ActionCtx.Str(d, "Rank");
            string? skill = d.TryGetProperty("Component", out var c) ? ActionCtx.Str(c, "Entity") : null;
            if (rank is null || skill is null || data.Get(GameData.EntityConfigType, skill) is not { } cfg
                || !cfg.Json.TryGetProperty("MasteryGuildRanks", out var ranks)) return false;
            var order = ranks.EnumerateArray().Select(x => ActionCtx.Str(x, "Id")).ToList();
            var standing = guild.FirstOrDefault(g => g.Skill == skill);
            return standing?.RankMin is { } have && order.IndexOf(have) >= order.IndexOf(rank) && order.IndexOf(rank) >= 0;
        }
        if (state is null) return true;
        using var doc = JsonDocument.Parse($"[{r.GetRawText()}]");
        return state.AllMet(doc.RootElement) == true;
    }

    /// <summary>The skill's aurora as the simulators roll it, if its requirements are met, and the modifiers with its bonuses added.</summary>
    public static (SimAurora? Aurora, ModifierSet WithBonuses) Sim(GameData data, string entity, ModifierSet mods, PlayerState? state)
    {
        if (For(data, entity) is not { } ev || !RequirementsMet(data, ev, mods.Guild, state)) return (null, mods);
        return (new SimAurora(ev.Id, ev.DisplayName ?? ev.Id, ActionCtx.Num(ev.Json, "Chance"), (int)ActionCtx.Num(ev.Json, "Charges")), Apply(ev, mods));
    }

    /// <summary>Apply a known active event without rolling a new one or changing the cached modifiers.</summary>
    public static ModifierSet Apply(GameObject ev, ModifierSet mods)
    {
        var copy = new ModifierSet();
        copy.AddEntries(mods);
        if (ev.Json.TryGetProperty("Bonuses", out var b)) copy.Add(new ModifierSource("Aurora", ev.DisplayName ?? ev.Id), b);
        return copy;
    }
}
