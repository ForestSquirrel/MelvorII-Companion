// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
namespace Melvor.Calc.World;

/// <summary>
/// Actions of the named rows since the first save. Only some skills keep a lifetime
/// counter by row. An ambiguous interval stays uncredited rather than counting a
/// different recipe or a supplier as part of this goal.
/// </summary>
public sealed record ActionProgress(double Done = 0, bool Uncertain = false)
{
    public static string? TrackingNote(string key) => key switch
    {
        "hunting" or "astrology" => null,
        "agility" => "The save counts courses. The selected path is inferred from the activity at each save.",
        "thieving" => "Completed targets are estimated from XP and successful stages. A successful stage alone may leave the job unfinished.",
        "herblore" => "Bottles are estimated from XP while the selected recipe is active.",
        _ => "The save counts actions across this skill. Credit for the selected activity is inferred from the saves.",
    };

    internal ActionProgress Observe(WorldGoal.Actions goal, string skill, IWorldRates rates, Observation before, Observation after)
    {
        string entity = rates.SkillEntity(skill)!;
        var ids = goal.RowIds!;
        var start = before.World.WithAllStock();
        var end = after.World;
        double Delta(string suffix, string? id = null)
        {
            string key = entity + suffix + (id is null ? "" : WorldSnapshot.StatisticKeySeparator + id);
            return Math.Max(0, end.Statistics.GetValueOrDefault(key) - start.Statistics.GetValueOrDefault(key));
        }

        ActionProgress Add(double n) => this with { Done = Math.Min(goal.Count, Done + n) };
        if (skill == "hunting") return Add(ids.Sum(id => Delta("AnimalTrapped", id)));
        if (skill == "astrology") return Add(ids.Sum(id => Delta("TimesConstellationStudied", id)));

        // A save may show the beginning or end of work, including a return to idle.
        // If both saves name different activities within the skill, do not credit
        // an aggregate count unless both activities are part of this goal.
        string? first = before.Entity == entity ? before.RowId : null;
        string? last = after.Entity == entity ? after.RowId : null;
        bool selected = (before.Entity != entity || first is not null) && (after.Entity != entity || last is not null)
            && (first is not null || last is not null)
            && (first is null || ids.Contains(first)) && (last is null || ids.Contains(last));
        var ambiguous = this with { Uncertain = true };
        if (skill == "agility")
        {
            // Different paths through one course share a single statistic.
            double completed = ids.Select(id => id.Split('/')[0]).Distinct(StringComparer.Ordinal).Sum(course => Delta("CourseCompleted", course));
            return completed == 0 ? this : selected ? Add(completed) : ambiguous;
        }

        if (skill is "herblore" or "thieving")
        {
            double xp = end.Xp.GetValueOrDefault(entity).Value - start.Xp.GetValueOrDefault(entity).Value;
            if (!(xp > 0)) return this;
            double stages = skill == "thieving" ? ids.Sum(id => Delta("SuccessfulAction", id)) : double.PositiveInfinity;
            if (stages == 0) return this;
            if (!selected || (first is not null && last is not null && first != last)) return ambiguous;
            var row = rates.SavedRates.Rows(start, skill).FirstOrDefault(r => r.RowId == (first ?? last) && r.Variant == (first is null ? after.Variant : before.Variant));
            if (row is not { XpPerHour: > 0, ActionsPerHour: > 0 }) return ambiguous;
            double estimate = Math.Round(xp * row.ActionsPerHour / row.XpPerHour);
            return Add(Math.Min(stages, estimate));
        }

        double actions = Delta(skill switch
        {
            "woodcutting" => "Cuts",
            "fishing" => "TotalCatches",
            "mining" => "RocksBroken",
            "firemaking" => "FiresLit",
            "cooking" => "RecipesAttempted",
            _ => "RecipesCreated",
        });
        if (actions == 0) return this;
        if (selected) return Add(actions);
        if (first is not null && first == last) return this;
        return ambiguous;
    }
}
