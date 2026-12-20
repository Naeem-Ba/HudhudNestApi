namespace HudhudNestApi.Application.Auth.Interfaces;

/// <summary>
/// Persistence-neutral refresh-token state.
///
/// The repository exposes only token metadata and the owning identity Id.
/// It deliberately does not expose a User or ApplicationUser entity.
/// </summary>
public sealed record RefreshTokenRecord(
    Guid Id,
    Guid UserId,
    DateTime ExpiresAt,
    bool IsRevoked,
    DateTime? RevokedAt = null,
    string? ReplacedByTokenHash = null,
    Guid? FamilyId = null);

/// <summary>Whether the sign-in a rotated-away token belongs to still has a live token.</summary>
public enum SessionFamilyState
{
    /// <summary>At least one member of the sign-in is live: a replay inside the grace window may be answered.</summary>
    Live,

    /// <summary>No live member is left (signed out, password changed, account deleted, theft answer).</summary>
    Revoked,

    /// <summary>No live member is left because a newer sign-in pushed this session out of the allowed number.</summary>
    Superseded
}

/// <summary>
/// What <see cref="IRefreshTokenRepository.RevokeSessionAsync"/> did. <see cref="LockTimedOut"/> means nothing was
/// changed because another session operation of the same account did not finish in time; the caller must not claim
/// the session ended.
/// </summary>
public sealed record SessionRevocationResult(
    bool Found,
    Guid? UserId,
    int RevokedCount,
    bool LockTimedOut = false);

/// <summary>
/// Values stored in <c>ReplacedByTokenHash</c> that are not the hash of a successor token. They tell a revoked
/// token that was legitimately ended (the user signed in on too many devices) apart from one that was
/// rotated away, whose replay is a theft signal.
/// </summary>
public static class RefreshTokenMarkers
{
    /// <summary>Ended because a newer sign-in pushed this session out of the allowed number of devices.</summary>
    public const string Superseded = "superseded";
}

public interface IRefreshTokenRepository
{
    /// <summary>
    /// Stores the refresh token of a NEW sign-in. Sessions beyond the allowed number of devices (the oldest
    /// ones) are ended and marked <see cref="RefreshTokenMarkers.Superseded"/>.
    /// </summary>
    Task AddAsync(
        Guid userId,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default);

    /// <summary>
    /// <see cref="AddAsync"/> for a sign-in whose credentials were checked BEFORE this call (a password hash verified
    /// outside the account's session lock). Under the lock it re-reads the account and refuses, storing nothing, when
    /// the credentials can no longer be trusted: the credential version of the account's stored password hash is not
    /// <paramref name="expectedCredentialVersion"/> any more (a password change, reset or deletion committed in
    /// between), or the account was deleted or banned meanwhile. Other changes (a sign-out of another device, an
    /// e-mail change) do not refuse the sign-in. A null expectation means the caller has no credential to compare (only
    /// the deleted/banned check applies). Returns whether the token was stored.
    /// </summary>
    Task<bool> AddIfCredentialsUnchangedAsync(
        Guid userId,
        string? expectedCredentialVersion,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default);

    /// <summary>
    /// Stores the refresh token that replaces <paramref name="rotatedFrom"/> (or answers its replay), in the same
    /// family. A token without a family gets one here. Unlike <see cref="AddAsync"/> it ends no other session
    /// because of the rotation itself: a refresh on the phone must not sign the website out.
    /// </summary>
    Task AddRotatedAsync(
        RefreshTokenRecord rotatedFrom,
        string refreshToken,
        string? createdByIp,
        CancellationToken ct = default);

    /// <summary>
    /// Is the sign-in of this (revoked, rotated-away) token still alive? Only then may its replay inside the grace
    /// window be answered. Call it inside the refresh transaction, after the account's session lock is held.
    /// </summary>
    Task<SessionFamilyState> GetFamilyStateAsync(
        RefreshTokenRecord stored,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Ends the whole sign-in the presented token belongs to (every live token of its family, found even when the
    /// presented token itself was already rotated away). Serialised with refreshes and with every other session
    /// operation of the same account. <paramref name="expectedUserId"/>, when given, must own the token.
    /// </summary>
    Task<SessionRevocationResult> RevokeSessionAsync(
        Guid? expectedUserId,
        string refreshToken,
        DateTime now,
        string? revokedByIp,
        CancellationToken ct = default);

    Task<RefreshTokenRecord?> GetByRefreshTokenAsync(
        string refreshToken,
        CancellationToken ct = default);

    Task<bool> RevokeIfActiveAsync(
        Guid tokenId,
        DateTime now,
        string? revokedByIp,
        string? replacedByRefreshToken,
        CancellationToken ct = default);

    Task RevokeActiveTokensForUserAsync(
        Guid userId,
        DateTime now,
        string? revokedByIp,
        CancellationToken ct = default);

    Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default);

    /// <summary>
    /// Runs a credential change (password change or reset, phone number change) so that it can never be half done:
    /// ONE transaction that takes the account's session lock BEFORE its first write, runs <paramref name="action"/>
    /// (the credential write AND <see cref="RevokeActiveTokensForUserAsync"/>, in this order) and commits both
    /// together. If the lock, or a row lock the action needs, is not available in time (lock timeout or deadlock),
    /// the whole transaction is rolled back and <see cref="HudhudNestApi.Application.Auth.Commands.Logout.SessionLockTimeoutException"/>
    /// is thrown: nothing was changed, so the caller may be told to try again. Any other exception also rolls
    /// everything back and propagates unchanged. A result the action RETURNS (for example "wrong current password")
    /// is committed, so a counted failed attempt is kept.
    /// The action must do database work only: no network call, no cache or message-bus call, no e-mail. Those
    /// belong after this method returns, because the account's session lock is held until it does.
    /// </summary>
    Task<T> ExecuteCredentialChangeAsync<T>(
        Guid userId,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default);
}