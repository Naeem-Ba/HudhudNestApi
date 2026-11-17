namespace HudhudNestApi.Application.Ai;

/// <summary>
/// The search the assistant understood, in a form the client can show as chips, send back as context for a
/// follow-up ("cheaper", "not ground floor") and open as a normal /properties search. Every value here is checked
/// again by the listing search's own validator before it is used.
/// </summary>
public sealed record AiUnderstoodFilter
{
    public string? ListingType { get; init; }            // ForRent | ForSale
    public string? PropertyTypeCode { get; init; }       // apartment, villa, ...
    public int? PropertyTypeId { get; init; }
    public int? LocationId { get; init; }
    public string? PlaceLabel { get; init; }             // name of the resolved place, in the reply language
    public string? PlaceText { get; init; }              // a typed place that is not in the catalog
    public int? MinRooms { get; init; }
    public int? MaxRooms { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public string? CurrencyCode { get; init; }
    /// <summary>True when the currency was not written and was inferred from the amount.</summary>
    public bool CurrencyGuessed { get; init; }
    public decimal? MinArea { get; init; }
    public decimal? MaxArea { get; init; }
    public int? FloorFrom { get; init; }
    public int? FloorTo { get; init; }
    public string? FloorMode { get; init; }              // Highest | Lowest
    public bool? HasElevator { get; init; }
    public bool? HasBalcony { get; init; }
    public bool? HasParkingSpace { get; init; }
    public string? Keywords { get; init; }
    public string? SortBy { get; init; }
    public bool? SortDescending { get; init; }

    public bool IsEmpty =>
        ListingType is null && PropertyTypeId is null && LocationId is null && PlaceText is null &&
        MinRooms is null && MaxRooms is null && MinPrice is null && MaxPrice is null &&
        MinArea is null && MaxArea is null && FloorFrom is null && FloorTo is null && FloorMode is null &&
        HasElevator is null && HasBalcony is null && HasParkingSpace is null && Keywords is null;
}

/// <summary>A compact listing card. Built by the server from the public listing record, never by a model.</summary>
public sealed record AiPropertyCard(
    Guid Id,
    string Title,
    string ListingType,
    decimal? Price,
    string? PriceKind,                                  // Purchase | ColdRent | WarmRent
    string CurrencyCode,
    int? Rooms,
    decimal? Area,
    string AreaUnit,
    int? Floor,
    string? PlaceLabel,
    string? MainImageUrl,
    bool IsFeatured,
    AiAgencyBadge? Agency);

public sealed record AiAgencyBadge(string Name, string? Slug, bool IsVerified);

public sealed record AiComparisonRow(string Key, IReadOnlyList<string?> Values, bool Comparable, string? Note);

public sealed record AiComparison(IReadOnlyList<AiPropertyCard> Listings, IReadOnlyList<AiComparisonRow> Rows);

/// <summary><see cref="SearchUrlComplete"/> is false when the /properties page cannot apply every part of the filter.</summary>
public sealed record AiSearchResults(int TotalCount, string SearchUrl, bool SearchUrlComplete, IReadOnlyList<AiPropertyCard> Cards);

public sealed record AiUsageDto(int? RemainingToday, int? RemainingThisMonth, DateTime ResetsAtUtc);

/// <summary>The answer to one message.</summary>
public sealed record AiChatResponse
{
    public Guid? ConversationId { get; init; }
    public Guid? MessageId { get; init; }
    public required string Kind { get; init; }          // results | no-results | clarify | help | out-of-scope | comparison
    public required string Language { get; init; }
    public required string Text { get; init; }
    public AiUnderstoodFilter? UnderstoodFilter { get; init; }
    public AiSearchResults? Results { get; init; }
    public AiComparison? Comparison { get; init; }
    public IReadOnlyList<string> Suggestions { get; init; } = [];
    public AiUsageDto? Usage { get; init; }
}

public sealed record AiConversationSummaryDto(Guid Id, string? Title, string Language, int MessageCount, DateTime LastMessageAt, DateTime ExpiresAt);

public sealed record AiMessageDto(
    Guid Id,
    string Role,
    string Text,
    DateTime CreatedAt,
    short? Rating,
    AiUnderstoodFilter? UnderstoodFilter,
    IReadOnlyList<AiPropertyCard> Cards);

public sealed record AiConversationDetailDto(AiConversationSummaryDto Conversation, IReadOnlyList<AiMessageDto> Messages);

public sealed record AiStatusDto(bool Enabled, bool GuestsEnabled, bool ModelAvailable, int MaxMessageCharacters);

/// <summary>Why a request was refused; mapped to HTTP codes by the controller.</summary>
public enum AiRefusal
{
    None = 0,
    Disabled,
    GuestsDisabled,
    QuotaDaily,
    QuotaMonthly,
    NotFound,
    Invalid
}

public sealed record AiResult<T>(T? Value, AiRefusal Refusal, AiUsageDto? Usage = null)
{
    public static AiResult<T> Ok(T value, AiUsageDto? usage = null) => new(value, AiRefusal.None, usage);
    public static AiResult<T> Refuse(AiRefusal refusal, AiUsageDto? usage = null) => new(default, refusal, usage);
}
