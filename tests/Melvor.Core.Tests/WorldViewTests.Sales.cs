// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Core.Saves;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string CoreDrop = "MelvorBase:BlackstoneGolemCore";
    private const int CorePrice = 4372;
    private static WorldSequenceGoalDto Sell(int quantity, string id = CoreDrop) => new("sell", Item: id, Quantity: quantity);
    private static WorldPlanRequestDto Sales(params WorldSequenceGoalDto[] steps) => new("sequence", Sequence: steps, ProtectLocked: true);

    private static byte[] SaleSave(int cores, int sold = 0, bool locked = false, long gp = 0, Guid? character = null, DateTime? time = null) =>
        FormatTests.SyntheticSave(version: 34, character: character, timestamp: time,
            wallet: new Dictionary<string, long> { [UnitCosts.Gold] = gp },
            bankItems: cores > 0 ? new Dictionary<string, int> { [CoreDrop] = cores } : null,
            locked: locked ? new HashSet<string> { CoreDrop } : null,
            sold: new Dictionary<string, double> { [CoreDrop] = sold },
            extra: CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
                .ToDictionary(s => s, _ => ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(10)))));

    private static WorldSnapshot SaleStart(byte[] save) =>
        WorldSnapshot.FromSave(SaveFile.Parse(SaveFile.Decompress(save)), TestEnv.Data);

    [GameDataFact]
    public void Sale_debits_whole_bank_copies_and_credits_the_wallet_and_both_statistics_once()
    {
        var world = SaleStart(SaleSave(201, 60, gp: 20))
            .ReserveStock(true, new Dictionary<string, long> { [CoreDrop] = 1 });
        world = world with { Bank = world.Bank.SetItem(CoreDrop, new(200.9, 2)) };
        var order = BankSale.Plan(TestEnv.Data, world, CoreDrop, 200);
        Assert.Equal(CorePrice, order.UnitGp);
        Assert.Equal(200, order.Available);
        var end = Assert.IsType<WorldSnapshot>(order.End);
        Assert.Equal(874420, end.Currencies[UnitCosts.Gold].Value);
        Assert.Equal(874400, end.Statistics["MelvorBase:BankCurrencyFromSale|MelvorBase:GoldPieces"]);
        Assert.Equal(260, BankSale.Sold(end, CoreDrop));
        Assert.Equal(1.9, end.OwnedStock(CoreDrop), 10);
        Assert.Equal(2, end.Bank[CoreDrop].Rate);
        Assert.Equal(1, end.ReservedBank[CoreDrop]);
        Assert.Equal(world.Time, end.Time);
        Assert.Equal(60, BankSale.Sold(world, CoreDrop));
        Assert.Equal(20, world.Currencies[UnitCosts.Gold].Value);
        Assert.Null(BankSale.Plan(TestEnv.Data, world, CoreDrop, 201).End);
        Assert.Null(BankSale.Plan(TestEnv.Data, end, CoreDrop, 1).End);
    }

    [GameDataFact]
    public void Bank_sales_exclude_worn_and_toolbelt_charges_even_when_counted_as_supplies()
    {
        var data = TestEnv.Data;
        string ammo = data.OfType("Item").First(i => WorldSims.WornConsumable(data, i.Id) && WorldGold.SellGp(data, i.Id) > 0).Id;
        string tool = data.OfType("Item").First(i => WorldSims.ToolbeltConsumable(data, i.Id) && WorldGold.SellGp(data, i.Id) > 0).Id;
        var start = SaleStart(SaleSave(0));
        var w = start with
        {
            Worn = start.Worn.Add("worn", new(ammo, 100, false)),
            Toolbelts = start.Toolbelts.Add("skill", WorldSnapshot.Empty<ToolSlot>().Add("slot", new(tool, 200))),
            Bank = start.Bank.SetItem(ammo, 102).SetItem(tool, 202),
        };
        foreach (string id in new[] { ammo, tool })
        {
            var bankOnly = w with { Bank = w.Bank.SetItem(id, 2) };
            Assert.Equal(2, BankSale.Plan(data, bankOnly, id, 2).Available);
            var sale = BankSale.Plan(data, w, id, 3, includesEquipped: true);
            Assert.Equal(2, sale.Available);
            Assert.Null(sale.End);
            Assert.NotNull(BankSale.Plan(data, w, id, 2, includesEquipped: true).End);
            Assert.Null(BankSale.Plan(data, w, id, 2, keep: 1, includesEquipped: true).End);
        }
    }

    [GameDataFact]
    public void Sales_remember_locks_on_empty_stacks_and_cannot_bypass_them_with_the_crafting_switch()
    {
        var empty = SaleStart(SaleSave(0, locked: true));
        Assert.DoesNotContain(CoreDrop, empty.LockedBank.Keys);
        Assert.Contains(CoreDrop, empty.EmptyBankLocks);
        Assert.NotEqual(empty.Hash, (empty with { EmptyBankLocks = empty.EmptyBankLocks.Remove(CoreDrop) }).Hash);
        var refilled = empty with { Bank = empty.Bank.SetItem(CoreDrop, 20) };
        Assert.True(BankSale.Plan(TestEnv.Data, refilled, CoreDrop, 2).Locked);
        using var watch = SyntheticPlanner(out _, SaleSave(6, locked: true));
        var (w, _) = Setup(out _, source: watch);
        foreach (bool protect in new[] { true, false })
        {
            var r = Wait(w, w.Start(Sales(Sell(1)) with { ProtectLocked = protect, FreeInputs = true }));
            Assert.False(r.Tracking || r.Reached);
            Assert.Contains("locked in the bank", r.OutOfReach);
            Assert.True(Assert.Single(r.Parts!).Production!.Sale!.Locked);
            Assert.Null(r.Gold);
        }
    }

    [GameDataFact]
    public void Sale_funds_a_later_shop_order_and_cannot_spend_kept_copies_or_pay_an_earlier_bill()
    {
        using var watch = SyntheticPlanner(out _, SaleSave(3));
        var (w, _) = Setup(out _, source: watch);
        var water = new WorldSequenceGoalDto("item", Item: WaterBucket, Quantity: 1748, Sources: WaterShop);
        var order = Sales(Sell(2), water) with { Keep = new Dictionary<string, long> { [CoreDrop] = 1 }, MergeShared = true };
        var r = Wait(w, w.Start(order));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal(0, r.BestHours);
        Assert.Equal("manual", r.Next!.Kind);
        Assert.StartsWith("Sell 2", r.Next.What);
        Assert.Equal(2, r.Parts![0].Production!.Sale!.Available);
        Assert.Equal(0, r.Parts[0].Production!.Done);
        Assert.Equal(8744, r.Parts[0].Gold!.Earned);
        var revenue = Assert.Single(r.Parts[0].Ledger!.Materials, m => m.Item.Id == UnitCosts.Gold);
        Assert.Equal(8744, revenue.Change);
        Assert.Equal(8744, revenue.Made);
        Assert.Equal(4, revenue.Change + Assert.Single(r.Parts[1].Ledger!.Materials, m => m.Item.Id == UnitCosts.Gold).Change);
        Assert.Equal(8744, r.Parts[1].Gold!.Start);
        Assert.Equal(8740, r.Gold!.Spent);
        Assert.Equal(4, r.Gold.End);
        Assert.False(r.Merge!.Applied);
        Assert.Contains("first sale", r.Merge.Reason);
        var tracking = w.Track();
        Assert.Equal("ready to sell", tracking.Status);
        Assert.Equal(r.Parts[0].Gold, tracking.Gold);
        Assert.Equal(r.Next.What, tracking.Next);
        var reversal = Wait(w, w.Start(order with { Sequence = [water, Sell(2)] }));
        Assert.False(reversal.Reached);
        Assert.Contains("earlier goal", reversal.Parts![1].OutOfReach);
        Assert.NotNull(reversal.Parts[1].Production!.Sale);
        var tooMany = Wait(w, w.Start(order with { Sequence = [Sell(3), water] }));
        Assert.False(tooMany.Reached || tooMany.Tracking);
        Assert.Contains("Only 2", tooMany.OutOfReach);
        Assert.Null(tooMany.Gold);
        Assert.Equal(tracking, w.Track());
    }

    [GameDataFact]
    public void Following_uses_sold_counters_handles_batches_and_reprices_the_remainder_on_each_save()
    {
        var path = Path.GetTempFileName();
        var character = Guid.NewGuid();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int cores, int sold, int gp, bool locked)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            File.WriteAllBytes(path, SaleSave(cores, sold, locked, gp, character, time));
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 10, 50, 0, false);
            var (w, _) = Setup(out _, source: watch);
            var water = new WorldSequenceGoalDto("item", Item: WaterBucket, Quantity: 10, Sources: WaterShop);
            var order = Sales(Sell(2), Sell(3), Note("Check the wallet"), water);
            var r = Wait(w, w.Start(order));
            Assert.True(r.Reached && r.Tracking, r.OutOfReach);
            Assert.Equal(5 * CorePrice - 50, r.Gold!.End);
            Assert.Equal(0, w.Track().Production!.Done);
            WorldTrackDto Next(int minute, int cores, int sold, int gp, bool locked = false)
            {
                Load(minute, cores, sold, gp, locked);
                Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == minute, TimeSpan.FromSeconds(15)));
                return w.Track();
            }
            // Spending items and earning GP elsewhere must not count.
            var changed = Next(1, 8, 50, 2 * CorePrice);
            Assert.Equal(0, changed.Production!.Done);
            Assert.Equal(1, changed.Sequence!.Position);
            var partial = Next(2, 7, 51, 100);
            Assert.Equal(1, partial.Production!.Done);
            Assert.Equal(CorePrice, partial.Gold!.Earned);
            Assert.Equal(100, partial.Gold.Start);
            Assert.StartsWith("Sell 1", partial.Next);
            var remaining = w.TrackWithRoute().Remaining!;
            var action = Assert.Single(remaining.Stretches);
            Assert.Equal(partial.Next, action.Name);
            Assert.Equal(1, Assert.Single(action.Work!.Inputs!).Quantity);
            Assert.Equal(CorePrice, Assert.Single(action.Work.Outputs!).Quantity);
            Assert.Equal(-1, Assert.Single(remaining.Ledger.Materials, m => m.Item.Id == CoreDrop).Change);
            Assert.Equal(100, Assert.Single(remaining.Ledger.Materials, m => m.Item.Id == UnitCosts.Gold).Start);
            var locked = Next(3, 7, 51, 120, locked: true);
            Assert.Equal("waiting for sale", locked.Status);
            Assert.Null(locked.Next);
            Assert.Null(locked.Gold);
            Assert.Null(w.TrackWithRoute().Remaining);
            Assert.Contains("locked", locked.Why);
            var batch = Next(4, 4, 54, 1000);
            Assert.Equal(2, batch.Sequence!.Position);
            Assert.Equal(2, batch.Sequence.Goals[0].Production!.Done);
            Assert.Equal(2, batch.Production!.Done);
            Assert.Equal(3, batch.Production.Target);
            Assert.Equal(CorePrice, batch.Gold!.Earned);
            var line = Next(5, 3, 55, 66);
            Assert.Equal(3, line.Sequence!.Position);
            Assert.Equal(3, line.Sequence.Goals[1].Production!.Done);
            var purchase = w.CompleteNote(line.NoteId!.Value);
            Assert.Equal(4, purchase.Sequence!.Position);
            Assert.Equal(66, purchase.Gold!.Start);
            Assert.Equal(16, purchase.Gold.End);
            Assert.Equal(0, purchase.Gold.Earned);
        }
        finally { File.Delete(path); }
    }

    [GameDataFact]
    public void A_sale_can_follow_a_shop_or_a_checklist_and_repeated_runs_get_fresh_counters()
    {
        using var watch = SyntheticPlanner(out _, SaleSave(2, sold: 200, gp: 50));
        var (w, _) = Setup(out _, source: watch);
        var order = new WorldSequenceGoalDto("item", Item: WaterBucket, Quantity: 10, Sources: WaterShop);
        var shopping = Wait(w, w.Start(Sales(order, Sell(10, WaterBucket))));
        Assert.True(shopping.Reached, shopping.OutOfReach);
        Assert.Equal(0, shopping.Parts![1].Gold!.Start);
        Assert.Equal(10, shopping.Parts[1].Production!.Sale!.Available);
        var req = Sales(Note("Check stock"), Sell(2));
        for (int i = 0; i < 2; i++)
        {
            var list = Wait(w, w.Start(req));
            Assert.True(list.Reached && list.Tracking, list.OutOfReach);
            var sale = w.CompleteNote(w.Track().NoteId!.Value);
            Assert.Equal("ready to sell", sale.Status);
            Assert.Equal(0, sale.Production!.Done);
            Assert.Equal(2, sale.Sequence!.Position);
        }
        var prior = w.Track();
        foreach (var bad in new[] { Sell(0), Sell(2, "bad"), Sell(2) with { FromScratch = true }, Sell(2) with { Sources = WaterShop } })
            Assert.Throws<InvalidOperationException>(() => w.Start(Sales(bad)));
        var excluded = Wait(w, w.Start(Sales(Sell(2)) with { Blacklist = [CoreDrop] }));
        Assert.False(excluded.Reached || excluded.Tracking);
        Assert.Contains("excluded", excluded.OutOfReach);
        Assert.Equal(prior, w.Track());
    }

    [GameDataFact]
    public void Instant_recipes_leave_enough_stock_for_repeated_sales_and_later_inventory_goals()
    {
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [Regular] = 15, [Scorched] = 2 }));
        var (w, _) = Setup(out _, source: watch);
        var order = Sales(Have(Dust, 10), Sell(8, Regular), Sell(4, Regular), Have(Regular, 3));
        var r = Wait(w, w.Start(order));
        Assert.True(r.Reached && r.Tracking, r.OutOfReach);
        Assert.Equal("open:" + Scorched, r.Stretches[0].RowId);
        Assert.Equal(15, r.Parts![1].Production!.Sale!.Available);
        Assert.Equal(7, r.Parts[2].Production!.Sale!.Available);
        Assert.Equal(3, r.Parts[3].Production!.Done);
        Assert.Equal(0, r.Parts[3].Hours);
    }

    [GameDataFact]
    public void Selling_while_collecting_counts_each_new_find_and_each_sale_once()
    {
        var path = Path.GetTempFileName();
        var character = Guid.NewGuid();
        using var watch = new SaveWatcher(() => path);
        void Load(int minute, int ores, int found, int sold)
        {
            var time = DateTime.UnixEpoch.AddYears(55).AddMinutes(minute);
            var contents = FormatTests.SyntheticSave(version: 34, character: character, timestamp: time,
                bankItems: new Dictionary<string, int> { [IronOre] = ores },
                found: new Dictionary<string, double> { [IronOre] = found },
                sold: new Dictionary<string, double> { [IronOre] = sold },
                extra: CalcView.SkillKeys.Concat(WorldCombat.Skills).Select(s => s.Entity).Distinct()
                    .ToDictionary(s => s, _ => ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(50)))));
            File.WriteAllBytes(path, contents);
            File.SetLastWriteTimeUtc(path, time);
            watch.Poll();
            Assert.Null(watch.Error);
        }
        try
        {
            Load(0, 0, 300, 100);
            var (w, _) = Setup(out _, source: watch);
            var request = Sales(new("item", Item: IronOre, Quantity: 10, FromScratch: true), Sell(10, IronOre));
            var plan = Wait(w, w.Start(request));
            Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
            Assert.Equal(0, w.Track().Production!.Done);
            Load(1, 3, 310, 107);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 1, TimeSpan.FromSeconds(15)));
            var left = w.Track();
            Assert.Equal(2, left.Sequence!.Position);
            Assert.Equal(10, left.Sequence.Goals[0].Production!.Done);
            Assert.Equal(7, left.Production!.Done);
            Assert.StartsWith("Sell 3", left.Next);
            Load(2, 0, 310, 110);
            Assert.True(SpinWait.SpinUntil(() => w.Track().Saves == 2, TimeSpan.FromSeconds(15)));
            var final = w.Track();
            Assert.Equal("complete", final.Status);
            Assert.Equal(10, final.Production!.Done);
            Assert.Null(final.Next);
            Assert.Null(final.Gold);
        }
        finally { File.Delete(path); }
    }
}
