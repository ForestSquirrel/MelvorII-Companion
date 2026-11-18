using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Calc;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Host;

public sealed record ModifierEntryDto(string Kind, string Source, double Value, string? NotCounted);

public sealed record ModifierPartDto(string Stat, double Total, IReadOnlyList<ModifierEntryDto> Entries);

public sealed record StatDto2(string Name, double Value, string Formula, IReadOnlyList<ModifierPartDto> Parts);

public sealed record ItemRateDto(ObjectRefDto Item, double PerHour, double Chance, int Quantity, string When);

/// <summary>A column of a calculator table. Format: seconds (value in ms), percent, number, int, hours.</summary>
public sealed record CalcColumnDto(string Key, string Label, string Format, bool Sortable = false, bool Primary = false);

public sealed record CalcRowDto(
    string Id, string Name, string? Icon, string? Group, int LevelRequired, string? Requirement, bool Unlocked,
    IReadOnlyDictionary<string, double?> Values,
    IReadOnlyList<ItemRateDto> Items, IReadOnlyList<ItemRateDto> Costs, IReadOnlyList<StatDto2> Breakdown);

public sealed record CalcOptionDto(string Key, string Label, IReadOnlyList<ObjectRefDto> Choices, string? Selected, string NoneLabel = "None");

public sealed record CalcTableDto(
    string Skill, string Name, string Icon, int Level, int ModifierCount,
    IReadOnlyList<string> Read, IReadOnlyList<string> NotYetRead, IReadOnlyList<string> Notes, IReadOnlyList<string> NotModelled,
    IReadOnlyList<CalcColumnDto> Columns, IReadOnlyList<CalcOptionDto> Options, IReadOnlyList<CalcRowDto> Rows);

public sealed record CalcSkillDto(string Key, string Name, string Icon, int Level);

/// <summary>Skill calculators fed by the synced save's modifiers, as generic tables for the UI.</summary>
internal sealed class CalcView(Lookups lk, SaveWatcher? save)
{
    private (SaveFile? Save, ModifierSet Mods, PlayerState? State)? _cache;

    private static readonly (string Key, string Entity)[] Skills =
    [
        ("woodcutting", "MelvorBase:Woodcutting"), ("fishing", "MelvorBase:Fishing"), ("mining", "MelvorBase:Mining"),
        ("thieving", "MelvorBase:Thieving"), ("smithing", "MelvorBase:Smithing"), ("crafting", "MelvorBase:Crafting"),
        ("fletching", "MelvorBase:Fletching"), ("runecrafting", "MelvorBase:Runecrafting"), ("beastcrafting", "MelvorBase:Beastcrafting"),
        ("firemaking", "MelvorBase:Firemaking"), ("cooking", "MelvorBase:Cooking"), ("astrology", "MelvorBase:Astrology"),
        ("herblore", "MelvorBase:Herblore"), ("hunting", "MelvorBase:Hunting"), ("agility", "MelvorBase:Agility"),
        ("farming", "MelvorBase:Farming"), ("ranching", "MelvorBase:Ranching"),
    ];

    private static ObjectRefDto Choice(string id, string name) => new(id, "Option", name, null);

    /// <summary>Modifiers and player state are rebuilt only when a new save read arrives.</summary>
    private (ModifierSet Mods, PlayerState? State) Load()
    {
        var current = save?.Current;
        if (_cache is { } c && ReferenceEquals(c.Save, current)) return (c.Mods, c.State);
        var mods = PlayerModifiers.Build(lk.Data, current);
        var state = current is null ? null : new PlayerState(current);
        _cache = (current, mods, state);
        return (mods, state);
    }

    /// <summary>A copy of the player's modifiers to add calculator options (bait…) to.</summary>
    private static ModifierSet Copy(ModifierSet mods)
    {
        var copy = new ModifierSet();
        copy.AddEntries(mods);
        return copy;
    }

    private int Level(PlayerState? state, string entity) => state is null ? 99 : state.Level(entity);

    public IReadOnlyList<CalcSkillDto> List()
    {
        var (_, state) = Load();
        return Skills.Select(s => new CalcSkillDto(s.Key, Melvor.Core.Data.Skills.Name(s.Entity), Melvor.Core.Data.Skills.Icon(s.Entity), Level(state, s.Entity))).ToList();
    }

    private static ModifierPartDto Part(ModifierPart p) => new(p.Stat, p.Total,
        p.Counted.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, null))
            .Concat(p.Skipped.Select(e => new ModifierEntryDto(e.Source.Kind, e.Source.Name, e.Value, e.Unevaluated))).ToList());

    private static IReadOnlyList<StatDto2> Stats(IEnumerable<StatBreakdown> b) =>
        b.Select(s => new StatDto2(s.Name, s.Value, s.Formula, s.Parts.Select(Part).ToList())).ToList();

    private IReadOnlyList<ItemRateDto> Items(IEnumerable<ItemRate> rates) =>
        rates.Select(x => new ItemRateDto(lk.Ref("Item", x.ItemId), x.PerHour, x.Chance, x.Quantity, x.When)).ToList();

    private ItemRateDto Currency(string id, double perHour, string when) => new(lk.Ref("Currency", id), perHour, 1, 0, when);

    private IReadOnlyList<ItemRateDto> Costs(IEnumerable<IngredientRate> ing) =>
        ing.Select(x => new ItemRateDto(lk.Ref(x.Type, x.Id), x.PerHour, 1, (int)Math.Round(x.PerAction), "spent")).ToList();

    private string? Req(string type, string id)
    {
        if (lk.Data.Get(type, id) is not { } o) return null;
        string? req = lk.Skills.DescribeRequirements(o);
        return QuestOnly(o) ? (req is null ? "Quest only" : req + " · quest only") : req;
    }

    /// <summary>Shown only while a quest step is active (DisplayRequirements: QuestStepActive). Quest progress isn't read yet.</summary>
    private static bool QuestOnly(GameObject o) =>
        o.Json.TryGetProperty("DisplayRequirements", out var d) && d.ValueKind == JsonValueKind.Array
        && d.EnumerateArray().Any(r => r.TryGetProperty("Type", out var t) && t.GetString() is "MelvorBase:QuestStepActive" or "MelvorBase:QuestTaskGoalActive");

    /// <summary>
    /// Unlocked = the calculator's level check AND every requirement the save lets us check
    /// (toolbelt items, shop purchases, statistics…). Unknown requirement kinds don't lock.
    /// </summary>
    private bool Unlocked(PlayerState? state, string type, string id, bool levelOk)
    {
        if (!levelOk) return false;
        if (lk.Data.Get(type, id) is { } q && QuestOnly(q)) return false;
        if (state is null || lk.Data.Get(type, id) is not { } o) return levelOk;
        bool? met = true;
        foreach (var key in new[] { "Requirements", "AccessRequirements", "SecondaryRequirements" })
            if (o.Json.TryGetProperty(key, out var r) && state.AllMet(r) == false) met = false;
        return met != false;
    }

    /// <summary>Hours the bank can keep this going: min over ingredients of owned ÷ spent per hour.</summary>
    private double? BankLasts(IEnumerable<IngredientRate> costs)
    {
        if (save?.Current is null) return null;
        double hours = double.PositiveInfinity;
        foreach (var c in costs.Where(c => c.Type == "Item" && c.PerHour > 0))
            hours = Math.Min(hours, save.Bank.GetValueOrDefault(c.Id) / c.PerHour);
        return double.IsInfinity(hours) ? null : hours;
    }

    private static Dictionary<string, double?> V(params (string Key, double? Value)[] values) => values.ToDictionary(v => v.Key, v => v.Value);

    public CalcTableDto? Table(string key, IReadOnlyDictionary<string, string?> options)
    {
        var skill = Skills.FirstOrDefault(s => s.Key == key);
        if (skill.Entity is null) return null;
        var (mods, state) = Load();
        int level = Level(state, skill.Entity);
        var notModelled = new List<string>();
        var opts = new List<CalcOptionDto>();
        IReadOnlyList<CalcColumnDto> cols;
        List<CalcRowDto> rows;

        switch (key)
        {
            case "woodcutting":
                notModelled.Add("Overgrowth effects");
                cols = [Col("interval", "Hit every", "seconds"), Col("health", "Health", "int"), Col("hits", "Hits / tree", "number", true),
                    Col("output", "Logs / h", "number", true), Col("xp", "XP / h", "number", true, true)];
                rows = Woodcutting.All(lk.Data, lk.Skills, mods, level).Select(r => Row(r.RecipeId, r.Name, r.Icon, null, r.LevelRequired,
                    Req("WoodcuttingRecipe", r.RecipeId), Unlocked(state, "WoodcuttingRecipe", r.RecipeId, r.Unlocked),
                    V(("interval", r.IntervalMs), ("health", r.MaxHealth), ("hits", r.HitsPerCut), ("output", r.LogsPerHour), ("xp", r.XpPerHour)),
                    [new ItemRateDto(lk.Ref("Item", r.ProductId), r.LogsPerHour, 1, r.ProductQuantity, "per tree"), .. Items(r.ExtraItems)], [], r.Breakdown)).ToList();
                break;

            case "fishing":
            {
                var baits = Fishing.Baits(lk.Data).ToList();
                string? baitId = options.GetValueOrDefault("bait");
                var fmods = mods;
                if (baitId is not null && baits.FirstOrDefault(b => b.Id == baitId) is { } bait)
                {
                    fmods = Copy(mods);
                    Fishing.AddBait(fmods, bait);
                }
                opts.Add(new CalcOptionDto("bait", "Bait", baits.Select(b => lk.Ref("Item", b.Id)).ToList(), baitId));
                notModelled.Add("Priority fish");
                cols = [Col("interval", "Avg cast", "seconds"), Col("fish", "Fish chance", "percent", true), Col("xp", "XP / h", "number", true, true),
                    Col("gp", "Junk → GP / h", "number")];
                rows = Fishing.All(lk.Data, lk.Skills, fmods, level).Select(r => Row(r.RecipeId, r.Name, r.Icon, r.Location, r.LevelRequired,
                    Req("FishingRecipe", r.RecipeId), Unlocked(state, "FishingRecipe", r.RecipeId, r.Unlocked),
                    V(("interval", (r.MinIntervalMs + r.MaxIntervalMs) / 2), ("fish", r.FishChance), ("xp", r.XpPerHour), ("gp", r.JunkGpPerHour)),
                    Items(r.Items), [], r.Breakdown)).ToList();
                break;
            }

            case "mining":
                cols = [Col("interval", "Hit every", "seconds"), Col("hits", "Hits / rock", "number", true), Col("ore", "Ore / rock", "number"),
                    Col("output", "Ore / h", "number", true), Col("xp", "XP / h", "number", true, true)];
                rows = Mining.All(lk.Data, lk.Skills, mods, level).Select(r => Row(r.RecipeId, r.Name, r.Icon, null, r.LevelRequired,
                    Req("MiningRecipe", r.RecipeId), Unlocked(state, "MiningRecipe", r.RecipeId, r.Unlocked),
                    V(("interval", r.IntervalMs), ("hits", r.HitsPerRock), ("ore", r.OrePerRock), ("output", r.OrePerHour), ("xp", r.XpPerHour)),
                    [new ItemRateDto(lk.Ref("Item", r.ProductId), r.OrePerHour, 1, 1, "per rock"), .. Items(r.Extras)], [], r.Breakdown)).ToList();
                break;

            case "thieving":
                notModelled.Add("Same-area pickpocketing");
                cols = [Col("interval", "Attempt every", "seconds"), Col("success", "Success", "percent", true), Col("stages", "Successes / completion", "number"),
                    Col("xp", "XP / h", "number", true, true), Col("gp", "Currency / h", "number", true), Col("damage", "Damage taken / h", "number")];
                rows = Thieving.All(lk.Data, lk.Skills, mods, level).Select(r => Row(r.RecipeId, r.Name, r.Icon, $"{r.Location} · {r.RecipeType}",
                    r.LevelRequired, Req("ThievingRecipe", r.RecipeId), Unlocked(state, "ThievingRecipe", r.RecipeId, r.Unlocked),
                    V(("interval", r.IntervalMs), ("success", r.SuccessChance), ("stages", r.SuccessesPerCompletion), ("xp", r.XpPerHour),
                        ("gp", r.CurrencyPerHour), ("damage", r.DamagePerHour)),
                    [.. (r.CurrencyId is null ? [] : new[] { Currency(r.CurrencyId, r.CurrencyPerHour, "per success") }), .. Items(r.Items)], [], r.Breakdown)).ToList();
                break;

            case "smithing" or "crafting" or "fletching" or "runecrafting" or "beastcrafting":
                notModelled.Add("Alternative reward modes (Astral Offerings, Sacrificial Anvil)");
                cols = CraftCols(steps: true);
                rows = Artisan.All(lk.Data, lk.Skills, mods, skill.Entity, level).Select(r => CraftRow("ArtisanRecipe", r, state)).ToList();
                break;

            case "firemaking":
                notModelled.Add("Lighting bonfires");
                cols = CraftCols(steps: false);
                rows = Firemaking.All(lk.Data, lk.Skills, mods, level, state).Select(r => CraftRow("FiremakingRecipe", r, state)).ToList();
                break;

            case "cooking":
                cols = [Col("interval", "Cook every", "seconds"), Col("success", "Success", "percent", true), Col("kept", "Ingredients kept", "percent"),
                    Col("crafts", "Cooks / h", "number"), Col("xp", "XP / h", "number", true, true), Col("lasts", "Bank lasts", "hours", true)];
                rows = Cooking.All(lk.Data, lk.Skills, mods, level).Select(r => CraftRow("CookingRecipe", r, state)).ToList();
                break;

            case "astrology":
                cols = [Col("interval", "Study every", "seconds"), Col("knowledge", "Knowledge / h", "number", true), Col("xp", "XP / h", "number", true, true),
                    Col("next", "Next node in", "hours", true)];
                rows = Melvor.Calc.Astrology.All(lk.Data, mods, level, state).Select(r => Row(r.ConstellationId, r.Name, r.Icon,
                    $"{r.MinorNodesUnlocked} nodes unlocked · {r.Knowledge:0} knowledge", r.LevelRequired, r.Requirement,
                    Unlocked(state, "AstrologyConstellation", r.ConstellationId, r.Unlocked),
                    V(("interval", r.IntervalMs), ("knowledge", r.KnowledgePerHour), ("xp", r.XpPerHour), ("next", r.HoursToNextNode)),
                    Items(r.Items), [], [.. r.Breakdown, .. r.Events.Select(e => new StatBreakdown($"Event: {e.Name}", e.PerHour,
                        $"{e.Kind}, {e.Chance:P4} per study → {e.PerHour:0.###} per hour", []))])).ToList();
                break;

            case "herblore":
                cols = [Col("interval", "Avg per bottle", "seconds"), Col("kept", "Ingredients kept", "percent"), Col("doubling", "Doubling", "percent"),
                    Col("crafts", "Potions / h", "number", true), Col("xp", "XP / h", "number", true, true), Col("lasts", "Bank lasts", "hours", true)];
                rows = Herblore.All(lk.Data, lk.Skills, mods, level).Select(r => CraftRow("HerbloreRecipe", r, state)).ToList();
                break;

            case "hunting":
            {
                string? trapOpt = options.GetValueOrDefault("trap");
                var trap = trapOpt switch { "best" => TrapChoice.Best, "trapless" => TrapChoice.Trapless, _ => TrapChoice.Basic };
                bool bait = options.GetValueOrDefault("bait") == "on";
                opts.Add(new CalcOptionDto("trap", "Trap", [Choice("best", "Best trap in bank"), Choice("trapless", "Trapless (where unlocked)")], trapOpt, "Basic trap"));
                opts.Add(new CalcOptionDto("bait", "Bait", [Choice("on", "Preferred bait")], bait ? "on" : null, "No bait"));
                notModelled.Add("Trap fail bonuses, journal level bonuses, surveying XP and insights");
                var journal = save?.Current is { } sv ? sv.ReadHuntingJournal() : new Dictionary<string, (bool, double)>();
                cols = [Col("cycle", "Per catch", "seconds"), Col("track", "Track chance", "percent"), Col("trap", "Trap chance", "percent", true),
                    Col("steps", "Steps", "number"), Col("size", "Size ×", "number"), Col("xp", "XP / h", "number", true, true), Col("lasts", "Bank lasts", "hours", true)];
                rows = Hunting.All(lk.Data, lk.Skills, mods, level, state, journal, save?.Current is null ? null : save.Bank, trap, bait)
                    .Select(r => Row(r.AnimalId, r.Name, r.Icon, $"{r.Location} · {r.Method} · journal {r.JournalLevel}", r.LevelRequired,
                        Req("HuntingAnimal", r.AnimalId), Unlocked(state, "HuntingAnimal", r.AnimalId, r.Unlocked),
                        V(("cycle", r.SecondsPerCatch * 1000), ("track", r.TrackSuccess), ("trap", r.TrapSuccess), ("steps", r.StepsPerHunt),
                            ("size", r.SizeMultiplier), ("xp", r.XpPerHour), ("lasts", BankLasts(r.Costs))),
                        Items(r.Items), Costs(r.Costs), r.Breakdown)).ToList();
                break;
            }

            case "agility":
            {
                notModelled.Add("Dying (toolbelt item loss), technique XP, timed rewards use the clean-run time");
                var tech = save?.Current is { } sv ? sv.ReadAgilityTechniques() : new Dictionary<string, double>();
                cols = [Col("run", "Per run", "seconds"), Col("clean", "Clean run", "percent", true), Col("fails", "Fails / run", "number"),
                    Col("runs", "Runs / h", "number", true), Col("xp", "XP / h", "number", true, true), Col("damage", "Damage / h", "number"),
                    Col("lasts", "Bank lasts", "hours", true)];
                rows = Agility.All(lk.Data, lk.Skills, mods, level, tech).Select(r => Row($"{r.CourseId}/{r.PathId}", r.Name, r.Icon, r.Location,
                    r.LevelRequired, Req("AgilityCourse", r.CourseId), Unlocked(state, "AgilityCourse", r.CourseId, r.Unlocked),
                    V(("run", r.SecondsPerRun * 1000), ("clean", r.CleanRunChance), ("fails", r.FailsPerRun), ("runs", r.RunsPerHour),
                        ("xp", r.XpPerHour), ("damage", r.DamagePerHour), ("lasts", BankLasts(r.Costs))),
                    Items(r.Items), Costs(r.Costs), r.Breakdown)).ToList();
                break;
            }

            case "farming":
            {
                var composts = Farming.Composts(lk.Data).ToList();
                string? compost = options.GetValueOrDefault("compost");
                if (compost is not null && composts.All(c => c.Id != compost)) compost = null;
                bool water = options.GetValueOrDefault("water") == "on";
                opts.Add(new CalcOptionDto("compost", "Compost", composts.Select(c => lk.Ref("Item", c.Id)).ToList(), compost, "No compost"));
                opts.Add(new CalcOptionDto("water", "Watering", [Choice("on", "Watered")], water ? "on" : null, "Not watered"));
                notModelled.Add("Automation (wine) costs, flower bonuses, the grain mill; rates are per plot");
                cols = [Col("cycle", "Cycle", "hours"), Col("harvests", "Harvests", "int"), Col("product", "Per harvest", "number"),
                    Col("output", "Product / h / plot", "number", true), Col("xp", "XP / h / plot", "number", true, true), Col("plots", "Plots", "int")];
                rows = Farming.All(lk.Data, lk.Skills, mods, level, compost, water).Select(r => Row(r.RecipeId, r.Name, r.Icon, r.Category,
                    r.LevelRequired, Req("FarmingRecipe", r.RecipeId), Unlocked(state, "FarmingRecipe", r.RecipeId, r.Unlocked),
                    V(("cycle", r.HoursPerCycle), ("harvests", r.Harvests), ("product", r.ProductPerHarvest), ("output", r.ProductPerHourPerPlot),
                        ("xp", r.XpPerHourPerPlot), ("plots", r.PlotsInCategory)),
                    Items(r.Items), Costs(r.Costs), r.Breakdown)).ToList();
                break;
            }

            case "ranching":
            {
                string? treatOpt = options.GetValueOrDefault("treats"), petOpt = options.GetValueOrDefault("pet"), packOpt = options.GetValueOrDefault("pack");
                int treats = treatOpt == "all" ? int.MaxValue : int.TryParse(treatOpt, out var tn) ? tn : 0;
                int pack = int.TryParse(packOpt, out var pn) ? pn : 1;
                var care = new RanchingCare(treats, petOpt == "on", pack);
                opts.Add(new CalcOptionDto("treats", "Treats", [Choice("1", "First treat"), Choice("all", "All treats")],
                    treatOpt is "1" or "all" ? treatOpt : null, "No treats"));
                opts.Add(new CalcOptionDto("pet", "Petting", [Choice("on", "Petted")], petOpt == "on" ? "on" : null, "Not petted"));
                opts.Add(new CalcOptionDto("pack", "Same animals in enclosure", [Choice("8", "8+"), Choice("15", "15+"), Choice("22", "22+")],
                    packOpt is "8" or "15" or "22" ? packOpt : null, "Fewer than 8"));
                notModelled.Add("Sickness, breeding, enclosure maintenance; rates are per animal");
                cols = [Col("happiness", "Happiness", "percent", true), Col("life", "Lifespan", "hours"), Col("child", "Child for", "hours"),
                    Col("xp", "XP / h / animal", "number", true, true), Col("xplife", "XP / life", "number", true)];
                rows = Melvor.Calc.Ranching.All(lk.Data, mods, level, care).Select(r => Row(r.AnimalId, r.Name, r.Icon, null, r.LevelRequired,
                    Req("RanchingAnimal", r.AnimalId), Unlocked(state, "RanchingAnimal", r.AnimalId, r.Unlocked),
                    V(("happiness", r.Happiness), ("life", r.LifespanHours), ("child", r.ChildHours), ("xp", r.XpPerHour), ("xplife", r.XpPerLife)),
                    Items(r.Items), Costs(r.Costs), r.Breakdown)).ToList();
                break;
            }

            default:
                return null;
        }

        return new CalcTableDto(key, Melvor.Core.Data.Skills.Name(skill.Entity), Melvor.Core.Data.Skills.Icon(skill.Entity), level,
            mods.Entries.Count, PlayerModifiers.Read, mods.NotYetRead, mods.Notes, notModelled, cols, opts, rows);
    }

    private static CalcColumnDto Col(string key, string label, string format, bool sortable = false, bool primary = false) =>
        new(key, label, format, sortable, primary);

    private static IReadOnlyList<CalcColumnDto> CraftCols(bool steps) =>
    [
        Col("interval", "Action every", "seconds"),
        .. steps ? new[] { Col("steps", "Actions / craft", "number") } : [],
        Col("kept", "Ingredients kept", "percent"), Col("doubling", "Doubling", "percent"),
        Col("crafts", "Crafts / h", "number", true), Col("xp", "XP / h", "number", true, true),
        Col("lasts", "Bank lasts", "hours", true),
    ];

    private CalcRowDto CraftRow(string type, CraftResult r, PlayerState? state) => Row(r.RecipeId, r.Name, r.Icon, r.Category, r.LevelRequired,
        Req(type, r.RecipeId), Unlocked(state, type, r.RecipeId, r.Unlocked),
        V(("interval", r.IntervalMs), ("steps", r.IntervalsPerCraft), ("kept", r.PreservationChance), ("doubling", r.DoublingChance),
            ("crafts", r.CraftsPerHour), ("xp", r.XpPerHour), ("success", r.SuccessChance), ("lasts", BankLasts(r.Ingredients))),
        [.. Items(r.Products), .. (r.CurrencyId is null ? [] : new[] { Currency(r.CurrencyId, r.CurrencyPerHour, "per action") })],
        Costs(r.Ingredients), r.Breakdown);

    private static CalcRowDto Row(string id, string name, string? icon, string? group, int level, string? req, bool unlocked,
        IReadOnlyDictionary<string, double?> values, IReadOnlyList<ItemRateDto> items, IReadOnlyList<ItemRateDto> costs, IEnumerable<StatBreakdown> breakdown) =>
        new(id, name, icon, group, level, req, unlocked, values, items, costs, Stats(breakdown));
}
