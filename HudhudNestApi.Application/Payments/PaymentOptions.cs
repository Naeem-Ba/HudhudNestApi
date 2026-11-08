namespace HudhudNestApi.Application.Payments;

/// <summary>
/// Configuration section "Payments". Nothing here is a secret: provider credentials are read by each adapter from
/// its own section (Payments:Providers:{code}:*) which only ever comes from environment variables.
/// Every default keeps the whole system switched OFF.
/// </summary>
public sealed class PaymentOptions
{
    public const string SectionName = "Payments";

    /// <summary>Master switch. While false the gateway checkout is hidden and the manual (bank transfer) flow stays.</summary>
    public bool Enabled { get; set; }

    /// <summary>Allows the built-in sandbox provider. Ignored (and refused at boot) in Production.</summary>
    public bool AllowTestProvider { get; set; }

    /// <summary>How long an unpaid order stays open.</summary>
    public int OrderTtlMinutes { get; set; } = 60;

    /// <summary>Where the provider sends the customer back to (web app origin), e.g. https://hudhudnest.com.</summary>
    public string ReturnBaseUrl { get; set; } = string.Empty;

    /// <summary>Discount applied to the yearly price relative to 12 monthly payments. Commercial decision: default 0.</summary>
    public decimal YearlyDiscountPercent { get; set; }

    /// <summary>Version string of the terms the customer accepts (stored with every renewal consent).</summary>
    public string TermsVersion { get; set; } = "2026-11-08";

    /// <summary>Days after payment during which a customer can ask for a refund of a not-yet-consumed purchase.</summary>
    public int RefundRequestWindowDays { get; set; } = 14;

    public TaxOptions Tax { get; set; } = new();

    public SellerOptions Seller { get; set; } = new();

    public sealed class TaxOptions
    {
        /// <summary>Rate used when the billing country has no entry below. Default 0: no tax is invented.</summary>
        public decimal DefaultRatePercent { get; set; }

        /// <summary>true = the displayed price already contains tax (tax is carved out of it); false = tax is added on top.</summary>
        public bool PricesIncludeTax { get; set; }

        /// <summary>ISO 3166-1 alpha-2 → rate in percent, e.g. DE: 19. Set from the company's legal advice only.</summary>
        public Dictionary<string, decimal> RatesByCountry { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class SellerOptions
    {
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string? TaxId { get; set; }
        /// <summary>Country of the legal entity that receives the money (ISO 3166-1 alpha-2).</summary>
        public string Country { get; set; } = string.Empty;

        public bool IsComplete => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Address) && !string.IsNullOrWhiteSpace(Country);
    }
}
