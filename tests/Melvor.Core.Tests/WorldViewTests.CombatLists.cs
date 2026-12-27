// SPDX-License-Identifier: MIT
using Melvor.Calc.World;
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public partial class WorldViewTests
{
    private const string ListCow = "MelvorBase:MagicCow", ListHide = "MelvorBase:MagicCowhide";
    private static WorldSequenceGoalDto FightCow(int count, string measure = "kills") =>
        new("kills", Enemy: ListCow, Measure: measure, Count: count);
    private static WorldSequenceGoalDto FindHides(int count) => new("drops", Item: ListHide, Quantity: count);

    [GameDataFact]
    public void Combat_lists_start_every_enemy_and_drop_counter_on_its_own_handoff_save()
    {
        using var saves = new SequenceSaves();
        void Load(int hour, int kills, int damage, int evades, int loot, int studies = 40)
        {
            var stats = FormatTests.CombatStatistics(new Dictionary<string, double> { [ListHide] = loot },
                new Dictionary<string, IReadOnlyDictionary<string, double>>
                {
                    ["MelvorBase:CombatEnemyKilled"] = new Dictionary<string, double> { [ListCow] = kills, ["MelvorBase:Golbin"] = hour * 100 },
                    ["MelvorBase:CombatDamageDealtToEnemy"] = new Dictionary<string, double> { [ListCow] = damage },
                    ["MelvorBase:CombatEvadedEnemy"] = new Dictionary<string, double> { [ListCow] = evades },
                });
            saves.Load(hour, 94, 40, 1000, studies, combatStats: stats);
        }

        Load(1, 13, 5000, 60, 3);
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", FreeInputs: true, Loadout: new("none", "none", true),
            Sequence: [FightCow(2), FightCow(70, "damage"), FindHides(2), Note("Switch gear"), FightCow(2, "evades"),
                Work("astrology", Deedree, 2), FindHides(1)]);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(7, plan.Parts!.Count);
        Assert.Null(plan.Kills);
        Assert.Null(plan.Combat);
        Assert.Null(plan.Quantity);
        Assert.Equal("damage", plan.Parts[1].Combat!.Measure);
        Assert.Equal(2, plan.Parts[2].Quantity);
        Assert.Equal(plan.Parts.Sum(p => p.Hours!.Value), plan.BestHours!.Value, 8);
        Assert.Equal(plan.Parts[0].Hours!.Value, w.Track().PlanHours!.Value, 8);
        Assert.Equal(plan.Next, w.Track().CombatStep);
        Assert.Equal(new WorldCombatProgressDto("kills", 2, 0), saves.Seen(0, 1).Combat);
        Load(2, 14, 5100, 61, 4);
        var first = saves.Seen(1, 1);
        Assert.Equal(1, first.KillsDone);
        Assert.Equal(first.Combat, first.Sequence!.Goals[0].Combat);
        Assert.Equal(0, first.Sequence.Goals[1].Combat!.Done);
        Load(3, 21, 6000, 65, 8);
        var second = saves.Seen(2, 2);
        Assert.Equal(new WorldCombatProgressDto("damage", 70, 0), second.Combat);
        Assert.Equal(2, second.Sequence!.Goals[0].Combat!.Done);
        Load(4, 21, 6031, 68, 8);
        Assert.Equal(31, saves.Seen(3, 2).Sequence!.Goals[1].Combat!.Done);
        Load(5, 23, 6200, 70, 10);
        var drops = saves.Seen(4, 3);
        Assert.Equal(0, drops.DropsDone);
        Assert.Equal(2, drops.Sequence!.Goals[2].TargetDrops);
        Load(6, 25, 6400, 72, 11);
        Assert.Equal(1, saves.Seen(5, 3).Sequence!.Goals[2].DropsDone);
        // Hides have already been spent. A completion uses lifetime combat
        // finds, and extra evades during the pause cannot fund the next goal.
        Load(7, 26, 6500, 73, 12);
        var note = saves.Seen(6, 4);
        Assert.Equal(2, note.Sequence!.Goals[2].DropsDone);
        Load(8, 40, 9500, 90, 15);
        saves.Seen(7, 4);
        var evade = w.CompleteNote(note.NoteId!.Value);
        Assert.Equal(new WorldCombatProgressDto("evades", 2, 0), evade.Combat);
        Load(9, 41, 9700, 91, 16);
        Assert.Equal(1, saves.Seen(8, 5).Sequence!.Goals[4].Combat!.Done);
        Load(10, 42, 9900, 92, 17, 100);
        Assert.Equal(0, saves.Seen(9, 6).Production!.Done);
        Load(11, 42, 9900, 92, 17, 102);
        Assert.Equal(0, saves.Seen(10, 7).DropsDone);
        Load(12, 45, 10400, 93, 18, 102);
        var done = saves.Seen(11, 7);
        Assert.Equal("complete", done.Status);
        Assert.Equal(1, done.Sequence!.Goals[6].DropsDone);
        Assert.All(done.Sequence.Goals.Where(g => g.Combat is not null), g => Assert.Equal(g.Combat!.Target, g.Combat.Done));
    }

    [GameDataFact]
    public void Combat_lists_keep_existing_tracking_for_estimates_and_validate_skipped_fights()
    {
        using var watch = SyntheticPlanner(out _, ListSave(95));
        var (w, _) = Setup(out _, source: watch);
        var req = new WorldPlanRequestDto("sequence", FreeInputs: true, Sequence: [FightCow(5), FindHides(2)],
            BestLoadout: [ListCow], Loadout: new("none", "none", true));
        var first = Wait(w, w.Start(req));
        Assert.True(first.Reached && first.Tracking, first.OutOfReach);
        var before = w.Track();
        var hits = FightCow(3, "hits") with { MinHit = 1 };
        foreach (var estimate in new[] { hits, FightCow(3) with { Style = "MelvorBase:Melee" } })
        {
            var plan = Wait(w, w.Start(req with { Sequence = [Note("Prepare gear"), FindHides(1), estimate] }));
            Assert.True(plan.Reached, plan.OutOfReach);
            Assert.False(plan.Tracking);
            Assert.Contains("Estimate only", plan.Parts![2].Combat!.TrackingNote);
            Assert.Equal(before, w.Track());
        }
        var blocked = Wait(w, w.Start(req with
        {
            Sequence = [Note("Prepare"), Have(Coal, 4), hits, FindHides(1)], Blacklist = [Coal],
        }));
        Assert.False(blocked.Reached || blocked.Tracking);
        Assert.NotNull(blocked.Parts![2].Combat!.TrackingNote);
        Assert.Equal(1, blocked.Parts![3].Quantity);
        var drop = FindHides(2);
        foreach (var invalid in new[] { FightCow(0), FightCow(1, "other"), FightCow(1) with { Enemy = "bogus" },
            FightCow(1, "hits"), FightCow(1) with { MinHit = 10 }, FightCow(1) with { FromScratch = true },
            FightCow(1) with { Rows = [Coal] }, hits with { Stance = "missing" }, hits with { Style = "missing" },
            drop with { Item = "unknown" }, FindHides(0), drop with { Count = 2 }, drop with { Enemy = ListCow },
            drop with { FromScratch = true }, drop with { Hunting = new Dictionary<string, string> { ["bait"] = "on" } },
            Level("mining", 99) with { Style = "MelvorBase:Melee" }, Note("foo") with { Measure = "damage" } })
            Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sequence = [drop, invalid] }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Measure = "kills" }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { SecondFight = new(ListCow, "kills", 1) }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sources = Via(ListHide, Melvor.Calc.Planning.Planner.BuySource) }));
        Assert.Throws<InvalidOperationException>(() => w.Start(req with { Sequence = [FightCow(2), Note("wait")] }));
        Assert.Equal(before, w.Track());
    }

    [GameDataFact]
    public void Combat_lists_use_loot_for_the_next_goal_without_counting_it_as_a_later_drop()
    {
        const string bone = "MelvorBase:Bone", weapon = "MelvorBase:ViciousStabsDagger";
        using var watch = SyntheticPlanner(out _, ListSave(95, new() { [weapon] = 1, [bone] = 20 }, new HashSet<string> { weapon, bone }));
        var (w, _) = Setup(out _, source: watch);
        var drop = new WorldSequenceGoalDto("drops", Item: bone, Quantity: 6);
        var req = new WorldPlanRequestDto("sequence", Loadout: new("none", "none", true), FreeInputs: true,
            Sequence: [drop, Have(bone, 26), drop, FightCow(1)], Sources: Via(bone, WorldSources.Enemy(ListCow)),
            BestLoadout: [ListCow], ProtectLocked: true);
        var plan = Wait(w, w.Start(req));
        Assert.True(plan.Reached && plan.Tracking, plan.OutOfReach);
        Assert.Equal(20, plan.ReservedBank![bone]);
        Assert.Equal(1, plan.ReservedBank![weapon]);
        Assert.Equal(0, plan.Parts![1].Hours);
        Assert.True(plan.Parts[0].Hours > 0 && plan.Parts[2].Hours > 0);
        Assert.Equal(6, w.Track().TargetDrops);
        Assert.Equal(0, w.Track().Sequence!.Goals[2].DropsDone);
        Assert.All(plan.Stretches.Where(s => s.Loot is not null), step =>
        {
            Assert.Contains("Magic Cow", step.Name);
            Assert.DoesNotContain(weapon, step.Loot!.Loadout?.Equipment.Values ?? []);
        });
        Assert.DoesNotContain(weapon, Assert.Single(plan.Stretches, s => s.Fight is not null).Fight!.Loadout!.Equipment.Values);
        var free = Wait(w, w.Start(req with { ProtectLocked = false }));
        Assert.True(free.Reached && free.Tracking, free.OutOfReach);
        Assert.Contains(free.Stretches, s => s.Loot?.Loadout?.Equipment.Values.Contains(weapon) == true);
        Assert.Contains(weapon, Assert.Single(free.Stretches, s => s.Fight is not null).Fight!.Loadout!.Equipment.Values);
    }

    [GameDataFact]
    public void Combat_lists_keep_a_blocked_drop_counter_and_continue_from_observed_finds()
    {
        using var saves = new SequenceSaves();
        void Load(int hour, int loot) => saves.Load(hour, 94, 40, 1000, hour == 1 ? 40 : 42,
            combatStats: FormatTests.CombatStatistics(new Dictionary<string, double> { [ListHide] = loot },
                new Dictionary<string, IReadOnlyDictionary<string, double>>()));

        Load(1, 1);
        var w = saves.View;
        var req = new WorldPlanRequestDto("sequence", Blacklist: [ListHide], FreeInputs: true,
            Sequence: [Work("astrology", Deedree, 2), FindHides(2), Note("Use the hides")]);
        var plan = Wait(w, w.Start(req));
        Assert.False(plan.Reached);
        Assert.True(plan.Tracking);
        Assert.Contains("excluded", plan.Parts![1].OutOfReach);
        Load(2, 6);
        var waiting = saves.Seen(1, 2);
        Assert.Null(waiting.PlanHours);
        Assert.Equal(0, waiting.DropsDone);
        Load(3, 7);
        var one = saves.Seen(2, 2);
        Assert.Null(one.PlanHours);
        Assert.Equal(1, one.Sequence!.Goals[1].DropsDone);
        Load(4, 8);
        var note = saves.Seen(3, 3);
        Assert.Equal(2, note.Sequence!.Goals[1].DropsDone);
        Assert.Equal("complete", w.CompleteNote(note.NoteId!.Value).Status);
    }
}
