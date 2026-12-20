using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Identity.Services;

/// <summary>
/// Records that a sign-in succeeded (LastLoginAt, UpdatedAt) without touching anything else on the user row.
///
/// Why not <c>UserManager.UpdateAsync</c>: it rotates the row's <c>ConcurrencyStamp</c>. A sign-in writes this
/// bookkeeping BEFORE it asks for the account's session lock, i.e. while a password change of the same account may
/// already hold that lock, have read the user and be hashing the new password. That change then writes with the
/// stamp it read, finds it rotated and is refused whole with 400 ConcurrencyFailure (finding F-15): a harmless
/// timestamp made a legitimate credential change fail. One <c>UPDATE</c> that sets only these two columns leaves
/// the stamp, the password hash, the security stamp, the lockout state and every other column exactly as they are,
/// so a change that read the row earlier still applies, while a write that really changes the credentials (it
/// rotates the stamp) is still detected by that change as before: optimistic concurrency is not weakened, it is only
/// no longer triggered by a write that does not touch the credential.
/// </summary>
internal static class LastLoginRecorder
{
    public static async Task<IdentityOperationResult> RecordAsync(
        UserManager<ApplicationUser> users,
        AppDbContext db,
        Guid id,
        DateTime loginAtUtc,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!db.Database.IsRelational())
        {
            // EF InMemory (test host only) cannot run a set-based UPDATE: keep the tracked-entity write there.
            var user = await IdentityAdapterMapping.RequireAsync(users, id, ct);
            user.LastLoginAt = loginAtUtc;
            user.UpdatedAt = loginAtUtc;
            return IdentityAdapterMapping.Result(await BestEffortUserUpdate.UpdateAsync(users, db, user));
        }

        // The query filter (soft-deleted users) stays on: a deleted account records nothing, as before.
        var updated = await db.Users
            .Where(user => user.Id == id)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(user => user.LastLoginAt, loginAtUtc)
                    .SetProperty(user => user.UpdatedAt, loginAtUtc),
                ct);

        if (updated == 0)
        {
            return IdentityOperationResult.Failed(new[] { "User not found." })
                with
            { ErrorCodes = new[] { "UserNotFound" } };
        }

        // A tracked copy of this user (the request's authentication tracks it) must agree with the row, otherwise the
        // next full-entity save of that copy would write the old values back. The values are adopted as the copy's
        // original values and neither property is left marked as modified.
        foreach (var entry in db.ChangeTracker.Entries<ApplicationUser>().Where(entry => entry.Entity.Id == id).ToList())
        {
            Adopt(entry.Property(user => user.LastLoginAt), loginAtUtc);
            Adopt(entry.Property(user => user.UpdatedAt), loginAtUtc);
        }

        return IdentityOperationResult.Success();
    }

    private static void Adopt<T>(Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry<ApplicationUser, T> property, T value)
    {
        property.CurrentValue = value;
        property.OriginalValue = value;
        property.IsModified = false;
    }
}
