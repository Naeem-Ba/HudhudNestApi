using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Notifications.Push;

namespace HudhudNestApi.Application.Auth.Commands.Logout;

// UserId is null when the caller's access token was missing or expired and only the refresh
// token (HttpOnly cookie) identifies the session; the handler then resolves the owner from it.
public sealed record LogoutCommand(
    Guid? UserId,
    string RefreshToken,
    string? IpAddress = null,
    // The device's push (FCM) token, sent by the app so this sign-out also ends the device's notifications for the
    // account. Optional: older apps and the web send none.
    string? PushToken = null)
    : IRequest;

public sealed partial class LogoutCommandHandler
    : IRequestHandler<LogoutCommand>
{
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly ILogoutIdentityService _identity;
    private readonly IUserSecurityStampCacheInvalidator
        _securityStampCacheInvalidator;
    private readonly IDeviceTokenService _deviceTokens;
    private readonly ILogger<LogoutCommandHandler> _logger;

    public LogoutCommandHandler(
        IRefreshTokenRepository refreshTokens,
        ILogoutIdentityService identity,
        IUserSecurityStampCacheInvalidator securityStampCacheInvalidator,
        IDeviceTokenService deviceTokens,
        ILogger<LogoutCommandHandler> logger)
    {
        _deviceTokens = deviceTokens;
        _refreshTokens = refreshTokens;
        _identity = identity;
        _securityStampCacheInvalidator =
            securityStampCacheInvalidator;
        _logger = logger;
    }

    public async Task Handle(
        LogoutCommand request,
        CancellationToken ct)
    {
        // The whole sign-in the presented token belongs to is ended (every live token of its family, also when the
        // presented one was already rotated away), under the account's session lock so a refresh racing with this
        // sign-out cannot leave a live token behind. Nothing else (device unbind, stamp, cache) runs under that lock.
        var ended =
            await _refreshTokens.RevokeSessionAsync(
                request.UserId,
                request.RefreshToken,
                DateTime.UtcNow,
                request.IpAddress,
                ct);

        if (ended.LockTimedOut)
        {
            throw new SessionLockTimeoutException();
        }

        // Bearer: the caller is known even when the refresh token is unknown or already dead (the stamp and the
        // cache below must still follow an explicit sign-out). No Bearer: only a token that really ended a live
        // session proves who is logging out; an unknown or already dead one changes nothing (the controller still
        // clears the cookie).
        Guid owner;

        if (request.UserId is { } bearerUserId)
        {
            owner = bearerUserId;
        }
        else if (ended is { Found: true, RevokedCount: > 0, UserId: { } tokenOwner })
        {
            owner = tokenOwner;
        }
        else
        {
            return;
        }

        var userId = owner;

        await UnbindDeviceAsync(userId, request.PushToken, ct);

        var revoked = ended.RevokedCount > 0;

        var identity =
            await _identity.FindByIdAsync(
                userId,
                ct);

        if (identity is not null &&
            !identity.IsDeleted)
        {
            var stampResult =
                await _identity.UpdateSecurityStampAsync(
                    identity.IdentityId,
                    ct);

            if (!stampResult.Succeeded)
            {
                _logger.LogWarning(
                    "Security stamp update failed during logout for identity {IdentityId}. Errors: {Errors}",
                    identity.IdentityId,
                    string.Join(
                        ", ",
                        stampResult.Errors));
            }
        }

        /*
         * Always invalidate the cached security stamp.
         *
         * This is required both when:
         * - the Identity security stamp was successfully changed;
         * - the Identity update failed;
         * - the Identity account no longer exists;
         * - the Identity account is soft-deleted.
         *
         * The cache must never retain a stale authentication stamp
         * after an explicit logout operation.
         */
        await _securityStampCacheInvalidator.InvalidateAsync(
            userId,
            ct);

        if (revoked)
        {
            _logger.LogInformation(
                "Identity {IdentityId} logged out, refresh token was revoked, and security-stamp cache was invalidated.",
                userId);
        }
    }
}

/// <summary>
/// A session operation could not take the account's session lock in time (another session operation of the same account was
/// still running). Nothing was changed. Sign-out: the controller answers 503 LOGOUT_NOT_CONFIRMED so the client does not
/// report the session as ended. Sign-in: 503 SESSION_LOCK_TIMEOUT, no session is issued.
/// </summary>
public sealed class SessionLockTimeoutException : Exception
{
    public SessionLockTimeoutException()
        : base("The account's session lock was not available in time; the sign-out was not applied.")
    {
    }

    /// <summary>The same condition met by another operation (sign-in): <paramref name="message"/> says what was not applied.</summary>
    public SessionLockTimeoutException(string message)
        : base(message)
    {
    }
}

public sealed partial class LogoutCommandHandler
{
    private const int MaxPushTokenLength = 512;

    /// <summary>
    /// Ends this device's notifications for the account that is signing out. Only the signing-out user's own row for
    /// exactly this token is removed, so another account's binding and the account's other devices are untouched.
    /// It never fails the sign-out: the session end matters more, and the dispatcher also refuses to send to an
    /// account without a live session.
    /// </summary>
    private async Task UnbindDeviceAsync(Guid userId, string? pushToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pushToken) || pushToken.Length > MaxPushTokenLength)
        {
            return;
        }

        try
        {
            await _deviceTokens.UnregisterAsync(userId, pushToken, ct);
            _logger.LogInformation(
                "Device {DeviceFingerprint} was unbound from user {UserId} at sign-out.",
                PushTokenFingerprint.Of(pushToken),
                userId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Unbinding device {DeviceFingerprint} at sign-out failed for user {UserId}.",
                PushTokenFingerprint.Of(pushToken),
                userId);
        }
    }
}

public sealed class LogoutCommandValidator
    : AbstractValidator<LogoutCommand>
{
    public LogoutCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEqual(Guid.Empty);

        RuleFor(x => x.RefreshToken)
            .NotEmpty();
    }
}
