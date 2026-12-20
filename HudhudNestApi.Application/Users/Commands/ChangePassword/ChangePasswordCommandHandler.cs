using System.Text.Json;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Users.Commands.ChangePassword;

public sealed class ChangePasswordCommandHandler
    : IRequestHandler<
        ChangePasswordCommand,
        ChangePasswordResult>
{
    private readonly IChangePasswordIdentityService _identity;

    private readonly IAuditLogService _auditLogs;

    private readonly IRefreshTokenRepository _refreshTokens;

    private readonly ISecurityAlertDispatcher _securityAlerts;

    private readonly ILogger<ChangePasswordCommandHandler>
        _logger;

    public ChangePasswordCommandHandler(
        IChangePasswordIdentityService identity,
        IAuditLogService auditLogs,
        IRefreshTokenRepository refreshTokens,
        ISecurityAlertDispatcher securityAlerts,
        ILogger<ChangePasswordCommandHandler> logger)
    {
        _identity = identity;
        _auditLogs = auditLogs;
        _refreshTokens = refreshTokens;
        _securityAlerts = securityAlerts;
        _logger = logger;
    }

    public async Task<ChangePasswordResult> Handle(
        ChangePasswordCommand request,
        CancellationToken cancellationToken)
    {
        var identity =
            await _identity.FindByIdAsync(
                request.UserId,
                cancellationToken);

        if (identity is null ||
            identity.IsDeleted)
        {
            return ChangePasswordResult.UserNotFound();
        }

        var changedAtUtc =
            DateTime.UtcNow;

        /*
         * One transaction, lock first: the account's session lock is taken BEFORE the password is written, the
         * password (and the credential-change timestamp) are written, and every refresh token from before the
         * change is ended, all committed together. If the lock or the end of the sessions cannot be completed in
         * time the whole change is rolled back and the caller gets SessionLockTimeoutException (503): there is
         * never a committed new password next to a refresh token that still works (finding F-1).
         *
         * Database work only inside: the security-stamp cache (Redis), the audit entry and the e-mail follow
         * after the commit, because the lock is held until the transaction ends.
         */
        var change =
            await _refreshTokens.ExecuteCredentialChangeAsync(
                identity.IdentityId,
                async innerCt =>
                {
                    var changed =
                        await _identity.ChangePasswordAsync(
                            identity.IdentityId,
                            request.CurrentPassword,
                            request.NewPassword,
                            innerCt);

                    if (!changed.Succeeded)
                    {
                        // A returned failure is committed on purpose: a wrong current password is counted
                        // towards the account lock-out, and that count must survive.
                        return new PasswordChangeOutcome(changed, null);
                    }

                    /*
                     * Preserve the previous metadata behavior without exposing
                     * the concrete Identity entity to the Application layer.
                     */
                    var metadata =
                        await _identity.RecordCredentialChangeAsync(
                            identity.IdentityId,
                            changedAtUtc,
                            innerCt);

                    /*
                     * A password change must not leave pre-existing refresh tokens usable,
                     * exactly like the reset-password flow (ResetPasswordCommandHandler) --
                     * otherwise a session obtained before the change (e.g. by someone who
                     * had briefly gained access) would keep working after the owner
                     * "secures" the account by changing the password.
                     */
                    await _refreshTokens.RevokeActiveTokensForUserAsync(
                        identity.IdentityId,
                        changedAtUtc,
                        request.IpAddress,
                        innerCt);

                    return new PasswordChangeOutcome(changed, metadata);
                },
                cancellationToken);

        var result =
            change.Password;

        if (!result.Succeeded)
        {
            _logger.LogWarning(
                "Password change failed for identity {IdentityId}. Errors: {Errors}",
                identity.IdentityId,
                string.Join(
                    ", ",
                    result.Errors));

            return ChangePasswordResult.Fail(
                result.Errors,
                result.ErrorCodes);
        }

        var metadataResult =
            change.Metadata!;

        if (!metadataResult.Succeeded)
        {
            _logger.LogWarning(
                "Identity metadata update failed after password change for identity {IdentityId}. Errors: {Errors}",
                identity.IdentityId,
                string.Join(
                    ", ",
                    metadataResult.Errors));
        }

        /*
         * Preserve the previous explicit security-stamp rotation. It also drops the cached stamp snapshot, so it
         * runs AFTER the commit: a cache entry dropped before the commit could be refilled with the old stamp.
         */
        var stampResult =
            await _identity.UpdateSecurityStampAsync(
                identity.IdentityId,
                cancellationToken);

        if (!stampResult.Succeeded)
        {
            _logger.LogWarning(
                "Security stamp update failed after password change for identity {IdentityId}. Errors: {Errors}",
                identity.IdentityId,
                string.Join(
                    ", ",
                    stampResult.Errors));
        }

        await _auditLogs.LogAsync(
            userId:
                identity.IdentityId,

            action:
                AuditActions.ChangePassword,

            ipAddress:
                request.IpAddress,

            oldValue:
                null,

            newValue:
                JsonSerializer.Serialize(
                    new
                    {
                        userId =
                            identity.IdentityId,

                        securityStampUpdated =
                            stampResult.Succeeded,

                        refreshTokensRevoked =
                            true,

                        timestamp =
                            changedAtUtc
                    }),

            ct:
                cancellationToken);

        QueuePasswordChangedConfirmation(identity);

        return ChangePasswordResult.Ok();
    }

    private sealed record PasswordChangeOutcome(
        IdentityOperationResult Password,
        IdentityOperationResult? Metadata);

    /// <summary>
    /// Tells the account owner the password was changed. The dispatcher picks the language from
    /// the account's saved preference; phone-only accounts have no address, so nothing is queued.
    /// </summary>
    private void QueuePasswordChangedConfirmation(IdentityAccountSnapshot identity)
    {
        if (string.IsNullOrWhiteSpace(identity.Email) ||
            string.IsNullOrWhiteSpace(identity.UserName))
        {
            return;
        }

        _securityAlerts.Enqueue(new SecurityAlertRequest(
            SecurityAlertKind.PasswordChangedConfirmation,
            UserEmail: identity.Email,
            UserName: identity.UserName));
    }
}
