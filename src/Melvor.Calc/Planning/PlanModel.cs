// SPDX-License-Identifier: MIT
namespace Melvor.Calc.Planning;

/// <summary>How a skill-level goal picks the action at each level.</summary>
public enum LevelMethod
{
    /// <summary>The unlocked row with the most XP per hour (inputs taken as free).</summary>
    Fastest,
    /// <summary>The unlocked row with the most XP per hour of total time, counting the hours to get its inputs from scratch.</summary>
    SelfSufficient,
    /// <summary>The fastest of the rows the user picked (that are unlocked at that level).</summary>
    Chosen,
}

/// <summary>One goal of a plan. Goals run in order; each starts from the XP and bank the previous ones left.</summary>
public abstract record PlanGoal(string Id)
{
    public Dictionary<string, Dictionary<string, bool>>? SellOverrides { get; init; }

    /// <summary>
    /// Item → the source to get it by, for the goal's item steps and the inputs it needs ("row:skill/rowId", "enemy:id"
    /// or <see cref="Planner.BuySource"/>); others take the fastest.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Sources { get; init; }

    /// <summary>
    /// Calculator key → its calculator options for the goal's steps (e.g. hunting: "trap:&lt;type&gt;", "trapless", "bait");
    /// skills not named use the calculator defaults.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Options { get; init; }

    /// <summary>This goal's own Overnight friendly / fight supplies as steps (a goal tab's override); null: the plan's.</summary>
    public bool? Overnight { get; init; }
    public bool? FightSupplies { get; init; }
}

/// <summary>
/// Reach <see cref="Target"/> in the calculator skill <see cref="Skill"/> ("smithing"). <see cref="UseBank"/>: inputs the
/// bank holds (as the plan left it) are used first and cost nothing when rows are scored; otherwise the goal is planned
/// from scratch, as if the bank were empty.
/// </summary>
public sealed record SkillLevelGoal(string Id, string Skill, int Target, LevelMethod Method, IReadOnlyList<string> Rows) : PlanGoal(Id)
{
    public bool UseBank { get; init; } = true;
}

/// <summary>
/// Do a calculator row <see cref="Count"/> times (crafts, cooks, catches… — its action count). With several
/// <see cref="Rows"/>, any of them counts (a Mastery "craft any Copper Gear weapon"): the one done fastest at each level.
/// </summary>
/// <see cref="UseBank"/>: as for <see cref="SkillLevelGoal.UseBank"/>.
public sealed record ActionGoal(string Id, string Skill, IReadOnlyList<string> Rows, double Count) : PlanGoal(Id)
{
    public double? GoldTarget { get; init; }
    public bool UseBank { get; init; } = true;
}

/// <summary>
/// Have <see cref="Quantity"/> of an item (made ones stay in the bank). <see cref="UseBank"/>: what the bank (as the
/// plan left it) holds counts, for the item and its inputs; otherwise the goal is planned from scratch: every unit is
/// gained (a Mastery Guild "gain" counts gains, not the bank) and its inputs are made too, as if the bank were empty.
/// </summary>
public sealed record ItemGoal(string Id, string ItemId, double Quantity, bool UseBank) : PlanGoal(Id);

/// <summary>
/// Reach <see cref="Target"/> in an Agility technique (entity id, "MelvorBase:Climbing"): course runs give technique XP
/// (<see cref="PlanRow.Progress"/>), picked by technique XP per hour of total time. <see cref="UseBank"/>: as for
/// <see cref="SkillLevelGoal.UseBank"/>.
/// </summary>
public sealed record TechniqueGoal(string Id, string Technique, int Target) : PlanGoal(Id)
{
    public bool UseBank { get; init; } = true;
}

/// <summary>
/// Plan-wide item lists. <see cref="Free"/> (whitelist): always available and unlimited: never made, bought or taken
/// from the bank, and costing nothing when a row is scored. <see cref="Banned"/> (blacklist): treated as nonexistent:
/// a row that spends one, or whose main product (its largest output) is one, is never used, and the planner never gets one.
/// </summary>
public sealed record PlanLists(IReadOnlySet<string> Free, IReadOnlySet<string> Banned)
{
    public static readonly PlanLists None = new(new HashSet<string>(), new HashSet<string>());

    /// <summary>Whether a row spends a banned item or makes one as its main product (byproducts don't count).</summary>
    public bool Bans(PlanRow row) => Banned.Count > 0 && (Banned.Overlaps(row.Costs.Keys) || BansProduct(row));

    internal bool BansProduct(PlanRow row) => Banned.Count > 0 &&
        row.Gives.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault() is { } main &&
        Banned.Contains(main);
}

/// <summary>
/// A way to get an item: its key (see <see cref="ItemGoal.Sources"/>), name, the skill (rows), items per hour now
/// (+∞ for shop, openables and upgrades: no time of their own), usable now. <see cref="HoursPerUnit"/>: hours per item
/// with its inputs got from scratch (what the planner compares; null when unknown); <see cref="Note"/>: why it isn't
/// usable, or a warning (rare drop).
/// </summary>
public sealed record PlanSourceOption(string Key, string Name, string? Skill, double PerHour, bool Available, double? HoursPerUnit = null,
    string? Note = null, IReadOnlyDictionary<string, double>? Takes = null);

/// <summary>
/// A way to get items that takes no time of its own: a shop purchase (<see cref="Shop"/>), opening an openable
/// (<see cref="Open"/>) or an item upgrade (<see cref="Upgrade"/>). Per use: <see cref="Gives"/> (expected),
/// <see cref="Costs"/> (items; an openable spends itself) and <see cref="Currencies"/> (only GP is planned, as free).
/// <see cref="MaxUses"/>: uses left under a buy limit (null: no limit); <see cref="Chances"/>: chance one use gives any of an item.
/// </summary>
public sealed record PlanRecipe(string Key, string Kind, string Name, IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs,
    IReadOnlyDictionary<string, double> Currencies, bool Available, string? Why, double? MaxUses, IReadOnlyDictionary<string, double> Chances)
{
    public const string Shop = "shop", Open = "open", Upgrade = "upgrade", Bury = "bury";
}

/// <summary>
/// Train combat skills (entities) until each of <see cref="Skills"/> reaches <see cref="Target"/>.
/// <see cref="XpPerHour"/>: XP per hour per skill from a training spot already computed (Combat sim → Training);
/// null: the planner asks the training search.
/// </summary>
public sealed record CombatLevelGoal(string Id, IReadOnlyList<string> Skills, int Target, IReadOnlyDictionary<string, double>? XpPerHour,
    string? Label) : PlanGoal(Id);

/// <summary>
/// A combat mastery task's goal: <see cref="Count"/> kills (or, <see cref="Damage"/>, that much damage dealt) on any of
/// <see cref="Enemies"/>, with the task's combat style (<see cref="Style"/>, an id like "MelvorBase:Ranged") and attack stance
/// (<see cref="Stance"/>) when it names them. The planner fights the eligible enemy that gets it done soonest.
/// <see cref="MinHit"/>: <see cref="Count"/> counts hits that deal at least this much damage (a Strength "single hit" task).
/// <see cref="Evades"/>: <see cref="Count"/> counts enemy hits that miss the player (a Defence "evade attacks" task).
/// Several of these run as shared fights when one enemy, style and stance advances them together (<see cref="CombatSchedule"/>).
/// </summary>
public sealed record KillGoal(string Id, IReadOnlyList<string> Enemies, double Count, string? Style, string? Stance, bool Damage,
    string? Label) : PlanGoal(Id)
{
    public int? MinHit { get; init; }
    public bool Evades { get; init; }

    /// <summary>"kills", "damage", "hits" (≥ <see cref="MinHit"/>) or "evades".</summary>
    public string Measure => Evades ? "evades" : MinHit is not null ? "hits" : Damage ? "damage" : "kills";
}

/// <summary>A checklist line with no time (equip X, a condition the planner can't model).</summary>
public sealed record NoteGoal(string Id, string Text) : PlanGoal(Id);

/// <summary>
/// A calculator row at given levels: XP per hour to its skill, actions per hour, items gained and spent per hour
/// (item id → per hour).
/// </summary>
/// <see cref="Variant"/>: the same row with a different setup (<see cref="NoPotion"/>: the toolbelt's consumables — potions, tools — taken
/// off); null: as set up in the save, its toolbelt consumables (potions) counted in <see cref="Costs"/>.
/// <see cref="Lanes"/>: passive lanes (<see cref="PlanPassive.Lane"/>) the row keeps busy while it runs — a Farming or Ranching
/// level goal's plots and pastures, so item steps can't also count on them meanwhile.
/// <see cref="Progress"/>: XP per hour to things other than the skill — Agility techniques (technique entity id → raw XP / h).
/// <see cref="Earns"/>: currencies earned per hour (Prayer Points or direct GP). The world loop credits
/// the wallet separately from inventory outputs in <see cref="Gives"/>.
public sealed record PlanRow(string RowId, string Name, bool Unlocked, int LevelRequired, double XpPerHour, double ActionsPerHour,
    IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs, string? Variant = null,
    IReadOnlyList<string>? Lanes = null, IReadOnlyDictionary<string, double>? Progress = null,
    IReadOnlyDictionary<string, double>? Earns = null)
{
    public const string NoPotion = "nopotion";

    /// <summary>Full item bill checked before a recipe's preservation roll. Costs holds the expected spend per hour.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, double>? RecipeInputs { get; init; }

    internal double Required(string item) =>
        (RecipeInputs ?? Replay?.FirstAttack)?.GetValueOrDefault(item) ?? 0;

    /// <summary>Stock needed up front for this duration, including any expected surplus.</summary>
    public double InputBill(string item, double hours) => InputBill(item, Costs.GetValueOrDefault(item), hours);

    // To start the last craft we need its full bill in addition to the
    // average spend on all earlier crafts. Leave the surplus in the bank.
    internal double InputBill(string item, double perHour, double hours)
    {
        double required = Required(item);
        if (required <= 0 || hours <= 0) return perHour * hours;
        // A combat action here is a kill, not a cast. Check the first
        // attack separately from the expected spending over the fight.
        if (RecipeInputs is null) return Math.Max(required, perHour * hours);
        if (ActionsPerHour <= 0) return perHour * hours;
        double spend = perHour / ActionsPerHour;
        if (spend <= 0) return required;
        double actions = Math.Max(1, Math.Ceiling(hours * ActionsPerHour - 1e-9));
        return Math.Max(required, spend) + (actions - 1) * spend;
    }

    /// <summary>Entry requirements for a locked activity, including location and equipment.</summary>
    public string? Requirement { get; init; }

    /// <summary>Thieving or Agility food. Expected consumption is included in Costs.</summary>
    public SkillMeal? Meal { get; init; }

    /// <summary>The skill (key) of a row run for another skill's plan (a gathering row); null: the plan's own skill.</summary>
    public string? Skill { get; init; }

    /// <summary>XP per hour to other skills (entity → XP), besides <see cref="XpPerHour"/> to the row's own (a fight's).</summary>
    public IReadOnlyDictionary<string, double>? XpTo { get; init; }

    /// <summary>HP a fight eats per hour; the world model picks the food (the bank's, or one it can make).</summary>
    public PlanFoodNeed? Eats { get; init; }

    /// <summary>Stable target of a fight, including a combat skill's chosen training spot.</summary>
    public string? EnemyId { get; init; }

    /// <summary>Progress per hour on the requested combat target. Actions per hour still counts kills.</summary>
    public double? FightProgressPerHour { get; init; }

    /// <summary>Key of the searched loadout used for this fight.</summary>
    public string? FightLoadout { get; init; }

    /// <summary>The measured training setup for this snapshot, kept out of the static Planner's caches.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public OptimizerCandidate? Training { get; init; }

    /// <summary>XP rate to price when another member of a combat group still needs training.</summary>
    internal double? TrainingRate { get; init; }

    /// <summary>The actual loadout's restrictions and measured rates for credit across Guild tasks.</summary>
    public CombatConfig? FightConfig { get; init; }
    internal string? FightFood { get; init; }

    /// <summary>Active prayer costs and measured combat rates, including observed setups.</summary>
    public PrayerUsage Prayer { get; init; }
    public int PrayerActivation => Prayer.ActivationCost;

    /// <summary>Per-master kill awards with this gear. The world credits whole kills until each task ends.</summary>
    public IReadOnlyList<SlayerReward> Slayer { get; init; } = [];
    public string? FightArea { get; init; }
    public CombatChances? Chances { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CombatReplay? Replay { get; init; }

    /// <summary>Per-attempt stats for the selected belt, including same-area targets. Used to price whole loot stacks.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ThievingStats? Thieving { get; init; }

    /// <summary>Resolved trap and bait choices for the Hunting simulator.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HuntingMethod? Hunt { get; init; }

    /// <summary>Journal XP from tracking and trapping one animal, including expected retries.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double JournalXpPerCatch { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public TrapChances? Trapping { get; init; }

    /// <summary>Toolbelt slots changed for a simulator row, including empty slots on a no-consumables route.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, string?>? SimToolbelt { get; init; }

    /// <summary>Qualifying rates for skill-specific Mastery Guild goals.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public World.GuildEvents? Guild { get; init; }

    /// <summary>Knowledge earned by studying this constellation.</summary>
    public double KnowledgePerHour { get; init; }
}

/// <summary>
/// A passive producer of an item that runs alongside the plan: a Farming category's plots growing one recipe, or a
/// pasture of the save's animals. <see cref="Lane"/>: what it occupies ("farm:category" is shared by the category's recipes;
/// a pasture's products each have their own, since they come together). Rates are per hour of the lane with every plot
/// or animal it has: <see cref="Gives"/>, <see cref="Costs"/> (seeds, compost, animal food) and <see cref="XpPerHour"/> to
/// <see cref="Skill"/> (an entity). <see cref="Available"/> false: a hint only (<see cref="Note"/>: what it would take).
/// </summary>
public sealed record PlanPassive(string Key, string Lane, string LaneName, string Name, string Kind, string Skill, bool Available,
    IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs, double XpPerHour, string? Note = null)
{
    public const string Farm = "farm", Ranch = "ranch";
}

/// <summary>
/// What a passive lane did over the plan: hours of growing or production the plan used, the items it gave and took,
/// XP, and the hours steps waited on it.
/// </summary>
public sealed record PlanPassiveReport(string Lane, string Name, string Kind, double Hours, double Waited,
    IReadOnlyDictionary<string, double> Gave, IReadOnlyDictionary<string, double> Took, IReadOnlyDictionary<string, double> Xp);

/// <summary>
/// A training spot: XP per hour per skill, and a key the caller can show the spot (enemy, loadout) by. <see cref="Gives"/>:
/// its drops per hour; <see cref="Costs"/>: what it uses per hour (ammo, runes, potions); <see cref="FoodHp"/>: its food
/// (the planner picks which); null: unknown.
/// </summary>
public sealed record PlanCombatSpot(IReadOnlyDictionary<string, double> XpPerHour, string Key,
    IReadOnlyDictionary<string, double>? Gives = null, IReadOnlyDictionary<string, double>? Costs = null, PlanFoodNeed? FoodHp = null)
{
    /// <summary>The enemy fought there (a display name), when known.</summary>
    public string? Enemy { get; init; }
    public string? EnemyId { get; init; }
    public double KillsPerHour { get; init; }
    public double GoldPerHour { get; init; }

    /// <summary>
    /// The same spot with a loadout whose consumables (ammo, runes, potions) the bank has for at least an hour; null when the
    /// spot's own already are, or none was found. The planner takes the one faster in total time (supplies made counted).
    /// </summary>
    public PlanCombatSpot? Stocked { get; init; }
    public IReadOnlyList<SlayerReward> Slayer { get; init; } = [];
    public string? FightArea { get; init; }
    public CombatChances? Chances { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CombatReplay? Replay { get; init; }
}

/// <summary>
/// An enemy that drops an item, fought with the current gear: kills, XP per skill, every drop and what the fight uses
/// (food, ammo, runes) per hour.
/// </summary>
/// <see cref="Loadout"/>: a key the caller can show the loadout by when the rates come from a searched best loadout
/// (else the current gear).
/// <see cref="Hitpoints"/>: the enemy's max HP, a fallback for sources without measured damage.
/// <see cref="BigHitsPerHour"/>: hits per hour of at least the task's minimum damage (single-hit tasks only).
/// <see cref="FoodHp"/>: food per hour, as HP eaten (see <see cref="PlanFoodNeed"/>); not in <see cref="Costs"/>: the planner picks the food.
public sealed record PlanCombatSource(string EnemyId, string Name, double KillsPerHour, IReadOnlyDictionary<string, double> XpPerHour,
    IReadOnlyDictionary<string, double> Gives, IReadOnlyDictionary<string, double> Costs, string? Loadout = null, double Hitpoints = 0,
    double BigHitsPerHour = 0, PlanFoodNeed? FoodHp = null)
{
    /// <summary>Expected GP credited directly for kills or dungeon clears, before any item sales.</summary>
    public double GoldPerHour { get; init; }

    /// <summary>Enemy hits that missed the player per hour (an "evade attacks" task's measure).</summary>
    public double EvadesPerHour { get; init; }

    /// <summary>Actual HP lost to the player. Healing and partial fights can make this differ from kills × max HP.</summary>
    public double? EnemyHpDamagePerHour { get; init; }
    public PrayerUsage Prayer { get; init; }

    public string? Style { get; init; }
    public string? Stance { get; init; }
    public CombatHitRates? HitRates { get; init; }
    public DungeonRates? Dungeon { get; init; }
    public GuildFightRates Guild { get; init; }
    public IReadOnlyList<SlayerReward> Slayer { get; init; } = [];
    public string? FightArea { get; init; }
    public CombatChances? Chances { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CombatReplay? Replay { get; init; }

    /// <summary>The rates of this particular loadout under the constraints it was searched with.</summary>
    public CombatConfig Config(string key, string? style, string? stance, int? minHit, double factor = 1) =>
        new(key, EnemyId, style, stance, minHit, KillsPerHour, EnemyHpDamagePerHour ?? KillsPerHour * Hitpoints, BigHitsPerHour, EvadesPerHour, factor)
            { Prayer = Prayer, Dungeon = Dungeon, Guild = Guild };

    /// <summary>
    /// The same enemy with a loadout whose consumables (ammo, runes, potions) the bank has for at least an hour; null when this
    /// one's already are, or none was found. The planner takes the one faster in total time (supplies made counted).
    /// </summary>
    public PlanCombatSource? Stocked { get; init; }

    /// <summary>This is such a stocked variant: its loadout leaves out consumables the bank was short of.</summary>
    public bool BankSupplies { get; init; }
}

/// <summary>
/// A fight's food: <see cref="PerHour"/> HP a hour from food (eaten items × <see cref="PlanFood.Hp"/>), and the food it was
/// simulated with (<see cref="Food"/>, worth <see cref="FoodItemHp"/> per item: the fallback when no other can be had).
/// </summary>
public sealed record PlanFoodNeed(double PerHour, string? Food, double FoodItemHp);

/// <summary>Food for a skill. A damage-free bonus still requires one serving in the bank.</summary>
public sealed record SkillMeal(string? Item, string? Risk, bool KeepOne = false);

/// <summary>A combat food: HP one eaten item is worth (heal per food ÷ (1 − preservation chance)).</summary>
public sealed record PlanFood(string ItemId, double Hp);

/// <summary>A calculator row that produces an item.</summary>
public sealed record PlanProducer(string Skill, string RowId);

/// <summary>What the planner needs from the calculators and the rest of the tool.</summary>
public interface IPlanRates
{
    // Only the stable planner owns a fixed prayer wallet. Projected world
    // plans account for supplies and activation in their event loop.
    double? KillPrayerBudget => null;
    IReadOnlyList<PlanCombatSource> KillFights(KillGoal goal, IReadOnlyDictionary<string, double> bank,
        double points, Action<string, int, int>? progress, CancellationToken cancel) =>
        TaskFights(goal.Enemies, goal.Style, goal.Stance, false, progress, cancel);
    PlanCombatSource? SinglePrayer(PlanCombatSource source, CancellationToken cancel) => null;
    PlanCombatSource? ConfirmKill(PlanCombatSource source, CancellationToken cancel) => source;
    PlanCombatSource? FoodAlternative(PlanCombatSource source, double foodHoursPerHour, CancellationToken cancel) => null;
    string? KillWarning => null;

    /// <summary>Display names, for step titles.</summary>
    string ItemName(string itemId);
    string SkillName(string skillKeyOrEntity);

    /// <summary>The skill entity ("MelvorBase:Smithing") of a calculator key, or null when unknown.</summary>
    string? SkillEntity(string skillKey);

    /// <summary>The skill's rows for a player with this XP (skill entity → XP): levels and unlocks follow it.</summary>
    IReadOnlyList<PlanRow> Rows(string skillKey, IReadOnlyDictionary<string, double> xp, IReadOnlyDictionary<string, string>? options = null);

    /// <summary>Calculator rows that give this item.</summary>
    IReadOnlyList<PlanProducer> Producers(string itemId);

    /// <summary>Hours to get one of this item from scratch by the fastest available way, or null when unknown.</summary>
    double? UnitHours(string itemId);

    /// <summary>Shop purchases, openables and upgrades that give the item, checked against a player with this XP.</summary>
    IReadOnlyList<PlanRecipe> Recipes(string itemId, IReadOnlyDictionary<string, double> xp) => [];

    /// <summary>
    /// XP per hour per skill at the best training spot for these combat skills, or null when none.
    /// <paramref name="progress"/> gets the search's (phase, done, total) while it runs.
    /// </summary>
    /// <summary>Enemies (in areas you can enter) that drop the item, with their rates (0 when your gear kills none); empty when none does.</summary>
    IReadOnlyList<PlanCombatSource> CombatSources(string itemId, Action<string, int, int>? progress, CancellationToken cancel);

    /// <summary>Potential Prayer supplies from a fight in current gear with prayers off.</summary>
    IReadOnlyList<PlanCombatSource> PrayerSupplies(string itemId, CancellationToken cancel, Action<string, int, int>? progress = null) => [];
    /// <summary>
    /// The likeliest of these enemies (in areas you can enter) for a kill or damage task, each with the best loadout you own
    /// for the style and stance given (null: any). Only a few are searched (each search takes seconds).
    /// <paramref name="minHit"/>: a single-hit task: loadouts ranked by hits of at least that damage per hour.
    /// </summary>
    IReadOnlyList<PlanCombatSource> TaskFights(IReadOnlyList<string> enemies, string? style, string? stance, bool damage,
        Action<string, int, int>? progress, CancellationToken cancel, int? minHit = null) => [];

    /// <summary>
    /// World-model combat search. A rates provider can use the full measure, including evades.
    /// </summary>
    IReadOnlyList<PlanCombatSource> TargetFights(CombatTarget target, Action<string, int, int>? progress, CancellationToken cancel) =>
        TaskFights([.. target.Enemies], target.Style, target.Stance, target.Measure == "damage", progress, cancel, target.MinHit);

    /// <summary>
    /// Passive producers of the item at the plan's levels (<paramref name="xp"/>): Farming recipes on the plots the plan may
    /// use, the save's pastures; unavailable ones carry a hint (another animal in one pasture…).
    /// </summary>
    IReadOnlyList<PlanPassive> Passives(string itemId, IReadOnlyDictionary<string, double> xp) => [];

    /// <summary>Every combat food, with the HP one eaten item is worth (for picking what a fight eats).</summary>
    IReadOnlyList<PlanFood> Foods() => [];

    /// <summary>An Agility technique's name and level cap (null: unknown technique).</summary>
    (string Name, int Cap)? Technique(string techniqueId) => null;

    PlanCombatSpot? CombatXpPerHour(IReadOnlyList<string> skills, IReadOnlyDictionary<string, double> xp,
        Action<string, int, int>? progress, CancellationToken cancel);
}

/// <summary>
/// A stretch of one row between two levels. <see cref="BankInputs"/>: true when its inputs all came from the bank, false
/// when some were got for it (sub-steps), null when the row spends nothing. <see cref="Variant"/>: <see cref="PlanRow.Variant"/>.
/// <see cref="Gives"/> / <see cref="Costs"/>: what the stretch makes and spends (item id → quantity). <see cref="Reason"/>: why
/// the plan switched to it from the stretch before (null for the first, or when unknown).
/// </summary>
public sealed record PlanSegment(string Skill, string RowId, string Name, int FromLevel, int ToLevel, double XpPerHour, double Hours, double Actions,
    bool? BankInputs = null, string? Variant = null, IReadOnlyDictionary<string, double>? Gives = null, IReadOnlyDictionary<string, double>? Costs = null,
    string? Reason = null)
{
    /// <summary>Two quantity maps added up (null: none).</summary>
    public static IReadOnlyDictionary<string, double>? Plus(IReadOnlyDictionary<string, double>? a, IReadOnlyDictionary<string, double>? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        var sum = new Dictionary<string, double>(a, StringComparer.Ordinal);
        foreach (var (k, v) in b) sum[k] = sum.GetValueOrDefault(k) + v;
        return sum;
    }
}

/// <summary>A skill's level before and after a step, and its XP when the step starts.</summary>
public sealed record PlanSkillChange(string Skill, int FromLevel, int ToLevel, double XpGained, double StartXp = 0);

/// <summary>
/// One goal worked out. <see cref="Missing"/>: inputs the bank didn't have (item → quantity); <see cref="Children"/>:
/// the steps an item goal needed first (its inputs). <see cref="Reached"/>: false when it got stuck (Notes say why).
/// </summary>
public sealed class PlanStep
{
    public List<PlanSale> Sales { get; } = [];
    public PlanGold? Gold { get; set; }

    public required string GoalId { get; init; }
    public required string Title { get; set; }
    /// <summary>What the step is about, for links: an item (item goals), a calculator row (skill + row), a skill.</summary>
    public string? ItemId { get; init; }
    public string? Skill { get; init; }
    public string? RowId { get; init; }
    /// <summary>The training spot a combat goal used (<see cref="PlanCombatSpot.Key"/>), when the planner searched one.</summary>
    public string? CombatSpot { get; set; }
    /// <summary>The enemy an item step fights for its drops, and how many kills.</summary>
    public string? Enemy { get; set; }
    public double Kills { get; set; }
    /// <summary>The fight's searched best loadout (<see cref="PlanCombatSource.Loadout"/>); null: current gear.</summary>
    public string? FightLoadout { get; set; }
    /// <summary>Every enemy you can reach that drops the item (whether or not the step fights it).</summary>
    public List<string> DroppedBy { get; } = [];
    /// <summary>An item step's source (<see cref="ItemGoal.Sources"/> key) and every option, available first, fastest first.</summary>
    public string? Source { get; set; }
    public List<PlanSourceOption> Sources { get; } = [];
    public double Hours { get; set; }
    /// <summary>Of <see cref="Hours"/>: waiting on passive lanes (plots, pastures) to produce what the step needs.</summary>
    public double Wait { get; set; }
    /// <summary>A passive lane the step took its item from (<see cref="PlanPassive.Lane"/>).</summary>
    public string? Lane { get; set; }
    public bool Reached { get; set; } = true;
    public List<PlanSegment> Segments { get; } = [];
    public List<PlanSkillChange> Skills { get; } = [];
    public Dictionary<string, double> Consumed { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> Produced { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> Missing { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> FromBank { get; } = new(StringComparer.Ordinal);
    /// <summary>Whitelisted items the step used (<see cref="PlanLists.Free"/>): not in <see cref="Consumed"/>, never missing.</summary>
    public Dictionary<string, double> Free { get; } = new(StringComparer.Ordinal);
    /// <summary>Currencies spent (shop purchases: GP), currency id → amount.</summary>
    public Dictionary<string, double> Currencies { get; } = new(StringComparer.Ordinal);
    /// <summary>An item step's quantity (its title's number).</summary>
    public double Quantity { get; set; }
    /// <summary>
    /// A fight shared by several combat goals (<see cref="CombatSchedule"/>): goal id → what this fight advances of it, in
    /// that goal's measure. Its hours are on the first of those goals in plan order; the others' steps have none.
    /// </summary>
    public Dictionary<string, double> Advances { get; } = new(StringComparer.Ordinal);
    public List<string> Notes { get; } = [];
    public List<PlanStep> Children { get; } = [];

    /// <summary>This step's hours with its children's.</summary>
    public double TotalHours => Hours + Children.Sum(c => c.TotalHours);
}

/// <summary>
/// A whole plan: the steps in order, total hours, each skill's level change over the plan, the shopping list
/// (inputs no step could make, with the hours to get each from scratch when known), the bank change and the whitelisted
/// items used (<see cref="PlanLists.Free"/>).
/// </summary>
public sealed record PlanResult(IReadOnlyList<PlanStep> Steps, double TotalHours, IReadOnlyList<PlanSkillChange> Skills,
    IReadOnlyList<PlanShoppingLine> Shopping, IReadOnlyDictionary<string, double> BankChange, IReadOnlyList<string> Notes,
    IReadOnlyDictionary<string, double>? Free = null, IReadOnlyDictionary<string, double>? Currencies = null,
    IReadOnlyList<PlanPassiveReport>? Passive = null, IReadOnlyList<PlanSkillChange>? Techniques = null);

public sealed record PlanShoppingLine(string ItemId, double Quantity, double? UnitHours);

/// <summary>
/// How far a plan run is: goals done of all, and inside the current goal a long search's phase ("training"…) and its
/// done/total (Phase "planning" with 0/0 between searches).
/// </summary>
public sealed record PlanProgress(int GoalsDone, int Goals, string Phase, int Done, int Total)
{
    /// <summary>The whole run's share done (0–1): goals done plus the current goal's inner share.</summary>
    public double Fraction => Goals == 0 ? 1 : Math.Min(1, (GoalsDone + (Total > 0 ? (double)Done / Total : 0)) / Goals);
}
