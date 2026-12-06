namespace HudhudNestApi.Application.Marketing.HomeCards;

/// <summary>
/// Configuration section "HomeCards": every knob of the smart home carousel. All have safe defaults; nothing here is a
/// secret. The weights are documented in docs/HOME-CARDS.md and pinned by tests, so changing one is a deliberate act.
/// </summary>
public sealed class HomeCardsOptions
{
    public const string SectionName = "HomeCards";

    /// <summary>Master switch. Off = the endpoint answers with an empty list and the page shows its built-in state.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds each card stays before the carousel moves on (clamped 4-30 when served).</summary>
    public int RotationSeconds { get; set; } = 7;

    /// <summary>How long a computed answer is reused, per interest + language (seconds). The answer holds public listings only.</summary>
    public int CacheSeconds { get; set; } = 60;

    // ── Size of the answer ─────────────────────────────────────────────────────────────────────
    /// <summary>Property cards wanted. The search widens its area only until this many suitable ones are found.</summary>
    public int TargetPropertyCards { get; set; } = 6;

    /// <summary>Most featured property cards (so ordinary matches and campaign cards keep room).</summary>
    public int MaxFeaturedCards { get; set; } = 4;

    /// <summary>Most promotional cards in one answer.</summary>
    public int MaxPromoCards { get; set; } = 3;

    /// <summary>A promotional card with at least this priority goes to the first position.</summary>
    public int PinnedPriority { get; set; } = 90;

    /// <summary>After this many property cards one promotional card is slotted in.</summary>
    public int PromoEvery { get; set; } = 3;

    /// <summary>Rows the database returns for scoring (nearest first). Bounds the work whatever the catalogue size.</summary>
    public int CandidateLimit { get; set; } = 120;

    // ── Geographic expansion ───────────────────────────────────────────────────────────────────
    /// <summary>Circles around the area's centre, smallest first (kilometres). The last step is the governorate, then other governorates.</summary>
    public double[] RingsKm { get; set; } = [2, 5, 10, 20];

    /// <summary>
    /// Geographic score per tier, in the order: same neighbourhood, same district, each ring (as many as <see cref="RingsKm"/>),
    /// same governorate, other governorate. Shorter than needed = the last value repeats.
    /// </summary>
    public double[] TierGeoScores { get; set; } = [1.0, 0.95, 0.9, 0.8, 0.65, 0.5, 0.35, 0.15];

    /// <summary>
    /// Listings in a governorate other than the visitor's area are shown only when the match on the visitor's own
    /// specifications is at least <see cref="MinSpecScoreOtherGovernorate"/> and at least two of them were given:
    /// "near but not exact" is fair, "far and vaguely similar" is misleading.
    /// </summary>
    public bool AllowOtherGovernorates { get; set; } = true;

    // ── Scoring ────────────────────────────────────────────────────────────────────────────────
    /// <summary>Lowest match on the visitor's specifications for a listing to be shown at all (0-1).</summary>
    public double MinSpecScore { get; set; } = 0.55;

    public double MinSpecScoreOtherGovernorate { get; set; } = 0.9;

    /// <summary>Weights of the final ranking: specification match, geographic closeness, featured status, recency (any scale; they are normalised).</summary>
    public double MatchWeight { get; set; } = 0.55;
    public double GeoWeight { get; set; } = 0.30;
    public double FeaturedWeight { get; set; } = 0.12;
    public double RecencyWeight { get; set; } = 0.03;

    /// <summary>Days over which the recency part fades from full to zero.</summary>
    public int RecencyDays { get; set; } = 30;

    /// <summary>Weights of each specification inside the match score. A specification the visitor did not give is left out of the average.</summary>
    public double PropertyTypeWeight { get; set; } = 25;
    public double ListingTypeWeight { get; set; } = 30;
    public double PriceWeight { get; set; } = 20;
    public double RoomsWeight { get; set; } = 10;
    public double AreaWeight { get; set; } = 8;
    public double FloorWeight { get; set; } = 4;

    /// <summary>What a listing earns for a specification it has no value for (an optional field left empty must not exclude it).</summary>
    public double MissingValueScore { get; set; } = 0.5;

    /// <summary>Fraction a price may lie outside the wanted range before the price match falls to zero.</summary>
    public double PriceTolerance { get; set; } = 0.30;

    // ── Links ──────────────────────────────────────────────────────────────────────────────────
    /// <summary>Hosts (and their sub-domains) an external card link may point to. Internal paths are always allowed.</summary>
    public string[] AllowedExternalHosts { get; set; } =
    [
        "hudhudnest.com", "facebook.com", "instagram.com", "tiktok.com", "youtube.com", "youtu.be", "t.me", "wa.me"
    ];

    /// <summary>Governorate used for a visitor with no other signal (0 = none: such a visitor gets general featured listings and campaigns).</summary>
    public int DefaultGovernorateId { get; set; }
}
