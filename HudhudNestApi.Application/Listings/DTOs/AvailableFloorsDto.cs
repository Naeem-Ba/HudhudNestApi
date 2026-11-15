namespace HudhudNestApi.Application.Listings.DTOs;

/// <summary>
/// The floors that exist among the public listings matching a search's other filters: what the floor filter can offer.
/// <see cref="Floors"/> is ordered from the lowest floor and holds one entry per distinct floor, with how many listings
/// are on it (0 is the ground floor). Listings with no floor on record are not counted anywhere.
/// <see cref="Min"/>/<see cref="Max"/> are null when no listing has a floor.
/// </summary>
public sealed record AvailableFloorsDto(int? Min, int? Max, IReadOnlyList<AvailableFloorDto> Floors);

public sealed record AvailableFloorDto(int Floor, int Count);
