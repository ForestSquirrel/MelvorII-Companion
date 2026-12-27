// SPDX-License-Identifier: MIT
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public partial class SkillGuildTests
{
    private const string Plot = "MelvorBase:Allotment1", Potato = "MelvorBase:Potato";
    private const string Oak = "MelvorBase:OakTree", OakLog = "MelvorBase:OakLog";
    private const string Farmer = "MelvorBase:ApprenticeFarmer";
    private const string PotatoStat = Farming.Entity + "ItemGained|" + Potato;

    private static WorldSnapshot ReadyFarm(int potatoes, string recipe = Potato, string item = Potato, int quantity = 50)
    {
        var plot = new FarmingPlotSave(Plot, FarmingPlotSave.Grown, recipe, 0, 0)
            { Product = item, ProductQuantity = quantity, Selected = recipe };
        var w = Start with
        {
            Plots = Start.Plots.Add(Plot, plot),
            Xp = Start.Xp.SetItem(Farming.Entity, new(ExperienceTable.XpForLevel(92))),
            Statistics = Start.Statistics.Add(PotatoStat, potatoes),
        };
        return InGuild(Farming.Entity, w);
    }

    private static IFarmRates CropRates(GuildProgress progress, bool training)
    {
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var rates = new WorldFarmRates(lk, new CalcView(lk, null), progress);
        return training ? rates.ForTraining() : rates;
    }

    [GameDataFact]
    public void The_item_rank_applies_to_harvest_XP_but_cannot_change_the_grown_stack()
    {
        var progress = Catalogue().Progress();
        foreach (bool training in new[] { false, true })
        {
            var rates = CropRates(progress, training);
            var w = ReadyFarm(999);
            w = InGuild(Farming.Entity, w with
            {
                GuildTasks = w.GuildTasks.Add("MelvorBase:FarmingTask88", new(1, true, false)),
            });
            Assert.Equal(20, w.Guild[Farming.Entity].Points.Min);
            var normal = rates.Cycle(w, Plot, Potato, null)!;
            var lane = new FarmLane(Plot, rates);
            var view = new LaneView(w, 0, w.Time, true) { GuildProgress = progress };
            var harvest = Assert.IsType<PlotHarvested>(lane.Next(view)!.Value.Event);
            Assert.Equal(50 * (1 + normal.Doubling), harvest.Quantity);
            var outcome = lane.Fire(harvest, view);
            var after = outcome.World;
            Assert.Equal(999 + harvest.Quantity, after.Statistics[PotatoStat], 8);
            Assert.Equal(harvest.Quantity, after.Stock(Potato));
            Assert.Equal(21, after.Guild[Farming.Entity].Points.Min);
            Assert.Equal(Farmer, after.Guild[Farming.Entity].RankMin);
            var promoted = rates.Cycle(after, Plot, Potato, null)!;
            Assert.True(promoted.XpPerHarvest > normal.XpPerHarvest);
            Assert.Equal(promoted.XpPerHarvest, after.Xp[Farming.Entity].Value - w.Xp[Farming.Entity].Value, 7);
            Assert.Contains(WorldInput.Statistics, outcome.Touched);
            Assert.Contains(WorldInput.Guild, outcome.Touched);
            CheckStanding(Farming.Entity, after);
            Assert.Equal(999, w.Statistics[PotatoStat]);
            Assert.Equal(normal, rates.Cycle(w, Plot, Potato, null));
        }
    }

    [GameDataFact]
    public void A_harvest_rank_waits_for_the_recipe_event_and_the_next_tier_gets_one_harvest()
    {
        const string first = "MelvorBase:FarmingTask88", next = "MelvorBase:FarmingTask89";
        var progress = Catalogue().Progress();
        var w = ReadyFarm(1000, Oak, OakLog, 250);
        Assert.Equal(20, w.Guild[Farming.Entity].Points.Min);
        var rates = CropRates(progress, true);
        var lane = new FarmLane(Plot, rates);
        var normal = rates.Cycle(w, Plot, Oak, null)!;
        var view = new LaneView(w, 0, w.Time, true) { GuildProgress = progress };
        Assert.Null(lane.Next(view with { Online = false }));
        var harvest = Assert.IsType<PlotHarvested>(lane.Next(view)!.Value.Event);
        var outcome = lane.Fire(harvest, view);
        var after = outcome.World;
        Assert.Equal(1, after.GuildTasks[first].Progress);
        Assert.Equal(1, after.GuildTasks[next].Progress);
        Assert.True(after.GuildTasks[first].GoalComplete);
        Assert.False(after.GuildTasks[next].GoalComplete);
        Assert.Equal(Farmer, after.Guild[Farming.Entity].RankMin);
        Assert.Equal(normal.XpPerHarvest, after.Xp[Farming.Entity].Value - w.Xp[Farming.Entity].Value, 7);
        Assert.True(rates.Cycle(after, Plot, Oak, null)!.XpPerHarvest > normal.XpPerHarvest);
        Assert.Contains(WorldInput.GuildTasks, outcome.Touched);
        CheckStanding(Farming.Entity, after);
    }

    [GameDataFact]
    public void Farming_tasks_agree_with_the_save_reader_at_every_threshold()
    {
        const string skill = Farming.Entity;
        var catalogue = Catalogue();
        var progress = catalogue.Progress();
        var rules = new MasteryGuild(TestEnv.Data).AnalyzeSkill(skill, Start.GuildTasks, Start.State(TestEnv.Data))!.Tasks
            .Select(t => catalogue.Resolve(Start, new("skilltask", TaskId: t.TaskId)).Work!).ToList();
        var w = InGuild(skill, Start);
        foreach (var task in rules.Where(t => t.Measure == GuildMeasure.Level).OrderBy(t => t.Max))
        {
            var next = w with { Xp = w.Xp.SetItem(skill, new(ExperienceTable.XpForLevel((int)task.Max))) };
            w = progress.FarmLevel(w, next, skill);
            CheckStanding(skill, w);
        }
        Assert.Equal(6, w.Guild[skill].TasksDone);
        foreach (var task in rules.Where(t => t.Measure == GuildMeasure.ItemGained).OrderBy(t => t.Max))
        {
            double remaining = task.Left(w);
            w = progress.FarmProduct(w, skill, task.Subject, remaining);
            Assert.Equal(task.Max, w.Statistics[task.Statistic!]);
            CheckStanding(skill, w);
        }
        Assert.Equal(6 + 68, w.Guild[skill].TasksDone);
        foreach (var task in rules.Where(t => t.Measure == GuildMeasure.Harvest).OrderBy(t => t.Max))
        {
            w = w with { GuildTasks = w.GuildTasks.SetItem(task.Id, new(task.Max - 1, false, false)) };
            w = progress.Harvest(w, skill, task.Subject!);
            Assert.True(w.GuildTasks[task.Id].GoalComplete);
            CheckStanding(skill, w);
        }
        Assert.Equal(6 + 68 + 47, w.Guild[skill].TasksDone);
        Assert.Equal(1, Assert.Single(rules, t => t.Measure == GuildMeasure.Pet).Left(w));
    }

    [GameDataFact]
    public void A_blocked_mill_earns_nothing_and_a_paid_batch_can_finish_a_level_task_once()
    {
        const string wheat = "MelvorBase:Wheat", grain = "MelvorBase:BasicGrain";
        var progress = Catalogue().Progress();
        var lane = new GrainMillLane(CropRates(progress, true));
        var w = InGuild(Farming.Entity, Start with
        {
            GrainMill = new(grain, Epoch, System.Collections.Immutable.ImmutableSortedDictionary<string, long>.Empty),
            Xp = Start.Xp.SetItem(Farming.Entity, new(ExperienceTable.XpForLevel(92) - 1)),
        });
        var view = new LaneView(w, 0, Epoch, false) { GuildProgress = progress };
        var blocked = lane.Complete(view, out var missing);
        Assert.Null(missing);
        Assert.Same(w.Guild, blocked.World.Guild);
        Assert.Same(w.Xp, blocked.World.Xp);
        var loaded = w with { GrainMill = w.GrainMill! with { Storage = w.GrainMill.Storage.Add(wheat, 20) } };
        var first = lane.Complete(view with { World = loaded }, out var paid);
        Assert.NotNull(paid);
        Assert.Contains(WorldInput.Guild, first.Touched);
        Assert.Equal(w.Guild[Farming.Entity].TasksDone + 1, first.World.Guild[Farming.Entity].TasksDone);
        CheckStanding(Farming.Entity, first.World);
        var second = lane.Complete(view with { World = first.World, Hours = paid.IntervalTicks / 216000d }, out _);
        Assert.Null(second.World.GrainMill!.Due);
        Assert.Same(first.World.Guild, second.World.Guild);
        CheckStanding(Farming.Entity, second.World);
    }

    private sealed class AutomatedTree : IFarmRates
    {
        public string Skill => Farming.Entity;

        public FarmCycle Cycle(WorldSnapshot world, string plot, string recipe, string? compost)
        {
            var cost = new Dictionary<string, double> { ["sapling"] = 1 };
            if (compost is not null) cost[compost] = 1;
            return new(Oak, 1, 2, 0, 0, 0, OakLog, 3, 1, 30, cost,
                new Dictionary<string, double> { ["wine"] = 1 }, true, false);
        }
    }

    [GameDataFact]
    public void An_automatic_tree_harvest_counts_once_after_compost_and_replant_even_offline()
    {
        var progress = Catalogue().Progress();
        var lane = new FarmLane(Plot, new AutomatedTree()) { SavedActions = true };
        var w = ReadyFarm(1000, Oak, OakLog);
        w = w with
        {
            Bank = w.Bank.Add("sapling", new(1)).Add("wine", new(3)).Add("compost", new(1)),
            Plots = w.Plots.SetItem(Plot, w.Plots[Plot] with
            {
                AutoHarvest = true, AutoCompost = true, AutoPlant = true, SelectedCompost = "compost",
                State = FarmingPlotSave.Growing, Due = Epoch, Product = null, ProductQuantity = 0,
            }),
        };
        var view = new LaneView(w, 0, Epoch, false) { GuildProgress = progress };
        var grown = lane.Fire(Assert.IsType<PlotGrown>(lane.Next(view)!.Value.Event), view);
        var harvest = Assert.IsType<PlotHarvested>(grown.Automatic);
        Assert.True(harvest.Auto);
        var picked = lane.Fire(harvest, view with { World = grown.World });
        Assert.Equal(6, picked.World.Stock(OakLog));
        Assert.Same(w.Guild, picked.World.Guild);
        var composted = lane.Fire(Assert.IsType<PlotComposted>(picked.Automatic), view with { World = picked.World });
        Assert.Same(w.GuildTasks, composted.World.GuildTasks);
        var planted = lane.Fire(Assert.IsType<PlotPlanted>(composted.Automatic), view with { World = composted.World });
        Assert.Equal(FarmingPlotSave.Growing, planted.World.Plots[Plot].State);
        Assert.Equal(0, planted.World.Stock("wine"));
        Assert.Equal(1, planted.World.GuildTasks["MelvorBase:FarmingTask89"].Progress);
        Assert.Equal(Farmer, planted.World.Guild[Farming.Entity].RankMin);
        Assert.Null(planted.Automatic);
        CheckStanding(Farming.Entity, planted.World);
    }
}
