using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Properties;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Infrastructure.Performance;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Repositories;

/// <summary>
/// The public "properties near me" search. R-04 (SEO/privacy audit): EVERY spatial operation here (the index-ordered
/// scan, the radius test, the distance that is shown and sorted on) uses <c>"PublicGeoLocation"</c>, never the exact
/// <c>"GeoLocation"</c>. For a listing whose exact spot is hidden from the public that column is the centre of its public
/// grid cell (see migration AddPropertyPublicGeoLocation and <see cref="LocationPrivacy.Approximate"/>), so appearing,
/// disappearing and ordering as the search point moves can only reveal the cell, which the public already sees.
/// A test (PublicSpatialReadersTests) fails if this file ever mentions the exact column again.
/// </summary>
public sealed class PropertyGeoSearchRepository : IPropertyGeoSearchRepository
{
    // Extra rows read beyond the page so that a group of listings at the same public distance is seen whole, and the
    // ceiling for the retry when it is not (a cell with more listings than that is a data problem, not a search one).
    private const int TieWindowExtra = 64;
    private const int MaxTieWindow = 4096;

    private readonly AppDbContext _db;
    private readonly ILogger<PropertyGeoSearchRepository> _logger;
    private readonly IHttpContextAccessor _httpContextAccessor;

    /// <summary>
    /// Most rows the total is ever counted to. Counting every listing inside the radius grew linearly with the
    /// data (Phase 18 load test, 100,000 listings: the old COUNT(*) averaged 352 ms and took about 80% of all
    /// database time). The count now walks the same nearest-first index scan the page query uses and stops at this
    /// many rows, so its cost is bounded. Past the cap the response says so (<see cref="PagedResult{T}.IsTotalCapped"/>).
    /// </summary>
    public const int DefaultCountCap = 1000;

    internal int CountCap { get; init; } = DefaultCountCap;

    public PropertyGeoSearchRepository(
        AppDbContext db,
        ILogger<PropertyGeoSearchRepository> logger,
        IHttpContextAccessor httpContextAccessor)
    {
        _db = db;
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The SQL is assembled only from fixed strings in this class (the date key is one of two literals); every filter value is an NpgsqlParameter.")]
    public async Task<PagedResult<GeoPropertySearchResultDto>> SearchNearbyAsync(
        GeoPropertySearchRequestDto filter,
        CancellationToken ct = default)
    {
        var page = Math.Max(filter.Page, 1);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);
        var offset = (page - 1) * pageSize;
        var radiusMeters = decimal.ToDouble(filter.RadiusKm) * 1000d;
        // Validated as required before this point (SearchPropertiesNearbyQueryValidator).
        var latitude = decimal.ToDouble(filter.Latitude ?? throw new ArgumentException("Latitude is required.", nameof(filter)));
        var longitude = decimal.ToDouble(filter.Longitude ?? throw new ArgumentException("Longitude is required.", nameof(filter)));

        var rates = !string.IsNullOrWhiteSpace(filter.CurrencyCode) && (filter.MinPrice.HasValue || filter.MaxPrice.HasValue)
            ? await PropertyRepository.LoadCurrencyRatesAsync(_db, ct)
            : CurrencyRates.Empty;

        // On the market = Available or Reserved inside the publication window (Property.OnMarket, in SQL).
        // The price range follows the list endpoint: with a currency it is read in that currency and
        // matches equivalent prices advertised in the other currencies. PriceFactor is "how many units
        // of the listing's currency equal one unit of the chosen currency" (1 when no currency is
        // chosen, or the listing is already in it); an unpriced currency yields NULL, which matches nothing.
        const string priceFactor = """
CASE
    WHEN @currencyCode IS NULL OR p."CurrencyCode" = @currencyCode THEN 1
    ELSE (SELECT r.rate FROM unnest(@rateCodes, @rateValues) AS r(code, rate) WHERE r.code = p."CurrencyCode")
         / @selectedRate
END
""";

        // The same two keys as ListingDateWindow (the EF list search), written in SQL. Fixed strings, never user text.
        var dateKey = ListingDateWindow.NormalizeBasis(filter.DateBasis) == ListingDateWindow.Published
            ? "COALESCE(p.\"PublishedAt\", p.\"CreatedAt\")"
            : "COALESCE(p.\"RenewedAt\", p.\"PublishedAt\", p.\"CreatedAt\")";

        var filters = $"""
      p."IsDeleted" = FALSE
      AND p."IsPublished" = TRUE
      AND p."Status" IN ('Available', 'Reserved')
      AND (p."ExpiresAt" IS NULL OR p."ExpiresAt" > now())
      AND p."PublicGeoLocation" IS NOT NULL
      AND (@countryCode IS NULL OR p."CountryCode" = @countryCode)
      AND (@city IS NULL OR p."City" ILIKE '%' || @city || '%')
      AND (@region IS NULL OR p."Region" ILIKE '%' || @region || '%')
      AND (@listingType IS NULL
           OR p."ListingType" = @listingType
           OR (@listingType <> 'ForRentAndSale' AND p."ListingType" = 'ForRentAndSale'))
      AND (@status IS NULL OR p."Status" = @status)
      AND (@condition IS NULL OR p."Condition" = @condition)
      AND (@ownerId IS NULL OR p."OwnerId" = @ownerId)
      AND (@agencyId IS NULL OR p."AgencyId" = @agencyId)
      AND (@minRooms IS NULL OR p."Rooms" >= @minRooms)
      AND (@maxRooms IS NULL OR p."Rooms" <= @maxRooms)
      AND (@minArea IS NULL OR p."Area" >= @minArea)
      AND (@maxArea IS NULL OR p."Area" <= @maxArea)
      AND (@floorFrom IS NULL OR p."Floor" >= @floorFrom)
      AND (@floorTo IS NULL OR p."Floor" <= @floorTo)
      AND (@hasBalcony IS NULL OR p."HasBalcony" = @hasBalcony)
      AND (@hasElevator IS NULL OR p."HasElevator" = @hasElevator)
      AND (@hasParkingSpace IS NULL OR p."HasParkingSpace" = @hasParkingSpace)
      AND (@dateFrom IS NULL OR {dateKey} >= @dateFrom)
      AND (@dateTo IS NULL OR {dateKey} < @dateTo)
      AND (@propertyTypeId IS NULL OR p."PropertyTypeId" = @propertyTypeId)
      AND (@governorateId IS NULL OR p."GovernorateId" = @governorateId)
      AND (@districtId IS NULL OR p."DistrictId" = @districtId)
      AND (@neighborhoodId IS NULL OR p."NeighborhoodId" = @neighborhoodId)
      AND (@locationRequested = FALSE OR EXISTS (
            SELECT 1 FROM "Locations" l WHERE l."Id" = p."LocationId" AND l."Path" LIKE @locationPath || '%'))
      -- Keyword: one word is enough, in the listing's text or as the name of a place the listing is in.
      AND (@wordPatterns IS NULL
           OR p."SearchText" ILIKE ANY (@wordPatterns)
           OR (@keywordPathPatterns IS NOT NULL AND EXISTS (
                SELECT 1 FROM "Locations" l WHERE l."Id" = p."LocationId" AND l."Path" LIKE ANY (@keywordPathPatterns))))
      -- A place typed as text is a filter: every word must be found.
      AND NOT EXISTS (SELECT 1 FROM unnest(@placePatterns) AS w(pattern) WHERE p."SearchText" NOT ILIKE w.pattern)
      AND (@amenityCount = 0 OR (
            SELECT count(DISTINCT pa."AmenityId") FROM "PropertyAmenities" pa
            WHERE pa."PropertyId" = p."Id" AND pa."AmenityId" = ANY (@amenityIds)) = @amenityCount)
      AND (
            @minPrice IS NULL OR
            p."ColdRent" >= @minPrice * ({priceFactor}) OR
            p."WarmRent" >= @minPrice * ({priceFactor}) OR
            p."PurchasePrice" >= @minPrice * ({priceFactor})
          )
      AND (
            @maxPrice IS NULL OR
            (p."ColdRent" IS NULL OR p."ColdRent" <= @maxPrice * ({priceFactor})) AND
            (p."WarmRent" IS NULL OR p."WarmRent" <= @maxPrice * ({priceFactor})) AND
            (p."PurchasePrice" IS NULL OR p."PurchasePrice" <= @maxPrice * ({priceFactor}))
          )
""";

        // Exact up to the cap, by construction: the nearest CountCap candidates come back ordered by distance, so the
        // ones inside the radius are a prefix of them. The ORDER BY ... <-> LIMIT form lets PostGIS use the ordered
        // GiST scan (touching about CountCap rows) instead of a bitmap scan over everything in the radius.
        var countSql = $"""
SELECT COUNT(*)
FROM (
    SELECT p."PublicGeoLocation"
    FROM "Properties" p
    WHERE {filters}
    ORDER BY p."PublicGeoLocation" <->
             ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography
    LIMIT @countCap
) capped
WHERE ST_DWithin(
        capped."PublicGeoLocation",
        ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography,
        @radiusMeters
      );
""";

        // Paging must be stable. Public points repeat (every hidden listing in a cell has the same point), so many rows tie
        // on distance, and a plain "ORDER BY <-> LIMIT n" could return a different member of a tie on each page. So the
        // ordered GiST scan reads a window a little larger than the page (pageSize + offset + extra), the distance of the
        // last row that belongs on the page is the cut-off, and EVERY candidate up to that distance (ties included) is
        // ordered by a total order (distance, newest, id). "WindowComplete" says the window reached past the tie group;
        // when it did not (a huge tie), the caller repeats with a bigger window.
        var sql = $"""
WITH cand AS MATERIALIZED (
    SELECT p.*,
           ST_Distance(
               p."PublicGeoLocation",
               ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography) AS "CandDistance"
    FROM "Properties" p
    WHERE {filters}
    ORDER BY p."PublicGeoLocation" <->
             ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography
    LIMIT @window
),
cut AS (
    SELECT "CandDistance" AS cutoff
    FROM cand
    ORDER BY "CandDistance"
    OFFSET (@pageSize + @offset - 1) LIMIT 1
),
meta AS (
    SELECT (count(*) < @window OR max("CandDistance") > (SELECT cutoff FROM cut)) AS complete
    FROM cand
),
nearest AS (
    SELECT c.*
    FROM cand c
    WHERE c."CandDistance" <= @radiusMeters
      AND ((SELECT cutoff FROM cut) IS NULL OR c."CandDistance" <= (SELECT cutoff FROM cut))
    ORDER BY c."CandDistance", c."CreatedAt" DESC, c."Id"
    LIMIT @pageSize OFFSET @offset
)
SELECT
        p."Id",
        p."Title",
        p."Description",
        p."Street",
        p."City",
        p."Region",
        p."CountryCode",
        p."PostalCode",
        p."Latitude",
        p."Longitude",
        (p."HideExactLocation" OR p."AgencyId" IS NULL) AS "HideExactLocation",
        p."ListingType",
        p."Status",
        p."ColdRent",
        p."WarmRent",
        p."PurchasePrice",
        p."CurrencyCode",
        p."Rooms",
        p."Area",
        p."OwnerId",
        p."CreatedAt",
        -- Effective featured state, evaluated the same way Property.CurrentlyFeatured does:
        -- the flag alone is not enough, because the sweep that clears a lapsed window only
        -- runs every six hours. Badge only — the ORDER BY below stays proximity-first.
        (
            p."IsFeatured"
            AND p."FeaturedUntil" IS NOT NULL
            AND p."FeaturedUntil" > now()
        ) AS "IsFeatured",
        p."FeaturedUntil",
        -- Public display name only (never the full legal name): DisplayName, else "First L.".
        CASE
            WHEN NULLIF(trim(coalesce(ua."DisplayName", '')), '') IS NOT NULL THEN trim(ua."DisplayName")
            WHEN NULLIF(trim(coalesce(ua."LastName", '')), '') IS NOT NULL
                THEN trim(coalesce(ua."FirstName", '')) || ' ' || left(trim(ua."LastName"), 1) || '.'
            ELSE trim(coalesce(ua."FirstName", ''))
        END AS "OwnerName",
        main_image."Url" AS "MainImageUrl",
        p."CandDistance" AS "DistanceMeters",
        (SELECT complete FROM meta) AS "WindowComplete"
FROM nearest p
LEFT JOIN "UserAccounts" ua ON ua."Id" = p."OwnerId"
LEFT JOIN LATERAL (
    SELECT pi."Url"
    FROM "PropertyImages" pi
    WHERE pi."PropertyId" = p."Id"
      AND pi."IsDeleted" = FALSE
    ORDER BY pi."IsMain" DESC, pi."SortOrder" ASC, pi."CreatedAt" ASC
    LIMIT 1
) main_image ON TRUE
ORDER BY "DistanceMeters" ASC, p."CreatedAt" DESC, p."Id";
""";

        var place = await ResolvePlaceFilterAsync(filter, ct);

        await using var connection = _db.Database.GetDbConnection();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }

        var totalCount = await ExecuteCountAsync(connection, countSql, filter, latitude,
            longitude, radiusMeters, pageSize, offset, rates, place, ct);

        var items = new List<GeoPropertySearchResultDto>();
        var window = pageSize + offset + TieWindowExtra;
        while (true)
        {
            items.Clear();
            var windowComplete = true;
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            AddParameters(command, filter, latitude, longitude, radiusMeters, pageSize, offset, rates, place);
            AddParameter(command, "window", window, DbType.Int32);
            var stopwatch = Stopwatch.StartNew();

            try
            {
                await using var reader = await command.ExecuteReaderAsync(ct);

                while (await reader.ReadAsync(ct))
                {
                    items.Add(new GeoPropertySearchResultDto
                    {
                        Id = reader.GetGuid(reader.GetOrdinal("Id")),
                        Title = reader.GetString(reader.GetOrdinal("Title")),
                        Description = reader.GetString(reader.GetOrdinal("Description")),
                        Street = reader.GetString(reader.GetOrdinal("Street")),
                        City = reader.GetString(reader.GetOrdinal("City")),
                        Region = GetNullableString(reader, "Region"),
                        CountryCode = reader.GetString(reader.GetOrdinal("CountryCode")),
                        PostalCode = GetNullableString(reader, "PostalCode"),
                        Latitude = GetNullableDecimal(reader, "Latitude"),
                        Longitude = GetNullableDecimal(reader, "Longitude"),
                        ListingType = reader.GetString(reader.GetOrdinal("ListingType")),
                        Status = reader.GetString(reader.GetOrdinal("Status")),
                        ColdRent = GetNullableDecimal(reader, "ColdRent"),
                        WarmRent = GetNullableDecimal(reader, "WarmRent"),
                        PurchasePrice = GetNullableDecimal(reader, "PurchasePrice"),
                        CurrencyCode = reader.GetString(reader.GetOrdinal("CurrencyCode")),
                        Rooms = GetNullableInt(reader, "Rooms"),
                        Area = GetNullableDecimal(reader, "Area"),
                        OwnerId = reader.GetGuid(reader.GetOrdinal("OwnerId")),
                        OwnerName = GetNullableString(reader, "OwnerName") ?? string.Empty,
                        MainImageUrl = GetNullableString(reader, "MainImageUrl"),
                        IsFeatured = reader.GetBoolean(reader.GetOrdinal("IsFeatured")),
                        FeaturedUntil = GetNullableDateTime(reader, "FeaturedUntil"),
                        DistanceMeters = Convert.ToDouble(reader["DistanceMeters"]),
                        CreatedAt = reader.GetDateTime(reader.GetOrdinal("CreatedAt"))
                    });
                    if (reader.GetBoolean(reader.GetOrdinal("HideExactLocation")))
                        ApplyLocationPrivacy(items[^1]);
                    windowComplete = reader.GetBoolean(reader.GetOrdinal("WindowComplete"));
                }
            }
            catch (Exception ex)
            {
                // Privacy: never log the caller's exact device coordinates (a precise
                // lat/lng can pinpoint a home address). Round to ~11km so the log still
                // helps diagnose which region a failing query targeted.
                _logger.LogError(
                    ex,
                    "Geo property search failed near lat {LatitudeRounded}, lng {LongitudeRounded} (rounded), radius {RadiusKm} km.",
                    Math.Round(filter.Latitude!.Value, 1),
                    Math.Round(filter.Longitude!.Value, 1),
                    filter.RadiusKm);
                throw;
            }
            finally
            {
                stopwatch.Stop();
                RecordPerformanceDatabaseCommand(stopwatch.Elapsed);
            }

            // The window stopped inside a group of listings at the same distance: widen it and read again (bounded).
            if (windowComplete || window >= MaxTieWindow)
                break;
            window = Math.Min(window * 4, MaxTieWindow);
        }

        return new PagedResult<GeoPropertySearchResultDto>
        {
            Items = items.AsReadOnly(),
            TotalCount = totalCount,
            IsTotalCapped = totalCount >= CountCap,
            Page = page,
            PageSize = pageSize
        };
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The SQL is assembled only from fixed strings in this class; every filter value is an NpgsqlParameter.")]
    private async Task<int> ExecuteCountAsync(
        DbConnection connection,
        string sql,
        GeoPropertySearchRequestDto filter,
        double latitude,
        double longitude,
        double radiusMeters,
        int pageSize,
        int offset,
        CurrencyRates rates,
        PlaceFilter place,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;
        AddParameters(command, filter, latitude, longitude, radiusMeters, pageSize, offset, rates, place);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
        }
        finally
        {
            stopwatch.Stop();
            RecordPerformanceDatabaseCommand(stopwatch.Elapsed);
        }
    }

    /// <summary>
    /// Growth engine P8: the owner hid the exact spot. Approximate point, no street, and the distance rounded to
    /// 500 m so that distances from several search points cannot locate the listing more precisely.
    /// </summary>
    internal static void ApplyLocationPrivacy(GeoPropertySearchResultDto item)
    {
        item.Latitude = LocationPrivacy.Approximate(item.Latitude);
        item.Longitude = LocationPrivacy.Approximate(item.Longitude);
        item.Street = string.Empty;
        item.IsLocationApproximate = true;
        item.DistanceMeters = Math.Max(500d, Math.Round(item.DistanceMeters / 500d) * 500d);
    }

    private void AddParameters(
        IDbCommand command,
        GeoPropertySearchRequestDto filter,
        double latitude,
        double longitude,
        double radiusMeters,
        int pageSize,
        int offset,
        CurrencyRates rates,
        PlaceFilter place)
    {
        AddParameter(command, "lat", latitude, DbType.Double);
        AddParameter(command, "lng", longitude, DbType.Double);
        AddParameter(command, "radiusMeters", radiusMeters, DbType.Double);
        AddParameter(command, "pageSize", pageSize, DbType.Int32);
        AddParameter(command, "offset", offset, DbType.Int32);
        AddParameter(command, "countCap", CountCap, DbType.Int32);

        AddParameter(command, "countryCode", NormalizeUpper(filter.CountryCode), DbType.String);
        AddParameter(command, "city", NormalizeLikeText(filter.City), DbType.String);
        AddParameter(command, "region", NormalizeLikeText(filter.Region), DbType.String);
        AddParameter(command, "listingType", filter.ListingType?.ToString(), DbType.String);
        AddParameter(command, "status", filter.Status?.ToString(), DbType.String);
        AddParameter(command, "condition", filter.Condition?.ToString(), DbType.String);
        AddParameter(command, "ownerId", filter.OwnerId, DbType.Guid);
        AddParameter(command, "agencyId", filter.AgencyId, DbType.Guid);
        AddParameter(command, "minRooms", filter.MinRooms, DbType.Int32);
        AddParameter(command, "maxRooms", filter.MaxRooms, DbType.Int32);
        AddParameter(command, "minArea", filter.MinArea, DbType.Decimal);
        AddParameter(command, "maxArea", filter.MaxArea, DbType.Decimal);
        AddParameter(command, "floorFrom", filter.FloorFrom, DbType.Int32);
        AddParameter(command, "floorTo", filter.FloorTo, DbType.Int32);
        AddParameter(command, "hasBalcony", filter.HasBalcony, DbType.Boolean);
        AddParameter(command, "hasElevator", filter.HasElevator, DbType.Boolean);
        AddParameter(command, "hasParkingSpace", filter.HasParkingSpace, DbType.Boolean);
        AddParameter(command, "minPrice", filter.MinPrice, DbType.Decimal);
        AddParameter(command, "maxPrice", filter.MaxPrice, DbType.Decimal);

        // timestamp without time zone columns: pass the UTC instant as an Unspecified-kind timestamp.
        var window = ListingDateWindow.Resolve(filter, DateTime.UtcNow);
        AddTimestamp(command, "dateFrom", window?.From);
        AddTimestamp(command, "dateTo", window?.ToExclusive);
        AddParameter(command, "propertyTypeId", filter.PropertyTypeId, DbType.Int32);
        AddParameter(command, "governorateId", filter.GovernorateId, DbType.Int32);
        AddParameter(command, "districtId", filter.DistrictId, DbType.Int32);
        AddParameter(command, "neighborhoodId", filter.NeighborhoodId, DbType.Int32);
        AddParameter(command, "locationRequested", filter.LocationId.HasValue, DbType.Boolean);
        AddParameter(command, "locationPath", place.LocationPath, DbType.String);
        AddTextArray(command, "wordPatterns", place.WordPatterns);
        AddTextArray(command, "keywordPathPatterns", place.KeywordPathPatterns);
        AddTextArray(command, "placePatterns", place.PlacePatterns);
        var amenityIds = filter.AmenityIds?.Distinct().ToArray() ?? [];
        AddParameter(command, "amenityCount", amenityIds.Length, DbType.Int32);
        command.Parameters.Add(new NpgsqlParameter("amenityIds", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = amenityIds });

        // Exchange rates for the currency-aware price range: parallel arrays read with unnest().
        var codes = rates.UnitsPerUsd.Keys.ToArray();
        var values = codes.Select(code => rates.UnitsPerUsd[code]).ToArray();
        var selectedCode = NormalizeUpper(filter.CurrencyCode);
        decimal? selectedRate = selectedCode is not null && rates.TryGetRate(selectedCode, out var rate) ? rate : null;
        AddParameter(command, "currencyCode", selectedCode, DbType.String);
        AddParameter(command, "selectedRate", selectedRate, DbType.Decimal);
        command.Parameters.Add(new NpgsqlParameter("rateCodes", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = codes });
        command.Parameters.Add(new NpgsqlParameter("rateValues", NpgsqlDbType.Array | NpgsqlDbType.Numeric) { Value = values });
    }

    /// <summary>The text and place parts of the filter, prepared once and shared by the count and the page statements.</summary>
    private sealed record PlaceFilter(
        string[]? WordPatterns, string[]? KeywordPathPatterns, string[]? PlacePatterns, string? LocationPath);

    /// <summary>
    /// Turns the typed words into LIKE patterns, and finds the catalog places they (and a chosen LocationId) name, with
    /// the same rules as the list endpoint (<see cref="PropertyKeywordSearch"/>): one query, only when there is something to resolve.
    /// </summary>
    private async Task<PlaceFilter> ResolvePlaceFilterAsync(GeoPropertySearchRequestDto filter, CancellationToken ct)
    {
        var words = SearchTextNormalizer.QueryWords(filter.SearchTerm);
        var placeWords = SearchTextNormalizer.QueryWords(filter.PlaceText);

        string[]? keywordPaths = null;
        if (words.Count > 0)
        {
            var paths = await PropertyKeywordSearch.ResolvePlacePathsAsync(_db, words, ct);
            if (paths.Count > 0)
                keywordPaths = paths.Select(path => path + "%").ToArray();
        }

        string? locationPath = null;
        if (filter.LocationId is { } locationId)
        {
            locationPath = await _db.Locations.AsNoTracking()
                .Where(l => l.Id == locationId && l.ApprovalStatus == HudhudNestApi.Domain.Lookups.Entities.LocationApprovalStatus.Approved)
                .Select(l => l.Path)
                .FirstOrDefaultAsync(ct);
        }

        return new PlaceFilter(
            words.Count > 0 ? words.Select(PropertyKeywordSearch.Pattern).ToArray() : null,
            keywordPaths,
            placeWords.Count > 0 ? placeWords.Select(PropertyKeywordSearch.Pattern).ToArray() : null,
            locationPath);
    }

    private static void AddTextArray(IDbCommand command, string name, string[]? values)
    {
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)values ?? DBNull.Value });
    }

    private void RecordPerformanceDatabaseCommand(TimeSpan duration)
    {
        if (_httpContextAccessor.HttpContext?.Items[
                PerformanceDatabaseDiagnosticsPolicy.ContextItemName]
            is PerformanceDatabaseDiagnosticState state)
        {
            state.Record(duration);
        }
    }

    private static string? NormalizeUpper(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim().ToUpperInvariant();
    }

    /// <summary>Trimmed text with LIKE metacharacters escaped, so a typed % or _ is matched literally.</summary>
    private static string? NormalizeLikeText(string? value)
    {
        var text = NormalizeText(value);
        return text is null ? null : SearchTextNormalizer.EscapeLike(text);
    }

    private static string? NormalizeText(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static void AddTimestamp(IDbCommand command, string name, DateTime? utc)
        => command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Timestamp)
        {
            Value = utc is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Unspecified) : DBNull.Value
        });

    private static void AddParameter(
        IDbCommand command,
        string name,
        object? value,
        DbType dbType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static string? GetNullableString(IDataRecord reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static decimal? GetNullableDecimal(IDataRecord reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);
    }

    private static int? GetNullableInt(IDataRecord reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    private static DateTime? GetNullableDateTime(IDataRecord reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetDateTime(ordinal);
    }
}
