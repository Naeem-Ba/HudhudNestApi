using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>
/// "Location not found? Suggest adding it." Every proposal is checked by <see cref="LocationApprovalPolicy"/> and the
/// outcome - approved by rule, sent to review, duplicate or refused - is stored with the reasons. Proposing
/// never blocks a listing: the caller saves the listing first and treats this as best effort.
/// </summary>
public sealed class LocationRequestService : ILocationRequestService
{
    private const int MaxRequestsPerUserPerDay = 40;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _db;
    private readonly LocationProofProtector _proofs;

    public LocationRequestService(AppDbContext db, LocationProofProtector proofs)
    {
        _db = db;
        _proofs = proofs;
    }

    public async Task<LocationRequestResultDto> SubmitAsync(Guid userId, SubmitLocationRequestDto dto, CancellationToken ct = default)
    {
        if (!LocationMapping.TryParseType(dto.Type, out var type))
            throw new DomainException("Unknown location type.");

        // Countries and governorates are administrative decisions, never proposals from a listing form.
        if (type is LocationType.Country or LocationType.Governorate)
            throw new DomainException("Only an administrator can add a country or a governorate.");

        var sinceDay = DateTime.UtcNow.AddHours(-24);
        var recent = await _db.LocationRequests.CountAsync(r => r.SubmittedByUserId == userId && r.CreatedAt > sinceDay, ct);
        if (recent >= MaxRequestsPerUserPerDay)
            throw new DomainException("Too many location suggestions today. Please try again tomorrow.");

        var name = (dto.Name ?? string.Empty).Trim();
        var parent = await _db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == dto.ParentLocationId, ct);
        var chain = parent is null ? new List<Location>() : await LoadChainAsync(parent, ct);

        var keys = new[] { name, dto.NameAr, dto.NameEn, dto.NameDe }
            .Select(LocationTextNormalizer.Normalize).Where(k => k.Length > 0).Distinct().ToList();

        var exact = parent is null || keys.Count == 0
            ? new List<Location>()
            : await FindExactAsync(parent.Id, type, keys, ct);

        var similar = parent is null || keys.Count == 0
            ? new List<(Location, double)>()
            : await FindSimilarAsync(parent.Id, type, name, exact.Select(e => e.Id).ToHashSet(), ct);

        var evidence = TrustedEvidence(dto.Proof, type);
        var settings = await _db.LocationPolicySettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new LocationPolicySettings();
        var autoToday = await _db.LocationRequests.CountAsync(r => r.SubmittedByUserId == userId && r.AutoApproved && r.CreatedAt > sinceDay, ct);

        var latitude = dto.Latitude ?? evidence?.Latitude;
        var longitude = dto.Longitude ?? evidence?.Longitude;
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw new DomainException("The coordinates are out of range.");

        var decision = LocationApprovalPolicy.Evaluate(
            new ApprovalInput(type, name, parent, chain, exact, similar, evidence, latitude is not null && longitude is not null, autoToday),
            settings);

        // Someone already asked for the same place and it is still waiting: do not queue it twice.
        if (decision.Outcome == ApprovalOutcome.Review && parent is not null)
        {
            var pending = await _db.LocationRequests.AsNoTracking().FirstOrDefaultAsync(r =>
                r.Status == LocationRequestStatus.Pending && r.ParentLocationId == parent.Id && r.Type == type &&
                r.ProposedName.ToLower() == name.ToLower(), ct);
            if (pending is not null)
                return ToResult(pending);
        }

        var request = new LocationRequest
        {
            Type = type,
            ParentLocationId = parent?.Id ?? dto.ParentLocationId,
            ProposedName = name.Length > 200 ? name[..200] : name,
            ProposedNameAr = Clip(dto.NameAr),
            // An English or German "name" typed in Arabic letters is not a translation; dropping it here keeps the
            // proposal approvable instead of blocking the admin on a field the user filled by mistake.
            ProposedNameEn = LocationTextNormalizer.HasArabicLetters(dto.NameEn) ? null : Clip(dto.NameEn),
            ProposedNameDe = LocationTextNormalizer.HasArabicLetters(dto.NameDe) ? null : Clip(dto.NameDe),
            Latitude = latitude,
            Longitude = longitude,
            Source = evidence is null ? LocationSource.User : LocationSource.Provider,
            ExternalProvider = evidence?.Provider,
            ExternalPlaceId = evidence?.PlaceId,
            SubmittedByUserId = userId,
            PropertyId = await OwnedPropertyAsync(dto.PropertyId, userId, ct),
            ConfidenceScore = decision.Score > 0 ? decision.Score : null,
            DecisionCode = decision.Code,
            DecisionReason = decision.Reason,
            ValidationJson = JsonSerializer.Serialize(decision.Checks, Json),
            DuplicateOfLocationId = decision.DuplicateOfLocationId
        };

        // An invalid parent cannot be stored (foreign key), so a refused proposal is simply answered, not recorded.
        if (decision.Outcome == ApprovalOutcome.Reject)
        {
            request.Status = LocationRequestStatus.Rejected;
            if (parent is null) return ToResult(request);
        }

        switch (decision.Outcome)
        {
            case ApprovalOutcome.Duplicate:
                request.Status = LocationRequestStatus.Duplicate;
                break;
            case ApprovalOutcome.Review:
                request.Status = LocationRequestStatus.Pending;
                break;
            case ApprovalOutcome.AutoApprove:
                request.Status = LocationRequestStatus.Approved;
                request.AutoApproved = true;
                request.ReviewedAt = DateTime.UtcNow;
                break;
        }

        _db.LocationRequests.Add(request);

        if (decision.Outcome == ApprovalOutcome.AutoApprove)
        {
            try
            {
                var location = await new LocationWriter(_db).CreateFromRequestAsync(request, parent!, decision, null, null, ct);
                request.ResultingLocationId = location.Id;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Lost a race with an identical proposal: the place now exists, so this one is a duplicate.
                _db.ChangeTracker.Clear();
                var existing = await FindExactAsync(parent!.Id, type, keys, ct);
                request.Id = Guid.NewGuid();
                request.Status = LocationRequestStatus.Duplicate;
                request.AutoApproved = false;
                request.DecisionCode = ApprovalCodes.ExactDuplicate;
                request.DecisionReason = "A place with this name was created at the same moment.";
                request.DuplicateOfLocationId = existing.FirstOrDefault()?.Id;
                request.ResultingLocationId = null;
                _db.LocationRequests.Add(request);
                await _db.SaveChangesAsync(ct);
            }
        }
        else
        {
            await _db.SaveChangesAsync(ct);
        }

        return ToResult(request);
    }

    public async Task<IReadOnlyList<LocationRequestDto>> GetMineAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await _db.LocationRequests.AsNoTracking()
            .Where(r => r.SubmittedByUserId == userId)
            .OrderByDescending(r => r.CreatedAt).Take(100).ToListAsync(ct);
        return await LocationRequestMapping.ToDtosAsync(_db, rows, includeSubmitter: false, ct);
    }

    private ProviderEvidence? TrustedEvidence(string? proof, LocationType type)
    {
        var evidence = _proofs.TryUnprotect(proof);
        if (evidence is null) return null;
        // A proof for a different kind of place says nothing about this one.
        return string.Equals(evidence.Type, type.ToString(), StringComparison.OrdinalIgnoreCase) ? evidence : null;
    }

    private async Task<List<Location>> LoadChainAsync(Location parent, CancellationToken ct)
    {
        var ids = LocationMapping.PathIds(parent.Path).ToList();
        return (await _db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).ToListAsync(ct)).OrderBy(l => l.Depth).ToList();
    }

    private async Task<List<Location>> FindExactAsync(int parentId, LocationType type, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var candidates = new List<Location>();
        foreach (var key in keys)
        {
            var like = "%" + LocationTextNormalizer.EscapeLike(key) + "%";
            candidates.AddRange(await _db.Locations.AsNoTracking().Include(l => l.Aliases)
                .Where(l => l.ParentLocationId == parentId && l.Type == type && !l.IsArchived && l.ApprovalStatus != LocationApprovalStatus.Rejected &&
                            (EF.Functions.Like(l.SearchText, like, "\\") || l.Aliases.Any(a => a.NormalizedName == key)))
                .Take(50).ToListAsync(ct));
        }

        return candidates.DistinctBy(l => l.Id).Where(l =>
            new[] { l.OfficialName, l.NameAr, l.NameEn, l.NameDe, l.NameTr }.Concat(l.Aliases.Select(a => a.Name))
                .Select(LocationTextNormalizer.Normalize).Any(keys.Contains)).ToList();
    }

    private async Task<List<(Location, double)>> FindSimilarAsync(int parentId, LocationType type, string name, ISet<int> exclude, CancellationToken ct)
    {
        var tokens = LocationTextNormalizer.NormalizeCore(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return new List<(Location, double)>();

        // Prefilter on the longest word, then score in memory: cheap, and independent of any database extension.
        var anchor = tokens.OrderByDescending(t => t.Length).First();
        var prefix = anchor.Length > 3 ? anchor[..3] : anchor;
        var like = "%" + LocationTextNormalizer.EscapeLike(prefix) + "%";

        var candidates = await _db.Locations.AsNoTracking()
            .Where(l => l.ParentLocationId == parentId && l.Type == type && !l.IsArchived && l.ApprovalStatus != LocationApprovalStatus.Rejected &&
                        EF.Functions.Like(l.SearchText, like, "\\"))
            .Take(300).ToListAsync(ct);

        return candidates.Where(l => !exclude.Contains(l.Id))
            .Select(l => (l, new[] { l.OfficialName, l.NameAr, l.NameEn, l.NameDe, l.NameTr }.Max(n => LocationTextNormalizer.Similarity(name, n))))
            .Where(x => x.Item2 >= 0.6)
            .ToList();
    }

    private async Task<Guid?> OwnedPropertyAsync(Guid? propertyId, Guid userId, CancellationToken ct) =>
        propertyId is { } id && await _db.Properties.AsNoTracking().AnyAsync(p => p.Id == id && p.OwnerId == userId, ct) ? id : null;

    private static string? Clip(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : (value.Trim().Length > 200 ? value.Trim()[..200] : value.Trim());

    private static LocationRequestResultDto ToResult(LocationRequest r) => new(
        r.Id, r.Status.ToString(), r.AutoApproved, r.DecisionCode, r.DecisionReason, r.ResultingLocationId, r.DuplicateOfLocationId);
}

internal static class LocationRequestMapping
{
    public static async Task<IReadOnlyList<LocationRequestDto>> ToDtosAsync(
        AppDbContext db, IReadOnlyList<LocationRequest> rows, bool includeSubmitter, CancellationToken ct)
    {
        if (rows.Count == 0) return Array.Empty<LocationRequestDto>();

        var parentIds = rows.Select(r => r.ParentLocationId).Distinct().ToList();
        var parents = await db.Locations.AsNoTracking().Where(l => parentIds.Contains(l.Id)).ToListAsync(ct);
        var nodes = await LocationMapping.LoadNodesAsync(db, parents, ct);
        var parentById = parents.ToDictionary(p => p.Id);

        Dictionary<Guid, string> names = new();
        if (includeSubmitter)
        {
            var userIds = rows.Select(r => r.SubmittedByUserId).Distinct().ToList();
            names = await db.UserAccounts.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => ($"{u.FirstName} {u.LastName}").Trim(), ct);
        }

        return rows.Select(r => new LocationRequestDto(
            r.Id, r.Type.ToString(), r.ParentLocationId,
            parentById.TryGetValue(r.ParentLocationId, out var parent) ? LocationMapping.BuildPath(parent, nodes) : Array.Empty<LocationNodeDto>(),
            r.ProposedName, r.ProposedNameAr, r.ProposedNameEn, r.ProposedNameDe, r.Latitude, r.Longitude,
            r.Source.ToString(), r.ExternalProvider, r.ExternalPlaceId, r.SubmittedByUserId,
            includeSubmitter && names.TryGetValue(r.SubmittedByUserId, out var n) ? n : null,
            r.PropertyId, r.Status.ToString(), r.ConfidenceScore, r.AutoApproved, r.DecisionCode, r.DecisionReason, r.ValidationJson,
            r.DuplicateOfLocationId, r.ResultingLocationId, r.ReviewedByUserId, r.ReviewedAt, r.ReviewNotes, r.CreatedAt)).ToList();
    }
}
