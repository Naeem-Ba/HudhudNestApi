using FluentValidation;
using HudhudNestApi.Application.Common.Validation;
using HudhudNestApi.Domain.Lookups.Constants;
using HudhudNestApi.Application.Listings.Commands.UpdateProperty;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Listings.Validators;

public sealed class UpdatePropertyCommandValidator
    : AbstractValidator<UpdatePropertyCommand>
{
    private static readonly HashSet<string> ValidCountryCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "DE", "SY", "US", "GB", "FR", "AE", "SA", "TR", "EG", "JO", "LB"
    };


    public UpdatePropertyCommandValidator()
    {
        RuleFor(command => command.PropertyId)
            .NotEmpty();

        RuleFor(command => command.RequestingUserId)
            .NotEmpty();

        RuleFor(command => command.Title)
            .NotEmpty()
            .MaximumLength(200)
            .NoNulCharacters()
            .When(command => command.Title is not null);

        RuleFor(command => command.Description)
            .NotEmpty()
            .MaximumLength(5000)
            .NoNulCharacters()
            .When(command => command.Description is not null);

        RuleFor(command => command.Street)
            .MaximumLength(300)
            .NoNulCharacters()
            .When(command => command.Street is not null);

        RuleFor(command => command.City)
            .NotEmpty()
            .MaximumLength(150)
            .NoNulCharacters()
            .When(command => command.City is not null);

        RuleFor(command => command.Region)
            .MaximumLength(150)
            .NoNulCharacters()
            .When(command => command.Region is not null);

        RuleFor(command => command.CountryCode)
            .Length(2)
            .Must(countryCode => countryCode is not null && ValidCountryCodes.Contains(countryCode))
            .WithMessage("Invalid ISO 3166-1 country code.")
            .When(command => command.CountryCode is not null);

        RuleFor(command => command.PostalCode)
            .MaximumLength(20)
            .NoNulCharacters()
            .When(command => command.PostalCode is not null);

        RuleFor(command => command.DistrictText)
            .MaximumLength(150)
            .NoNulCharacters()
            .When(command => command.DistrictText is not null);

        RuleFor(command => command.NeighborhoodText)
            .MaximumLength(150)
            .NoNulCharacters()
            .When(command => command.NeighborhoodText is not null);

        RuleFor(command => command.CurrencyCode)
            .Length(3)
            .Must(currencyCode => MarketCurrencies.IsSupported(currencyCode))
            .WithMessage("Invalid ISO 4217 currency code.")
            .When(command => command.CurrencyCode is not null);

        RuleFor(command => command.Latitude)
            .InclusiveBetween(-90, 90)
            .When(command => command.Latitude.HasValue);

        RuleFor(command => command.Longitude)
            .InclusiveBetween(-180, 180)
            .When(command => command.Longitude.HasValue);

        RuleFor(command => command)
            .Must(command => command.Latitude.HasValue == command.Longitude.HasValue)
            .WithMessage("Both Latitude and Longitude must be provided together, or neither.")
            .When(command => command.Latitude.HasValue || command.Longitude.HasValue);

        RuleFor(command => command).NotNullIsland(c => c.Latitude, c => c.Longitude);
        RuleFor(command => command.AvailableFrom).WithinAvailabilityRange();

        RuleFor(command => command.ColdRent)
            .GreaterThan(0)
            .When(command => command.ColdRent.HasValue);

        RuleFor(command => command.WarmRent)
            .GreaterThan(0)
            .When(command => command.WarmRent.HasValue);

        RuleFor(command => command.PurchasePrice)
            .GreaterThan(0)
            .When(command => command.PurchasePrice.HasValue);

        RuleFor(command => command.ColdRent).WithinMoneyRange();
        RuleFor(command => command.WarmRent).WithinMoneyRange();
        RuleFor(command => command.PurchasePrice).WithinMoneyRange();
        RuleFor(command => command.Deposit).WithinMoneyRange();
        RuleFor(command => command.AdditionalCosts).WithinMoneyRange();
        RuleFor(command => command.Area).WithinAreaRange();

        RuleFor(command => command)
            .Must(command =>
                !command.WarmRent.HasValue ||
                !command.ColdRent.HasValue ||
                command.WarmRent >= command.ColdRent)
            .WithMessage("WarmRent must be greater than or equal to ColdRent.");

        RuleFor(command => command.Deposit)
            .GreaterThanOrEqualTo(0)
            .When(command => command.Deposit.HasValue);

        RuleFor(command => command.AdditionalCosts)
            .GreaterThanOrEqualTo(0)
            .When(command => command.AdditionalCosts.HasValue);

        RuleFor(command => command.Rooms)
            .InclusiveBetween(1, 50)
            .When(command => command.Rooms.HasValue);

        // Area >10 only makes sense in square meters — see
        // CreatePropertyCommandValidator for the same rule and its rationale.
        // AreaUnit isn't itself required here (partial-update — omitting it
        // just leaves the property's existing unit unchanged).
        RuleFor(command => command.Area)
            .GreaterThan(10)
            .When(command => command.Area.HasValue &&
                (command.AreaUnit is null || command.AreaUnit == AreaUnit.SquareMeter));

        RuleFor(command => command.Area)
            .GreaterThan(0)
            .When(command => command.Area.HasValue &&
                command.AreaUnit is not null && command.AreaUnit != AreaUnit.SquareMeter);

        RuleFor(command => command.AreaUnit)
            .IsInEnum()
            .When(command => command.AreaUnit.HasValue);

        RuleFor(command => command.LegalStatus)
            .IsInEnum()
            .When(command => command.LegalStatus.HasValue);

        RuleFor(command => command.FurnishingStatus)
            .IsInEnum()
            .When(command => command.FurnishingStatus.HasValue);

        // The JSON enum converter also accepts numbers, so {"status": 99} reached the database and hid
        // the listing under a status nothing knows (listing status control, 2026-11-18).
        RuleFor(command => command.Status)
            .IsInEnum()
            .When(command => command.Status.HasValue);

        RuleFor(command => command.RentalDurationType)
            .IsInEnum()
            .When(command => command.RentalDurationType.HasValue);

        // This command has no ListingType (it's immutable after creation, set
        // only by CreatePropertyCommand), so "required for Rent/Sale" can't be
        // expressed here the same way it is on create — only the structural
        // invariant (end after start) applies to a partial update.
        RuleFor(command => command)
            .Must(command => !command.RentalStartDate.HasValue || !command.RentalEndDate.HasValue
                              || command.RentalEndDate.Value > command.RentalStartDate.Value)
            .WithMessage("Rental end date must be after the start date.");

        // P18-D08: bounded like the create validator (was unbounded).
        RuleFor(command => command.Floor)
            .InclusiveBetween(0, 200)
            .When(command => command.Floor.HasValue);

        RuleFor(command => command.TotalFloors)
            .GreaterThanOrEqualTo(1)
            .When(command => command.TotalFloors.HasValue);

        RuleFor(command => command)
            .Must(command =>
                !command.Floor.HasValue ||
                !command.TotalFloors.HasValue ||
                command.Floor <= command.TotalFloors)
            .WithMessage(
                "Floor cannot be greater than TotalFloors.");

        RuleFor(command => command.ClearFields)
            .Must(fields => fields!.Count <= UpdatePropertyCommand.ClearableFields.Count
                            && fields.All(f => f is not null && UpdatePropertyCommand.ClearableFields.Contains(f)))
            .WithMessage("ClearFields may only name: " + string.Join(", ", UpdatePropertyCommand.ClearableFields) + ".")
            .When(command => command.ClearFields is not null);

        // Sending a value and asking to empty the same field is a client bug; refuse it rather than guess.
        RuleFor(command => command)
            .Must(command => !(command.Clears(nameof(command.Deposit)) && command.Deposit.HasValue)
                             && !(command.Clears(nameof(command.AdditionalCosts)) && command.AdditionalCosts.HasValue)
                             && !(command.Clears(nameof(command.Floor)) && command.Floor.HasValue)
                             && !(command.Clears(nameof(command.TotalFloors)) && command.TotalFloors.HasValue)
                             && !(command.Clears(nameof(command.AvailableFrom)) && command.AvailableFrom.HasValue)
                             && !(command.Clears(nameof(command.RentalStartDate)) && command.RentalStartDate.HasValue)
                             && !(command.Clears(nameof(command.RentalEndDate)) && command.RentalEndDate.HasValue)
                             && !(command.Clears(nameof(command.RentalDurationType)) && command.RentalDurationType.HasValue))
            .WithName("ClearFields")
            .WithMessage("A field cannot be given a value and cleared in the same request.");
    }
}
