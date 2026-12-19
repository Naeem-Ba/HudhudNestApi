using Microsoft.AspNetCore.Identity;
using HudhudNestApi.Application.Auth.Models;
using CredentialVersion = HudhudNestApi.Application.Auth.Models.CredentialVersion;
using HudhudNestApi.Infrastructure.Identity.Entities;

namespace HudhudNestApi.Infrastructure.Identity.Services;

internal static class IdentityAdapterMapping
{
    public static IdentityAccountSnapshot Snapshot(ApplicationUser user) =>
        new(
            user.Id,
            user.Id,
            user.Email,
            user.PhoneNumber,
            user.EmailConfirmed,
            user.PhoneNumberConfirmed,
            !string.IsNullOrWhiteSpace(user.PasswordHash),
            user.IsDeleted,
            user.UserName,
            user.SecurityStamp,
            user.PhoneLastVerifiedAtUtc,
            user.PhoneVerificationDueAtUtc,
            user.PhoneVerificationGraceEndsAtUtc,
            user.PhoneVerificationState,
            user.IsBanned,
            user.LockoutEnd,
            CredentialVersion.Of(user.PasswordHash));

    public static IdentityOperationResult Result(IdentityResult result) =>
        result.Succeeded
            ? IdentityOperationResult.Success()
            : IdentityOperationResult.Failed(result.Errors.Select(error => error.Description))
                with
            { ErrorCodes = result.Errors.Select(error => error.Code).ToArray() };

    public static async Task<ApplicationUser> RequireAsync(
        UserManager<ApplicationUser> users,
        Guid identityId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await users.FindByIdAsync(identityId.ToString())
            ?? throw new InvalidOperationException($"Identity user '{identityId}' was not found.");
    }
}
