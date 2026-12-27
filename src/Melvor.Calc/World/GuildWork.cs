// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Events a calculator can distinguish from the number of completed actions.</summary>
public sealed record GuildEvents
{
    public double FishCaught { get; init; }
    public double FirstTryCatches { get; init; }
    public string? Bait { get; init; }
    public double Products { get; init; }
    public double PreservationChance { get; init; }
    public double SkippedSteps { get; init; }
    public double TreeDamage { get; init; }
    public double InstantCuts { get; init; }
    public double EarlyBreaks { get; init; }
    public double TechniqueXp { get; init; }
}

public enum GuildMeasure
{
    Action, Fish, Products, Steps, ItemGained, Value, Preserved, Skipped, Damage, Instant, Early,
    FirstTry, Bait, Level, Technique, Techniques, Assignments, CombatLoot, MinorNodes, MajorNodes, AstrologyEvent,
    JournalLevels, RareSpecies, Collectables, NamedSpecies, Pet, Harvest, AnimalHours, PetAnimals, Herd,
}

/// <summary>
/// A successful equip sets the Guild flag. Owning the item lets the player
/// perform that action, even if they must first retrieve it from a loadout.
/// </summary>
public sealed record GuildEquipment(string TaskId, string Item, string Name, string Slot, string? Toolbelt)
{
    public bool Complete(WorldSnapshot w) => w.GuildTasks.GetValueOrDefault(TaskId)?.TriggerMet == true;

    private bool Wearing(WorldSnapshot w) => Toolbelt is null
        ? w.Worn.Values.Any(s => !s.IsOccupied && s.Item == Item && s.Quantity > 0)
        : w.Toolbelts.TryGetValue(Toolbelt, out var tools) && tools.Values.Any(s => s.Item == Item && s.Quantity > 0);

    public bool Ready(WorldSnapshot w) => w.Stock(Item) >= 1 || Wearing(w)
        || Toolbelt is null && w.StoredGear.GetValueOrDefault(Item) > 0;

    public string Label => $"{Name} ({Slot})";
    public string Instruction(WorldSnapshot w) => Wearing(w)
        ? $"Unequip and re-equip {Label}"
        : Toolbelt is null && w.Stock(Item) < 1 && w.StoredGear.GetValueOrDefault(Item) > 0
            ? $"Switch to the loadout with {Name}, then unequip and re-equip it ({Slot})"
            : $"Equip {Label}";
}

/// <summary>
/// A single configured Guild task. Guild counters and keyed statistics are absolute on
/// each save. The event loop estimates the remaining amount from qualifying actions only.
/// </summary>
public sealed record GuildWork(string Id, string Key, GuildMeasure Measure, double Max)
{
    public GuildTaskCounter? Counter { get; init; }
    public string? Statistic { get; init; }
    public string? Subject { get; init; }
    public SkillPet? Pet { get; init; }
    public int TechniqueCap { get; init; }
    // Base recipe steps, ingredient counts, sale value, XP thresholds or unique discovery counters.
    public IReadOnlyDictionary<string, double>? Units { get; init; }

    public double Read(WorldSnapshot world) => Math.Clamp(Measure switch
    {
        GuildMeasure.Pet => world.Pets.Contains(Pet!.Id) ? 1 : 0,
        GuildMeasure.Herd => world.GuildTasks.GetValueOrDefault(Id)?.TriggerMet == true ? 1 : 0,
        GuildMeasure.Level => ExperienceTable.SkillLevel(world.Xp.GetValueOrDefault(Subject!).Value),
        GuildMeasure.Technique => MoreProgressReader.TechniqueLevel(world.Techniques.GetValueOrDefault(Subject!).Value, TechniqueCap),
        GuildMeasure.Techniques => Units!.Count(t => world.Techniques.GetValueOrDefault(t.Key).Value >= t.Value),
        GuildMeasure.MinorNodes or GuildMeasure.MajorNodes => Nodes(world),
        GuildMeasure.JournalLevels => Units!.Count(a => world.Journal.GetValueOrDefault(a.Key).Xp.Value >= a.Value),
        // The game rebuilds both counts when loading a save. Only the first
        // qualifying occurrence matters, even when the item stack doubled.
        GuildMeasure.RareSpecies or GuildMeasure.Collectables => Units!.Count(t => world.Statistics.GetValueOrDefault(t.Key) >= 1),
        _ when Counter is not null => Counter.Read(world.GuildTasks),
        _ => world.Statistics.GetValueOrDefault(Statistic!),
    }, 0, Max);

    private int Nodes(WorldSnapshot w)
    {
        int Count(ConstellationNodes n) => Measure == GuildMeasure.MajorNodes ? n.Major.Count : n.Minor.Count;
        return Subject is null ? w.Astrology.Values.Sum(Count)
            : w.Astrology.TryGetValue(Subject, out var saved) ? Count(saved) : 0;
    }

    public double Left(WorldSnapshot world) => Max - Read(world);

    // ActiveHarvestRecipeGoal counts the event once. ItemGainedStatistic
    // belongs to the skill's passive inventory and counts the entire stack.
    // A supplier may get the same logs while looking for seeds.
    internal double PassiveCredit(LaneEvent e) => (Key, Measure, e) switch
    {
        ("farming", GuildMeasure.Harvest, PlotHarvested h) when h.Recipe == Subject => 1,
        ("farming", GuildMeasure.ItemGained, PlotHarvested h) when h.Item == Subject => Math.Max(0, h.Quantity),
        ("ranching", GuildMeasure.ItemGained, RanchProduced tick) => tick.Items.GetValueOrDefault(Subject!),
        _ => 0,
    };

    // Only rebase this target on an actual save. Inside a rollout the XP budget is fixed.
    public double PetTarget(WorldSnapshot world, LuckLevel luck) =>
        world.Xp.GetValueOrDefault(Pet!.Entity).Value + (Left(world) > 0 ? Pet.AdditionalXp(luck.Quantile()) : 0);

    internal bool Accepts(PlanRow row) => Key is not ("farming" or "ranching") && (row.Skill is null || row.Skill == Key);

    /// <summary>Credit per hour on an eligible recipe. A supplier from a different skill cannot contribute.</summary>
    public double Rate(PlanRow row)
    {
        if (!Accepts(row)) return 0;
        var events = row.Guild;
        return Measure switch
        {
            GuildMeasure.Action => row.ActionsPerHour,
            GuildMeasure.Fish => events?.FishCaught ?? 0,
            GuildMeasure.Products => events?.Products ?? 0,
            GuildMeasure.Steps => row.ActionsPerHour * Units!.GetValueOrDefault(row.RowId),
            GuildMeasure.ItemGained => row.Gives.GetValueOrDefault(Subject!),
            GuildMeasure.Value => Value(row.Gives),
            GuildMeasure.Preserved => row.ActionsPerHour * (events?.PreservationChance ?? 0) * Units!.GetValueOrDefault(row.RowId),
            GuildMeasure.Skipped => events?.SkippedSteps ?? 0,
            GuildMeasure.Damage => events?.TreeDamage ?? 0,
            GuildMeasure.Instant => events?.InstantCuts ?? 0,
            GuildMeasure.Early => events?.EarlyBreaks ?? 0,
            GuildMeasure.FirstTry => events?.FirstTryCatches ?? 0,
            GuildMeasure.Bait => events?.Bait == Subject ? row.ActionsPerHour : 0,
            GuildMeasure.Level => row.XpPerHour,
            GuildMeasure.Technique => row.Progress?.GetValueOrDefault(Subject!) ?? 0,
            GuildMeasure.Techniques => events?.TechniqueXp ?? 0,
            _ => 0,
        };
    }

    private double Value(IReadOnlyDictionary<string, double> items)
    {
        double sum = 0;
        foreach (var (id, amount) in items)
            sum += amount * Units!.GetValueOrDefault(id);
        return sum;
    }
}

/// <summary>Train each required technique. A path can train several in the same run.</summary>
public sealed record TechniqueSet(IReadOnlyDictionary<string, double> Targets) : WorldGoal
{
    private double Need(WorldSnapshot w, string id) =>
        Math.Max(0, Targets.GetValueOrDefault(id) - w.Techniques.GetValueOrDefault(id).Value);

    public double RemainingXp(WorldSnapshot w) => Targets.Keys.Sum(id => Need(w, id));

    internal List<PlanRow> Paths(WorldSnapshot w, IReadOnlyList<PlanRow> rows)
    {
        var result = new List<PlanRow>();
        foreach (var row in rows)
        {
            if (row.Progress is null) continue;
            double rate = row.Progress.Where(p => Need(w, p.Key) > 0).Sum(p => p.Value);
            if (rate > 0) result.Add(row with { Guild = new GuildEvents { TechniqueXp = rate } });
        }
        return result;
    }

    internal Dictionary<string, double> Credit(WorldSnapshot w, PlanRow row, double hours)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (row.Progress is not null)
            foreach (var (id, rate) in row.Progress)
                if (Math.Min(Need(w, id), rate * hours) is var amount and > 0) result.Add(id, amount);
        return result;
    }
}
