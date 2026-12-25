using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.ShortStay.Enums;
using HudhudNestApi.Domain.ShortStay.ValueObjects;

namespace HudhudNestApi.Domain.ShortStay.Entities;

/// <summary>
/// Short-stay accommodation listing — a standalone aggregate, only optionally linked to a
/// traditional Property (PropertyId is nullable: most short-stay hosts will never have a
/// Property record at all). DDD: private setters + Create() factory + grouped update
/// methods, same shape as Property/VisitRequest.
/// </summary>
public sealed class ShortStayListing : AuditableEntity
{
    // ── References ────────────────────────────────────────────────
    public Guid OwnerId { get; private set; }
    public Guid? PropertyId { get; private set; }

    /// <summary>
    /// The office the listing was published under, stamped once at creation from the host's membership,
    /// exactly like <c>Property.AgencyId</c>. Null for independent hosts and for every listing created
    /// before this column existed (no backfill: linking those now would be a guess). Attribution only:
    /// ownership, visibility and permissions still follow <see cref="OwnerId"/>.
    /// </summary>
    public Guid? AgencyId { get; private set; }
    public int AccommodationTypeId { get; private set; }

    /// <summary>ISO 4217 code all of this listing's prices (nightly rates, fees, booking totals)
    /// are quoted in. Fixed at creation — existing bookings snapshot amounts without a currency
    /// of their own, so changing it afterwards would silently re-denominate them. Same allowlist
    /// and "SYP" default as Property.CurrencyCode; no conversion is performed anywhere.</summary>
    public string CurrencyCode { get; private set; } = DefaultCurrencyCode;

    public const string DefaultCurrencyCode = "SYP";

    /// <summary>Same three currencies as every other listing: <see cref="Lookups.Constants.MarketCurrencies"/>.</summary>
    public static readonly IReadOnlySet<string> SupportedCurrencyCodes = Lookups.Constants.MarketCurrencies.CodeSet;

    // ── Basic info ────────────────────────────────────────────────
    public string Title { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public int Capacity { get; private set; }
    public int Bedrooms { get; private set; }
    public int Bathrooms { get; private set; }
    public TimeOnly CheckInTime { get; private set; }
    public TimeOnly CheckOutTime { get; private set; }
    public bool SelfCheckInEnabled { get; private set; }

    // ── Booking settings ──────────────────────────────────────────
    public bool InstantBookingEnabled { get; private set; }
    public bool RequestBookingEnabled { get; private set; } = true;

    // ── Location ──────────────────────────────────────────────────
    /// <summary>Null until the host pins the listing on the map — never a fake 0,0 "null island".</summary>
    public decimal? Latitude { get; private set; }
    public decimal? Longitude { get; private set; }
    public int? GovernorateId { get; private set; }
    public int? DistrictId { get; private set; }
    public int? NeighborhoodId { get; private set; }
    public string? City { get; private set; }

    /// <summary>
    /// The place in the platform's one location catalog (Locations), the same column sale/rent listings use.
    /// The older governorate/district/neighborhood ids above are kept in step with it. Null for listings saved
    /// before this column existed until the startup link (LocationLegacySync) fills it from the older ids.
    /// </summary>
    public int? LocationId { get; private set; }

    /// <summary>
    /// Normalised copy of the searchable text (title, description and city), kept by the database as a stored
    /// generated column (see ShortStayListingConfiguration) and read only by the keyword search. Never written
    /// from code. The folding rules are <c>SearchTextNormalizer</c>, which also folds the query so both sides agree.
    /// </summary>
    public string SearchText { get; private set; } = string.Empty;

    public LocationVisibility LocationVisibility { get; private set; } = LocationVisibility.Approximate;

    // ── Amenity extras ────────────────────────────────────────────
    public PoolDetails? PoolDetails { get; private set; }

    // ── Fees (listing-level defaults) ──────────────────────────────
    public decimal CleaningFee { get; private set; }
    public decimal ExtraGuestFee { get; private set; }
    public decimal ExtraBedFee { get; private set; }

    // ── House rules ───────────────────────────────────────────────
    public bool AllowsSmoking { get; private set; }
    public bool AllowsParties { get; private set; }
    public bool AllowsPets { get; private set; }

    /// <summary>Allowed / not allowed / allowed under conditions. <see cref="AllowsPets"/> mirrors it (anything but NotAllowed).</summary>
    public PetsPolicy PetsPolicy { get; private set; } = PetsPolicy.NotAllowed;
    public TimeOnly? QuietHoursStart { get; private set; }
    public TimeOnly? QuietHoursEnd { get; private set; }
    public string? CustomRulesText { get; private set; }

    // ── Cancellation policy (template — snapshotted onto each Booking at creation) ──
    public int CancellationFreeCancellationDays { get; private set; } = 1;
    public bool CancellationDepositRefundable { get; private set; }
    public string? CancellationCustomTermsText { get; private set; }

    /// <summary>Percentage (0-100) of the total stay price required as a deposit at booking
    /// time. Null means no deposit is required — the guest pays in full per PaymentMethod.</summary>
    public decimal? DepositPercentage { get; private set; }

    // ── Lifecycle ─────────────────────────────────────────────────
    public bool IsPublished { get; private set; }
    public DateTime? PublishedAt { get; private set; }

    // ── Administrative take-down (QA Phase 9, P9-D11; mirrors Property) ──
    public const int MaxTakeDownReasonLength = 500;

    public DateTime? TakenDownAt { get; private set; }
    public Guid? TakenDownByUserId { get; private set; }

    /// <summary>Why an administrator took the listing down; shown to the owner. Set together with <see cref="TakenDownAt"/>.</summary>
    public string? TakenDownReason { get; private set; }

    public bool IsTakenDown => TakenDownAt is not null;

    public AccommodationType AccommodationType { get; private set; } = null!;
    public ICollection<RoomType> RoomTypes { get; private set; } = new List<RoomType>();
    public ICollection<ShortStayListingAmenity> ListingAmenities { get; private set; } = new List<ShortStayListingAmenity>();
    public ICollection<ShortStayListingPhoto> Photos { get; private set; } = new List<ShortStayListingPhoto>();

    private ShortStayListing() { }

    /// <summary>Attributes the listing to an office, or clears it when passed null. See <see cref="AgencyId"/>.</summary>
    public void SetAgency(Guid? agencyId)
    {
        AgencyId = agencyId == Guid.Empty ? null : agencyId;
        UpdatedAt = DateTime.UtcNow;
    }

    public static ShortStayListing Create(
        Guid ownerId,
        int accommodationTypeId,
        string title,
        string description,
        int capacity,
        int bedrooms,
        int bathrooms,
        TimeOnly checkInTime,
        TimeOnly checkOutTime,
        decimal? latitude,
        decimal? longitude,
        Guid? propertyId = null,
        string currencyCode = DefaultCurrencyCode)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new DomainException("عنوان الإعلان مطلوب.");

        if (capacity < 1)
            throw new DomainException("سعة الإعلان يجب أن تكون ضيفاً واحداً على الأقل.");

        if (string.IsNullOrWhiteSpace(currencyCode) || !SupportedCurrencyCodes.Contains(currencyCode.Trim()))
            throw new DomainException("رمز العملة غير مدعوم.");

        var (lat, lng) = NormalizeCoordinates(latitude, longitude);

        return new ShortStayListing
        {
            OwnerId = ownerId,
            CurrencyCode = currencyCode.Trim().ToUpperInvariant(),
            PropertyId = propertyId,
            AccommodationTypeId = accommodationTypeId,
            Title = title.Trim(),
            Description = description.Trim(),
            Capacity = capacity,
            Bedrooms = bedrooms,
            Bathrooms = bathrooms,
            CheckInTime = checkInTime,
            CheckOutTime = checkOutTime,
            Latitude = lat,
            Longitude = lng,
        };
    }

    /// <summary>
    /// A pin is both coordinates or neither, inside the valid range, and never the 0,0 default a
    /// client sends when it has no location — that point is in the Atlantic and would be shown to
    /// guests as if it were the property.
    /// </summary>
    public static (decimal? Latitude, decimal? Longitude) NormalizeCoordinates(decimal? latitude, decimal? longitude)
    {
        if (latitude is null && longitude is null)
            return (null, null);

        if (latitude is null || longitude is null)
            throw new DomainException("حدّد خط العرض وخط الطول معًا، أو اتركهما فارغين.");

        if (latitude is < -90m or > 90m || longitude is < -180m or > 180m)
            throw new DomainException("إحداثيات الموقع خارج النطاق المسموح.");

        if (latitude == 0m && longitude == 0m)
            throw new DomainException("حدّد موقع الإعلان على الخريطة.");

        return (latitude, longitude);
    }

    /// <summary>Enough location for a guest to find and place the listing: a city and a map pin.</summary>
    public bool HasLocation => !string.IsNullOrWhiteSpace(City) && Latitude.HasValue && Longitude.HasValue;

    /// <summary>
    /// What a non-owner may see for <see cref="LocationVisibility.Approximate"/>: the pin snapped to a
    /// ~1 km grid (2 decimals), so guests see the area but cannot read the exact address off the map.
    /// </summary>
    public static decimal? ApproximateCoordinate(decimal? value) => value.HasValue ? Math.Round(value.Value, 2) : null;

    // ── Domain update methods ─────────────────────────────────────
    public void UpdateBasicInfo(string title, string description, int capacity, int bedrooms, int bathrooms,
        TimeOnly checkInTime, TimeOnly checkOutTime, bool selfCheckInEnabled)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new DomainException("عنوان الإعلان مطلوب.");
        if (capacity < 1)
            throw new DomainException("سعة الإعلان يجب أن تكون ضيفاً واحداً على الأقل.");

        Title = title.Trim();
        Description = description.Trim();
        Capacity = capacity;
        Bedrooms = bedrooms;
        Bathrooms = bathrooms;
        CheckInTime = checkInTime;
        CheckOutTime = checkOutTime;
        SelfCheckInEnabled = selfCheckInEnabled;
    }

    public void UpdateBookingSettings(bool instantBookingEnabled, bool requestBookingEnabled)
    {
        if (!instantBookingEnabled && !requestBookingEnabled)
            throw new DomainException("يجب تفعيل وضع حجز واحد على الأقل (فوري أو بالطلب).");

        InstantBookingEnabled = instantBookingEnabled;
        RequestBookingEnabled = requestBookingEnabled;
    }

    public void UpdateLocation(decimal? latitude, decimal? longitude, int? governorateId, int? districtId,
        int? neighborhoodId, string? city, LocationVisibility locationVisibility)
    {
        var (lat, lng) = NormalizeCoordinates(latitude, longitude);

        // A live listing must stay findable: clearing its location would leave it published but invisible.
        if (IsPublished && (lat is null || lng is null || string.IsNullOrWhiteSpace(city)))
            throw new DomainException("لا يمكن إزالة موقع إعلان منشور. ألغِ النشر أولًا أو عدّل الموقع.");

        Latitude = lat;
        Longitude = lng;
        GovernorateId = governorateId;
        DistrictId = districtId;
        NeighborhoodId = neighborhoodId;
        City = city;
        LocationVisibility = locationVisibility;
    }

    /// <summary>Links the listing to a catalog place (or clears it). The caller has already validated the place.</summary>
    public void SetLocationId(int? locationId) => LocationId = locationId;

    public void UpdatePoolDetails(PoolDetails? poolDetails) => PoolDetails = poolDetails;

    public void UpdateFees(decimal cleaningFee, decimal extraGuestFee, decimal extraBedFee)
    {
        if (cleaningFee < 0 || extraGuestFee < 0 || extraBedFee < 0)
            throw new DomainException("قيم الرسوم لا يمكن أن تكون سالبة.");

        CleaningFee = cleaningFee;
        ExtraGuestFee = extraGuestFee;
        ExtraBedFee = extraBedFee;
    }

    public void UpdateHouseRules(bool allowsSmoking, bool allowsParties, bool allowsPets,
        TimeOnly? quietHoursStart, TimeOnly? quietHoursEnd, string? customRulesText, PetsPolicy? petsPolicy = null)
    {
        AllowsSmoking = allowsSmoking;
        AllowsParties = allowsParties;
        // A client that only knows the yes/no flag keeps working: the flag decides the policy.
        PetsPolicy = petsPolicy ?? (allowsPets ? PetsPolicy.Allowed : PetsPolicy.NotAllowed);
        AllowsPets = PetsPolicy != PetsPolicy.NotAllowed;
        QuietHoursStart = quietHoursStart;
        QuietHoursEnd = quietHoursEnd;
        CustomRulesText = customRulesText?.Trim();
    }

    public void UpdateCancellationPolicy(int freeCancellationDays, bool depositRefundable, string? customTermsText)
    {
        if (freeCancellationDays < 0)
            throw new DomainException("عدد أيام الإلغاء المجاني لا يمكن أن يكون سالباً.");

        CancellationFreeCancellationDays = freeCancellationDays;
        CancellationDepositRefundable = depositRefundable;
        CancellationCustomTermsText = customTermsText?.Trim();
    }

    public void UpdateDepositPolicy(decimal? depositPercentage)
    {
        if (depositPercentage is < 0 or > 100)
            throw new DomainException("نسبة العربون يجب أن تكون بين 0 و 100.");

        DepositPercentage = depositPercentage;
    }

    /// <summary>
    /// Replaces the full amenity set in one call (not additive) — mirrors how the host-facing
    /// form actually works (a checklist submitted as a whole), and avoids ever accumulating
    /// duplicate rows for the same AmenityId. Does not validate that each id refers to a real,
    /// active Amenity — the FK constraint on ShortStayListingAmenities.AmenityId is the backstop
    /// (same trust level CreatePropertyCommandHandler already applies to PropertyAmenities).
    /// </summary>
    public void SetAmenities(IReadOnlyCollection<Guid> amenityIds)
    {
        ListingAmenities.Clear();
        foreach (var amenityId in amenityIds.Distinct())
        {
            ListingAmenities.Add(new ShortStayListingAmenity { ShortStayListingId = Id, AmenityId = amenityId });
        }
    }

    /// <summary>Builds the immutable snapshot text stored on a Booking at creation time.</summary>
    public string BuildHouseRulesSnapshotText()
    {
        var parts = new List<string>
        {
            AllowsSmoking ? "التدخين مسموح" : "التدخين ممنوع",
            AllowsParties ? "الحفلات مسموحة" : "الحفلات ممنوعة",
            AllowsPets ? "الحيوانات الأليفة مسموحة" : "الحيوانات الأليفة ممنوعة",
        };

        if (QuietHoursStart.HasValue && QuietHoursEnd.HasValue)
            parts.Add($"ساعات الهدوء: {QuietHoursStart.Value:HH\\:mm} - {QuietHoursEnd.Value:HH\\:mm}");

        if (!string.IsNullOrWhiteSpace(CustomRulesText))
            parts.Add(CustomRulesText);

        return string.Join(" | ", parts);
    }

    public void Publish()
    {
        if (IsTakenDown)
            throw new InvalidStateTransitionException("هذا الإعلان موقوف من الإدارة ولا يمكن نشره حتى تُعيده الإدارة.");

        if (RoomTypes.Count == 0)
            throw new DomainException("لا يمكن نشر إعلان بلا أي نوع غرفة/وحدة قابلة للحجز.");

        if (!HasLocation)
            throw new DomainException("حدّد موقع الإعلان (المحافظة ونقطة على الخريطة) قبل نشره.");

        // QA Phase 9 (P9-D09): search sorts by PublishedAt, so publishing again must not move a listing
        // that is already live back to the top of the results.
        if (IsPublished)
            return;

        IsPublished = true;
        PublishedAt = DateTime.UtcNow;
    }

    public void Unpublish() => IsPublished = false;

    /// <summary>
    /// Takes the listing off the site on an administrator's decision: unpublished, so search and detail hide it,
    /// and the owner cannot publish it again. Bookings already made are untouched. Reversible with
    /// <see cref="RestoreFromTakeDown"/>.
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
        UpdatedAt = now;
    }

    /// <summary>Lifts a take-down and publishes the listing again.</summary>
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

    /// <summary>Soft delete — mirrors Property.MarkAsDeleted exactly. The repository's
    /// Remove() call afterward is intercepted by AppDbContext.SaveChangesAsync and converted
    /// to a plain update (IsDeleted/DeletedAt only); DeletedByUserId is not touched by that
    /// generic interceptor, so it must be set here.</summary>
    public void MarkAsDeleted(Guid deletedByUserId)
    {
        IsDeleted = true;
        DeletedAt = DateTime.UtcNow;
        DeletedByUserId = deletedByUserId;
        UpdatedAt = DateTime.UtcNow;
    }
}
