namespace HudhudNestApi.Domain.Enums;

/// <summary>
/// "Pick the floor for me" modes of the floor filter: the highest or the lowest floor that exists among the listings
/// matching every other filter. Unknown floors (null) are never a candidate, and are never read as the ground floor.
/// </summary>
public enum FloorMode
{
    Highest = 1,
    Lowest = 2
}
