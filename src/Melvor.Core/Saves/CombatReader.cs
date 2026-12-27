// SPDX-License-Identifier: MIT
namespace Melvor.Core.Saves;

/// <summary>A selected fight or dungeon, including the time spent waiting for enemies to spawn.</summary>
public sealed record CombatActivity(string? Area, string? Enemy, string? Dungeon, bool Paused);

public static class CombatReader
{
    private const string Entity = "MelvorBase:Combat";

    /// <summary>
    /// PlayerComponent writes GlobalHealth first, in its own region. CharacterHealth
    /// stores one Int32 shared with Agility and Thieving. Only a live HP value can
    /// start a new fight. Leave it unknown for missing or unfamiliar layouts.
    /// </summary>
    public static int? ReadCurrentHitpoints(this SaveFile save)
    {
        if (!save.HasComponent(Entity, "Player")) return null;
        using var r = save.OpenComponent(Entity, "Player");
        if (r.BaseStream.Length < 2 * sizeof(int) || r.ReadInt32() != sizeof(int)) return null;
        int hp = r.ReadInt32();
        return hp > 0 ? hp : null;
    }

    /// <summary>
    /// CombatActionComponent starts with IsStarted, the spawn TickTimer, action state and pause flag.
    /// CombatAreasComponent stores the actual selection independently of the localised header. A
    /// dungeon has no fixed selected enemy, even when a particular wave is being fought.
    /// </summary>
    public static CombatActivity? ReadCombatActivity(this SaveFile save)
    {
        if (!save.HasComponent(Entity, "Action") || !save.HasComponent(Entity, "Areas")) return null;
        using var action = save.OpenComponent(Entity, "Action");
        if (!action.ReadBoolean()) return null;
        action.ReadBoolean(); // spawn timer auto-restart
        action.ReadInt32(); action.ReadInt32(); action.ReadInt32(); // state, wait, remaining ticks
        int state = action.ReadInt32(); // idle, spawning, fighting
        bool paused = action.ReadBoolean();
        if (state == 0) return null;
        using var areas = save.OpenComponent(Entity, "Areas");
        areas.ReadInt32(); areas.ReadInt32(); // current and maximum progress
        string? Selected() => areas.ReadBoolean() ? areas.ReadString() : null;
        return new CombatActivity(Selected(), Selected(), Selected(), paused);
    }
}
