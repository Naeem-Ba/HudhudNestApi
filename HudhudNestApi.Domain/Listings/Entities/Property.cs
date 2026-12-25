using System.Linq.Expressions;
using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Messaging.Entities;
using HudhudNestApi.Domain.Users.Entities;


namespace HudhudNestApi.Domain.Listings.Entities;

/// <summary>
/// Core listing entity. Represents a real estate property for rent or sale.
/// DDD: private setters + factory method + domain methods enforce business rules.
/// </summary>
public class Property : AuditableEntity
{
    // -- Core Info ----------------------------------------------
    public string Title { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;

    // -- Address (flat — no FK to Cities table for now) ---------
    // For global support: store free-text city + ISO country code.
    // If you later add a Cities catalog, add a nullable CityId FK here.
    public string Street { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string? Region { get; set; }          // State / Governorate / Province
    /// <summary>ISO 3166-1 alpha-2 country code (e.g. "DE", "SY", "US").</summary>
    public string CountryCode { get; set; } = "SY";
    public string? PostalCode { get; set; }

    // -- Geo Coordinates ----------------------------------------
    // decimal instead of double: avoids IEEE 754 floating-point errors
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }

    /// <summary>
    /// Growth engine P8: the owner asked to hide the exact spot. Public outputs (detail, lists, near-me search,
    /// map) then show <see cref="LocationPrivacy.Approximate"/> coordinates and no street; the owner and admins
    /// still see the exact pin.
    /// </summary>
    public bool HideExactLocation { get; set; }

    /// <summary>
    /// SEO/privacy audit 2026-12-15 (S-10): whether the PUBLIC (anonymous, indexable, shareable) views must show
    /// an approximate point and no street. True when the owner asked for it, and always for an individual's
    /// listing (no <see cref="AgencyId"/>): there is no stored, explicit "publish my exact spot" consent, and the
    /// form's checkbox defaults to off, so an unchecked box cannot be read as consent. An office lists on behalf of a
    /// business and keeps deciding through <see cref="HideExactLocation"/>. The owner and admins still see the exact
    /// pin. Every public reader goes through this rule (or <see cref="HidesExactLocationFromPublicExpression"/> in SQL).
    /// </summary>
    public bool HidesExactLocationFromPublic => HideExactLocation || AgencyId == null;

    /// <summary>The same rule as <see cref="HidesExactLocationFromPublic"/>, translatable to SQL for query projections.</summary>
    public static readonly System.Linq.Expressions.Expression<Func<Property, bool>> HidesExactLocationFromPublicExpression =
        p => p.HideExactLocation || p.AgencyId == null;

    // -- Listing Type -------------------------------------------
    // Replaces two nullable booleans (ZumMieten / ZumKaufen)
    // Enum prevents the invalid state: ForRent=false & ForSale=false
    public ListingType ListingType { get; set; }

    // -- Pricing ------------------------------------------------
    public decimal? ColdRent { get; set; }   // Monthly cold rent
    public decimal? WarmRent { get; set; }   // Monthly warm rent (incl. utilities)
    public decimal? PurchasePrice { get; set; }   // Sale price
    public decimal? AdditionalCosts { get; set; }   // Monthly additional costs (Nebenkosten)
    public decimal? Deposit { get; set; }   // Security deposit (Kaution)

    /// <summary>The owner is open to negotiating the price (rent or sale). Shown on the listing detail page only.</summary>
    public bool IsPriceNegotiable { get; set; }

    /// <summary>ISO 4217 currency code (e.g. "EUR", "USD", "SYP").</summary>
    public string CurrencyCode { get; set; } = "SYP";

    // -- Property Details ---------------------------------------
    public int? Rooms { get; set; }
    /// <summary>
    /// المساحة كما أدخلها المستخدم بوحدة AreaUnit — وليست دائماً بالمتر المربع.
    /// راجع AreaUnit's doc comment: لا يوجد تحويل تلقائي بين الوحدات.
    /// </summary>
    public decimal? Area { get; set; }

    /// <summary>وحدة المساحة أعلاه. الافتراضي SquareMeter — يطابق المعنى التاريخي لهذا الحقل قبل إضافة الوحدات الأخرى.</summary>
    public AreaUnit AreaUnit { get; set; } = AreaUnit.SquareMeter;
    public int? Floor { get; set; }
    public int? TotalFloors { get; set; }
    public DateTime? AvailableFrom { get; set; }

    // -- تفاصيل الإيجار (Rent فقط — الإيجار حالياً محدَّد المدة دائماً) --------
    public DateOnly? RentalStartDate { get; set; }
    public DateOnly? RentalEndDate { get; set; }
    public RentalDurationType? RentalDurationType { get; set; }

    // -- Features -----------------------------------------------
    public bool HasBalcony { get; set; }
    public bool HasElevator { get; set; }
    public bool HasParkingSpace { get; set; }
    public HeatingType HeatingType { get; set; } = HeatingType.Unknown;

    // -- Status / Classification --------------------------------
    public PropertyStatus Status { get; set; } = PropertyStatus.Available;
    public PropertyCondition Condition { get; set; } = PropertyCondition.Unknown;
    public EnergyEfficiencyType EnergyEfficiency { get; set; } = EnergyEfficiencyType.NotAvailable;

    // -- Ownership ----------------------------------------------
    public Guid OwnerId { get; set; }
    public UserAccount? Owner { get; set; }

    /// <summary>
    /// المكتب العقاري الذي نُشر الإعلان باسمه — null للمالك المستقل، وهو حال كل
    /// الإعلانات القائمة.
    ///
    /// هذا حقل إضافي بجانب OwnerId لا بديل عنه: الملكية والمسؤولية تبقيان للمستخدم،
    /// والمكتب مجرد نسبة تُعرض ويمكن التصفية بها. لا يوجد فلتر عام عليه، فلا استعلام
    /// قائم يتأثر، ومغادرة المستخدم لمكتبه لا تحذف إعلاناته ولا تُخفيها.
    /// </summary>
    public Guid? AgencyId { get; private set; }

    /// <summary>
    /// The branch of <see cref="AgencyId"/> the listing is handled from, chosen by its publisher. Optional, and only
    /// ever a branch of the listing's own office (checked by the commands that set it). Cleared whenever the office
    /// attribution changes. A branch removed later simply stops being shown (branches are soft-deleted).
    /// </summary>
    public Guid? AgencyBranchId { get; private set; }

    // -- Publishing ---------------------------------------------
    public bool IsPublished { get; private set; } = true;
    /// <summary>
    /// When the listing first went on the market. Set once and never rewritten: hiding and re-showing a listing,
    /// editing it, or renewing it all leave it alone (listing dates, 2026-12-02). Null for a draft never published.
    /// </summary>
    public DateTime? PublishedAt { get; private set; }

    /// <summary>
    /// When the listing was last actually renewed, that is when its publication window was extended (a paid
    /// extension or an administrator's extension, see <see cref="ExtendPublication"/>). Null while it has never
    /// been renewed, and the first publication is not a renewal. Editing, hiding or re-showing never touch it.
    /// Unlike <see cref="UpdatedAt"/> (touched by edits and by background jobs) this is safe to show to users.
    /// </summary>
    public DateTime? RenewedAt { get; private set; }

    /// <summary>The date users see: the last renewal when there is one, else the original publication.</summary>
    public DateTime? DisplayDate => RenewedAt ?? PublishedAt;

    /// <summary>"renewed" when <see cref="DisplayDate"/> is a renewal, "published" otherwise.</summary>
    public string DisplayDateKind => RenewedAt is null ? "published" : "renewed";

    public DateTime? ExpiresAt { get; set; }

    // -- Administrative take-down (QA Phase 8, P8-D10) -----------
    /// <summary>
    /// When an administrator took this listing down; null while it has not been. A taken-down listing is
    /// unpublished (so every public read path already hides it) and its owner cannot publish or extend it
    /// again - only an administrator can restore it. The owner still sees it, with the reason.
    /// </summary>
    public DateTime? TakenDownAt { get; private set; }

    /// <summary>The administrator who took the listing down.</summary>
    public Guid? TakenDownByUserId { get; private set; }

    /// <summary>Why the listing was taken down; shown to the owner. Always set together with <see cref="TakenDownAt"/>.</summary>
    public string? TakenDownReason { get; private set; }

    public const int MaxTakeDownReasonLength = 500;

    /// <summary>
    /// The fixed take-down reason an administrator's account disable writes (phase 14). Re-enabling the
    /// account lifts exactly the take-downs that carry it, never one an admin made for another reason.
    /// </summary>
    public const string AccountDisabledTakeDownReason = "ACCOUNT_DISABLED";

    /// <summary>
    /// The fixed take-down reason the office plan sweep writes once an agency owner's plan has been expired for longer than
    /// the 30-day grace period. Renewing the plan lifts exactly the take-downs that carry it (AgencyPlanSuspensionHostedService).
    /// </summary>
    public const string AgencyPlanExpiredTakeDownReason =
        "انتهت الخطة المدفوعة لمالك المكتب وانقضت مهلة التجديد؛ تعود الإعلانات للظهور فور تجديد الخطة.";

    /// <summary>
    /// The fixed take-down reason of every listing linked to an office while administration suspends it. Ending the
    /// suspension lifts it and leaves the listing unpublished.
    /// </summary>
    public const string AgencySuspendedTakeDownReason =
        "علّقت الإدارة المكتب المرتبط بهذا الإعلان؛ يبقى الإعلان محفوظاً، ويمكن نشره من جديد بعد انتهاء التعليق.";

    public bool IsTakenDown => TakenDownAt is not null;

    /// <summary>
    /// When the owner was last warned that this listing is about to expire. Null means
    /// no warning is outstanding for the current publication window.
    ///
    /// This exists purely for idempotency: ListingExpiryHostedService sweeps on a timer,
    /// so without a stamp every sweep inside the warning window would raise another
    /// notification. Cleared by ExtendPublication() so the next window warns again.
    /// </summary>
    public DateTime? ExpiryWarningSentAt { get; private set; }

    /// <summary>
    /// When the listing became a closed deal (Sold or Rented); null while it is on the market.
    /// Set by <see cref="ChangeStatus"/> and cleared again if the deal falls through and the
    /// owner returns the listing to Available/Reserved. It starts the clock after which the
    /// listing's photos are compressed to save storage (ListingImageCompactionHostedService).
    /// </summary>
    public DateTime? ClosedAt { get; private set; }

    /// <summary>
    /// When the photos of a closed deal were compressed; null means they are still original.
    /// Idempotency stamp for the compaction sweep, kept even if the deal later reopens so the
    /// same photos are never recompressed.
    /// </summary>
    public DateTime? ImagesCompactedAt { get; private set; }

    /// <summary>
    /// Normalised copy of the searchable text (title, description and place names), maintained
    /// by the database as a stored generated column (see PropertyConfiguration) and read only
    /// by keyword search. Never written from code. The normalisation rules live in
    /// <c>SearchTextNormalizer</c>, which also normalises the query so both sides agree.
    /// </summary>
    public string SearchText { get; private set; } = string.Empty;

    /// <summary>
    /// Last time the owner explicitly confirmed this listing is still available.
    /// Phase-0 "freshness" feature: the frontend shows a staleness banner (and the
    /// search/matching logic can eventually deprioritize) listings that have gone
    /// too long (30 days) without confirmation. Null means never confirmed —
    /// treated the same as stale.
    /// </summary>
    public DateTime? LastConfirmedAvailableAt { get; private set; }


    // ── الموقع الجغرافي المنظَّم ──────────────────────────────────────

    /// <summary>
    /// المحافظة (FK → Governorates).
    /// nullable للتوافق مع البيانات القديمة.
    /// الحقل City الموجود يبقى للتوافق مع السجلات السابقة.
    /// </summary>
    public int? GovernorateId { get; set; }
    public int? DistrictId { get; set; }

    /// <summary>
    /// Manual fallback name when the listing's district isn't in the seeded
    /// Districts table (a small locality not in the ~65-district seed — see
    /// GovernoratesSeed.cs). Mutually exclusive in intent with DistrictId
    /// (the frontend clears one when the other is set). Setting this
    /// auto-submits a LocationSuggestion for admin review — see
    /// LocationSuggestionService.
    /// </summary>
    public string? DistrictText { get; set; }

    public int? NeighborhoodId { get; set; }

    /// <summary>
    /// The most specific catalog place the owner chose (any level from governorate to street), see
    /// <see cref="HudhudNestApi.Domain.Lookups.Entities.Location"/>. The three legacy ids above are kept in step
    /// with it; listings made before the catalog existed get this filled from their most specific legacy id.
    /// </summary>
    public int? LocationId { get; set; }
    public HudhudNestApi.Domain.Lookups.Entities.Location? Location { get; set; }


    /// <summary>
    /// Manual fallback name when the listing's neighborhood isn't in the
    /// seeded Neighborhoods table (true for most of Syria today — see
    /// NeighborhoodsSeed.cs for which districts are actually covered).
    /// Mutually exclusive in intent with NeighborhoodId (the frontend clears
    /// one when the other is set) but nothing at this layer enforces that;
    /// treat NeighborhoodId as authoritative when both are present. Setting
    /// this auto-submits a LocationSuggestion for admin review — see
    /// LocationSuggestionService.
    /// </summary>
    public string? NeighborhoodText { get; set; }

    /// <summary>
    /// أقرب علامة مميزة — جوهري في سوريا.
    /// "بجانب جامع السلطان" أوضح من رقم الشارع.
    /// </summary>
    public string? NearestLandmark { get; set; }

    public string? BuildingNumber { get; set; }
    public string? GoogleMapsUrl { get; set; }

    // ── نوع العقار ──────────────────────────────────────────────────────

    /// <summary>FK → PropertyTypes (شقة/فيلا/محل/أرض)</summary>
    public int? PropertyTypeId { get; set; }

    /// <summary>
    /// الوسيط المسؤول عن الإعلان (إن وجد).
    /// FK → Users (نفس جدول المستخدمين، دور Agent)
    /// </summary>
    public Guid? AgentId { get; set; }

    // ── الوضع القانوني (Critical للسوق السوري) ──────────────────────

    public LegalStatusType LegalStatus { get; set; } = LegalStatusType.Unknown;
    public string? LegalStatusNotes { get; set; }
    public ZoningStatusType ZoningStatus { get; set; } = ZoningStatusType.Unknown;
    public string? ZoningNotes { get; set; }

    /// <summary>هل يوجد نزاع قانوني على العقار؟</summary>
    public bool HasLegalDispute { get; set; }
    public string? LegalDisputeNotes { get; set; }

    // ── مواصفات إضافية ──────────────────────────────────────────────────

    public int? LivingRoomsCount { get; set; }
    public int? KitchenCount { get; set; }
    public int? ParkingCount { get; set; }
    /// <remarks>
    /// P18-D08: dead column - no command, DTO or query reads or writes it (the audit found it always
    /// NULL). Not dropped on purpose: dropping is destructive, so it waits for an explicit decision.
    /// </remarks>
    public int? YearBuilt { get; set; }
    public FurnishingStatus FurnishingStatus { get; set; } = FurnishingStatus.Unfurnished;

    // ── الخدمات والمرافق (خاص بالسوق السوري) ─────────────────────────

    public bool HasElectricity { get; set; }

    /// <summary>ساعات الكهرباء يومياً (0-24) — شائع في سوريا</summary>
    public byte? ElectricityHoursPerDay { get; set; }

    public bool HasGenerator { get; set; }
    public bool HasSolarPanels { get; set; }
    public bool HasWater { get; set; }

    /// <summary>PublicNetwork / Well / Tank / Mixed</summary>
    public string? WaterSource { get; set; }

    /// <summary>أيام وصول المياه أسبوعياً (1-7)</summary>
    public byte? WaterDaysPerWeek { get; set; }

    public bool HasGas { get; set; }
    public bool HasInternet { get; set; }

    /// <summary>ADSL / Fiber / 4G / None</summary>
    public string? InternetType { get; set; }

    public bool HasAC { get; set; }
    public bool HasView { get; set; }
    public string? ViewDescription { get; set; }

    // ── الميتاداتا ─────────────────────────────────────────────────────

    /// <remarks>
    /// P18-D08: dead column since the dedicated view counter (ListingViewCounter/ListingViewEvent)
    /// replaced it; always 0. Kept until an explicit decision to drop it (destructive migration).
    /// </remarks>
    public int ViewsCount { get; set; }

    /// <remarks>
    /// P18-D08: dead column - favourites are counted from the Favorites table; this one is always 0.
    /// Kept until an explicit decision to drop it (destructive migration).
    /// </remarks>
    public int FavoritesCount { get; set; }

    /// <summary>تم التحقق من العقار بالمعاينة الفعلية؟</summary>
    public bool IsVerified { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public Guid? VerifiedByUserId { get; set; }

    /// <summary>
    /// إعلان مميز (مدفوع) — يُرفع في ترتيب نتائج البحث طوال المدة المدفوعة.
    ///
    /// كان هذان الحقلان معطَّلين تماماً: لا كود يقرؤهما ولا يكتبهما، فهرس وحيد فقط.
    /// صارا الآن محكومَين بـ MarkFeatured/ClearFeatured وبمسار دفع، ولذلك أُغلقت
    /// الواضعات (setters): تمييز إعلان صار نتيجة معاملة مالية مكتملة، لا إسناداً
    /// يستطيع أي مُعالِج تنفيذه.
    /// </summary>
    public bool IsFeatured { get; private set; }
    public DateTime? FeaturedUntil { get; private set; }

    // ── Navigation الجديدة ────────────────────────────────────────────

    public Governorate? Governorate { get; set; }
    public District? District { get; set; }
    public Neighborhood? Neighborhood { get; set; }
    public PropertyType? PropertyType { get; set; }
    public UserAccount? Agent { get; set; }

    // -- Navigation ---------------------------------------------
    public ICollection<PropertyImage> Images { get; set; } = new List<PropertyImage>();
    /// <summary>The Ready video (at most one) and any Pending replacement; read only the Ready one for display.</summary>
    public ICollection<PropertyVideo> Videos { get; set; } = new List<PropertyVideo>();
    public ICollection<Message> Messages { get; set; } = new List<Message>();
    public ICollection<PropertyAmenity> PropertyAmenities { get; set; } = new List<PropertyAmenity>();
    public ICollection<Favorite> Favorites { get; set; } = new List<Favorite>();

    // -- DDD: Private constructor (EF Core needs it too) --------
    private Property() { }

    // -- DDD: Factory method — the only way to create a valid Property
    public static Property Create(
        string title,
        string description,
        Guid ownerId,
        ListingType listingType,
        string countryCode = "SY",
        string currencyCode = "SYP",
        bool isPublished = true)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new DomainException("Property title is required.");
        if (string.IsNullOrWhiteSpace(description))
            throw new DomainException("Property description is required.");
        if (ownerId == Guid.Empty)
            throw new DomainException("OwnerId is required.");

        var now = DateTime.UtcNow;

        return new Property
        {
            Id = Guid.NewGuid(),
            Title = title.Trim(),
            Description = description.Trim(),
            OwnerId = ownerId,
            ListingType = listingType,
            CountryCode = countryCode.ToUpperInvariant(),
            CurrencyCode = currencyCode.ToUpperInvariant(),
            IsPublished = isPublished,
            PublishedAt = isPublished ? now : null,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    // -- Domain Methods -----------------------------------------
    public void UpdateTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new DomainException("Property title cannot be empty.");
        Title = title.Trim();
        UpdatedAt = DateTime.UtcNow;
    }

    public void UpdateDescription(string description)
    {
        if (string.IsNullOrWhiteSpace(description))
            throw new DomainException("Description cannot be empty.");
        Description = description.Trim();
        UpdatedAt = DateTime.UtcNow;
    }

    public void Publish()
    {
        if (IsPublished)
            throw new DomainException("Property is already published.");

        EnsureCanBePublished();

        IsPublished = true;
        // The original publication date survives a hide and re-show: showing a hidden listing again is not a new
        // publication and not a renewal (only ExtendPublication renews).
        PublishedAt ??= DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Publishing used to reset ExpiresAt of an Expired listing without payment (QA Phase 8, P8-D03):
    /// the only way back from Expired is the paid extension, and a taken-down listing needs an admin.
    /// Public so a caller can refuse before it spends time on other checks (the image requirement).
    /// </summary>
    public void EnsureCanBePublished()
    {
        if (IsTakenDown)
            throw new InvalidStateTransitionException(
                "أوقفت الإدارة هذا الإعلان ولا يمكن نشره من جديد. تواصل مع الإدارة لاستعادته.");

        if (Status == PropertyStatus.Expired)
            throw new InvalidStateTransitionException(
                "انتهت مدة نشر هذا الإعلان. جدّد النشر عبر التمديد بدل إعادة نشره.");
    }

    public void Unpublish()
    {
        IsPublished = false;
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkAsDeleted(Guid deletedByUserId)
    {
        IsDeleted = true;
        DeletedAt = DateTime.UtcNow;
        DeletedByUserId = deletedByUserId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void ChangeStatus(PropertyStatus newStatus)
    {
        var wasClosed = IsClosedDeal(Status);
        Status = newStatus;
        UpdatedAt = DateTime.UtcNow;

        // Sold/Rented -> Sold/Rented keeps the original closing date; reopening clears it so the
        // photo-compression clock restarts if the listing closes again later.
        if (!IsClosedDeal(newStatus))
            ClosedAt = null;
        else if (!wasClosed)
            ClosedAt = DateTime.UtcNow;
    }

    /// <summary>Stable code of the refusal below, translated by the app.</summary>
    public const string ExpiredExtendOnlyCode = "LISTING_EXPIRED_EXTEND_ONLY";

    /// <summary>
    /// The status moves an owner may make by editing the listing (platform audit 2026-11-18, HN-10;
    /// owner decision the same day). Expired is set only by ListingExpiryHostedService and left only
    /// through a paid extension, so an edit may neither enter it nor leave it. Before this an owner
    /// could set Expired by hand or put an expired listing back to Available, which stayed hidden
    /// (ExpiresAt had passed) and made the expiry sweep notify the owner a second time.
    /// </summary>
    public void EnsureOwnerMayChangeStatusTo(PropertyStatus newStatus)
    {
        if (newStatus == Status)
            return;

        if (Status == PropertyStatus.Expired)
            throw new InvalidStateTransitionException(
                "انتهت مدة نشر هذا الإعلان. جدّد النشر عبر التمديد بدل تغيير حالته.",
                ExpiredExtendOnlyCode);

        if (newStatus == PropertyStatus.Expired)
            throw new InvalidStateTransitionException(
                "حالة \"منتهي\" يضعها النظام عند انتهاء مدة النشر، ولا تُختار يدويًا.",
                ExpiredExtendOnlyCode);

        if (!StatusFitsListingType(newStatus, ListingType))
            throw new InvalidStateTransitionException(
                newStatus == PropertyStatus.Sold
                    ? "لا يمكن وسم إعلان إيجار بأنه \"مباع\"."
                    : "لا يمكن وسم إعلان بيع بأنه \"مؤجر\".",
                StatusNotForListingTypeCode);
    }

    /// <summary>Stable code of the listing-type refusal above, translated by the app.</summary>
    public const string StatusNotForListingTypeCode = "LISTING_STATUS_NOT_FOR_TYPE";

    /// <summary>
    /// Whether a status makes sense for what the listing offers (owner request 2026-11-18): only a
    /// listing for sale can be Sold and only a listing for rent can be Rented; one offered for both
    /// may end either way. Reserved, Available and Archived fit every type. Checked only on a change,
    /// so an older listing that already carries a mismatching status keeps working until it moves.
    /// </summary>
    public static bool StatusFitsListingType(PropertyStatus status, ListingType listingType) => status switch
    {
        PropertyStatus.Sold => listingType is ListingType.ForSale or ListingType.ForRentAndSale,
        PropertyStatus.Rented => listingType is ListingType.ForRent or ListingType.ForRentAndSale,
        _ => true
    };

    /// <summary>Records that the photos of this closed deal were compressed.</summary>
    public void MarkImagesCompacted()
    {
        ImagesCompactedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Notes that compression was tried and did not finish, moving the listing to the back of the
    /// sweep's queue (it orders by UpdatedAt) so one stubborn listing cannot starve the others.
    /// </summary>
    public void MarkImageCompactionAttempted()
    {
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>A deal that was concluded: the listing is documentation now, not an offer.</summary>
    public static bool IsClosedDeal(PropertyStatus status)
        => status == PropertyStatus.Sold || status == PropertyStatus.Rented;

    // -- Public visibility ---------------------------------------
    //
    // One rule, written once (QA Phase 7, P7-D08). Before this, "public" meant IsPublished and
    // not past ExpiresAt in a dozen places while Status was ignored, so an Archived listing
    // stayed in search. The three questions the product asks:
    //
    //   OnMarket          search, lists, map, saved-search matching: Available and Reserved
    //                     listings inside their publication window. A Reserved listing stays
    //                     visible (flagged in the UI) until it sells, rents or returns to
    //                     Available.
    //   PubliclyViewable  the detail page by id: everything OnMarket, plus closed deals, which
    //                     keep a page (with a Sold/Rented badge) because the agency page links
    //                     to them. Archived and Expired never show.
    //   ClosedDealOf      the agency page tabs: Sold or Rented listings only, with no
    //                     publication window, because the record is kept for documentation.

    /// <summary>SQL-translatable twin of the market rule above.</summary>
    public static Expression<Func<Property, bool>> OnMarket(DateTime asOfUtc)
        => property =>
            property.IsPublished &&
            (property.Status == PropertyStatus.Available || property.Status == PropertyStatus.Reserved) &&
            (property.ExpiresAt == null || property.ExpiresAt > asOfUtc);

    public static Expression<Func<Property, bool>> PubliclyViewable(DateTime asOfUtc)
        => property =>
            property.IsPublished &&
            (((property.Status == PropertyStatus.Available || property.Status == PropertyStatus.Reserved) &&
              (property.ExpiresAt == null || property.ExpiresAt > asOfUtc)) ||
             property.Status == PropertyStatus.Sold ||
             property.Status == PropertyStatus.Rented);

    public static Expression<Func<Property, bool>> ClosedDealOf(PropertyStatus closedStatus)
        => property => property.IsPublished && property.Status == closedStatus;

    /// <summary>
    /// Owner explicitly confirms the listing is still available. Cheap, single-tap
    /// action from the frontend — resets the staleness clock without requiring a
    /// full edit. See LastConfirmedAvailableAt.
    /// </summary>
    public void ConfirmStillAvailable()
    {
        LastConfirmedAvailableAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    // -- Listing lifecycle (publication window) ------------------
    //
    // Search already hides a listing whose ExpiresAt has passed (PropertyRepository
    // filters on it), so these methods are not what makes an expired listing invisible.
    // What they add is the part that was missing: a durable status the owner can see and
    // act on, a one-shot warning, and a grace clock that ends in deletion.

    /// <summary>
    /// Records that the owner has been warned about the approaching expiry, so the
    /// scheduler does not warn again for this publication window.
    /// </summary>
    public void MarkExpiryWarningSent()
    {
        ExpiryWarningSentAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Transitions a listing whose publication window has elapsed into Expired and takes
    /// it off the public site. Called only by ListingExpiryHostedService.
    /// </summary>
    /// <exception cref="DomainException">
    /// If ExpiresAt is null. A listing with no expiry date has no window to have elapsed,
    /// and silently expiring it would delete a listing that was never on a clock.
    /// </exception>
    public void MarkExpired()
    {
        if (ExpiresAt is null)
            throw new DomainException("Cannot expire a listing that has no ExpiresAt.");

        Status = PropertyStatus.Expired;
        IsPublished = false;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Grants another publication window — the effect of a paid single-listing extension.
    /// Restores the listing to Available and republishes it.
    /// </summary>
    /// <remarks>
    /// The new window is measured from <paramref name="fromUtc"/> rather than from the old
    /// ExpiresAt: an owner who pays two weeks into the grace period gets a full period from
    /// the day they paid, not a period already partly spent.
    /// </remarks>
    public void ExtendPublication(TimeSpan period, DateTime fromUtc)
    {
        if (period <= TimeSpan.Zero)
            throw new DomainException("Extension period must be positive.");

        // A concluded deal or an archived listing is not an offer with a clock, and extending it used to
        // put a sold listing back on the market (QA Phase 8, P8-D02).
        if (!CanBeExtended)
            throw new InvalidStateTransitionException(
                IsTakenDown
                    ? "أوقفت الإدارة هذا الإعلان ولا يمكن تمديده."
                    : "لا يمكن تمديد إعلان مباع أو مؤجَّر أو مؤرشف.");

        var reviving = Status == PropertyStatus.Expired;

        // An early extension adds to the days that are left instead of discarding them (P8-D04); a
        // listing that already expired starts a fresh window from the payment.
        var windowStart = !reviving && ExpiresAt is { } current && current > fromUtc ? current : fromUtc;

        ExpiresAt = windowStart.Add(period);
        ExpiryWarningSentAt = null;

        // An extension is the one real renewal. PublishedAt stays as it is (except for the first-ever fallback below).
        RenewedAt = fromUtc;

        if (reviving)
        {
            // Only an expired listing is brought back; a Reserved one stays Reserved and an
            // owner-unpublished one stays unpublished.
            Status = PropertyStatus.Available;
            IsPublished = true;
            PublishedAt ??= fromUtc;
        }

        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Whether a publication extension makes sense: not for a concluded deal, an archived listing or one an
    /// administrator took down.
    /// </summary>
    public bool CanBeExtended
        => !IsTakenDown &&
           Status != PropertyStatus.Sold &&
           Status != PropertyStatus.Rented &&
           Status != PropertyStatus.Archived;

    /// <summary>
    /// Takes the listing off the site on an administrator's decision. It is unpublished, so every public
    /// read path hides it, and any featured placement ends. Reversible with <see cref="RestoreFromTakeDown"/>.
    /// </summary>
    public void TakeDown(Guid administratorId, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A reason is required to take a listing down.");

        reason = reason.Trim();
        if (reason.Length > MaxTakeDownReasonLength)
            throw new DomainException($"The reason must be at most {MaxTakeDownReasonLength} characters.");

        if (IsTakenDown)
            throw new InvalidStateTransitionException("هذا الإعلان موقوف من الإدارة مسبقاً.");

        var now = DateTime.UtcNow;
        TakenDownAt = now;
        TakenDownByUserId = administratorId;
        TakenDownReason = reason;
        IsPublished = false;
        IsFeatured = false;
        UpdatedAt = now;
    }

    /// <summary>
    /// Lifts an administrative take-down and publishes the listing again. If its publication window has
    /// meanwhile elapsed the next expiry sweep handles it as usual; an administrator can extend it.
    /// </summary>
    /// <param name="republish">
    /// False when the listing was not public before it was taken down (a draft, or hidden by its owner): lifting a
    /// restriction must not publish what its owner had not published.
    /// </param>
    public void RestoreFromTakeDown(bool republish = true)
    {
        if (!IsTakenDown)
            throw new InvalidStateTransitionException("هذا الإعلان غير موقوف من الإدارة.");

        TakenDownAt = null;
        TakenDownByUserId = null;
        TakenDownReason = null;
        if (republish)
        {
            IsPublished = true;
            PublishedAt ??= DateTime.UtcNow;
        }

        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// The listing stays taken down, but for another reason: one of several restrictions was added or lifted. Keeps the
    /// reason the owner reads in step with the restriction that still holds.
    /// </summary>
    public void ReassignTakeDown(Guid actorId, string reason)
    {
        if (!IsTakenDown)
            throw new InvalidStateTransitionException("هذا الإعلان غير موقوف من الإدارة.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > MaxTakeDownReasonLength)
            throw new DomainException($"A reason of at most {MaxTakeDownReasonLength} characters is required.");

        TakenDownByUserId = actorId;
        TakenDownReason = reason;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Deletes an expired listing once its grace period has run out.
    /// </summary>
    /// <remarks>
    /// Soft delete, deliberately. This sets the same IsDeleted flag MarkAsDeleted() uses,
    /// which the global query filter on Property already honours, so the listing vanishes
    /// from every read path while the row survives for audit and recovery. Nothing in this
    /// codebase physically removes a Property — even repository Remove() is intercepted and
    /// converted to IsDeleted=true — and an automated sweep is the last place to break that.
    ///
    /// DeletedByUserId is left null because no user deleted this; the scheduler did.
    /// </remarks>
    public void MarkExpiredListingDeletedBySystem()
    {
        if (Status != PropertyStatus.Expired)
            throw new DomainException("Only an expired listing can be deleted by the expiry sweep.");

        IsDeleted = true;
        DeletedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;
    }

    // -- Agency attribution --------------------------------------

    /// <summary>
    /// Attributes the listing to an agency, or clears the attribution when passed null.
    /// </summary>
    /// <remarks>
    /// Attribution only. The listing's owner, its visibility and every permission check
    /// are unchanged — nothing in this codebase grants access on the strength of a shared
    /// AgencyId, because a Property still belongs to its OwnerId.
    /// </remarks>
    public void SetAgency(Guid? agencyId)
    {
        var next = agencyId == Guid.Empty ? null : agencyId;
        if (next != AgencyId) AgencyBranchId = null;
        AgencyId = next;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Sets or clears the branch the listing is handled from. The caller checks that the branch belongs to
    /// <see cref="AgencyId"/>; here only the invariant that a branch needs an office is enforced.
    /// </summary>
    public void SetBranch(Guid? branchId)
    {
        var next = branchId == Guid.Empty ? null : branchId;
        if (next is not null && AgencyId is null)
            throw new DomainException("لا يمكن ربط إعلان غير منسوب إلى مكتب بفرع.");

        AgencyBranchId = next;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Hands the listing to another user -- used when its owner's account is deleted and the owner
    /// belonged to an agency, so the listing stays up and inquiries reach the agency owner.
    /// The responsible agent follows the listing only when it was the previous owner.
    /// </summary>
    public void TransferOwnership(Guid newOwnerId, DateTime utcNow)
    {
        if (newOwnerId == Guid.Empty)
            throw new DomainException("A listing cannot be transferred to an empty owner id.");

        var previousOwnerId = OwnerId;
        OwnerId = newOwnerId;
        if (AgentId == previousOwnerId)
            AgentId = newOwnerId;
        UpdatedAt = utcNow;
    }

    /// <summary>
    /// Takes the listing off the public site because its owner's account has been erased
    /// (QA Phase 25 / P5-D01). It becomes Expired with an expiry of now, so the ordinary
    /// expiry sweep deletes it (and its images) once the grace period has run out, instead
    /// of leaving a live listing whose contact person no longer exists. No-op when the
    /// listing is already Expired.
    /// </summary>
    public void ExpireBecauseOwnerWasErased(DateTime utcNow)
    {
        if (Status == PropertyStatus.Expired)
            return;

        Status = PropertyStatus.Expired;
        IsPublished = false;
        if (ExpiresAt is null || ExpiresAt > utcNow)
            ExpiresAt = utcNow;
        UpdatedAt = utcNow;
    }

    // -- Featured placement (paid) -------------------------------

    /// <summary>
    /// Promotes the listing for a paid period, measured from <paramref name="fromUtc"/>.
    /// </summary>
    /// <remarks>
    /// Called only after a FeaturedListingFee transaction has been marked Completed. Like
    /// ExtendPublication, the window runs from the moment of payment rather than from any
    /// previous FeaturedUntil, so a late payer gets the full period they bought.
    ///
    /// Buying again while still featured EXTENDS from the later of "now" and the current
    /// FeaturedUntil, so a second purchase adds to the remaining time instead of throwing
    /// it away. Anything else would quietly charge someone for days they already owned.
    /// </remarks>
    /// <exception cref="DomainException">
    /// If the listing is expired or deleted. Promoting a listing that is not visible would
    /// take money for a placement nobody can see.
    /// </exception>
    public void MarkFeatured(TimeSpan period, DateTime fromUtc)
    {
        if (period <= TimeSpan.Zero)
            throw new DomainException("Featured period must be positive.");

        if (IsDeleted)
            throw new DomainException("لا يمكن تمييز إعلان محذوف.");

        if (Status == PropertyStatus.Expired)
            throw new DomainException("لا يمكن تمييز إعلان منتهٍ — مدّد الإعلان أولاً.");

        var startsFrom = FeaturedUntil is { } until && until > fromUtc
            ? until
            : fromUtc;

        IsFeatured = true;
        FeaturedUntil = startsFrom.Add(period);
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Whether a paid featured placement can be delivered: the listing is published and still on offer. A concluded
    /// deal, an archived or expired listing, one an administrator took down and one the owner switched off are all
    /// invisible to buyers, so promoting them would take money for a placement nobody can see (QA Phase 13, P13-D01).
    /// </summary>
    public bool CanBeFeatured
        => !IsDeleted &&
           !IsTakenDown &&
           IsPublished &&
           Status != PropertyStatus.Sold &&
           Status != PropertyStatus.Rented &&
           Status != PropertyStatus.Archived &&
           Status != PropertyStatus.Expired;

    /// <summary>
    /// Ends the featured placement. Called by the scheduler once FeaturedUntil has passed,
    /// and by an admin reversing a placement.
    /// </summary>
    /// <remarks>
    /// FeaturedUntil is kept rather than nulled: it is the record of what was paid for and
    /// when it ran out. IsFeatured alone decides whether the listing is promoted today.
    /// </remarks>
    public void ClearFeatured()
    {
        IsFeatured = false;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Whether the listing should be promoted at <paramref name="asOfUtc"/>. Guards against
    /// the state where IsFeatured is still true but the paid window has already elapsed —
    /// the sweep clears that within its interval, and read paths must not wait for it.
    /// </summary>
    public bool IsCurrentlyFeatured(DateTime asOfUtc)
        => IsFeatured && FeaturedUntil is { } until && until > asOfUtc;

    /// <summary>
    /// The SQL-translatable twin of <see cref="IsCurrentlyFeatured"/>, for use as an ORDER BY
    /// or WHERE key on IQueryable&lt;Property&gt;. EF Core cannot translate a method call on the
    /// entity, so the rule is deliberately expressed twice — the two sit adjacent so drift is
    /// visible, and PropertySortOrderTests asserts they agree.
    ///
    /// The explicit null check is load-bearing: without it the generated SQL yields NULL for a
    /// row with IsFeatured = true and FeaturedUntil = NULL, and PostgreSQL's ORDER BY ... DESC
    /// puts NULLs first — silently promoting exactly the wrong rows.
    /// </summary>
    public static Expression<Func<Property, bool>> CurrentlyFeatured(DateTime asOfUtc)
        => property =>
            property.IsFeatured &&
            property.FeaturedUntil != null &&
            property.FeaturedUntil > asOfUtc;
}
