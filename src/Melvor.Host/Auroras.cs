using System.Text.Json;
using Melvor.Calc;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Per-skill auroras (RareBonusesEvent in EntityConfig.GlobalTimedEvents; FINDINGS.md §13). Shown in Live &amp;
/// Stats only: the calculators don't add aurora bonuses, by design.
/// </summary>
internal static class Auroras
{
    private const double TicksPerSecond = 60;

    /// <summary>The skill's aurora (first RareBonusesEvent in its GlobalTimedEvents), or null.</summary>
    public static GameObject? For(GameData data, string entity) =>
        data.Get(GameData.EntityConfigType, entity) is { } cfg && cfg.Json.TryGetProperty("GlobalTimedEvents", out var ge) && ge.ValueKind == JsonValueKind.Array
            ? ge.EnumerateArray().Select(x => ActionCtx.Str(x, "Id")).OfType<string>().Select(id => data.Get("RareBonusesEvent", id)).FirstOrDefault(e => e is not null)
            : null;

    /// <summary>All of the event's requirements met (Mastery Guild ranks from <paramref name="guild"/>, the rest from the save).</summary>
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

    /// <summary>"Skilled Astrologer rank in the Woodcutting Mastery Guild" for a MasteryGuildRank requirement, else null.</summary>
    private static string? RequirementText(GameData data, GameObject ev)
    {
        if (!ev.Json.TryGetProperty("Requirements", out var reqs) || reqs.ValueKind != JsonValueKind.Array) return null;
        foreach (var r in reqs.EnumerateArray())
            if (ActionCtx.Str(r, "Type") == "MelvorBase:MasteryGuildRank" && r.TryGetProperty("Data", out var d)
                && ActionCtx.Str(d, "Rank") is { } rank && d.TryGetProperty("Component", out var c) && ActionCtx.Str(c, "Entity") is { } skill)
                return $"{data.Get("MasteryGuildRank", rank)?.DisplayName ?? Skills.Name(rank)} rank in the {Skills.Name(skill)} Mastery Guild";
        return null;
    }

    /// <summary>
    /// Every skill's aurora with its save state. An aurora rolls (Chance) on each 60 s timer fire while the skill
    /// is trained and nothing is held; once rolled it is held until the player activates it, and while activated
    /// each timer fire spends one charge (180 charges = 3 h of skilling).
    /// </summary>
    public static IReadOnlyList<LiveAuroraDto> Live(Lookups lk, SaveFile save, PlayerState state, string? activeEntity)
    {
        var data = lk.Data;
        var guild = new MasteryGuild(data).Read(save, state);
        var saved = save.ReadRareEvents().ToDictionary(x => x.EntityId, StringComparer.Ordinal);
        var result = new List<LiveAuroraDto>();
        foreach (var cfg in data.OfType(GameData.EntityConfigType))
        {
            if (For(data, cfg.Id) is not { } ev) continue;
            var s = saved.GetValueOrDefault(cfg.Id);
            bool held = s?.EventId == ev.Id;
            string status = held ? (s!.IsActivated ? "active" : "held") : "none";
            int charges = (int)ActionCtx.Num(ev.Json, "Charges");
            double? toRoll = s is null ? null : s.TicksLeft / TicksPerSecond;
            // Active: the next timer fire spends one charge, then one per minute.
            double? secondsLeft = !held ? null
                : s!.IsActivated ? Math.Max(0, s.ChargesLeft - 1) * 60 + (toRoll ?? 60)
                : s.ChargesLeft * 60.0;
            result.Add(new LiveAuroraDto(ev.Id, ev.DisplayName ?? ev.Id, ev.Icon, cfg.Id, Skills.Name(cfg.Id), Skills.Icon(cfg.Id),
                RequirementsMet(data, ev, guild, state), RequirementText(data, ev), status,
                held ? s!.ChargesLeft : 0, charges, secondsLeft, toRoll, ActionCtx.Num(ev.Json, "Chance"),
                cfg.Id == activeEntity, ev.Json.TryGetProperty("Bonuses", out var b) ? lk.Lines(b) : []));
        }
        return result.OrderBy(a => a.Status switch { "active" => 0, "held" => 1, _ => 2 })
            .ThenByDescending(a => a.Unlocked).ThenBy(a => a.SkillName, StringComparer.Ordinal).ToList();
    }
}
