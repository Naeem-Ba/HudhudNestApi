using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Leads;

/// <summary>
/// One buy or rent request sent by a visitor, with or without an account. There is exactly one row per request;
/// each office that receives it gets a <see cref="LeadAssignment"/>, never a copy of this row.
///
/// Personal data minimum: name, phone, optional email, the request itself. The client address is kept only as a keyed
/// hash (<see cref="ClientKeyHash"/>) for abuse limits, never as an address.
/// </summary>
public sealed class PublicLead : AuditableEntity
{
    public const int ReferenceLength = 8;

    /// <summary>Upper-case letters and digits without look-alikes, so a reference can be read out over the phone.</summary>
    public const string ReferenceAlphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public const int NameMaxLength = 120;
    public const int DetailsMaxLength = 2000;
    public const int EmailMaxLength = 254;
    public const int MaxPersons = 50;
    public const int MaxRentMonths = 120;

    private PublicLead() { }

    /// <summary>Shown to the visitor and the offices, e.g. HN-7K4M2QXA. Unique.</summary>
    public string ReferenceCode { get; private set; } = string.Empty;

    public LeadKind Kind { get; private set; }

    public string FullName { get; private set; } = string.Empty;

    /// <summary>Normalised E.164, which already carries the country code.</summary>
    public string PhoneE164 { get; private set; } = string.Empty;

    public LeadPreferredContact PreferredContact { get; private set; }

    public string? Email { get; private set; }

    public LeadContactTime ContactTime { get; private set; }

    public int? GovernorateId { get; private set; }
    public int? DistrictId { get; private set; }
    public int? NeighborhoodId { get; private set; }

    /// <summary>The listing the visitor started from, if any (a long-term listing; short stays use their own flow).</summary>
    public Guid? PropertyId { get; private set; }

    public int? PropertyTypeId { get; private set; }

    public decimal? BudgetMin { get; private set; }
    public decimal? BudgetMax { get; private set; }
    public string? CurrencyCode { get; private set; }

    public string? Details { get; private set; }

    /// <summary>Rent only.</summary>
    public int? PersonsCount { get; private set; }

    /// <summary>Rent only, in months.</summary>
    public int? RentMonths { get; private set; }

    /// <summary>Set when the visitor was signed in; otherwise null (the request is anonymous).</summary>
    public Guid? UserId { get; private set; }

    public string Language { get; private set; } = "ar";

    /// <summary>When the visitor ticked the privacy consent. Required: a lead is never stored without it.</summary>
    public DateTime PrivacyConsentAt { get; private set; }

    /// <summary>Optional and never a condition of sending.</summary>
    public bool MarketingConsent { get; private set; }

    /// <summary>Client-generated key; a retry of the same form carries the same key and so never creates a second lead.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>HMAC of the caller address; used only to count recent submissions.</summary>
    public string ClientKeyHash { get; private set; } = string.Empty;

    public LeadStatus Status { get; private set; } = LeadStatus.Received;

    public DateTime? DistributedAt { get; private set; }

    /// <summary>How many times distribution ran (1 at submit, more when an administrator redistributes).</summary>
    public int DistributionRounds { get; private set; }

    public static PublicLead Create(
        string referenceCode,
        LeadKind kind,
        string fullName,
        string phoneE164,
        LeadPreferredContact preferredContact,
        string? email,
        LeadContactTime contactTime,
        int? governorateId,
        int? districtId,
        int? neighborhoodId,
        Guid? propertyId,
        int? propertyTypeId,
        decimal? budgetMin,
        decimal? budgetMax,
        string? currencyCode,
        string? details,
        int? personsCount,
        int? rentMonths,
        Guid? userId,
        string language,
        bool marketingConsent,
        string idempotencyKey,
        string clientKeyHash,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(referenceCode)) throw new DomainException("الرقم المرجعي مطلوب.");
        if (string.IsNullOrWhiteSpace(fullName)) throw new DomainException("الاسم مطلوب.");
        if (string.IsNullOrWhiteSpace(phoneE164)) throw new DomainException("رقم الهاتف مطلوب.");
        if (governorateId is null && propertyId is null) throw new DomainException("المحافظة أو العقار مطلوب.");
        if (budgetMin is < 0 || budgetMax is < 0 || (budgetMin is { } lo && budgetMax is { } hi && lo > hi))
            throw new DomainException("الميزانية غير صالحة.");

        return new PublicLead
        {
            ReferenceCode = referenceCode,
            Kind = kind,
            FullName = fullName.Trim(),
            PhoneE164 = phoneE164,
            PreferredContact = preferredContact,
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            ContactTime = contactTime,
            GovernorateId = governorateId,
            DistrictId = districtId,
            NeighborhoodId = neighborhoodId,
            PropertyId = propertyId,
            PropertyTypeId = propertyTypeId,
            BudgetMin = budgetMin,
            BudgetMax = budgetMax,
            CurrencyCode = string.IsNullOrWhiteSpace(currencyCode) ? null : currencyCode.Trim().ToUpperInvariant(),
            Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim(),
            // Fields that only make sense for one kind are dropped for the other, so nothing unrelated is stored.
            PersonsCount = kind == LeadKind.Rent ? personsCount : null,
            RentMonths = kind == LeadKind.Rent ? rentMonths : null,
            UserId = userId,
            Language = string.IsNullOrWhiteSpace(language) ? "ar" : language,
            PrivacyConsentAt = utcNow,
            MarketingConsent = marketingConsent,
            IdempotencyKey = idempotencyKey,
            ClientKeyHash = clientKeyHash,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    /// <summary>Records the outcome of a distribution round.</summary>
    public void MarkDistributed(int assignedOffices, DateTime utcNow)
    {
        DistributionRounds++;
        if (assignedOffices > 0)
        {
            Status = LeadStatus.Distributed;
            DistributedAt ??= utcNow;
        }
        else if (Status != LeadStatus.Distributed)
        {
            Status = LeadStatus.NoEligibleOffice;
        }
        UpdatedAt = utcNow;
    }

    /// <summary>Builds a reference code body from random bytes (the caller adds the HN- prefix).</summary>
    public static string BuildReference(ReadOnlySpan<byte> random)
    {
        Span<char> chars = stackalloc char[ReferenceLength];
        for (var i = 0; i < ReferenceLength; i++)
            chars[i] = ReferenceAlphabet[random[i] % ReferenceAlphabet.Length];
        return "HN-" + new string(chars);
    }
}
