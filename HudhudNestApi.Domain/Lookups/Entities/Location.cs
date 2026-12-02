using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Lookups.Entities;

/// <summary>
/// Level of a <see cref="Location"/>. The numeric value is the level's rank: a child must rank strictly
/// higher than its parent, and levels may be skipped (a district can hang directly under a governorate,
/// a street under a neighborhood or straight under a city). Nothing forces a location to have all five.
/// </summary>
public enum LocationType
{
    Country = 10,
    Governorate = 20,
    City = 30,
    District = 40,
    Neighborhood = 50,
    Street = 60
}

public enum LocationApprovalStatus
{
    /// <summary>Staged (an import batch, or a proposal an administrator has not accepted); never shown publicly.</summary>
    Pending = 0,
    Approved = 1,
    Rejected = 2
}

public enum LocationVerificationStatus
{
    Unverified = 0,
    Verified = 1,
    /// <summary>Sources disagree about this place (name, parent, or position); needs a human.</summary>
    Conflict = 2
}

public enum LocationSource
{
    /// <summary>Copied from the original Governorates/Districts/Neighborhoods tables.</summary>
    Legacy = 0,
    Seed = 1,
    Admin = 2,
    User = 3,
    Provider = 4,
    Import = 5
}

/// <summary>
/// One node of HudhudNest's own geographic catalog (the source of truth for approved places). External map
/// providers only suggest; a place becomes selectable once it exists here as <see cref="LocationApprovalStatus.Approved"/>.
/// The old Governorates/Districts/Neighborhoods tables stay and are kept in step (see the Legacy*Id columns).
/// </summary>
public class Location
{
    public int Id { get; set; }

    /// <summary>ISO 3166-1 alpha-2, repeated on every row so a country filter never needs the tree.</summary>
    public string CountryCode { get; set; } = "SY";

    public LocationType Type { get; set; }
    public int? ParentLocationId { get; set; }

    /// <summary>Ancestor ids from the root down to this row, e.g. "/1/2/17/"; used for subtree queries without recursion.</summary>
    public string Path { get; set; } = "/";

    public int Depth { get; set; }

    public string OfficialName { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string? NameDe { get; set; }

    /// <summary>Turkish name; null falls back to <see cref="NameEn"/>.</summary>
    public string? NameTr { get; set; }

    /// <summary>Normalized official name; with the parent and type it forbids duplicates.</summary>
    public string NormalizedKey { get; set; } = string.Empty;

    /// <summary>All names, normalized and joined by spaces, for substring search (trigram index).</summary>
    public string SearchText { get; set; } = string.Empty;

    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }

    public LocationSource Source { get; set; } = LocationSource.Admin;
    public string? ExternalProvider { get; set; }
    public string? ExternalPlaceId { get; set; }
    public string? SourceLicense { get; set; }

    public LocationVerificationStatus VerificationStatus { get; set; } = LocationVerificationStatus.Unverified;
    public LocationApprovalStatus ApprovalStatus { get; set; } = LocationApprovalStatus.Approved;
    public decimal? ConfidenceScore { get; set; }
    public bool AutoApproved { get; set; }
    public string? ApprovalReason { get; set; }

    public bool IsActive { get; set; } = true;
    public bool IsArchived { get; set; }
    public int SortOrder { get; set; }

    /// <summary>Set when this row was merged into another; the row stays (archived) so history and old links resolve.</summary>
    public int? MergedIntoLocationId { get; set; }

    public Guid? ImportBatchId { get; set; }

    public int? LegacyGovernorateId { get; set; }
    public int? LegacyDistrictId { get; set; }
    public int? LegacyNeighborhoodId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? CreatedBy { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }

    public Location? Parent { get; set; }
    public ICollection<LocationAlias> Aliases { get; set; } = new List<LocationAlias>();

    /// <summary>True when the row may be offered to users and attached to listings.</summary>
    public bool IsSelectable => ApprovalStatus == LocationApprovalStatus.Approved && IsActive && !IsArchived;

    /// <summary>
    /// The structural rule: a child ranks strictly below its parent, a country has no parent and nothing else
    /// may lack one. Because rank only grows downwards a cycle cannot exist; the database enforces the same
    /// rule with a trigger.
    /// </summary>
    public static void EnsureValidParent(LocationType type, Location? parent)
    {
        if (type == LocationType.Country)
        {
            if (parent is not null)
                throw new DomainException("A country cannot have a parent.");
            return;
        }

        if (parent is null)
            throw new DomainException("A parent location is required.");

        if (type <= parent.Type)
            throw new DomainException($"A {type} cannot be placed under a {parent.Type}.");
    }

    public void SetPath(Location? parent)
    {
        Path = parent is null ? $"/{Id}/" : $"{parent.Path}{Id}/";
        Depth = parent is null ? 0 : parent.Depth + 1;
    }
}

public enum LocationAliasKind
{
    Alias = 0,
    AlternateSpelling = 1,
    Historical = 2,
    Transliteration = 3
}

/// <summary>Another name for a place (a variant spelling, an old name, a transliteration). Searched, never shown as the main name.</summary>
public class LocationAlias
{
    public int Id { get; set; }
    public int LocationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>"ar", "en", "de", "tr" or null when the script is mixed or unknown.</summary>
    public string? Language { get; set; }

    public LocationAliasKind Kind { get; set; }
    public LocationSource Source { get; set; } = LocationSource.Admin;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Location? Location { get; set; }
}

/// <summary>Append-only history of what changed in the catalog and why.</summary>
public class LocationChange
{
    public long Id { get; set; }
    public int LocationId { get; set; }
    public string Action { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public string? Reason { get; set; }
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

public enum LocationRequestStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    NeedsCorrection = 3,
    Duplicate = 4,
    Archived = 5
}

/// <summary>
/// A proposal to add a place. Every proposal is recorded together with the checks it went through and the
/// reason it was approved automatically or sent to review, so the decision can be audited later.
/// </summary>
public class LocationRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public LocationType Type { get; set; }
    public int ParentLocationId { get; set; }
    public string ProposedName { get; set; } = string.Empty;
    public string? ProposedNameAr { get; set; }
    public string? ProposedNameEn { get; set; }
    public string? ProposedNameDe { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }

    public LocationSource Source { get; set; } = LocationSource.User;
    public string? ExternalProvider { get; set; }
    public string? ExternalPlaceId { get; set; }

    public Guid SubmittedByUserId { get; set; }
    public Guid? PropertyId { get; set; }

    public LocationRequestStatus Status { get; set; } = LocationRequestStatus.Pending;
    public decimal? ConfidenceScore { get; set; }
    public bool AutoApproved { get; set; }

    /// <summary>Machine-readable decision code, e.g. AUTO_STREET_VERIFIED, ADMIN_LEVEL_REVIEW, POSSIBLE_DUPLICATE.</summary>
    public string? DecisionCode { get; set; }

    public string? DecisionReason { get; set; }

    /// <summary>The checks that were run and their outcome (JSON array), kept for the reviewer.</summary>
    public string? ValidationJson { get; set; }

    public int? DuplicateOfLocationId { get; set; }
    public int? ResultingLocationId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNotes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public enum LocationImportStatus
{
    Staged = 0,
    Committed = 1,
    RolledBack = 2
}

/// <summary>One import run. Rows stay staged (pending, invisible) until the batch is committed, and a batch can be rolled back.</summary>
public class LocationImportBatch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string? License { get; set; }
    public LocationImportStatus Status { get; set; } = LocationImportStatus.Staged;
    public int RowsTotal { get; set; }
    public int RowsStaged { get; set; }
    public int RowsSkipped { get; set; }
    public string? ErrorsJson { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CommittedAt { get; set; }
}

/// <summary>Single-row table (Id = 1) with the rules administrators can tune without a deploy.</summary>
public class LocationPolicySettings
{
    public int Id { get; set; } = 1;
    public bool StreetAutoApprovalEnabled { get; set; } = true;
    public decimal StreetAutoApprovalMinScore { get; set; } = 0.75m;
    public int MaxAutoApprovalsPerUserPerDay { get; set; } = 10;

    /// <summary>Names at least this similar to a sibling count as a possible duplicate (0..1).</summary>
    public decimal FuzzyDuplicateThreshold { get; set; } = 0.85m;

    /// <summary>Kill switch for external lookups; the catalog keeps working with it off.</summary>
    public bool ExternalLookupEnabled { get; set; } = true;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedBy { get; set; }
}
