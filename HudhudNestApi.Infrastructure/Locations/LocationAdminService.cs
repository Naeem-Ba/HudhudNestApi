using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>Administrator operations on the catalog. Every change writes a history entry; every endpoint is admin-only (see the controller).</summary>
public sealed class LocationAdminService : ILocationAdminService
{
    private const int MaxReason = 500;
    private readonly AppDbContext _db;
    private readonly LocationWriter _writer;

    public LocationAdminService(AppDbContext db)
    {
        _db = db;
        _writer = new LocationWriter(db);
    }

    // ---------------------------------------------------------------- requests

    public async Task<(IReadOnlyList<LocationRequestDto> Items, int Total)> GetRequestsAsync(
        string? status, string? type, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.LocationRequests.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<LocationRequestStatus>(status, true, out var parsed)) throw new DomainException("Unknown status.");
            query = query.Where(r => r.Status == parsed);
        }
        if (!string.IsNullOrWhiteSpace(type))
        {
            var parsedType = LocationMapping.ParseType(type);
            query = query.Where(r => r.Type == parsedType);
        }

        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Max(1, page);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(r => r.Status == LocationRequestStatus.Pending ? 0 : 1).ThenByDescending(r => r.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return (await LocationRequestMapping.ToDtosAsync(_db, rows, includeSubmitter: true, ct), total);
    }

    public async Task<LocationRequestResultDto> ApproveAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default)
    {
        var request = await OpenRequestAsync(requestId, ct);
        var notes = CleanNotes(review.Notes);

        request.ProposedNameAr = Clean(review.NameAr) ?? request.ProposedNameAr;
        request.ProposedNameEn = Clean(review.NameEn) ?? request.ProposedNameEn;
        request.ProposedNameDe = Clean(review.NameDe) ?? request.ProposedNameDe;
        RejectArabicInLatinNames(request.ProposedNameEn, request.ProposedNameDe);

        var nameProblem = LocationApprovalPolicy.NameProblem(request.ProposedName);
        if (nameProblem is not null) throw new DomainException(nameProblem);

        var parent = await _db.Locations.FirstOrDefaultAsync(l => l.Id == request.ParentLocationId, ct)
            ?? throw new DomainException("The parent place no longer exists.");
        if (!parent.IsSelectable) throw new DomainException("The parent place is archived, inactive or not approved.");
        if (request.Type <= parent.Type) throw new DomainException($"A {request.Type} cannot be placed under a {parent.Type}.");

        var keys = new[] { request.ProposedName, request.ProposedNameAr, request.ProposedNameEn, request.ProposedNameDe }
            .Select(LocationTextNormalizer.Normalize).Where(k => k.Length > 0).Distinct().ToList();
        var existing = await _db.Locations.AsNoTracking().Include(l => l.Aliases)
            .Where(l => l.ParentLocationId == parent.Id && l.Type == request.Type && !l.IsArchived && l.ApprovalStatus != LocationApprovalStatus.Rejected)
            .ToListAsync(ct);
        var clash = existing.FirstOrDefault(l => new[] { l.OfficialName, l.NameAr, l.NameEn, l.NameDe, l.NameTr }.Concat(l.Aliases.Select(a => a.Name))
            .Select(LocationTextNormalizer.Normalize).Any(keys.Contains));
        if (clash is not null)
        {
            request.Status = LocationRequestStatus.Duplicate;
            request.DuplicateOfLocationId = clash.Id;
            request.DecisionCode = ApprovalCodes.ExactDuplicate;
            request.DecisionReason = "A place with this name already exists under the same parent.";
            Stamp(request, adminId, notes);
            await _db.SaveChangesAsync(ct);
            return Result(request);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var location = await _writer.CreateFromRequestAsync(request, parent, null, adminId, notes ?? "Approved by an administrator.", ct);
            request.Status = LocationRequestStatus.Approved;
            request.ResultingLocationId = location.Id;
            request.DecisionCode = "ADMIN_APPROVED";
            request.DecisionReason = notes ?? "Approved by an administrator.";
            Stamp(request, adminId, notes);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DomainException("This place (or its map identity) already exists.");
        }

        return Result(request);
    }

    public async Task<LocationRequestResultDto> RejectAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default) =>
        await CloseAsync(requestId, adminId, review, LocationRequestStatus.Rejected, "ADMIN_REJECTED", ct);

    public async Task<LocationRequestResultDto> NeedsCorrectionAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(review.Notes)) throw new DomainException("Say what needs to be corrected.");
        return await CloseAsync(requestId, adminId, review, LocationRequestStatus.NeedsCorrection, "ADMIN_NEEDS_CORRECTION", ct);
    }

    public async Task<LocationRequestResultDto> MarkDuplicateAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default)
    {
        if (review.DuplicateOfLocationId is not { } target) throw new DomainException("Choose the place this duplicates.");
        if (!await _db.Locations.AnyAsync(l => l.Id == target, ct)) throw new DomainException("The place does not exist.");
        return await CloseAsync(requestId, adminId, review, LocationRequestStatus.Duplicate, "ADMIN_DUPLICATE", ct, duplicateOf: target);
    }

    private async Task<LocationRequestResultDto> CloseAsync(
        Guid requestId, Guid adminId, ReviewLocationRequestDto review, LocationRequestStatus status, string code, CancellationToken ct, int? duplicateOf = null)
    {
        var request = await OpenRequestAsync(requestId, ct);
        var notes = CleanNotes(review.Notes);
        request.Status = status;
        request.DecisionCode = code;
        request.DecisionReason = notes ?? status.ToString();
        request.DuplicateOfLocationId = duplicateOf ?? request.DuplicateOfLocationId;
        Stamp(request, adminId, notes);
        await _db.SaveChangesAsync(ct);
        return Result(request);
    }

    private async Task<LocationRequest> OpenRequestAsync(Guid id, CancellationToken ct)
    {
        var request = await _db.LocationRequests.FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new NotFoundException("Request not found.");
        if (request.Status is not (LocationRequestStatus.Pending or LocationRequestStatus.NeedsCorrection))
            throw new DomainException("This request has already been decided.");
        return request;
    }

    private static void Stamp(LocationRequest request, Guid adminId, string? notes)
    {
        request.ReviewedByUserId = adminId;
        request.ReviewedAt = DateTime.UtcNow;
        request.ReviewNotes = notes;
        request.UpdatedAt = DateTime.UtcNow;
    }

    private static LocationRequestResultDto Result(LocationRequest r) =>
        new(r.Id, r.Status.ToString(), r.AutoApproved, r.DecisionCode, r.DecisionReason, r.ResultingLocationId, r.DuplicateOfLocationId);

    // ---------------------------------------------------------------- catalog

    public async Task<(IReadOnlyList<LocationAdminDto> Items, int Total)> ListAsync(
        int? parentId, string? type, string? queryText, string? approval, bool includeArchived, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.Locations.AsNoTracking().AsQueryable();
        if (!includeArchived) query = query.Where(l => !l.IsArchived);
        if (parentId is { } p) query = query.Where(l => l.ParentLocationId == p);
        if (!string.IsNullOrWhiteSpace(type))
        {
            var parsed = LocationMapping.ParseType(type);
            query = query.Where(l => l.Type == parsed);
        }
        if (!string.IsNullOrWhiteSpace(approval))
        {
            if (!Enum.TryParse<LocationApprovalStatus>(approval, true, out var status)) throw new DomainException("Unknown approval status.");
            query = query.Where(l => l.ApprovalStatus == status);
        }
        var normalized = LocationTextNormalizer.Normalize(queryText);
        if (normalized.Length > 0)
        {
            var like = "%" + LocationTextNormalizer.EscapeLike(normalized) + "%";
            query = query.Where(l => EF.Functions.Like(l.SearchText, like, "\\") || l.Aliases.Any(a => EF.Functions.Like(a.NormalizedName, like, "\\")));
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(1, page);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(l => l.Depth).ThenBy(l => l.SortOrder).ThenBy(l => l.NameEn)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return (await ToAdminDtosAsync(rows, ct), total);
    }

    public async Task<LocationAdminDto> GetAsync(int id, CancellationToken ct = default)
    {
        var row = await _db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct)
            ?? throw new NotFoundException("Location not found.");
        return (await ToAdminDtosAsync(new[] { row }, ct))[0];
    }

    public async Task<LocationAdminDto> CreateAsync(Guid adminId, CreateLocationDto dto, CancellationToken ct = default)
    {
        var type = LocationMapping.ParseType(dto.Type);
        Location? parent = null;
        if (type != LocationType.Country)
        {
            parent = await _db.Locations.FirstOrDefaultAsync(l => l.Id == dto.ParentLocationId, ct)
                ?? throw new DomainException("The parent place does not exist.");
            if (!parent.IsSelectable) throw new DomainException("The parent place is archived, inactive or not approved.");
        }
        else if (string.IsNullOrWhiteSpace(dto.CountryCode) || dto.CountryCode.Trim().Length != 2)
        {
            throw new DomainException("A country needs a two-letter country code.");
        }

        var nameProblem = LocationApprovalPolicy.NameProblem(dto.NameAr) ?? (string.IsNullOrWhiteSpace(dto.NameEn) ? null : LocationApprovalPolicy.NameProblem(dto.NameEn));
        if (nameProblem is not null) throw new DomainException(nameProblem);
        RejectArabicInLatinNames(dto.NameEn, dto.NameDe, dto.NameTr);
        ValidateCoordinates(dto.Latitude, dto.Longitude);

        var location = new Location
        {
            Type = type,
            CountryCode = (dto.CountryCode ?? parent?.CountryCode ?? "SY").Trim().ToUpperInvariant(),
            NameAr = dto.NameAr.Trim(),
            NameEn = (dto.NameEn ?? string.Empty).Trim(),
            NameDe = Clean(dto.NameDe),
            NameTr = Clean(dto.NameTr),
            OfficialName = Clean(dto.OfficialName) ?? dto.NameAr.Trim(),
            Latitude = dto.Latitude,
            Longitude = dto.Longitude,
            Source = LocationSource.Admin,
            VerificationStatus = LocationVerificationStatus.Verified,
            ApprovalStatus = LocationApprovalStatus.Approved,
            ApprovedBy = adminId,
            ApprovedAt = DateTime.UtcNow,
            ApprovalReason = CleanNotes(dto.Reason) ?? "Added by an administrator."
        };

        if (parent is not null && await DuplicateExistsAsync(parent.Id, type, location, null, ct))
            throw new DomainException("A place with this name already exists under the same parent.");

        try
        {
            await _writer.AddAsync(location, parent, adminId, "Created", CleanNotes(dto.Reason), ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DomainException("A place with this name already exists under the same parent.");
        }
        return await GetAsync(location.Id, ct);
    }

    public async Task<LocationAdminDto> UpdateAsync(Guid adminId, int id, UpdateLocationDto dto, CancellationToken ct = default)
    {
        var location = await _db.Locations.Include(l => l.Aliases).FirstOrDefaultAsync(l => l.Id == id, ct)
            ?? throw new NotFoundException("Location not found.");
        var before = LocationWriter.Snapshot(location);

        var oldKeys = new[] { location.OfficialName, location.NameAr, location.NameEn, location.NameDe, location.NameTr }.ToList();
        RejectArabicInLatinNames(dto.NameEn, dto.NameDe, dto.NameTr);
        if (Clean(dto.NameAr) is { } ar) location.NameAr = ar;
        if (Clean(dto.NameEn) is { } en) location.NameEn = en;
        if (dto.NameDe is not null) location.NameDe = Clean(dto.NameDe);
        if (dto.NameTr is not null) location.NameTr = Clean(dto.NameTr);
        if (Clean(dto.OfficialName) is { } official) location.OfficialName = official;
        if (dto.SortOrder is { } sort) location.SortOrder = sort;
        if (dto.ClearCoordinates == true) { location.Latitude = null; location.Longitude = null; }
        else if (dto.Latitude is not null || dto.Longitude is not null)
        {
            ValidateCoordinates(dto.Latitude ?? location.Latitude, dto.Longitude ?? location.Longitude);
            location.Latitude = dto.Latitude ?? location.Latitude;
            location.Longitude = dto.Longitude ?? location.Longitude;
        }
        if (dto.VerificationStatus is not null)
        {
            if (!Enum.TryParse<LocationVerificationStatus>(dto.VerificationStatus, true, out var verification)) throw new DomainException("Unknown verification status.");
            location.VerificationStatus = verification;
        }

        foreach (var name in new[] { location.NameAr, location.NameEn, location.NameDe, location.NameTr, location.OfficialName }.Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            var problem = LocationApprovalPolicy.NameProblem(name);
            if (problem is not null) throw new DomainException(problem);
        }

        LocationWriter.Prepare(location);

        if (location.ParentLocationId is { } parentId && await DuplicateExistsAsync(parentId, location.Type, location, location.Id, ct))
            throw new DomainException("A place with this name already exists under the same parent.");

        // A name that stops being the main name is kept as an alias, so old spellings keep finding the place.
        foreach (var old in oldKeys.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
        {
            var normalized = LocationTextNormalizer.Normalize(old);
            var stillAName = new[] { location.OfficialName, location.NameAr, location.NameEn, location.NameDe, location.NameTr }.Any(n => LocationTextNormalizer.Normalize(n) == normalized);
            if (!stillAName && normalized.Length > 0 && location.Aliases.All(a => a.NormalizedName != normalized))
                location.Aliases.Add(new LocationAlias { Name = old!, NormalizedName = normalized, Language = LocationTextNormalizer.GuessLanguage(old), Kind = LocationAliasKind.Historical, Source = LocationSource.Admin });
        }

        await SaveUniqueAsync(ct);
        await MirrorLegacyAsync(location, ct);
        await _writer.LogAsync(id, "Updated", adminId, CleanNotes(dto.Reason), before, LocationWriter.Snapshot(location), ct);
        return await GetAsync(id, ct);
    }

    public async Task<LocationAdminDto> SetActiveAsync(Guid adminId, int id, bool active, string? reason, CancellationToken ct = default)
    {
        var location = await _db.Locations.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Location not found.");
        var before = LocationWriter.Snapshot(location);
        if (location.IsArchived && active) throw new DomainException("Restore the place from the archive first.");
        location.IsActive = active;
        location.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await MirrorLegacyAsync(location, ct);
        await _writer.LogAsync(id, active ? "Activated" : "Deactivated", adminId, CleanNotes(reason), before, LocationWriter.Snapshot(location), ct);
        return await GetAsync(id, ct);
    }

    public async Task<LocationAdminDto> SetArchivedAsync(Guid adminId, int id, bool archived, string? reason, CancellationToken ct = default)
    {
        var location = await _db.Locations.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Location not found.");
        var before = LocationWriter.Snapshot(location);

        if (archived)
        {
            var hasLiveChildren = await _db.Locations.AnyAsync(c => c.ParentLocationId == id && !c.IsArchived, ct);
            if (hasLiveChildren) throw new DomainException("Archive or move the places inside it first.");
        }
        else if (location.ParentLocationId is { } parentId)
        {
            var parentArchived = await _db.Locations.AnyAsync(l => l.Id == parentId && l.IsArchived, ct);
            if (parentArchived) throw new DomainException("Its parent is archived; restore the parent first.");
            if (await DuplicateExistsAsync(parentId, location.Type, location, location.Id, ct))
                throw new DomainException("A place with this name now exists under the same parent.");
        }

        location.IsArchived = archived;
        // Archiving also switches the place off; restoring is the reverse, otherwise a restored place would stay invisible.
        location.IsActive = !archived;
        location.UpdatedAt = DateTime.UtcNow;
        await SaveUniqueAsync(ct);
        await MirrorLegacyAsync(location, ct);
        await _writer.LogAsync(id, archived ? "Archived" : "Restored", adminId, CleanNotes(reason), before, LocationWriter.Snapshot(location), ct);
        return await GetAsync(id, ct);
    }

    public async Task<LocationAdminDto> AddAliasAsync(Guid adminId, int id, AddAliasDto alias, CancellationToken ct = default)
    {
        var location = await _db.Locations.Include(l => l.Aliases).FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Location not found.");
        var name = Clean(alias.Name);
        var problem = LocationApprovalPolicy.NameProblem(name);
        if (problem is not null) throw new DomainException(problem);

        var normalized = LocationTextNormalizer.Normalize(name);
        if (location.Aliases.Any(a => a.NormalizedName == normalized) || normalized == location.NormalizedKey)
            throw new DomainException("This name is already a name or alias of the place.");

        // An alias that is the main name of a sibling would make the two indistinguishable in search.
        if (location.ParentLocationId is { } parentId)
        {
            var clash = await _db.Locations.AsNoTracking().AnyAsync(l => l.ParentLocationId == parentId && l.Type == location.Type && l.Id != id && !l.IsArchived && l.NormalizedKey == normalized, ct);
            if (clash) throw new DomainException("A sibling place already has this name.");
        }

        var kind = Enum.TryParse<LocationAliasKind>(alias.Kind, true, out var parsedKind) ? parsedKind : LocationAliasKind.Alias;
        location.Aliases.Add(new LocationAlias { Name = name!, NormalizedName = normalized, Language = Clean(alias.Language) ?? LocationTextNormalizer.GuessLanguage(name), Kind = kind, Source = LocationSource.Admin });
        location.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _writer.LogAsync(id, "AliasAdded", adminId, null, null, new { name }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LocationAdminDto> RemoveAliasAsync(Guid adminId, int id, string name, CancellationToken ct = default)
    {
        var normalized = LocationTextNormalizer.Normalize(name);
        var alias = await _db.LocationAliases.FirstOrDefaultAsync(a => a.LocationId == id && a.NormalizedName == normalized, ct)
            ?? throw new NotFoundException("Alias not found.");
        _db.LocationAliases.Remove(alias);
        await _db.SaveChangesAsync(ct);
        await _writer.LogAsync(id, "AliasRemoved", adminId, null, new { name = alias.Name }, null, ct);
        return await GetAsync(id, ct);
    }

    // ---------------------------------------------------------------- merge

    public async Task<MergeLocationsResultDto> MergeAsync(Guid adminId, MergeLocationsDto dto, CancellationToken ct = default)
    {
        if (dto.SourceLocationId == dto.TargetLocationId) throw new DomainException("Choose two different places.");

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        if (_db.Database.IsNpgsql())
        {
            // One merge at a time over these two rows, in a stable order so two opposite merges cannot deadlock.
            var (a, b) = dto.SourceLocationId < dto.TargetLocationId ? (dto.SourceLocationId, dto.TargetLocationId) : (dto.TargetLocationId, dto.SourceLocationId);
            await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({20261109}, {a}), pg_advisory_xact_lock({20261109}, {b})", ct);
        }

        var source = await _db.Locations.Include(l => l.Aliases).FirstOrDefaultAsync(l => l.Id == dto.SourceLocationId, ct) ?? throw new NotFoundException("The place to merge was not found.");
        var target = await _db.Locations.Include(l => l.Aliases).FirstOrDefaultAsync(l => l.Id == dto.TargetLocationId, ct) ?? throw new NotFoundException("The place to merge into was not found.");

        if (source.Type != target.Type) throw new DomainException("Only places of the same level can be merged.");
        if (source.CountryCode != target.CountryCode) throw new DomainException("Places of different countries cannot be merged.");
        if (source.Type == LocationType.Country) throw new DomainException("Countries cannot be merged.");
        if (source.IsArchived || source.MergedIntoLocationId is not null) throw new DomainException("The place to merge is already archived or merged.");
        if (!target.IsSelectable) throw new DomainException("The place to merge into must be active and approved.");
        if (source.Path.StartsWith(target.Path, StringComparison.Ordinal) || target.Path.StartsWith(source.Path, StringComparison.Ordinal))
            throw new DomainException("A place cannot be merged with its own ancestor or descendant.");

        // The old lookup tables are read by saved searches, agencies, providers and others; their ids cannot be re-pointed safely here.
        if (source.LegacyGovernorateId is not null || source.LegacyDistrictId is not null || source.LegacyNeighborhoodId is not null)
            throw new DomainException("This place is also an original lookup entry that other records reference; it cannot be merged yet. Add an alias or archive it instead.");

        var children = await _db.Locations.AsNoTracking().Where(c => c.ParentLocationId == source.Id && !c.IsArchived).ToListAsync(ct);
        if (children.Count > 0)
        {
            var targetKeys = await _db.Locations.AsNoTracking()
                .Where(c => c.ParentLocationId == target.Id && !c.IsArchived && c.ApprovalStatus != LocationApprovalStatus.Rejected)
                .Select(c => new { c.Type, c.NormalizedKey }).ToListAsync(ct);
            var conflict = children.FirstOrDefault(c => targetKeys.Any(t => t.Type == c.Type && t.NormalizedKey == c.NormalizedKey));
            if (conflict is not null)
                throw new DomainException($"'{conflict.NameEn}' exists under both places; merge those first.");
        }

        var before = new { Source = LocationWriter.Snapshot(source), Target = LocationWriter.Snapshot(target) };

        // Children and the whole subtree below them.
        var oldPrefix = source.Path;
        var newPrefix = target.Path;
        var depthDelta = target.Depth - source.Depth;
        var movedChildren = await _db.Locations.Where(c => c.ParentLocationId == source.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.ParentLocationId, target.Id), ct);
        if (_db.Database.IsNpgsql())
        {
            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Locations"
                SET "Path" = {newPrefix} || substr("Path", {oldPrefix.Length + 1}), "Depth" = "Depth" + {depthDelta}
                WHERE "Path" LIKE {LocationTextNormalizer.EscapeLike(oldPrefix) + "%"} AND "Id" <> {source.Id}
                """, ct);
        }

        // Listings: the place and the older ids that follow from the target's chain.
        var ids = LocationMapping.PathIds(target.Path).ToList();
        var chain = (await _db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).ToListAsync(ct)).OrderBy(l => l.Depth).ToList();
        var legacy = LocationMapping.LegacyOf(chain.Select(l => new LocationNodeDto(l.Id, l.Type.ToString(), l.NameAr, l.NameEn, l.NameDe, l.LegacyGovernorateId, l.LegacyDistrictId, l.LegacyNeighborhoodId)));
        // A merge moves listings in bulk, past the change tracker, so their jurisdiction history is written here.
        var now = DateTime.UtcNow;
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "JurisdictionChanges"
                ("Id", "PropertyId", "FromGovernorateId", "ToGovernorateId", "ChangedByUserId", "ActorKind", "ReasonCode", "OccurredAt")
            SELECT gen_random_uuid(), p."Id", p."GovernorateId", {legacy.GovernorateId}::integer, {adminId}, 'Central', 'LOCATION_MERGE', {now}
            FROM "Properties" p
            WHERE p."LocationId" = {source.Id} AND NOT p."IsDeleted" AND p."GovernorateId" IS DISTINCT FROM {legacy.GovernorateId}::integer
            """, ct);
        var movedListings = await _db.Properties.Where(p => p.LocationId == source.Id).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.LocationId, target.Id)
            .SetProperty(p => p.GovernorateId, legacy.GovernorateId)
            .SetProperty(p => p.DistrictId, legacy.DistrictId)
            .SetProperty(p => p.NeighborhoodId, legacy.NeighborhoodId), ct);

        await _db.LocationRequests.Where(r => r.ParentLocationId == source.Id && (r.Status == LocationRequestStatus.Pending || r.Status == LocationRequestStatus.NeedsCorrection))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ParentLocationId, target.Id), ct);
        await _db.LocationRequests.Where(r => r.DuplicateOfLocationId == source.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.DuplicateOfLocationId, target.Id), ct);
        await _db.LocationRequests.Where(r => r.ResultingLocationId == source.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ResultingLocationId, target.Id), ct);

        // Every name of the merged place keeps finding the target.
        var aliasesAdded = 0;
        var targetKeysNow = new[] { target.OfficialName, target.NameAr, target.NameEn, target.NameDe, target.NameTr }.Select(LocationTextNormalizer.Normalize).Concat(target.Aliases.Select(a => a.NormalizedName)).ToHashSet();
        foreach (var name in new[] { source.OfficialName, source.NameAr, source.NameEn, source.NameDe, source.NameTr }.Concat(source.Aliases.Select(a => a.Name)).Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            var normalized = LocationTextNormalizer.Normalize(name);
            if (normalized.Length == 0 || !targetKeysNow.Add(normalized)) continue;
            target.Aliases.Add(new LocationAlias { Name = name!, NormalizedName = normalized, Language = LocationTextNormalizer.GuessLanguage(name), Kind = LocationAliasKind.AlternateSpelling, Source = LocationSource.Admin });
            aliasesAdded++;
        }

        source.IsArchived = true;
        source.IsActive = false;
        source.MergedIntoLocationId = target.Id;
        source.UpdatedAt = DateTime.UtcNow;
        target.SearchText = LocationTextNormalizer.BuildSearchText(target.OfficialName, target.NameAr, target.NameEn, target.NameDe, target.NameTr);
        target.UpdatedAt = DateTime.UtcNow;
        await SaveUniqueAsync(ct);

        await _writer.LogAsync(source.Id, "MergedInto", adminId, CleanNotes(dto.Reason), before, new { target = target.Id, movedChildren, movedListings }, ct);
        await _writer.LogAsync(target.Id, "MergedFrom", adminId, CleanNotes(dto.Reason), null, new { source = source.Id, movedChildren, movedListings, aliasesAdded }, ct);
        await tx.CommitAsync(ct);
        return new MergeLocationsResultDto(source.Id, target.Id, movedChildren, movedListings, aliasesAdded);
    }

    public async Task<IReadOnlyList<LocationChangeDto>> GetChangesAsync(int? locationId, int take, CancellationToken ct = default)
    {
        var query = _db.LocationChanges.AsNoTracking().AsQueryable();
        if (locationId is { } id) query = query.Where(c => c.LocationId == id);
        return await query.OrderByDescending(c => c.At).Take(Math.Clamp(take, 1, 500))
            .Select(c => new LocationChangeDto(c.Id, c.LocationId, c.Action, c.ActorUserId, c.Reason, c.BeforeJson, c.AfterJson, c.At)).ToListAsync(ct);
    }

    // ---------------------------------------------------------------- policy

    public async Task<LocationPolicyDto> GetPolicyAsync(CancellationToken ct = default)
    {
        var s = await _db.LocationPolicySettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new LocationPolicySettings();
        return ToDto(s);
    }

    public async Task<LocationPolicyDto> UpdatePolicyAsync(Guid adminId, UpdateLocationPolicyDto dto, CancellationToken ct = default)
    {
        if (dto.StreetAutoApprovalMinScore is < 0.5m or > 1m) throw new DomainException("The minimum score must be between 0.5 and 1.");
        if (dto.FuzzyDuplicateThreshold is < 0.5m or > 1m) throw new DomainException("The similarity threshold must be between 0.5 and 1.");
        if (dto.MaxAutoApprovalsPerUserPerDay is < 0 or > 1000) throw new DomainException("The daily limit must be between 0 and 1000.");

        var s = await _db.LocationPolicySettings.FirstOrDefaultAsync(ct);
        if (s is null) { s = new LocationPolicySettings(); _db.LocationPolicySettings.Add(s); }
        var before = ToDto(s);
        s.StreetAutoApprovalEnabled = dto.StreetAutoApprovalEnabled;
        s.StreetAutoApprovalMinScore = dto.StreetAutoApprovalMinScore;
        s.MaxAutoApprovalsPerUserPerDay = dto.MaxAutoApprovalsPerUserPerDay;
        s.FuzzyDuplicateThreshold = dto.FuzzyDuplicateThreshold;
        s.ExternalLookupEnabled = dto.ExternalLookupEnabled;
        s.UpdatedAt = DateTime.UtcNow;
        s.UpdatedBy = adminId;
        await _db.SaveChangesAsync(ct);

        // The policy is not tied to one place; its history goes on the root country row so it appears in the same log.
        var anchor = await _db.Locations.AsNoTracking().Where(l => l.Type == LocationType.Country).Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);
        if (anchor is { } a) await _writer.LogAsync(a, "PolicyUpdated", adminId, null, before, ToDto(s), ct);
        return ToDto(s);
    }

    private static LocationPolicyDto ToDto(LocationPolicySettings s) =>
        new(s.StreetAutoApprovalEnabled, s.StreetAutoApprovalMinScore, s.MaxAutoApprovalsPerUserPerDay, s.FuzzyDuplicateThreshold, s.ExternalLookupEnabled, s.UpdatedAt);

    // ---------------------------------------------------------------- import

    public async Task<ImportLocationsResultDto> ImportAsync(Guid adminId, ImportLocationsDto dto, CancellationToken ct = default)
    {
        const int MaxRows = 5000;
        if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.Source)) throw new DomainException("An import needs a name and a source.");
        if (string.IsNullOrWhiteSpace(dto.License)) throw new DomainException("State the licence of the data; data of unknown licence is not imported.");
        if (dto.Rows.Count == 0) throw new DomainException("The file has no rows.");
        if (dto.Rows.Count > MaxRows) throw new DomainException($"At most {MaxRows} rows per import.");

        var issues = new List<ImportRowIssueDto>();
        var staged = new Dictionary<string, Location>(StringComparer.Ordinal);
        var stagedKeys = new HashSet<(int?, LocationType, string)>();
        var parentCache = new Dictionary<int, Location>();
        var rowsStaged = 0;

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        var batch = new LocationImportBatch { Name = dto.Name.Trim(), Source = dto.Source.Trim(), License = dto.License.Trim(), CreatedBy = adminId, RowsTotal = dto.Rows.Count };
        if (!dto.DryRun) { _db.LocationImportBatches.Add(batch); await _db.SaveChangesAsync(ct); }

        foreach (var row in dto.Rows)
        {
            void Issue(string code, string message) => issues.Add(new ImportRowIssueDto(row.Key ?? "?", code, message));

            if (string.IsNullOrWhiteSpace(row.Key)) { Issue("KEY_MISSING", "Every row needs a key."); continue; }
            if (staged.ContainsKey(row.Key)) { Issue("KEY_REPEATED", "The key appears twice."); continue; }
            if (!LocationMapping.TryParseType(row.Type, out var type) || type == LocationType.Country) { Issue("TYPE_INVALID", "Unknown or unsupported type."); continue; }
            var problem = LocationApprovalPolicy.NameProblem(row.NameAr);
            if (problem is not null) { Issue("NAME_INVALID", problem); continue; }
            if (new[] { row.NameEn, row.NameDe, row.NameTr }.Any(LocationTextNormalizer.HasArabicLetters)) { Issue("NAME_SCRIPT_INVALID", ArabicInLatinNameMessage); continue; }
            if (row.Latitude is < -90 or > 90 || row.Longitude is < -180 or > 180) { Issue("COORDINATES_INVALID", "Coordinates are out of range."); continue; }

            Location? parent = null;
            if (row.ParentLocationId is { } pid)
            {
                if (!parentCache.TryGetValue(pid, out parent))
                {
                    parent = await _db.Locations.FirstOrDefaultAsync(l => l.Id == pid, ct);
                    if (parent is not null) parentCache[pid] = parent;
                }
            }
            else if (!string.IsNullOrWhiteSpace(row.ParentKey))
            {
                staged.TryGetValue(row.ParentKey, out parent);
            }
            if (parent is null || parent.ApprovalStatus == LocationApprovalStatus.Rejected || parent.IsArchived) { Issue("PARENT_NOT_FOUND", "The parent does not exist (a parent row must come before its children)."); continue; }
            if (type <= parent.Type) { Issue("HIERARCHY_INVALID", $"A {type} cannot be placed under a {parent.Type}."); continue; }

            var location = new Location
            {
                Type = type,
                CountryCode = parent.CountryCode,
                NameAr = row.NameAr.Trim(),
                NameEn = (row.NameEn ?? string.Empty).Trim(),
                NameDe = Clean(row.NameDe),
                NameTr = Clean(row.NameTr),
                OfficialName = Clean(row.OfficialName) ?? row.NameAr.Trim(),
                Latitude = row.Latitude,
                Longitude = row.Longitude,
                Source = LocationSource.Import,
                ExternalProvider = Clean(row.ExternalProvider),
                ExternalPlaceId = Clean(row.ExternalPlaceId),
                SourceLicense = batch.License,
                ApprovalStatus = LocationApprovalStatus.Pending,
                VerificationStatus = LocationVerificationStatus.Unverified,
                ImportBatchId = dto.DryRun ? null : batch.Id,
                ParentLocationId = parent.Id,
                CreatedBy = adminId
            };
            LocationWriter.Prepare(location);

            var key = (parent.Id == 0 ? (int?)null : parent.Id, type, location.NormalizedKey);
            var exists = !stagedKeys.Add(key) || await _db.Locations.AsNoTracking().AnyAsync(l =>
                l.ParentLocationId == parent.Id && l.Type == type && l.NormalizedKey == location.NormalizedKey && !l.IsArchived && l.ApprovalStatus != LocationApprovalStatus.Rejected, ct);
            if (exists) { Issue("DUPLICATE", "A place with this name already exists under the same parent."); staged[row.Key] = parent; continue; }

            if (location.ExternalProvider is not null && location.ExternalPlaceId is not null &&
                await _db.Locations.AsNoTracking().AnyAsync(l => l.ExternalProvider == location.ExternalProvider && l.ExternalPlaceId == location.ExternalPlaceId && !l.IsArchived, ct))
            { Issue("EXTERNAL_ID_EXISTS", "This external place is already in the catalog."); continue; }

            foreach (var alias in row.Aliases ?? Array.Empty<string>())
            {
                var normalized = LocationTextNormalizer.Normalize(alias);
                if (normalized.Length > 0 && normalized != location.NormalizedKey && location.Aliases.All(a => a.NormalizedName != normalized))
                    location.Aliases.Add(new LocationAlias { Name = alias.Trim(), NormalizedName = normalized, Language = LocationTextNormalizer.GuessLanguage(alias), Source = LocationSource.Import });
            }

            if (dto.DryRun)
            {
                // Nothing is written; a stand-in lets child rows resolve their parent.
                location.Id = -(staged.Count + 1);
                location.Path = parent.Path + location.Id + "/";
                location.Depth = parent.Depth + 1;
            }
            else
            {
                _db.Locations.Add(location);
                await _db.SaveChangesAsync(ct);
                location.SetPath(parent);
                await _db.SaveChangesAsync(ct);
            }
            staged[row.Key] = location;
            rowsStaged++;
        }

        if (dto.DryRun)
        {
            await tx.RollbackAsync(ct);
            return new ImportLocationsResultDto(null, true, dto.Rows.Count, rowsStaged, dto.Rows.Count - rowsStaged, issues);
        }

        batch.RowsStaged = rowsStaged;
        batch.RowsSkipped = dto.Rows.Count - rowsStaged;
        batch.ErrorsJson = System.Text.Json.JsonSerializer.Serialize(issues.Take(500), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new ImportLocationsResultDto(batch.Id, false, dto.Rows.Count, rowsStaged, batch.RowsSkipped, issues);
    }

    public async Task<int> CommitImportAsync(Guid adminId, Guid batchId, CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        var batch = await _db.LocationImportBatches.FirstOrDefaultAsync(b => b.Id == batchId, ct) ?? throw new NotFoundException("Import not found.");
        if (batch.Status != LocationImportStatus.Staged) throw new DomainException("This import was already committed or rolled back.");

        var rows = await _db.Locations.Where(l => l.ImportBatchId == batchId).OrderBy(l => l.Depth).ToListAsync(ct);
        foreach (var row in rows)
        {
            row.ApprovalStatus = LocationApprovalStatus.Approved;
            row.ApprovedBy = adminId;
            row.ApprovedAt = DateTime.UtcNow;
            row.ApprovalReason = $"Imported from {batch.Source} ({batch.License}).";
            row.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);

            var parent = row.ParentLocationId is { } pid ? await _db.Locations.FirstAsync(l => l.Id == pid, ct) : null;
            await _writer.EnsureLegacyForCommittedAsync(row, parent, ct);
            await _writer.LogAsync(row.Id, "ImportCommitted", adminId, batch.Name, null, LocationWriter.Snapshot(row), ct);
        }

        batch.Status = LocationImportStatus.Committed;
        batch.CommittedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return rows.Count;
    }

    public async Task<int> RollbackImportAsync(Guid adminId, Guid batchId, CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        var batch = await _db.LocationImportBatches.FirstOrDefaultAsync(b => b.Id == batchId, ct) ?? throw new NotFoundException("Import not found.");
        if (batch.Status == LocationImportStatus.RolledBack) throw new DomainException("This import was already rolled back.");

        var rows = await _db.Locations.Where(l => l.ImportBatchId == batchId).OrderByDescending(l => l.Depth).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();

        if (batch.Status == LocationImportStatus.Committed)
        {
            // Committed places may already be in use: they are archived, never deleted, and only when nothing uses them.
            if (await _db.Properties.AnyAsync(p => p.LocationId != null && ids.Contains(p.LocationId.Value), ct))
                throw new DomainException("Listings already use places from this import; it cannot be rolled back.");
            if (await _db.Locations.AnyAsync(l => l.ParentLocationId != null && ids.Contains(l.ParentLocationId.Value) && (l.ImportBatchId != batchId) && !l.IsArchived, ct))
                throw new DomainException("Other places were added under places from this import; it cannot be rolled back.");
            foreach (var row in rows) { row.IsArchived = true; row.IsActive = false; row.UpdatedAt = DateTime.UtcNow; }
            await _db.SaveChangesAsync(ct);
            foreach (var row in rows) await _writer.LogAsync(row.Id, "ImportRolledBack", adminId, batch.Name, null, null, ct);
        }
        else
        {
            _db.Locations.RemoveRange(rows);
            await _db.SaveChangesAsync(ct);
        }

        batch.Status = LocationImportStatus.RolledBack;
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return rows.Count;
    }

    // ---------------------------------------------------------------- helpers

    private const string ArabicInLatinNameMessage =
        "The English, German and Turkish names must be written in Latin letters (for example \"Jdeidet Artouz\"), not in Arabic.";

    /// <summary>An English, German or Turkish name typed in Arabic letters is shown untranslated to every non-Arabic visitor.</summary>
    private static void RejectArabicInLatinNames(params string?[] names)
    {
        if (names.Any(LocationTextNormalizer.HasArabicLetters)) throw new DomainException(ArabicInLatinNameMessage);
    }

    private async Task<bool> DuplicateExistsAsync(int parentId, LocationType type, Location candidate, int? excludeId, CancellationToken ct)
    {
        var keys = new[] { candidate.OfficialName, candidate.NameAr, candidate.NameEn, candidate.NameDe, candidate.NameTr }
            .Select(LocationTextNormalizer.Normalize).Where(k => k.Length > 0).Distinct().ToList();
        var siblings = await _db.Locations.AsNoTracking().Include(l => l.Aliases)
            .Where(l => l.ParentLocationId == parentId && l.Type == type && l.Id != (excludeId ?? 0) && !l.IsArchived && l.ApprovalStatus != LocationApprovalStatus.Rejected)
            .ToListAsync(ct);
        return siblings.Any(l => new[] { l.OfficialName, l.NameAr, l.NameEn, l.NameDe, l.NameTr }.Concat(l.Aliases.Select(a => a.Name))
            .Select(LocationTextNormalizer.Normalize).Any(keys.Contains));
    }

    private async Task SaveUniqueAsync(CancellationToken ct)
    {
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DomainException("A place with this name already exists under the same parent.");
        }
    }

    // Names and the active flag of governorates/districts/neighborhoods are also read from the original tables.
    private async Task MirrorLegacyAsync(Location l, CancellationToken ct)
    {
        var active = l.IsActive && !l.IsArchived;
        if (l.LegacyGovernorateId is { } g)
            await _db.Governorates.Where(x => x.Id == g).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.NameAr, l.NameAr).SetProperty(x => x.NameEn, l.NameEn).SetProperty(x => x.NameDe, l.NameDe).SetProperty(x => x.NameTr, l.NameTr).SetProperty(x => x.IsActive, active), ct);
        if (l.LegacyDistrictId is { } d)
            await _db.Districts.Where(x => x.Id == d).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.NameAr, l.NameAr).SetProperty(x => x.NameEn, l.NameEn).SetProperty(x => x.NameDe, l.NameDe).SetProperty(x => x.NameTr, l.NameTr).SetProperty(x => x.IsActive, active), ct);
        if (l.LegacyNeighborhoodId is { } n)
            await _db.Neighborhoods.Where(x => x.Id == n).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.NameAr, l.NameAr).SetProperty(x => x.NameEn, l.NameEn).SetProperty(x => x.NameDe, l.NameDe).SetProperty(x => x.NameTr, l.NameTr).SetProperty(x => x.IsActive, active), ct);
    }

    private async Task<List<LocationAdminDto>> ToAdminDtosAsync(IReadOnlyList<Location> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return new List<LocationAdminDto>();
        var ids = rows.Select(r => r.Id).ToList();
        var nodes = await LocationMapping.LoadNodesAsync(_db, rows, ct);
        var childCounts = await _db.Locations.AsNoTracking().Where(c => c.ParentLocationId != null && ids.Contains(c.ParentLocationId.Value) && !c.IsArchived)
            .GroupBy(c => c.ParentLocationId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var listingCounts = await _db.Properties.AsNoTracking().Where(p => p.LocationId != null && ids.Contains(p.LocationId.Value))
            .GroupBy(p => p.LocationId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var aliases = (await _db.LocationAliases.AsNoTracking().Where(a => ids.Contains(a.LocationId)).Select(a => new { a.LocationId, a.Name }).ToListAsync(ct)).ToLookup(a => a.LocationId, a => a.Name);

        return rows.Select(l => new LocationAdminDto(
            l.Id, l.Type.ToString(), l.ParentLocationId, l.CountryCode, l.OfficialName, l.NameAr, l.NameEn, l.NameDe, l.Latitude, l.Longitude,
            l.Source.ToString(), l.ExternalProvider, l.ExternalPlaceId, l.SourceLicense, l.VerificationStatus.ToString(), l.ApprovalStatus.ToString(),
            l.ConfidenceScore, l.AutoApproved, l.ApprovalReason, l.IsActive, l.IsArchived, l.MergedIntoLocationId, l.ImportBatchId,
            childCounts.GetValueOrDefault(l.Id), listingCounts.GetValueOrDefault(l.Id), aliases[l.Id].ToList(),
            LocationMapping.BuildPath(l, nodes), l.CreatedAt, l.UpdatedAt, l.NameTr)).ToList();
    }

    private static void ValidateCoordinates(decimal? latitude, decimal? longitude)
    {
        if ((latitude is null) != (longitude is null)) throw new DomainException("Give both latitude and longitude, or neither.");
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180) throw new DomainException("The coordinates are out of range.");
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : (value.Trim().Length > 200 ? value.Trim()[..200] : value.Trim());

    private static string? CleanNotes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Contains('\0')) throw new DomainException("The text contains an invalid character.");
        return trimmed.Length > MaxReason ? trimmed[..MaxReason] : trimmed;
    }
}
