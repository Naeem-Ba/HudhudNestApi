using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Plans.Interfaces;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Plans.Constants;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Application.Listings.ExtraListing;

/// <summary>
/// Buying ONE listing beyond the plan's limit. Product rule (2026-11-19): an owner on the free plan who already has the
/// plan's active listing may pay a small one-off fee to publish one more. Paid plans raise the limit through the plan
/// instead, and an office member's quota is the office's, so neither can buy this.
///
/// Like every paid thing here there is no gateway: recording a request grants nothing. An administrator confirms the money
/// arrived (AdminPaymentRequestService.ApproveExtraListingAsync) and only then may the owner create the listing, which spends
/// the permission (CreatePropertyCommandHandler).
/// </summary>
public sealed class ExtraListingService
{
    private readonly IAgencyRepository _agencies;
    private readonly IPlanRepository _plans;
    private readonly IListingQuotaPolicy _quotaPolicy;
    private readonly IActiveListingCounter _counter;
    private readonly IExtraListingRequestRepository _requests;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<ExtraListingService> _logger;

    public ExtraListingService(
        IAgencyRepository agencies,
        IPlanRepository plans,
        IListingQuotaPolicy quotaPolicy,
        IActiveListingCounter counter,
        IExtraListingRequestRepository requests,
        IUnitOfWork uow,
        ILogger<ExtraListingService> logger)
    {
        _agencies = agencies;
        _plans = plans;
        _quotaPolicy = quotaPolicy;
        _counter = counter;
        _requests = requests;
        _uow = uow;
        _logger = logger;
    }

    private static int ListingDays => (int)ListingLifecyclePolicy.PublicationPeriod.TotalDays;

    public async Task<ExtraListingStatusDto> GetStatusAsync(Guid userId, CancellationToken ct = default)
    {
        var account = await _agencies.GetUserAccountAsync(userId, ct)
            ?? throw new NotFoundException("User was not found.");

        var credits = await _requests.CountApprovedAsync(userId, ct);
        var pending = await _requests.GetPendingByUserAsync(userId, ct);
        var (blocked, active, limit) = await EvaluateAsync(account, ct);

        return new ExtraListingStatusDto(
            CanRequest: blocked is null && pending is null && credits == 0,
            BlockedCode: blocked,
            HasPendingRequest: pending is not null,
            PendingRequestId: pending?.Id,
            AvailableCredits: credits,
            PriceUsd: ListingLifecyclePolicy.ExtraListingFeeUsd,
            ListingDays: ListingDays,
            ActiveListings: active,
            Limit: limit);
    }

    /// <summary>Records what the owner owes for one more listing. Idempotent: a second call returns the same request.</summary>
    public async Task<ExtraListingQuoteDto> RequestAsync(Guid userId, CancellationToken ct = default)
    {
        var account = await _agencies.GetUserAccountAsync(userId, ct)
            ?? throw new NotFoundException("User was not found.");

        await _uow.BeginTransactionAsync(ct);
        try
        {
            // The same per-owner lock the listing creation takes, so a request and a creation cannot interleave.
            await _uow.AcquireAdvisoryLockAsync(ListingQuotaLock.ForOwner(userId), ct);

            var existing = await _requests.GetPendingByUserAsync(userId, ct);
            if (existing is not null)
            {
                await _uow.CommitTransactionAsync(ct);
                return ToQuote(existing, isExisting: true);
            }

            if (await _requests.CountApprovedAsync(userId, ct) > 0)
            {
                throw new ConflictException(
                    "لديك إعلان إضافي مدفوع لم تستخدمه بعد. أضف إعلانك الآن.",
                    ExtraListingCodes.HasRoom);
            }

            var (blocked, _, _) = await EvaluateAsync(account, ct);
            if (blocked is not null)
                throw new ConflictException(Describe(blocked), blocked);

            var request = ExtraListingRequest.Create(userId, ListingLifecyclePolicy.ExtraListingFeeUsd, DateTime.UtcNow);
            await _requests.AddAsync(request, ct);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);

            _logger.LogInformation(
                "Extra-listing request recorded as pending. UserId={UserId}, RequestId={RequestId}, AmountUsd={Amount}",
                userId, request.Id, request.AmountUsd);

            return ToQuote(request, isExisting: false);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
    }

    /// <summary>Null when the owner may buy one more listing; otherwise the stable reason code.</summary>
    private async Task<(string? Blocked, int Active, int Limit)> EvaluateAsync(UserAccount account, CancellationToken ct)
    {
        if (account.AgencyId is not null)
            return (ExtraListingCodes.OfficeMember, 0, 0);

        if (account.PlanId is not { } planId)
            return (ExtraListingCodes.NoPlan, 0, 0);

        var now = DateTime.UtcNow;
        if (account.HasActivePlanBenefits(now))
        {
            var plan = await _plans.GetByIdAsync(planId, ct);
            if (plan is null || !string.Equals(plan.Tier, PlanTiers.Free, StringComparison.OrdinalIgnoreCase))
                return (ExtraListingCodes.PaidPlan, 0, 0);
        }

        var limit = await _quotaPolicy.GetActiveListingLimitAsync(account, ct);
        var active = await _counter.CountActiveListingsByOwnerAsync(account.Id, ct);

        return active >= limit ? (null, active, limit) : (ExtraListingCodes.HasRoom, active, limit);
    }

    private static string Describe(string code) => code switch
    {
        ExtraListingCodes.OfficeMember => "حصة الإعلانات لمكتبكم تتبع خطة المكتب، فلا يمكن شراء إعلان إضافي.",
        ExtraListingCodes.PaidPlan => "خطتكم المدفوعة تحدد حصة الإعلانات، رقّوا الخطة لإضافة المزيد.",
        ExtraListingCodes.NoPlan => "اختر خطة أولاً.",
        _ => "ما زال لديكم مجال لإضافة إعلان دون دفع."
    };

    private static ExtraListingQuoteDto ToQuote(ExtraListingRequest request, bool isExisting)
        => new(request.Id, request.AmountUsd, ListingDays, isExisting);
}
