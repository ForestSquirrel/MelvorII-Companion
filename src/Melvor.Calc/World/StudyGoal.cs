// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Collections.Immutable;
using Melvor.Calc.Planning;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>Knowledge is cumulative. Unlocking a node spends a point, never this balance.</summary>
public sealed record StudyKnowledge(double From, double To);

/// <summary>Study routes can include training, point spending and a wait for a particular observation.</summary>
public sealed record StudyForecast(WorldRun Run, ObservationWait? Wait = null);

public abstract record StudyGoal : WorldGoal
{
    protected const string Skill = "astrology";
    protected const string Entity = Astrology.Entity;

    public abstract string? Blocked(WorldSnapshot w);
    public abstract StudyForecast Forecast(WorldSnapshot start, LuckLevel luck, CancellationToken cancel = default);
}

/// <summary>Advance a study to the next level, knowledge threshold or requested whole study count.</summary>
internal sealed class StudyRoute(GameData data, WorldSnapshot start, StudyGoal goal, CancellationToken cancel)
{
    private const string Entity = Astrology.Entity;
    private readonly List<WorldStretch> _stretches = [];
    private readonly List<TimedEvent> _events = [];
    private readonly MasteryGuild _guild = new(data);
    private readonly WorldSnapshot _start = start;
    public WorldSnapshot World { get; private set; } = start;
    public double Hours { get; private set; }

    public WorldRun Finish(string? blocked = null)
    {
        _events.Add(new(Hours, blocked is null ? new GoalReached(goal.Name) : new Stuck(blocked), ImmutableHashSet<WorldInput>.Empty));
        return new(_start, World, _stretches, _events, blocked is null, Hours);
    }

    public void Unlock(string star, ConstellationNodes changed, string id, string label)
    {
        World = World with { Astrology = World.Astrology.SetItem(star, changed) };
        _events.Add(new(Hours, new ActionTaken($"astrology:{id}", label, 0), ImmutableHashSet.Create(WorldInput.Astrology, WorldInput.Guild)));
    }

    // A level or an unlock may finish another Guild task and change the next study's rates.
    public void RefreshGuild()
    {
        if (_guild.AnalyzeSkill(Entity, World.GuildTasks, World.State(data)) is { } earned)
            World = World with { Guild = World.Guild.SetItem(Entity, GuildRank.From(MasteryGuild.Standing(earned))) };
    }

    public int Study(AstrologyResult r, double target = double.PositiveInfinity, int limit = int.MaxValue,
        double? observationChance = null, ToolUse? potion = null, double? timerRate = null)
    {
        var saved = World.Astrology.GetValueOrDefault(r.ConstellationId) ?? new([], []);
        double xp = World.Xp.GetValueOrDefault(Entity).Value;
        int level = ExperienceTable.SkillLevel(xp);
        double levelXp = level < ExperienceTable.SkillCap ? ExperienceTable.XpForLevel(level + 1) : double.PositiveInfinity;
        double gain = r.KnowledgePerStudy, per = r.XpPerStudy;
        double knowledge = saved.Knowledge;
        if (!(target > knowledge) || !(gain > 0) || !(per > 0) ||
            !double.IsFinite(target) && !double.IsFinite(levelXp) && limit == int.MaxValue) return 0;

        // Both increments are added as doubles in the game. Multiplying
        // by the study count can cross an integer one study too early.
        int actions = 0;
        while (knowledge < target && xp < levelXp && actions < limit)
        {
            if ((actions & 4095) == 0) cancel.ThrowIfCancellationRequested();
            if (knowledge + gain <= knowledge || xp + per <= xp) return 0;
            xp += per;
            knowledge += gain;
            actions++;
        }
        double rate = timerRate ?? r.StudiesPerHour;
        double duration = actions / rate;
        if (actions == 0 || !double.IsFinite(duration) || duration >= (DateTime.MaxValue - World.Time).TotalHours) return 0;
        int after = ExperienceTable.SkillLevel(xp);
        var gives = r.Items.Where(i => i.PerHour > 0).GroupBy(i => i.ItemId)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.PerHour) * (rate / r.StudiesPerHour), StringComparer.Ordinal);
        // The study that crosses a level grants its XP before the event rolls.
        // Only that last roll uses the increased item quantity in this batch.
        if (after > level)
            foreach (var e in r.Stats!.Events)
                if (e.RequirementsMet == true && data.Get("AstrologyItemEvent", e.Id) is { } itemEvent &&
                    ActionCtx.Str(itemEvent.Json, "Item") is { } item && gives.ContainsKey(item))
                    gives[item] += (after - level) * ActionCtx.Num(itemEvent.Json, "LevelScalingQuantity") / 2
                        * e.Chance * (1 + r.Stats.ItemDoubling) / duration;
        var costs = potion is null ? Upgrades.NoCost : new Dictionary<string, double> { [potion.ItemId] = rate };
        string name = $"Study {r.Name}";
        if (potion is not null) name += $" with {data.Get("Item", potion.ItemId)?.DisplayName ?? Skills.Name(potion.ItemId)}";
        var row = new PlanRow(r.ConstellationId, name, true, r.LevelRequired, per * rate, rate, gives, costs, potion?.ItemId);
        (World, _) = EventLoop.Advance(World, _start, Hours + duration, row, duration, actions, goal, 0,
            Entity, static _ => false, _stretches, "astrology", true, Hours);
        Hours += duration;
        World = World with
        {
            Xp = World.Xp.SetItem(Entity, new Flow(xp, row.XpPerHour)),
            Astrology = World.Astrology.SetItem(row.RowId, saved with { Knowledge = knowledge }),
        };
        _stretches[^1] = _stretches[^1] with
        {
            Knowledge = new(saved.Knowledge, knowledge), FromLevel = level, ToLevel = after, ObservationChance = observationChance,
        };
        if (after > level)
            _events.Add(new(Hours, new LevelUp(Entity, after, []), ImmutableHashSet.Create(WorldInput.Levels, WorldInput.Xp)));
        if (potion is not null)
        {
            var belt = World.Toolbelts[Entity];
            int left = belt[potion.SlotId].Quantity - actions;
            belt = left > 0 ? belt.SetItem(potion.SlotId, new ToolSlot(potion.ItemId, left)) : belt.Remove(potion.SlotId);
            World = World with { Toolbelts = World.Toolbelts.SetItem(Entity, belt) };
            if (left <= 0) _events.Add(new(Hours, new InputRunsOut(potion.ItemId), ImmutableHashSet.Create(WorldInput.Toolbelts)));
        }
        return actions;
    }
}
