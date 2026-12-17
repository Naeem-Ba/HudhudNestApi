using System.Data;
using System.Data.Common;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Translations;
using HudhudNestApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace HudhudNestApi.Infrastructure.Translation;

/// <summary>
/// PostgreSQL implementation. Claim/complete/fail are single statements so they are atomic across API
/// instances: the unique index on (listing, field, language) serialises claimants, and every write re-checks
/// that the listing still exists and its text still hashes to the value that was claimed. The hash is
/// computed in the database the same way the application computes it (SHA-256 of the UTF-8 bytes).
/// </summary>
public sealed class ListingTranslationStore : IListingTranslationStore
{
    private readonly AppDbContext _db;

    public ListingTranslationStore(AppDbContext db) => _db = db;

    public async Task<ListingTextSource?> GetPubliclyViewableTextAsync(ListingRef listing, DateTime nowUtc, CancellationToken ct)
    {
        // Same visibility rule as each kind's public detail page (soft-deleted rows are removed by the global filters).
        return listing.Kind switch
        {
            ListingTranslationSubject.Property => await _db.Properties
                .AsNoTracking()
                .Where(p => p.Id == listing.Id)
                .Where(Property.PubliclyViewable(nowUtc))
                .Select(p => new ListingTextSource(p.Title, p.Description, (p.HideExactLocation || p.AgencyId == null) ? string.Empty : p.Street))
                .FirstOrDefaultAsync(ct),
            ListingTranslationSubject.ShortStay => await _db.ShortStayListings
                .AsNoTracking()
                .Where(l => l.Id == listing.Id && l.IsPublished)
                .Select(l => new ListingTextSource(l.Title, l.Description))
                .FirstOrDefaultAsync(ct),
            _ => throw new ArgumentOutOfRangeException(nameof(listing))
        };
    }

    public async Task<IReadOnlyDictionary<ListingRef, string>> GetPubliclyViewableTitlesAsync(
        IReadOnlyCollection<ListingRef> listings, DateTime nowUtc, CancellationToken ct)
    {
        var result = new Dictionary<ListingRef, string>();

        var propertyIds = listings.Where(l => l.Kind == ListingTranslationSubject.Property).Select(l => l.Id).Distinct().ToList();
        if (propertyIds.Count > 0)
        {
            var rows = await _db.Properties
                .AsNoTracking()
                .Where(p => propertyIds.Contains(p.Id))
                .Where(Property.PubliclyViewable(nowUtc))
                .Select(p => new { p.Id, p.Title })
                .ToListAsync(ct);
            foreach (var row in rows) result[ListingRef.ForProperty(row.Id)] = row.Title;
        }

        var shortStayIds = listings.Where(l => l.Kind == ListingTranslationSubject.ShortStay).Select(l => l.Id).Distinct().ToList();
        if (shortStayIds.Count > 0)
        {
            var rows = await _db.ShortStayListings
                .AsNoTracking()
                .Where(l => shortStayIds.Contains(l.Id) && l.IsPublished)
                .Select(l => new { l.Id, l.Title })
                .ToListAsync(ct);
            foreach (var row in rows) result[ListingRef.ForShortStay(row.Id)] = row.Title;
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<ListingRef, StoredListingTranslation>> GetTitleTranslationsAsync(
        IReadOnlyCollection<ListingRef> listings, string targetLanguage, CancellationToken ct)
    {
        var result = new Dictionary<ListingRef, StoredListingTranslation>();

        var propertyIds = listings.Where(l => l.Kind == ListingTranslationSubject.Property).Select(l => l.Id).Distinct().ToList();
        if (propertyIds.Count > 0)
        {
            var rows = await _db.ListingTranslations
                .AsNoTracking()
                .Where(t => t.TargetLanguage == targetLanguage && t.Field == ListingTranslationField.Title
                            && t.PropertyId != null && propertyIds.Contains(t.PropertyId.Value))
                .Select(t => new
                {
                    Key = t.PropertyId!.Value,
                    Row = new StoredListingTranslation(
                        t.Id, t.Field, t.Status, t.SourceHash, t.PolicyVersion, t.SourceLanguage, t.TranslatedText,
                        t.AttemptCount, t.ClaimedUntil, t.RetryAfter, t.LastError, t.QualityVersion, t.GlossaryVersion)
                })
                .ToListAsync(ct);
            foreach (var row in rows) result[ListingRef.ForProperty(row.Key)] = row.Row;
        }

        var shortStayIds = listings.Where(l => l.Kind == ListingTranslationSubject.ShortStay).Select(l => l.Id).Distinct().ToList();
        if (shortStayIds.Count > 0)
        {
            var rows = await _db.ListingTranslations
                .AsNoTracking()
                .Where(t => t.TargetLanguage == targetLanguage && t.Field == ListingTranslationField.Title
                            && t.ShortStayListingId != null && shortStayIds.Contains(t.ShortStayListingId.Value))
                .Select(t => new
                {
                    Key = t.ShortStayListingId!.Value,
                    Row = new StoredListingTranslation(
                        t.Id, t.Field, t.Status, t.SourceHash, t.PolicyVersion, t.SourceLanguage, t.TranslatedText,
                        t.AttemptCount, t.ClaimedUntil, t.RetryAfter, t.LastError, t.QualityVersion, t.GlossaryVersion)
                })
                .ToListAsync(ct);
            foreach (var row in rows) result[ListingRef.ForShortStay(row.Key)] = row.Row;
        }

        return result;
    }

    public async Task<long> GetTitleCharactersUsedSinceAsync(DateTime sinceUtc, CancellationToken ct)
        => await _db.ListingTranslations
            .AsNoTracking()
            .Where(t => t.Field == ListingTranslationField.Title && t.UpdatedAt >= sinceUtc
                        && (t.Status == ListingTranslationStatus.Completed || t.Status == ListingTranslationStatus.SameLanguage))
            .SumAsync(t => (long)t.SourceCharacters, ct);

    public async Task<IReadOnlyList<StoredListingTranslation>> GetAsync(ListingRef listing, string targetLanguage, CancellationToken ct)
    {
        var query = _db.ListingTranslations.AsNoTracking().Where(t => t.TargetLanguage == targetLanguage);
        query = listing.Kind == ListingTranslationSubject.Property
            ? query.Where(t => t.PropertyId == listing.Id)
            : query.Where(t => t.ShortStayListingId == listing.Id);

        return await query
            .Select(t => new StoredListingTranslation(
                t.Id, t.Field, t.Status, t.SourceHash, t.PolicyVersion, t.SourceLanguage, t.TranslatedText,
                t.AttemptCount, t.ClaimedUntil, t.RetryAfter, t.LastError, t.QualityVersion, t.GlossaryVersion))
            .ToListAsync(ct);
    }

    // Column names come from this closed switch, never from input.
    private static string Column(ListingTranslationField field) => field switch
    {
        ListingTranslationField.Title => "Title",
        ListingTranslationField.Description => "Description",
        ListingTranslationField.Street => "Street",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    // Table and foreign-key column of each kind: closed switches, never taken from input.
    private static string Table(ListingRef listing) => listing.Kind switch
    {
        ListingTranslationSubject.Property => "Properties",
        ListingTranslationSubject.ShortStay => "ShortStayListings",
        _ => throw new ArgumentOutOfRangeException(nameof(listing))
    };

    private static string ForeignKey(ListingRef listing) => listing.Kind switch
    {
        ListingTranslationSubject.Property => "PropertyId",
        ListingTranslationSubject.ShortStay => "ShortStayListingId",
        _ => throw new ArgumentOutOfRangeException(nameof(listing))
    };

    public async Task<IReadOnlyList<IReadOnlyList<TranslationClaim?>>> TryClaimAsync(
        IReadOnlyList<ListingClaimRequest> batch, string targetLanguage,
        int policyVersion, string provider, TimeSpan lease, DateTime nowUtc, CancellationToken ct)
    {
        var claims = batch.Select(b => new TranslationClaim?[b.Requests.Count]).ToArray();

        // One short transaction. The advisory locks (one per listing and language) are taken in a fixed order, so
        // concurrent batches queue up behind each other instead of each winning part of the same set, and cannot deadlock.
        // Inside it the fields of a listing are claimed together or not at all relative to any other request.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        foreach (var key in batch
                     .Select(b => $"listing-translation:{b.Listing.Kind}:{b.Listing.Id:N}:{targetLanguage}")
                     .Distinct(StringComparer.Ordinal)
                     .OrderBy(k => k, StringComparer.Ordinal))
        {
            await ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", ct, P("key", key));
        }

        for (var l = 0; l < batch.Count; l++)
        {
            for (var i = 0; i < batch[l].Requests.Count; i++)
                claims[l][i] = await TryClaimOneAsync(batch[l].Listing, targetLanguage, batch[l].Requests[i], policyVersion, provider, lease, nowUtc, ct);
        }

        await transaction.CommitAsync(ct);
        return claims;
    }

    private async Task<TranslationClaim?> TryClaimOneAsync(
        ListingRef listing, string targetLanguage, TranslationClaimRequest request,
        int policyVersion, string provider, TimeSpan lease, DateTime nowUtc, CancellationToken ct)
    {
        var field = request.Field;
        var sourceLanguage = request.SourceLanguage;
        var sourceHash = request.SourceHash;
        var sourceCharacters = request.SourceCharacters;
        var column = Column(field);
        var table = Table(listing);
        var fk = ForeignKey(listing);
        var rowId = Guid.NewGuid();
        var token = Guid.NewGuid();

        // Insert when absent; when present, take over only if the row is stale (other text/policy), an abandoned
        // claim, or a failure whose cooldown has passed. A valid or actively-owned row yields no row => null.
        var sql = $"""
            INSERT INTO "ListingTranslations"
                ("Id","{fk}","Field","TargetLanguage","SourceLanguage","SourceHash","PolicyVersion","Provider","Status",
                 "TranslatedText","SourceCharacters","AttemptCount","ClaimToken","ClaimedUntil","RetryAfter","LastError","CreatedAt","UpdatedAt")
            SELECT @id, p."Id", @field, @target, @srclang, @hash, @policy, @provider, 1,
                   NULL, @chars, 0, @token, @until, NULL, NULL, @now, @now
            FROM "{table}" p
            WHERE p."Id" = @pid AND NOT p."IsDeleted"
              AND encode(sha256(convert_to(p."{column}", 'UTF8')), 'hex') = @hash
            ON CONFLICT ("{fk}","Field","TargetLanguage") WHERE "{fk}" IS NOT NULL DO UPDATE SET
                "SourceLanguage" = EXCLUDED."SourceLanguage",
                "SourceHash" = EXCLUDED."SourceHash",
                "PolicyVersion" = EXCLUDED."PolicyVersion",
                "Provider" = EXCLUDED."Provider",
                "Status" = 1,
                "TranslatedText" = NULL,
                "SourceCharacters" = EXCLUDED."SourceCharacters",
                "AttemptCount" = CASE WHEN "ListingTranslations"."SourceHash" = EXCLUDED."SourceHash"
                                       AND "ListingTranslations"."PolicyVersion" = EXCLUDED."PolicyVersion"
                                      THEN "ListingTranslations"."AttemptCount" ELSE 0 END,
                "ClaimToken" = EXCLUDED."ClaimToken",
                "ClaimedUntil" = EXCLUDED."ClaimedUntil",
                "RetryAfter" = NULL,
                "LastError" = NULL,
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE "ListingTranslations"."SourceHash" <> EXCLUDED."SourceHash"
               OR "ListingTranslations"."PolicyVersion" <> EXCLUDED."PolicyVersion"
               OR ("ListingTranslations"."Status" = 1 AND "ListingTranslations"."ClaimedUntil" < @now)
               OR ("ListingTranslations"."Status" = 4 AND "ListingTranslations"."RetryAfter" <= @now)
            RETURNING "AttemptCount"
            """;

        var attempts = await ScalarAsync(sql, ct,
            P("id", rowId), P("pid", listing.Id), P("field", (int)field), P("target", targetLanguage),
            P("srclang", sourceLanguage), P("hash", sourceHash), P("policy", policyVersion), P("provider", provider),
            P("chars", sourceCharacters), P("token", token), P("until", nowUtc.Add(lease)), P("now", nowUtc));

        if (attempts is null) return null;

        // On conflict the surviving row keeps its original Id, so look it up by the unique key.
        var id = await ScalarAsync(
            $"""SELECT "Id" FROM "ListingTranslations" WHERE "{fk}" = @pid AND "Field" = @field AND "TargetLanguage" = @target AND "ClaimToken" = @token""",
            ct, P("pid", listing.Id), P("field", (int)field), P("target", targetLanguage), P("token", token));

        return id is Guid guid ? new TranslationClaim(guid, token, Convert.ToInt32(attempts)) : null;
    }

    public async Task<bool> CompleteAsync(
        ListingRef listing, TranslationClaim claim, ListingTranslationField field, ListingTranslationStatus status,
        string? translatedText, string? sourceLanguage, DateTime nowUtc, CancellationToken ct)
    {
        if (status == ListingTranslationStatus.Completed && string.IsNullOrWhiteSpace(translatedText))
            return false; // an empty result is never stored as a success

        var column = Column(field);
        var sql = $"""
            UPDATE "ListingTranslations" t SET
                "Status" = @status, "TranslatedText" = @text, "SourceLanguage" = COALESCE(@srclang, t."SourceLanguage"),
                "ClaimToken" = NULL, "ClaimedUntil" = NULL, "RetryAfter" = NULL, "LastError" = NULL, "UpdatedAt" = @now
            WHERE t."Id" = @id AND t."ClaimToken" = @token AND t."Status" = 1
              AND EXISTS (SELECT 1 FROM "{Table(listing)}" p
                          WHERE p."Id" = t."{ForeignKey(listing)}" AND NOT p."IsDeleted"
                            AND encode(sha256(convert_to(p."{column}", 'UTF8')), 'hex') = t."SourceHash")
            """;

        var affected = await ExecuteAsync(sql, ct,
            P("status", (int)status), P("text", status == ListingTranslationStatus.Completed ? translatedText : null),
            P("srclang", sourceLanguage), P("now", nowUtc), P("id", claim.RowId), P("token", claim.Token));
        return affected == 1;
    }

    public async Task FailAsync(
        TranslationClaim claim, string errorCode, bool countAttempt, DateTime retryAfterUtc, DateTime nowUtc, CancellationToken ct)
    {
        const string sql = """
            UPDATE "ListingTranslations" SET
                "Status" = 4, "TranslatedText" = NULL, "ClaimToken" = NULL, "ClaimedUntil" = NULL,
                "RetryAfter" = @retry, "LastError" = @err, "AttemptCount" = "AttemptCount" + @inc, "UpdatedAt" = @now
            WHERE "Id" = @id AND "ClaimToken" = @token AND "Status" = 1
            """;
        await ExecuteAsync(sql, ct,
            P("retry", retryAfterUtc), P("err", errorCode), P("inc", countAttempt ? 1 : 0),
            P("now", nowUtc), P("id", claim.RowId), P("token", claim.Token));
    }

    public async Task RecordQualityAsync(
        Guid rowId, int quality, int qualityVersion, int glossaryVersion, string detailsJson, DateTime nowUtc, CancellationToken ct)
    {
        // Only the quality columns; only for a row that holds a result; only when the versions differ (idempotent, write-once per version).
        const string sql = """
            UPDATE "ListingTranslations" SET
                "QualityStatus" = @quality, "QualityVersion" = @qv, "GlossaryVersion" = @gv,
                "QualityCheckedAt" = @now, "QualityDetails" = CAST(@details AS jsonb)
            WHERE "Id" = @id AND "Status" IN (2, 3)
              AND ("QualityVersion" IS DISTINCT FROM @qv OR "GlossaryVersion" IS DISTINCT FROM @gv)
            """;
        await ExecuteAsync(sql, ct,
            P("quality", quality), P("qv", qualityVersion), P("gv", glossaryVersion), P("now", nowUtc),
            P("details", detailsJson), P("id", rowId));
    }

    public async Task<bool> TryReserveBudgetAsync(string month, long characters, long limit, DateTime nowUtc, CancellationToken ct)
    {
        if (characters > limit) return false;

        const string sql = """
            INSERT INTO "TranslationMonthlyUsages" ("Month","Characters","UpdatedAt") VALUES (@month, @chars, @now)
            ON CONFLICT ("Month") DO UPDATE SET
                "Characters" = "TranslationMonthlyUsages"."Characters" + EXCLUDED."Characters", "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE "TranslationMonthlyUsages"."Characters" + EXCLUDED."Characters" <= @limit
            """;
        return await ExecuteAsync(sql, ct, P("month", month), P("chars", characters), P("now", nowUtc), P("limit", limit)) == 1;
    }

    private static NpgsqlParameter P(string name, object? value) => new(name, value ?? DBNull.Value);

    private async Task<int> ExecuteAsync(string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
        => await _db.Database.ExecuteSqlRawAsync(sql, parameters.Cast<object>().ToArray(), ct);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Every caller passes a constant SQL string and supplies values as NpgsqlParameter.")]
    private async Task<object?> ScalarAsync(string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
    {
        var connection = _db.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed) await connection.OpenAsync(ct);
        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            var current = _db.Database.CurrentTransaction?.GetDbTransaction();
            if (current is not null) command.Transaction = current;
            foreach (var parameter in parameters) command.Parameters.Add(parameter);
            var result = await command.ExecuteScalarAsync(ct);
            return result is DBNull ? null : result;
        }
        finally
        {
            if (wasClosed) await connection.CloseAsync();
        }
    }
}
