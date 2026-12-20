using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using HudhudNestApi.Infrastructure.Persistence;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Shared plumbing of the refresh-token family tests on a real PostgreSQL: a seeded throw-away account, the auth
/// endpoints over HTTP (cookies handled by hand), and direct reads of the RefreshTokens table.
/// Everything is synthetic: no real token, no network.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Auth")]
public abstract class SessionFamilyPostgresTestBase : IAsyncLifetime
{
    protected const string Password = "StrongPass!123"; // SeedUserAsync's fixed throw-away password

    private readonly PostgresAuthTestFactory _database;
    private WebApplicationFactory<Program>? _app;

    private protected SessionFamilyPostgresTestBase(AuthFaultPlan? faults = null)
    {
        _database = new PostgresAuthTestFactory(faults);
    }

    private protected PostgresAuthTestFactory Database => _database;
    private HttpClient? _client;

    protected string Email { get; private set; } = null!;
    protected Guid UserId { get; private set; }

    /// <summary>Extra configuration for the app under test (the product defaults otherwise).</summary>
    protected virtual Dictionary<string, string?> Settings => new();

    /// <summary>Hook for a derived test class to adjust the test host (default: nothing).</summary>
    protected virtual void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
    }

    protected HttpClient Client => _client!;
    protected WebApplicationFactory<Program> App => _app!;

    public async Task InitializeAsync()
    {
        await _database.PrepareDatabaseAsync();
        _app = _database.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(Settings));
            ConfigureHost(b);
        });
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        Email = $"sf{Guid.NewGuid():N}@test.local";
        UserId = (await _database.SeedUserAsync(Email)).IdentityId;
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _app?.Dispose();
        _database.Dispose();
        return Task.CompletedTask;
    }

    // ───────────────────────────── HTTP ─────────────────────────────

    protected sealed record Session(string Access, string Refresh);

    protected static string RefreshCookie(HttpResponseMessage response) =>
        Uri.UnescapeDataString(response.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("refresh_token=", StringComparison.Ordinal))
            .Split(';')[0]["refresh_token=".Length..]);

    protected static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    protected async Task<Session> LoginAsync()
    {
        using var login = await Client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return new Session((await Json(login)).GetProperty("accessToken").GetString()!, RefreshCookie(login));
    }

    protected sealed record RefreshOutcome(HttpStatusCode Status, Session? Session, string? Code);

    protected async Task<RefreshOutcome> RefreshAsync(string refresh)
    {
        using var response = await Client.PostAsJsonAsync("/api/auth/refresh", new { RefreshToken = refresh });
        if (response.StatusCode != HttpStatusCode.OK)
        {
            string? code = null;
            try
            {
                var body = await Json(response);
                code = body.TryGetProperty("errorCode", out var c) ? c.GetString() : null;
            }
            catch (JsonException)
            {
                // An error answer without a JSON body (a plain 500) has no code.
            }

            return new RefreshOutcome(response.StatusCode, null, code);
        }

        return new RefreshOutcome(response.StatusCode, new Session((await Json(response)).GetProperty("accessToken").GetString()!, RefreshCookie(response)), null);
    }

    protected async Task<HttpResponseMessage> LogoutAsync(string refresh, string? bearer, object? extra = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(extra ?? new { RefreshToken = refresh })
        };
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await Client.SendAsync(request);
    }

    // ───────────────────────────── table reads ─────────────────────────────

    protected static string HashOf(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    protected sealed record TokenRow(Guid Id, string Hash, bool IsRevoked, DateTime ExpiresAt, DateTime? RevokedAt, string? ReplacedBy, Guid? FamilyId);

    protected async Task<List<TokenRow>> RowsAsync()
    {
        await using var scope = _app!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.RefreshTokens.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.UserId == UserId)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new TokenRow(t.Id, t.TokenHash, t.IsRevoked, t.ExpiresAt, t.RevokedAt, t.ReplacedByTokenHash, t.FamilyId))
            .ToListAsync();
    }

    protected async Task<TokenRow> RowOfAsync(string token) =>
        (await RowsAsync()).Single(r => r.Hash == HashOf(token));

    protected async Task<bool> IsLiveAsync(string token)
    {
        var row = (await RowsAsync()).SingleOrDefault(r => r.Hash == HashOf(token));
        return row is { IsRevoked: false } && row.ExpiresAt > DateTime.UtcNow;
    }

    protected async Task<int> LiveCountAsync() =>
        (await RowsAsync()).Count(r => !r.IsRevoked && r.ExpiresAt > DateTime.UtcNow);

    // ───────────────────────────── raw SQL on a separate connection ─────────────────────────────

    protected static string ConnectionString =>
        Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING")
        ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
        ?? throw new InvalidOperationException("A PostgreSQL test connection string is required.");

    /// <summary>Makes a token look legacy (issued before the FamilyId column existed).</summary>
    protected async Task MakeLegacyAsync(params string[] tokens)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        foreach (var token in tokens)
        {
            await using var command = new NpgsqlCommand("""UPDATE "RefreshTokens" SET "FamilyId" = NULL WHERE "TokenHash" = @h""", connection);
            command.Parameters.AddWithValue("h", HashOf(token));
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Moves the moment a token was ended into the past, so "outside the grace window" needs no waiting.</summary>
    protected async Task AgeRevocationAsync(string token, TimeSpan by)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""UPDATE "RefreshTokens" SET "RevokedAt" = "RevokedAt" - make_interval(secs => @s) WHERE "TokenHash" = @h""", connection);
        command.Parameters.AddWithValue("h", HashOf(token));
        command.Parameters.AddWithValue("s", by.TotalSeconds);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// Plays "the other session operation that got the account's session lock first" on its own connection and transaction,
/// so a test decides the order of two competing operations instead of hoping a race lands the right way. The lock key is
/// the one RefreshTokenRepository uses; <see cref="WaitForWaiterAsync"/> reads pg_locks, so the test continues exactly
/// when the real operation is blocked behind this transaction (a condition, not a delay).
/// </summary>
internal sealed class SessionLockHolder : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private NpgsqlTransaction? _transaction;
    private readonly Guid _userId;

    private SessionLockHolder(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId)
    {
        _connection = connection;
        _transaction = transaction;
        _userId = userId;
    }

    private static string Key(Guid userId) => "refresh-sessions:" + userId.ToString("N");

    public static async Task<SessionLockHolder> AcquireAsync(string connectionString, Guid userId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@k, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("k", Key(userId));
            await command.ExecuteNonQueryAsync();
        }

        return new SessionLockHolder(connection, transaction, userId);
    }

    /// <summary>Returns when some other session is waiting for this account's lock (or fails after the timeout).</summary>
    public async Task WaitForWaiterAsync(string connectionString, TimeSpan? timeout = null, int atLeast = 1)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        await using var probe = new NpgsqlConnection(connectionString);
        await probe.OpenAsync();
        while (DateTime.UtcNow < deadline)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*) FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted
                  AND ((classid::bigint << 32) | objid::bigint) = hashtextextended(@k, 0)
                """, probe);
            command.Parameters.AddWithValue("k", Key(_userId));
            if ((long)(await command.ExecuteScalarAsync())! >= atLeast) return;
            await Task.Yield();
        }

        throw new TimeoutException($"Fewer than {atLeast} operation(s) reached the account's session lock.");
    }

    /// <summary>What a refresh that held the lock first would have committed: T1 rotated into T2, same family.</summary>
    public async Task SimulateRefreshAsync(string oldToken, string newToken)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE "RefreshTokens" SET "IsRevoked" = true, "RevokedAt" = (now() at time zone 'utc'), "ReplacedByTokenHash" = @h2
            WHERE "TokenHash" = @h1 AND NOT "IsRevoked";
            INSERT INTO "RefreshTokens" ("Id","TokenHash","CreatedAt","ExpiresAt","IsRevoked","UserId","FamilyId")
            VALUES (gen_random_uuid(), @h2, (now() at time zone 'utc'), (now() at time zone 'utc') + interval '30 days', false, @u,
                    (SELECT COALESCE("FamilyId","Id") FROM "RefreshTokens" WHERE "TokenHash" = @h1));
            """, _connection, _transaction);
        command.Parameters.AddWithValue("h1", Hash(oldToken));
        command.Parameters.AddWithValue("h2", Hash(newToken));
        command.Parameters.AddWithValue("u", _userId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>What a mass revocation (password change/reset, account deletion, phone sign-in, theft answer) commits.</summary>
    public async Task SimulateRevokeAllAsync(string? marker = null)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE "RefreshTokens" SET "IsRevoked" = true, "RevokedAt" = (now() at time zone 'utc'), "ReplacedByTokenHash" = @m
            WHERE "UserId" = @u AND NOT "IsRevoked"
            """, _connection, _transaction);
        command.Parameters.AddWithValue("u", _userId);
        command.Parameters.AddWithValue("m", (object?)marker ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task CommitAsync()
    {
        await _transaction!.CommitAsync();
        await _transaction.DisposeAsync();
        _transaction = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.RollbackAsync();
            await _transaction.DisposeAsync();
        }

        await _connection.DisposeAsync();
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
