using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.TestInfrastructure;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// F-1 for the two PHONE credential changes that end every session: the confirmed password reset and the phone number
/// change. Same rule as the e-mail password change (CredentialChangeSessionAtomicityPostgresTests): the account's session
/// lock is taken before the first write and the credential is written together with the end of every refresh token; if the
/// lock is not available in time the whole change is rolled back (503 SESSION_LOCK_TIMEOUT), the reset token or the one-time
/// code can be used again, and the person's sessions are exactly as they were. Real PostgreSQL, lock held on its own connection.
/// </summary>
[Collection("AuthPostgres")]
public sealed class PhoneCredentialChangeAtomicityPostgresTests : IClassFixture<PhoneLoginAuditFactory>, IAsyncLifetime
{
    private const string Password = "SecurePass9!";
    private static int _seed = Environment.TickCount & 0xFFFFFF;
    private readonly PhoneLoginAuditFactory _factory;

    public PhoneCredentialChangeAtomicityPostgresTests(PhoneLoginAuditFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING")
        ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
        ?? throw new InvalidOperationException("A PostgreSQL test connection string is required.");

    private static string NewPhone() => $"+9639{Interlocked.Increment(ref _seed) % 100_000_000:D8}";
    private static string NewIp() => $"10.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}";

    private sealed record Reply(HttpStatusCode Status, JsonElement Json, string? RefreshCookie)
    {
        public string? Str(string name)
        {
            if (Json.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in Json.EnumerateObject())
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString();
            return null;
        }
    }

    private async Task<Reply> Post(string path, object body, string? bearer = null)
    {
        using var client = _factory.CreateClient(new() { HandleCookies = false });
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Test-Ip", NewIp());
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        string? refresh = null;
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            var cookie = cookies.FirstOrDefault(c => c.StartsWith("refresh_token=", StringComparison.Ordinal));
            if (cookie is not null) refresh = Uri.UnescapeDataString(cookie.Split(';')[0]["refresh_token=".Length..]);
        }

        return new Reply(response.StatusCode, string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone(), refresh);
    }

    private sealed record Account(string Phone, Guid UserId, string Access, string Refresh);

    private async Task<Account> RegisterAsync()
    {
        var phone = NewPhone();
        var send = await Post("/api/auth/phone/registration/send-otp", new { phoneNumber = phone });
        Assert.Equal(HttpStatusCode.OK, send.Status);
        var register = await Post("/api/auth/phone/registration/verify", new
        {
            challengeId = Guid.Parse(send.Str("challengeId")!),
            code = _factory.Sms.LastCodeFor(phone),
            password = Password,
            firstName = "Atomic",
            lastName = "Phone"
        });
        Assert.Equal(HttpStatusCode.OK, register.Status);
        var userId = await UserIdAsync(phone);
        Assert.False(string.IsNullOrEmpty(register.RefreshCookie), "the registration should have signed the person in");
        return new Account(phone, userId, register.Str("accessToken")!, register.RefreshCookie!);
    }

    private async Task<Guid> UserIdAsync(string phone)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hash = TestPhoneLookup.Hash(scope.ServiceProvider, phone);
        return await db.Users.IgnoreQueryFilters().Where(u => u.PhoneNumberLookupHash == hash).Select(u => u.Id).SingleAsync();
    }

    private async Task<(string PasswordHash, string? PhoneNumber)> UserStateAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT "PasswordHash", "PhoneNumber" FROM "Users" WHERE "Id" = @u""", connection);
        command.Parameters.AddWithValue("u", userId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private async Task<HttpStatusCode> RefreshStatusAsync(string refresh) =>
        (await Post("/api/auth/refresh", new { RefreshToken = refresh })).Status;

    [Fact(DisplayName = "P1: phone password reset, lock held past the timeout: 503, password unchanged, the confirmation token still works, the old session is untouched; then the reset ends it")]
    public async Task P1_PhoneReset_LockTimeout_ChangesNothing_AndCanBeRetried()
    {
        var account = await RegisterAsync();
        var send = await Post("/api/auth/phone/password-reset/send-otp", new { phoneNumber = account.Phone });
        var verify = await Post("/api/auth/phone/password-reset/verify",
            new { challengeId = Guid.Parse(send.Str("challengeId")!), code = _factory.Sms.LastCodeFor(account.Phone) });
        var token = verify.Str("confirmationToken")!;
        var before = await UserStateAsync(account.UserId);

        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, account.UserId);
        var timedOut = await Post("/api/auth/phone/password-reset/confirm",
            new { phoneNumber = account.Phone, confirmationToken = token, newPassword = "BrandNewPass9!" });
        await holder.CommitAsync(); // release the lock (this transaction wrote nothing)
        await holder.DisposeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.Status);
        Assert.Equal(before, await UserStateAsync(account.UserId));
        Assert.Equal(HttpStatusCode.OK, await RefreshStatusAsync(account.Refresh)); // the old session is the person's own, untouched

        var retry = await Post("/api/auth/phone/password-reset/confirm",
            new { phoneNumber = account.Phone, confirmationToken = token, newPassword = "BrandNewPass9!" });
        Assert.Equal(HttpStatusCode.OK, retry.Status); // the token was not burnt by the refused attempt
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(account.Refresh));
        Assert.NotEqual(before.PasswordHash, (await UserStateAsync(account.UserId)).PasswordHash);
    }

    [Fact(DisplayName = "P2: phone number change, lock held past the timeout: 503, number and sessions unchanged, the one-time code can be used again; then the change ends every session")]
    public async Task P2_PhoneChange_LockTimeout_ChangesNothing_AndCanBeRetried()
    {
        var account = await RegisterAsync();
        var target = NewPhone();
        var send = await Post("/api/auth/phone/change/send-otp", new { phoneNumber = target }, account.Access);
        Assert.Equal(HttpStatusCode.OK, send.Status);
        var challengeId = Guid.Parse(send.Str("challengeId")!);
        var code = _factory.Sms.LastCodeFor(target)!;
        var before = await UserStateAsync(account.UserId);

        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, account.UserId);
        var timedOut = await Post("/api/auth/phone/change/verify", new { challengeId, code, currentPassword = Password }, account.Access);
        await holder.CommitAsync();
        await holder.DisposeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.Status);
        Assert.Equal(before, await UserStateAsync(account.UserId));
        Assert.Equal(HttpStatusCode.OK, await RefreshStatusAsync(account.Refresh));

        var retry = await Post("/api/auth/phone/change/verify", new { challengeId, code, currentPassword = Password }, account.Access);
        Assert.Equal(HttpStatusCode.OK, retry.Status); // the code was given back by the refused attempt
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(account.Refresh));
        Assert.NotEqual(before.PhoneNumber, (await UserStateAsync(account.UserId)).PhoneNumber);
    }

    private static async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact(DisplayName = "P5 (F-2/F-3): phone password sign-in, lock held past the timeout: 503 SESSION_LOCK_TIMEOUT, no cookie, no session row, NO 'PhoneLoginSucceeded' audit row; the retry after the release succeeds and is audited")]
    public async Task P5_PhoneLogin_LockTimeout_LeavesNoSession_AndNoSuccessAudit()
    {
        var account = await RegisterAsync();
        var rowsBefore = await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{account.UserId}'""");
        var auditBefore = await ScalarAsync($"""SELECT count(*) FROM "AuditLogs" WHERE "UserId" = '{account.UserId}' AND "Action" = 'PhoneLoginSucceeded'""");

        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, account.UserId);
        var timedOut = await Post("/api/auth/phone/login", new { phoneNumber = account.Phone, password = Password });
        await holder.CommitAsync();
        await holder.DisposeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.Status);
        Assert.Equal("SESSION_LOCK_TIMEOUT", timedOut.Str("code") ?? timedOut.Str("errorCode"));
        Assert.True(string.IsNullOrEmpty(timedOut.RefreshCookie), "a refused sign-in must not set the refresh cookie");
        Assert.Equal(rowsBefore, await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{account.UserId}'"""));
        Assert.Equal(auditBefore, await ScalarAsync($"""SELECT count(*) FROM "AuditLogs" WHERE "UserId" = '{account.UserId}' AND "Action" = 'PhoneLoginSucceeded'"""));

        var retry = await Post("/api/auth/phone/login", new { phoneNumber = account.Phone, password = Password });
        Assert.Equal(HttpStatusCode.OK, retry.Status);
        Assert.False(string.IsNullOrEmpty(retry.RefreshCookie));
        Assert.Equal(auditBefore + 1, await ScalarAsync($"""SELECT count(*) FROM "AuditLogs" WHERE "UserId" = '{account.UserId}' AND "Action" = 'PhoneLoginSucceeded'"""));
    }

    private static async Task<IDisposable> HoldRowLockOnTokensAsync(Guid userId)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand("""SELECT 1 FROM "RefreshTokens" WHERE "UserId" = @u FOR UPDATE""", connection, transaction))
        {
            command.Parameters.AddWithValue("u", userId);
            await command.ExecuteNonQueryAsync();
        }

        return new RowLock(connection, transaction);
    }

    private sealed class RowLock(NpgsqlConnection connection, NpgsqlTransaction transaction) : IDisposable
    {
        public void Dispose()
        {
            transaction.Rollback();
            transaction.Dispose();
            connection.Dispose();
        }
    }

    [Fact(DisplayName = "P3: phone password reset, a row lock makes the step that ends the sessions time out: 503 and the new password is rolled back with it")]
    public async Task P3_PhoneReset_TimeoutWhileEndingTheSessions_RollsTheWholeResetBack()
    {
        var account = await RegisterAsync();
        var send = await Post("/api/auth/phone/password-reset/send-otp", new { phoneNumber = account.Phone });
        var verify = await Post("/api/auth/phone/password-reset/verify",
            new { challengeId = Guid.Parse(send.Str("challengeId")!), code = _factory.Sms.LastCodeFor(account.Phone) });
        var token = verify.Str("confirmationToken")!;
        var before = await UserStateAsync(account.UserId);

        using (await HoldRowLockOnTokensAsync(account.UserId))
        {
            var timedOut = await Post("/api/auth/phone/password-reset/confirm",
                new { phoneNumber = account.Phone, confirmationToken = token, newPassword = "BrandNewPass9!" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.Status);
        }

        Assert.Equal(before, await UserStateAsync(account.UserId)); // not half done: the hash is still the old one
        Assert.Equal(HttpStatusCode.OK, await RefreshStatusAsync(account.Refresh));
    }

    [Fact(DisplayName = "P4: phone number change, a row lock makes the step that ends the sessions time out: 503, the number change is rolled back with it, the code is given back")]
    public async Task P4_PhoneChange_TimeoutWhileEndingTheSessions_RollsTheWholeChangeBack()
    {
        var account = await RegisterAsync();
        var target = NewPhone();
        var send = await Post("/api/auth/phone/change/send-otp", new { phoneNumber = target }, account.Access);
        var challengeId = Guid.Parse(send.Str("challengeId")!);
        var code = _factory.Sms.LastCodeFor(target)!;
        var before = await UserStateAsync(account.UserId);

        using (await HoldRowLockOnTokensAsync(account.UserId))
        {
            var timedOut = await Post("/api/auth/phone/change/verify", new { challengeId, code, currentPassword = Password }, account.Access);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.Status);
        }

        Assert.Equal(before, await UserStateAsync(account.UserId)); // the old number is still the number
        Assert.Equal(HttpStatusCode.OK, await RefreshStatusAsync(account.Refresh));
        var retry = await Post("/api/auth/phone/change/verify", new { challengeId, code, currentPassword = Password }, account.Access);
        Assert.Equal(HttpStatusCode.OK, retry.Status);
    }
}
