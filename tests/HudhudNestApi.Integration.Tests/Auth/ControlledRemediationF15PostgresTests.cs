using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using Xunit;
using Xunit.Abstractions;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Controlled remediation 2026-12-20, finding F-15: recording a successful sign-in (LastLoginAt) used to rotate the user
/// row's ConcurrencyStamp, which made a password change that was hashing at that moment fail with 400 ConcurrencyFailure.
/// The interleaving is made deterministic: the new password's hash is held at a gate (a decorating IPasswordHasher), the
/// competing sign-in runs completely through its bookkeeping write meanwhile, then the change is released. Real HTTP
/// pipeline, real PostgreSQL, synthetic accounts. These tests ADD to the audit tests (the earlier F15 test that forges a
/// foreign stamp rotation with SQL is untouched and still describes the genuine-conflict case).
/// </summary>
[Collection("AuthPostgres")]
public sealed class ControlledRemediationF15PostgresTests : SessionFamilyPostgresTestBase
{
    private const string NewPw = "N3w-Strong!Pass-9";
    private static int _phoneSeed = (Environment.TickCount & 0xFFFFF) + 7_000_000;

    private readonly ITestOutputHelper _output;
    private readonly GatedPasswordHasher _gate = new();

    public ControlledRemediationF15PostgresTests(ITestOutputHelper output) => _output = output;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        TestIpHost.Configure(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPasswordHasher<ApplicationUser>>();
            services.AddSingleton<IPasswordHasher<ApplicationUser>>(_gate);
        });
    }

    /// <summary>Hashing the armed password parks the calling request until the test lets it go.</summary>
    private sealed class GatedPasswordHasher : IPasswordHasher<ApplicationUser>
    {
        private readonly PasswordHasher<ApplicationUser> _inner = new();
        private readonly ManualResetEventSlim _proceed = new(true);
        private volatile string? _armedFor;

        public TaskCompletionSource Entered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm(string password)
        {
            Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _proceed.Reset();
            _armedFor = password;
        }

        public void Release() => _proceed.Set();

        public string HashPassword(ApplicationUser user, string password)
        {
            if (password == _armedFor)
            {
                Entered.TrySetResult();
                if (!_proceed.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("the test never released the gate");
            }

            return _inner.HashPassword(user, password);
        }

        public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword) =>
            _inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
    }

    private sealed record Reply(HttpStatusCode Status, string Body, bool SetCookie, string? Access);

    private async Task<Reply> SendAsync(string path, object body, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-Test-Ip", TestIpHost.NextIp());
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        string? access = null;
        try { access = System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("accessToken").GetString(); } catch { /* not a sign-in answer */ }
        return new Reply(response.StatusCode, text, response.Headers.Contains("Set-Cookie"), access);
    }

    private static async Task<string?> StrAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private static Task<string?> ColumnAsync(Guid user, string column) => StrAsync($"""SELECT "{column}"::text FROM "Users" WHERE "Id" = '{user}'""");

    private static Task<long> LiveAsync(Guid user) => ConcurrencyAudit.ScalarAsync(ConnectionString,
        $"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{user}' AND NOT "IsRevoked" AND "ExpiresAt" > (now() at time zone 'utc')""");

    private async Task<string> AccessAsync(string email)
    {
        var login = await SendAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.Status);
        return login.Access!;
    }

    /// <summary>
    /// Starts the change, waits until it holds the account's session lock and is hashing the new password, runs
    /// <paramref name="competing"/> to the point where it has written its bookkeeping, then releases the change.
    /// </summary>
    private async Task<(Reply Change, Reply Competing)> InterleaveAsync(Guid userId, string accessOfChange, Func<Task<Reply>> competing, Func<Task>? whileHashing = null)
    {
        var lastLoginBefore = await ColumnAsync(userId, "LastLoginAt");
        _gate.Arm(NewPw);
        var change = SendAsync("/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, accessOfChange);
        await _gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Task<Reply>? other = null;
        if (competing is not null)
        {
            other = competing();
            // the competing sign-in has written LastLoginAt (it is now waiting for the session lock the change holds)
            await ConcurrencyAudit.WaitUntilAsync(ConnectionString,
                $"""SELECT count(*) FROM "Users" WHERE "Id" = '{userId}' AND "LastLoginAt"::text IS DISTINCT FROM {(lastLoginBefore is null ? "NULL" : $"'{lastLoginBefore}'")}""");
        }

        if (whileHashing is not null) await whileHashing();
        _gate.Release();
        return (await change, other is null ? null! : await other);
    }

    [Fact(DisplayName = "F-15: a password sign-in that records its login while the change is hashing no longer refuses the change; the change applies, every session ends, LastLoginAt is recorded")]
    public async Task PasswordLoginDuringHashWindow_DoesNotRefuseTheChange()
    {
        var access = await AccessAsync(Email);
        var hashBefore = await ColumnAsync(UserId, "PasswordHash");

        var (change, login) = await InterleaveAsync(UserId, access, () => SendAsync("/api/auth/login", new { email = Email, password = Password }));
        _output.WriteLine($"change {(int)change.Status} / competing password login {(int)login.Status} {login.Body[..Math.Min(100, login.Body.Length)]}");

        Assert.Equal(HttpStatusCode.NoContent, change.Status);
        Assert.NotEqual(hashBefore, await ColumnAsync(UserId, "PasswordHash"));
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, login.Status); // it waited for the lock only milliseconds
        Assert.Equal(0, await LiveAsync(UserId)); // invariant: no live session after a committed change, the competing one included
        Assert.NotNull(await ColumnAsync(UserId, "LastLoginAt"));
        // the account works with the new password and not with the old one
        _gate.Release();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("/api/auth/login", new { email = Email, password = NewPw })).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync("/api/auth/login", new { email = Email, password = Password })).Status);
    }

    [Fact(DisplayName = "F-15: a phone sign-in that records its login while the change is hashing no longer refuses the change")]
    public async Task PhoneLoginDuringHashWindow_DoesNotRefuseTheChange()
    {
        var email = $"f15ph{Guid.NewGuid():N}@test.local";
        var phone = $"+9639{Interlocked.Increment(ref _phoneSeed) % 100_000_000:D8}";
        var userId = (await Database.SeedUserAsync(email, phone, emailConfirmed: true, phoneConfirmed: true)).IdentityId;
        var access = await AccessAsync(email);
        var hashBefore = await ColumnAsync(userId, "PasswordHash");

        var (change, login) = await InterleaveAsync(userId, access, () => SendAsync("/api/auth/phone/login", new { phoneNumber = phone, password = Password }));
        _output.WriteLine($"change {(int)change.Status} / competing phone login {(int)login.Status} {login.Body[..Math.Min(100, login.Body.Length)]}");

        Assert.Equal(HttpStatusCode.NoContent, change.Status);
        Assert.NotEqual(hashBefore, await ColumnAsync(userId, "PasswordHash"));
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, login.Status);
        Assert.Equal(0, await LiveAsync(userId));
        Assert.NotNull(await ColumnAsync(userId, "LastLoginAt"));
    }

    [Fact(DisplayName = "F-15: a GENUINE concurrent credential write (new hash and rotated stamp, committed while the change hashes) is still detected: 400 ConcurrencyFailure, the other write's hash is not overwritten, the sessions survive")]
    public async Task GenuineConcurrentCredentialWrite_IsStillRefused_AndNeverOverwritten()
    {
        var access = await AccessAsync(Email);
        var liveBefore = await LiveAsync(UserId);
        var foreignHash = new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), "Other-Strong!Pass-7");

        var (change, _) = await InterleaveAsync(UserId, access, competing: null!, whileHashing: async () =>
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var write = new NpgsqlCommand(
                """UPDATE "Users" SET "PasswordHash" = @h, "SecurityStamp" = gen_random_uuid()::text, "ConcurrencyStamp" = gen_random_uuid()::text WHERE "Id" = @u""", connection);
            write.Parameters.AddWithValue("h", foreignHash);
            write.Parameters.AddWithValue("u", UserId);
            Assert.Equal(1, await write.ExecuteNonQueryAsync());
        });

        Assert.Equal(HttpStatusCode.BadRequest, change.Status);
        Assert.Contains("ConcurrencyFailure", change.Body);
        Assert.Equal(foreignHash, await ColumnAsync(UserId, "PasswordHash"));
        Assert.Equal(liveBefore, await LiveAsync(UserId));
    }

    [Fact(DisplayName = "F-15: a normal sign-in writes LastLoginAt and UpdatedAt and nothing else (ConcurrencyStamp, SecurityStamp, PasswordHash, lockout columns are byte-identical); a normal change then applies")]
    public async Task NormalSignIn_TouchesOnlyTheTwoBookkeepingColumns()
    {
        string[] others = ["ConcurrencyStamp", "SecurityStamp", "PasswordHash", "AccessFailedCount", "LockoutEnd", "Email", "PhoneNumber", "EmailConfirmed", "IsBanned", "IsDeleted"];
        var before = new Dictionary<string, string?>();
        foreach (var column in others) before[column] = await ColumnAsync(UserId, column);
        var lastBefore = await ColumnAsync(UserId, "LastLoginAt");
        var updatedBefore = await ColumnAsync(UserId, "UpdatedAt");

        var access = await AccessAsync(Email);

        foreach (var column in others) Assert.Equal(before[column], await ColumnAsync(UserId, column));
        Assert.NotEqual(lastBefore, await ColumnAsync(UserId, "LastLoginAt"));
        Assert.NotEqual(updatedBefore, await ColumnAsync(UserId, "UpdatedAt"));

        _gate.Release();
        var change = await SendAsync("/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, access);
        Assert.Equal(HttpStatusCode.NoContent, change.Status);
        Assert.Equal(0, await LiveAsync(UserId));
    }

    [Fact(DisplayName = "F-15: the tracked user stays consistent after the bookkeeping write (no stale value written back by a later full-entity save), and a STALE copy is still refused when it is saved after a real credential change")]
    public async Task TrackedCopy_StaysConsistent_AndStaleCopyIsStillRefused()
    {
        var at = new DateTime(2026, 12, 20, 9, 30, 15, 123, DateTimeKind.Utc);

        // 1) same scope: record, then save the tracked entity as a whole (UserManager.UpdateAsync marks every column)
        using (var scope = App.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var login = scope.ServiceProvider.GetRequiredService<ILoginIdentityService>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tracked = await users.FindByIdAsync(UserId.ToString());
            Assert.NotNull(tracked);

            var result = await login.RecordSuccessfulLoginAsync(UserId, at, CancellationToken.None);
            Assert.True(result.Succeeded);
            Assert.Equal(at, tracked!.LastLoginAt);
            Assert.False(db.Entry(tracked).Property(u => u.LastLoginAt).IsModified);
            Assert.True((await users.UpdateAsync(tracked)).Succeeded);
        }

        Assert.Equal(at, DateTime.SpecifyKind(DateTime.Parse(await ColumnAsync(UserId, "LastLoginAt") ?? "", System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc));

        // 2) a copy read before a real credential change: the bookkeeping write still goes through (it carries no stamp),
        //    the full-entity save of the stale copy is refused and does not undo the change
        using var scopeA = App.Services.CreateScope();
        var usersA = scopeA.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var loginA = scopeA.ServiceProvider.GetRequiredService<ILoginIdentityService>();
        var stale = await usersA.FindByIdAsync(UserId.ToString());
        Assert.NotNull(stale);

        string hashAfterChange;
        using (var scopeB = App.Services.CreateScope())
        {
            var usersB = scopeB.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var fresh = await usersB.FindByIdAsync(UserId.ToString());
            Assert.True((await usersB.ChangePasswordAsync(fresh!, Password, NewPw)).Succeeded);
            hashAfterChange = (await ColumnAsync(UserId, "PasswordHash"))!;
        }

        var later = at.AddMinutes(5);
        Assert.True((await loginA.RecordSuccessfulLoginAsync(UserId, later, CancellationToken.None)).Succeeded);
        var refused = await usersA.UpdateAsync(stale!);
        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Errors, error => error.Code == "ConcurrencyFailure");
        Assert.Equal(hashAfterChange, await ColumnAsync(UserId, "PasswordHash"));
    }

    [Fact(DisplayName = "F-15: recording a sign-in for an account that does not exist reports a failed result (no exception, nothing written)")]
    public async Task UnknownAccount_IsReportedAsFailedResult()
    {
        using var scope = App.Services.CreateScope();
        var login = scope.ServiceProvider.GetRequiredService<ILoginIdentityService>();
        var result = await login.RecordSuccessfulLoginAsync(Guid.NewGuid(), DateTime.UtcNow, CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.Contains("UserNotFound", result.ErrorCodes ?? Array.Empty<string>());
    }
}
