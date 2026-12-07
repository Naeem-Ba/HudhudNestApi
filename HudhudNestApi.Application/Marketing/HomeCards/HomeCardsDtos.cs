namespace HudhudNestApi.Application.Marketing.HomeCards;

// ── What the home page receives ───────────────────────────────────────────────────────────────

/// <summary>
/// The answer of GET /api/home-cards. The same card shapes are used by the administrator's preview, so what is previewed
/// is what visitors get. No field reveals a person: <see cref="InterestSource"/> only says which kind of signal was used.
/// </summary>
public sealed record HomeCardsResponse(
    IReadOnlyList<HomeSlideDto> Slides,
    int RotationSeconds,
    string InterestSource,
    DateTime GeneratedAtUtc);

/// <summary>One carousel card: either a listing ("property") or a platform campaign ("promo").</summary>
public sealed record HomeSlideDto(
    string Kind,
    string Id,
    string Reason,
    HomePropertySlideDto? Property,
    HomePromoSlideDto? Promo);

/// <summary>What a listing card shows. The title is the owner's own text (the app adds its translation bar like on every list).</summary>
public sealed record HomePropertySlideDto(
    Guid Id,
    string Title,
    string ListingType,
    int? PropertyTypeId,
    int? GovernorateId,
    int? DistrictId,
    int? NeighborhoodId,
    string? MainImageUrl,
    decimal? Price,
    string CurrencyCode,
    bool PriceIsMonthly,
    decimal? Area,
    int? Rooms,
    bool IsFeatured,
    /// <summary>same_neighborhood, same_district, nearby, same_governorate, other_governorate or general: how close the listing is to the visitor's area.</summary>
    string Tier);

public sealed record HomePromoSlideDto(
    Guid Id,
    string Badge,
    string? ImageUrl,
    string Title,
    string Description,
    string? CtaLabel,
    string? LinkUrl,
    bool LinkIsExternal,
    string Language);

// ── What the administrator edits ──────────────────────────────────────────────────────────────

/// <summary>
/// One language of a card. In a request, <see cref="IsAuto"/> = true asks the server to translate this language from the Arabic text
/// (Title/Description/CtaLabel sent for it are ignored); in a response it says the stored text was machine-translated.
/// </summary>
public sealed record HomeCardTranslationDto(string Language, string Title, string Description, string? CtaLabel, bool IsAuto = false);

public sealed record HomeCardUpsertRequest(
    int Priority,
    DateTime? StartsAtUtc,
    DateTime? EndsAtUtc,
    string? TimeZoneId,
    string AccountAudience,
    IReadOnlyList<string>? Intents,
    IReadOnlyList<int>? TargetGovernorateIds,
    string Badge,
    string? LinkUrl,
    bool ShowCta,
    IReadOnlyList<HomeCardTranslationDto> Translations);

public sealed record HomeCardAdminDto(
    Guid Id,
    string Status,
    string EffectiveStatus,
    int Priority,
    DateTime? StartsAtUtc,
    DateTime? EndsAtUtc,
    string TimeZoneId,
    string AccountAudience,
    IReadOnlyList<string> Intents,
    IReadOnlyList<int> TargetGovernorateIds,
    string Badge,
    string? ImageUrl,
    string? LinkUrl,
    bool ShowCta,
    IReadOnlyList<HomeCardTranslationDto> Translations,
    DateTime? PublishedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    /// <summary>Codes explaining why Publish would be refused right now (empty = ready).</summary>
    IReadOnlyList<string> PublishProblems,
    HomeCardTotalsDto Totals);

public sealed record HomeCardTotalsDto(long Impressions, long Clicks, double Ctr);

public sealed record HomeCardStatsRow(string Key, long Impressions, long Clicks, double Ctr);

public sealed record HomeCardDayRow(DateOnly Day, long Impressions, long Clicks);

public sealed record HomeCardStatsDto(
    Guid HomeCardId,
    HomeCardTotalsDto Totals,
    IReadOnlyList<HomeCardDayRow> Daily,
    IReadOnlyList<HomeCardStatsRow> ByLanguage,
    IReadOnlyList<HomeCardStatsRow> ByDevice,
    IReadOnlyList<HomeCardStatsRow> ByGovernorate);

/// <summary>Result of the image upload: the card as it is now.</summary>
public sealed record HomeCardImageResult(bool Succeeded, string? Error, HomeCardAdminDto? Card);

public sealed record TrackHomeCardEventResult(bool Counted, string? Reason);
