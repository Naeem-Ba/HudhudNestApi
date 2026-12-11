using HudhudNestApi.Domain.Listings.Translations;

namespace HudhudNestApi.Application.Listings.Translations;

public sealed record ListingTextSource(string Title, string Description, string Street = "");

public sealed record StoredListingTranslation(
    Guid Id,
    ListingTranslationField Field,
    ListingTranslationStatus Status,
    string SourceHash,
    int PolicyVersion,
    string? SourceLanguage,
    string? TranslatedText,
    int AttemptCount,
    DateTime? ClaimedUntil,
    DateTime? RetryAfter,
    string? LastError,
    int? QualityVersion = null,
    int? GlossaryVersion = null);

public sealed record TranslationClaimRequest(
    ListingTranslationField Field, string? SourceLanguage, string SourceHash, int SourceCharacters);

/// <summary>All the rows one listing needs in a claim: the fields of one request, claimed together.</summary>
public sealed record ListingClaimRequest(ListingRef Listing, IReadOnlyList<TranslationClaimRequest> Requests);

/// <summary>A won claim: the right to call the provider for this row until <c>ClaimedUntil</c>.</summary>
public sealed record TranslationClaim(Guid RowId, Guid Token, int AttemptsBefore);

/// <summary>
/// Persistence for listing translations. Every state change is a single atomic statement that re-checks the
/// listing (not deleted, text still hashes to the claimed value), so two instances can never both own a
/// row and a result for edited or deleted text is never committed.
/// </summary>
public interface IListingTranslationStore
{
    /// <summary>The listing's current title/description if it is publicly viewable now (the same rule as its public detail page); null if missing, deleted, unpublished, expired or taken down.</summary>
    Task<ListingTextSource?> GetPubliclyViewableTextAsync(ListingRef listing, DateTime nowUtc, CancellationToken ct);

    /// <summary>Titles of the listings (of either kind) that are publicly viewable now; the others are simply absent from the result. One query per kind.</summary>
    Task<IReadOnlyDictionary<ListingRef, string>> GetPubliclyViewableTitlesAsync(
        IReadOnlyCollection<ListingRef> listings, DateTime nowUtc, CancellationToken ct);

    /// <summary>The stored title rows (any status) of these listings in <paramref name="targetLanguage"/>; absent when there is none.</summary>
    Task<IReadOnlyDictionary<ListingRef, StoredListingTranslation>> GetTitleTranslationsAsync(
        IReadOnlyCollection<ListingRef> listings, string targetLanguage, CancellationToken ct);

    /// <summary>Source characters of title translations completed since <paramref name="sinceUtc"/>: what result lists have spent this month.</summary>
    Task<long> GetTitleCharactersUsedSinceAsync(DateTime sinceUtc, CancellationToken ct);

    Task<IReadOnlyList<StoredListingTranslation>> GetAsync(ListingRef listing, string targetLanguage, CancellationToken ct);

    /// <summary>
    /// Takes ownership of the rows for (listing, field, language) that are absent, stale (other hash or
    /// policy), abandoned claims, or failures whose cooldown has passed - the rows of ALL the listings in the call
    /// in a single transaction under advisory locks taken in a fixed order, so two requests can never each win a
    /// different part of the same batch and cause two provider calls (and cannot deadlock). The result has one
    /// entry per listing and, inside it, one per requested field; an entry is null when someone else owns the row,
    /// it is already valid, it is cooling down, or the listing is gone/changed.
    /// </summary>
    Task<IReadOnlyList<IReadOnlyList<TranslationClaim?>>> TryClaimAsync(
        IReadOnlyList<ListingClaimRequest> batch, string targetLanguage,
        int policyVersion, string provider, TimeSpan lease, DateTime nowUtc, CancellationToken ct);

    /// <summary>Stores the result. False when the claim was lost or the listing was deleted or edited meanwhile; nothing is stored then.</summary>
    Task<bool> CompleteAsync(
        ListingRef listing, TranslationClaim claim, ListingTranslationField field, ListingTranslationStatus status,
        string? translatedText, string? sourceLanguage, DateTime nowUtc, CancellationToken ct);

    Task FailAsync(
        TranslationClaim claim, string errorCode, bool countAttempt, DateTime retryAfterUtc,
        DateTime nowUtc, CancellationToken ct);

    /// <summary>
    /// Records what the quality guardian decided for the text this row shows (log-only in S1): one UPDATE that touches only the quality
    /// columns - never the text, status, hash or <c>UpdatedAt</c> - and only when the stored rules/terms version differs, so repeating
    /// it is free and concurrent callers write at most once. Default: does nothing (stores that predate the guardian).
    /// </summary>
    Task RecordQualityAsync(
        Guid rowId, int quality, int qualityVersion, int glossaryVersion, string detailsJson, DateTime nowUtc, CancellationToken ct)
        => Task.CompletedTask;

    /// <summary>Atomically adds <paramref name="characters"/> to the month's counter unless that would pass <paramref name="limit"/>.</summary>
    Task<bool> TryReserveBudgetAsync(string month, long characters, long limit, DateTime nowUtc, CancellationToken ct);
}
