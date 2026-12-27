// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>
/// Which levels can change a calculator table with the same equipment? A Smithing level
/// can unlock a Firemaking recipe, but must not rebuild every other skill in every rollout.
/// </summary>
internal sealed class PlanLevelInputs
{
    internal readonly record struct Key(string Skill, int Level, int Scale, string Requirements);

    private sealed record Table(string Entity, string? Scale, (string Skill, int Level)[] Conditions);
    private readonly Dictionary<string, Table> _tables = new(StringComparer.Ordinal);

    public PlanLevelInputs(Lookups lookups, CalcView calc)
    {
        string[] fields = ["Requirements", "UnlockRequirements", "AccessRequirements", "SecondaryRequirements", "TraplessRequirements"];
        foreach (var (key, entity) in CalcView.SkillKeys)
        {
            if (key == "agility" || calc.SourceType(key) is not { } type) continue;
            IEnumerable<string> types = key switch
            {
                "thieving" => [type, "ThievingLocation", "ThievingDistraction", "ThievingHeistBonus"],
                "firemaking" => [type, "FiremakingEvent"],
                "ranching" => [type, "RanchingEnclosure"],
                _ => [type],
            };
            var conditions = types.SelectMany(t => lookups.Data.OfType(t)
                    .Where(x => t != "ArtisanRecipe" || lookups.Skills.SkillOf(t, x.Id) == entity))
                .SelectMany(x => Skills.LevelRequirements(x.Json, fields))
                .Where(r => r.Skill != entity).Distinct().ToArray();
            // The Terra node scales rock breaks with Strength. Food use depends on maximum HP.
            string? scale = key switch
            {
                "mining" => "MelvorBase:Strength",
                "thieving" => "MelvorBase:Hitpoints",
                _ => null,
            };
            _tables.Add(key, new Table(entity, scale, conditions));
        }
    }

    private static int Level(WorldSnapshot w, string entity) => ExperienceTable.SkillLevel(w.Xp.GetValueOrDefault(entity).Value);

    public Key For(WorldSnapshot world, string skill)
    {
        if (!_tables.TryGetValue(skill, out var table)) return new(skill, 0, 0, "");
        string met = string.Create(table.Conditions.Length, (table, world), static (span, state) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                var (entity, level) = state.table.Conditions[i];
                span[i] = Level(state.world, entity) >= level ? '1' : '0';
            }
        });
        return new(skill, Level(world, table.Entity), table.Scale is { } scale ? Level(world, scale) : 0, met);
    }
}
