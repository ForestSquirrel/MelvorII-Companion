namespace Melvor.Host;

/// <summary>
/// The Food workspace: every combat food ranked by HP restored per hour of making it from scratch — its whole production
/// chain at the save's levels (fish, then cook…), the same hours the Planner picks fight food by. Heal per item is
/// combat's, with the save's modifiers and food preservation (<see cref="CombatView.Foods"/>).
/// </summary>
internal sealed class FoodView(Lookups lk, SaveWatcher? save = null)
{
    public CombatView? Combat { get; set; }
    public CalcView? Calc { get; set; }
    public ItemView? Items { get; set; }

    /// <summary>The food list with the player's source <paramref name="list"/>, or the default list when null (<see cref="FoodSources"/>).</summary>
    public FoodListDto Get(IReadOnlyDictionary<string, string>? list = null)
    {
        var foods = Combat?.Foods() ?? [];
        if (foods.Count == 0 || Items is null) return new FoodListDto([]);
        var presets = FoodSources.Defaults(lk);
        var prefs = FoodSources.Resolve(lk, list);
        var set = Items.UnitWays(prefs);
        var hours = set.Hours;
        var ways = set.Ways;
        var bank = save?.Current is null ? null : save.Bank;
        // From the bank, a "none" item is there up to the bank's stock: the ways are picked as if it were free (Bread is
        // baked from the bank's flour), and a batch is short once the stock runs out.
        var bankOnly = prefs.Where(kv => !ways.ContainsKey(kv.Key) && Parts(kv.Value).Contains(ItemView.NoneSource))
            .Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        var bankWays = bank is null || bankOnly.Count == 0 ? ways
            : Items.UnitWays(prefs.ToDictionary(kv => kv.Key, kv => bankOnly.Contains(kv.Key) ? ItemView.FreeSource : kv.Value, StringComparer.Ordinal)).Ways;
        var rows = new List<FoodRowDto>();
        var usedBy = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in foods)
        {
            double? h = hours.GetValueOrDefault(f.ItemId) is { } x && double.IsFinite(x) && x >= 0 ? x : null;
            var chain = h is null ? [] : Chain(f.ItemId, ways);
            foreach (var step in chain) usedBy[step.Item.Id] = usedBy.GetValueOrDefault(step.Item.Id) + 1;
            rows.Add(new FoodRowDto(lk.Ref("Item", f.ItemId), f.Heal, f.Preservation, f.Hp, h, h is > 0 ? f.Hp / h : null, chain,
                bank is null ? null : FromBank(f, bankWays, bankOnly, bank)));
        }
        return new FoodListDto(rows, Sources(set, usedBy, presets, prefs));
    }

    /// <summary>
    /// The Sources table: every item of the chains that can be got more than one way, and every item on the list (in a
    /// chain or not); most used first.
    /// </summary>
    private List<FoodSourceDto> Sources(ItemView.UnitWaySet set, IReadOnlyDictionary<string, int> usedBy,
        IReadOnlyDictionary<string, string> presets, IReadOnlyDictionary<string, string> prefs)
    {
        var result = new List<FoodSourceDto>();
        foreach (var id in usedBy.Keys.Concat(prefs.Keys).Distinct(StringComparer.Ordinal))
        {
            if (lk.Data.Get("Item", id) is null) continue;
            var ways = set.Options(id);
            string? choice = prefs.GetValueOrDefault(id);
            if (ways.Count < 2 && choice is null) continue;
            var options = new List<FoodSourceOptionDto>();
            foreach (var g in ways.GroupBy(o => o.GroupId))
            {
                var w = g.First().Way;
                var (group, icon) = lk.Skills.GroupOf(w.SourceType, w.SourceId) is { } sg ? (sg.Name, sg.Icon) : GroupName(g.Key);
                options.Add(new FoodSourceOptionDto(g.Key, group, group, icon, false, g.Min(o => o.Hours)));
                if (g.Count() > 1)
                    foreach (var o in g.OrderBy(o => o.Hours))
                        options.Add(new FoodSourceOptionDto(o.Way.Key, WayName(o.Way), group, icon, true, o.Hours));
            }
            options.Add(new FoodSourceOptionDto(ItemView.FreeSource, "Free (taken as given)", "Free", null, false, 0));
            options.Add(new FoodSourceOptionDto(ItemView.NoneSource, "Not available (bank only)", "Not available", null, false, null));
            foreach (var key in new[] { choice, presets.GetValueOrDefault(id) })
                if (key is not null && options.All(o => o.Key != key)) options.Add(Combined(key, ways));
            var used = !set.Ways.TryGetValue(id, out var u) ? null
                : ReferenceEquals(u, ItemView.FreeWay) ? new ItemView.WayOption(u, 0, ItemView.FreeSource)
                : ways.FirstOrDefault(o => o.Way.Key == u.Key);
            result.Add(new FoodSourceDto(lk.Ref("Item", id), usedBy.GetValueOrDefault(id), options, presets.GetValueOrDefault(id),
                choice, used?.Way.Key, used?.GroupId, used is null ? null : WayName(used.Way), used?.Hours, set.Fallbacks.Contains(id)));
        }
        return result.OrderByDescending(r => r.UsedBy).ThenBy(r => r.Item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// A source key not in the item's options: sources tried in order ("Shop, else Cooking"; its hours: the first that has a
    /// way), or one the item has no available way for (locked, or not a way to get it at all).
    /// </summary>
    private FoodSourceOptionDto Combined(string key, IReadOnlyList<ItemView.WayOption> ways)
    {
        var parts = key.Split(ItemView.SourceOr, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return Missing(key);
        var named = parts.Select(p => p == ItemView.FreeSource ? "Free" : p == ItemView.NoneSource ? "not available" : Missing(p).Label).ToList();
        double? hours = null;
        foreach (var p in parts)
        {
            if (p == ItemView.FreeSource) { hours = 0; break; }
            if (p == ItemView.NoneSource) break;
            if (ways.Where(o => o.GroupId == p || o.Way.Key == p).Select(o => (double?)o.Hours).Min() is { } h) { hours = h; break; }
        }
        var first = Missing(parts[0]);
        return new FoodSourceOptionDto(key, string.Join(", else ", named), first.Group, first.GroupIcon, false, hours);
    }

    private static string[] Parts(string key) =>
        key.Split(ItemView.SourceOr, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>A source the item has no available way for (locked, or not a way to get it at all).</summary>
    private FoodSourceOptionDto Missing(string key)
    {
        if (key.StartsWith("way:", StringComparison.Ordinal) && key[4..].Split('|', 2) is [var type, var id])
        {
            var g = lk.Skills.GroupOf(type, id);
            return new FoodSourceOptionDto(key, lk.NameOf(type, id), g?.Name ?? type, g?.Icon, true, null);
        }
        var (name, icon) = GroupName(key);
        return new FoodSourceOptionDto(key, name, name, icon, false, null);
    }

    /// <summary>A group id's name and icon: a skill (MelvorBase:Cooking) or a place without one (group:Shop).</summary>
    private static (string Name, string? Icon) GroupName(string groupId) => groupId.StartsWith("group:", StringComparison.Ordinal)
        ? (groupId[6..], null)
        : groupId.Contains(':') ? (Core.Data.Skills.Name(groupId), Core.Data.Skills.Icon(groupId)) : (groupId, null);

    private string WayName(ItemView.UnitWay way) => ReferenceEquals(way, ItemView.FreeWay) ? "free" :
        way.Recipe?.Name ?? Calc?.Rate(way.SourceType, way.SourceId)?.Name ?? lk.NameOf(way.SourceType, way.SourceId);

    /// <summary>What one plan of making <paramref name="count"/> foods takes: hours of processing, bank items used, the first item short.</summary>
    private sealed record BankRun(bool Ok, double Hours, Dictionary<string, double> Uses, string? Short);

    /// <summary>
    /// Making <paramref name="count"/> of a food from the bank only: each item is taken from the bank first, the rest made
    /// along its way (the Sources list's) when that way has item inputs (cooking, opening…); a way with none (fishing,
    /// gathering, buying) can't run, so the item is short. Free items are unlimited and leave the bank alone; Not available
    /// ones (<paramref name="bankOnly"/>) are the bank's stock only. The food itself is always made.
    /// </summary>
    private static BankRun Run(string foodId, double count, IReadOnlyDictionary<string, ItemView.UnitWay> ways, IReadOnlySet<string> bankOnly,
        IReadOnlyDictionary<string, long> bank)
    {
        var left = new Dictionary<string, double>(StringComparer.Ordinal);
        var uses = new Dictionary<string, double>(StringComparer.Ordinal);
        var onPath = new HashSet<string>(StringComparer.Ordinal);
        double hours = 0;
        string? shortOf = null;

        bool Make(string id, double q, int depth)
        {
            if (depth > 12 || !ways.TryGetValue(id, out var way) || way.Inputs.Count == 0 || !onPath.Add(id)) { shortOf ??= id; return false; }
            try
            {
                hours += q * way.OwnHours;
                foreach (var (input, perUnit) in way.Inputs)
                    if (!Need(input, q * perUnit, depth + 1)) return false;
                return true;
            }
            finally { onPath.Remove(id); }
        }

        bool Need(string id, double q, int depth)
        {
            bool only = bankOnly.Contains(id);
            if (!only && ways.TryGetValue(id, out var w) && ReferenceEquals(w, ItemView.FreeWay)) return true; // free: unlimited, the bank keeps its own
            double have = left.TryGetValue(id, out var l) ? l : bank.GetValueOrDefault(id);
            double take = Math.Min(have, q);
            left[id] = have - take;
            if (take > 0) uses[id] = uses.GetValueOrDefault(id) + take;
            double rest = q - take;
            if (rest <= 1e-9 * Math.Max(1, q)) return true;
            if (only) { shortOf ??= id; return false; } // not available: the bank's stock is all there is
            return Make(id, rest, depth);
        }

        bool ok = Make(foodId, count, 0);
        return new BankRun(ok, hours, uses, shortOf);
    }

    /// <summary>How much of a food the bank already holds and how many more it can make (see <see cref="Run"/>).</summary>
    private FoodBankDto FromBank(CombatView.CombatFoodValue f, IReadOnlyDictionary<string, ItemView.UnitWay> ways, IReadOnlySet<string> bankOnly,
        IReadOnlyDictionary<string, long> bank)
    {
        long inBank = bank.GetValueOrDefault(f.ItemId);
        // The most whole foods that run: double up, then halve the gap.
        long lo = 0, hi = 1;
        while (hi <= 1L << 40 && Run(f.ItemId, hi, ways, bankOnly, bank).Ok) { lo = hi; hi *= 2; }
        while (hi - lo > 1)
        {
            long mid = lo + (hi - lo) / 2;
            if (Run(f.ItemId, mid, ways, bankOnly, bank).Ok) lo = mid; else hi = mid;
        }
        var made = lo > 0 ? Run(f.ItemId, lo, ways, bankOnly, bank) : null;
        var limit = Run(f.ItemId, lo + 1, ways, bankOnly, bank).Short;
        var uses = (made?.Uses ?? []).Where(kv => kv.Value > 1e-9)
            .Select(kv => new FoodUseDto(lk.Ref("Item", kv.Key), kv.Value, bank.GetValueOrDefault(kv.Key)))
            .OrderByDescending(u => u.Quantity).ToList();
        double h = made?.Hours ?? 0;
        return new FoodBankDto(inBank, lo, h, lo > 0 && h > 0 ? lo * f.Hp / h : null, uses,
            limit is null || limit == f.ItemId || lo >= 1L << 40 ? null : lk.Ref("Item", limit));
    }

    /// <summary>The steps of the fastest way to make one item, raw materials first (an item met twice is one step).</summary>
    private List<FoodStepDto> Chain(string itemId, IReadOnlyDictionary<string, ItemView.UnitWay> ways)
    {
        var order = new List<string>();
        var qty = new Dictionary<string, double>(StringComparer.Ordinal);
        var onPath = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string id, double q, int depth)
        {
            if (depth > 12 || !ways.TryGetValue(id, out var way) || !onPath.Add(id)) return;
            try
            {
                foreach (var (input, perUnit) in way.Inputs) Visit(input, q * perUnit, depth + 1);
            }
            finally { onPath.Remove(id); }
            if (!qty.ContainsKey(id)) order.Add(id);
            qty[id] = qty.GetValueOrDefault(id) + q;
        }

        Visit(itemId, 1, 0);
        var steps = new List<FoodStepDto>();
        foreach (var id in order)
        {
            var way = ways[id];
            var group = lk.Skills.GroupOf(way.SourceType, way.SourceId);
            string action = WayName(way);
            steps.Add(new FoodStepDto(lk.Ref("Item", id), group?.Name ?? way.SourceType, group?.Icon, action, qty[id], way.OwnHours * qty[id]));
        }
        return steps;
    }
}
