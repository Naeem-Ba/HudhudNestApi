namespace HudhudNestApi.Application.Agencies.DTOs;

/// <summary>
/// An agency as shown on its public page and in the owner's dashboard.
/// </summary>
public sealed record AgencyDto(
    Guid Id,
    string Name,
    string Slug,
    string? Description,
    string? LogoUrl,
    string? ContactEmail,
    string? ContactPhone,
    string? City,
    string CountryCode,

    /// <summary>
    /// Licence number exactly as the agency typed it. Never validated or verified by this
    /// system — a value being present here says only that someone entered it, and clients
    /// must not present it as accreditation.
    /// </summary>
    string? LicenseNumber,

    Guid OwnerUserId,
    bool IsActive,
    int MemberCount,
    DateTime CreatedAt,
    IReadOnlyList<AgencyMemberDto> Members,

    /// <summary>
    /// المحافظة/المنطقة/الحي المنظَّمون — نفس حقول Property.GovernorateId/DistrictId/
    /// NeighborhoodId. جميعها null لأي مكتب لم يُصنَّف جغرافيًا بعد (مكاتب قديمة أو مكتب
    /// جديد لم يحدد موقعه) — "غير مصنَّف"، وليس خطأ.
    /// </summary>
    int? GovernorateId = null,
    int? DistrictId = null,
    int? NeighborhoodId = null,

    /// <summary>
    /// The owner's plan as it is right now ("NoPlan", "Active", "Expired" or "Cancelled") and when it
    /// ends. Filled only for the caller's own office (GET /api/agencies/me), never on the public
    /// page. It lets the client keep the office visible, with a renewal notice, for the grace period
    /// after the owner's plan ends, for the owner and for every member alike.
    /// </summary>
    string? OwnerPlanStatus = null,
    DateTime? OwnerPlanExpiresAt = null,

    /// <summary>
    /// Administrative verification (offices directory). Only <c>Verified</c> may show a badge; it is set by an
    /// administrator after a real check, never by a plan or a payment.
    /// </summary>
    Domain.Agencies.Enums.AgencyVerificationStatus VerificationStatus = Domain.Agencies.Enums.AgencyVerificationStatus.Unverified,
    DateTime? VerifiedAt = null,

    /// <summary>Live listings attributed to the office: on-market properties, published short stays and
    /// published investment projects it offers. Filled on the public page; null where it was not computed.</summary>
    int? ActiveListingCount = null,

    /// <summary>The office's branches, main first. Filled on the public page and for the owner's own office.</summary>
    IReadOnlyList<HudhudNestApi.Application.Agencies.Directory.AgencyBranchDto>? Branches = null,

    /// <summary>Offices directory P4: a wide banner image, the website (https), the social links and the
    /// weekly opening hours. All optional; empty lists and nulls mean the office has not set them.</summary>
    string? CoverImageUrl = null,
    string? Website = null,
    IReadOnlyList<AgencySocialLinkDto>? SocialLinks = null,
    IReadOnlyList<Domain.Agencies.Profile.AgencyWorkingDay>? WorkingHours = null,

    /// <summary>The live listings behind <see cref="ActiveListingCount"/>, split by kind. Same source, same total.</summary>
    HudhudNestApi.Application.Agencies.Directory.OfficeListingCountsDto? ListingCounts = null,

    /// <summary>The office holds the Founding Office badge (a plain flag; the grant details are administrator-only).</summary>
    bool IsFoundingOffice = false);

/// <summary>
/// One social link. <c>Value</c> is an https URL on that network, except for WhatsApp, where it is a phone
/// number in international form ("+9639…") and the client builds the wa.me link.
/// </summary>
public sealed record AgencySocialLinkDto(Domain.Agencies.Profile.AgencySocialNetwork Network, string Value);

/// <summary>
/// A member of an agency. Deliberately thin: name, avatar, and whether they own the
/// agency. Contact details belong to the member's own profile, not to the agency page.
/// </summary>
public sealed record AgencyMemberDto(
    Guid UserId,
    string DisplayName,
    string? ProfileImageUrl,
    bool IsOwner,
    DateTime? JoinedAt);
