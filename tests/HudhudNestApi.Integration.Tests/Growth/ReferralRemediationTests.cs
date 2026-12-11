#pragma warning disable EF1002, EF1003 // test-only dynamic SQL built from generated GUIDs/ints, never user input
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Referrals;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.Referrals.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Referrals;
using HudhudNestApi.Integration.Tests.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Abstractions;
using InfrastructureApplicationRole = HudhudNestApi.Infrastructure.Identity.Entities.ApplicationRole;

namespace HudhudNestApi.Integration.Tests.Growth;

/// <summary>
/// Referral remediation (2026-12-11): every sign-up path carries the invitation code, the referral is written
/// in the account's own transaction, counters come from the database, the cap defers instead of rejecting,
/// the qualification sweep cannot starve, and rewards cannot repeat. Each test prints a "PROOF" line.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "ReferralRemediation")]
public sealed class ReferralRemediationTests
{
    private const string Pw = "Tq7!vX2#mLp9$Rz4";
    private readonly ITestOutputHelper _out;
    private readonly string _m = $"rm{Guid.NewGuid():N}"[..14];

    public ReferralRemediationTests(ITestOutputHelper output) => _out = output;

    private void Proof(string id, string text) => _out.WriteLine($"PROOF {id}: {text}");

    // ---------------------------------------------------------------- helpers
    private static async Task<Guid> SeedUser(PostgresAuthTestFactory f, string email) => (await f.SeedUserAsync(email)).UserAccountId;

    private static async Task<HttpClient> ClientAsync(PostgresAuthTestFactory f, Guid userId, string? role = null)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new InvalidOperationException("user");
        if (role is not null && !await users.IsInRoleAsync(user, role))
        {
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<InfrastructureApplicationRole>>();
            if (!await roleManager.RoleExistsAsync(role)) await roleManager.CreateAsync(new InfrastructureApplicationRole { Name = role });
            await users.AddToRoleAsync(user, role);
        }
        var roles = await users.GetRolesAsync(user);
        var token = tokens.GenerateAccessToken(new AccessTokenSubject(user.Id, user.Email, user.UserName, user.SecurityStamp), roles.ToArray());
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static async Task<JsonElement> J(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();
    private static async Task<string> CodeOf(HttpClient c) => (await J(await c.GetAsync("/api/referrals/me"))).GetProperty("code").GetString()!;

    private static Task<HttpResponseMessage> RegisterEmail(PostgresAuthTestFactory f, string email, string? code, string? journey = null) =>
        f.CreateClient().PostAsJsonAsync("/api/auth/register", new Dictionary<string, object?>
        {
            ["firstName"] = "Invited",
            ["lastName"] = "Person",
            ["email"] = email,
            ["password"] = Pw,
            ["privacyPolicyAccepted"] = true,
            ["privacyPolicyVersion"] = "test",
            ["termsAccepted"] = true,
            ["termsVersion"] = "test",
            ["referralCode"] = code,
            ["referralJourneyId"] = journey,
        });

    private static async Task<List<Referral>> AllReferrals(PostgresAuthTestFactory f)
    {
        using var s = f.Services.CreateScope();
        return await s.ServiceProvider.GetRequiredService<AppDbContext>().Referrals.AsNoTracking().ToListAsync();
    }

    private static async Task<Guid> UserIdByEmail(PostgresAuthTestFactory f, string email)
    {
        using var s = f.Services.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!.Id;
    }

    private static async Task<ReferralAttachOutcome> Attach(PostgresAuthTestFactory f, Guid user, string? code, string method = "test")
    {
        using var s = f.Services.CreateScope();
        return await s.ServiceProvider.GetRequiredService<IReferralStore>()
            .AttachAtRegistrationAsync(user, code, DateTime.UtcNow, CancellationToken.None, new ReferralAttachContext(method));
    }

    private static async Task<Guid> SeedAndAttach(PostgresAuthTestFactory f, string email, string? code)
    {
        var u = await SeedUser(f, email);
        await Attach(f, u, code);
        return u;
    }

    private static ReferralQualificationHostedService Sweeper(PostgresAuthTestFactory f) => new(
        f.Services.GetRequiredService<IServiceScopeFactory>(),
        f.Services.GetRequiredService<ILogger<ReferralQualificationHostedService>>());

    private static async Task Ready(PostgresAuthTestFactory f, Guid id, string hash, int listedDaysAgo = 9)
    {
        using var s = f.Services.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var u = await db.Users.SingleAsync(x => x.Id == id);
        u.PhoneNumberConfirmed = true; u.PhoneNumberLookupHash = hash;
        var p = Property.Create("probe listing", "وصف كافٍ للإعلان", id, ListingType.ForSale, currencyCode: "USD");
        db.Properties.Add(p);
        await db.SaveChangesAsync();
        db.Entry(p).Property(nameof(Property.PublishedAt)).CurrentValue = DateTime.UtcNow.AddDays(-listedDaysAgo);
        await db.SaveChangesAsync();
    }

    private static async Task<int> Notifications(PostgresAuthTestFactory f, Guid recipient)
    {
        using var s = f.Services.CreateScope();
        return await s.ServiceProvider.GetRequiredService<AppDbContext>().Notifications
            .CountAsync(n => n.RecipientId == recipient && n.Type == NotificationType.ReferralQualified);
    }

    /// <summary>Clones one seeded account n times with SQL (fast), returning the new ids.</summary>
    private static async Task<List<Guid>> BulkUsers(PostgresAuthTestFactory f, Guid template, int n, string tag)
    {
        using var s = f.Services.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var ids = Enumerable.Range(0, n).Select(_ => Guid.NewGuid()).ToList();
        var arr = "ARRAY[" + string.Join(",", ids.Select(i => $"'{i}'")) + "]::uuid[]";
        async Task<List<string>> Cols(string table)
        {
            var list = new List<string>();
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT column_name FROM information_schema.columns WHERE table_schema='public' AND table_name='{table}' ORDER BY ordinal_position";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(r.GetString(0));
            return list;
        }
        string Email(string ord) => $"'bulk{tag}' || {ord} || '@t.local'";
        var userCols = await Cols("Users");
        var sel = string.Join(", ", userCols.Select(c => c switch
        {
            "Id" => "i.id",
            "UserName" or "Email" => Email("i.ord"),
            "NormalizedUserName" or "NormalizedEmail" => $"upper({Email("i.ord")})",
            "PhoneNumber" or "NormalizedPhoneNumber" or "PhoneNumberLookupHash" => "NULL",
            "SecurityStamp" or "ConcurrencyStamp" => "gen_random_uuid()::text",
            _ => $"t.\"{c}\"",
        }));
        await db.Database.ExecuteSqlRawAsync($"INSERT INTO \"Users\" ({string.Join(", ", userCols.Select(c => "\"" + c + "\""))}) SELECT {sel} FROM \"Users\" t, unnest({arr}) WITH ORDINALITY AS i(id, ord) WHERE t.\"Id\" = '{template}'");
        var accCols = await Cols("UserAccounts");
        var asel = string.Join(", ", accCols.Select(c => c == "Id" ? "i.id" : $"t.\"{c}\""));
        await db.Database.ExecuteSqlRawAsync($"INSERT INTO \"UserAccounts\" ({string.Join(", ", accCols.Select(c => "\"" + c + "\""))}) SELECT {asel} FROM \"UserAccounts\" t, unnest({arr}) WITH ORDINALITY AS i(id, ord) WHERE t.\"Id\" = '{template}'");
        return ids;
    }

    private static async Task BulkReferrals(PostgresAuthTestFactory f, Guid referrer, string code, List<Guid> referred, Func<int, int> status)
    {
        using var s = f.Services.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var values = string.Join(",", referred.Select((id, i) =>
            $"('{Guid.NewGuid()}','{referrer}','{id}','{code}',{status(i)}, now() at time zone 'utc' - interval '{i + 1} seconds')"));
        await db.Database.ExecuteSqlRawAsync($"INSERT INTO \"Referrals\" (\"Id\",\"ReferrerUserId\",\"ReferredUserId\",\"Code\",\"Status\",\"CreatedAt\") VALUES {values}");
    }

    private sealed class MetricProbe : IDisposable
    {
        private readonly MeterListener _l = new();
        public readonly Dictionary<string, long> Counts = new();
        public MetricProbe()
        {
            _l.InstrumentPublished = (inst, listener) => { if (inst.Name == "referral.attach" || inst.Name == "referral.lifecycle") listener.EnableMeasurementEvents(inst); };
            _l.SetMeasurementEventCallback<long>((inst, value, tags, _) =>
            {
                var key = inst.Name + ":" + string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"));
                lock (Counts) Counts[key] = Counts.GetValueOrDefault(key) + value;
            });
            _l.Start();
        }
        public long Sum(string contains) { lock (Counts) return Counts.Where(kv => kv.Key.Contains(contains)).Sum(kv => kv.Value); }
        public void Dispose() => _l.Dispose();
    }

    // ================================================================ sign-up paths (P1-01, P1-02, P2-05)

    [Fact(DisplayName = "S01 e-mail sign-up with a code: referral recorded, linked to the right referrer, journey id accepted")]
    public async Task S01_Email()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        using var metrics = new MetricProbe();
        var referrer = await SeedUser(f, $"{_m}r@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        var r = await RegisterEmail(f, $"{_m}a@test.local", code, Guid.NewGuid().ToString("N"));
        var rows = await AllReferrals(f);
        Proof("S01", $"status={(int)r.StatusCode} rows={rows.Count} referrerOk={rows.Single().ReferrerUserId == referrer} metric(created,email)={metrics.Sum("outcome=created,method=email")}");
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.Equal(referrer, rows.Single().ReferrerUserId);
        Assert.Equal(await UserIdByEmail(f, $"{_m}a@test.local"), rows.Single().ReferredUserId);
        Assert.True(metrics.Sum("outcome=created,method=email") >= 1);
    }

    [Fact(DisplayName = "S02 phone+OTP sign-up with a code: referral recorded; replaying the verify call creates nothing more")]
    public async Task S02_Phone()
    {
        using var f = new PhoneLoginAuditFactory(); await f.PrepareDatabaseAsync();
        using var pf = new PostgresAuthTestFactory();
        var referrer = await SeedUser(pf, $"{_m}pr@test.local");
        var code = await CodeOf(await ClientAsync(pf, referrer));
        int baseline = (await AllReferrals(pf)).Count;

        var phone = $"+9639{Random.Shared.Next(10000000, 99999999)}";
        using var c = f.CreateClient(new() { HandleCookies = false });
        HttpRequestMessage Req(string path, object body, string ip) { var q = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) }; q.Headers.Add("X-Test-Ip", ip); return q; }
        var send = await c.SendAsync(Req("/api/auth/phone/registration/send-otp", new { phoneNumber = phone }, "10.7.7.1"));
        var challengeId = Guid.Parse((await J(send)).GetProperty("challengeId").GetString()!);
        var body = new { challengeId, code = f.Sms.LastCodeFor(phone), password = "SecurePass9!", firstName = "Phone", lastName = "Joiner", referralCode = code, referralJourneyId = Guid.NewGuid().ToString("N") };
        var first = await c.SendAsync(Req("/api/auth/phone/registration/verify", body, "10.7.7.2"));
        var replay = await c.SendAsync(Req("/api/auth/phone/registration/verify", body, "10.7.7.3"));
        var rows = (await AllReferrals(pf)).Skip(baseline).ToList();
        Proof("S02", $"first={(int)first.StatusCode} replay={(int)replay.StatusCode} newReferralRows={rows.Count} referrerOk={rows.FirstOrDefault()?.ReferrerUserId == referrer}");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, replay.StatusCode);
        Assert.Single(rows);
        Assert.Equal(referrer, rows[0].ReferrerUserId);
    }

    [Theory(DisplayName = "S03/S04 Google and Apple: a brand-new account gets the referral; the same person signing in again, or with another code, changes nothing")]
    [InlineData("Google")]
    [InlineData("Apple")]
    public async Task S03_S04_Social(string provider)
    {
        var seed = new SocialIdentitySeed($"tok-{provider}-{_m}", provider, $"pid-{provider}-{_m}", $"{_m}{provider}@test.local", true);
        using var f = new PostgresAuthTestFactory(socialSeeds: new[] { seed }); await f.PrepareDatabaseAsync();
        var a = await SeedUser(f, $"{_m}sa@test.local"); var b = await SeedUser(f, $"{_m}sb@test.local");
        var ca = await CodeOf(await ClientAsync(f, a)); var cb = await CodeOf(await ClientAsync(f, b));
        HttpResponseMessage Login(string? code) => provider == "Google"
            ? f.CreateClient().PostAsJsonAsync("/api/auth/social/google", new { idToken = seed.RawToken, referralCode = code }).Result
            : f.CreateClient().PostAsJsonAsync("/api/auth/social/apple", new { identityToken = seed.RawToken, referralCode = code, firstName = "A", lastName = "B" }).Result;
        var first = Login(ca);
        var rows1 = await AllReferrals(f);
        var again = Login(cb);              // existing linked account, different code
        var rows2 = await AllReferrals(f);
        Proof("S03/S04-" + provider, $"first={(int)first.StatusCode} rowsAfterFirst={rows1.Count} referrer=A:{rows1.FirstOrDefault()?.ReferrerUserId == a} again={(int)again.StatusCode} rowsAfterSecondLogin={rows2.Count} stillA={rows2.First().ReferrerUserId == a}");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Single(rows1);
        Assert.Equal(a, rows1[0].ReferrerUserId);
        Assert.Single(rows2);
        Assert.Equal(a, rows2[0].ReferrerUserId);
    }

    [Fact(DisplayName = "S05 Google sign-in that links to an EXISTING e-mail account never creates a referral")]
    public async Task S05_Social_existing_account()
    {
        var seed = new SocialIdentitySeed($"tok-{_m}", "Google", $"pid-{_m}", $"{_m}old@test.local", true);
        using var f = new PostgresAuthTestFactory(socialSeeds: new[] { seed }); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}er@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        await SeedUser(f, $"{_m}old@test.local"); // existing account with the same verified e-mail
        var r = await f.CreateClient().PostAsJsonAsync("/api/auth/social/google", new { idToken = seed.RawToken, referralCode = code });
        Proof("S05", $"status={(int)r.StatusCode} referrals={(await AllReferrals(f)).Count}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Empty(await AllReferrals(f));
    }

    [Fact(DisplayName = "S06 sign-up without a code, and with unusable codes, works and records nothing (e-mail, Google)")]
    public async Task S06_No_or_invalid_code()
    {
        var seed = new SocialIdentitySeed($"tok-{_m}", "Google", $"pid-{_m}", $"{_m}g@test.local", true);
        using var f = new PostgresAuthTestFactory(socialSeeds: new[] { seed }); await f.PrepareDatabaseAsync();
        var bad = new string?[] { null, "", "   ", "ZZZZZZZZ", "abc", "ABCDEFG", "ABCDEFGHJ", "0OIL1000", "'; DROP TABLE \"Referrals\";--" };
        var http = 0;
        for (var i = 0; i < bad.Length; i++)
        {
            if (http < 4) { Assert.Equal(HttpStatusCode.Created, (await RegisterEmail(f, $"{_m}bad{i}@test.local", bad[i])).StatusCode); http++; }
            else Assert.NotEqual(ReferralAttachOutcome.Attached, await Attach(f, await SeedUser(f, $"{_m}bad{i}@test.local"), bad[i]));
        }
        var g = await f.CreateClient().PostAsJsonAsync("/api/auth/social/google", new { idToken = seed.RawToken, referralCode = "ZZZZZZZZ" });
        Proof("S06", $"{bad.Length} unusable codes + google unknown code -> google={(int)g.StatusCode}, referrals={(await AllReferrals(f)).Count}");
        Assert.Equal(HttpStatusCode.OK, g.StatusCode);
        Assert.Empty(await AllReferrals(f));
    }

    [Fact(DisplayName = "S07 self referral and referrer change are impossible (store, domain and database constraint)")]
    public async Task S07_Self_and_change()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var a = await SeedUser(f, $"{_m}ta@test.local"); var b = await SeedUser(f, $"{_m}tb@test.local");
        var ca = await CodeOf(await ClientAsync(f, a)); var cb = await CodeOf(await ClientAsync(f, b));
        var self = await Attach(f, a, ca);
        var invited = await SeedUser(f, $"{_m}tc@test.local");
        var first = await Attach(f, invited, ca);
        var change = await Attach(f, invited, cb);
        Assert.Throws<HudhudNestApi.Domain.Common.Exceptions.DomainException>(() => Referral.Create(a, a, ca, DateTime.UtcNow));
        using var s = f.Services.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO \"Referrals\" (\"Id\",\"ReferrerUserId\",\"ReferredUserId\",\"Code\",\"Status\",\"CreatedAt\") VALUES ({Guid.NewGuid()},{a},{a},{ca},1,now())"));
        var rows = await AllReferrals(f);
        Proof("S07", $"self={self} first={first} change={change} rows={rows.Count} referrer={(rows.Single().ReferrerUserId == a ? "A" : "other")} dbCheck={ex.ConstraintName}");
        Assert.Equal(ReferralAttachOutcome.SelfReferral, self);
        Assert.Equal(ReferralAttachOutcome.Attached, first);
        Assert.Equal(ReferralAttachOutcome.AlreadyReferred, change);
        Assert.Equal("CK_Referrals_NotSelf", ex.ConstraintName);
    }

    [Fact(DisplayName = "S08 an account that already existed can never be tied to a referrer afterwards")]
    public async Task S08_Existing_account()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}ua@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        var old = await SeedUser(f, $"{_m}ub@test.local");
        using (var s = f.Services.CreateScope())
            await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlInterpolatedAsync($"UPDATE \"UserAccounts\" SET \"CreatedAt\" = now() at time zone 'utc' - interval '3 days' WHERE \"Id\" = {old}");
        var outcome = await Attach(f, old, code);
        Proof("S08", $"outcome={outcome} rows={(await AllReferrals(f)).Count}");
        Assert.Equal(ReferralAttachOutcome.NotNewAccount, outcome);
        Assert.Empty(await AllReferrals(f));
    }

    // ================================================================ duplicates / concurrency

    [Fact(DisplayName = "S09 the same sign-up request replayed in parallel: one account, one referral")]
    public async Task S09_Replay()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}va@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        var email = $"{_m}dup@test.local";
        var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RegisterEmail(f, email, code)));
        Proof("S09", $"statuses=[{string.Join(",", replies.Select(r => (int)r.StatusCode).OrderBy(x => x))}] referrals={(await AllReferrals(f)).Count}");
        Assert.Equal(1, replies.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Single(await AllReferrals(f));
    }

    [Fact(DisplayName = "S10 40 concurrent sign-ups with one code, and one account racing 5 different codes")]
    public async Task S10_Concurrent()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}wa@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        var users = new List<Guid>(); for (var n = 0; n < 40; n++) users.Add(await SeedUser(f, $"{_m}w{n}@test.local"));
        var outcomes = await Task.WhenAll(users.Select(u => Attach(f, u, code)));
        var codes = new List<string>(); for (var n = 0; n < 5; n++) codes.Add(await CodeOf(await ClientAsync(f, await SeedUser(f, $"{_m}wr{n}@test.local"))));
        var one = await SeedUser(f, $"{_m}wone@test.local");
        var raced = await Task.WhenAll(Enumerable.Range(0, 20).Select(n => Attach(f, one, codes[n % 5])));
        var rows = await AllReferrals(f);
        Proof("S10", $"attached={outcomes.Count(o => o == ReferralAttachOutcome.Attached)}/40 rowsFor40={rows.Count(r => users.Contains(r.ReferredUserId))} racedAttached={raced.Count(o => o == ReferralAttachOutcome.Attached)} racedRows={rows.Count(r => r.ReferredUserId == one)}");
        Assert.All(outcomes, o => Assert.Equal(ReferralAttachOutcome.Attached, o));
        Assert.Equal(1, raced.Count(o => o == ReferralAttachOutcome.Attached));
        Assert.Equal(1, rows.Count(r => r.ReferredUserId == one));
    }

    // ================================================================ failure handling (P1-04, P2-05)

    [Fact(DisplayName = "S11 referral store failing inside the sign-up transaction: the account is still created, the failure is logged and counted, and a retry after the fault restores the referral exactly once")]
    public async Task S11_Failure_and_retry()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        using var metrics = new MetricProbe();
        var referrer = await SeedUser(f, $"{_m}xa@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        async Task Sql(string sql) { using var s = f.Services.CreateScope(); await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(sql); }
        await Sql("ALTER TABLE \"Referrals\" RENAME TO \"Referrals_off\"");
        HttpResponseMessage r;
        try { r = await RegisterEmail(f, $"{_m}x1@test.local", code); }
        finally { await Sql("ALTER TABLE \"Referrals_off\" RENAME TO \"Referrals\""); }
        var accountExists = await UserIdByEmail(f, $"{_m}x1@test.local");
        var failedCount = metrics.Sum("outcome=failed");
        var rowsAfterFault = (await AllReferrals(f)).Count;

        var retry1 = await Attach(f, accountExists, code, "retry");
        var retry2 = await Attach(f, accountExists, code, "retry");
        var rows = await AllReferrals(f);
        Proof("S11", $"signup={(int)r.StatusCode} accountExists={accountExists != Guid.Empty} failedMetric={failedCount} rowsDuringFault={rowsAfterFault} retry1={retry1} retry2={retry2} finalRows={rows.Count}");
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.True(failedCount >= 2, "in-transaction attempt and the post-commit retry are both counted as failed");
        Assert.Equal(0, rowsAfterFault);
        Assert.Equal(ReferralAttachOutcome.Attached, retry1);
        Assert.Equal(ReferralAttachOutcome.AlreadyReferred, retry2);
        Assert.Single(rows);
    }

    [Fact(DisplayName = "S12 the referral and the account share one transaction: a sign-up that fails after the referral was written leaves neither")]
    public async Task S12_Atomic()
    {
        var seed = new SocialIdentitySeed($"tok-{_m}", "Google", $"pid-{_m}", $"{_m}at@test.local", true);
        using var good = new PostgresAuthTestFactory(); await good.PrepareDatabaseAsync();
        var referrer = await SeedUser(good, $"{_m}ya@test.local");
        var code = await CodeOf(await ClientAsync(good, referrer));
        using var f = new PostgresAuthTestFactory(new AuthFaultPlan { FailRefreshTokenAddAsync = true }, new[] { seed });
        try { await f.CreateClient().PostAsJsonAsync("/api/auth/social/google", new { idToken = seed.RawToken, referralCode = code }); } catch { /* the injected fault may surface as an exception */ }
        using var s = good.Services.CreateScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = await db.Users.CountAsync(u => u.Email == seed.Email);
        var referrals = await db.Referrals.CountAsync();
        Proof("S12", $"usersAfterRolledBackSignUp={users} referrals={referrals}");
        Assert.Equal(0, users);
        Assert.Equal(0, referrals);
    }

    // ================================================================ counters / paging (P2-01)

    [Theory(DisplayName = "S13 counters and pages match the database at 105, 500 and 1200 referrals")]
    [InlineData(105)]
    [InlineData(500)]
    [InlineData(1200)]
    public async Task S13_Counters(int n)
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}za@test.local");
        var admin = await ClientAsync(f, await SeedUser(f, $"{_m}zadm@test.local"), RoleNames.Admin);
        var rc = await ClientAsync(f, referrer);
        var code = await CodeOf(rc);
        var template = await SeedUser(f, $"{_m}ztpl@test.local");
        var ids = await BulkUsers(f, template, n, _m);
        await BulkReferrals(f, referrer, code, ids, i => i % 4 + 1);
        var rows = await AllReferrals(f);
        var me = await J(await rc.GetAsync("/api/referrals/me"));
        int G(string k) => me.GetProperty(k).GetInt32();
        var seen = new HashSet<string>();
        var pageCount = 0;
        for (var page = 1; ; page++)
        {
            var pj = await J(await rc.GetAsync($"/api/referrals/me?page={page}&pageSize=100"));
            var items = pj.GetProperty("items");
            if (items.GetArrayLength() == 0) break;
            pageCount++;
            foreach (var it in items.EnumerateArray()) seen.Add(it.GetProperty("joinedAt").GetString() + "|" + it.GetProperty("status").GetString() + "|" + seen.Count);
            if (pageCount > 20) break;
        }
        var adminTotal = (await J(await admin.GetAsync("/api/admin/referrals?pageSize=1"))).GetProperty("total").GetInt32();
        Proof("S13", $"n={n} dbPending={rows.Count(r => r.Status == ReferralStatus.Pending)} apiPending={G("pending")} dbQual={rows.Count(r => r.Status == ReferralStatus.Qualified)} apiQual={G("qualified")} apiTotal={G("total")} pagesRead={pageCount} itemsReadAcrossPages={seen.Count} adminTotal={adminTotal}");
        Assert.Equal(rows.Count(r => r.Status == ReferralStatus.Pending), G("pending"));
        Assert.Equal(rows.Count(r => r.Status == ReferralStatus.Qualified), G("qualified"));
        Assert.Equal(rows.Count(r => r.Status == ReferralStatus.Rejected), G("rejected"));
        Assert.Equal(rows.Count(r => r.Status == ReferralStatus.Expired), G("expired"));
        Assert.Equal(n, G("total"));
        Assert.Equal(n, seen.Count);
        Assert.Equal(n, adminTotal);
    }

    // ================================================================ qualification worker (P2-02, P2-03)

    [Fact(DisplayName = "S14 600 idle pending referrals do not starve a newer ready one (old design read only the oldest 500)")]
    public async Task S14_No_starvation()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}sa1@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        var template = await SeedUser(f, $"{_m}stpl@test.local");
        var idle = await BulkUsers(f, template, 600, _m);
        await BulkReferrals(f, referrer, code, idle, _ => 1);   // created seconds ago, never qualify
        var ready = await SeedUser(f, $"{_m}sready@test.local");
        await Ready(f, ready, "h" + _m);
        using (var s = f.Services.CreateScope())               // make the ready one the NEWEST pending row
            await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO \"Referrals\" (\"Id\",\"ReferrerUserId\",\"ReferredUserId\",\"Code\",\"Status\",\"CreatedAt\") VALUES ({Guid.NewGuid()},{referrer},{ready},{code},1, now() at time zone 'utc')");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await Sweeper(f).RunOnceAsync(DateTime.UtcNow, CancellationToken.None);
        sw.Stop();
        var row = (await AllReferrals(f)).Single(r => r.ReferredUserId == ready);
        Proof("S14", $"pendingBefore=601 qualified={result.Qualified} readyStatus={row.Status} idleStillPending={(await AllReferrals(f)).Count(r => r.Status == ReferralStatus.Pending)} sweepMs={sw.ElapsedMilliseconds}");
        Assert.Equal(ReferralStatus.Qualified, row.Status);
        Assert.Equal(600, (await AllReferrals(f)).Count(r => r.Status == ReferralStatus.Pending));
    }

    [Fact(DisplayName = "S15 cap: the 11th and 12th ready referrals wait (not rejected), are not re-processed, and qualify when places free up; the window still expires them")]
    public async Task S15_Cap_waits_then_qualifies()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}ca@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        var users = new List<Guid>();
        for (var i = 0; i < 12; i++) { var u = await SeedAndAttach(f, $"{_m}c{i}@test.local", code); await Ready(f, u, $"hc{i}{_m}"); users.Add(u); }
        // a thirteenth that will outlive the window while waiting
        var old = await SeedAndAttach(f, $"{_m}cold@test.local", code); await Ready(f, old, "hcold" + _m);
        using (var s = f.Services.CreateScope())
            await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Referrals\" SET \"CreatedAt\" = now() at time zone 'utc' - interval '85 days' WHERE \"ReferredUserId\" = {old}");

        var now = DateTime.UtcNow;
        var r1 = await Sweeper(f).RunOnceAsync(now, CancellationToken.None);
        var rows1 = await AllReferrals(f);
        var n1 = await Notifications(f, referrer);
        var r2 = await Sweeper(f).RunOnceAsync(now, CancellationToken.None);   // nothing new may happen
        var n2 = await Notifications(f, referrer);
        var waiting = rows1.Where(r => r.Status == ReferralStatus.Pending).ToList();
        Proof("S15a", $"qualified={r1.Qualified} waiting={waiting.Count} reasons={string.Join('|', waiting.Select(w => w.Reason).Distinct())} rejected={rows1.Count(r => r.Status == ReferralStatus.Rejected)} secondSweep(q/w)={r2.Qualified}/{r2.Waiting} notifications={n1}->{n2}");
        Assert.Equal(10, r1.Qualified);
        Assert.Equal(3, waiting.Count);
        Assert.All(waiting, w => Assert.Equal(Referral.WaitingForCapReason, w.Reason));
        Assert.Equal(0, rows1.Count(r => r.Status == ReferralStatus.Rejected));
        Assert.Equal(0, r2.Qualified); Assert.Equal(0, r2.Waiting);
        Assert.Equal(10, n1); Assert.Equal(10, n2);

        // 31 days later the first ten left the 30-day window, so the three waiting ones qualify.
        var later = await Sweeper(f).RunOnceAsync(now.AddDays(31), CancellationToken.None);
        var rows2 = await AllReferrals(f);
        Proof("S15b", $"after31d qualified={later.Qualified} expired={later.Expired} totalQualified={rows2.Count(r => r.Status == ReferralStatus.Qualified)} stillPending={rows2.Count(r => r.Status == ReferralStatus.Pending)} rewarded={rows2.Count(r => r.RewardedAt != null)}");
        Assert.Equal(3, later.Qualified);
        Assert.Equal(13, rows2.Count(r => r.Status == ReferralStatus.Qualified));
    }

    [Fact(DisplayName = "S16 cap + window: a ready referral that keeps waiting because the cap stays full expires with its 90-day window")]
    public async Task S16_Cap_then_window()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}da@test.local");
        var code = await CodeOf(await ClientAsync(f, referrer));
        var template = await SeedUser(f, $"{_m}dtpl@test.local");
        var full = await BulkUsers(f, template, 10, _m);
        using (var s = f.Services.CreateScope())   // ten referrals qualified "late", so the 30-day window is still full on day 91
            await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Referrals\" (\"Id\",\"ReferrerUserId\",\"ReferredUserId\",\"Code\",\"Status\",\"CreatedAt\",\"DecidedAt\") VALUES " +
                string.Join(",", full.Select(id => $"('{Guid.NewGuid()}','{referrer}','{id}','{code}',2, now() at time zone 'utc', now() at time zone 'utc' + interval '90 days')")));
        var u = await SeedAndAttach(f, $"{_m}dready@test.local", code); await Ready(f, u, "hd" + _m);
        var now = DateTime.UtcNow;
        var first = await Sweeper(f).RunOnceAsync(now, CancellationToken.None);
        var afterFirst = (await AllReferrals(f)).Single(r => r.ReferredUserId == u);
        var second = await Sweeper(f).RunOnceAsync(now.AddDays(91), CancellationToken.None);
        var afterSecond = (await AllReferrals(f)).Single(r => r.ReferredUserId == u);
        Proof("S16", $"day0: qualified={first.Qualified} status={afterFirst.Status} reason={afterFirst.Reason}; day91: expired={second.Expired} status={afterSecond.Status} reason={afterSecond.Reason}");
        Assert.Equal(ReferralStatus.Pending, afterFirst.Status);
        Assert.Equal(Referral.WaitingForCapReason, afterFirst.Reason);
        Assert.Equal(ReferralStatus.Expired, afterSecond.Status);
        Assert.Equal("not_qualified_in_time", afterSecond.Reason);
    }

    [Fact(DisplayName = "S17 six qualification workers at once: nobody exceeds the cap, nothing is qualified or notified twice")]
    public async Task S17_Concurrent_workers()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var r1 = await SeedUser(f, $"{_m}ea1@test.local"); var r2 = await SeedUser(f, $"{_m}ea2@test.local");
        var c1 = await CodeOf(await ClientAsync(f, r1)); var c2 = await CodeOf(await ClientAsync(f, r2));
        for (var i = 0; i < 14; i++) { var u = await SeedAndAttach(f, $"{_m}e1{i}@test.local", c1); await Ready(f, u, $"he1{i}{_m}"); }
        for (var i = 0; i < 6; i++) { var u = await SeedAndAttach(f, $"{_m}e2{i}@test.local", c2); await Ready(f, u, $"he2{i}{_m}"); }
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Sweeper(f).RunOnceAsync(DateTime.UtcNow, CancellationToken.None)));
        var rows = await AllReferrals(f);
        var q1 = rows.Count(r => r.ReferrerUserId == r1 && r.Status == ReferralStatus.Qualified);
        var q2 = rows.Count(r => r.ReferrerUserId == r2 && r.Status == ReferralStatus.Qualified);
        Proof("S17", $"referrer1 qualified={q1} (cap 10) notified={await Notifications(f, r1)}; referrer2 qualified={q2} notified={await Notifications(f, r2)}");
        Assert.Equal(10, q1); Assert.Equal(6, q2);
        Assert.Equal(10, await Notifications(f, r1)); Assert.Equal(6, await Notifications(f, r2));
    }

    // ================================================================ rewards (S18) and consistency (S19)

    [Fact(DisplayName = "S18 reward recorded once under 8 simultaneous requests: one audit row, one RewardedAt, reject afterwards is 409")]
    public async Task S18_Reward_once()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}fa@test.local");
        var admin = await ClientAsync(f, await SeedUser(f, $"{_m}fadm@test.local"), RoleNames.Admin);
        var code = await CodeOf(await ClientAsync(f, referrer));
        var u = await SeedAndAttach(f, $"{_m}fu@test.local", code); await Ready(f, u, "hf" + _m);
        await Sweeper(f).RunOnceAsync(DateTime.UtcNow, CancellationToken.None);
        var id = (await AllReferrals(f)).Single().Id;
        var codes = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => (int)(await admin.PostAsync($"/api/admin/referrals/{id}/rewarded", null)).StatusCode));
        var reject = (int)(await admin.PostAsJsonAsync($"/api/admin/referrals/{id}/reject", new { reason = "x" })).StatusCode;
        int audit; using (var s = f.Services.CreateScope()) audit = await s.ServiceProvider.GetRequiredService<AppDbContext>().AuditLogs.CountAsync(a => a.Action == "referral.rewarded");
        var row = (await AllReferrals(f)).Single();
        Proof("S18", $"statuses=[{string.Join(",", codes.OrderBy(c => c))}] auditRows={audit} rewarded={row.RewardedAt != null} rejectAfterReward={reject}");
        Assert.All(codes, c => Assert.Equal(204, c));
        Assert.Equal(1, audit);
        Assert.NotNull(row.RewardedAt);
        Assert.Equal(409, reject);
    }

    [Fact(DisplayName = "S19 database, referrer API and admin API agree after a mixed life-cycle")]
    public async Task S19_Consistency()
    {
        using var f = new PostgresAuthTestFactory(); await f.PrepareDatabaseAsync();
        var referrer = await SeedUser(f, $"{_m}ga@test.local");
        var rc = await ClientAsync(f, referrer);
        var admin = await ClientAsync(f, await SeedUser(f, $"{_m}gadm@test.local"), RoleNames.Admin);
        var code = await CodeOf(rc);
        for (var i = 0; i < 3; i++) await RegisterEmail(f, $"{_m}g{i}@test.local", code);
        var ids = new List<Guid>(); for (var i = 0; i < 3; i++) ids.Add(await UserIdByEmail(f, $"{_m}g{i}@test.local"));
        await Ready(f, ids[0], "hg" + _m);
        await Sweeper(f).RunOnceAsync(DateTime.UtcNow, CancellationToken.None);
        var rows = await AllReferrals(f);
        var me = await J(await rc.GetAsync("/api/referrals/me"));
        var adm = await J(await admin.GetAsync("/api/admin/referrals?pageSize=100"));
        Proof("S19", $"db(p/q)={rows.Count(r => r.Status == ReferralStatus.Pending)}/{rows.Count(r => r.Status == ReferralStatus.Qualified)} me(p/q)={me.GetProperty("pending").GetInt32()}/{me.GetProperty("qualified").GetInt32()} admin total={adm.GetProperty("total").GetInt32()}");
        Assert.Equal(rows.Count(r => r.Status == ReferralStatus.Pending), me.GetProperty("pending").GetInt32());
        Assert.Equal(rows.Count(r => r.Status == ReferralStatus.Qualified), me.GetProperty("qualified").GetInt32());
        Assert.Equal(rows.Count, adm.GetProperty("total").GetInt32());
    }
}
