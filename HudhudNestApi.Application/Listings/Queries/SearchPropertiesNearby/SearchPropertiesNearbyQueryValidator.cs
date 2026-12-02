using FluentValidation;

using HudhudNestApi.Application.Properties.Validators;

namespace HudhudNestApi.Application.Listings.Queries.SearchPropertiesNearby;

public sealed class SearchPropertiesNearbyQueryValidator
    : AbstractValidator<SearchPropertiesNearbyQuery>
{
    public SearchPropertiesNearbyQueryValidator()
    {
        RuleFor(x => x.Filter).NotNull();

        When(x => x.Filter is not null, () =>
        {
            // A request with no coordinates used to bind 0,0 and answer 200 with an empty list,
            // which reads as "no listings near you". Say what is missing instead (QA Phase 7, P7-D07).
            RuleFor(x => x.Filter.Latitude)
                .NotNull()
                .WithMessage("Latitude is required.")
                .InclusiveBetween(-90m, 90m)
                .WithMessage("Latitude must be between -90 and 90.");

            RuleFor(x => x.Filter.Longitude)
                .NotNull()
                .WithMessage("Longitude is required.")
                .InclusiveBetween(-180m, 180m)
                .WithMessage("Longitude must be between -180 and 180.");

            RuleFor(x => x.Filter.RadiusKm)
                .GreaterThan(0m)
                .LessThanOrEqualTo(50m)
                .WithMessage("RadiusKm must be greater than 0 and less than or equal to 50.");

            RuleFor(x => x.Filter.Page)
                .GreaterThanOrEqualTo(1);

            RuleFor(x => x.Filter.PageSize)
                .InclusiveBetween(1, 100);

            RuleFor(x => x.Filter)
                .Must(filter => filter.Page * filter.PageSize <= 1000)
                .WithMessage("Geo search cannot request more than 1000 skipped/returned rows. Reduce Page or PageSize.");

            RuleFor(x => x.Filter.CountryCode)
                .Length(2)
                .When(x => !string.IsNullOrWhiteSpace(x.Filter.CountryCode));

            RuleFor(x => x.Filter.CurrencyCode)
                .Length(3)
                .When(x => !string.IsNullOrWhiteSpace(x.Filter.CurrencyCode));

            RuleFor(x => x.Filter.MinPrice)
                .GreaterThanOrEqualTo(0)
                .When(x => x.Filter.MinPrice.HasValue);

            RuleFor(x => x.Filter.MaxPrice)
                .GreaterThanOrEqualTo(0)
                .When(x => x.Filter.MaxPrice.HasValue);

            RuleFor(x => x.Filter)
                .Must(filter => !filter.MinPrice.HasValue ||
                                !filter.MaxPrice.HasValue ||
                                filter.MinPrice <= filter.MaxPrice)
                .WithMessage("MinPrice must be less than or equal to MaxPrice.");

            RuleFor(x => x.Filter)
                .Must(filter => !filter.MinRooms.HasValue ||
                                !filter.MaxRooms.HasValue ||
                                filter.MinRooms <= filter.MaxRooms)
                .WithMessage("MinRooms must be less than or equal to MaxRooms.");

            RuleFor(x => x.Filter.FloorFrom)
                .InclusiveBetween(0, HudhudNestApi.Application.Properties.Validators.PropertyFilterDtoValidator.MaxFloor)
                .When(x => x.Filter.FloorFrom.HasValue);

            RuleFor(x => x.Filter.FloorTo)
                .InclusiveBetween(0, HudhudNestApi.Application.Properties.Validators.PropertyFilterDtoValidator.MaxFloor)
                .When(x => x.Filter.FloorTo.HasValue);

            RuleFor(x => x.Filter)
                .Must(filter => !filter.FloorFrom.HasValue ||
                                !filter.FloorTo.HasValue ||
                                filter.FloorFrom <= filter.FloorTo)
                .WithMessage("FloorFrom must be less than or equal to FloorTo.");

            RuleFor(x => x.Filter)
                .Must(filter => !filter.MinArea.HasValue ||
                                !filter.MaxArea.HasValue ||
                                filter.MinArea <= filter.MaxArea)
                .WithMessage("MinArea must be less than or equal to MaxArea.");

            // PostgreSQL text cannot hold NUL; a %00 in a query string used to reach the database and answer 500.
            RuleFor(x => x.Filter.City)
                .Must(ListingSearchText.HasNoControlCharacters)
                .WithMessage("City contains characters that are not allowed.");

            RuleFor(x => x.Filter.Region)
                .Must(ListingSearchText.HasNoControlCharacters)
                .WithMessage("Region contains characters that are not allowed.");

            RuleFor(x => x.Filter.SearchTerm)
                .MaximumLength(200)
                .Must(ListingSearchText.HasNoControlCharacters)
                .WithMessage("SearchTerm contains characters that are not allowed or is too long.");

            RuleFor(x => x.Filter.PlaceText)
                .MaximumLength(200)
                .Must(ListingSearchText.HasNoControlCharacters)
                .WithMessage("PlaceText contains characters that are not allowed or is too long.");

            RuleFor(x => x.Filter.LocationId)
                .GreaterThan(0)
                .When(x => x.Filter.LocationId.HasValue);

            RuleFor(x => x.Filter.AmenityIds)
                .Must(ids => ids is null || ids.Count <= 40)
                .WithMessage("AmenityIds can hold at most 40 values.");

            RuleFor(x => x.Filter)
                .Must(filter => HudhudNestApi.Application.Properties.ListingDateWindow.Validate(filter) is null)
                .OverridePropertyName("DatePreset")
                .WithMessage(x => HudhudNestApi.Application.Properties.ListingDateWindow.Validate(x.Filter) ?? "Invalid date filter.");
        });
    }
}

