namespace HudhudNestApi.Application.Leads;

/// <summary>Configuration section "Leads". Every value has a safe default; nothing here is a secret.</summary>
public sealed class LeadOptions
{
    public const string SectionName = "Leads";

    /// <summary>Most offices one distribution round assigns. Version 1 policy: a small, fair set instead of everyone.</summary>
    public int MaxOfficesPerLead { get; set; } = 5;

    /// <summary>When fewer offices than this were found in the visitor's own governorate, neighbouring governorates are searched too.</summary>
    public int MinimumCoverage { get; set; } = 3;

    /// <summary>From this many leads by one client in an hour on, the visitor must pass the challenge (when one is configured).</summary>
    public int ChallengeAfterPerClientHour { get; set; } = 3;

    /// <summary>Hard cap of leads per client per hour.</summary>
    public int MaxPerClientHour { get; set; } = 6;

    /// <summary>Hard cap of distinct leads per phone number per day.</summary>
    public int MaxPerPhoneDay { get; set; } = 3;

    /// <summary>A repeat of the same phone + kind + place inside this window returns the first lead instead of creating another.</summary>
    public int DuplicateWindowHours { get; set; } = 24;

    /// <summary>A form submitted faster than this (milliseconds after it was shown) is treated as a bot.</summary>
    public int MinFillMilliseconds { get; set; } = 1200;

    /// <summary>
    /// Most people of one office told about one lead. The selection is deterministic (owner first, then the longest-standing
    /// members), so the same lead always goes to the same people; more than this is logged and shown to the administrator.
    /// </summary>
    public int MaxNotifyRecipientsPerOffice { get; set; } = 20;

    // ── Escalation and response target (2026-12-09). Central values: nothing else in the code carries these numbers. ──

    /// <summary>Master switch of the escalation job. Off = nothing is added, flagged or sent automatically.</summary>
    public bool EscalationEnabled { get; set; } = true;

    /// <summary>Whether the background loop runs at all on this host (the service can still be called directly, as tests do).</summary>
    public bool EscalationJobEnabled { get; set; } = true;

    /// <summary>Stage 1: hours without any office viewing the request before qualified offices are added.</summary>
    public int EscalateAfterHours { get; set; } = 24;

    /// <summary>Stage 2: working days without a contact reported by any office before the request counts as unhandled.</summary>
    public int UnhandledAfterWorkingDays { get; set; } = 3;

    /// <summary>Stage 3 and the customer's target: working days within which the platform aims to get the customer a reply. A target, never a guarantee.</summary>
    public int ResponseTargetWorkingDays { get; set; } = 5;

    /// <summary>Automatic rounds that may add offices to one request (the first distribution is not a round).</summary>
    public int MaxEscalationRounds { get; set; } = 2;

    /// <summary>Most offices one request may reach in total, first distribution, escalation and manual additions together.</summary>
    public int MaxOfficesPerLeadTotal { get; set; } = 8;

    /// <summary>Days an office-reported completion waits for the customer's confirmation before the request is closed as unconfirmed.</summary>
    public int GracePeriodDays { get; set; } = 7;

    /// <summary>Working days, as <see cref="DayOfWeek"/> names. Sunday to Thursday by default; there is no holiday calendar in version 1.</summary>
    public List<DayOfWeek> WorkingDays { get; set; } = [DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday];

    /// <summary>
    /// IANA zone whose calendar days count. Daylight saving or a change of offset is handled by the zone data, not by a fixed
    /// offset. If the host has no zone data the job falls back to <see cref="FallbackUtcOffsetHours"/> and logs a warning.
    /// </summary>
    public string TimeZoneId { get; set; } = "Asia/Damascus";

    /// <summary>Used only when <see cref="TimeZoneId"/> cannot be resolved on the host.</summary>
    public int FallbackUtcOffsetHours { get; set; } = 3;

    /// <summary>Requests the escalation job examines in one pass.</summary>
    public int EscalationBatchSize { get; set; } = 50;

    /// <summary>Requests older than this many days are no longer touched by the job (they stay visible to the administrator).</summary>
    public int EscalationHorizonDays { get; set; } = 60;

    /// <summary>
    /// Secret keys (version number to key, at least 32 characters each) for the tracking code HMAC. A code is stored only as an HMAC,
    /// so the key never belongs in Git: set it as <c>Leads__TrackingKeys__1</c> in the environment. Empty = tracking is off (no code is
    /// issued and the tracking endpoints answer 404). Keep an old version here after a rotation so existing codes keep working.
    /// </summary>
    public Dictionary<int, string> TrackingKeys { get; set; } = [];

    /// <summary>The version in <see cref="TrackingKeys"/> used for new codes.</summary>
    public int ActiveTrackingKeyVersion { get; set; } = 1;

    /// <summary>How long after a completion or a closure the repair pass re-sends office and customer notices that did not go out (hours).</summary>
    public int NoticeRepairHours { get; set; } = 6;

    /// <summary>How many times a failed customer notice is retried before the repair pass gives up (the failure stays visible to administrators).</summary>
    public int MaxCustomerNoticeAttempts { get; set; } = 3;

    /// <summary>Cloudflare Turnstile. Empty = no challenge: only the hard caps apply. The secret comes from configuration, never code.</summary>
    public string? TurnstileSiteKey { get; set; }

    public string? TurnstileSecretKey { get; set; }

    /// <summary>
    /// Hostnames a solved challenge may come from (Cloudflare reports where the widget ran). Empty = not checked. Set it to the
    /// site's own host names in Production so a token solved on someone else's page that reuses our public site key is useless.
    /// </summary>
    public List<string> TurnstileAllowedHostnames { get; set; } = [];
}
