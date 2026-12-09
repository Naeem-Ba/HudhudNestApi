using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// A visitor's buy or rent request. No account is needed; <see cref="UserId"/> is filled only when the caller happened
/// to be signed in. <see cref="ClientIp"/> is used for the abuse hash and the challenge check and is never stored.
/// </summary>
public sealed record SubmitPublicLeadCommand(SubmitPublicLeadRequest Request, Guid? UserId, string? ClientIp)
    : IRequest<PublicLeadResultDto>;

public sealed partial class SubmitPublicLeadCommandValidator : AbstractValidator<SubmitPublicLeadCommand>
{
    private static readonly HashSet<string> Currencies = ["SYP", "USD", "EUR", "TRY"];

    public SubmitPublicLeadCommandValidator()
    {
        RuleFor(x => x.Request).NotNull();
        When(x => x.Request is not null, () =>
        {
            RuleFor(x => x.Request.IdempotencyKey)
                .NotEmpty().WithMessage("مفتاح الإرسال مطلوب.").WithErrorCode("LEAD_KEY_REQUIRED")
                .Must(k => k is not null && k.Length is >= 16 and <= 64 && KeyPattern().IsMatch(k))
                .WithMessage("مفتاح الإرسال غير صالح.").WithErrorCode("LEAD_KEY_INVALID");
            RuleFor(x => x.Request.Kind).IsInEnum();
            RuleFor(x => x.Request.FullName)
                .Must(n => !string.IsNullOrWhiteSpace(n) && n.Trim().Length >= 2).WithMessage("الاسم الكامل مطلوب.").WithErrorCode("NAME_REQUIRED")
                .Must(n => n is null || n.Trim().Length <= PublicLead.NameMaxLength).WithMessage("الاسم طويل جدًا.").WithErrorCode("NAME_TOO_LONG");
            RuleFor(x => x.Request.PreferredContact).IsInEnum();
            RuleFor(x => x.Request.ContactTime).IsInEnum();
            RuleFor(x => x.Request.Email)
                .Must(e => string.IsNullOrWhiteSpace(e) || (e.Trim().Length <= PublicLead.EmailMaxLength && EmailPattern().IsMatch(e.Trim())))
                .WithMessage("البريد الإلكتروني غير صالح.").WithErrorCode("EMAIL_INVALID");
            RuleFor(x => x.Request.Details)
                .Must(d => d is null || d.Length <= PublicLead.DetailsMaxLength).WithMessage("التفاصيل طويلة جدًا.").WithErrorCode("DETAILS_TOO_LONG");
            RuleFor(x => x.Request.PolicyVersion)
                .Must(v => string.IsNullOrEmpty(v) || (v.Length <= 64 && VersionPattern().IsMatch(v)))
                .WithMessage("إصدار السياسة غير صالح.").WithErrorCode("POLICY_VERSION_INVALID");
            RuleFor(x => x.Request.PrivacyConsent).Equal(true)
                .WithMessage("الموافقة على استخدام بيانات التواصل لمعالجة الطلب مطلوبة.").WithErrorCode("CONSENT_REQUIRED");
            RuleFor(x => x.Request.BudgetMin).Must(b => b is null or >= 0 and <= 1_000_000_000_000m)
                .WithMessage("الميزانية غير صالحة.").WithErrorCode("BUDGET_INVALID");
            RuleFor(x => x.Request.BudgetMax).Must(b => b is null or >= 0 and <= 1_000_000_000_000m)
                .WithMessage("الميزانية غير صالحة.").WithErrorCode("BUDGET_INVALID");
            RuleFor(x => x.Request).Must(r => r.BudgetMin is not { } lo || r.BudgetMax is not { } hi || lo <= hi)
                .WithMessage("أدنى الميزانية أكبر من أقصاها.").WithErrorCode("BUDGET_RANGE");
            RuleFor(x => x.Request.CurrencyCode)
                .Must(c => string.IsNullOrWhiteSpace(c) || Currencies.Contains(c.Trim().ToUpperInvariant()))
                .WithMessage("العملة غير مدعومة.").WithErrorCode("CURRENCY_INVALID");
            RuleFor(x => x.Request).Must(r => (r.BudgetMin is null && r.BudgetMax is null) || !string.IsNullOrWhiteSpace(r.CurrencyCode))
                .WithMessage("اختر عملة الميزانية.").WithErrorCode("CURRENCY_REQUIRED");
            RuleFor(x => x.Request.PersonsCount).Must(p => p is null or >= 1 and <= PublicLead.MaxPersons)
                .WithMessage("عدد الأشخاص غير صالح.").WithErrorCode("PERSONS_INVALID");
            RuleFor(x => x.Request.RentMonths).Must(m => m is null or >= 1 and <= PublicLead.MaxRentMonths)
                .WithMessage("مدة الإيجار غير صالحة.").WithErrorCode("RENT_MONTHS_INVALID");
            RuleFor(x => x.Request).Must(r => r.GovernorateId is not null || r.PropertyId is not null)
                .WithMessage("اختر المحافظة.").WithErrorCode("GOVERNORATE_REQUIRED");
        });
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}

public sealed class SubmitPublicLeadCommandHandler : IRequestHandler<SubmitPublicLeadCommand, PublicLeadResultDto>
{
    private readonly ILeadRepository _leads;
    private readonly LeadDistributionService _distribution;
    private readonly LeadNotificationDispatcher _notifier;
    private readonly IPhoneNumberNormalizer _phones;
    private readonly ILeadClientKey _clientKey;
    private readonly ILeadChallengeVerifier _challenge;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;
    private readonly IOptions<LeadOptions> _options;
    private readonly LeadWorkingCalendar _calendar;
    private readonly LeadTrackingCodes _codes;
    private readonly ILeadCustomerNotifier _customer;
    private readonly ILogger<SubmitPublicLeadCommandHandler> _logger;

    public SubmitPublicLeadCommandHandler(
        ILeadRepository leads, LeadDistributionService distribution, LeadNotificationDispatcher notifier,
        IPhoneNumberNormalizer phones, ILeadClientKey clientKey, ILeadChallengeVerifier challenge, IUnitOfWork uow,
        IAuditLogService audit, IOptions<LeadOptions> options, LeadWorkingCalendar calendar, LeadTrackingCodes codes,
        ILeadCustomerNotifier customer, ILogger<SubmitPublicLeadCommandHandler> logger)
    {
        _calendar = calendar;
        _codes = codes;
        _customer = customer;
        _leads = leads;
        _distribution = distribution;
        _notifier = notifier;
        _phones = phones;
        _clientKey = clientKey;
        _challenge = challenge;
        _uow = uow;
        _audit = audit;
        _options = options;
        _logger = logger;
    }

    public async Task<PublicLeadResultDto> Handle(SubmitPublicLeadCommand command, CancellationToken ct)
    {
        var r = command.Request;
        var opts = _options.Value;
        var now = DateTime.UtcNow;

        // Bot traps first, and quietly: a robot gets a believable answer and nothing is stored or sent.
        if (!string.IsNullOrWhiteSpace(r.Website) || (r.FillMilliseconds is { } ms && ms < opts.MinFillMilliseconds))
        {
            _logger.LogInformation("Lead form trap triggered; nothing stored.");
            ApplicationTelemetry.RecordPublicLead(r.Kind.ToString(), "trap");
            return new PublicLeadResultDto(NewReference(), false);
        }

        var phone = BuildPhone(r.PhoneCountryCode, r.Phone);
        var normalized = _phones.Normalize(phone);
        if (!normalized.Succeeded)
            throw new Common.Exceptions.ValidationException("phone", "رقم الهاتف غير صالح. اكتب الرقم مع رمز الدولة الصحيح.", "PHONE_NUMBER_INVALID");
        var phoneE164 = normalized.Value!;

        // The same form sent twice (double click, retry after a timeout) is answered from the first lead.
        var existing = await _leads.GetByIdempotencyKeyAsync(r.IdempotencyKey!, ct);
        if (existing is not null) return new PublicLeadResultDto(existing.ReferenceCode, true);

        // Place: from the listing when the visitor started there, otherwise what they chose. Validated against the catalog.
        var (governorateId, districtId, neighborhoodId, propertyTypeId, currency) = await ResolvePlaceAsync(r, command, ct);

        var clientHash = _clientKey.Hash(command.ClientIp);
        await EnforceAbuseLimitsAsync(r, command, phoneE164, clientHash, opts, now, ct);

        PublicLead lead;
        LeadTrackingCodes.Issued? tracking = null;
        var duplicateOf = default(PublicLead);

        await _uow.BeginTransactionAsync(ct);
        try
        {
            // One submit per phone at a time: the checks below and the insert cannot interleave with a twin request.
            await _uow.AcquireAdvisoryLockAsync(PhoneLockKey(phoneE164), ct);

            existing = await _leads.GetByIdempotencyKeyAsync(r.IdempotencyKey!, ct);
            if (existing is not null)
            {
                await _uow.CommitTransactionAsync(ct);
                ApplicationTelemetry.RecordPublicLead(r.Kind.ToString(), "duplicate");
                return new PublicLeadResultDto(existing.ReferenceCode, true);
            }

            duplicateOf = await _leads.FindRecentDuplicateAsync(
                phoneE164, r.Kind, r.PropertyId, governorateId, now.AddHours(-opts.DuplicateWindowHours), ct);
            if (duplicateOf is not null)
            {
                await _uow.CommitTransactionAsync(ct);
                ApplicationTelemetry.RecordPublicLead(r.Kind.ToString(), "duplicate");
                return new PublicLeadResultDto(duplicateOf.ReferenceCode, true);
            }

            var reference = await UniqueReferenceAsync(ct);
            lead = PublicLead.Create(
                reference, r.Kind, r.FullName!, phoneE164, r.PreferredContact, r.Email, r.ContactTime,
                governorateId, districtId, neighborhoodId, r.PropertyId, propertyTypeId,
                r.BudgetMin, r.BudgetMax, currency ?? r.CurrencyCode, r.Details, r.PersonsCount, r.RentMonths,
                command.UserId, NormalizeLanguage(r.Language), r.MarketingConsent, r.IdempotencyKey!, clientHash, now, r.PolicyVersion);

            lead.SetResponseTarget(_calendar.AddWorkingDays(now, opts.ResponseTargetWorkingDays));
            // A visitor without an account gets a tracking code (shown once below). A signed-in user follows the request under "my requests".
            if (command.UserId is null && _codes.Issue(reference) is { } issued)
            {
                tracking = issued;
                lead.SetTrackingCode(issued.Hash, issued.KeyVersion, now);
            }
            await _leads.AddLeadAsync(lead, ct);
            await _uow.SaveChangesAsync(ct);

            var assigned = await _distribution.DistributeAsync(lead, [], null, null, now, ct);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);

            _logger.LogInformation("Lead stored. LeadId={LeadId}, Kind={Kind}, Offices={Offices}", lead.Id, lead.Kind, assigned);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        // Audit without personal data: ids and counts only. The caller address is not written here either: the lead keeps
        // only a keyed hash of it for the abuse limits, and an address in the audit trail would outlive the lead itself.
        await _audit.LogAsync(
            command.UserId, AuditActions.LeadSubmitted, null, null,
            JsonSerializer.Serialize(new { leadId = lead.Id, kind = lead.Kind.ToString(), status = lead.Status.ToString(), governorateId = lead.GovernorateId }), ct);

        ApplicationTelemetry.RecordPublicLead(lead.Kind.ToString(), lead.Status == LeadStatus.NoEligibleOffice ? "unassigned" : "distributed");
        await _notifier.DispatchForLeadAsync(lead.Id, ct);
        if (lead.PropertyId is { } listingId)
            await _notifier.NotifyPrivateListingOwnerAsync(listingId, now, ct);
        if (lead.Status == LeadStatus.NoEligibleOffice)
            await _notifier.NotifyAdminsUnassignedAsync(lead.Id, lead.Kind, lead.ReferenceCode, ct);

        if (tracking is not null && r.EmailTrackingCode && !string.IsNullOrWhiteSpace(lead.Email))
        {
            try
            {
                await _customer.SendTrackingCodeAsync(new LeadTrackingCodeMail(lead.Id, lead.ReferenceCode, lead.Email, lead.Language, tracking.Code), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The visitor still sees the code on the success page; the message never includes the code.
                _logger.LogError(ex, "Tracking code e-mail failed. LeadId={LeadId}", lead.Id);
            }
        }

        return new PublicLeadResultDto(lead.ReferenceCode, false, tracking?.Code);
    }

    private async Task<(int? Gov, int? District, int? Neighborhood, int? Type, string? Currency)> ResolvePlaceAsync(
        SubmitPublicLeadRequest r, SubmitPublicLeadCommand command, CancellationToken ct)
    {
        int? gov = r.GovernorateId, district = r.DistrictId, neighborhood = r.NeighborhoodId, type = r.PropertyTypeId;
        string? currency = null;

        if (r.PropertyId is { } propertyId)
        {
            var property = await _leads.GetPropertyInfoAsync(propertyId, ct);
            if (property is null || !property.IsOnMarket)
                throw new Common.Exceptions.ValidationException("propertyId", "هذا العقار لم يعد متاحًا.", "PROPERTY_UNAVAILABLE");
            if ((r.Kind == LeadKind.Buy && !property.AllowsBuy) || (r.Kind == LeadKind.Rent && !property.AllowsRent))
                throw new Common.Exceptions.ValidationException("kind", "نوع الطلب لا يناسب هذا العقار.", "PROPERTY_KIND_MISMATCH");

            // The listing decides the place and the type; what the form sent for them is ignored.
            gov = property.GovernorateId ?? gov;
            district = property.DistrictId;
            neighborhood = property.NeighborhoodId;
            type = property.PropertyTypeId ?? type;
            currency = property.CurrencyCode;
        }

        if (gov is null)
            throw new Common.Exceptions.ValidationException("governorateId", "اختر المحافظة.", "GOVERNORATE_REQUIRED");
        if (!await _leads.IsPlaceChainValidAsync(gov.Value, district, neighborhood, ct))
            throw new Common.Exceptions.ValidationException("governorateId", "المحافظة أو المنطقة غير صالحة.", "PLACE_INVALID");
        if (type is { } t && !await _leads.PropertyTypeExistsAsync(t, ct))
            throw new Common.Exceptions.ValidationException("propertyTypeId", "نوع العقار غير صالح.", "PROPERTY_TYPE_INVALID");

        return (gov, district, neighborhood, type, currency);
    }

    private async Task EnforceAbuseLimitsAsync(
        SubmitPublicLeadRequest r, SubmitPublicLeadCommand command, string phoneE164, string clientHash,
        LeadOptions opts, DateTime now, CancellationToken ct)
    {
        var perClient = await _leads.CountByClientSinceAsync(clientHash, now.AddHours(-1), ct);
        if (perClient >= opts.MaxPerClientHour)
            throw new TooManyRequestsException("تم إرسال طلبات كثيرة من هذا الجهاز. حاول لاحقًا.", "LEAD_CLIENT_LIMIT", TimeSpan.FromHours(1));

        var perPhone = await _leads.CountByPhoneSinceAsync(phoneE164, now.AddDays(-1), ct);
        if (perPhone >= opts.MaxPerPhoneDay)
            throw new TooManyRequestsException("وصلت طلبات كثيرة بهذا الرقم اليوم. ستتواصل معك المكاتب قريبًا.", "LEAD_PHONE_LIMIT", TimeSpan.FromHours(24));

        // Suspicious (repeated) behaviour needs a human check, when one is configured. A normal visitor never gets here.
        if (_challenge.IsConfigured && perClient >= opts.ChallengeAfterPerClientHour
            && !await _challenge.VerifyAsync(r.ChallengeToken, command.ClientIp, ct))
        {
            throw new ChallengeRequiredException("LEAD_CHALLENGE_REQUIRED", _challenge.SiteKey);
        }
    }

    private async Task<string> UniqueReferenceAsync(CancellationToken ct)
    {
        for (var i = 0; i < 5; i++)
        {
            var reference = NewReference();
            if (!await _leads.ReferenceExistsAsync(reference, ct)) return reference;
        }
        throw new InvalidOperationException("Could not generate a unique lead reference.");
    }

    private static string NewReference() => PublicLead.BuildReference(RandomNumberGenerator.GetBytes(PublicLead.ReferenceLength));

    /// <summary>Joins a dial code and a national number into one E.164 candidate: digits only, no trunk zero.</summary>
    public static string BuildPhone(string? dialCode, string? national)
    {
        var code = new string((dialCode ?? string.Empty).Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        var number = new string((national ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        // A number typed with its own country code ("+963...", "00963...") is taken as it is.
        if ((national ?? string.Empty).TrimStart().StartsWith('+')) return "+" + number;
        if (number.StartsWith("00", StringComparison.Ordinal)) return "+" + number[2..];
        number = number.TrimStart('0');
        return code.Length == 0 || number.Length == 0 ? string.Empty : "+" + code + number;
    }

    private static string NormalizeLanguage(string? language)
    {
        var l = (language ?? "ar").Trim().ToLowerInvariant();
        return l is "ar" or "en" or "de" or "tr" ? l : "ar";
    }

    private static long PhoneLockKey(string phoneE164)
        => BitConverter.ToInt64(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("lead-phone|" + phoneE164)), 0);
}
