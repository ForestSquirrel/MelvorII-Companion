using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record ModifierEntryDto(string Kind, string Source, double Value, string? NotCounted);

public sealed record ModifierPartDto(string Stat, double Total, IReadOnlyList<ModifierEntryDto> Entries);

public sealed record StatDto2(string Name, double Value, string Formula, IReadOnlyList<ModifierPartDto> Parts);

public sealed record ItemRateDto(ObjectRefDto Item, double PerHour, double Chance, int Quantity, string When);

public sealed record WoodcuttingRowDto(
    string Id, string Name, string? Icon, int LevelRequired, string? Requirement, bool Unlocked,
    double IntervalMs, int MaxHealth, double HitsPerCut, double LogsPerCut, double XpPerCut,
    double CutsPerHour, double LogsPerHour, double XpPerHour,
    ObjectRefDto Product, IReadOnlyList<ItemRateDto> Extras, IReadOnlyList<StatDto2> Breakdown);

public sealed record SkillCalcDto<T>(string Skill, int Level, double Xp, int ModifierCount, IReadOnlyList<string> Read,
    IReadOnlyList<string> NotYetRead, IReadOnlyList<string> Notes, IReadOnlyList<string> NotModelled, IReadOnlyList<T> Rows);

/// <summary>Skill calculators fed by the synced save's modifiers.</summary>
internal sealed class CalcView(Lookups lk, SaveWatcher? save)
{
    private (SaveFile? Save, ModifierSet Mods)? _cache;

    /// <summary>Modifiers are rebuilt only when a new save read arrives.</summary>
    private ModifierSet Mods()
    {
        var current = save?.Current;
        if (_cache is { } c && ReferenceEquals(c.Save, current)) return c.Mods;
        var mods = PlayerModifiers.Build(lk.Data, current);
        _cache = (current, mods);
        return mods;
    }

    private static ModifierPartDto Part(ModifierPart p) => new(p.Stat, p.Total,
        p.Counted.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, null))
            .Concat(p.Skipped.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, e.Unevaluated))).ToList());

    private static StatDto2 Stat(StatBreakdown b) => new(b.Name, b.Value, b.Formula, b.Parts.Select(Part).ToList());

    public SkillCalcDto<WoodcuttingRowDto> Woodcutting()
    {
        var mods = Mods();
        double xp = save?.Current?.ReadExperience().GetValueOrDefault(Melvor.Calc.Woodcutting.Entity) ?? 0;
        int level = save?.Current is null ? 99 : ExperienceTable.LevelFromXp(xp);
        var rows = Melvor.Calc.Woodcutting.All(lk.Data, lk.Skills, mods, level).Select(r =>
        {
            var recipe = lk.Data.Get("WoodcuttingRecipe", r.RecipeId);
            string? req = recipe is null ? null : lk.Skills.DescribeRequirements(recipe);
            // Level 0 trees are gated by something else (quests, items): we can't tell if it's met yet.
            bool unlocked = r.Unlocked && r.LevelRequired > 0;
            return new WoodcuttingRowDto(r.RecipeId, r.Name, r.Icon, r.LevelRequired, req, unlocked,
                r.IntervalMs, r.MaxHealth, r.HitsPerCut, r.ProductQuantity * (1 + r.DoublingChance), r.XpPerCut,
                r.CutsPerHour, r.LogsPerHour, r.XpPerHour, lk.Ref("Item", r.ProductId),
                r.ExtraItems.Select(x => new ItemRateDto(lk.Ref("Item", x.ItemId), x.PerHour, x.Chance, x.Quantity, x.When)).ToList(),
                r.Breakdown.Select(Stat).ToList());
        }).ToList();
        return new SkillCalcDto<WoodcuttingRowDto>("Woodcutting", level, xp, mods.Entries.Count, PlayerModifiers.Read, mods.NotYetRead,
            mods.Notes, ["Overgrowth effects"], rows);
    }
}
