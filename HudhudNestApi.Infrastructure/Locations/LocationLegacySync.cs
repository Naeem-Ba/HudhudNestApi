using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>
/// Builds the catalog from the original Governorates/Districts/Neighborhoods tables and links existing listings
/// to it. Additive and idempotent: nothing in the old tables or on the listings' old columns is changed, and a
/// second run finds nothing to do. Rows that would collide with an existing sibling are reported, not forced.
/// </summary>
public sealed class LocationLegacySync : ILocationLegacySync
{
    private static readonly Dictionary<string, (string Ar, string En, string De, string Tr)> CountryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SY"] = ("سوريا", "Syria", "Syrien", "Suriye"),
        ["DE"] = ("ألمانيا", "Germany", "Deutschland", "Almanya"),
        ["LB"] = ("لبنان", "Lebanon", "Libanon", "Lübnan"),
        ["JO"] = ("الأردن", "Jordan", "Jordanien", "Ürdün"),
        ["TR"] = ("تركيا", "Türkiye", "Türkei", "Türkiye"),
        ["IQ"] = ("العراق", "Iraq", "Irak", "Irak"),
        ["EG"] = ("مصر", "Egypt", "Ägypten", "Mısır"),
        ["SA"] = ("السعودية", "Saudi Arabia", "Saudi-Arabien", "Suudi Arabistan"),
        ["AE"] = ("الإمارات", "United Arab Emirates", "Vereinigte Arabische Emirate", "Birleşik Arap Emirlikleri")
    };

    private readonly AppDbContext _db;
    private readonly ILogger<LocationLegacySync> _logger;

    public LocationLegacySync(AppDbContext db, ILogger<LocationLegacySync> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<LocationSyncReportDto> SyncAllAsync(CancellationToken ct = default)
    {
        var report = await SyncStructureAsync(ct);
        var (linked, without) = await LinkPropertiesAsync(ct);
        linked += await LinkShortStaysAsync(ct);
        report = report with { PropertiesLinked = linked, PropertiesWithoutLocation = without };

        _logger.LogInformation(
            "Location sync: governorates +{G}, districts +{D}, neighborhoods +{N}, countries +{C}, properties linked {P}, unmappable {U}.",
            report.GovernoratesLinked, report.DistrictsLinked, report.NeighborhoodsLinked, report.CountriesCreated, report.PropertiesLinked, report.Unmappable);
        return report;
    }

    public async Task EnsureForLegacyDistrictAsync(int districtId, CancellationToken ct = default) => await SyncStructureAsync(ct);

    public async Task EnsureForLegacyNeighborhoodAsync(int neighborhoodId, CancellationToken ct = default) => await SyncStructureAsync(ct);

    private async Task<LocationSyncReportDto> SyncStructureAsync(CancellationToken ct)
    {
        var governorates = await _db.Governorates.AsNoTracking().OrderBy(g => g.SortOrder).ToListAsync(ct);
        var districts = await _db.Districts.AsNoTracking().OrderBy(d => d.SortOrder).ToListAsync(ct);
        var neighborhoods = await _db.Neighborhoods.AsNoTracking().OrderBy(n => n.SortOrder).ToListAsync(ct);

        var existing = await _db.Locations.Where(l => l.ParentLocationId != null || l.Type == LocationType.Country).ToListAsync(ct);
        var countries = existing.Where(l => l.Type == LocationType.Country).ToDictionary(l => l.CountryCode, StringComparer.OrdinalIgnoreCase);
        var siblingKeys = existing
            .Where(l => !l.IsArchived && l.ApprovalStatus != LocationApprovalStatus.Rejected)
            .Select(l => (l.ParentLocationId, l.Type, l.NormalizedKey))
            .ToHashSet();

        var countriesCreated = 0;
        foreach (var code in governorates.Select(g => g.CountryCode.ToUpperInvariant()).Distinct())
        {
            if (countries.ContainsKey(code)) continue;
            var names = CountryNames.TryGetValue(code, out var n) ? n : (code, code, code, code);
            var country = new Location
            {
                Type = LocationType.Country,
                CountryCode = code,
                NameAr = names.Item1,
                NameEn = names.Item2,
                NameDe = names.Item3,
                NameTr = names.Item4,
                OfficialName = names.Item2,
                Source = LocationSource.Legacy,
                VerificationStatus = LocationVerificationStatus.Unverified,
                ApprovalStatus = LocationApprovalStatus.Approved,
                ApprovalReason = "Created from the governorate country codes."
            };
            LocationWriter.Prepare(country);
            _db.Locations.Add(country);
            await _db.SaveChangesAsync(ct);
            country.SetPath(null);
            await _db.SaveChangesAsync(ct);
            countries[code] = country;
            countriesCreated++;
        }

        var governorateByLegacy = existing.Where(l => l.LegacyGovernorateId != null).ToDictionary(l => l.LegacyGovernorateId!.Value);
        var districtByLegacy = existing.Where(l => l.LegacyDistrictId != null).ToDictionary(l => l.LegacyDistrictId!.Value);
        var neighborhoodByLegacy = existing.Where(l => l.LegacyNeighborhoodId != null).ToDictionary(l => l.LegacyNeighborhoodId!.Value);

        int gAdded = 0, dAdded = 0, nAdded = 0, unmappable = 0;

        foreach (var g in governorates.Where(g => !governorateByLegacy.ContainsKey(g.Id)))
        {
            var parent = countries[g.CountryCode.ToUpperInvariant()];
            var row = NewLegacyRow(LocationType.Governorate, parent, g.NameAr, g.NameEn, g.NameDe, g.SortOrder, g.IsActive, g.NameTr);
            row.LegacyGovernorateId = g.Id;
            if (!siblingKeys.Add((parent.Id, row.Type, row.NormalizedKey))) { unmappable++; continue; }
            _db.Locations.Add(row);
            governorateByLegacy[g.Id] = row;
            gAdded++;
        }
        await SavePathsAsync(governorateByLegacy.Values.Where(l => l.Id == 0 || l.Path == "/"), countries.Values.ToDictionary(c => c.Id), ct);

        foreach (var d in districts.Where(d => !districtByLegacy.ContainsKey(d.Id)))
        {
            if (!governorateByLegacy.TryGetValue(d.GovernorateId, out var parent)) { unmappable++; continue; }
            var row = NewLegacyRow(LocationType.District, parent, d.NameAr, d.NameEn, d.NameDe, d.SortOrder, d.IsActive, d.NameTr);
            row.LegacyDistrictId = d.Id;
            if (!siblingKeys.Add((parent.Id, row.Type, row.NormalizedKey))) { unmappable++; continue; }
            _db.Locations.Add(row);
            districtByLegacy[d.Id] = row;
            dAdded++;
        }
        await SavePathsAsync(districtByLegacy.Values.Where(l => l.Id == 0 || l.Path == "/"), governorateByLegacy.Values.ToDictionary(c => c.Id), ct);

        foreach (var n in neighborhoods.Where(n => !neighborhoodByLegacy.ContainsKey(n.Id)))
        {
            if (!districtByLegacy.TryGetValue(n.DistrictId, out var parent)) { unmappable++; continue; }
            var row = NewLegacyRow(LocationType.Neighborhood, parent, n.NameAr, n.NameEn, n.NameDe, n.SortOrder, n.IsActive, n.NameTr);
            row.LegacyNeighborhoodId = n.Id;
            if (!siblingKeys.Add((parent.Id, row.Type, row.NormalizedKey))) { unmappable++; continue; }
            _db.Locations.Add(row);
            neighborhoodByLegacy[n.Id] = row;
            nAdded++;
        }
        await SavePathsAsync(neighborhoodByLegacy.Values.Where(l => l.Id == 0 || l.Path == "/"), districtByLegacy.Values.ToDictionary(c => c.Id), ct);

        return new LocationSyncReportDto(
            governorates.Count, districts.Count, neighborhoods.Count,
            countriesCreated, gAdded, dAdded, nAdded, 0, 0, unmappable);
    }

    private static Location NewLegacyRow(LocationType type, Location parent, string nameAr, string nameEn, string? nameDe, int sortOrder, bool isActive, string? nameTr = null)
    {
        var row = new Location
        {
            Type = type,
            ParentLocationId = parent.Id,
            CountryCode = parent.CountryCode,
            NameAr = nameAr,
            NameEn = nameEn,
            NameDe = nameDe,
            NameTr = nameTr,
            OfficialName = nameAr,
            SortOrder = sortOrder,
            IsActive = isActive,
            Source = LocationSource.Legacy,
            ApprovalStatus = LocationApprovalStatus.Approved,
            VerificationStatus = LocationVerificationStatus.Unverified,
            ApprovalReason = "Copied from the original lookup tables."
        };
        LocationWriter.Prepare(row);
        return row;
    }

    // Ids are generated by the database, so the path (which contains the id) is set in a second save.
    private async Task SavePathsAsync(IEnumerable<Location> created, IReadOnlyDictionary<int, Location> parents, CancellationToken ct)
    {
        var pending = created.ToList();
        if (pending.Count == 0) return;
        await _db.SaveChangesAsync(ct);
        foreach (var row in pending)
            row.SetPath(row.ParentLocationId is { } p && parents.TryGetValue(p, out var parent) ? parent : null);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Same rule as for properties, for the short-stay table: the most specific old id decides, only LocationId is written.</summary>
    private async Task<int> LinkShortStaysAsync(CancellationToken ct)
    {
        if (!(_db.Database.ProviderName ?? string.Empty).Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            return 0;

        var linked = 0;
        linked += await _db.Database.ExecuteSqlRawAsync("""
            UPDATE "ShortStayListings" s SET "LocationId" = l."Id"
            FROM "Locations" l
            WHERE s."LocationId" IS NULL AND s."NeighborhoodId" IS NOT NULL AND l."LegacyNeighborhoodId" = s."NeighborhoodId"
            """, ct);
        linked += await _db.Database.ExecuteSqlRawAsync("""
            UPDATE "ShortStayListings" s SET "LocationId" = l."Id"
            FROM "Locations" l
            WHERE s."LocationId" IS NULL AND s."DistrictId" IS NOT NULL AND l."LegacyDistrictId" = s."DistrictId"
            """, ct);
        linked += await _db.Database.ExecuteSqlRawAsync("""
            UPDATE "ShortStayListings" s SET "LocationId" = l."Id"
            FROM "Locations" l
            WHERE s."LocationId" IS NULL AND s."GovernorateId" IS NOT NULL AND l."LegacyGovernorateId" = s."GovernorateId"
            """, ct);
        return linked;
    }

    private async Task<(int Linked, int Without)> LinkPropertiesAsync(CancellationToken ct)
    {
        if (!(_db.Database.ProviderName ?? string.Empty).Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            return (0, 0);

        // Most specific old id wins. Nothing else on the listing is touched.
        var linked = 0;
        linked += await _db.Database.ExecuteSqlRawAsync("""
            UPDATE "Properties" p SET "LocationId" = l."Id"
            FROM "Locations" l
            WHERE p."LocationId" IS NULL AND p."NeighborhoodId" IS NOT NULL AND l."LegacyNeighborhoodId" = p."NeighborhoodId"
            """, ct);
        linked += await _db.Database.ExecuteSqlRawAsync("""
            UPDATE "Properties" p SET "LocationId" = l."Id"
            FROM "Locations" l
            WHERE p."LocationId" IS NULL AND p."DistrictId" IS NOT NULL AND l."LegacyDistrictId" = p."DistrictId"
            """, ct);
        linked += await _db.Database.ExecuteSqlRawAsync("""
            UPDATE "Properties" p SET "LocationId" = l."Id"
            FROM "Locations" l
            WHERE p."LocationId" IS NULL AND p."GovernorateId" IS NOT NULL AND l."LegacyGovernorateId" = p."GovernorateId"
            """, ct);

        var without = await _db.Properties.CountAsync(p => p.LocationId == null, ct);
        return (linked, without);
    }
}
