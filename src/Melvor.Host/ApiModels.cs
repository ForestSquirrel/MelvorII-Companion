namespace Melvor.Host;

// Wire models. Must match ui/src/api/types.ts (serialized camelCase).

public sealed record ObjectRefDto(string Id, string Type, string Name, string? Icon);

public sealed record PriceDto(ObjectRefDto Currency, double Amount);

public sealed record ItemSummaryDto(
    string Id, string Type, string Name, string? Icon, string Category,
    PriceDto? SellsFor, long? Owned, bool? Found);

public sealed record IndexEdgeDto(
    string Role, ObjectRefDto Source, ObjectRefDto Target, ObjectRefDto? Skill,
    double? Quantity, double? Chance, string? Requirement);

public sealed record ItemDetailDto(
    string Id, string Type, string Name, string? Icon, string Category,
    PriceDto? SellsFor, long? Owned, bool? Found, string? Description,
    IReadOnlyList<IndexEdgeDto> Sources, IReadOnlyList<IndexEdgeDto> Uses, int? CycleGroup);

public sealed record SyncStatusDto(
    string GameVersion, string? SaveReadAt, string? CharacterName, string State, string? Message);
