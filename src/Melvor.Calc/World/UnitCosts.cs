// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using Melvor.Calc.Planning;

namespace Melvor.Calc.World;

/// <summary>
/// One way to get one unit of an item: the action (SourceType, SourceId) or recipe (<see cref="Recipe"/>) that gives it,
/// its own hours for one unit (0 for recipes), what one unit takes of each per-action input item, and of each currency.
/// </summary>
public sealed record UnitWay(string SourceType, string SourceId, PlanRecipe? Recipe, double OwnHours,
    IReadOnlyDictionary<string, double> Inputs, IReadOnlyDictionary<string, double>? Currencies = null)
{
    /// <summary>This way as a source preference (<see cref="UnitCosts.WayKey"/>).</summary>
    public string Key => UnitCosts.WayKey(SourceType, SourceId);
}

/// <summary>A way to get an item that some source offers, with the display group it belongs to (a skill, group:Shop…).</summary>
public sealed record WayCandidate(UnitWay Way, string GroupId);

/// <summary>One available way to get an item: the way, its hours for one unit (own + inputs' + currencies'), its group id.</summary>
public sealed record WayOption(UnitWay Way, double Hours, string GroupId);

/// <summary>
/// The ways to get an item, before their inputs are priced: actions with their rates at the snapshot's levels, shop
/// purchases, openables, upgrades, passive lanes. Implemented where the calculators are wired (the host).
/// </summary>
public interface IUnitSources
{
    /// <summary>Every available way to get <paramref name="itemId"/>, in data order.</summary>
    IEnumerable<WayCandidate> Candidates(string itemId);
}

/// <summary>
/// What a currency costs in hours of play, per unit (EVENT_WORLD_MODEL §8 "Gold in hours"): GP priced at the best money
/// rate, fixed for one solve. A currency it does not list is free (0 hours), which is what the planner does today.
/// </summary>
public sealed record CurrencyHours(IReadOnlyDictionary<string, double> HoursPerUnit, string? Basis = null)
{
    /// <summary>Every currency free: no time for GP or other currencies.</summary>
    public static readonly CurrencyHours Free = new(new Dictionary<string, double>(), "currencies free");

    /// <summary>Gold priced at <paramref name="goldPerHour"/> (the best money rate), other currencies free.</summary>
    public static CurrencyHours Gold(double goldPerHour, string? basis = null) => goldPerHour > 0
        ? new(new Dictionary<string, double> { [UnitCosts.Gold] = 1 / goldPerHour }, basis ?? $"GP at {goldPerHour:N0}/h")
        : Free;

    public double HoursFor(string currency, double amount) => amount * HoursPerUnit.GetValueOrDefault(currency);

    /// <summary>A key for caching (the rates, rounded as the snapshot hash rounds).</summary>
    public string Signature => string.Join(",", HoursPerUnit.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + Canon.Number(kv.Value)));
}

/// <summary>Source preferences and special ways shared by the from-scratch cost pass and its callers.</summary>
public static class UnitCosts
{
    public const string Gold = "MelvorBase:GoldPieces";

    /// <summary>A source preference naming one action or recipe: <c>way:&lt;SourceType&gt;|&lt;SourceId&gt;</c>.</summary>
    public static string WayKey(string sourceType, string sourceId) => $"way:{sourceType}|{sourceId}";

    /// <summary>A source preference: the item is taken as given, no time and no inputs (like the Planner's whitelist).</summary>
    public const string FreeSource = "free";

    /// <summary>
    /// A source preference: the item is never made or got, it comes from the bank (<see cref="BankWay"/>): no time of its
    /// own, so the ways that need it still run.
    /// </summary>
    public const string NoneSource = "none";

    /// <summary>Separates alternatives in one preference, tried in order: "group:Shop &gt; MelvorBase:Cooking".</summary>
    public const string SourceOr = " > ";

    /// <summary>Source type and id of the way "the save's pastures".</summary>
    public const string PasturesWay = "Pastures";

    /// <summary>The way of a <see cref="FreeSource"/> item.</summary>
    public static readonly UnitWay FreeWay = new("Free", "", null, 0, new Dictionary<string, double>());

    /// <summary>The way of a <see cref="NoneSource"/> item: from the bank.</summary>
    public static readonly UnitWay BankWay = new("Bank", "", null, 0, new Dictionary<string, double>());
}

/// <summary>
/// Hours to get one unit of an item from scratch (no bank), following its fastest available way through the chain: own
/// work plus each input's own hours plus its currencies priced by <see cref="CurrencyHours"/> (EVENT_WORLD_MODEL §3,
/// "one currency: hours of play"). Items in a cycle, or with no way whose inputs all resolve, have none. Memoised per
/// item; one solver is one solve (fixed sources, preferences and currency prices).
/// </summary>
public sealed class UnitCostSolver(IUnitSources sources, IReadOnlyDictionary<string, string> prefs, CurrencyHours? money = null)
{
    private readonly CurrencyHours _money = money ?? CurrencyHours.Free;
    private readonly Dictionary<string, double?> _memo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UnitWay> _ways = new(StringComparer.Ordinal);
    private readonly HashSet<string> _onPath = new(StringComparer.Ordinal);
    private readonly HashSet<string> _fallbacks = new(StringComparer.Ordinal);

    public CurrencyHours Money => _money;

    /// <summary>The way each item solved so far takes.</summary>
    public IReadOnlyDictionary<string, UnitWay> Ways => _ways;

    /// <summary>Items whose preferred source had no available way (they took the fastest instead).</summary>
    public IReadOnlySet<string> Fallbacks => _fallbacks;

    public double? Hours(string itemId)
    {
        if (_memo.TryGetValue(itemId, out var known)) return known;
        if (!_onPath.Add(itemId)) return null; // cycle: can't resolve from scratch
        WayOption? pick;
        try { pick = Pick(itemId, Options(itemId)); }
        finally { _onPath.Remove(itemId); }
        if (pick is not null) _ways[itemId] = pick.Way;
        return _memo[itemId] = pick?.Hours;
    }

    /// <summary>The preferred source's fastest way, else (no preference, or none of its ways available) the fastest.</summary>
    private WayOption? Pick(string itemId, IReadOnlyList<WayOption> options)
    {
        if (prefs.TryGetValue(itemId, out var pref))
        {
            foreach (var source in pref.Split(UnitCosts.SourceOr, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (source == UnitCosts.FreeSource) return new WayOption(UnitCosts.FreeWay, 0, UnitCosts.FreeSource);
                if (source == UnitCosts.NoneSource) return new WayOption(UnitCosts.BankWay, 0, UnitCosts.NoneSource);
                if (options.Where(o => o.GroupId == source || o.Way.Key == source).MinBy(o => o.Hours) is { } match) return match;
            }
            if (options.Count > 0) _fallbacks.Add(itemId);
        }
        return options.MinBy(o => o.Hours);
    }

    /// <summary>Every available way to get one unit of the item whose inputs all resolve, in the sources' order.</summary>
    public IReadOnlyList<WayOption> Options(string itemId)
    {
        var options = new List<WayOption>();
        foreach (var c in sources.Candidates(itemId))
        {
            double total = c.Way.OwnHours;
            bool unknown = false;
            foreach (var (input, qty) in c.Way.Inputs)
            {
                if (Hours(input) is not { } inputHours) { unknown = true; break; }
                total += qty * inputHours;
            }
            if (unknown) continue;
            foreach (var (currency, amount) in c.Way.Currencies ?? new Dictionary<string, double>())
                total += _money.HoursFor(currency, amount);
            options.Add(new WayOption(c.Way, total, c.GroupId));
        }
        return options;
    }
}
