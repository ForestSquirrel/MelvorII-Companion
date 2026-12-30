// SPDX-License-Identifier: MIT
namespace Melvor.Calc.Planning;

/// <summary>One output of an activity. Only Sold + Stock is deducted from the projected bank.</summary>
public sealed record PlanSale(string Activity, string Name, string Item, long Price, double Made, double Sold, double Stock, double Keep, double PerHour);
public sealed record PlanGold(double Start, double Direct, double Sales, double Spent, double? Target, bool CountBank)
{
    public double Net => Direct + Sales - Spent;
}

/// <summary>Sales are recommendations. Compute the supply chain before allocating any of its surplus.</summary>
public sealed class PlanSales(long wallet, IReadOnlyDictionary<string, long> stock, Func<string, long> price,
    IReadOnlySet<string> defaults)
{
    public const string Gp = "MelvorBase:GoldPieces";
    private readonly Dictionary<string, double> _work = [];
    private readonly Dictionary<string, (double Work, double Value)> _previous = [];
    private readonly Dictionary<string, List<PlanRow>> _actions = [];
    private readonly List<Dictionary<string, double>> _balances = [];
    private readonly Dictionary<string, long> _prices = [];
    private readonly HashSet<string> _selected = [.. defaults];

    private long Price(string id) => _prices.TryGetValue(id, out var p) ? p : _prices[id] = price(id);
    private bool Sell(PlanGoal goal, string activity, string id) =>
        goal.SellOverrides?.GetValueOrDefault(activity)?.GetValueOrDefault(id, defaults.Contains(id)) ?? defaults.Contains(id);

    internal double Rate(ActionGoal goal, PlanRow row) =>
        (row.Earns?.GetValueOrDefault(Gp) ?? 0) + row.Gives.Sum(x =>
            Sell(goal, goal.Skill + "/" + row.RowId, x.Key) ? x.Value * Price(x.Key) : 0);

    internal double Work(ActionGoal goal, List<PlanRow> rows)
    {
        _actions[goal.Id] = rows;
        if (_work.TryGetValue(goal.Id, out var amount)) return amount;
        double available = goal.UseBank ? wallet : 0;
        if (goal.UseBank)
            foreach (var id in rows.SelectMany(r => r.Gives.Keys.Where(k => Sell(goal, goal.Skill + "/" + r.RowId, k))).Distinct())
                available += (double)stock.GetValueOrDefault(id) * Price(id);
        return _work[goal.Id] = Math.Max(0, goal.GoldTarget!.Value - available);
    }

    internal void Snapshot(Dictionary<string, double> bank) =>
        _balances.Add(_selected.ToDictionary(id => id, id => bank.GetValueOrDefault(id)));

    // Reprice a GP stop when supplies, reservations, or an earlier goal changed the gross amount required.
    // Replaying the same planner keeps level boundaries, material sourcing and later goals consistent.
    internal PlanResult Run(IReadOnlyList<PlanGoal> goals, IReadOnlyDictionary<string, double> bank, Func<PlanResult> calculate)
    {
        _work.Clear();
        _previous.Clear();
        foreach (var goal in goals.Where(g => g.SellOverrides != null))
            foreach (var choices in goal.SellOverrides!.Values)
                foreach (var (id, on) in choices)
                    if (on) _selected.Add(id);
        for (int pass = 0; ; pass++)
        {
            _balances.Clear();
            _actions.Clear();
            var plan = calculate();
            var change = new Dictionary<string, double>(plan.BankChange);
            var sold = new Dictionary<string, double>();
            var soldStock = new Dictionary<string, double>();
            double balance = wallet;
            bool retry = false;
            for (int i = 0; i < goals.Count; i++)
            {
                var goal = goals[i];
                var root = plan.Steps[i];
                var action = goal as ActionGoal;
                bool countBank = action is { GoldTarget: not null, UseBank: true };
                double direct = 0, spent = 0, sales = 0;
                foreach (var step in Walk(root))
                {
                    direct += step.Produced.GetValueOrDefault(Gp);
                    spent += step.Currencies.GetValueOrDefault(Gp);
                    var outputs = Outputs(step, step == root ? _actions.GetValueOrDefault(goal.Id) : null);
                    foreach (var ((activity, id), (name, made)) in outputs)
                    {
                        if (id == Gp) continue;
                        long unit = Price(id);
                        if (unit <= 0) continue;
                        bool selected = Sell(goal, activity, id);
                        double already = sold.GetValueOrDefault(id);
                        double before = (i == 0 ? bank : _balances[i - 1]).GetValueOrDefault(id);
                        double held = bank.GetValueOrDefault(id) - stock.GetValueOrDefault(id);
                        // Only actual bank stock is eligible. A dip later in the plan is a reservation,
                        // even if another step eventually replenishes the item.
                        double spare = double.PositiveInfinity;
                        for (int j = i; selected && j < goals.Count; j++)
                        {
                            double reserve = goals[j] is ItemGoal item && item.ItemId == id ? item.Quantity : 0;
                            spare = Math.Min(spare, _balances[j].GetValueOrDefault(id) - Math.Max(held, reserve));
                        }
                        double keep = Math.Max(0, _balances[i].GetValueOrDefault(id) - spare - held);
                        double free = Math.Max(0, spare - already);
                        double existing = 0;
                        if (selected && countBank && step == root)
                        {
                            double left = stock.GetValueOrDefault(id) - soldStock.GetValueOrDefault(id);
                            double need = Math.Ceiling(Math.Max(0, action!.GoldTarget!.Value - balance - sales - direct + spent) / unit);
                            existing = Math.Max(0, Math.Min(Math.Min(free, need), Math.Min(left, before - held - already)));
                            soldStock[id] = soldStock.GetValueOrDefault(id) + existing;
                        }
                        double amount = selected ? Math.Min(made, free - existing) : 0;
                        double hours = step.Segments.Where(s => s.Skill + "/" + s.RowId == activity).Sum(s => s.Hours);
                        double perHour = hours > 0 ? made / hours : _actions.GetValueOrDefault(goal.Id)?
                            .FirstOrDefault(r => step.Skill + "/" + r.RowId == activity)?.Gives.GetValueOrDefault(id) ?? 0;
                        step.Sales.Add(new(activity, name, id, unit, made, amount, existing, keep, perHour));
                        if (amount + existing <= 0) continue;
                        sold[id] = already + amount + existing;
                        change[id] = change.GetValueOrDefault(id) - amount - existing;
                        sales += (amount + existing) * unit;
                    }
                }
                var gold = new PlanGold(balance, direct, sales, spent, action?.GoldTarget, countBank);
                if (gold.Target != null || sales > 0 || direct > 0) root.Gold = gold;
                balance += gold.Net;
                if (gold.Target is not double target || !_work.TryGetValue(goal.Id, out var work)) continue;
                double value = countBank ? balance : gold.Net;
                double gap = target - value;
                if (Math.Abs(gap) < 0.001 || (gap < 0 && work == 0)) continue;
                double slope = 1;
                // A later step may be making up a large shortfall. Until we cover it, every
                // additional drop just displaces that step's production and earns zero GP.
                double shortfall = 0;
                if (gap > 0 && sales == 0 && direct == 0)
                    foreach (var row in root.Sales.Where(r => r.Made > 0 && Sell(goal, r.Activity, r.Item)))
                        foreach (var later in plan.Steps.Skip(i + 1).SelectMany(Walk))
                            if (later.ItemId == row.Item)
                                shortfall += later.Produced.GetValueOrDefault(row.Item) * row.Price;
                if (_previous.TryGetValue(goal.Id, out var last) && work != last.Work && value != last.Value)
                    slope = (value - last.Value) / (work - last.Work);
                _previous[goal.Id] = (work, value);
                double next = Math.Max(0, work + gap / slope + shortfall);
                if (pass < 8 && root.Reached && slope > 0 && double.IsFinite(next) && next != work)
                {
                    _work[goal.Id] = next;
                    retry = true;
                }
                else if (gap > 0)
                {
                    root.Reached = false;
                    root.Notes.Add("The selected sales and GP drops do not cover the target after costs and reserved items.");
                }
            }
            if (!retry) return plan with { BankChange = change.Where(x => Math.Abs(x.Value) > 1e-8).ToDictionary() };
        }
    }

    private static IEnumerable<PlanStep> Walk(PlanStep step)
    {
        foreach (var child in step.Children)
            foreach (var nested in Walk(child)) yield return nested;
        yield return step;
    }

    private static Dictionary<(string, string), (string Name, double Made)> Outputs(PlanStep step, List<PlanRow>? actions)
    {
        var result = new Dictionary<(string, string), (string Name, double Made)>();
        foreach (var seg in step.Segments)
            if (seg.Gives != null)
                foreach (var (id, q) in seg.Gives)
                {
                    var key = (seg.Skill + "/" + seg.RowId, id);
                    result[key] = (seg.Name, result.GetValueOrDefault(key).Made + q);
                }
        if (actions != null)
            foreach (var row in actions)
                foreach (var id in row.Gives.Keys) result.TryAdd((step.Skill + "/" + row.RowId, id), (row.Name, 0));
        if (step.Segments.Count == 0 && actions == null && step.Source?.StartsWith("shop:", StringComparison.Ordinal) != true)
            foreach (var (id, q) in step.Produced)
                result[(step.Enemy != null ? "enemy:" + step.Enemy : step.Source ?? step.Lane ?? "combat", id)] = (step.Title, q);
        return result;
    }
}
