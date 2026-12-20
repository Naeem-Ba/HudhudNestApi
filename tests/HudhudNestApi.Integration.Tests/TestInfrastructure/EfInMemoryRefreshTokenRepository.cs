using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Identity.Services;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.TestInfrastructure;

internal sealed class EfInMemoryRefreshTokenRepository
    : IRefreshTokenRepository
{
    private readonly AppDbContext _db;
    private readonly JwtOptions _jwtOptions;

    public EfInMemoryRefreshTokenRepository(
        AppDbContext db,
        IOptions<JwtOptions> jwtOptions)
    {
        _db = db;
        _jwtOptions = jwtOptions.Value;
    }

    public async Task AddAsync(
        Guid userId,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default)
    {
        await AddCoreAsync(
            userId,
            refreshToken,
            createdByIp,
            endOtherSessions: true,
            familyId: null,
            ct);
    }

    public async Task<bool> AddIfCredentialsUnchangedAsync(
        Guid userId,
        string? expectedCredentialVersion,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default)
    {
        // No locks on this provider (see the class summary); the same comparison, so the same answers.
        var current = await _db.Users
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(user => user.Id == userId)
            .Select(user => new { user.PasswordHash, user.IsDeleted, user.IsBanned })
            .SingleOrDefaultAsync(ct);

        if (current is not { IsDeleted: false, IsBanned: false } ||
            (expectedCredentialVersion is not null &&
             !string.Equals(HudhudNestApi.Application.Auth.Models.CredentialVersion.Of(current.PasswordHash), expectedCredentialVersion, StringComparison.Ordinal)))
        {
            return false;
        }

        await AddAsync(userId, refreshToken, createdByIp, ct);
        return true;
    }

    public async Task AddRotatedAsync(
        RefreshTokenRecord rotatedFrom,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default)
    {
        var familyId = rotatedFrom.FamilyId ?? rotatedFrom.Id;

        if (rotatedFrom.FamilyId is null)
        {
            var legacy = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(token =>
                    token.FamilyId == null &&
                    (token.Id == rotatedFrom.Id ||
                     (rotatedFrom.ReplacedByTokenHash != null && token.TokenHash == rotatedFrom.ReplacedByTokenHash)))
                .ToListAsync(ct);

            foreach (var token in legacy)
                token.FamilyId = familyId;
        }

        await AddCoreAsync(
            rotatedFrom.UserId,
            refreshToken,
            createdByIp,
            endOtherSessions: false,
            familyId,
            ct);
    }

    public async Task<SessionFamilyState> GetFamilyStateAsync(
        RefreshTokenRecord stored,
        DateTime now,
        CancellationToken ct = default)
    {
        if (stored.FamilyId is { } familyId)
        {
            var members = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(token => token.UserId == stored.UserId && token.FamilyId == familyId)
                .ToListAsync(ct);

            if (members.Any(token => !token.IsRevoked && token.ExpiresAt > now))
                return SessionFamilyState.Live;

            return members.Any(token => token.ReplacedByTokenHash == RefreshTokenMarkers.Superseded)
                ? SessionFamilyState.Superseded
                : SessionFamilyState.Revoked;
        }

        if (!string.IsNullOrEmpty(stored.ReplacedByTokenHash) &&
            stored.ReplacedByTokenHash != RefreshTokenMarkers.Superseded)
        {
            var successor = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(
                    token => token.UserId == stored.UserId && token.TokenHash == stored.ReplacedByTokenHash,
                    ct);

            if (successor is { IsRevoked: false } && successor.ExpiresAt > now)
                return SessionFamilyState.Live;
        }

        return SessionFamilyState.Revoked;
    }

    public async Task<SessionRevocationResult> RevokeSessionAsync(
        Guid? expectedUserId,
        string refreshToken,
        DateTime now,
        string? revokedByIp,
        CancellationToken ct = default)
    {
        var hash = HashToken(refreshToken);

        var token = await _db.RefreshTokens
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == hash, ct);

        if (token is null || (expectedUserId is not null && expectedUserId != token.UserId))
            return new SessionRevocationResult(Found: false, UserId: null, RevokedCount: 0);

        var ids = new HashSet<Guid> { token.Id };

        if (token.FamilyId is null)
        {
            var next = token.ReplacedByTokenHash;
            for (var hop = 0; hop < 10 && !string.IsNullOrEmpty(next) && next != RefreshTokenMarkers.Superseded; hop++)
            {
                var successor = await _db.RefreshTokens
                    .IgnoreQueryFilters()
                    .SingleOrDefaultAsync(candidate => candidate.TokenHash == next && candidate.UserId == token.UserId, ct);
                if (successor is null || !ids.Add(successor.Id))
                    break;
                next = successor.ReplacedByTokenHash;
            }
        }

        var live = await _db.RefreshTokens
            .IgnoreQueryFilters()
            .Where(candidate =>
                candidate.UserId == token.UserId &&
                !candidate.IsRevoked &&
                candidate.ExpiresAt > now &&
                (ids.Contains(candidate.Id) || (token.FamilyId != null && candidate.FamilyId == token.FamilyId)))
            .ToListAsync(ct);

        foreach (var member in live)
        {
            member.IsRevoked = true;
            member.RevokedAt = now;
            member.RevokedByIp = revokedByIp;
        }

        if (live.Count > 0)
            await _db.SaveChangesAsync(ct);

        return new SessionRevocationResult(Found: true, UserId: token.UserId, RevokedCount: live.Count);
    }

    public async Task<RefreshTokenRecord?> GetByRefreshTokenAsync(
        string refreshToken,
        CancellationToken ct = default)
    {
        var hash = HashToken(refreshToken);
        var now = DateTime.UtcNow;

        var token = await _db.RefreshTokens
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == hash, ct);

        if (token is null)
            return null;

        if (!token.IsRevoked && token.ExpiresAt > now)
        {
            token.LastUsedAt = now;
            await _db.SaveChangesAsync(ct);
        }

        return new RefreshTokenRecord(
            token.Id,
            token.UserId,
            token.ExpiresAt,
            token.IsRevoked,
            token.RevokedAt,
            token.ReplacedByTokenHash,
            token.FamilyId);
    }

    public async Task<bool> RevokeIfActiveAsync(
        Guid tokenId,
        DateTime now,
        string? revokedByIp,
        string? replacedByRefreshToken,
        CancellationToken ct = default)
    {
        var token = await _db.RefreshTokens
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(candidate =>
                candidate.Id == tokenId &&
                !candidate.IsRevoked &&
                candidate.ExpiresAt > now,
                ct);

        if (token is null)
            return false;

        token.IsRevoked = true;
        token.RevokedAt = now;
        token.RevokedByIp = revokedByIp;
        token.ReplacedByTokenHash =
            string.IsNullOrWhiteSpace(replacedByRefreshToken)
                ? null
                : HashToken(replacedByRefreshToken);

        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task RevokeActiveTokensForUserAsync(
        Guid userId,
        DateTime now,
        string? revokedByIp,
        CancellationToken ct = default)
    {
        var tokens = await _db.RefreshTokens
            .IgnoreQueryFilters()
            .Where(token =>
                token.UserId == userId &&
                !token.IsRevoked &&
                token.ExpiresAt > now)
            .ToListAsync(ct);

        foreach (var token in tokens)
        {
            token.IsRevoked = true;
            token.RevokedAt = now;
            token.RevokedByIp = revokedByIp;
        }

        if (tokens.Count > 0)
        {
            await _db.SaveChangesAsync(ct);
        }
    }

    public Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        return action(ct);
    }

    public Task<T> ExecuteCredentialChangeAsync<T>(
        Guid userId,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        return action(ct);
    }

    private async Task AddCoreAsync(
        Guid userId,
        string refreshToken,
        string? createdByIp,
        bool endOtherSessions,
        Guid? familyId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw new ArgumentException("Refresh token is required.", nameof(refreshToken));

        var now = DateTime.UtcNow;
        var newTokenHash = HashToken(refreshToken);

        if (endOtherSessions)
        {
            // Same rule as the real repository: keep the newest (max - 1) other sessions.
            var keepOthers = Math.Max(0, Math.Max(1, _jwtOptions.MaxActiveSessions) - 1);

            var live = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(token =>
                    token.UserId == userId &&
                    !token.IsRevoked &&
                    token.ExpiresAt > now)
                .ToListAsync(ct);

            var evicted = live.OrderByDescending(token => token.CreatedAt).Skip(keepOthers).ToList();
            var evictedFamilies = evicted.Where(token => token.FamilyId != null).Select(token => token.FamilyId).ToHashSet();

            // Same rule as the real repository: the whole sign-in of an evicted token ends.
            foreach (var token in live.Where(token => evicted.Contains(token) ||
                                                      (token.FamilyId != null && evictedFamilies.Contains(token.FamilyId))))
            {
                token.IsRevoked = true;
                token.RevokedAt = now;
                token.RevokedByIp = createdByIp;
                token.ReplacedByTokenHash = RefreshTokenMarkers.Superseded;
            }
        }

        var entity = new RefreshToken
        {
            TokenHash = newTokenHash,
            UserId = userId,
            ExpiresAt = now.AddDays(_jwtOptions.RefreshTokenDays),
            CreatedByIp = createdByIp
        };
        entity.FamilyId = familyId ?? entity.Id;

        _db.RefreshTokens.Add(entity);

        await _db.SaveChangesAsync(ct);

        if (!endOtherSessions)
        {
            // Same rule as the real repository: a grace-window sibling must not push the live sessions past the limit.
            var keepOthers = Math.Max(0, Math.Max(1, _jwtOptions.MaxActiveSessions) - 1);

            var others = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(token =>
                    token.UserId == userId &&
                    !token.IsRevoked &&
                    token.ExpiresAt > now &&
                    token.Id != entity.Id)
                .ToListAsync(ct);

            var excess = others.OrderByDescending(token => token.CreatedAt).Skip(keepOthers).ToList();
            var excessFamilies = excess
                .Where(token => token.FamilyId != null && token.FamilyId != entity.FamilyId)
                .Select(token => token.FamilyId)
                .ToHashSet();

            var ended = false;
            foreach (var token in others.Where(token => excess.Contains(token) ||
                                                        (token.FamilyId != null && excessFamilies.Contains(token.FamilyId))))
            {
                token.IsRevoked = true;
                token.RevokedAt = now;
                token.RevokedByIp = createdByIp;
                token.ReplacedByTokenHash = RefreshTokenMarkers.Superseded;
                ended = true;
            }

            if (ended)
                await _db.SaveChangesAsync(ct);
        }
    }

    private static string HashToken(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash);
    }
}
