using FluentValidation;
using HudhudNestApi.Application.Common.Validation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Valuation.DTOs;
using HudhudNestApi.Application.Valuation.Interfaces;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.Pricing;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Pricing;
using HudhudNestApi.Domain.Valuation.Entities;
using HudhudNestApi.Domain.Valuation.Enums;

namespace HudhudNestApi.Application.Valuation.Commands.CreateValuationInquiry;

/// <summary>
/// Stage 7 — the orchestration this module has been missing since Stage 2: the actual
/// "customer submits a valuation request" entry point that creates and persists a
/// ValuationInquiry, runs the Fast Path (Stage 3) against it, and — only when the Fast Path
/// alone did not already answer the request in full — runs office matching (Stage 4) and
/// persists the resulting invitations (Stage 5's own repository surface).
///
/// This was flagged as an explicit, deliberately-deferred gap in every completion report from
/// Stage 4 onward ("no command/controller yet creates and persists a ValuationInquiry from a
/// live request"). Stage 7 (Customer UI) is where that stops being deferrable: a customer-
/// facing UI has nothing to submit to without it.
///
/// The automatic estimate is the area price statistics (GetPriceEstimateQuery, the same numbers as
/// GET /api/price-estimates): price per m² in one currency, duplicates and outliers removed, a minimum sample from
/// several owners, a confidence level and the data dates. It replaced the old comparable-listings fast path, which
/// averaged raw asking prices across currencies and area units and called three of them a complete valuation.
///
/// RequesterId is nullable and resolved by the caller (the Controller) from the auth token —
/// null for an anonymous visitor, exactly like ValuationInquiry.RequesterId's own design.
/// </summary>
public sealed record CreateValuationInquiryCommand(
    Guid? RequesterId,
    int GovernorateId,
    int? DistrictId,
    int? NeighborhoodId,
    int? PropertyTypeId,
    decimal? Area,
    int? Rooms,
    ListingType RequestType,
    string? CurrencyCode = null,
    bool RequestOfficeOpinion = false) : IRequest<CreateValuationInquiryResultDto>;

public sealed class CreateValuationInquiryCommandValidator : AbstractValidator<CreateValuationInquiryCommand>
{
    public CreateValuationInquiryCommandValidator(
        ILocationHierarchyChecker locations, ICommonLookupService lookups)
    {
        // Field-presence/shape checks belong here; the finer domain invariants (child-requires-
        // parent for District/Neighborhood, positive Area/Rooms, etc.) are already enforced by
        // ValuationInquiry.Create itself and are not duplicated here.
        RuleFor(x => x.GovernorateId)
            .GreaterThan(0).WithMessage("لا يمكن إنشاء طلب تقييم بلا محافظة.");

        // Sale or rent only: the estimate is a sale price or a monthly rent, and "both" matched almost no listing.
        RuleFor(x => x.RequestType)
            .Must(t => t is ListingType.ForSale or ListingType.ForRent)
            .WithMessage("نوع الطلب يجب أن يكون بيعاً أو إيجاراً.");

        // Without a type and a size the estimate would mix villas, flats and land of any size.
        RuleFor(x => x.PropertyTypeId)
            .NotNull().WithMessage("نوع العقار مطلوب.");

        RuleFor(x => x.Area)
            .NotNull().WithMessage("المساحة مطلوبة.")
            .GreaterThan(0).WithMessage("المساحة يجب أن تكون أكبر من صفر.")
            .LessThanOrEqualTo(100_000).WithMessage("المساحة أكبر من الحد المسموح.");

        RuleFor(x => x.CurrencyCode)
            .Must(SearchCurrencies.IsSupported).WithMessage(SearchCurrencies.UnsupportedMessage)
            .When(x => !string.IsNullOrWhiteSpace(x.CurrencyCode));

        // The ids come from an anonymous caller. Unknown ones passed this validator and failed at
        // the foreign key as a 500, and area/rooms had no upper bound (QA Phase 11, P11-D02).
        // The check also rejects a district or neighborhood that belongs to another governorate.
        RuleFor(x => x)
            .MustAsync((x, ct) => locations.IsConsistentAsync(x.GovernorateId, x.DistrictId, x.NeighborhoodId, ct))
            .When(x => x.GovernorateId > 0)
            .WithName("Location")
            .WithMessage("الموقع المحدد غير صحيح.");

        RuleFor(x => x.PropertyTypeId)
            .MustAsync(async (id, ct) => (await lookups.GetPropertyTypeCatalogAsync(ct)).Any(t => t.Id == id))
            .When(x => x.PropertyTypeId is > 0)
            .WithMessage("نوع العقار غير معروف.");

        RuleFor(x => x.Rooms)
            .InclusiveBetween(1, 50)
            .When(x => x.Rooms.HasValue);
    }
}

public sealed class CreateValuationInquiryCommandHandler
    : IRequestHandler<CreateValuationInquiryCommand, CreateValuationInquiryResultDto>
{
    private readonly IValuationInquiryRepository _inquiries;
    private readonly IValuationOfficeInvitationRepository _invitations;
    private readonly IOfficeMatchingService _officeMatching;
    private readonly IMediator _mediator;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly ILogger<CreateValuationInquiryCommandHandler> _logger;
    private readonly ValuationOptions _options;
    private readonly INotificationService _notifications;

    public CreateValuationInquiryCommandHandler(
        IValuationInquiryRepository inquiries,
        IValuationOfficeInvitationRepository invitations,
        IOfficeMatchingService officeMatching,
        IMediator mediator,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        ILogger<CreateValuationInquiryCommandHandler> logger,
        IOptions<ValuationOptions> options,
        INotificationService notifications)
    {
        _notifications = notifications;
        _options = options.Value;
        _inquiries = inquiries;
        _invitations = invitations;
        _officeMatching = officeMatching;
        _mediator = mediator;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
    }

    public async Task<CreateValuationInquiryResultDto> Handle(
        CreateValuationInquiryCommand request,
        CancellationToken ct)
    {
        // Remediation L1 — TimeProvider, not DateTime.UtcNow directly; see
        // SubmitOfficeResponseCommandHandler's own comment on this same change for why.
        var now = _clock.GetUtcNow().UtcDateTime;

        var inquiry = ValuationInquiry.Create(
            governorateId: request.GovernorateId,
            requestType: request.RequestType,
            utcNow: now,
            requesterId: request.RequesterId,
            propertyTypeId: request.PropertyTypeId,
            area: request.Area,
            rooms: request.Rooms,
            districtId: request.DistrictId,
            neighborhoodId: request.NeighborhoodId);

        await _inquiries.AddAsync(inquiry, ct);

        // Nested mediator dispatch instead of a second copy of the estimate rules — the one deliberate exception to
        // this codebase's "handlers never call other handlers" convention, chosen because two diverging estimate
        // methods is the worse outcome (that is exactly what the old fast path was).
        var estimate = await _mediator.Send(
            new GetPriceEstimateQuery(
                Kind: inquiry.RequestType == ListingType.ForRent ? PriceKind.Rent : PriceKind.Sale,
                GovernorateId: inquiry.GovernorateId,
                DistrictId: inquiry.DistrictId,
                PropertyTypeId: inquiry.PropertyTypeId,
                AreaSqm: inquiry.Area!.Value,
                CurrencyCode: request.CurrencyCode),
            ct);

        var requiresOffice = !estimate.Available;

        var result = new CreateValuationInquiryResultDto
        {
            InquiryId = inquiry.Id,
            ExpiresAt = inquiry.ExpiresAt,
            Estimate = estimate,
            FastPath = ToLegacyFastPath(inquiry.Id, estimate, requiresOffice),
            RequiresOfficeValuation = requiresOffice,
            OfficePathAvailable = _options.OfficePathEnabled && inquiry.RequesterId.HasValue,
        };

        // Local offices know their area even where too few listings exist for an estimate, so they are asked whenever
        // there is no estimate, and also when the customer asks for their opinion next to one. Only for a signed-in
        // customer: an office answer is delivered to an account, and a guest would never see it.
        var askOffices = _options.OfficePathEnabled
            && inquiry.RequesterId.HasValue
            && (!estimate.Available || request.RequestOfficeOpinion);

        IReadOnlyList<OfficeMatch> invited = [];

        if (askOffices)
        {
            if (estimate.Available)
                inquiry.MarkMatchedFromListings(now);

            inquiry.MarkAwaitingOfficeResponses(now);

            var officeMatch = await _officeMatching.MatchOfficesAsync(
                inquiry.Id, inquiry.GovernorateId, inquiry.DistrictId, inquiry.NeighborhoodId, now, ct);

            invited = officeMatch.SelectedOffices;

            if (invited.Count > 0)
            {
                await _invitations.AddRangeAsync(invited.Select(o => o.Invitation), ct);
            }
            else if (estimate.Available)
            {
                // No office anywhere near: the estimate is the whole answer, so the request is done now
                // instead of waiting 24h for replies nobody was asked for.
                inquiry.MarkCompleted(now);
                inquiry.MarkResultReadyNotified(now);
            }
            else
            {
                inquiry.Expire(now);
                inquiry.MarkExpiryNotified(now);
            }

            result.OfficesRequested = invited.Count > 0;
            result.OfficeMatchCount = officeMatch.Count;
            result.HasMinimumOfficeCoverage = officeMatch.HasMinimumCoverage;
            result.InsufficientOfficeCoverage = officeMatch.InsufficientOfficeCoverage;

            // Nearby-Governorate disclosure rule.
            result.MatchedNeighboringGovernorate = invited
                .Any(o => o.MatchLevel == ValuationMatchLevel.GovernorateNeighboring);
        }
        else if (estimate.Available)
        {
            // The estimate answered the request; nothing else will ever move it forward, so it finishes here
            // rather than sitting open for 24h only to be swept and "expired".
            inquiry.MarkMatchedFromListings(now);
            inquiry.MarkCompleted(now);

            // The customer is reading the result on screen right now. Without this stamp the SLA sweep's
            // "result ready" retry would later notify them that offices had answered a request none were asked about.
            inquiry.MarkResultReadyNotified(now);
        }
        else
        {
            // No estimate and no office can answer (offices switched off, or a guest whom an answer could not
            // reach): the customer has already been told, so close the request now instead of leaving it to
            // expire in 24h with a notification about answers that were never requested.
            inquiry.Expire(now);
            inquiry.MarkExpiryNotified(now);
        }

        result.Status = inquiry.Status;

        await _unitOfWork.SaveChangesAsync(ct);

        // Told only after the invitations are saved. Best-effort: a failed notification must not undo a request
        // the customer has already been told was sent; the office still sees it in its inbox.
        foreach (var office in invited)
        {
            try
            {
                await _notifications.NotifyValuationOfficeInvitedAsync(
                    office.OwnerUserId, office.Invitation.Id, inquiry.Id, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to notify an office about a valuation invitation. InvitationId={InvitationId}",
                    office.Invitation.Id);
            }
        }

        _logger.LogInformation(
            "Valuation inquiry created. InquiryId={InquiryId}, Status={Status}, EstimateAvailable={EstimateAvailable}, EstimateReason={EstimateReason}, OfficeMatchCount={OfficeMatchCount}",
            inquiry.Id,
            inquiry.Status,
            estimate.Available,
            estimate.Reason,
            result.OfficeMatchCount);

        return result;
    }

    /// <summary>The estimate in the response shape app versions released before <c>Estimate</c> still read.</summary>
    public static ComparableListingsResult ToLegacyFastPath(Guid inquiryId, PriceEstimateDto estimate, bool requiresOffice) =>
        new()
        {
            InquiryId = inquiryId,
            HasComparableListings = estimate.Available,
            ComparableCount = estimate.Available ? estimate.SampleCount : 0,
            MinPrice = estimate.Low,
            MaxPrice = estimate.High,
            AveragePrice = estimate.Mid,
            MedianPrice = estimate.Mid,
            IsPreliminary = estimate.Available,
            RequiresOfficeValuation = requiresOffice,
            MatchLevel = estimate.Basis is nameof(EstimateBasis.DistrictAndType) or nameof(EstimateBasis.District)
                ? ValuationMatchLevel.District
                : ValuationMatchLevel.Governorate,
            Source = estimate.Available ? estimate.CurrencyCode : string.Empty,
        };
}
