using Microsoft.AspNetCore.Identity;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Identity.Services;

/// <summary>
/// Access and authentication-related operations for user accounts, including
/// password verification with integrated account lockout (AccessFailedCount tracking).
/// </summary>
public sealed class IdentityAccessService
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly SystemRoleGuarantee _roles;
    private readonly AppDbContext _db;

    public IdentityAccessService(UserManager<ApplicationUser> users, SystemRoleGuarantee roles, AppDbContext db)
    {
        _users = users;
        _roles = roles;
        _db = db;
    }

    /// <summary>
    /// A throwaway user carrying a real password hash, used only to spend the same
    /// hashing time on the "email not found" path that a real verification spends.
    /// The hash is produced once from a value no one can log in with, since this user
    /// is never persisted and never matched against a request.
    /// </summary>
    private static readonly Lazy<(ApplicationUser User, string Hash)> DummyCredential =
        new(() =>
        {
            var user = new ApplicationUser { Id = Guid.Empty, UserName = "dummy" };
            var hash = new PasswordHasher<ApplicationUser>()
                .HashPassword(user, "not-a-real-password-" + Guid.NewGuid().ToString("N"));

            return (user, hash);
        });

    /// <summary>
    /// Burns one password-hash verification and discards the result, so that a login
    /// attempt for an address that does not exist takes about as long as one for an
    /// address that does. See ILoginIdentityService.VerifyDummyPasswordAsync.
    /// </summary>
    public Task VerifyDummyPasswordAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var (user, hash) = DummyCredential.Value;

        // The result is intentionally unused: the work is the point, not the answer.
        _ = _users.PasswordHasher.VerifyHashedPassword(user, hash, "attempt");

        return Task.CompletedTask;
    }

    public async Task<IdentityOperationResult> AddLoginAsync(
        Guid id, string provider, string key, string displayName, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);
        return IdentityAdapterMapping.Result(await _users.AddLoginAsync(
            user,
            new UserLoginInfo(provider, key, displayName)));
    }

    /// <summary>
    /// Verifies the password and manages the account lockout mechanism.
    /// Increments AccessFailedCount on failure; resets it on success.
    /// Returns failure if the account is currently locked.
    /// </summary>
    public async Task<LoginPasswordVerificationResult> VerifyPasswordWithLockoutAsync(
        Guid id,
        string password,
        CancellationToken ct) =>
        (await VerifyPasswordForSessionAsync(id, password, ct)).Result;

    /// <summary>
    /// <see cref="VerifyPasswordWithLockoutAsync"/> plus the security stamp and the credential version of the row that
    /// was checked. Both are read from the same entity AFTER the check: <c>CheckPasswordAsync</c> may upgrade an old
    /// hash (which also rotates the stamp), so values read before the check would never match the stored ones for such
    /// accounts.
    /// </summary>
    public async Task<PasswordVerification> VerifyPasswordForSessionAsync(
        Guid id,
        string password,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);

        // Check if account is already locked
        if (await _users.IsLockedOutAsync(user))
        {
            return new(LoginPasswordVerificationResult.LockedOut, null);
        }

        var isPasswordValid = await _users.CheckPasswordAsync(user, password);

        if (isPasswordValid)
        {
            var stamp = user.SecurityStamp;
            var credentialVersion = CredentialVersion.Of(user.PasswordHash);

            // Reset failed attempts on successful password verification
            if (user.AccessFailedCount > 0)
            {
                var reset = await _users.ResetAccessFailedCountAsync(user);
                if (!reset.Succeeded)
                {
                    BestEffortUserUpdate.DiscardPendingChange(_db, user);
                }
            }

            return new(LoginPasswordVerificationResult.Success, stamp, credentialVersion);
        }

        // Increment failed attempt counter
        var result = await _users.AccessFailedAsync(user);
        if (!result.Succeeded)
        {
            BestEffortUserUpdate.DiscardPendingChange(_db, user);
            // Log but don't fail the password check; the count update failed but we should still reject
            return new(LoginPasswordVerificationResult.InvalidPassword, null);
        }

        return new(LoginPasswordVerificationResult.InvalidPassword, null);
    }

    /// <summary>
    /// Legacy method for backward compatibility. Directly checks password without lockout tracking.
    /// DO NOT USE IN NEW CODE - use VerifyPasswordWithLockoutAsync instead.
    /// </summary>
    [Obsolete("Use VerifyPasswordWithLockoutAsync instead to include account lockout protection.")]
    public async Task<bool> CheckPasswordAsync(Guid id, string password, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);
        return await _users.CheckPasswordAsync(user, password);
    }

    public async Task<IReadOnlyList<string>> GetRolesAsync(Guid id, CancellationToken ct)
    {
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);
        return (await _users.GetRolesAsync(user)).ToArray();
    }

    public async Task<IdentityOperationResult> AddToRoleAsync(Guid id, string role, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);
        await _roles.EnsureExistsAsync(role);
        return IdentityAdapterMapping.Result(await _users.AddToRoleAsync(user, role));
    }

    /// <summary>
    /// Checks if the account is currently locked due to too many failed login attempts.
    /// </summary>
    public async Task<bool> IsLockedOutAsync(Guid id, CancellationToken ct)
    {
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);
        return await _users.IsLockedOutAsync(user);
    }

    /// <summary>
    /// Gets the number of failed access attempts for the account.
    /// </summary>
    public async Task<int> GetAccessFailedCountAsync(Guid id, CancellationToken ct)
    {
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);
        return user.AccessFailedCount;
    }

    /// <summary>
    /// Gets the lockout end time for the account (if locked).
    /// </summary>
    public async Task<DateTimeOffset?> GetLockoutEndAsync(Guid id, CancellationToken ct)
    {
        var user = await IdentityAdapterMapping.RequireAsync(_users, id, ct);
        return user.LockoutEnd;
    }

    public async Task<IdentityOperationResult> RecordSuccessfulLoginAsync(
        Guid id,
        DateTime loginAtUtc,
        CancellationToken ct)
    {
        // Only the two bookkeeping columns are written, in one UPDATE that leaves the ConcurrencyStamp alone, so a
        // credential change that is in progress on the same account is not refused because of it (finding F-15).
        return await LastLoginRecorder.RecordAsync(_users, _db, id, loginAtUtc, ct);
    }
}
