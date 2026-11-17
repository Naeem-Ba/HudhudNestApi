using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Ai.Intent;

public enum AiIntentKind
{
    /// <summary>A property search (possibly a refinement of the previous one).</summary>
    Search = 1,

    /// <summary>A greeting or "what can you do".</summary>
    Help = 2,

    /// <summary>A request the assistant must not answer, e.g. "how much is my house worth".</summary>
    Valuation = 3,

    /// <summary>Nothing recognisable: the assistant asks for details instead of guessing.</summary>
    Unclear = 4
}

/// <summary>
/// What one message asks for, before any lookup. Produced by an <see cref="IIntentExtractor"/> (rule-based now,
/// a language model later) and always validated by the server before it becomes a search.
/// </summary>
public sealed record AiIntent
{
    public AiIntentKind Kind { get; init; } = AiIntentKind.Unclear;
    public ListingType? ListingType { get; init; }
    public string? PropertyTypeCode { get; init; }

    /// <summary>Words that may name a place, most likely first (already stripped of prefixes such as "بال").</summary>
    public IReadOnlyList<string> PlaceCandidates { get; init; } = [];

    /// <summary>True when the place followed an explicit marker ("في", "in", "bei"), so it is surely a place.</summary>
    public bool PlaceMarked { get; init; }

    public int? MinRooms { get; init; }
    public int? MaxRooms { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public string? CurrencyCode { get; init; }
    public bool CurrencyGuessed { get; init; }
    public decimal? MinArea { get; init; }
    public decimal? MaxArea { get; init; }
    public int? FloorFrom { get; init; }
    public int? FloorTo { get; init; }
    public FloorMode? FloorMode { get; init; }
    public bool? HasElevator { get; init; }
    public bool? HasBalcony { get; init; }
    public bool? HasParkingSpace { get; init; }

    /// <summary>Free-text descriptors worth searching for ("furnished", "sea view"), as search words.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    public string? SortBy { get; init; }
    public bool? SortDescending { get; init; }

    /// <summary>"ar", "de", "en", "tr" when the user explicitly asked for an answer language.</summary>
    public string? RequestedLanguage { get; init; }

    /// <summary>The message refines the previous search ("cheaper", "and with elevator") instead of starting anew.</summary>
    public bool IsRefinement { get; init; }

    /// <summary>The script/language the message was written in, when it can be told ("ar", "de", "en", "tr").</summary>
    public string? MessageLanguage { get; init; }

    public bool HasSearchCriteria =>
        ListingType is not null || PropertyTypeCode is not null || PlaceCandidates.Count > 0 ||
        MinRooms is not null || MaxRooms is not null || MinPrice is not null || MaxPrice is not null ||
        MinArea is not null || MaxArea is not null || FloorFrom is not null || FloorTo is not null ||
        FloorMode is not null || HasElevator is not null || HasBalcony is not null || HasParkingSpace is not null ||
        Keywords.Count > 0 || SortBy is not null;
}

/// <summary>Turns a user message into an <see cref="AiIntent"/>. Must not perform I/O or call outside services.</summary>
public interface IIntentExtractor
{
    AiIntent Extract(string message);
}
