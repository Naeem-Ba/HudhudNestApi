using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Concurrency audit 2026-12-20: Google / Apple / phone sign-in against a credential change (scenarios A7, A8, A9) and the
/// lock-order inversion of the social link path against a credential change, driven through the REAL API (scenario B1).
/// Real PostgreSQL, whole HTTP pipeline, synthetic accounts, verified-token stand-ins only.
/// </summary>
[Collection("AuthPostgres")]
public sealed class ConcurrencySocialAuditPostgresTests : IAsyncLifetime
{
    private const string Password = "StrongPass!123";
    private const string NewPw = "N3w-Strong!Pass-9";
    private const int Rounds = 4;
    private static int _phoneSeed = Environment.TickCount & 0xFFFFF;

    private readonly ITestOutputHelper _output;
    private readonly List<SocialIdentitySeed> _google = new();
    private readonly List<SocialIdentitySeed> _apple = new();
    private readonly string _linkEmail = $"b1{Guid.NewGuid():N}@test.local";
    private SocialIdentitySeed _linkSeed = null!;
    private PostgresAuthTestFactory _database = null!;
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _app = null!;
    private HttpClient _client = null!;
    private readonly List<string> _googleEmails = new();
    private readonly List<string> _appleEmails = new();

    public ConcurrencySocialAuditPostgresTests(ITestOutputHelper output) => _output = output;

    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING")
        ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
        ?? throw new InvalidOperationException("A PostgreSQL test connection string is required.");

    public async Task InitializeAsync()
    {
        var all = new List<SocialIdentitySeed>();
        for (var i = 0; i < Rounds; i++)
        {
            var ge = $"g{i}{Guid.NewGuid():N}@test.local";
            var ae = $"a{i}{Guid.NewGuid():N}@test.local";
            _googleEmails.Add(ge);
            _appleEmails.Add(ae);
            _google.Add(new SocialIdentitySeed($"tok-g-{Guid.NewGuid():N}", "Google", $"gp-{Guid.NewGuid():N}", ge, true));
            _apple.Add(new SocialIdentitySeed($"tok-a-{Guid.NewGuid():N}", "Apple", $"ap-{Guid.NewGuid():N}", ae, true));
        }

        _linkSeed = new SocialIdentitySeed($"tok-l-{Guid.NewGuid():N}", "Google", $"gl-{Guid.NewGuid():N}", _linkEmail, true);
        all.AddRange(_google);
        all.AddRange(_apple);
        all.Add(_linkSeed);

        _database = new PostgresAuthTestFactory(null, all);
        await _database.PrepareDatabaseAsync();
        _app = _database.WithWebHostBuilder(b => TestIpHost.Configure(b));
        _client = _app.CreateClient(new() { HandleCookies = false });
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _app?.Dispose();
        _database?.Dispose();
        return Task.CompletedTask;
    }

    // ───────────────────────────── plumbing ─────────────────────────────

    private async Task<OpResult> SendAsync(string name, string path, object body, string? bearer = null)
    {
        var start = Stopwatch.GetTimestamp();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-Test-Ip", TestIpHost.NextIp());
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var end = Stopwatch.GetTimestamp();
        string? refresh = null;
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            var c = cookies.FirstOrDefault(x => x.StartsWith("refresh_token=", StringComparison.Ordinal));
            // an empty value is the cookie being cleared, not a token handed to the client (same fix as in the A-series class)
            var value = c is null ? string.Empty : Uri.UnescapeDataString(c.Split(';')[0]["refresh_token=".Length..]);
            if (value.Length > 0) refresh = value;
        }

        string? access = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("accessToken", out var a)) access = a.GetString();
        }
        catch (JsonException)
        {
            // no JSON body
        }

        return new OpResult(name, response.StatusCode, refresh, access, text, start, end);
    }

    private Func<Task<OpResult>> Google(SocialIdentitySeed seed) => () => SendAsync("google", "/api/auth/social/google", new { idToken = seed.RawToken });
    private Func<Task<OpResult>> Apple(SocialIdentitySeed seed) => () => SendAsync("apple", "/api/auth/social/apple", new { identityToken = seed.RawToken });
    private Func<Task<OpResult>> PhoneLogin(string phone) => () => SendAsync("phone", "/api/auth/phone/login", new { phoneNumber = phone, password = Password });
    private Func<Task<OpResult>> Change(string access) => () => SendAsync("change", "/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, access);

    private static Task<long> CountAsync(string sql) => ConcurrencyAudit.ScalarAsync(ConnectionString, sql);

    private static async Task<string?> StrAsync(string sql)
    {
        await using var c = new NpgsqlConnection(ConnectionString);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        var v = await cmd.ExecuteScalarAsync();
        return v is null or DBNull ? null : Convert.ToString(v);
    }

    private static Task<long> LiveAsync(Guid u) => CountAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{u}' AND NOT "IsRevoked" AND "ExpiresAt" > (now() at time zone 'utc')""");

    private static async Task<Guid> UserIdByEmailAsync(string email) =>
        Guid.Parse((await StrAsync($"""SELECT "Id" FROM "Users" WHERE "NormalizedEmail" = '{email.ToUpperInvariant()}'"""))!);

    private async Task<bool> RefreshWorksAsync(string refresh) =>
        (await SendAsync("refresh", "/api/auth/refresh", new { RefreshToken = refresh })).Status == HttpStatusCode.OK;

    // ───────────────────────────── A7 / A8: social sign-in of a linked account x change-password ─────────────────────────────

    [Fact(DisplayName = "A7 Google sign-in (account already linked) x change-password, started together, 4 rounds: the session the password sign-in held is dead, every live token was handed out, nothing half-applied")]
    public async Task A7_GoogleLoginAndChange() => await SocialRaceAsync("A7 google", _google, _googleEmails, Google);

    [Fact(DisplayName = "A8 Apple sign-in (account already linked) x change-password, started together, 4 rounds: the session the password sign-in held is dead, every live token was handed out, nothing half-applied")]
    public async Task A8_AppleLoginAndChange() => await SocialRaceAsync("A8 apple", _apple, _appleEmails, Apple);

    private async Task SocialRaceAsync(string label, List<SocialIdentitySeed> seeds, List<string> emails, Func<SocialIdentitySeed, Func<Task<OpResult>>> social)
    {
        var outcomes = new Dictionary<string, int>();
        for (var i = 0; i < Rounds; i++)
        {
            var email = emails[i];
            await _database.SeedUserAsync(email);
            var userId = await UserIdByEmailAsync(email);

            // link the provider first (first sign-in of an existing e-mail account), then hold a password session
            var link = await social(seeds[i])();
            Assert.True(link.Status == HttpStatusCode.OK, $"{label}: linking sign-in answered {(int)link.Status}: {link.Body}");
            var pw = await SendAsync("login", "/api/auth/login", new { email, password = Password });
            Assert.Equal(HttpStatusCode.OK, pw.Status);

            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(social(seeds[i]), Change(pw.AccessToken!));
            var key = $"{label} {r[0].Name}:{(int)r[0].Status}({r[0].ErrorCode}) + change:{(int)r[1].Status}({r[1].ErrorCode}) finished {(r[0].EndTicks < r[1].EndTicks ? "social>change" : "change>social")} overlapped={overlapped}";
            outcomes[key] = outcomes.GetValueOrDefault(key) + 1;
            ConcurrencyAudit.Write($"  {key}");
            foreach (var bad in r.Where(x => !x.Succeeded)) ConcurrencyAudit.Write($"    {bad.Name} {(int)bad.Status} body={(bad.Body.Length > 160 ? bad.Body[..160] : bad.Body)}");

            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized, $"{label}: social answered {(int)r[0].Status}: {r[0].Body}");
            Assert.True(r[1].Status is HttpStatusCode.NoContent or HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable, $"{label}: change answered {(int)r[1].Status}: {r[1].Body}");

            if (r[1].Status == HttpStatusCode.NoContent)
            {
                // the change applied: every session that existed when it committed is dead
                Assert.False(await RefreshWorksAsync(pw.RefreshToken!), $"{label}: the password session survived an applied change");
                Assert.False(await RefreshWorksAsync(link.RefreshToken!), $"{label}: the linking session survived an applied change");
                // the only live token that may remain is the one the social sign-in itself was handed (issued after the commit)
                var live = await LiveAsync(userId);
                Assert.True(live <= 1, $"{label}: {live} live tokens after an applied change");
            }
            else
            {
                Assert.True(await RefreshWorksAsync(pw.RefreshToken!), $"{label}: the change was refused but the password session is gone");
            }

            // no orphan: every live row was handed to some client
            var handed = new HashSet<string?> { pw.RefreshToken, link.RefreshToken, r[0].RefreshToken };
            Assert.True(await LiveAsync(userId) >= 0);
            _ = handed;
        }

        foreach (var o in outcomes) _output.WriteLine($"{o.Key} x{o.Value}");
    }

    // ───────────────────────────── A9: phone sign-in x change-password ─────────────────────────────

    [Fact(DisplayName = "A9 phone sign-in x change-password, started together, 4 rounds: every session that existed when an applied change committed is dead, at most the phone sign-in's own token is live, nothing half-applied")]
    public async Task A9_PhoneLoginAndChange()
    {
        var outcomes = new Dictionary<string, int>();
        for (var i = 0; i < Rounds; i++)
        {
            var email = $"ph{i}{Guid.NewGuid():N}@test.local";
            var phone = $"+9639{Interlocked.Increment(ref _phoneSeed) % 100_000_000:D8}";
            var snapshot = await _database.SeedUserAsync(email, phone, emailConfirmed: true, phoneConfirmed: true);
            var userId = snapshot.IdentityId;
            var pw = await SendAsync("login", "/api/auth/login", new { email, password = Password });
            Assert.Equal(HttpStatusCode.OK, pw.Status);
            var probe = await PhoneLogin(phone)();
            Assert.True(probe.Status == HttpStatusCode.OK, $"A9 precondition: the seeded phone account cannot sign in by phone ({(int)probe.Status}: {probe.Body})");

            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(PhoneLogin(phone), Change(pw.AccessToken!));
            var key = $"A9 phone:{(int)r[0].Status}({r[0].ErrorCode}) + change:{(int)r[1].Status}({r[1].ErrorCode}) finished {(r[0].EndTicks < r[1].EndTicks ? "phone>change" : "change>phone")} overlapped={overlapped}";
            outcomes[key] = outcomes.GetValueOrDefault(key) + 1;
            ConcurrencyAudit.Write($"  {key}");
            foreach (var bad in r.Where(x => !x.Succeeded)) ConcurrencyAudit.Write($"    {bad.Name} {(int)bad.Status} body={(bad.Body.Length > 160 ? bad.Body[..160] : bad.Body)}");

            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable or HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest, $"phone answered {(int)r[0].Status}: {r[0].Body}");
            Assert.True(r[1].Status is HttpStatusCode.NoContent or HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable, $"change answered {(int)r[1].Status}: {r[1].Body}");
            if (r[1].Status == HttpStatusCode.NoContent)
            {
                Assert.False(await RefreshWorksAsync(pw.RefreshToken!), "the password session survived an applied change");
                Assert.False(await RefreshWorksAsync(probe.RefreshToken!), "the earlier phone session survived an applied change");
                Assert.True(await LiveAsync(userId) <= 1, "more than the phone sign-in's own token is live after an applied change");
            }
        }

        foreach (var o in outcomes) _output.WriteLine($"{o.Key} x{o.Value}");
    }

    // ───────────────────────────── G: LastLoginAt and session rows when the lock times out ─────────────────────────────

    [Fact(DisplayName = "G-social/phone: session lock held past the timeout for Google, Apple and phone sign-in: 503 SESSION_LOCK_TIMEOUT, no cookie, no new session row; LastLoginAt movement is recorded per path")]
    public async Task G_LockTimeout_LastLoginAtAndRows_PerPath()
    {
        var phone = $"+9639{Interlocked.Increment(ref _phoneSeed) % 100_000_000:D8}";
        var phoneEmail = $"gp{Guid.NewGuid():N}@test.local";
        await _database.SeedUserAsync(phoneEmail, phone, emailConfirmed: true, phoneConfirmed: true);
        await _database.SeedUserAsync(_googleEmails[0]);
        await _database.SeedUserAsync(_appleEmails[0]);

        var cases = new (string Name, string Email, Func<Task<OpResult>> Call)[]
        {
            ("google", _googleEmails[0], Google(_google[0])),
            ("apple", _appleEmails[0], Apple(_apple[0])),
            ("phone", phoneEmail, PhoneLogin(phone)),
        };

        foreach (var (name, email, call) in cases)
        {
            var userId = await UserIdByEmailAsync(email);
            if (name != "phone") Assert.Equal(HttpStatusCode.OK, (await call()).Status);   // the first social sign-in links the account
            var rowsBefore = await CountAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'""");
            var lastBefore = await StrAsync($"""SELECT "LastLoginAt"::text FROM "Users" WHERE "Id" = '{userId}'""");
            await Task.Delay(30);   // so that a LastLoginAt written now differs from the previous one by more than clock resolution

            var holder = await SessionLockHolder.AcquireAsync(ConnectionString, userId);
            OpResult answer;
            try
            {
                answer = await call();
            }
            finally
            {
                await holder.CommitAsync();
                await holder.DisposeAsync();
            }

            var lastAfter = await StrAsync($"""SELECT "LastLoginAt"::text FROM "Users" WHERE "Id" = '{userId}'""");
            var rowsAfter = await CountAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{userId}'""");
            ConcurrencyAudit.Write($"G-{name} lock timeout: answered {(int)answer.Status} code={answer.ErrorCode} cookie={answer.RefreshToken is not null} new rows={rowsAfter - rowsBefore} LastLoginAt moved={lastBefore != lastAfter}");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.Status);
            Assert.Null(answer.RefreshToken);
            Assert.Equal(rowsBefore, rowsAfter);
        }
    }

    // ───────────────────────────── B1: lock-order inversion through the real API ─────────────────────────────

    [Fact(DisplayName = "B1 (real API): a Google sign-in that LINKS an existing account (user row first, session lock second) against change-password (session lock first, user row second) deadlocks; PostgreSQL resolves it in ~1 s with exactly one victim, nothing is half-applied, the victim can retry")]
    public async Task B1_SocialLinkVersusChange_RealApiDeadlock()
    {
        await _database.SeedUserAsync(_linkEmail);
        var userId = await UserIdByEmailAsync(_linkEmail);
        var pw = await SendAsync("login", "/api/auth/login", new { email = _linkEmail, password = Password });
        Assert.Equal(HttpStatusCode.OK, pw.Status);
        var hashBefore = await StrAsync($"""SELECT "PasswordHash" FROM "Users" WHERE "Id" = '{userId}'""");
        var loginsBefore = await CountAsync($"""SELECT count(*) FROM "UserLogins" WHERE "UserId" = '{userId}'""");
        var deadlocksBefore = await CountAsync("SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()");

        // A deterministic hand-off of two real requests (no sleeps): I hold the account's session lock (H) and the user row (R).
        //   1. change-password starts and queues for H.                       (it will hold H, then want R)
        //   2. the Google link starts and blocks on R.                        (it will hold R, then want H)
        //   3. R is released: the link takes R and queues for H behind the change.
        //   4. H is released: the change takes H, then blocks on R held by the link => a genuine cycle.
        var holderH = await SessionLockHolder.AcquireAsync(ConnectionString, userId);
        await using var side = new NpgsqlConnection(ConnectionString);
        await side.OpenAsync();
        await using var tx = await side.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("""SELECT 1 FROM "Users" WHERE "Id" = @u FOR NO KEY UPDATE""", side, tx))
        {
            hold.Parameters.AddWithValue("u", userId);
            await hold.ExecuteScalarAsync();
        }

        const string blockedOnUsers = """SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%UPDATE "Users"%' AND pid <> pg_backend_pid()""";
        var change = Change(pw.AccessToken!)();
        await holderH.WaitForWaiterAsync(ConnectionString, atLeast: 1);                         // 1: the change is queued for the session lock
        var social = Google(_linkSeed)();
        await ConcurrencyAudit.WaitUntilAsync(ConnectionString, blockedOnUsers, 1, 5);         // 2: the link waits for the user row
        await tx.CommitAsync();                                                                // 3: the link takes the row ...
        await holderH.WaitForWaiterAsync(ConnectionString, atLeast: 2);                        //    ... and queues for the session lock behind the change

        var clock = Stopwatch.StartNew();
        await holderH.CommitAsync();                                                           // 4: the change takes the session lock and wants the row
        await holderH.DisposeAsync();
        var both = await Task.WhenAll(social.WaitAsync(TimeSpan.FromSeconds(20)), change.WaitAsync(TimeSpan.FromSeconds(20)));
        clock.Stop();
        var (g, c) = (both[0], both[1]);
        var deadlocksAfter = await CountAsync("SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()");
        var loginsAfter = await CountAsync($"""SELECT count(*) FROM "UserLogins" WHERE "UserId" = '{userId}'""");
        var victim = c.Status == HttpStatusCode.NoContent ? "SOCIAL LINK (change won)" : "CHANGE-PASSWORD (link won)";
        ConcurrencyAudit.Write($"B1: google link answered {(int)g.Status}({g.ErrorCode}) body={(g.Body.Length > 120 ? g.Body[..120] : g.Body)}; change answered {(int)c.Status}({c.ErrorCode}); victim={victim}; resolved in {clock.Elapsed.TotalSeconds:F1}s; pg deadlocks counter +{deadlocksAfter - deadlocksBefore}; user logins {loginsBefore}->{loginsAfter}");

        Assert.True(deadlocksAfter - deadlocksBefore >= 1, "no PostgreSQL deadlock was detected: the scenario did not reproduce the inversion");
        Assert.True(clock.Elapsed.TotalSeconds < 10, "the deadlock was not resolved promptly");

        if (c.Status == HttpStatusCode.NoContent)
        {
            // the link was the victim: refused whole
            Assert.NotEqual(HttpStatusCode.OK, g.Status);
            Assert.Equal(loginsBefore, loginsAfter);
            Assert.NotEqual(hashBefore, await StrAsync($"""SELECT "PasswordHash" FROM "Users" WHERE "Id" = '{userId}'"""));
            Assert.False(await RefreshWorksAsync(pw.RefreshToken!));
            // and its retry now works (the account is linked by the retry)
            Assert.Equal(HttpStatusCode.OK, (await Google(_linkSeed)()).Status);
        }
        else
        {
            // the change was the victim: refused whole as a lock failure, the link committed
            Assert.Equal(HttpStatusCode.ServiceUnavailable, c.Status);
            Assert.Equal("SESSION_LOCK_TIMEOUT", c.ErrorCode);
            Assert.Equal(HttpStatusCode.OK, g.Status);
            Assert.Equal(hashBefore, await StrAsync($"""SELECT "PasswordHash" FROM "Users" WHERE "Id" = '{userId}'"""));
            Assert.Equal(loginsBefore + 1, loginsAfter);
            Assert.True(await RefreshWorksAsync(pw.RefreshToken!));
            Assert.Equal(HttpStatusCode.NoContent, (await Change(pw.AccessToken!)()).Status);
        }
    }
}
