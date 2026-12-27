// SPDX-License-Identifier: MIT
using Melvor.Calc.World;

namespace Melvor.Host;

internal sealed partial class WorldView
{
    // A rate with deaths per hour is not enough to rule a fight out.
    // Require a complete replay from saved HP. For a drop, an early
    // stack can finish a shorter fight than the example kill count.
    private static bool NoSurvivors(CombatRisk? risk, CombatTiming? timing) =>
        risk is { Samples: > 0 } && risk.Deaths == risk.Samples &&
        (risk.Steps > 1 || timing is not { Uninterrupted.Completed: > 0 });

    // A long Slayer preview or a missing later setup can prevent a complete
    // route measurement. Still check a fight we would tell the player to
    // start now, just as Following does. Never extrapolate it to later steps.
    internal static CombatRisk? BlockingRisk(CombatRisk? route, CombatTiming? timing, WorldStretch? opening,
        int? hp, LuckLevel luck, CancellationToken cancel)
    {
        if (route is not null) return NoSurvivors(route, timing) ? route : null;
        if (opening?.EnemyId is null) return null;
        var risk = CombatRisk.Measure(hp, [opening], cancel);
        if (risk is null || risk.Deaths < risk.Samples) return null;
        return NoSurvivors(risk, timing ?? CombatTiming.Measure(hp, opening, luck, cancel)) ? risk : null;
    }

    // Check before replacing the current tracker, including when a
    // later goal in a list is the first one that needs combat.
    private WorldPlanResultDto CheckRoute(WorldPlanResultDto plan, WorldSnapshot world, LuckLevel luck,
        CancellationToken cancel, Func<bool> follow)
    {
        var result = WithActivityRisk(plan, world, luck, cancel);
        var opening = plan.Next?.Kind == "run" ? plan.Stretches.FirstOrDefault(s => s.Kind == "run")?.Encounter : null;
        var risk = BlockingRisk(result.CombatRisk, result.CombatTiming, opening, world.CurrentHitpoints, luck, cancel);
        if (risk is null)
            return result with { Tracking = follow() };

        return result with
        {
            CombatStopped = true, Batching = null, Reached = false, Tracking = false, Next = null, BestHours = null, SavedHours = 0,
            BaselineHours = null, Confidence = null, LootForecast = null, CombatTiming = null,
            Shopping = null, Passive = null, Gold = null, CombatStock = null, Merge = null, Ledger = null,
            Stretches = [], Why = [], Parts = null, ReferenceGoals = null, Skills = null,
            BestWays = [], Upgrades = [], CombatRisk = risk,
            OutOfReach = NoSurvivorsMessage(risk, opening: result.CombatRisk is null),
        };
    }

    private static string NoSurvivorsMessage(CombatRisk risk, bool opening = false) =>
        $"All {risk.Samples} replays{(opening ? " of the opening fight" : "")} from {risk.StartHp:N0} HP ended in death. " +
        "Heal or change your equipment, food or target and plan again.";

    private static WorldTrackDto Stopped(string? skill, string? name, WorldSnapshot world, int saves, int drift,
        string reason, CombatRisk? risk = null) =>
        new(false, skill, name, null, null, "stopped", null, null, null, world.Time.ToString("o"),
            [], false, false, reason, saves, drift, null) { CombatRisk = risk };

    // The game restores HP even when equipment was lost. Only a new
    // recorded combat death can stop a live route on this evidence.
    private static bool DiedInCombat(Tracked active, WorldSnapshot world)
    {
        const string deaths = "MelvorBase:CombatPlayerDeaths";
        return active.Tracker.Run is { } run &&
            world.Statistics.GetValueOrDefault(deaths) > run.Start.Statistics.GetValueOrDefault(deaths) &&
            run.Stretches.Any(s => s.EnemyId is not null);
    }
}
