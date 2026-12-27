// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using static Melvor.Calc.ActionCtx;

namespace Melvor.Calc;

/// <summary>A pet with a single unconditional ChancePerExperience trigger.</summary>
public sealed record SkillPet(string Id, string Entity, double ScaleFactor)
{
    public static SkillPet? From(GameObject pet)
    {
        static bool Absent(JsonElement obj, string key) =>
            !obj.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null;

        var json = pet.Json;
        if (json.ValueKind != JsonValueKind.Object || !Absent(json, "Goal") ||
            !json.TryGetProperty("Trigger", out var trigger) || Str(trigger, "Type") != "MelvorBase:ChancePerExperience" ||
            !trigger.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !Absent(data, "Chance") || !Absent(data, "Conditions") ||
            !data.TryGetProperty("Component", out var component) || Str(component, "Component") != "Experience" ||
            Str(component, "Entity") is not { Length: > 0 } entity) return null;
        double scale = Num(data, "ScaleFactor");
        return scale > 0 && double.IsFinite(scale) ? new SkillPet(pet.Id, entity, scale) : null;
    }

    // The game tries once per positive XP change d, with chance min(1, d / S).
    // For a fixed amount of XP, multiplying the miss chances gives at most
    // exp(-sum(d) / S). We can bound the odds without guessing the award sizes.
    public double ChanceAtXp(double xp) => -double.ExpM1(-Math.Max(0, xp) / ScaleFactor);
    public double MissAtXp(double xp) => Math.Exp(-Math.Max(0, xp) / ScaleFactor);

    /// <summary>Fresh XP to budget after any number of misses, rounded up to a whole point.</summary>
    public double AdditionalXp(double chance) => chance is > 0 and < 1
        ? Math.Ceiling(-double.LogP1(-chance) * ScaleFactor)
        : throw new ArgumentOutOfRangeException(nameof(chance));
}
