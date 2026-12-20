using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// F-2: a Google (and, by the same code path, Apple) sign-in that cannot take the account's session lock in time answers
/// 503 SESSION_LOCK_TIMEOUT (through the exception middleware) instead of a generic 500, and leaves no session row and no
/// cookie behind. The explicit retry after the lock is released succeeds. Real PostgreSQL, lock held on its own connection.
/// </summary>
[Collection("AuthPostgres")]
public sealed class SocialLoginSessionLockTimeoutPostgresTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING")
        ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
        ?? throw new InvalidOperationException("A PostgreSQL test connection string is required.");

    private static async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    [Fact(DisplayName = "F-2: Google sign-in, lock held past the timeout: 503 SESSION_LOCK_TIMEOUT, no Set-Cookie, no session row; the retry succeeds")]
    public async Task Google_LockTimeout_Answers503_AndLeavesNoSession()
    {
        var email = $"social-lock-{Guid.NewGuid():N}@example.test";
        var seed = new SocialIdentitySeed($"token-lock-{Guid.NewGuid():N}", "Google", $"provider-{Guid.NewGuid():N}", email, true);
        await using var factory = new PostgresAuthTestFactory(null, new[] { seed });
        await factory.PrepareDatabaseAsync();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        // The first sign-in creates the account (and a session), so the lock has an owner to be taken for.
        using (var first = await client.PostAsJsonAsync("/api/auth/social/google", new { idToken = seed.RawToken }))
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var userId = await ScalarGuidAsync($"""SELECT "Id" FROM "Users" WHERE "NormalizedEmail" = '{email.ToUpperInvariant()}'""");
        var rowsBefore = await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'""");

        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, userId);
        using var timedOut = await client.PostAsJsonAsync("/api/auth/social/google", new { idToken = seed.RawToken });
        await holder.CommitAsync();
        await holder.DisposeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        var body = JsonDocument.Parse(await timedOut.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("SESSION_LOCK_TIMEOUT", body.GetProperty("code").GetString());
        Assert.False(timedOut.Headers.Contains("Set-Cookie"), "a refused sign-in must not set any cookie");
        Assert.Equal(rowsBefore, await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'"""));

        using var retry = await client.PostAsJsonAsync("/api/auth/social/google", new { idToken = seed.RawToken });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(rowsBefore + 1, await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'"""));
    }

    [Fact(DisplayName = "F-2 (Apple endpoint, its own action): lock held past the timeout: 503 SESSION_LOCK_TIMEOUT, no Set-Cookie, no session row; the retry succeeds")]
    public async Task Apple_LockTimeout_Answers503_AndLeavesNoSession()
    {
        var email = $"apple-lock-{Guid.NewGuid():N}@example.test";
        var seed = new SocialIdentitySeed($"token-apple-{Guid.NewGuid():N}", "Apple", $"apple-{Guid.NewGuid():N}", email, true);
        await using var factory = new PostgresAuthTestFactory(null, new[] { seed });
        await factory.PrepareDatabaseAsync();
        using var client = factory.CreateClient(new() { HandleCookies = false });

        using (var first = await client.PostAsJsonAsync("/api/auth/social/apple", new { identityToken = seed.RawToken }))
            Assert.True(first.StatusCode == HttpStatusCode.OK, $"first Apple sign-in answered {(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()}");
        var userId = await ScalarGuidAsync($"""SELECT "Id" FROM "Users" WHERE "NormalizedEmail" = '{email.ToUpperInvariant()}'""");
        var rowsBefore = await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'""");

        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, userId);
        using var timedOut = await client.PostAsJsonAsync("/api/auth/social/apple", new { identityToken = seed.RawToken });
        await holder.CommitAsync();
        await holder.DisposeAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        var body = JsonDocument.Parse(await timedOut.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("SESSION_LOCK_TIMEOUT", body.GetProperty("code").GetString());
        Assert.False(timedOut.Headers.Contains("Set-Cookie"), "a refused sign-in must not set any cookie");
        Assert.Equal(rowsBefore, await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'"""));

        using var retry = await client.PostAsJsonAsync("/api/auth/social/apple", new { identityToken = seed.RawToken });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(rowsBefore + 1, await ScalarAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'"""));
    }

    private static async Task<Guid> ScalarGuidAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }
}
