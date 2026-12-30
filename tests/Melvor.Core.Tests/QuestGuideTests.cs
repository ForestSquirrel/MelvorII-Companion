// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Index;
using Melvor.Core.Progress;
using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public class QuestGuideTests
{
    private const string Rocky = "MelvorBase:MQ5";
    private const string Tree = "MelvorBase:MQ7";
    private const string Gloves = "MelvorBase:SulfurProtectionGloves";
    private const string Sulfur = "MelvorBase:Sulfur";

    private static QuestPlanner Planner()
    {
        var skills = new Skills(TestEnv.Data, TestEnv.Index);
        return new(TestEnv.Data, TestEnv.Index, skills, new Locations(TestEnv.Data, TestEnv.Index, skills));
    }

    private static PlayerState Start(bool crafted = false, bool claimed = false)
    {
        var quests = new Dictionary<string, QuestProgress>
        {
            ["MelvorBase:MQ4"] = new(QuestState.Claimed, new Dictionary<string, QuestStepState>(),
                new Dictionary<string, IReadOnlyDictionary<string, QuestStepState>>()),
        };
        if (claimed) quests[Rocky] = quests["MelvorBase:MQ4"];
        if (crafted)
            quests[Rocky] = new(QuestState.InProgress, new Dictionary<string, QuestStepState> { ["0"] = QuestStepState.Active },
                new Dictionary<string, IReadOnlyDictionary<string, QuestStepState>>
                {
                    ["0"] = new Dictionary<string, QuestStepState> { ["0"] = QuestStepState.Complete, ["1"] = QuestStepState.Active },
                });
        return new PlayerState(new PlayerStateParts(new Dictionary<string, double>(),
            new AllStatistics(new Dictionary<string, double>(), new Dictionary<string, Dictionary<string, double>>()),
            new Dictionary<string, int>(), new HashSet<string>(), new Dictionary<string, ConstellationNodes>(),
            new HashSet<string>(), new HashSet<string>(), new Dictionary<string, int>(), [], default, quests, 0), TestEnv.Data);
    }

    private static IEnumerable<GuideNode> Walk(IEnumerable<GuideNode> roots) =>
        roots.SelectMany(n => Walk(n.Children).Prepend(n));

    [GameDataFact]
    public void List_links_to_the_unfinished_quest_and_guide_reads_the_same_save()
    {
        var file = SaveFile.Parse(SaveFile.Decompress(FormatTests.SyntheticSave()));
        using var watcher = new SaveWatcher(file);
        var lk = new Lookups(TestEnv.Data, TestEnv.Index);
        var view = new QuestView(lk, watcher) { Unlocks = new Unlocks(lk, watcher) };
        var list = view.List();
        Assert.Equal("MelvorBase:MQ6", list.Single(q => q.Id == Tree).BlockerTarget?.Id);
        Assert.Equal(Tree, view.Guide(Tree)!.Last().Id);
    }

    [GameDataFact]
    public void Rocky_branches_through_the_chest_and_mining_reuses_the_gloves()
    {
        var guide = Planner().Guide(Tree, Start(), new Dictionary<string, long>())!;
        Assert.Equal([Rocky, "MelvorBase:MQ6", Tree], guide.Select(q => q.Id));
        var tasks = guide[0].Tasks;
        var craft = Walk(tasks[0].Goals).ToList();
        Assert.Contains(craft, n => n.Id == "MelvorBase:Crafting" && n.Target == 18);
        Assert.Contains(craft, n => n.Id == "MelvorBase:HobgolbinCamp");
        Assert.Contains(craft, n => n.Id == "MelvorBase:Hobgolbin" && n.Target == 15);
        Assert.Contains(craft, n => n.Id == "MelvorBase:MagicCow");
        Assert.DoesNotContain(craft, n => n.Id == Rocky);
        var runes = Walk(tasks[1].Goals).ToList();
        Assert.Contains(runes, n => n.Id == "MelvorBase:Runecrafting" && n.Target == 20);
        Assert.Contains(runes, n => n.Id == "MelvorBase:RuneEssence" && n.Target == 25);
        Assert.DoesNotContain(runes, n => n.Id == "MelvorBase:PureEssence");
        Assert.Contains(runes, n => n.Id == Sulfur && n.Target == 125);
        Assert.Contains(runes, n => n.Id == "MelvorBase:Mining" && n.Target == 18);
        Assert.Contains(runes, n => n.Id == Gloves && n.From == tasks[0].Key);
        Assert.DoesNotContain(runes, n => n.Id == "MelvorBase:HobforgeGloves");
        Assert.Contains(Walk(tasks.Last().Goals), n => n.Id == "MelvorBase:Crafting" && n.Target == 25);
    }

    [GameDataFact]
    public void Completed_tasks_are_skipped_and_only_the_missing_runes_are_expanded()
    {
        var stock = new Dictionary<string, long> { ["MelvorBase:VolatileFireRune"] = 20, [Sulfur] = 25 };
        var task = Planner().Guide(Rocky, Start(true), stock)![0].Tasks[0];
        Assert.Equal(2, task.Task);
        Assert.Contains(Walk(task.Goals), n => n.Id == Sulfur && n.Status == "met" && n.Target == 25);
        Assert.DoesNotContain(Walk(task.Goals), n => n.Id == Gloves);
        var remake = Planner().Guide(Rocky, Start(true), new Dictionary<string, long>())![0].Tasks[0];
        Assert.Contains(Walk(remake.Goals), n => n.Id == "MelvorBase:HobforgeGloves");
    }

    [GameDataFact]
    public void Claimed_quests_are_available_as_reference_but_skipped_as_prerequisites()
    {
        var planner = Planner();
        var state = Start(claimed: true);
        var stock = new Dictionary<string, long>();
        var reference = planner.Guide(Rocky, state, stock)!;
        Assert.Contains(Walk(reference.Single().Tasks.SelectMany(t => t.Goals)), n => n.Id == Sulfur);
        Assert.DoesNotContain(planner.Guide(Tree, state, stock)!, q => q.Id == Rocky);
    }

    [GameDataFact]
    public void Shared_bank_stock_is_spent_once_and_owned_gloves_do_not_skip_crafting()
    {
        const string steel = "MelvorBase:SteelBar";
        var stock = new Dictionary<string, long> { [steel] = 100, [Gloves] = 1 };
        var tasks = Planner().Guide(Rocky, Start(), stock)!.Single().Tasks;
        Assert.Contains(Walk(tasks.First().Goals), n => n.Id == "MelvorBase:HobforgeGloves");
        Assert.Contains(Walk(tasks[^2].Goals), n => n.Id == steel && n.Status == "met");
        Assert.Contains(Walk(tasks[^1].Goals), n => n.Id == steel && n.Status == "needed");
    }

    [GameDataFact]
    public void Warnings_identify_the_quest_recipe_or_item_without_parsing_text()
    {
        var reasons = new Dictionary<string, QuestBlock>();
        var planner = Planner();
        planner.Plan(Start(), reasons);
        Assert.Equal("MelvorBase:MQ6", reasons[Tree].Id);
        Assert.Equal(("ArtisanRecipe", Gloves), (reasons[Rocky].Type, reasons[Rocky].Id));
        planner.Plan(Start(true), reasons);
        Assert.Equal("MelvorBase:VolatileFireRune", reasons[Rocky].Id);
    }

    [GameDataFact]
    public void All_registered_guides_fit_the_api_without_cycles()
    {
        var planner = Planner();
        foreach (var quest in planner.Registered())
        {
            var guide = planner.Guide(quest.Id, Start(), new Dictionary<string, long>())!;
            Assert.Equal(quest.Id, guide.Last().Id);
            Assert.NotEmpty(JsonSerializer.Serialize(guide));
        }
        Assert.Null(planner.Guide("MelvorBase:Unknown", Start(), new Dictionary<string, long>()));
    }
}
