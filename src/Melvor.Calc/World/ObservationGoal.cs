// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Progress;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A Guild task credits one occurrence of the specified event, regardless of item yield.</summary>
public sealed record ObservationGoal : StudyGoal
{
    public const string Statistic = "MelvorBase:AstrologyTimesEventObserved";
    private readonly GameData _data;
    private readonly GameObject[] _stars;
    private readonly IReadOnlyList<string> _global;

    private ObservationGoal(GameData data, GuildWork work, GameObject[] stars, IReadOnlyList<string> global)
    {
        _data = data;
        Work = work;
        _stars = stars;
        _global = global;
    }

    public string? Constellation => _stars.Length == 1 ? _stars[0].DisplayName ?? Skills.Name(_stars[0].Id) : null;

    public static ObservationGoal? Create(GameData data, string task, string id, double target)
    {
        if (target <= 0 || !double.IsInteger(target) || target > int.MaxValue ||
            (data.Get("AstrologyItemEvent", id) ?? data.Get("AstrologyObservationEvent", id)) is null) return null;
        var global = Astrology.GlobalEvents(data);
        var stars = new List<GameObject>();
        foreach (var star in data.OfType("AstrologyConstellation"))
        {
            // The binomial model requires at most one roll for this target per study.
            int rolls = Astrology.EventIds(star, global).Count(root =>
                Astrology.Outcomes(data, root, null).Any(x => x.Event.Id == id));
            if (rolls > 1) return null;
            if (rolls == 1) stars.Add(star);
        }
        if (stars.Count == 0) return null;
        return new ObservationGoal(data, new GuildWork(task, Skill, GuildMeasure.AstrologyEvent, target)
        {
            Subject = id, Statistic = Statistic + WorldSnapshot.StatisticKeySeparator + id,
        }, [.. stars], global);
    }

    private static bool Eligible(GameObject star, PlayerState state)
    {
        bool Met(string key) => !star.Json.TryGetProperty(key, out var req) ||
            req.ValueKind != JsonValueKind.Array || state.AllMet(req) == true;
        return Met("SecondaryRequirements") && Met("DisplayRequirements");
    }

    public override string? Blocked(WorldSnapshot w)
    {
        var state = w.State(_data);
        if (_stars.Any(star => Eligible(star, state))) return null;
        if (Constellation is { } name && _stars[0].Json.TryGetProperty("SecondaryRequirements", out var req))
        {
            var levels = req.EnumerateArray().Select(r => r.GetProperty("Data")).Select(d =>
                $"{Skills.Name(ActionCtx.Str(d.GetProperty("Component"), "Entity")!)} {ActionCtx.Num(d, "Level")}");
            return $"Study {name} for this observation. It requires {string.Join(" or ", levels)}.";
        }
        return "None of the constellations that can produce this event meet your other skill requirements.";
    }

    private double Chance(AstrologyResult row, PlayerState state) =>
        Astrology.Observations(_data, row, state).Where(x => x.Event.Id == Work!.Subject).Sum(x => x.Chance);

    private AstrologyResult Rate(WorldSnapshot w, GameObject star)
    {
        var state = w.State(_data);
        return Astrology.Calculate(_data, star, w.Modifiers(_data, state),
            state.Level(Entity), state, _global, wholeTicks: true);
    }

    public override StudyForecast Forecast(WorldSnapshot start, LuckLevel luck, CancellationToken cancel = default)
    {
        var route = new StudyRoute(_data, start, this, cancel);
        int need = (int)Math.Ceiling(Work!.Left(start));
        if (need == 0) return new(route.Finish());
        if (Blocked(start) is { } why) return new(route.Finish(why));

        // Train only when the required event cannot roll yet. All three shared
        // sightings are possible on the very first available constellation.
        GameObject star;
        AstrologyResult plain;
        double chance;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var bare = AstrologyUpgrades.WithoutConsumables(_data, route.World);
            var state = bare.State(_data);
            int level = state.Level(Entity);
            var rows = _stars.Where(s => Eligible(s, state)).Select(s => (Star: s, Row: Rate(bare, s))).ToList();
            var best = rows.Where(x => x.Row.Unlocked && x.Row.StudiesPerHour > 0)
                .Select(x => (x.Star, x.Row, Chance: Chance(x.Row, state))).Where(x => x.Chance > 0)
                .OrderByDescending(x => x.Chance * x.Row.StudiesPerHour).ThenByDescending(x => x.Row.XpPerHour).FirstOrDefault();
            if (best.Star is not null)
            {
                (star, plain, chance) = best;
                break;
            }
            if (!rows.Any(r => r.Row.LevelRequired > level)) return new(route.Finish("This event cannot occur with your current setup."));
            var train = Astrology.All(_data, bare.Modifiers(_data, state), level, state, wholeTicks: true)
                .Where(r => r.Unlocked && r.XpPerHour > 0).MaxBy(r => r.XpPerHour);
            if (train is null || route.Study(train) == 0)
                return new(route.Finish("No available constellation can earn the required Astrology level."));
            route.RefreshGuild();
        }

        // Credit only the equipped stack. Preservation can extend it, so the
        // next save can give a shorter wait. A doubling-only potion is unnecessary.
        var world = route.World;
        var active = Rate(world, star);
        double boosted = Chance(active, world.State(_data));
        var potion = boosted * active.StudiesPerHour > chance * plain.StudiesPerHour
            ? ToolbeltUse.For(_data, world.Modifiers(_data), Entity, world.ToolbeltOf(Entity), star)
                .FirstOrDefault(t => t is { Trigger: "AstrologyConstellationStudied", Quantity: > 0, Chance: 1 })
            : null;
        int charges = (int)(potion?.Quantity ?? 0);
        var wait = new ObservationWait(need, route.Hours, chance, plain.StudiesPerHour, charges, boosted, active.StudiesPerHour);
        int total = wait.StudiesAt(luck.Quantile());

        // Value the observation phase at its starting Guild rank. Do not invent
        // sightings or new ranks in the projected save. Reprice on each real save.
        int done = 0;
        while (done < total)
        {
            cancel.ThrowIfCancellationRequested();
            bool usingPotion = done < charges;
            bool extra = charges > 0 && done == charges && active.StudiesPerHour != plain.StudiesPerHour;
            var w = usingPotion ? route.World : AstrologyUpgrades.WithoutConsumables(_data, route.World);
            int limit = usingPotion ? Math.Min(total, charges) - done : extra ? 1 : total - done;
            int count = route.Study(Rate(w, star), limit: limit, observationChance: usingPotion ? boosted : chance,
                potion: usingPotion ? potion : null, timerRate: extra ? active.StudiesPerHour : null);
            if (count == 0) return new(route.Finish($"Unable to make progress studying {plain.Name}."));
            done += count;
        }
        return new(route.Finish(), wait);
    }
}
