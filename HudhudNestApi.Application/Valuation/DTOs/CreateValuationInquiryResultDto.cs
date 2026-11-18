using HudhudNestApi.Application.Pricing;
using HudhudNestApi.Domain.Valuation.Enums;

namespace HudhudNestApi.Application.Valuation.DTOs;

/// <summary>
/// Stage 7 — the customer-facing result of submitting a valuation request: the automatic estimate (the same area
/// price statistics as GET /api/price-estimates), plus what happened next (skip office matching entirely, or how
/// many offices were actually reached and how).
///
/// Mirrors ComparableListingsResult's own settable-property-class convention (a compound
/// "Result" object, not a per-row list DTO) rather than a record — same shape as
/// OfficeMatchingResult.
/// </summary>
public sealed class CreateValuationInquiryResultDto
{
    public Guid InquiryId { get; set; }

    public ValuationInquiryStatus Status { get; set; }

    public DateTime ExpiresAt { get; set; }

    /// <summary>
    /// The automatic estimate: a range of asking prices per m² in the inquiry's area times its size, in one currency,
    /// with sample size, confidence and data dates — or <c>Available = false</c> with a reason when the data is too
    /// thin. Never null. It is a range of asking prices, never a valuation of this property.
    /// </summary>
    public PriceEstimateDto Estimate { get; set; } = null!;

    /// <summary>
    /// Kept only for app versions released before <see cref="Estimate"/> existed: the same estimate projected onto the
    /// old shape (Min = Low, Max = High, Average = Median = Mid, Source = currency code). New clients read
    /// <see cref="Estimate"/>. Never null.
    /// </summary>
    public ComparableListingsResult FastPath { get; set; } = null!;

    /// <summary>True when the automatic estimate is not available, so only an office could answer. Kept at the top
    /// level so a caller never has to reach into Estimate to decide which of the fields below are meaningful.</summary>
    public bool RequiresOfficeValuation { get; set; }

    /// <summary>False while offices cannot receive valuation requests (Valuation:OfficePathEnabled), and for a guest, whom
    /// an office answer could not reach. Then a request that needs offices was closed at once and none of the Office Path
    /// fields below apply.</summary>
    public bool OfficePathAvailable { get; set; }

    /// <summary>
    /// True when this request was sent to local offices: either no estimate was possible, or the
    /// signed-in customer asked for the offices' opinion as well. False for guests, because an
    /// office answer can only be delivered to an account.
    /// </summary>
    public bool OfficesRequested { get; set; }

    // ── Office Path fields — only meaningful when RequiresOfficeValuation is true;
    // left at their defaults (0/false) otherwise. ─────────────────────────────

    public int OfficeMatchCount { get; set; }

    public bool HasMinimumOfficeCoverage { get; set; }

    /// <summary>Stage 4's own "explicit and final" signal — surfaced immediately to the
    /// customer rather than only discovered 24h later when the SLA sweep closes the inquiry.</summary>
    public bool InsufficientOfficeCoverage { get; set; }

    /// <summary>
    /// The Nearby-Governorate disclosure rule: true whenever at least one matched office came
    /// from Level 4 (a neighboring governorate, not the inquiry's own) — the customer must be
    /// told their search was widened beyond their own governorate, since an office that far
    /// away may not be who they expected to hear from.
    /// </summary>
    public bool MatchedNeighboringGovernorate { get; set; }
}
