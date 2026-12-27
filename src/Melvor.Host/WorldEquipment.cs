// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Calc;
using Melvor.Calc.World;
using Melvor.Core.Data;
using static Melvor.Calc.ActionCtx;

namespace Melvor.Host;

/// <summary>One Guild trigger for equipping a specific item in a configured component.</summary>
internal sealed record WorldEquipment(GuildEquipment Target, GameObject Capability, IReadOnlyList<GameObject> Slots)
{
    internal static SkillTask? Compile(Lookups lk, WorldSkillTaskDto info, string type, JsonElement d)
    {
        bool belt = type == "MelvorBase:ToolbeltItemEquipped";
        string entity = belt ? info.Skill.Id : CombatFight.Entity;
        string component = belt ? "Toolbelt" : "Equipment";
        string slotType = component + "Slot";
        static bool Extra(JsonElement data, string key) =>
            data.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null;
        if (!belt && type != "MelvorBase:EquipmentItemEquipped" ||
            Extra(d, "Conditions") || Extra(d, "Chance") || Extra(d, "SlotCategory") ||
            !d.TryGetProperty("Component", out var c) || c.ValueKind != JsonValueKind.Object ||
            Str(c, "Entity") != entity || Str(c, "Component") != component ||
            Str(d, "Item") is not { } id || lk.Data.Get("Item", id) is not { } item ||
            !item.Json.TryGetProperty("Capabilities", out var caps) || caps.ValueKind != JsonValueKind.Object ||
            !caps.TryGetProperty("MelvorBase:" + component, out var cap) || cap.ValueKind != JsonValueKind.Object ||
            Str(cap, belt ? "FitsInSlot" : "Type") is not { } fits ||
            lk.Data.Get(GameData.EntityConfigType, entity) is not { } config) return null;
        var slots = MasteryView.Ids(config, slotType + "s").Select(slot => lk.Data.Get(slotType, slot))
            .OfType<GameObject>().Where(s => Str(s.Json, "FitsType") == fits).ToList();
        if (slots.Count == 0) return null;

        var target = lk.Ref("Item", id);
        string destination = belt ? $"{info.Skill.Name} toolbelt" : "Combat";
        string slotName = slots.Count == 1 ? lk.NameOf(slotType, slots[0].Id) : lk.NameOf("EquipmentType", fits);
        var goal = new GuildEquipment(info.Id, id, target.Name, $"{destination} · {slotName}", belt ? entity : null);
        string rule = $"Equip {target.Name} in {goal.Slot}. The Guild records the equip action. Owning the item or switching loadouts gives no credit.";
        if (!belt && cap.TryGetProperty("OccupiesSlots", out var extra) && extra.ValueKind == JsonValueKind.Array)
            foreach (var other in extra.EnumerateArray())
                if (other.GetString() is { } slot)
                    rule += $" This also occupies the {lk.NameOf(slotType, slot)} slot.";
        return new SkillTask(info with { EquipItem = target, Max = 1, Unit = "equip action", Rule = rule }, null)
        {
            Equipment = new WorldEquipment(goal, new GameObject(id, "Item", cap), slots),
        };
    }

    internal WorldSkillTaskDto Describe(Lookups lk, WorldSkillTaskDto info, WorldSnapshot w)
    {
        if (Target.Complete(w)) return info with { Progress = 1 };
        var state = w.State(lk.Data);
        bool Met(GameObject source, string key) => !source.Json.TryGetProperty(key, out var conditions) ||
            state.AllMet(conditions) == true;
        if (!Met(Capability, "Requirements"))
            return info with { Unavailable = $"{Target.Name} requires {lk.Skills.DescribeRequirements(Capability) ?? "an unmet equipment requirement"}." };
        if (!Slots.Any(s => Met(s, "UnlockRequirements")))
            return info with { Unavailable = $"Unlock a matching slot in {Target.Slot} to equip {Target.Name}." };
        return Target.Ready(w) ? info with { Setup = Target.Instruction(w) + "." } : info;
    }
}
