using FluentValidation;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.Properties;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Properties.Validators;

public sealed class PropertyFilterDtoValidator
    : AbstractValidator<PropertyFilterDto>
{
    private static readonly string[] AllowedSortColumns =
    [
        "CreatedAt",
        // Flat order by the listing date chosen with DateBasis (SortDescending=false: oldest first).
        "Date",
        "PurchasePrice",
        "ColdRent",
        "Area",
        // Cheapest/most expensive across currencies; needs a sale or rent type (see rule below).
        "Price"
    ];

    /// <summary>
    /// Deepest row the public list will page to (page x page size). Offset paging reads and
    /// discards every skipped row, so an unbounded page number is both a cost lever for abuse
    /// and, at int.MaxValue, an arithmetic overflow that used to answer 500 (QA Phase 7, P7-D03).
    /// Sites such as Google and Zillow cap result depth the same way; narrowing the filters is
    /// the way to reach row 10,001.
    /// </summary>
    public const int MaxResultDepth = 10_000;

    /// <summary>The floors a listing can have (CreatePropertyCommandValidator: 0..200; there are no basements).</summary>
    public const int MaxFloor = 200;

    public PropertyFilterDtoValidator()
    {
        RuleFor(x => x.LocationId)
            .GreaterThan(0)
            .When(x => x.LocationId.HasValue);

        RuleFor(filter => filter.Page)
            .GreaterThanOrEqualTo(1);

        RuleFor(filter => filter.PageSize)
            .InclusiveBetween(1, 100);

        RuleFor(filter => filter)
            .Must(filter => (long)filter.Page * filter.PageSize <= MaxResultDepth)
            .OverridePropertyName("Page")
            .WithMessage($"Page is beyond the first {MaxResultDepth} results; narrow the search instead.")
            .When(filter => filter.Page >= 1 && filter.PageSize is >= 1 and <= 100);

        RuleFor(filter => filter.InterestGovernorateIds)
            .Must(raw => PropertyFilterDto.TryParseInterestGovernorateIds(raw, out _))
            .WithMessage($"InterestGovernorateIds must be at most {PropertyFilterDto.MaxInterestGovernorates} positive whole numbers separated by commas.")
            .When(filter => !string.IsNullOrWhiteSpace(filter.InterestGovernorateIds));

        RuleFor(filter => filter.SearchTerm)
            .MaximumLength(200)
            .When(filter =>
                !string.IsNullOrWhiteSpace(filter.SearchTerm));

        RuleFor(filter => filter.SearchTerm)
            .Must(ListingSearchText.HasNoControlCharacters)
            .WithMessage("SearchTerm contains characters that are not allowed.");

        RuleFor(filter => filter.PlaceText)
            .MaximumLength(200)
            .When(filter => !string.IsNullOrWhiteSpace(filter.PlaceText));

        RuleFor(filter => filter.PlaceText)
            .Must(ListingSearchText.HasNoControlCharacters)
            .WithMessage("PlaceText contains characters that are not allowed.");

        RuleFor(filter => filter.City)
            .Must(ListingSearchText.HasNoControlCharacters)
            .WithMessage("City contains characters that are not allowed.");

        RuleFor(filter => filter.Region)
            .Must(ListingSearchText.HasNoControlCharacters)
            .WithMessage("Region contains characters that are not allowed.");

        RuleFor(filter => filter.CountryCode)
            .Length(2)
            .When(filter =>
                !string.IsNullOrWhiteSpace(filter.CountryCode));

        RuleFor(filter => filter.CurrencyCode)
            .Length(3)
            .When(filter =>
                !string.IsNullOrWhiteSpace(filter.CurrencyCode));

        RuleFor(filter => filter.CurrencyCode)
            .Must(SearchCurrencies.IsSupported)
            .WithMessage(SearchCurrencies.UnsupportedMessage)
            .When(filter =>
                !string.IsNullOrWhiteSpace(filter.CurrencyCode) && filter.CurrencyCode!.Trim().Length == 3);

        RuleFor(filter => filter.MinPrice)
            .GreaterThanOrEqualTo(0)
            .When(filter => filter.MinPrice.HasValue);

        RuleFor(filter => filter.MaxPrice)
            .GreaterThanOrEqualTo(0)
            .When(filter => filter.MaxPrice.HasValue);

        RuleFor(filter => filter)
            .Must(filter =>
                !filter.MinPrice.HasValue ||
                !filter.MaxPrice.HasValue ||
                filter.MinPrice <= filter.MaxPrice)
            .WithMessage(
                "MinPrice must be less than or equal to MaxPrice.");

        RuleFor(filter => filter)
            .Must(filter => !filter.MinRooms.HasValue ||
                            !filter.MaxRooms.HasValue ||
                            filter.MinRooms <= filter.MaxRooms)
            .OverridePropertyName("MinRooms")
            .WithMessage("MinRooms must be less than or equal to MaxRooms.");

        RuleFor(filter => filter)
            .Must(filter => !filter.MinArea.HasValue ||
                            !filter.MaxArea.HasValue ||
                            filter.MinArea <= filter.MaxArea)
            .OverridePropertyName("MinArea")
            .WithMessage("MinArea must be less than or equal to MaxArea.");

        // Floor: the same domain as a listing's own floor (0 = ground floor, up to 200). A negative number is refused
        // rather than read as a basement, which the model does not have.
        RuleFor(filter => filter.FloorFrom)
            .InclusiveBetween(0, MaxFloor)
            .When(filter => filter.FloorFrom.HasValue);

        RuleFor(filter => filter.FloorTo)
            .InclusiveBetween(0, MaxFloor)
            .When(filter => filter.FloorTo.HasValue);

        RuleFor(filter => filter)
            .Must(filter => !filter.FloorFrom.HasValue ||
                            !filter.FloorTo.HasValue ||
                            filter.FloorFrom <= filter.FloorTo)
            .OverridePropertyName("FloorFrom")
            .WithMessage("FloorFrom must be less than or equal to FloorTo.");

        RuleFor(filter => filter.FloorMode)
            .IsInEnum()
            .When(filter => filter.FloorMode.HasValue);

        RuleFor(filter => filter)
            .Must(filter => !filter.FloorMode.HasValue || (!filter.FloorFrom.HasValue && !filter.FloorTo.HasValue))
            .OverridePropertyName("FloorMode")
            .WithMessage("FloorMode cannot be combined with FloorFrom or FloorTo.");

        // Sale prices and monthly rents are different quantities; ordering them in one list put
        // every sale first (and, descending, the listings with no price before everything) —
        // QA Phase 7, P7-D02. Browsing prices needs a side of the market, like every portal.
        RuleFor(filter => filter)
            .Must(filter => filter.ListingType is ListingType.ForSale or ListingType.ForRent)
            .OverridePropertyName("SortBy")
            .WithMessage("SortBy=Price requires ListingType ForSale or ForRent.")
            .When(filter => string.Equals(filter.SortBy, "Price", StringComparison.OrdinalIgnoreCase));

        RuleFor(filter => filter)
            .Must(filter => ListingDateWindow.Validate(filter) is null)
            .OverridePropertyName("DatePreset")
            .WithMessage(filter => ListingDateWindow.Validate(filter) ?? "Invalid date filter.");

        RuleFor(filter => filter.SortBy)
            .Must(sortBy => AllowedSortColumns.Contains(
                sortBy,
                StringComparer.OrdinalIgnoreCase))
            .WithMessage("SortBy is not supported.")
            .When(filter => !string.IsNullOrWhiteSpace(filter.SortBy));
    }
}
