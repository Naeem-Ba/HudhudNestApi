using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>
/// The one place that creates or renames catalog rows, so the derived columns (normalized key, search text,
/// path, depth), the legacy rows and the history entry are always written together.
/// </summary>
internal sealed class LocationWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly AppDbContext _db;

    public LocationWriter(AppDbContext db) => _db = db;

    public static void Prepare(Location location)
    {
        if (string.IsNullOrWhiteSpace(location.OfficialName))
            location.OfficialName = !string.IsNullOrWhiteSpace(location.NameAr) ? location.NameAr : location.NameEn;
        // An Arabic official name is not an English name: copying it here is what left places such as "جديدة عرطوز"
        // untranslated in the English, German and Turkish interface. Left empty, clients fall back to the Arabic name
        // honestly and the admin catalog shows the gap. A Latin official name is still a usable English name.
        if (string.IsNullOrWhiteSpace(location.NameEn))
            location.NameEn = LocationTextNormalizer.HasArabicLetters(location.OfficialName) ? string.Empty : location.OfficialName;
        if (string.IsNullOrWhiteSpace(location.NameAr)) location.NameAr = location.OfficialName;

        location.NormalizedKey = LocationTextNormalizer.Normalize(location.OfficialName);
        location.SearchText = LocationTextNormalizer.BuildSearchText(location.OfficialName, location.NameAr, location.NameEn, location.NameDe, location.NameTr);
        if (location.NormalizedKey.Length == 0)
            throw new DomainException("The location name has no usable letters.");
        location.UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Adds the row, assigns its id-based path, mirrors it into the legacy tables where they have a place for it, and logs it.</summary>
    public async Task<Location> AddAsync(Location location, Location? parent, Guid? actor, string action, string? reason, CancellationToken ct)
    {
        Location.EnsureValidParent(location.Type, parent);
        Prepare(location);

        location.ParentLocationId = parent?.Id;
        if (parent is not null) location.CountryCode = parent.CountryCode;
        location.CreatedBy ??= actor;

        _db.Locations.Add(location);
        await _db.SaveChangesAsync(ct);

        location.SetPath(parent);
        await EnsureLegacyRowAsync(location, parent, ct);
        await _db.SaveChangesAsync(ct);

        await LogAsync(location.Id, action, actor, reason, null, Snapshot(location), ct);
        return location;
    }

    /// <summary>Creates the approved place for a request (by rule or by an administrator) and points the originating listing at it.</summary>
    public async Task<Location> CreateFromRequestAsync(
        LocationRequest request, Location parent, ApprovalDecision? decision, Guid? approvedBy, string? reason, CancellationToken ct)
    {
        var language = LocationTextNormalizer.GuessLanguage(request.ProposedName);
        var auto = decision?.Outcome == ApprovalOutcome.AutoApprove;
        var fromProvider = request.ExternalProvider is not null && request.ExternalPlaceId is not null;

        var location = new Location
        {
            Type = request.Type,
            CountryCode = parent.CountryCode,
            OfficialName = request.ProposedName,
            NameAr = request.ProposedNameAr ?? (language == "ar" ? request.ProposedName : string.Empty),
            NameEn = request.ProposedNameEn ?? (language != "ar" ? request.ProposedName : string.Empty),
            NameDe = request.ProposedNameDe,
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            Source = fromProvider ? LocationSource.Provider : LocationSource.User,
            ExternalProvider = request.ExternalProvider,
            ExternalPlaceId = request.ExternalPlaceId,
            SourceLicense = fromProvider ? "ODbL-1.0" : null,
            VerificationStatus = auto || approvedBy is not null ? LocationVerificationStatus.Verified : LocationVerificationStatus.Unverified,
            ApprovalStatus = LocationApprovalStatus.Approved,
            ConfidenceScore = request.ConfidenceScore,
            AutoApproved = auto,
            ApprovalReason = reason ?? decision?.Reason,
            ApprovedBy = approvedBy,
            ApprovedAt = DateTime.UtcNow,
            CreatedBy = request.SubmittedByUserId
        };

        await AddAsync(location, parent, approvedBy ?? request.SubmittedByUserId, auto ? "AutoApproved" : "Approved", location.ApprovalReason, ct);
        await PointPropertyAtAsync(request, parent, location, ct);
        return location;
    }

    // The listing that triggered the proposal keeps the parent until the place exists; then it moves down to it.
    private async Task PointPropertyAtAsync(LocationRequest request, Location parent, Location created, CancellationToken ct)
    {
        if (request.PropertyId is not { } propertyId) return;
        var property = await _db.Properties.FirstOrDefaultAsync(p => p.Id == propertyId, ct);
        if (property is null || property.LocationId != parent.Id) return;

        var ids = LocationMapping.PathIds(created.Path).ToList();
        var chain = (await _db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).ToListAsync(ct)).OrderBy(l => l.Depth).ToList();
        var legacy = LocationMapping.LegacyOf(chain.Select(l => new LocationNodeDto(
            l.Id, l.Type.ToString(), l.NameAr, l.NameEn, l.NameDe, l.LegacyGovernorateId, l.LegacyDistrictId, l.LegacyNeighborhoodId, l.NameTr)));

        property.LocationId = created.Id;
        property.GovernorateId = legacy.GovernorateId ?? property.GovernorateId;
        property.DistrictId = legacy.DistrictId ?? property.DistrictId;
        property.NeighborhoodId = legacy.NeighborhoodId ?? property.NeighborhoodId;
        if (created.Type == LocationType.District && legacy.DistrictId is not null) property.DistrictText = null;
        if (created.Type == LocationType.Neighborhood && legacy.NeighborhoodId is not null) property.NeighborhoodText = null;
        await _db.SaveChangesAsync(ct);
    }

    public async Task LogAsync(int locationId, string action, Guid? actor, string? reason, object? before, object? after, CancellationToken ct)
    {
        _db.LocationChanges.Add(new LocationChange
        {
            LocationId = locationId,
            Action = action,
            ActorUserId = actor,
            Reason = reason is { Length: > 500 } ? reason[..500] : reason,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before, Json),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after, Json),
            At = DateTime.UtcNow
        });
        await _db.SaveChangesAsync(ct);
    }

    public static object Snapshot(Location l) => new
    {
        l.Id,
        Type = l.Type.ToString(),
        l.ParentLocationId,
        l.CountryCode,
        l.OfficialName,
        l.NameAr,
        l.NameEn,
        l.NameDe,
        l.NameTr,
        l.Latitude,
        l.Longitude,
        Source = l.Source.ToString(),
        l.ExternalProvider,
        l.ExternalPlaceId,
        Approval = l.ApprovalStatus.ToString(),
        Verification = l.VerificationStatus.ToString(),
        l.IsActive,
        l.IsArchived,
        l.MergedIntoLocationId,
        l.AutoApproved,
        l.ApprovalReason
    };

    /// <summary>
    /// Governorates, districts and neighborhoods also exist in the original tables that older code (saved searches,
    /// agencies, providers, valuation, short stays ...) still reads, so a new one is mirrored there. A neighborhood
    /// that has no district above it cannot be represented in the old tables and simply has no legacy id.
    /// </summary>
    public async Task EnsureLegacyForCommittedAsync(Location location, Location? parent, CancellationToken ct)
    {
        await EnsureLegacyRowAsync(location, parent, ct);
        await _db.SaveChangesAsync(ct);
    }

    private async Task EnsureLegacyRowAsync(Location location, Location? parent, CancellationToken ct)
    {
        if (location.ApprovalStatus != LocationApprovalStatus.Approved) return;

        switch (location.Type)
        {
            case LocationType.Governorate when location.LegacyGovernorateId is null:
                {
                    var governorate = Governorate.Create(location.NameAr, location.NameEn, location.CountryCode,
                        await NextSortAsync(_db.Governorates.Where(g => g.CountryCode == location.CountryCode).Select(g => (int?)g.SortOrder), ct),
                        location.NameDe);
                    governorate.SetTranslations(location.NameDe, location.NameTr);
                    _db.Governorates.Add(governorate);
                    await _db.SaveChangesAsync(ct);
                    location.LegacyGovernorateId = governorate.Id;
                    break;
                }
            case LocationType.District when location.LegacyDistrictId is null:
                {
                    var governorateLocation = await FindAncestorAsync(location, LocationType.Governorate, ct);
                    if (governorateLocation?.LegacyGovernorateId is not { } governorateId) return;

                    var district = District.Create(governorateId, location.NameAr, location.NameEn,
                        await NextSortAsync(_db.Districts.Where(d => d.GovernorateId == governorateId).Select(d => (int?)d.SortOrder), ct));
                    district.SetTranslations(location.NameDe, location.NameTr);
                    _db.Districts.Add(district);
                    await _db.SaveChangesAsync(ct);
                    location.LegacyDistrictId = district.Id;
                    break;
                }
            case LocationType.Neighborhood when location.LegacyNeighborhoodId is null:
                {
                    var districtLocation = await FindAncestorAsync(location, LocationType.District, ct);
                    if (districtLocation?.LegacyDistrictId is not { } districtId) return;

                    var neighborhood = Neighborhood.Create(districtId, location.NameAr, location.NameEn,
                        await NextSortAsync(_db.Neighborhoods.Where(n => n.DistrictId == districtId).Select(n => (int?)n.SortOrder), ct));
                    neighborhood.SetTranslations(location.NameDe, location.NameTr);
                    _db.Neighborhoods.Add(neighborhood);
                    await _db.SaveChangesAsync(ct);
                    location.LegacyNeighborhoodId = neighborhood.Id;
                    break;
                }
        }
    }

    private static async Task<int> NextSortAsync(IQueryable<int?> sorts, CancellationToken ct) =>
        (await sorts.MaxAsync(ct) ?? 0) + 1;

    private async Task<Location?> FindAncestorAsync(Location location, LocationType type, CancellationToken ct)
    {
        var ids = LocationMapping.PathIds(location.Path).Where(id => id != location.Id).ToList();
        return await _db.Locations.Where(l => ids.Contains(l.Id) && l.Type == type).FirstOrDefaultAsync(ct);
    }
}
