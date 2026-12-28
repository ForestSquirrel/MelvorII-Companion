// SPDX-License-Identifier: MIT
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string IronOre = "MelvorBase:IronOre", Coal = "MelvorBase:Coal", Steel = "MelvorBase:SteelBar";

    private static byte[] ListSave(int level = 50, Dictionary<string, int>? bank = null,
        IReadOnlySet<string>? locked = null, Guid? character = null, DateTime? timestamp = null,
        IReadOnlyDictionary<string, byte[]>? combat = null) =>
        FormatTests.SyntheticSave(version: 34, bankItems: bank, locked: locked, character: character, timestamp: timestamp, extra: CalcView.SkillKeys.Concat(WorldCombat.Skills)
            .Select(s => s.Entity).Distinct().ToDictionary(s => s, _ => ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(level)))),
            components: combat is null ? null : new Dictionary<string, IReadOnlyDictionary<string, byte[]>> { ["MelvorBase:Combat"] = combat });

    [GameDataFact]
    public void Runecrafting_to_55_batches_each_repeated_rune_and_keeps_the_battlewand_switch()
    {
        using var watch = SyntheticPlanner(out _, ListSave(40));
        var (view, _) = Setup(out _, source: watch);
        var plan = Wait(view, view.Start(new WorldPlanRequestDto("sequence", Sequence: [new("goal", "runecrafting", 55)],
            QuickPlan: true, CombatSuppliers: true, ProtectLocked: true, GatherPlanting: true)));
        Assert.True(plan.Reached);
        var batch = Assert.IsType<SupplyBatchComparison>(Assert.Single(plan.Parts!).Batching);
        Assert.True(batch.GroupedSwitches < batch.OriginalSwitches);
        Assert.Equal(batch.OriginalHours, batch.GroupedHours, 8);
        Assert.Equal(["MelvorBase:BodyRune", "MelvorBase:FireBattlewand", "MelvorBase:DeathRune"],
            plan.Stretches.Where(s => s.Production?.Main == true).Select(s => s.RowId));
    }

    [GameDataFact]
    public void Partial_free_lists_still_gather_the_other_ingredients_and_match_the_Planner()
    {
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out var planner, source: watch);
        var actions = new WorldPlanRequestDto("actions", "smithing", Rows: [Steel], Count: 3);
        foreach (var free in new string[][] { [], [Coal], [IronOre], [Coal, IronOre] })
        {
            var request = actions with { Whitelist = free };
            var ctx = planner.Context(request.RateSettings());
            var old = new Planner(ctx.Rates, ctx.Xp, ctx.Bank, lists: ctx.Lists).Run([new ActionGoal("bars", "smithing", [Steel], 3)]);
            Assert.Empty(old.Shopping);
            var plan = Wait(w, w.Start(request));
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            Assert.Equal(plan.BestHours!.Value, w.Track().PlanHours!.Value, 8);
            Assert.Equal(3, plan.Stretches.Where(s => s.Production?.Main == true).Sum(s => s.Production!.Actions), 8);
            var made = plan.Stretches.Where(s => s.Production?.Main == false).SelectMany(s => s.Production!.Products).ToList();
            foreach (string ingredient in new[] { Coal, IronOre })
            {
                double supplied = made.Where(p => p.Item.Id == ingredient).Sum(p => p.Quantity);
                if (free.Contains(ingredient))
                {
                    Assert.Equal(0, supplied);
                    Assert.True(old.Free![ingredient] > 0);
                }
                else Assert.True(supplied > 0, ingredient);
            }
            output.WriteLine($"Free {string.Join(", ", free)}  Planner {old.TotalHours:G8}  Next steps {plan.BestHours:G8}");
            Assert.Equal(old.TotalHours, plan.BestHours.Value, 8);
        }
    }

    [GameDataFact]
    public void Excluded_items_override_global_free_inputs_and_never_erase_saved_progress()
    {
        using var watch = SyntheticPlanner(out _, ListSave(bank: new() { [IronOre] = 100, [Coal] = 100, [Steel] = 5 }));
        var (w, _) = Setup(out _, source: watch);
        const string iron = "MelvorBase:IronBar";
        var mixed = new WorldPlanRequestDto("actions", "smithing", Rows: [Steel, iron], Count: 5, FreeInputs: true, Blacklist: [Coal]);
        var allowed = Wait(w, w.Start(mixed));
        Assert.True(allowed.Reached && allowed.Tracking, allowed.OutOfReach);
        Assert.All(allowed.Stretches.Where(s => s.Production?.Main == true), s => Assert.Equal(iron, s.RowId));
        Assert.Equal(5, allowed.Stretches.Sum(s => s.Production?.Actions ?? 0), 8);
        var before = w.Track();
        foreach (var bad in new[]
        {
            mixed with { Whitelist = [Coal] }, mixed with { Blacklist = [null!] },
            mixed with { Whitelist = ["MelvorBase:Missing"] }, mixed with { Blacklist = [""] },
        })
            Assert.Throws<InvalidOperationException>(() => w.Start(bad));
        var none = Wait(w, w.Start(mixed with { Rows = [Steel] }));
        Assert.False(none.Reached || none.Tracking);
        Assert.Contains("excluded", none.OutOfReach);
        var have = new WorldPlanRequestDto("item", Item: Steel, Quantity: 5, Blacklist: [Steel]);
        Assert.True(Wait(w, w.Start(have)).Reached);
        var missing = Wait(w, w.Start(have with { Quantity = 6 }));
        Assert.False(missing.Reached || missing.Tracking);
        Assert.Contains("excluded", missing.OutOfReach);
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void Exclusions_apply_to_food_and_recipe_inputs_but_replay_charge_is_real()
    {
        const string food = "MelvorBase:CodSushi", skill = "MelvorBase:Thieving", target = "MelvorBase:StoneMason";
        const string key = "MelvorBase:BankChestKey", half = key + "HalfA";
        using var watch = SyntheticPlanner(out var planner);
        var w = new WorldSnapshot
        {
            Xp = WorldSnapshot.Empty<Flow>().Add(skill, new Flow(ExperienceTable.XpForLevel(78))),
            Food = WorldSnapshot.Empty<string>().Add(skill, food),
            Bank = WorldSnapshot.Empty<Flow>().Add(food, new Flow(1)),
        };
        var restricted = new WorldPlanRates(planner, new PlanRequestDto([], Blacklist: [food, half]));
        var rows = restricted.Rows(w, "thieving");
        Assert.DoesNotContain(rows, r => r.Meal?.Item == food || r.Costs.ContainsKey(food));
        Assert.Contains(rows, r => r.RowId == "MelvorBase:Citizen" && r.Meal is null);
        Assert.DoesNotContain(restricted.Foods(), f => f.ItemId == food);
        Assert.Empty(restricted.Recipes(key, w));
        Assert.Contains(restricted.SavedRates.Recipes(key, w), r => r.Costs.ContainsKey(half));

        var charged = restricted.SavedRates.Rows(w, "thieving").Single(r => r.RowId == target);
        var goal = new WorldGoal.Actions(5) { RowIds = new HashSet<string> { target } };
        var played = w with
        {
            Xp = w.Xp.SetItem(skill, new Flow(w.Xp[skill].Value + 2 * charged.XpPerHour / charged.ActionsPerHour)),
            Statistics = w.Statistics.Add(skill + "SuccessfulAction" + WorldSnapshot.StatisticKeySeparator + target, 4),
        };
        var progress = new ActionProgress().Observe(goal, "thieving", restricted, new(w, skill, target), new(played, skill, target));
        Assert.False(progress.Uncertain);
        Assert.Equal(2, progress.Done);
        var end = w with { Time = w.Time.AddHours(2 / charged.Costs[food]) };
        foreach (var rates in new[] { restricted, new WorldPlanRates(planner, new PlanRequestDto([], Whitelist: [food])) })
        {
            var replay = ProgressCheck.Of(w, end, rates, "thieving", target, null)!;
            Assert.Equal(1, replay.Run.Stretches.Sum(s => s.Costs.GetValueOrDefault(food)), 7);
            Assert.DoesNotContain(food, replay.Run.Stretches[^1].Costs);
        }
    }

    [GameDataFact]
    public void Item_lists_do_not_give_a_free_target_or_an_excluded_recipe_and_drop()
    {
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out _, source: watch);
        const string key = "MelvorBase:BankChestKey", half = key + "HalfA", other = key + "HalfB";
        var bars = new WorldPlanRequestDto("item", Item: Steel, Quantity: 10, FromScratch: true, Whitelist: [Steel, Coal, IronOre]);
        var make = Wait(w, w.Start(bars));
        Assert.True(make.Tracking && make.Reached, make.OutOfReach);
        Assert.True(make.BestHours > 0);
        Assert.Contains(make.Stretches, t => t.RowId == Steel && t.Production!.Actions > 0);
        var pieces = bars with { Item = key, Quantity = 1, Whitelist = [other], Blacklist = [half] };
        var before = w.Track();
        var blocked = Wait(w, w.Start(pieces));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.Contains("excluded", blocked.OutOfReach);
        Assert.Contains(TestEnv.Data.Get("Item", half)!.DisplayName!, blocked.OutOfReach);
        var drop = Wait(w, w.Start(new("drops", Item: Steel, Quantity: 1, Blacklist: [Steel])));
        Assert.False(drop.Reached || drop.Tracking);
        Assert.Contains("excluded", drop.OutOfReach);
        Assert.Equal(before, w.Track());
        var built = Wait(w, w.Start(pieces with { Blacklist = null, Whitelist = [half, other] }));
        Assert.True(built.Reached && built.Tracking, built.OutOfReach);
        Assert.Equal(0, built.BestHours);
        Assert.True(Assert.Single(built.Stretches).Production!.Conversion);
    }
}
