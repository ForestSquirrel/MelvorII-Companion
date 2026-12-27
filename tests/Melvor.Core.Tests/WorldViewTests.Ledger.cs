// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc.Planning;
using Melvor.Calc.World;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    [GameDataFact]
    public void Planner_ledger_links_the_selected_equipment_to_its_upgrade_and_bank_transfer()
    {
        const string hat = "MelvorBase:NoviceMiningHat";
        using var watch = SyntheticPlanner(out _, ListSave(50, new() { [hat] = 1 }));
        var (w, _) = Setup(out _, source: watch);
        var plan = Wait(w, w.Start(new("goal", "mining", 51, Rows: [Coal])));
        Assert.True(plan.Reached, plan.OutOfReach);
        var equip = Assert.Single(plan.Stretches, s => s.EquipItems?.Any(q => q.Item.Id == hat) == true);
        Assert.Null(equip.Payment);
        var alternative = Assert.Single(plan.Upgrades, a => a.Id == equip.RowId);
        Assert.Equal(equip.EquipItems, alternative.Requirements);
        Assert.True(alternative.SavesHours > 0);
        var balance = Assert.Single(plan.Ledger!.Materials, m => m.Item.Id == hat);
        Assert.Equal(1, balance.Used);
        Assert.Equal(-1, balance.Change);
    }

    [GameDataFact]
    public void Planner_ledger_prices_shared_work_once_and_links_each_activity_to_its_goal()
    {
        using var watch = SyntheticPlanner(out _, ListSave());
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("sequence", Sequence:
            [Work("smithing", Steel, 3), Work("smithing", Steel, 5)], Sources: SteelSources(), MergeShared: true);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Merge!.Applied, plan.Merge.Reason);
        Assert.Null(plan.Ledger);
        Assert.NotNull(plan.TrackingId);
        Assert.Equal(plan.TrackingId, w.Track().TrackingId);
        var parts = plan.Parts!;
        Assert.Equal(4, parts.Count);
        Assert.Equal(plan.BestHours!.Value, parts.Sum(p => p.Ledger!.Hours), 8);
        var materials = parts.SelectMany(p => p.Ledger!.Materials).ToLookup(x => x.Item.Id);
        foreach (var id in new[] { Coal, IronOre })
        {
            Assert.Equal(8, materials[id].Sum(x => x.Made), 7);
            Assert.Equal(8, materials[id].Sum(x => x.Used), 7);
            Assert.Equal(0, materials[id].Sum(x => x.Change), 7);
            Assert.Equal(0, materials[id].Sum(x => x.Outside));
            Assert.Equal(new[] { 1, 2 }, Assert.Single(parts, p => p.Production?.Item == id).SharedFor);
        }
        Assert.Equal(8, materials[Steel].Sum(x => x.Change), 7);
        foreach (var row in plan.Stretches)
        {
            var part = parts[row.GoalNumber!.Value - 1];
            Assert.Equal(WorldSources.Row(row.Work!.Skill!, row.RowId!), row.Work.Source);
            var source = row.Work.Skill == "mining" ? "MiningRecipe" : "ArtisanRecipe";
            Assert.NotNull(row.ActionIcon);
            Assert.Equal(TestEnv.Data.Get(source, row.RowId!)!.Icon, row.ActionIcon);
            Assert.Equal(row.Production!.Actions, row.Work.Actions);
            Assert.Equal(row.To - row.From, part.Ledger!.Hours, 8);
            Assert.Equal(row.XpPerHour * (row.To - row.From), Assert.Single(part.Ledger.Skills).XpGained, 6);
        }
    }

    [GameDataFact]
    public void Planner_ledger_separates_bank_outside_orders_and_finished_recipes()
    {
        const string key = "MelvorBase:BankChestKey", a = key + "HalfA", b = key + "HalfB";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [a] = 2 }));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("item", Item: key, Quantity: 2, Keep: new Dictionary<string, long> { [a] = 1 },
            Sources: new Dictionary<string, string> { [key] = "upgrade:" + key, [a] = Planner.BuySource, [b] = Planner.BuySource });
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        var lines = plan.Ledger!.Materials.ToDictionary(x => x.Item.Id);
        Assert.Equal(1, lines[a].Start);
        Assert.Equal(-1, lines[a].Change);
        Assert.Equal(2, lines[a].Used);
        Assert.Equal(0, lines[a].Made);
        Assert.Equal(1, lines[a].Outside);
        Assert.Equal(2, lines[b].Outside);
        Assert.Equal(2, lines[key].Made);
        Assert.Equal(2, lines[key].Change);
        Assert.Equal("upgrade:" + key, plan.Stretches[^1].Work!.Source);
        Assert.Equal(TestEnv.Data.Get("Item", key)!.Icon, plan.Stretches[^1].ActionIcon);
        Assert.All(plan.Shopping!, q => Assert.Equal(q.Quantity, lines[q.Item.Id].Outside));
        var again = Wait(w, w.Start(req with { Sources = Via(key, Planner.BuySource) }));
        Assert.NotEqual(plan.TrackingId, again.TrackingId);
        Assert.Equal(again.TrackingId, w.Track().TrackingId);
        Assert.Equal(key, Assert.Single(again.Shopping!).Item.Id);
        Assert.DoesNotContain(again.Ledger!.Materials, l => l.Item.Id == a || l.Item.Id == b);
    }

    [GameDataFact]
    public void Planner_ledger_accounts_for_locked_arrows_loot_and_combat_xp_without_duplicating_bills()
    {
        var save = ListSave(99, new() { [ListArrow] = 4 }, new HashSet<string> { ListArrow },
            combat: new Dictionary<string, byte[]> { ["Equipment"] = SavedBow(2) });
        using var watch = SyntheticPlanner(out _, save);
        var (w, _) = Setup(out _, source: watch);
        var plan = Wait(w, w.Start(CowBones() with { ProtectLocked = true }));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        var shots = plan.Stretches.Where(s => s.Loot is not null).ToList();
        Assert.NotEmpty(shots);
        var used = shots.Sum(s => s.Loot!.Supplies.Single(x => x.Item.Id == ListArrow).Quantity);
        var ledger = plan.Ledger!;
        var ammo = Assert.Single(ledger.Materials, x => x.Item.Id == ListArrow);
        Assert.Equal(2, ammo.Start);
        Assert.Equal(used, ammo.Used, 7);
        Assert.Equal(Assert.Single(plan.Shopping!).Quantity, ammo.Outside);
        Assert.Equal(ammo.Outside - used, ammo.Change, 7);
        Assert.Equal(shots.Sum(s => s.Loot!.Target.Quantity), Assert.Single(ledger.Materials, x => x.Item.Id == ListBone).Made, 7);
        Assert.All(shots, s =>
        {
            Assert.Equal(ListCow, s.Work!.Enemy!.Id);
            Assert.Equal(WorldSources.Enemy(ListCow), s.Work.Source);
            Assert.Null(s.Work.Inputs);
            Assert.Null(s.Work.Outputs);
        });
        foreach (var group in shots.SelectMany(s => s.Loot!.Xp).Where(x => x.Xp > 0).GroupBy(x => x.Skill.Id))
            Assert.Equal(group.Sum(x => x.Xp), Assert.Single(ledger.Skills, x => x.Skill.Id == group.Key).XpGained, 6);
    }

    [GameDataFact]
    public void Planner_ledger_distinguishes_stock_set_aside_and_follows_a_manual_handoff_before_the_next_save()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var first = Work("smithing", Steel, 3) with { FromScratch = true };
        var plan = Wait(w, w.Start(new("sequence", Sequence: [Note("Check supplies"), first, Work("smithing", Steel, 5)],
            Sources: SteelSources())));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        var parts = plan.Parts!;
        Assert.Null(parts[0].Ledger);
        var before = w.Track();
        var after = w.CompleteNote(before.NoteId!.Value);
        Assert.Equal(plan.TrackingId, after.TrackingId);
        Assert.Equal(0, after.Saves);
        Assert.Equal(2, after.Sequence!.Position);
        var remaining = w.TrackWithRoute().Remaining!;
        Assert.Equal("run", remaining.Next!.Kind);
        Assert.Contains(remaining.Stretches, s => s.RowId == Steel && s.ActionIcon == TestEnv.Data.Get("ArtisanRecipe", Steel)!.Icon);
        Assert.Equal(parts[1].Hours!.Value, remaining.Ledger.Hours, 8);
        foreach (var id in new[] { Coal, IronOre })
        {
            var a = Assert.Single(parts[1].Ledger!.Materials, m => m.Item.Id == id);
            var b = Assert.Single(parts[2].Ledger!.Materials, m => m.Item.Id == id);
            Assert.Equal(0, a.Start);
            Assert.Equal(40, a.SetAside);
            Assert.Equal(a.Start + a.SetAside!.Value + a.Change, b.Start, 7);
            Assert.Null(b.SetAside);
            Assert.Equal(a, Assert.Single(remaining.Ledger.Materials, m => m.Item.Id == id));
        }
    }

    [GameDataFact]
    public void Planner_ledger_follows_the_current_goal_across_saves_without_restarting_counters()
    {
        using var saves = new SequenceSaves();
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", Sequence: [Have(Coal, 50), Work("astrology", Deedree, 3)],
            Sources: Via(Coal, WorldSources.Row("mining", Coal)));
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Tracking && plan.Reached, plan.OutOfReach);
        Assert.NotNull(plan.TrackingId);
        Assert.Null(w.TrackWithRoute().Remaining);
        saves.Load(1, 94, 50, 1010, 40);
        var handoff = saves.Seen(1, 2);
        Assert.Equal(plan.TrackingId, handoff.TrackingId);
        Assert.Null(handoff.Remaining);
        var start = w.TrackWithRoute();
        Assert.Equal(3, Assert.Single(start.Remaining!.Stretches).Work!.Actions);
        Assert.Equal(start.PlanHours!.Value, start.Remaining.Ledger.Hours, 8);
        saves.Load(2, 94, 50, 1010, 42);
        saves.Seen(2, 2);
        var now = w.TrackWithRoute();
        Assert.Equal(plan.TrackingId, now.TrackingId);
        Assert.Equal(2, now.Production!.Done);
        Assert.Equal(1, Assert.Single(now.Remaining!.Stretches).Work!.Actions);
        Assert.Equal(start.Remaining.Ledger.Hours / 3, now.Remaining.Ledger.Hours, 8);
        Assert.Same(now.Remaining, w.TrackWithRoute().Remaining);
        Assert.Equal(3, Assert.Single(start.Remaining.Stretches).Work!.Actions);
        var json = JsonSerializer.SerializeToElement(now, JsonSerializerOptions.Web);
        Assert.True(json.TryGetProperty("remaining", out _));
        Assert.False(json.TryGetProperty("currentRoute", out _));
        saves.Load(3, 94, 50, 1010, 43);
        Assert.Equal("complete", saves.Seen(3, 2).Status);
        Assert.Null(w.TrackWithRoute().Remaining);
    }
}
