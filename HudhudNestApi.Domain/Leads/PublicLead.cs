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

    /// <summary>Version of the privacy policy shown when the visitor consented (null for a request sent by an old client).</summary>
    public string? PrivacyPolicyVersion { get; private set; }

    /// <summary>Optional and never a condition of sending. Consent to platform marketing only, never to marketing by offices.</summary>
    public bool MarketingConsent { get; private set; }

    /// <summary>When the optional marketing consent was given (null when it was not).</summary>
    public DateTime? MarketingConsentAt { get; private set; }

    /// <summary>When the optional marketing consent was withdrawn. The request itself is not affected.</summary>
    public DateTime? MarketingConsentWithdrawnAt { get; private set; }

    /// <summary>
    /// Set when the retention job removed the personal data (name, phone, e-mail, free text, caller hash). The statistical
    /// fields (kind, place, budget, status, dates) stay; the row is never deleted so counts and reports keep their meaning.
    /// </summary>
    public DateTime? PersonalDataErasedAt { get; private set; }

    /// <summary>
    /// HMAC-SHA256 (hex) of the tracking code the visitor was shown once. The code itself is never stored. Null when no tracking key
    /// was configured at submit time, for requests older than the feature, and after the personal data was erased.
    /// </summary>
    public string? TrackingCodeHash { get; private set; }

    /// <summary>Which key produced <see cref="TrackingCodeHash"/>, so a key can be rotated without breaking existing codes.</summary>
    public int? TrackingKeyVersion { get; private set; }

    public DateTime? TrackingCodeIssuedAt { get; private set; }

    public void SetTrackingCode(string hash, int keyVersion, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(hash)) throw new DomainException("بصمة رمز التتبع مطلوبة.");
        TrackingCodeHash = hash;
        TrackingKeyVersion = keyVersion;
        TrackingCodeIssuedAt = utcNow;
    }

    public const string ErasedName = "—";
    public const string ErasedPhone = "erased";

    /// <summary>Client-generated key; a retry of the same form carries the same key and so never creates a second lead.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>HMAC of the caller address; used only to count recent submissions.</summary>
    public string ClientKeyHash { get; private set; } = string.Empty;

    public LeadStatus Status { get; private set; } = LeadStatus.Received;

    public DateTime? DistributedAt { get; private set; }

    /// <summary>How many times distribution ran (1 at submit, more when an administrator redistributes).</summary>
    public int DistributionRounds { get; private set; }

    // ── Escalation (2026-12-09) ──
    //
    // What the escalation job did and when, so every stage happens once, a restart resumes where it stopped, and an
    // administrator can see why a request is on the "unhandled" list. None of these fields is ever set by an office.

    /// <summary>Automatic rounds that added (or tried to add) offices because nobody had viewed the request.</summary>
    public int EscalationRounds { get; private set; }

    public DateTime? LastEscalatedAt { get; private set; }

    public LeadEscalationOutcome? LastEscalationOutcome { get; private set; }

    /// <summary>The date by which the platform aims to get the customer a reply (a target, not a promise). Null on requests sent before the target existed.</summary>
    public DateTime? ResponseTargetAt { get; private set; }

    /// <summary>When the request first counted as unhandled: no office reported contact within the unhandled threshold.</summary>
    public DateTime? UnhandledSince { get; private set; }

    /// <summary>When the response target passed with no office-reported contact. Recorded once; the request is never closed because of it.</summary>
    public DateTime? ResponseTargetBreachedAt { get; private set; }

    /// <summary>When the customer was told we are still following the request (sent once).</summary>
    public DateTime? CustomerFollowUpNoticeAt { get; private set; }

    /// <summary>Last time the escalation job looked at this request. Orders the batches so every request gets its turn.</summary>
    public DateTime? EscalationCheckedAt { get; private set; }

    public void SetResponseTarget(DateTime utcTarget) => ResponseTargetAt = utcTarget;

    public void RecordEscalation(LeadEscalationOutcome outcome, DateTime utcNow)
    {
        EscalationRounds++;
        LastEscalatedAt = utcNow;
        LastEscalationOutcome = outcome;
        UpdatedAt = utcNow;
    }

    public bool MarkUnhandled(DateTime utcNow)
    {
        if (UnhandledSince is not null) return false;
        UnhandledSince = utcNow;
        UpdatedAt = utcNow;
        return true;
    }

    public bool MarkResponseTargetBreached(DateTime utcNow)
    {
        if (ResponseTargetBreachedAt is not null) return false;
        ResponseTargetBreachedAt = utcNow;
        UpdatedAt = utcNow;
        return true;
    }

    public bool MarkCustomerFollowUpSent(DateTime utcNow)
    {
        if (CustomerFollowUpNoticeAt is not null) return false;
        CustomerFollowUpNoticeAt = utcNow;
        UpdatedAt = utcNow;
        return true;
    }

    public void MarkEscalationChecked(DateTime utcNow) => EscalationCheckedAt = utcNow;

    // ── Closure and completion (2026-12-09) ──
    //
    // A request is closed by the customer, by the grace period after an office reported completion, or by an administrator. An
    // office reporting "completed" never closes it: it only starts the grace period and asks the customer to confirm.

    /// <summary>When the request was closed (null while open).</summary>
    public DateTime? ClosedAt { get; private set; }

    public LeadClosedReason? ClosedReason { get; private set; }

    /// <summary>When the customer closed it, and what they said. Both null unless the customer closed it.</summary>
    public DateTime? CustomerClosedAt { get; private set; }

    public LeadCustomerOutcome? CustomerOutcome { get; private set; }

    /// <summary>First time any office reported completion.</summary>
    public DateTime? CompletionReportedAt { get; private set; }

    /// <summary>While set (and the request open) the request waits for the customer; at this moment it closes as completed, unconfirmed.</summary>
    public DateTime? GraceEndsAt { get; private set; }

    public DateTime? CustomerConfirmedContactAt { get; private set; }

    /// <summary>The customer confirmed what an office reported. The only way a completion counts as a confirmed success.</summary>
    public DateTime? CustomerConfirmedCompletionAt { get; private set; }

    /// <summary>The customer said they are still searching, or not satisfied, after an office reported completion.</summary>
    public DateTime? CompletionDisputedAt { get; private set; }

    public int ReopenCount { get; private set; }

    public DateTime? ReopenedAt { get; private set; }

    public bool IsClosed => ClosedAt is not null;

    /// <summary>An office reported completion: starts the grace period unless one is already running or the request is closed. Returns true when it started.</summary>
    public bool StartCompletionGrace(DateTime utcNow, int graceDays)
    {
        if (IsClosed) return false;
        CompletionReportedAt ??= utcNow;
        if (GraceEndsAt is not null) return false;
        GraceEndsAt = utcNow.AddDays(graceDays);
        CompletionDisputedAt = null;
        UpdatedAt = utcNow;
        return true;
    }

    /// <summary>The grace period no longer applies (the reporting office withdrew, or the customer disagreed). Returns true when one was running.</summary>
    public bool CancelCompletionGrace(DateTime utcNow, bool disputedByCustomer)
    {
        if (IsClosed || GraceEndsAt is null) return false;
        GraceEndsAt = null;
        if (disputedByCustomer) CompletionDisputedAt = utcNow;
        UpdatedAt = utcNow;
        return true;
    }

    public void ConfirmContact(DateTime utcNow)
    {
        if (CustomerConfirmedContactAt is not null) return;
        CustomerConfirmedContactAt = utcNow;
        UpdatedAt = utcNow;
    }

    /// <summary>The customer closes the request. Only <see cref="LeadCustomerOutcome.AgreedWithOffice"/> and <see cref="LeadCustomerOutcome.NoLongerNeeded"/> close it.</summary>
    public void CloseByCustomer(LeadCustomerOutcome outcome, DateTime utcNow)
    {
        if (outcome is not (LeadCustomerOutcome.AgreedWithOffice or LeadCustomerOutcome.NoLongerNeeded))
            throw new DomainException("هذا الخيار لا يُغلق الطلب.");
        if (IsClosed) throw new DomainException("الطلب مغلق أصلًا.");

        CustomerOutcome = outcome;
        CustomerClosedAt = utcNow;
        ClosedAt = utcNow;
        ClosedReason = LeadClosedReason.Customer;
        GraceEndsAt = null;
        if (outcome == LeadCustomerOutcome.AgreedWithOffice)
        {
            ConfirmContact(utcNow);
            // Only when an office had reported completion does the customer's "agreed" confirm that completion.
            if (CompletionReportedAt is not null) CustomerConfirmedCompletionAt = utcNow;
        }
        UpdatedAt = utcNow;
    }

    /// <summary>The grace period ended without an answer: closed on the office's word alone, never as a confirmed success.</summary>
    public bool CloseAfterGrace(DateTime utcNow)
    {
        if (IsClosed || GraceEndsAt is null || GraceEndsAt > utcNow) return false;
        ClosedAt = utcNow;
        ClosedReason = LeadClosedReason.GraceExpired;
        UpdatedAt = utcNow;
        return true;
    }

    public bool CloseByAdmin(DateTime utcNow)
    {
        if (IsClosed) return false;
        ClosedAt = utcNow;
        ClosedReason = LeadClosedReason.Admin;
        GraceEndsAt = null;
        UpdatedAt = utcNow;
        return true;
    }

    /// <summary>Reopens a closed request. Escalation counters and the history are kept; the customer's earlier answer is cleared.</summary>
    public bool Reopen(DateTime utcNow)
    {
        if (!IsClosed) return false;
        ClosedAt = null;
        ClosedReason = null;
        CustomerClosedAt = null;
        CustomerOutcome = null;
        GraceEndsAt = null;
        CustomerConfirmedCompletionAt = null;
        CompletionDisputedAt = null;
        ReopenCount++;
        ReopenedAt = utcNow;
        EscalationCheckedAt = null;
        UpdatedAt = utcNow;
        return true;
    }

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
        DateTime utcNow,
        string? privacyPolicyVersion = null)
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
            PrivacyPolicyVersion = string.IsNullOrWhiteSpace(privacyPolicyVersion) ? null : privacyPolicyVersion.Trim(),
            MarketingConsent = marketingConsent,
            MarketingConsentAt = marketingConsent ? utcNow : null,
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

    /// <summary>
    /// Withdraws the optional marketing consent. Returns false when there was nothing to withdraw. The request, its
    /// assignments and the privacy consent are untouched: withdrawing marketing never cancels a customer's request.
    /// </summary>
    public bool WithdrawMarketingConsent(DateTime utcNow)
    {
        if (!MarketingConsent) return false;
        MarketingConsent = false;
        MarketingConsentWithdrawnAt = utcNow;
        UpdatedAt = utcNow;
        return true;
    }

    /// <summary>
    /// Removes the visitor's personal data and keeps the statistical fields. Safe to run twice (the second call does
    /// nothing). The bulk retention job applies the same rule in SQL; this method is the reference for it and for tests.
    /// </summary>
    public bool ErasePersonalData(DateTime utcNow)
    {
        if (PersonalDataErasedAt is not null) return false;
        FullName = ErasedName;
        PhoneE164 = ErasedPhone;
        Email = null;
        Details = null;
        ClientKeyHash = string.Empty;
        TrackingCodeHash = null;
        MarketingConsent = false;
        PersonalDataErasedAt = utcNow;
        UpdatedAt = utcNow;
        return true;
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

/// <summary>
/// Append-only history of what happened to a request as a whole (completion reports, customer answers, closures, reopenings).
/// Rows are only ever added: no code path updates or deletes one, and no office-facing endpoint reads them. Each row says who
/// caused it (<see cref="LeadEventSource"/>), the state before and after, and an optional short reason.
/// </summary>
public sealed class LeadLifecycleEvent : BaseEntity
{
    public const int ReasonMaxLength = 500;

    private LeadLifecycleEvent() { }

    public Guid LeadId { get; private set; }
    public LeadLifecycleEventType EventType { get; private set; }
    public LeadEventSource Source { get; private set; }
    public Guid? ActorUserId { get; private set; }

    /// <summary>The office involved, when an office caused it.</summary>
    public Guid? AgencyId { get; private set; }

    public LeadLifecycleState FromState { get; private set; }
    public LeadLifecycleState ToState { get; private set; }
    public string? Reason { get; private set; }

    public static LeadLifecycleEvent Create(
        Guid leadId, LeadLifecycleEventType type, LeadEventSource source, Guid? actorUserId, Guid? agencyId,
        LeadLifecycleState from, LeadLifecycleState to, string? reason, DateTime utcNow)
        => new()
        {
            LeadId = leadId,
            EventType = type,
            Source = source,
            ActorUserId = actorUserId,
            AgencyId = agencyId,
            FromState = from,
            ToState = to,
            Reason = Clean(reason),
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };

    private static string? Clean(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;
        var trimmed = reason.Trim();
        return trimmed.Length > ReasonMaxLength ? trimmed[..ReasonMaxLength] : trimmed;
    }
}
