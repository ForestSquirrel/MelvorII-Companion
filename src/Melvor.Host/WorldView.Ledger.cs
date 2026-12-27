// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;

namespace Melvor.Host;

/// <summary>One selected activity. When Production already gives the bill, reuse it.</summary>
public sealed record WorldWorkDto(string? Skill, double Actions, string? Source, string? SupplyItem, string? ForUpgrade,
    ObjectRefDto? Enemy, IReadOnlyList<PlanQuantityDto>? Inputs = null, IReadOnlyList<PlanQuantityDto>? Outputs = null,
    string? Variant = null);

/// <summary>Spendable stock on entry, net change, and gross flows in the chosen example.
/// Made includes by-products and passive production. Outside only counts actual shopping receipts.</summary>
public sealed record WorldMaterialDto(ObjectRefDto Item, double Start, double Change, double Used, double Made, double Outside,
    double? SetAside = null);

public sealed record WorldLedgerDto(double Hours, IReadOnlyList<WorldMaterialDto> Materials,
    IReadOnlyList<PlanSkillChangeDto> Skills, IReadOnlyList<PlanSkillChangeDto> Techniques,
    IReadOnlyList<ObjectRefDto>? Unavailable = null);

public sealed record WorldRemainingDto(WorldLedgerDto Ledger, IReadOnlyList<WorldStretchDto> Stretches, bool MoreSteps, WorldNextDto? Next);

internal sealed partial class WorldView
{
    // Capture an immutable replay, never a tracker the watcher can advance.
    // No search or sampling takes place when the Planner requests it.
    private Lazy<WorldRemainingDto> SnapshotRoute(WorldRun run, string key, WorldGoal goal,
        IReadOnlyDictionary<string, Flow>? held) => new(() =>
    {
        int limit = goal is SlayerGoal ? 32 : goal is PassiveTraining ? PassiveSteps : int.MaxValue;
        var rows = Stretches(run, key, limit == int.MaxValue ? limit : limit + 1, goal);
        bool more = rows.Count > limit;
        if (more) rows.RemoveAt(limit);
        var next = NextOf(run, key, production: goal);
        // The timed work ends when we have the item. The Guild still requires
        // the player to equip it, including on an otherwise empty replay.
        if (goal is ProductGoal { Equip: { } equip } && run.Reached && !equip.Complete(run.End))
        {
            rows.Add(EquipmentStep(equip, run.End, run.Hours));
            if (next is null or { Kind: "done" })
                next = new("equip", equip.Label, 0, "Following checks the next save for the equip action.");
        }
        return new(Ledger(run, held), rows, more, next);
    });

    private WorldWorkDto Work(WorldStretch s, bool hasBill) =>
        new(s.Skill, s.Actions, s.EnemyId is { } enemy ? WorldSources.Enemy(enemy) : WorldSources.Row(s.Skill, s.RowId!),
            s.SupplyItem, s.ForUpgrade, s.EnemyId is { } id ? EnemyRef(id) : null,
            hasBill ? null : planner.Quantities(s.Costs), hasBill ? null : planner.Quantities(s.Gives), s.Variant);

    private WorldWorkDto Work(Converted c, bool hasProduction)
    {
        if (hasProduction || c.Id == Planner.BuySource)
            return new(null, c.Uses, c.Id, c.Item, null, null);
        IReadOnlyList<PlanQuantityDto> Bill(IReadOnlyDictionary<string, double>? amount,
            IReadOnlyDictionary<string, double>? unit) => amount is not null ? planner.Quantities(amount) :
            unit is null ? [] : planner.Quantities(unit.ToDictionary(p => p.Key, p => p.Value * c.Uses));
        return new(null, c.Uses, c.Id, c.Item, null, null,
            [.. Bill(c.Costs, c.Recipe?.Costs), .. Bill(c.Currencies, c.Recipe?.Currencies)], Bill(c.Gives, c.Recipe?.Gives));
    }

    // Read the example once. Rates, alternative upgrades and conditional
    // responses can describe mutually exclusive futures and are never added here.
    private WorldLedgerDto Ledger(WorldRun run, IReadOnlyDictionary<string, Flow>? held = null)
    {
        var used = new Dictionary<string, double>(StringComparer.Ordinal);
        var made = new Dictionary<string, double>(StringComparer.Ordinal);
        var outside = new Dictionary<string, double>(StringComparer.Ordinal);
        static void Add(Dictionary<string, double> total, IReadOnlyDictionary<string, double>? lines, double scale = 1)
        {
            if (lines is null) return;
            foreach (var (id, amount) in lines)
                if (amount > 0) total[id] = total.GetValueOrDefault(id) + amount * scale;
        }
        foreach (var row in run.Stretches)
        {
            Add(used, row.Costs);
            Add(made, row.Gives);
        }
        // A purchase takes effect at DetourEnds, even when it takes no time.
        // A window can close before that event, with the bill still unpaid.
        ActionTaken? pending = null;
        foreach (var e in run.Events)
        {
            if (e.Supply is { } lane)
            {
                Add(used, lane.Costs);
                Add(used, lane.Currencies);
                Add(made, lane.Gives);
            }
            switch (e.Event)
            {
                case Converted { Id: Planner.BuySource } receipt:
                    outside[receipt.Item] = outside.GetValueOrDefault(receipt.Item) + receipt.Uses;
                    break;
                case Converted { Costs: null, Recipe: { } recipe } c:
                    Add(used, recipe.Costs, c.Uses);
                    Add(used, recipe.Currencies, c.Uses);
                    Add(made, recipe.Gives, c.Uses);
                    break;
                case Converted c:
                    Add(used, c.Costs);
                    Add(used, c.Currencies);
                    Add(made, c.Gives);
                    break;
                case ActionTaken upgrade when upgrade.ItemCosts is not null || upgrade.CurrencyCosts is not null:
                    pending = upgrade;
                    break;
                case DetourEnds endOfWork when pending?.Id == endOfWork.Id:
                    Add(used, pending.ItemCosts);
                    Add(used, pending.CurrencyCosts);
                    pending = null;
                    break;
            }
        }
        var start = run.Start;
        var end = run.End;
        // The snapshot includes preservation, automatic lanes, real payments
        // and capped wallets. Reconstructing the bank by subtraction loses these.
        static double Amount(WorldSnapshot w, string id) => Value(w.Bank, id) + Value(w.Currencies, id);
        var ids = used.Keys.Concat(made.Keys).Concat(outside.Keys)
            .Concat(start.Bank.Keys).Concat(end.Bank.Keys).Concat(start.Currencies.Keys).Concat(end.Currencies.Keys);
        var items = new List<WorldMaterialDto>();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            double before = Amount(start, id), delta = Amount(end, id) - before;
            if (Math.Abs(delta) < 1e-9 && !used.ContainsKey(id) && !made.ContainsKey(id) && !outside.ContainsKey(id)) continue;
            items.Add(new(planner.ItemRef(id), before, delta, used.GetValueOrDefault(id),
                made.GetValueOrDefault(id), outside.GetValueOrDefault(id), held?.GetValueOrDefault(id).Value));
        }
        var skills = new List<PlanSkillChangeDto>();
        foreach (var (id, flow) in end.Xp)
        {
            double before = Value(start.Xp, id);
            if (flow.Value > before)
                skills.Add(new(planner.SkillRef(id), ExperienceTable.LevelFromXp(before, Planner.LevelCap),
                    ExperienceTable.LevelFromXp(flow.Value, Planner.LevelCap), flow.Value - before, before));
        }
        var techniques = new List<PlanSkillChangeDto>();
        foreach (var (id, flow) in end.Techniques)
        {
            double before = Value(start.Techniques, id);
            if (flow.Value <= before) continue;
            int cap = TechniqueCap(id);
            techniques.Add(new(lk.Ref("AgilityTechnique", id), MoreProgressReader.TechniqueLevel(before, cap),
                MoreProgressReader.TechniqueLevel(flow.Value, cap), flow.Value - before, before));
        }
        var missing = run.Events.Select(e => e.Event).OfType<Stuck>().LastOrDefault()?.UnavailableIngredients;
        return new(run.Hours, items, skills, techniques, missing?.Select(planner.ItemRef).ToArray());
    }
}
