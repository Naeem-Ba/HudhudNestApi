namespace HudhudNestApi.Application.Valuation;

/// <summary>Configuration section "Valuation".</summary>
public sealed class ValuationOptions
{
    public const string SectionName = "Valuation";

    /// <summary>
    /// Whether a request with too few comparable listings is sent to matching real estate offices. Off by default:
    /// the app has no screen yet where an office can see or answer an invitation (GET /api/valuation-office-invitations/mine
    /// and POST .../respond have no consumer), so sending invitations promised the customer answers that could never
    /// come. While off, such a request is closed at once with whatever limited estimate the listings gave, and the
    /// result says the office path is unavailable. Turn it on once the office invitations screen ships.
    /// </summary>
    public bool OfficePathEnabled { get; set; }
}
