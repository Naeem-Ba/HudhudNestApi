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

    /// <summary>An unhandled lead (no office contacted the visitor) older than this is flagged for the administrator.</summary>
    public int UnhandledAfterHours { get; set; } = 24;

    /// <summary>
    /// Most people of one office told about one lead. The selection is deterministic (owner first, then the longest-standing
    /// members), so the same lead always goes to the same people; more than this is logged and shown to the administrator.
    /// </summary>
    public int MaxNotifyRecipientsPerOffice { get; set; } = 20;

    /// <summary>Cloudflare Turnstile. Empty = no challenge: only the hard caps apply. The secret comes from configuration, never code.</summary>
    public string? TurnstileSiteKey { get; set; }

    public string? TurnstileSecretKey { get; set; }

    /// <summary>
    /// Hostnames a solved challenge may come from (Cloudflare reports where the widget ran). Empty = not checked. Set it to the
    /// site's own host names in Production so a token solved on someone else's page that reuses our public site key is useless.
    /// </summary>
    public List<string> TurnstileAllowedHostnames { get; set; } = [];
}
