using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using HudhudNestApi.Application.Auth.Commands.Logout;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Identity.Services;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Auth.Repositories;

public sealed class RefreshTokenRepository
    : IRefreshTokenRepository
{
    private readonly AppDbContext _db;
    private readonly JwtOptions _jwtOptions;
    private readonly JwtTokenSettings _jwtSettings;

    private readonly ILogger<RefreshTokenRepository>
        _logger;

    public RefreshTokenRepository(
        AppDbContext db,
        IOptions<JwtOptions> jwtOptions,
        ILogger<RefreshTokenRepository> logger)
    {
        _db = db;
        _jwtOptions = jwtOptions.Value;
        _jwtSettings = new JwtTokenSettings(jwtOptions);
        _logger = logger;
    }

    /// <summary>
    /// How long a session operation waits for the account's session lock before it gives up (PostgreSQL
    /// lock_timeout, applied to the rest of that transaction). The lock is held for milliseconds, so a wait this long
    /// means something else is wrong; failing is better than hanging a request.
    /// </summary>
    private const string SessionLockTimeout = "3000ms";

    /// <summary>
    /// The ONE lock that serialises everything that can create, rotate or end the refresh tokens of one account:
    /// refresh, sign-in, sign-out, session-limit eviction, password change/reset, account deletion, theft answer.
    /// It is a transaction-scoped advisory lock, so it is released by commit or rollback and never outlives the
    /// transaction. Order inside a transaction is always: this lock first, row locks after. Never hold it across a
    /// network call. Without PostgreSQL (EF InMemory test host) there is nothing to lock.
    /// </summary>
    private async Task LockUserSessionsAsync(Guid userId, CancellationToken ct)
    {
        if (_db.Database.CurrentTransaction is null || !_db.Database.IsNpgsql())
        {
            return;
        }

        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('lock_timeout', {SessionLockTimeout}, true)",
            ct);

        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"refresh-sessions:" + userId.ToString("N")}, 0))",
            ct);
    }

    /// <summary>
    /// Runs <paramref name="action"/> holding the account's session lock: inside the caller's transaction when there
    /// is one (the lock then lives until that transaction ends), otherwise in a short transaction of its own.
    /// </summary>
    private async Task<T> InSessionLockAsync<T>(Guid userId, Func<Task<T>> action, CancellationToken ct)
    {
        if (_db.Database.CurrentTransaction is not null || !_db.Database.IsNpgsql())
        {
            await LockUserSessionsAsync(userId, ct);
            return await action();
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockUserSessionsAsync(userId, ct);
            var result = await action();
            await transaction.CommitAsync(ct);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task AddAsync(
        Guid userId,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default) =>
        await AddNewSignInAsync(userId, refreshToken, createdByIp, expectedCredentialVersion: null, checkCredentials: false, ct);

    public Task<bool> AddIfCredentialsUnchangedAsync(
        Guid userId,
        string? expectedCredentialVersion,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default) =>
        AddNewSignInAsync(userId, refreshToken, createdByIp, expectedCredentialVersion, checkCredentials: true, ct);

    private async Task<bool> AddNewSignInAsync(
        Guid userId,
        string refreshToken,
        string? createdByIp,
        string? expectedCredentialVersion,
        bool checkCredentials,
        CancellationToken ct)
    {
        var now =
            DateTime.UtcNow;

        // A new sign-in keeps the (max - 1) most recent other sessions and ends the rest. With the
        // default of 5 a phone and a website stay signed in together; Jwt:MaxActiveSessions = 1 gives the
        // former "one device at a time" behaviour. Ended sessions are marked Superseded (not as a rotation) so a
        // later refresh from that device is answered "signed in elsewhere" and never read as token theft.
        try
        {
            return await InSessionLockAsync(
                userId,
                async () =>
                {
                    // The password (or other proof) was checked before the lock was taken, never inside it: hashing takes
                    // time and must not hold up the account's other session operations. What the proof was checked
                    // against is compared here, under the lock, with the account as it is now. A password change that
                    // committed in between has rotated the stamp in the same update that replaced the hash, and its
                    // revocation of live sessions runs under this same lock: either it ran already (this check then sees
                    // the new stamp and refuses) or it runs after this sign-in is stored (and ends it).
                    if (checkCredentials && !await CredentialsUnchangedAsync(userId, expectedCredentialVersion, ct))
                    {
                        return false;
                    }

                    await EndSessionsBeyondLimitAsync(userId, createdByIp, now, excludeTokenId: null, protectedFamilyId: null, ct);

                    // A sign-in starts a new family: its Id is the family's Id.
                    await InsertAsync(userId, refreshToken, createdByIp, now, familyId: null, ct);
                    return true;
                },
                ct);
        }
        catch (Exception ex) when (IsSessionLockFailure(ex))
        {
            // The 3 s lock_timeout of this transaction ran out while another session operation of the same account held
            // the lock (55P03), or this transaction was chosen as the victim of a deadlock with a transaction that holds
            // the Users row (40P01, e.g. linking a social login to an existing account). The provider can raise either
            // directly or Entity Framework can wrap it, so the whole exception chain is read, exactly as for credential
            // changes. Any other database error (serialization failure, constraint, connection) is not this condition and
            // keeps propagating. The transaction is rolled back already: no token row, nothing changed. The caller
            // answers 503 SESSION_LOCK_TIMEOUT and issues no cookie, token or device binding; it does not retry on its own.
            _logger.LogWarning(
                "Signing in user {UserId} did not get the account's session lock in time ({SqlState}); no session was issued.",
                userId,
                SessionLockSqlState(ex));
            throw new SessionLockTimeoutException("The account's session lock was not available in time; the sign-in was not applied.");
        }
    }

    private async Task<bool> CredentialsUnchangedAsync(Guid userId, string? expectedCredentialVersion, CancellationToken ct)
    {
        // Straight from the database (no tracking, no query filter): the entity a caller loaded earlier in this scope
        // is exactly the stale view being guarded against.
        var current = await _db.Users
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(user => user.Id == userId)
            .Select(user => new { user.PasswordHash, user.IsDeleted, user.IsBanned })
            .SingleOrDefaultAsync(ct);

        if (current is not { IsDeleted: false, IsBanned: false })
        {
            return false;
        }

        // No expectation = the caller proved no credential (nothing to compare beyond the flags above).
        return expectedCredentialVersion is null
               || string.Equals(CredentialVersion.Of(current.PasswordHash), expectedCredentialVersion, StringComparison.Ordinal);
    }

    public async Task AddRotatedAsync(
        RefreshTokenRecord rotatedFrom,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        await InSessionLockAsync(
            rotatedFrom.UserId,
            async () =>
            {
                var familyId = rotatedFrom.FamilyId ?? rotatedFrom.Id;

                if (rotatedFrom.FamilyId is null)
                {
                    await AssignFamilyToLegacyTokensAsync(rotatedFrom, familyId, ct);
                }

                var inserted = await InsertAsync(rotatedFrom.UserId, refreshToken, createdByIp, now, familyId, ct);

                // A rotation, and a replay inside the grace window (which hands out a sibling token), both stay inside the
                // session being rotated: the number of live SESSIONS does not change, so no other session is trimmed
                // because of them. The trim is still run: it is what keeps the cap true when the account holds more
                // sessions than allowed (a lowered limit, a legacy token), and it never selects the session being
                // rotated, whose new token would otherwise be ended with it.
                await EndSessionsBeyondLimitAsync(
                    rotatedFrom.UserId, createdByIp, now, excludeTokenId: inserted.Id, protectedFamilyId: familyId, ct);
                return true;
            },
            ct);
    }

    /// <summary>
    /// A token issued before FamilyId existed gets its family (its own Id) at its first rotation, together with its
    /// direct successor when that one is a legacy token too, so the pair is ended together from then on. Longer legacy
    /// chains are not walked here (only a replay inside the 60 s window can still reach them).
    /// </summary>
    private async Task AssignFamilyToLegacyTokensAsync(RefreshTokenRecord rotatedFrom, Guid familyId, CancellationToken ct)
    {
        await _db.RefreshTokens
            .IgnoreQueryFilters()
            .Where(token => token.Id == rotatedFrom.Id && token.FamilyId == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.FamilyId, familyId), ct);

        if (!string.IsNullOrEmpty(rotatedFrom.ReplacedByTokenHash) &&
            rotatedFrom.ReplacedByTokenHash != RefreshTokenMarkers.Superseded)
        {
            var successorHash = rotatedFrom.ReplacedByTokenHash;
            await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(token => token.TokenHash == successorHash && token.UserId == rotatedFrom.UserId && token.FamilyId == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.FamilyId, familyId), ct);
        }
    }

    /// <summary>
    /// Keeps the number of live SESSIONS (not tokens) within Jwt:MaxActiveSessions and ends the surplus, oldest first.
    /// A session is one sign-in and everything that came from it: its FamilyId (a token without one, issued before the
    /// column existed and not yet rotated, is a session of its own: its Id). A rotation replaces a token inside the same
    /// session, and a duplicate refresh inside the grace window adds a sibling token to the same session, so neither
    /// uses up a place of the cap; only a sign-in (a new family) does. Counting tokens, as this method used to, made one
    /// device's duplicate refresh push another device's whole session out (finding F-14).
    /// <paramref name="protectedFamilyId"/> is the session that is being rotated right now: it always stays, and it is
    /// the one place of the cap that the others are counted against. A session's age is its newest live token's
    /// CreatedAt; equal ages are ordered by the session's id so the choice is deterministic. Ending a session ends every
    /// live token of it (a sibling left alive would keep that device signed in after it was told it had been signed out
    /// elsewhere) and never touches a token of another session or account. Runs under the account's session lock.
    /// </summary>
    private async Task EndSessionsBeyondLimitAsync(
        Guid userId,
        string? createdByIp,
        DateTime now,
        Guid? excludeTokenId,
        Guid? protectedFamilyId,
        CancellationToken ct)
    {
        var keepOthers = Math.Max(0, _jwtSettings.MaxActiveSessions - 1);

        var live =
            await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(
                    token =>
                        token.UserId == userId &&
                        !token.IsRevoked &&
                        token.ExpiresAt > now &&
                        token.Id != excludeTokenId)
                .Select(token => new { token.Id, token.FamilyId, token.CreatedAt })
                .ToListAsync(ct);

        var evictedIds = live
            .GroupBy(token => token.FamilyId ?? token.Id)
            .Where(session => session.Key != protectedFamilyId)
            .OrderByDescending(session => session.Max(token => token.CreatedAt))
            .ThenByDescending(session => session.Key)
            .Skip(keepOthers)
            .SelectMany(session => session.Select(token => token.Id))
            .ToList();

        if (evictedIds.Count == 0)
        {
            return;
        }

        var revokedOldTokens =
            await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(
                    token =>
                        token.UserId == userId &&
                        !token.IsRevoked &&
                        token.ExpiresAt > now &&
                        token.Id != excludeTokenId &&
                        evictedIds.Contains(token.Id))
                .ExecuteUpdateAsync(
                    setters =>
                        setters
                            .SetProperty(token => token.IsRevoked, true)
                            .SetProperty(token => token.RevokedAt, now)
                            .SetProperty(token => token.RevokedByIp, createdByIp)
                            .SetProperty(
                                token => token.ReplacedByTokenHash,
                                RefreshTokenMarkers.Superseded),
                    ct);

        if (revokedOldTokens > 0)
        {
            _logger.LogInformation(
                "Ended {Count} refresh token(s) beyond the allowed {Max} session(s) for user {UserId}.",
                revokedOldTokens,
                _jwtSettings.MaxActiveSessions,
                userId);
        }
    }

    private async Task<RefreshToken> InsertAsync(
        Guid userId,
        string refreshToken,
        string? createdByIp,
        DateTime now,
        Guid? familyId,
        CancellationToken ct)
    {
        var entity =
            new RefreshToken
            {
                TokenHash =
                    HashToken(refreshToken),

                UserId =
                    userId,

                ExpiresAt =
                    now.AddDays(
                        _jwtOptions.RefreshTokenDays),

                CreatedByIp =
                    createdByIp,

                LastUsedAt =
                    null
            };

        entity.FamilyId = familyId ?? entity.Id;

        _db.RefreshTokens.Add(entity);

        await _db.SaveChangesAsync(ct);

        return entity;
    }

    public async Task<RefreshTokenRecord?>
        GetByRefreshTokenAsync(
            string refreshToken,
            CancellationToken ct = default)
    {
        var hash =
            HashToken(refreshToken);

        var now =
            DateTime.UtcNow;

        // Inside a transaction (the refresh) the decision about this token must be made on the state it has AFTER the
        // account's session lock is held: a sign-out, a password change or another refresh that held the lock first
        // has committed by then, and a read made before waiting would still show the token as live. So only the owner
        // (which never changes) is looked up first, then the lock is taken, then the token is read.
        if (_db.Database.CurrentTransaction is not null && _db.Database.IsNpgsql())
        {
            var ownerId =
                await _db.RefreshTokens
                    .AsNoTracking()
                    .IgnoreQueryFilters()
                    .Where(candidate => candidate.TokenHash == hash)
                    .Select(candidate => (Guid?)candidate.UserId)
                    .SingleOrDefaultAsync(ct);

            if (ownerId is null)
            {
                return null;
            }

            // Refreshes of one account run one after another. A replay inside the grace window adds a sibling
            // session and then trims to Jwt:MaxActiveSessions; two such transactions at once cannot see each
            // other's uncommitted sibling, so each trims against a stale view and together they leave more live
            // sessions than allowed. The same lock now also orders refresh against sign-out and every other
            // session operation (see LockUserSessionsAsync).
            await LockUserSessionsAsync(ownerId.Value, ct);
        }

        /*
         * Do not load the Identity user entity.
         *
         * The Application layer only requires token metadata and UserId.
         * Identity state is resolved through Application identity
         * capability contracts.
         */
        var token =
            await _db.RefreshTokens
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(
                    candidate =>
                        candidate.TokenHash == hash)
                .Select(
                    candidate =>
                        new RefreshTokenRecord(
                            candidate.Id,
                            candidate.UserId,
                            candidate.ExpiresAt,
                            candidate.IsRevoked,
                            candidate.RevokedAt,
                            candidate.ReplacedByTokenHash,
                            candidate.FamilyId))
                .SingleOrDefaultAsync(ct);

        if (token is null)
        {
            return null;
        }

        if (!token.IsRevoked &&
            token.ExpiresAt > now)
        {
            await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(
                    candidate =>
                        candidate.Id == token.Id)
                .ExecuteUpdateAsync(
                    setters =>
                        setters.SetProperty(
                            candidate =>
                                candidate.LastUsedAt,
                            now),
                    ct);

            _logger.LogInformation(
                "Refresh token last-used timestamp updated for user {UserId}.",
                token.UserId);
        }

        return token;
    }

    public async Task<bool> RevokeIfActiveAsync(
        Guid tokenId,
        DateTime now,
        string? revokedByIp,
        string? replacedByRefreshToken,
        CancellationToken ct = default)
    {
        var replacementHash =
            string.IsNullOrWhiteSpace(
                replacedByRefreshToken)
                ? null
                : HashToken(
                    replacedByRefreshToken);

        var affectedRows =
            await _db.RefreshTokens
                .IgnoreQueryFilters()
                .Where(
                    token =>
                        token.Id == tokenId &&
                        !token.IsRevoked &&
                        token.ExpiresAt > now)
                .ExecuteUpdateAsync(
                    setters =>
                        setters
                            .SetProperty(
                                token =>
                                    token.IsRevoked,
                                true)
                            .SetProperty(
                                token =>
                                    token.RevokedAt,
                                now)
                            .SetProperty(
                                token =>
                                    token.RevokedByIp,
                                revokedByIp)
                            .SetProperty(
                                token =>
                                    token.ReplacedByTokenHash,
                                replacementHash),
                    ct);

        if (affectedRows == 1)
        {
            _logger.LogInformation(
                "Refresh token {TokenId} was revoked successfully.",
                tokenId);
        }

        return affectedRows == 1;
    }

    public async Task RevokeActiveTokensForUserAsync(
        Guid userId,
        DateTime now,
        string? revokedByIp,
        CancellationToken ct = default)
    {
        // Under the account's session lock, so a refresh that holds it first has committed its new token before this
        // runs (and the new token is ended with the rest), and a refresh that waits finds every token ended.
        var affectedRows =
            await InSessionLockAsync(
                userId,
                () => _db.RefreshTokens
                    .IgnoreQueryFilters()
                    .Where(
                        token =>
                            token.UserId == userId &&
                            !token.IsRevoked &&
                            token.ExpiresAt > now)
                    .ExecuteUpdateAsync(
                        setters =>
                            setters
                                .SetProperty(
                                    token =>
                                        token.IsRevoked,
                                    true)
                                .SetProperty(
                                    token =>
                                        token.RevokedAt,
                                    now)
                                .SetProperty(
                                    token =>
                                        token.RevokedByIp,
                                    revokedByIp),
                        ct),
                ct);

        if (affectedRows > 0)
        {
            _logger.LogInformation(
                "Revoked {Count} active refresh token(s) for user {UserId}.",
                affectedRows,
                userId);
        }
    }

    public async Task<SessionFamilyState> GetFamilyStateAsync(
        RefreshTokenRecord stored,
        DateTime now,
        CancellationToken ct = default)
    {
        if (stored.FamilyId is { } familyId)
        {
            var live = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .AnyAsync(
                    token =>
                        token.UserId == stored.UserId &&
                        token.FamilyId == familyId &&
                        !token.IsRevoked &&
                        token.ExpiresAt > now,
                    ct);

            if (live)
            {
                return SessionFamilyState.Live;
            }

            var superseded = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .AnyAsync(
                    token =>
                        token.UserId == stored.UserId &&
                        token.FamilyId == familyId &&
                        token.ReplacedByTokenHash == RefreshTokenMarkers.Superseded,
                    ct);

            return superseded ? SessionFamilyState.Superseded : SessionFamilyState.Revoked;
        }

        // Transitional: a token rotated before FamilyId existed. Its direct successor is the only proof the sign-in is
        // still alive; without one the replay is refused rather than assumed.
        if (!string.IsNullOrEmpty(stored.ReplacedByTokenHash) &&
            stored.ReplacedByTokenHash != RefreshTokenMarkers.Superseded)
        {
            var successorHash = stored.ReplacedByTokenHash;
            var successorLive = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .AnyAsync(
                    token =>
                        token.UserId == stored.UserId &&
                        token.TokenHash == successorHash &&
                        !token.IsRevoked &&
                        token.ExpiresAt > now,
                    ct);

            if (successorLive)
            {
                return SessionFamilyState.Live;
            }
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
        var hash =
            HashToken(refreshToken);

        // The owner never changes, so it is read before the lock; everything that decides what is ended is read after.
        var ownerId =
            await _db.RefreshTokens
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(candidate => candidate.TokenHash == hash)
                .Select(candidate => (Guid?)candidate.UserId)
                .SingleOrDefaultAsync(ct);

        if (ownerId is null || (expectedUserId is not null && expectedUserId != ownerId))
        {
            return new SessionRevocationResult(Found: false, UserId: null, RevokedCount: 0);
        }

        var userId = ownerId.Value;

        try
        {
            var revoked = await InSessionLockAsync(
                userId,
                async () =>
                {
                    var token =
                        await _db.RefreshTokens
                            .AsNoTracking()
                            .IgnoreQueryFilters()
                            .Where(candidate => candidate.TokenHash == hash && candidate.UserId == userId)
                            .Select(candidate => new { candidate.Id, candidate.FamilyId, candidate.ReplacedByTokenHash })
                            .SingleOrDefaultAsync(ct);

                    if (token is null)
                    {
                        return 0;
                    }

                    var ids = new List<Guid> { token.Id };

                    if (token.FamilyId is null)
                    {
                        // Transitional: a token without a family. Follow its rotation chain forward (bounded) so a
                        // successor it was rotated into is ended too.
                        var next = token.ReplacedByTokenHash;
                        for (var hop = 0; hop < 10 && !string.IsNullOrEmpty(next) && next != RefreshTokenMarkers.Superseded; hop++)
                        {
                            var nextHash = next;
                            var successor =
                                await _db.RefreshTokens
                                    .AsNoTracking()
                                    .IgnoreQueryFilters()
                                    .Where(candidate => candidate.TokenHash == nextHash && candidate.UserId == userId)
                                    .Select(candidate => new { candidate.Id, candidate.ReplacedByTokenHash })
                                    .SingleOrDefaultAsync(ct);

                            if (successor is null || ids.Contains(successor.Id))
                            {
                                break;
                            }

                            ids.Add(successor.Id);
                            next = successor.ReplacedByTokenHash;
                        }
                    }

                    var familyId = token.FamilyId;

                    return await _db.RefreshTokens
                        .IgnoreQueryFilters()
                        .Where(
                            candidate =>
                                candidate.UserId == userId &&
                                !candidate.IsRevoked &&
                                candidate.ExpiresAt > now &&
                                (ids.Contains(candidate.Id) ||
                                 (familyId != null && candidate.FamilyId == familyId)))
                        .ExecuteUpdateAsync(
                            setters =>
                                setters
                                    .SetProperty(candidate => candidate.IsRevoked, true)
                                    .SetProperty(candidate => candidate.RevokedAt, now)
                                    .SetProperty(candidate => candidate.RevokedByIp, revokedByIp),
                            ct);
                },
                ct);

            if (revoked > 0)
            {
                _logger.LogInformation(
                    "Ended {Count} refresh token(s) of one sign-in for user {UserId}.",
                    revoked,
                    userId);
            }

            return new SessionRevocationResult(Found: true, UserId: userId, RevokedCount: revoked);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            // The transaction is rolled back: nothing was ended. The caller says so instead of claiming success.
            _logger.LogWarning(
                "Ending a session for user {UserId} did not get the account's session lock ({SqlState}); nothing was changed.",
                userId,
                ex.SqlState);

            return new SessionRevocationResult(Found: true, UserId: userId, RevokedCount: 0, LockTimedOut: true);
        }
    }

    public async Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        await using var transaction =
            await _db.Database
                .BeginTransactionAsync(ct);

        try
        {
            var result =
                await action(ct);

            await transaction.CommitAsync(ct);

            return result;
        }
        catch
        {
            await transaction.RollbackAsync(ct);

            throw;
        }
    }

    public async Task<T> ExecuteCredentialChangeAsync<T>(
        Guid userId,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        // Lock first, writes after, one transaction (InSessionLockAsync): either the credential and the end of every
        // session are committed together, or nothing is. Without PostgreSQL (EF InMemory test host) there is no lock
        // and no transaction to take, exactly like every other session operation here.
        try
        {
            return await InSessionLockAsync(userId, () => action(ct), ct);
        }
        catch (Exception ex) when (IsSessionLockFailure(ex))
        {
            _logger.LogWarning(
                "A credential change for user {UserId} did not get the account's session lock in time; nothing was changed.",
                userId);

            throw new SessionLockTimeoutException(
                "The account's session lock was not available in time; the credential change was not applied.");
        }
    }

    /// <summary>
    /// A lock timeout (55P03) or a deadlock (40P01) anywhere inside the transaction, whether the provider raised it
    /// directly or Entity Framework wrapped it. The transaction is rolled back by then, so nothing was applied.
    /// </summary>
    private static bool IsSessionLockFailure(Exception exception) => SessionLockSqlState(exception) is not null;

    private static string? SessionLockSqlState(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected } postgres)
            {
                return postgres.SqlState;
            }
        }

        return null;
    }

    private static string HashToken(
        string token)
    {
        var bytes =
            Encoding.UTF8.GetBytes(token);

        var hash =
            SHA256.HashData(bytes);

        return Convert.ToHexString(hash);
    }
}
