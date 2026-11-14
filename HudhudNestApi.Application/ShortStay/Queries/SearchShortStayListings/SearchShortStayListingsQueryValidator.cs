using FluentValidation;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Domain.ShortStay;
using HudhudNestApi.Application.Properties.Validators;

namespace HudhudNestApi.Application.ShortStay.Queries.SearchShortStayListings;

public sealed class SearchShortStayListingsQueryValidator : AbstractValidator<SearchShortStayListingsQuery>
{
    public SearchShortStayListingsQueryValidator()
    {
        RuleFor(x => x.Filter.Page).GreaterThan(0);
        RuleFor(x => x.Filter.PageSize).InclusiveBetween(1, 100);

        RuleFor(x => x.Filter.MinPrice)
            .GreaterThanOrEqualTo(0)
            .When(x => x.Filter.MinPrice.HasValue);

        RuleFor(x => x.Filter.MaxPrice)
            .GreaterThanOrEqualTo(0)
            .When(x => x.Filter.MaxPrice.HasValue);

        // QA Phase 9 (P9-D07): NUL in a text parameter makes PostgreSQL fail with a 500 on this anonymous endpoint.
        RuleFor(x => x.Filter.City)
            .MaximumLength(100)
            .Must(ListingSearchText.HasNoControlCharacters)
            .WithMessage("City contains an invalid character.")
            .When(x => x.Filter.City is not null);

        RuleFor(x => x.Filter.SearchTerm)
            .MaximumLength(200)
            .Must(ListingSearchText.HasNoControlCharacters)
            .WithMessage("SearchTerm contains an invalid character.")
            .When(x => x.Filter.SearchTerm is not null);

        // S15: "0 guests" and negative numbers used to be accepted and ignored, so the page showed everything.
        RuleFor(x => x.Filter.Guests).InclusiveBetween(1, 100).When(x => x.Filter.Guests.HasValue);
        RuleFor(x => x.Filter.MinBedrooms).InclusiveBetween(0, 50).When(x => x.Filter.MinBedrooms.HasValue);

        RuleFor(x => x.Filter.AmenityIds)
            .Must(ids => ids!.Count <= 20)
            .WithMessage("At most 20 amenities can be required.")
            .When(x => x.Filter.AmenityIds is not null);

        RuleFor(x => x.Filter.CurrencyCode)
            .Length(3)
            .Must(SearchCurrencies.IsSupported)
            .WithMessage(SearchCurrencies.UnsupportedMessage)
            .When(x => !string.IsNullOrWhiteSpace(x.Filter.CurrencyCode));

        RuleFor(x => x.Filter.SortBy)
            .Must(sort => string.Equals(sort, ShortStayListingSearchFilter.PriceSortKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sort, ShortStayListingSearchFilter.NewestSortKey, StringComparison.OrdinalIgnoreCase))
            .WithMessage("SortBy must be 'newest' or 'price'.")
            .When(x => !string.IsNullOrWhiteSpace(x.Filter.SortBy));

        // QA Phase 9 (P9-D10): impossible or one-sided dates used to be ignored silently, so a search for
        // 2020 or a reversed range returned every listing as if it were free. A date search needs both
        // ends, the end after the start, a start that is not in the past (yesterday is tolerated for
        // callers in time zones ahead of UTC) and a range of at most one year, like a booking.
        RuleFor(x => x.Filter)
            .Must(filter => filter.CheckIn.HasValue == filter.CheckOut.HasValue)
            .WithMessage("CheckIn and CheckOut must be given together.")
            .WithName("Filter.CheckOut");

        RuleFor(x => x.Filter)
            .Must(filter => !filter.CheckIn.HasValue || !filter.CheckOut.HasValue || filter.CheckOut > filter.CheckIn)
            .WithMessage("CheckOut must be after CheckIn.")
            .WithName("Filter.CheckOut");

        RuleFor(x => x.Filter)
            .Must(filter => !filter.CheckIn.HasValue || filter.CheckIn >= ShortStayBookingPolicy.LocalToday().AddDays(-1))
            .WithMessage("CheckIn cannot be in the past.")
            .WithName("Filter.CheckIn");

        // A booking cannot start further ahead than MaxAdvanceDays, so a search for later dates can never succeed.
        RuleFor(x => x.Filter)
            .Must(filter => !filter.CheckIn.HasValue
                || filter.CheckIn.Value <= ShortStayBookingPolicy.LocalToday().AddDays(ShortStayBookingPolicy.MaxAdvanceDays))
            .WithMessage("CheckIn is too far in the future.")
            .WithName("Filter.CheckIn");

        RuleFor(x => x.Filter)
            .Must(filter => !filter.CheckIn.HasValue || !filter.CheckOut.HasValue
                || filter.CheckOut.Value.DayNumber - filter.CheckIn.Value.DayNumber <= 366)
            .WithMessage("The date range cannot exceed 366 nights.")
            .WithName("Filter.CheckOut");

        RuleFor(x => x.Filter)
            .Must(filter =>
                !filter.MinPrice.HasValue ||
                !filter.MaxPrice.HasValue ||
                filter.MinPrice <= filter.MaxPrice)
            .WithMessage("MinPrice must be less than or equal to MaxPrice.");
    }
}
