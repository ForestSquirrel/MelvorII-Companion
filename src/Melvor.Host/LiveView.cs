using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// The Live & Stats workspace: what the save says the player is doing right now, the calculator row
/// for that one action, time to the next level, and the pets (with the live drop odds).
/// </summary>
internal sealed class LiveView(Lookups lk, SaveWatcher? save)
{
    public CalcView? Calc { get; set; }

    private GameData Data => lk.Data;

    public LiveDto? Get()
    {
        var current = save?.Current;
        if (current is null) return null;
        var header = current.Header;
        if (string.IsNullOrEmpty(header.ActiveEntityName)) return null;

        var state = new PlayerState(current);
        var entityId = ResolveEntity(header.ActiveEntityName, header.ActiveEntityIcon);
        string entityName = entityId is null ? header.ActiveEntityName : Skills.Name(entityId);
        string kind = entityId == "MelvorBase:Combat" ? "combat" : entityId is not null ? "skill" : "other";

        CalcRowDto? activity = null;
        string? skillKey = null;
        double? xpPerHour = null;
        string? activityNote = null;
        string? actionId = null;

        if (entityId is not null && Calc is not null && Calc.SkillKey(entityId) is { } key)
        {
            skillKey = key;
            var table = Calc.Table(key, new Dictionary<string, string?>());
            activity = FindActivity(table, key, header.ActiveActionName, current);
            if (activity is not null)
            {
                xpPerHour = activity.Values.TryGetValue("xp", out var x) ? x : null;
                actionId = activity.Id;
                if (key == "astrology")
                    activityNote = NextNodeNote(activity);
            }
        }

        // Time to the next level from this activity's XP rate.
        int level = entityId is null ? 0 : state.Level(entityId);
        double xp = entityId is null ? 0 : state.Xp.GetValueOrDefault(entityId);
        double? hoursToNext = null;
        if (entityId is not null && xpPerHour is { } xph and > 0)
        {
            double toNext = ExperienceTable.XpForLevel(level + 1) - xp;
            hoursToNext = Math.Max(0, toNext) / xph;
        }

        return new LiveDto(
            entityId, entityName, StripRes(header.ActiveEntityIcon),
            actionId, header.ActiveActionName, StripRes(header.ActiveActionIcon), kind,
            skillKey, level, xp, xpPerHour, hoursToNext, activityNote,
            Loadout(current, entityId), Pets(state, entityId, xpPerHour), activity);
    }

    /// <summary>
    /// The calculator row for what the save says the player is doing. Agility is special: the save's
    /// "active action" is the course (CurrentDescription = the course), while the calculator rows are
    /// per path, so read the exact course + path from the agility Action component and match by id.
    /// </summary>
    private CalcRowDto? FindActivity(CalcTableDto? table, string key, string activeActionName, SaveFile save)
    {
        if (table is null) return null;
        if (key == "agility")
        {
            var (course, path) = save.ReadAgilityCurrentPath();
            if (course is not null && path is not null)
            {
                string full = $"{course}/{path}";
                var exact = table.Rows.FirstOrDefault(r => r.Id == full);
                if (exact is not null) return exact;
            }
            if (course is not null)
                return table.Rows.FirstOrDefault(r => r.Id.StartsWith(course + "/", StringComparison.Ordinal));
            return null;
        }
        return table.Rows.FirstOrDefault(r => NameMatches(r.Name, activeActionName)
            || r.Id.EndsWith(":" + activeActionName, StringComparison.Ordinal));
    }

    private static string? NextNodeNote(CalcRowDto row)
    {
        double? next = row.Values.TryGetValue("next", out var n) ? n : null;
        double? major = row.Values.TryGetValue("nextmajor", out var m) ? m : null;
        if (next is null && major is null) return null;
        var parts = new List<string>();
        if (next is { } a) parts.Add($"next node in {Hours(a)}");
        if (major is { } b) parts.Add($"next major in {Hours(b)}");
        return string.Join(" · ", parts);
    }

    private static string Hours(double h) => h < 1 ? $"{Math.Round(h * 60)} min" : h < 48 ? $"{h:0.#} h" : $"{h / 24:0.#} d";

    private IReadOnlyList<ObjectRefDto> Loadout(SaveFile save, string? entityId)
    {
        var list = new List<ObjectRefDto>();
        if (entityId == "MelvorBase:Combat")
        {
            if (save.ReadEquipment() is { } eq)
                foreach (var s in eq.Slots.Where(s => s.ItemId is not null))
                    list.Add(lk.Ref("Item", s.ItemId!));
        }
        else if (entityId is not null && save.ReadToolbelts().TryGetValue(entityId, out var belt))
            foreach (var (_, v) in belt) list.Add(lk.Ref("Item", v.Item));
        return list;
    }

    private IReadOnlyList<LivePetDto> Pets(PlayerState state, string? entityId, double? xpPerHour)
    {
        var result = new List<LivePetDto>();
        foreach (var pet in Data.OfType("Pet"))
        {
            bool obtained = state.Pets.Contains(pet.Id);
            var (triggerEntity, scaleFactor) = TriggerOf(pet.Json);

            // Drop odds per hour for the current activity (only the pet of the skill being trained).
            double? perHour = null;
            if (!obtained && entityId is not null && xpPerHour is { } xph and > 0
                && triggerEntity == entityId && scaleFactor > 0)
                perHour = xph / scaleFactor;

            // Cumulative odds at the player's current total XP in that skill: P(have) = 1 − e^(−X/SF).
            double? chanceHave = null, chanceMissing = null;
            if (triggerEntity is not null && scaleFactor > 0
                && state.Xp.TryGetValue(triggerEntity, out var totalXp) && totalXp >= 0)
            {
                chanceMissing = Math.Exp(-totalXp / scaleFactor);
                chanceHave = 1 - chanceMissing;
            }

            result.Add(new LivePetDto(pet.Id, pet.DisplayName ?? Skills.Name(pet.Id), pet.Icon, obtained, perHour,
                chanceHave, chanceMissing, pet.Json.TryGetProperty("Bonuses", out var b) ? lk.Lines(b) : []));
        }
        return result.OrderByDescending(p => p.Obtained).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>The skill entity and scale factor a ChancePerExperience pet listens to, or (null, 0).</summary>
    private static (string? Entity, double ScaleFactor) TriggerOf(System.Text.Json.JsonElement pet)
    {
        if (pet.TryGetProperty("Trigger", out var trig) && trig.ValueKind == System.Text.Json.JsonValueKind.Object
            && trig.TryGetProperty("Data", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Object
            && d.TryGetProperty("Component", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object
            && c.TryGetProperty("Entity", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String
            && d.TryGetProperty("ScaleFactor", out var sf) && sf.ValueKind == System.Text.Json.JsonValueKind.Number)
            return (e.GetString(), sf.GetDouble());
        return (null, 0);
    }

    private string? ResolveEntity(string name, string? icon)
    {
        icon = StripRes(icon);
        foreach (var cfg in Data.OfType(GameData.EntityConfigType))
        {
            if (Skills.Name(cfg.Id) == name || (icon is not null && Skills.Icon(cfg.Id) == icon)) return cfg.Id;
        }
        return null;
    }

    private static string? StripRes(string? icon) =>
        icon is not null && icon.StartsWith("res://", StringComparison.Ordinal) ? icon["res://".Length..] : icon;

    private static bool NameMatches(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
