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
    IReadOnlyList<InputDto>? Inputs, string? Unavailable);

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
    IReadOnlyList<TreeNodeDto>? Children);

public sealed record ItemDetailDto(
    string Id, string Type, string Name, string? Icon, string Category,
    PriceDto? SellsFor, long? Owned, bool? Found, string? Description,
    IReadOnlyList<IndexEdgeDto> Sources, IReadOnlyList<IndexEdgeDto> Uses, int? CycleGroup);

public sealed record SyncStatusDto(
    string GameVersion, string? SaveReadAt, string? CharacterName, string State, string? Message, string? SaveId);

public sealed record SaveSummaryDto(
    string Id, string? CharacterName, string? Gamemode, string? SavedAt, string FileModifiedAt,
    int? TotalLevel, long? Gp, bool? IsDemo, int? Version, string? ActiveAction, string? ActiveSkill,
    string? Error);

public sealed record SaveListDto(string? SelectedId, IReadOnlyList<SaveSummaryDto> Saves);

public sealed record SelectSaveRequest(string Id);
