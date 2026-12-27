// SPDX-License-Identifier: MIT
using System.Runtime.CompilerServices;
using Melvor.Calc;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Data;
using Melvor.Core.Modifiers;
using Melvor.Core.Progress;

namespace Melvor.Host;

/// <summary>Compare the current setup's gross revenue with earning GP from scratch at the same levels.</summary>
internal sealed class MoneyView(Lookups lk)
{
    public CalcView? Calc { get; init; }
    public CombatView? Combat { get; init; }
    public PlannerView? Planner { get; init; }

    internal const string GoldPieces = UnitCosts.Gold;
    internal static long SellGp(GameData data, string itemId, ModifierSet? mods = null) => WorldGold.SellGp(data, itemId, mods);

    private sealed record Label(string Skill, string SkillIcon, string? Icon, string? Group);
    private sealed record Report(GoldComparison Comparison, Dictionary<(string Skill, string Id), Label> Labels,
        Dictionary<string, long> Prices);

    // The Money screen and a plan can ask for the same report. Share completed
    // work for that exact, immutable save, without retaining previous saves.
    private sealed class Cache { public Report? Value; }
    private readonly ConditionalWeakTable<WorldSnapshot, Cache> _cache = new();

    private Report At(WorldSnapshot world, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var entry = _cache.GetOrCreateValue(world);
        lock (entry)
        {
            cancel.ThrowIfCancellationRequested();
            return entry.Value ??= Calculate(world, cancel);
        }
    }

    internal GoldComparison Compare(WorldSnapshot world, CancellationToken cancel) => At(world, cancel).Comparison;

    public MoneyDto Get(CancellationToken cancel = default)
    {
        var report = Calc?.Live is { } world ? At(world, cancel) : Calculate(null, cancel);
        var rows = new List<MoneyRowDto>();
        foreach (var estimate in report.Comparison.Rows)
        {
            var r = estimate.Row;
            var label = report.Labels[(r.Skill!, r.RowId)];
            var sells = r.Gives.Where(x => x.Value > 0 && report.Prices.GetValueOrDefault(x.Key) > 0)
                .Select(x => new MoneyItemDto(lk.Ref("Item", x.Key), x.Value, x.Value * report.Prices[x.Key]))
                .OrderByDescending(x => x.GpPerHour).ToList();
            var target = r.EnemyId is { } enemy ? lk.Ref("Enemy", enemy) : sells.FirstOrDefault()?.Item;
            rows.Add(new MoneyRowDto(r.RowId, r.Name, label.Icon, label.Skill, label.SkillIcon, label.Group,
                estimate.Raw, estimate.Sales, estimate.NetPerHour, target, sells, estimate.Supplies?.Hours,
                estimate.Supplies?.Gold, r.Variant is not null, estimate.Missing is { } id
                    ? lk.Ref(id == PrayerRules.Points ? "Currency" : "Item", id) : null));
        }
        return new MoneyDto(rows);
    }

    private Report Calculate(WorldSnapshot? world, CancellationToken cancel)
    {
        var data = lk.Data;
        var state = world?.State(data);
        var mods = world?.Modifiers(data, state);
        var prices = new Dictionary<string, long>(StringComparer.Ordinal);
        long Price(string id) => prices.TryGetValue(id, out var saved) ? saved : prices[id] = SellGp(data, id, mods);

        var rows = new List<PlanRow>();
        var labels = new Dictionary<(string, string), Label>();
        var rates = world is not null && Planner is not null ? new WorldPlanRates(Planner, new PlanRequestDto([])) : null;
        if (world is not null) rates?.OnSave(world);
        if (Calc is not null)
            foreach (var (key, _) in CalcView.SkillKeys)
            {
                cancel.ThrowIfCancellationRequested();
                var table = Calc.Table(key, new Dictionary<string, string?>(), state, world, fundFood: rates is not null);
                if (table is null) continue;
                foreach (var r in table.Rows)
                    labels[(key, r.Id)] = new(table.Name, table.Icon, r.Icon, r.Group);
                // Keep individual crops and animal rows. The planner aggregates plots and
                // pastures into an XP goal and omits the recurring cost of replacing animals.
                if (rates is null || key is "farming" or "ranching")
                {
                    rows.AddRange(table.Rows.Where(r => r.Unlocked).Select(r => CalculatorRow(key, r)));
                    if (key == "farming" && world?.Toolbelts.GetValueOrDefault("MelvorBase:Farming") is { Count: > 0 } tools)
                    {
                        var bare = tools.Keys.ToDictionary(k => "tb:" + k, _ => (string?)"none");
                        if (Calc.Table(key, bare, state, world) is { } plain)
                            foreach (var r in plain.Rows.Where(r => r.Unlocked))
                                rows.Add(CalculatorRow(key, r) with { Variant = PlanRow.NoPotion, Name = r.Name + " (without tools)" });
                    }
                }
                else
                    foreach (var r in rates.Rows(world!, key))
                    {
                        if (!r.Unlocked) continue;
                        labels.TryAdd((key, r.RowId), new(table.Name, table.Icon, null, null));
                        rows.Add(r with { Skill = key });
                    }
            }

        if (Combat is not null && world is not null && state is not null)
        {
            var areas = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            foreach (var e in data.OfType("Enemy"))
                if (lk.Locations.LootAreasOf(e.Id).FirstOrDefault(a => QuestPlanner.ObjectDoable(a, state)) is { } area)
                    areas[e.Id] = area;
            var fights = Combat.TaskEnemies(areas.Keys.ToHashSet(StringComparer.Ordinal), cancel,
                world: world, areaFor: id => areas[id]);
            foreach (var e in fights)
            {
                labels[("combat", e.Id)] = new("Combat", Skills.Icon("MelvorBase:Attack"), e.Icon, e.Area);
                rows.Add(Fight(e, world.Food.GetValueOrDefault(CombatFight.Entity)));
            }
        }

        IReadOnlyList<PlanRecipe> Recipes(string id) =>
            id == PrayerRules.Points && world is not null && state is not null
                ? ItemRecipes.Burials(data, world, state) : ItemRecipes.For(lk, id, state);
        return new(WorldGold.Compare(rows, Price, Recipes, cancel, data.OfType("Item").Select(i => i.Id)), labels, prices);
    }

    private static Dictionary<string, double> Sum(IEnumerable<ItemRateDto> entries) =>
        entries.Where(x => x.PerHour > 0 && double.IsFinite(x.PerHour)).GroupBy(x => x.Item.Id)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.PerHour), StringComparer.Ordinal);

    private static PlanRow CalculatorRow(string skill, CalcRowDto row)
    {
        var earns = Sum(row.Items.Where(x => x.Item.Type == "Currency"));
        if (earns.Count == 0 && row.Values.GetValueOrDefault("gp") is > 0 and var gp) earns[GoldPieces] = gp;
        return new PlanRow(row.Id, row.Name, row.Unlocked, row.LevelRequired, 0, row.CompletionsPerHour ?? 0,
            Sum(row.Items.Where(x => x.Item.Type == "Item")), Sum(row.Costs), Earns: earns) { Skill = skill };
    }

    internal static PlanRow Fight(CombatEnemyRowDto e, string? food)
    {
        // Used contains ammunition, runes and toolbelt consumption. The simulator
        // tracks actual food eaten and prayer points spent separately.
        var costs = Sum(e.Used);
        if (food is not null && e.Values.GetValueOrDefault("food") is > 0 and var eaten)
            costs[food] = costs.GetValueOrDefault(food) + eaten;
        double prayer = e.Measures?.Prayer.SpentPerHour ?? e.Values.GetValueOrDefault("prayer") ?? 0;
        if (prayer > 0) costs[PrayerRules.Points] = prayer;
        return new PlanRow(e.Id, e.Name, true, 0, 0, e.Values.GetValueOrDefault("kills") ?? 0,
            Sum(e.Drops), costs, Earns: new Dictionary<string, double> { [GoldPieces] = e.Values.GetValueOrDefault("gp") ?? 0 })
        {
            Skill = "combat", EnemyId = e.Id,
        };
    }
}
