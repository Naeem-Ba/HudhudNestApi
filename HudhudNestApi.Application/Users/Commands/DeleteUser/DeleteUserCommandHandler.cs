using System.Text.Json;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Users.Commands.DeleteUser;

/// <summary>
/// Account deletion — the real, server-side kind (Phase 5 / GDPR erasure), not a UI
/// affordance backed by nothing. Ordering follows the same "sensitive Identity + UserAccount
/// mutation together" shape as UpdateUserCommandHandler, plus the "invalidate every existing
/// session" shape LogoutCommandHandler/ChangePasswordCommandHandler already establish:
///
///   1. Re-authenticate (password-based accounts only — see DeleteUserCommand's doc comment).
///   2. Anonymize + soft-delete the Identity row and anonymize the UserAccount profile row,
///      atomically (one DB transaction: either both change or neither does).
///   3. Best-effort, non-transactional cleanup that cannot leave the account half-deleted
///      even if it fails: revoke every refresh token, invalidate the cached security stamp,
///      delete the Cloudinary avatar, write the audit trail.
///
/// See docs/ACCOUNT-DELETION-PRODUCTION-READINESS.md for the full data-dependency map this
/// implements and the retention/business-decision boundaries it deliberately does NOT cross
/// (e.g. properties/agencies/reviews owned by the deleted user are preserved, not deleted).
///
/// Finding F7 (Phase 2 database-readiness audit): the public "delete my account" entry point
/// is now <see cref="HudhudNestApi.Application.Users.Commands.RequestDeleteUser.RequestDeleteUserCommandHandler"/>,
/// which schedules this class's <see cref="ExecuteScheduledDeletionAsync"/> for later, cancellable
/// execution instead of calling <see cref="Handle"/> synchronously. <see cref="Handle"/> itself
/// is unchanged and remains fully valid — kept for any future caller that legitimately needs an
/// immediate, re-authenticated deletion with no grace period (e.g. an admin action, not built
/// here — see docs/ACCOUNT-DELETION-PRODUCTION-READINESS.md's F7 section for why "no bypass" was
/// the assumption applied rather than a decision made unilaterally). Both entry points share the
/// same anonymization transaction via <see cref="AnonymizeAndFinalizeAsync"/>, so there is exactly
/// one place that logic can drift.
/// </summary>
public sealed class DeleteUserCommandHandler
    : IRequestHandler<DeleteUserCommand, DeleteUserResult>
{
    private readonly IDeleteUserIdentityService _identity;
    private readonly ILoginIdentityService _login;
    private readonly IUserAccountRepository _accounts;
    private readonly IAgencyRepository _agencies;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IDeviceTokenService _deviceTokens;
    private readonly IUserSecurityStampCacheInvalidator _securityStampCacheInvalidator;
    private readonly IMediaStorageService _storage;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogService _auditLogs;
    private readonly ILogger<DeleteUserCommandHandler> _logger;
    private readonly HudhudNestApi.Application.Newsletter.INewsletterSubscriptionRepository? _newsletter;
    private readonly HudhudNestApi.Application.Ai.IAiConversationRepository? _aiConversations;

    public DeleteUserCommandHandler(
        IDeleteUserIdentityService identity,
        ILoginIdentityService login,
        IUserAccountRepository accounts,
        IAgencyRepository agencies,
        IRefreshTokenRepository refreshTokens,
        IDeviceTokenService deviceTokens,
        IUserSecurityStampCacheInvalidator securityStampCacheInvalidator,
        IMediaStorageService storage,
        IUnitOfWork unitOfWork,
        IAuditLogService auditLogs,
        ILogger<DeleteUserCommandHandler> logger,
        HudhudNestApi.Application.Newsletter.INewsletterSubscriptionRepository? newsletter = null,
        HudhudNestApi.Application.Ai.IAiConversationRepository? aiConversations = null)
    {
        _newsletter = newsletter;
        _aiConversations = aiConversations;
        _identity = identity;
        _login = login;
        _accounts = accounts;
        _agencies = agencies;
        _refreshTokens = refreshTokens;
        _deviceTokens = deviceTokens;
        _securityStampCacheInvalidator = securityStampCacheInvalidator;
        _storage = storage;
        _unitOfWork = unitOfWork;
        _auditLogs = auditLogs;
        _logger = logger;
    }

    public async Task<DeleteUserResult> Handle(
        DeleteUserCommand request,
        CancellationToken cancellationToken)
    {
        var identity =
            await _identity.FindByIdAsync(
                request.UserId,
                cancellationToken);

        if (identity is null ||
            identity.IsDeleted)
        {
            return DeleteUserResult.UserNotFound();
        }

        /*
         * Re-authentication (§6/§25 of the account-deletion spec): only meaningful for an
         * account that actually has a password. A social-login-only account has nothing to
         * verify a submitted password against — see IdentityAccountSnapshot.HasPassword and
         * DeleteUserCommand's doc comment for why that is not treated as a bypass.
         */
        if (identity.HasPassword)
        {
            if (string.IsNullOrWhiteSpace(request.CurrentPassword))
            {
                return DeleteUserResult.Fail(new[] { "CURRENT_PASSWORD_REQUIRED" });
            }

            var verification =
                await _login.VerifyPasswordWithLockoutAsync(
                    identity.IdentityId,
                    request.CurrentPassword,
                    cancellationToken);

            if (verification == LoginPasswordVerificationResult.LockedOut)
            {
                return DeleteUserResult.Fail(new[] { "ACCOUNT_LOCKED" });
            }

            if (verification != LoginPasswordVerificationResult.Success)
            {
                return DeleteUserResult.Fail(new[] { "INVALID_CURRENT_PASSWORD" });
            }
        }

        return await AnonymizeAndFinalizeAsync(
            identity,
            request.IpAddress,
            cancellationToken);
    }

    /// <summary>
    /// Executes an already-decided, already-due deletion with no re-authentication step — the
    /// scheduled-deletion sweep's entry point (Finding F7): by the time a request's
    /// <c>DeletionScheduledFor</c> arrives, the owner authenticated once already, at request
    /// time, and had the entire delay window to cancel. There is no password or IP address to
    /// check against here (a background sweep has neither), which is exactly why this is a
    /// separate method from <see cref="Handle"/> rather than a "skip re-auth" flag threaded
    /// through <see cref="DeleteUserCommand"/>.
    /// </summary>
    public async Task<DeleteUserResult> ExecuteScheduledDeletionAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var identity =
            await _identity.FindByIdAsync(
                userId,
                cancellationToken);

        if (identity is null ||
            identity.IsDeleted)
        {
            return DeleteUserResult.UserNotFound();
        }

        return await AnonymizeAndFinalizeAsync(
            identity,
            ipAddress: null,
            cancellationToken);
    }

    /// <summary>
    /// The shared core both <see cref="Handle"/> and <see cref="ExecuteScheduledDeletionAsync"/>
    /// call once re-authentication (if any) has already happened and <paramref name="identity"/>
    /// is confirmed to exist and not already be deleted. See the class doc comment for why this
    /// extraction exists.
    /// </summary>
    private async Task<DeleteUserResult> AnonymizeAndFinalizeAsync(
        IdentityAccountSnapshot identity,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        var account =
            await _accounts.GetByIdAsync(
                identity.UserAccountId,
                cancellationToken);

        if (account is null)
        {
            _logger.LogWarning(
                "UserAccount profile was not found for identity {IdentityId} during account deletion.",
                identity.IdentityId);

            return DeleteUserResult.UserNotFound();
        }

        var now =
            DateTime.UtcNow;

        // Read before Anonymize() clears it — this is the only handle we have on the
        // Cloudinary asset once the DB row no longer carries it.
        var previousProfileImagePublicId =
            account.ProfileImagePublicId;

        var anonymizedEmail =
            BuildAnonymizedEmail(identity.IdentityId);

        var transferredListings = 0;
        var expiredListings = 0;
        Guid? listingsMovedTo = null;

        await _unitOfWork.BeginTransactionAsync(
            cancellationToken);

        try
        {
            var credentialsResult =
                await _identity.AnonymizeCredentialsAsync(
                    identity.IdentityId,
                    anonymizedEmail,
                    now,
                    cancellationToken);

            if (!credentialsResult.Succeeded)
            {
                _logger.LogWarning(
                    "Credential anonymization failed for identity {IdentityId}. Errors: {Errors}",
                    identity.IdentityId,
                    string.Join(", ", credentialsResult.Errors));

                await _unitOfWork.RollbackTransactionAsync(
                    CancellationToken.None);

                return DeleteUserResult.Fail(credentialsResult.Errors);
            }

            /*
             * Rotate the security stamp so existing access tokens can no longer pass the
             * per-request stamp check (see CachedSecurityStampValidator). Preserve the
             * previous behavior: a stamp-update failure is logged but does not abort the
             * deletion — IsDeleted alone already fails that same check.
             */
            var stampResult =
                await _identity.UpdateSecurityStampAsync(
                    identity.IdentityId,
                    cancellationToken);

            if (!stampResult.Succeeded)
            {
                _logger.LogWarning(
                    "Security stamp update failed while deleting identity {IdentityId}. Errors: {Errors}",
                    identity.IdentityId,
                    string.Join(", ", stampResult.Errors));
            }

            var deleteResult =
                await _identity.SoftDeleteAsync(
                    identity.IdentityId,
                    now,
                    cancellationToken);

            if (!deleteResult.Succeeded)
            {
                _logger.LogWarning(
                    "Soft delete failed for identity {IdentityId}. Errors: {Errors}",
                    identity.IdentityId,
                    string.Join(", ", deleteResult.Errors));

                await _unitOfWork.RollbackTransactionAsync(
                    CancellationToken.None);

                return DeleteUserResult.Fail(deleteResult.Errors);
            }

            /*
             * Product rule (owner decision, 2026-10-13): a member of a real-estate office keeps
             * their listings up when the account goes, and inquiries about them reach the office
             * owner. Handing the listings to the owner does both, since every message,
             * notification and visit request is addressed from Property.OwnerId. Anyone not in an
             * office keeps nothing running: their listings simply run out on their normal expiry
             * date (ListingExpiryHostedService). The office owner's own deletion is not covered
             * by the rule -- there is nobody to hand over to.
             */
            if (account.AgencyId is { } agencyId)
            {
                var agency =
                    await _agencies.GetByIdAsync(
                        agencyId,
                        cancellationToken);

                if (agency is not null &&
                    agency.OwnerUserId != account.Id)
                {
                    var agencyOwner =
                        await _accounts.GetByIdAsync(
                            agency.OwnerUserId,
                            cancellationToken);

                    if (agencyOwner is not null &&
                        !agencyOwner.IsDeleted)
                    {
                        transferredListings =
                            await _agencies.TransferListingsAsync(
                                account.Id,
                                agencyOwner.Id,
                                now,
                                cancellationToken);

                        listingsMovedTo = agencyOwner.Id;
                    }
                }
            }

            /*
             * QA Phase 25 (P5-D01): everyone whose listings were not handed to an office owner
             * above has their listings taken off the site now. They used to stay public with a
             * contact person who no longer existed, until the normal expiry date (up to 90 days).
             * They become Expired, and the expiry sweep deletes them -- images included -- after
             * the usual grace period. This happens at execution, not at the deletion request,
             * because the owner can still cancel during the request's waiting period.
             */
            if (listingsMovedTo is null)
            {
                expiredListings =
                    await _agencies.ExpireListingsOfErasedOwnerAsync(
                        account.Id,
                        now,
                        cancellationToken);
            }

            /*
             * Push device tokens are install identifiers, not content the deletion rules keep:
             * drop them with the account so no notification can ring on the phone afterwards
             * and no identifier outlives the person (QA Phase 5, P5-D05).
             */
            await _deviceTokens.RemoveAllForUserAsync(
                account.Id,
                cancellationToken);

            /*
             * Newsletter (2026-11-13 legal review): the account's marketing consent is withdrawn and the address
             * erased in the same transaction. The row stays with the address hash and the event trail, so the
             * withdrawal remains provable and the address stays suppressed; nothing else about the person remains.
             */
            if (_newsletter is not null)
            {
                foreach (var subscription in await _newsletter.GetByUserIdAsync(account.Id, cancellationToken))
                {
                    subscription.Unsubscribe(
                        HudhudNestApi.Domain.Enums.ConsentSource.Web,
                        HudhudNestApi.Domain.Enums.ConsentMethod.AccountDeletion,
                        now);
                    subscription.EraseEmail(HudhudNestApi.Domain.Enums.ConsentMethod.AccountDeletion, now);
                }
            }

            /*
             * Hudhud AI: the assistant conversations are the person's own words and are not kept for anything,
             * so they go with the account (messages cascade), in the same transaction.
             */
            if (_aiConversations is not null)
            {
                await _aiConversations.DeleteAllForUserAsync(account.Id, cancellationToken);
            }

            account.Anonymize(now);

            await _unitOfWork.SaveChangesAsync(
                cancellationToken);

            await _unitOfWork.CommitTransactionAsync(
                cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(
                CancellationToken.None);

            throw;
        }

        /*
         * Everything below is deliberately outside the transaction: the account is already
         * deleted at this point (committed), and none of these steps can be rolled back
         * anyway (a revoked refresh token, an invalidated cache entry, or a deleted Cloudinary
         * asset does not "undo"). Same pattern as LogoutCommandHandler (always invalidate the
         * cache) and UploadUserAvatarCommandHandler (best-effort external-storage cleanup).
         */
        await _refreshTokens.RevokeActiveTokensForUserAsync(
            identity.IdentityId,
            now,
            ipAddress,
            cancellationToken);

        await _securityStampCacheInvalidator.InvalidateAsync(
            identity.IdentityId,
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(previousProfileImagePublicId))
        {
            try
            {
                await _storage.DeleteImageAsync(
                    previousProfileImagePublicId,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to delete profile image from storage after account deletion. IdentityId={IdentityId}",
                    identity.IdentityId);
            }
        }

        await _auditLogs.LogAsync(
            userId: identity.IdentityId,
            action: AuditActions.AccountDeletionCompleted,
            ipAddress: ipAddress,
            oldValue: null,
            newValue: JsonSerializer.Serialize(
                new
                {
                    userId = identity.IdentityId,
                    timestamp = now,
                    listingsTransferred = transferredListings,
                    listingsTransferredTo = listingsMovedTo,
                    listingsExpired = expiredListings
                }),
            ct: cancellationToken);

        return DeleteUserResult.Ok();
    }

    /// <summary>
    /// A stable, unmistakably-non-deliverable, per-account-unique placeholder — frees the
    /// real email/username for reuse (they carry unique indexes) without ever colliding
    /// across two deleted accounts. ".invalid" is the reserved TLD for exactly this purpose
    /// (RFC 2606) — never resolvable, so nothing could ever be sent to it by mistake.
    /// </summary>
    private static string BuildAnonymizedEmail(Guid identityId)
        => $"deleted-{identityId:N}@deleted.invalid";
}
