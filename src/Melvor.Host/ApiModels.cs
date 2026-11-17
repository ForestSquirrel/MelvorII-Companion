namespace Melvor.Host;

// Wire models. Must match ui/src/api/types.ts (serialized camelCase).

public sealed record ObjectRefDto(string Id, string Type, string Name, string? Icon);

public sealed record PriceDto(ObjectRefDto Currency, double Amount);

public sealed record ItemSummaryDto(
    string Id, string Type, string Name, string? Icon, string Category,
    PriceDto? SellsFor, long? Owned, bool? Found);

public sealed record IndexEdgeDto(
    string Role, ObjectRefDto Source, ObjectRefDto Target, ObjectRefDto? Skill,
    double? Quantity, double? QuantityMax, double? Chance, string? Requirement,
    IReadOnlyList<InputDto>? Inputs, string? Unavailable,
    IReadOnlyList<IReadOnlyList<string>>? Locations);

public sealed record StatDto(string Id, string Name, string Category, double Value, string Text);

/// <summary>Equipment capability of an item: slot, requirements, stats, effects, special attacks.</summary>
public sealed record EquipmentDto(
    string Slot, string SlotName, IReadOnlyList<string> OccupiesSlots, string? Requirement,
    IReadOnlyList<StatDto> Stats, IReadOnlyList<string> Effects, IReadOnlyList<AttackDto> Attacks, string? AmmoType);

public sealed record AttackDto(string Id, string Name, double? Chance, IReadOnlyList<string> Lines);

public sealed record EnemySummaryDto(
    string Id, string Name, string? Icon, int Hitpoints, int CombatLevel,
    IReadOnlyList<string> Areas, IReadOnlyList<string> AttackStyles, int DropCount);

public sealed record LevelDto(string Skill, int Level);

public sealed record DropDto(ObjectRefDto Ref, double? Min, double? Max, double? Chance, bool Fixed);

public sealed record PassiveDto(string Name, IReadOnlyList<string> Lines);

public sealed record EnemyDetailDto(
    string Id, string Name, string? Icon, int CombatLevel, IReadOnlyList<LevelDto> Levels,
    IReadOnlyList<StatDto> Stats, string? DamageType, string? Element, IReadOnlyList<string> AttackStyles,
    IReadOnlyList<AttackDto> Attacks, IReadOnlyList<PassiveDto> Passives, IReadOnlyList<DropDto> Drops,
    IReadOnlyList<IReadOnlyList<string>> Locations, string? Requirement);

public sealed record SlotDto(string Id, string Name, string FitsType, int X, int Y);

public sealed record EquippedDto(string Slot, ItemSummaryDto Item, int Quantity, bool Occupied);

public sealed record EquippableDto(ItemSummaryDto Item, string Type, IReadOnlyList<string> OccupiesSlots, IReadOnlyList<StatDto> Stats);

public sealed record EquipmentStateDto(
    IReadOnlyList<SlotDto> Slots, IReadOnlyList<EquippedDto> Equipped, IReadOnlyList<EquippableDto> Equippable,
    IReadOnlyDictionary<string, IReadOnlyList<EquippedDto>> Loadouts);

/// <summary>One thing an action consumes (item or currency). Cost: perAction | oneTime | upkeep.</summary>
public sealed record InputDto(ObjectRefDto Ref, double? Quantity, string Cost);

/// <summary>
/// Acquisition tree node (ui/src/api/types.ts AcquisitionNode). Kind: item | action | cycle |
/// seeAbove | more. Fields not used by a kind are omitted.
/// </summary>
public sealed record TreeNodeDto(
    string Kind, string Key, ObjectRefDto? Ref,
    double? Quantity, long? Owned, bool? Satisfied, string? Cost,
    ObjectRefDto? Skill, string? Requirement, double? Times, bool? Approximate, bool? Once,
    int? Hidden, string? Reason,
    IReadOnlyList<TreeNodeDto>? Children,
    IReadOnlyList<string>? Location, string? Item);

public sealed record ItemDetailDto(
    string Id, string Type, string Name, string? Icon, string Category,
    PriceDto? SellsFor, long? Owned, bool? Found, string? Description,
    IReadOnlyList<IndexEdgeDto> Sources, IReadOnlyList<IndexEdgeDto> Uses, int? CycleGroup,
    EquipmentDto? Equipment);

public sealed record SyncStatusDto(
    string GameVersion, string? SaveReadAt, string? CharacterName, string State, string? Message, string? SaveId);

public sealed record SaveSummaryDto(
    string Id, string? CharacterName, string? Gamemode, string? SavedAt, string FileModifiedAt,
    int? TotalLevel, long? Gp, bool? IsDemo, int? Version, string? ActiveAction, string? ActiveSkill,
    string? Error);

public sealed record SaveListDto(string? SelectedId, IReadOnlyList<SaveSummaryDto> Saves);

public sealed record SelectSaveRequest(string Id);
