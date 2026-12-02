using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.Properties.Validators;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Ai.Search;

/// <summary>
/// Turns an <see cref="AiIntent"/> (and, for a follow-up, the previous understood filter) into the listing search's
/// own <see cref="PropertyFilterDto"/>. Places are looked up in the location catalog and property types in the type
/// catalog; nothing is invented. The result is checked with the listing search's validator, and any part it
/// rejects is dropped rather than sent.
/// </summary>
public sealed class AiSearchPlanner
{
    private const string CountryCode = "SY";

    private readonly ILocationCatalog _locations;
    private readonly ICommonLookupService _lookups;

    public AiSearchPlanner(ILocationCatalog locations, ICommonLookupService lookups)
    {
        _locations = locations;
        _lookups = lookups;
    }

    public async Task<AiUnderstoodFilter> PlanAsync(
        AiIntent intent,
        AiUnderstoodFilter? previous,
        string language,
        CancellationToken ct)
    {
        var (locationId, placeLabel, placeText) = await ResolvePlaceAsync(intent, language, ct);
        var propertyTypeId = await ResolvePropertyTypeAsync(intent.PropertyTypeCode, ct);

        var current = new AiUnderstoodFilter
        {
            ListingType = intent.ListingType?.ToString(),
            PropertyTypeCode = propertyTypeId is null ? null : intent.PropertyTypeCode,
            PropertyTypeId = propertyTypeId,
            LocationId = locationId,
            PlaceLabel = placeLabel,
            PlaceText = placeText,
            MinRooms = intent.MinRooms,
            MaxRooms = intent.MaxRooms,
            MinPrice = intent.MinPrice,
            MaxPrice = intent.MaxPrice,
            CurrencyCode = intent.CurrencyCode,
            CurrencyGuessed = intent.CurrencyCode is not null && intent.CurrencyGuessed,
            MinArea = intent.MinArea,
            MaxArea = intent.MaxArea,
            FloorFrom = intent.FloorFrom,
            FloorTo = intent.FloorTo,
            FloorMode = intent.FloorMode?.ToString(),
            HasElevator = intent.HasElevator,
            HasBalcony = intent.HasBalcony,
            HasParkingSpace = intent.HasParkingSpace,
            Keywords = intent.Keywords.Count == 0 ? null : string.Join(' ', intent.Keywords),
            SortBy = intent.SortBy,
            SortDescending = intent.SortDescending
        };

        var merged = previous is not null && ShouldMerge(intent, current, previous) ? Merge(previous, current) : current;
        return Sanitize(merged);
    }

    /// <summary>
    /// A follow-up refines the last search when it does not start a new one: no new place and no new sale/rent
    /// choice, or it opens with a refinement word ("and", "only", "كمان", "auch").
    /// </summary>
    private static bool ShouldMerge(AiIntent intent, AiUnderstoodFilter current, AiUnderstoodFilter previous)
    {
        if (previous.IsEmpty) return false;
        var startsNew = current.LocationId is not null || current.PlaceText is not null ||
                        (current.ListingType is not null && current.ListingType != previous.ListingType);
        return intent.IsRefinement || !startsNew;
    }

    private static AiUnderstoodFilter Merge(AiUnderstoodFilter previous, AiUnderstoodFilter current) => new()
    {
        ListingType = current.ListingType ?? previous.ListingType,
        PropertyTypeCode = current.PropertyTypeId is not null ? current.PropertyTypeCode : previous.PropertyTypeCode,
        PropertyTypeId = current.PropertyTypeId ?? previous.PropertyTypeId,
        LocationId = current.LocationId ?? (current.PlaceText is null ? previous.LocationId : null),
        PlaceLabel = current.LocationId is not null ? current.PlaceLabel : current.PlaceText is null ? previous.PlaceLabel : null,
        PlaceText = current.PlaceText ?? (current.LocationId is null ? previous.PlaceText : null),
        MinRooms = current.MinRooms ?? previous.MinRooms,
        MaxRooms = current.MaxRooms ?? previous.MaxRooms,
        MinPrice = current.MinPrice ?? previous.MinPrice,
        MaxPrice = current.MaxPrice ?? previous.MaxPrice,
        CurrencyCode = current.CurrencyCode ?? previous.CurrencyCode,
        CurrencyGuessed = current.CurrencyCode is not null ? current.CurrencyGuessed : previous.CurrencyGuessed,
        MinArea = current.MinArea ?? previous.MinArea,
        MaxArea = current.MaxArea ?? previous.MaxArea,
        FloorFrom = current.FloorFrom ?? previous.FloorFrom,
        FloorTo = current.FloorTo ?? previous.FloorTo,
        FloorMode = current.FloorMode ?? previous.FloorMode,
        HasElevator = current.HasElevator ?? previous.HasElevator,
        HasBalcony = current.HasBalcony ?? previous.HasBalcony,
        HasParkingSpace = current.HasParkingSpace ?? previous.HasParkingSpace,
        Keywords = current.Keywords ?? previous.Keywords,
        SortBy = current.SortBy ?? previous.SortBy,
        SortDescending = current.SortBy is not null ? current.SortDescending : previous.SortDescending
    };

    /// <summary>
    /// Makes the filter consistent and acceptable to <see cref="PropertyFilterDtoValidator"/>: swapped ranges are
    /// ordered, a price sort without sale/rent falls back to newest first, a floor mode excludes a floor range.
    /// </summary>
    public static AiUnderstoodFilter Sanitize(AiUnderstoodFilter f)
    {
        var listingType = f.ListingType is "ForRent" or "ForSale" ? f.ListingType : null;
        var (minRooms, maxRooms) = Order(f.MinRooms, f.MaxRooms);
        var (minPrice, maxPrice) = Order(f.MinPrice, f.MaxPrice);
        var (minArea, maxArea) = Order(f.MinArea, f.MaxArea);
        var (floorFrom, floorTo) = Order(f.FloorFrom, f.FloorTo);
        var floorMode = f.FloorMode is "Highest" or "Lowest" ? f.FloorMode : null;
        if (floorMode is not null) { floorFrom = null; floorTo = null; }

        var sortBy = f.SortBy;
        if (sortBy == "Price" && listingType is null) sortBy = null;   // the validator requires sale or rent
        if (sortBy is not null && sortBy is not ("Price" or "Area" or "CreatedAt")) sortBy = null;

        return f with
        {
            ListingType = listingType,
            MinRooms = Clamp(minRooms, 0, 50),
            MaxRooms = Clamp(maxRooms, 0, 50),
            MinPrice = minPrice is > 0 ? minPrice : null,
            MaxPrice = maxPrice is > 0 ? maxPrice : null,
            CurrencyCode = minPrice is null && maxPrice is null ? null : f.CurrencyCode,
            CurrencyGuessed = (minPrice is not null || maxPrice is not null) && f.CurrencyGuessed,
            MinArea = minArea is > 0 ? minArea : null,
            MaxArea = maxArea is > 0 ? maxArea : null,
            FloorFrom = Clamp(floorFrom, 0, PropertyFilterDtoValidator.MaxFloor),
            FloorTo = Clamp(floorTo, 0, PropertyFilterDtoValidator.MaxFloor),
            FloorMode = floorMode,
            Keywords = string.IsNullOrWhiteSpace(f.Keywords) ? null : Truncate(f.Keywords, 200),
            PlaceText = string.IsNullOrWhiteSpace(f.PlaceText) ? null : Truncate(f.PlaceText, 200),
            SortBy = sortBy,
            SortDescending = sortBy is null ? null : f.SortDescending ?? true
        };
    }

    public static PropertyFilterDto ToFilter(AiUnderstoodFilter f, int pageSize)
    {
        var filter = new PropertyFilterDto
        {
            Page = 1,
            PageSize = pageSize,
            ListingType = Enum.TryParse<ListingType>(f.ListingType, out var lt) ? lt : null,
            PropertyTypeId = f.PropertyTypeId,
            LocationId = f.LocationId,
            PlaceText = f.PlaceText,
            MinRooms = f.MinRooms,
            MaxRooms = f.MaxRooms,
            MinPrice = f.MinPrice,
            MaxPrice = f.MaxPrice,
            CurrencyCode = f.CurrencyCode,
            MinArea = f.MinArea,
            MaxArea = f.MaxArea,
            FloorFrom = f.FloorFrom,
            FloorTo = f.FloorTo,
            FloorMode = Enum.TryParse<FloorMode>(f.FloorMode, out var fm) ? fm : null,
            HasElevator = f.HasElevator,
            HasBalcony = f.HasBalcony,
            HasParkingSpace = f.HasParkingSpace,
            SearchTerm = f.Keywords,
            SortBy = f.SortBy ?? "CreatedAt",
            SortDescending = f.SortDescending ?? true
        };

        var validation = new PropertyFilterDtoValidator().Validate(filter);
        if (validation.IsValid) return filter;

        // Drop exactly what the search refuses; never send an invalid filter.
        foreach (var name in validation.Errors.Select(e => e.PropertyName).Distinct())
        {
            switch (name)
            {
                case nameof(PropertyFilterDto.SortBy): filter.SortBy = "CreatedAt"; filter.SortDescending = true; break;
                case nameof(PropertyFilterDto.SearchTerm): filter.SearchTerm = null; break;
                case nameof(PropertyFilterDto.PlaceText): filter.PlaceText = null; break;
                case nameof(PropertyFilterDto.CurrencyCode): filter.CurrencyCode = null; filter.MinPrice = null; filter.MaxPrice = null; break;
                case nameof(PropertyFilterDto.MinPrice) or nameof(PropertyFilterDto.MaxPrice): filter.MinPrice = null; filter.MaxPrice = null; break;
                case nameof(PropertyFilterDto.MinRooms) or nameof(PropertyFilterDto.MaxRooms): filter.MinRooms = null; filter.MaxRooms = null; break;
                case nameof(PropertyFilterDto.MinArea) or nameof(PropertyFilterDto.MaxArea): filter.MinArea = null; filter.MaxArea = null; break;
                default: filter.FloorFrom = null; filter.FloorTo = null; filter.FloorMode = null; break;
            }
        }

        return new PropertyFilterDtoValidator().Validate(filter).IsValid
            ? filter
            : new PropertyFilterDto { Page = 1, PageSize = pageSize, ListingType = filter.ListingType };
    }

    /// <summary>
    /// The query string of the normal search page for the same filter, so "show all results" opens /properties.
    /// Only parameters the page already understands are used.
    /// </summary>
    public static string ToSearchUrl(AiUnderstoodFilter f)
    {
        var parts = new List<string>();
        void Add(string key, object? value)
        {
            if (value is null) return;
            var text = value switch
            {
                decimal d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
                bool b => b ? "true" : "false",
                _ => value.ToString()
            };
            if (!string.IsNullOrWhiteSpace(text)) parts.Add($"{key}={Uri.EscapeDataString(text)}");
        }

        // The parameter names of the app's /properties page (PropertyListPage.applyParamsToState), not of the API.
        Add("search", f.Keywords);
        Add("listingType", f.ListingType);
        Add("minPrice", f.MinPrice);
        Add("maxPrice", f.MaxPrice);
        Add("currency", f.MinPrice is null && f.MaxPrice is null ? null : f.CurrencyCode);
        Add("sort", f.SortBy == "Price" ? (f.SortDescending == true ? "PriceDesc" : "Price") : null);
        Add("placeText", f.PlaceText);
        Add("locationId", f.LocationId);
        Add("propertyTypeId", f.PropertyTypeId);
        Add("floorFrom", f.FloorFrom);
        Add("floorTo", f.FloorTo);
        Add("floorMode", f.FloorMode);
        return parts.Count == 0 ? "/properties" : "/properties?" + string.Join('&', parts);
    }

    /// <summary>
    /// False when the search page cannot express part of the filter (rooms, area, elevator, balcony, parking, an area
    /// sort): it then shows more listings than the assistant's answer, and the client says so.
    /// </summary>
    public static bool SearchUrlCovers(AiUnderstoodFilter f) =>
        f.MinRooms is null && f.MaxRooms is null && f.MinArea is null && f.MaxArea is null &&
        f.HasElevator is null && f.HasBalcony is null && f.HasParkingSpace is null &&
        f.SortBy is null or "Price" or "CreatedAt";

    private async Task<(int? LocationId, string? Label, string? PlaceText)> ResolvePlaceAsync(
        AiIntent intent, string language, CancellationToken ct)
    {
        // At most four catalog lookups per message, most likely words first.
        foreach (var candidate in intent.PlaceCandidates.Take(4))
        {
            var normalized = LocationTextNormalizer.NormalizeCore(candidate);
            if (normalized.Length < 3) continue;

            var result = await _locations.SearchAsync(candidate, parentId: null, types: null, CountryCode, limit: 5, ct);
            var match = result.Items.FirstOrDefault(item => NamesOf(item).Any(n => n == normalized))
                        ?? result.Items.FirstOrDefault(item => normalized.Length >= 4 && NamesOf(item).Any(n => n.StartsWith(normalized, StringComparison.Ordinal)));
            if (match is not null)
                return (match.Id, LabelOf(match, language), null);
        }

        // A word after "in"/"في" that is not in the catalog is still most likely a street or an area: search it as
        // text (every word must appear in the listing). Unmarked leftovers are not used, to avoid empty results.
        if (intent.PlaceMarked && intent.PlaceCandidates.Count > 0)
            return (null, null, intent.PlaceCandidates[0]);

        return (null, null, null);
    }

    private static IEnumerable<string> NamesOf(LocationDto location) =>
        new[] { location.OfficialName, location.NameAr, location.NameEn, location.NameDe, location.NameTr }
            .Select(LocationTextNormalizer.NormalizeCore)
            .Where(n => n.Length > 0);

    public static string LabelOf(LocationDto location, string language)
    {
        var name = language switch
        {
            "ar" => location.NameAr,
            "de" => location.NameDe ?? location.NameEn,
            "tr" => location.NameTr ?? location.NameEn,
            _ => location.NameEn
        };
        if (string.IsNullOrWhiteSpace(name)) name = location.OfficialName;

        var parent = location.Path.Count >= 2 ? location.Path[^2] : null;
        if (parent is null) return name;

        var parentName = language switch
        {
            "ar" => parent.NameAr,
            "de" => parent.NameDe ?? parent.NameEn,
            "tr" => parent.NameTr ?? parent.NameEn,
            _ => parent.NameEn
        };
        if (string.IsNullOrWhiteSpace(parentName) || string.Equals(parent.Type, "Country", StringComparison.OrdinalIgnoreCase))
            return name;
        var separator = language == "ar" ? "، " : ", ";
        return name + separator + parentName;
    }

    private async Task<int?> ResolvePropertyTypeAsync(string? code, CancellationToken ct)
    {
        if (code is null) return null;
        var catalog = await _lookups.GetPropertyTypeCatalogAsync(ct);
        return catalog.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private static (T? Min, T? Max) Order<T>(T? min, T? max) where T : struct, IComparable<T>
        => min is { } a && max is { } b && a.CompareTo(b) > 0 ? (b, a) : (min, max);

    private static int? Clamp(int? value, int min, int max) => value is null ? null : Math.Clamp(value.Value, min, max);

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
