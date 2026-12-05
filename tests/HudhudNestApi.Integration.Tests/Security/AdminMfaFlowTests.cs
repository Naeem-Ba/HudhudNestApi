using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Integration.Tests.TestInfrastructure;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>
/// Security audit 2026-12-05, B-01, end to end through the real pipeline: enrol, step up, and what Enforce does to an
/// administrative call before and after. The code is computed here with RFC 6238, independently of the service.
/// </summary>
public sealed class AdminMfaFlowTests : IClassFixture<PhoneAuthWebApplicationFactory>
{
    private const string Password = "SecurePass9!";
    private readonly PhoneAuthWebApplicationFactory _factory;

    public AdminMfaFlowTests(PhoneAuthWebApplicationFactory factory) => _factory = factory;

    [Fact(DisplayName = "B-01: Off changes nothing; Enforce blocks admin calls until a TOTP step-up, and recovery codes work once")]
    [Trait("Category", "Security")]
    public async Task Enrol_StepUp_AndEnforce()
    {
        var off = _factory.CreateClient();
        var (_, access) = await RegisterAdminAsync(off);

        // Default mode is Off: an admin call works with a plain token.
        Assert.Equal(HttpStatusCode.OK, (await Send(off, HttpMethod.Get, "/api/admin/roles", access)).StatusCode);

        using var enforced = _factory.WithWebHostBuilder(b => b.UseSetting("Security:AdminMfa:Mode", "Enforce"));
        var client = enforced.CreateClient();

        // Enforce, not enrolled: administrative calls are refused, the enrolment endpoints are not.
        var blocked = await Send(client, HttpMethod.Get, "/api/admin/roles", access);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("ADMIN_MFA_REQUIRED", (await Json(blocked)).GetProperty("code").GetString());
        var status = await Json(await Send(client, HttpMethod.Get, "/api/auth/mfa/status", access));
        Assert.False(status.GetProperty("enrolled").GetBoolean());

        var setup = await Json(await Send(client, HttpMethod.Post, "/api/auth/mfa/setup", access));
        var secret = setup.GetProperty("secret").GetString()!;

        // A wrong code does not enrol.
        var wrong = await Send(client, HttpMethod.Post, "/api/auth/mfa/confirm", access, new { code = "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var confirm = await Send(client, HttpMethod.Post, "/api/auth/mfa/confirm", access, new { code = Totp(secret) });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var recovery = (await Json(confirm)).GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(8, recovery.Count);

        // Still blocked with the old token (no claim), and the old token is still valid for everything else.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(client, HttpMethod.Get, "/api/admin/roles", access)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(client, HttpMethod.Get, "/api/users/me", access)).StatusCode);

        // Wrong code on verify, then the right one yields a token that carries the claim.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(client, HttpMethod.Post, "/api/auth/mfa/verify", access, new { code = "111111" })).StatusCode);
        var verify = await Send(client, HttpMethod.Post, "/api/auth/mfa/verify", access, new { code = Totp(secret) });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var stepped = (await Json(verify)).GetProperty("accessToken").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await Send(client, HttpMethod.Get, "/api/admin/roles", stepped)).StatusCode);

        // A recovery code works, once.
        var viaRecovery = await Send(client, HttpMethod.Post, "/api/auth/mfa/verify", access, new { code = recovery[0] });
        Assert.Equal(HttpStatusCode.OK, viaRecovery.StatusCode);
        var again = await Send(client, HttpMethod.Post, "/api/auth/mfa/verify", access, new { code = recovery[0] });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        // Enrolled accounts cannot restart setup (which would let a stolen session replace the secret).
        Assert.Equal(HttpStatusCode.Conflict, (await Send(client, HttpMethod.Post, "/api/auth/mfa/setup", access)).StatusCode);
    }

    [Fact(DisplayName = "B-01: a non-admin cannot reach the enrolment endpoints")]
    [Trait("Category", "Security")]
    public async Task NonAdmin_IsRefused()
    {
        var client = _factory.CreateClient();
        var (_, access) = await RegisterAdminAsync(client, makeAdmin: false);

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(client, HttpMethod.Post, "/api/auth/mfa/setup", access)).StatusCode);
    }

    private static string Totp(string base32Secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in base32Secret)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8) { bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; }
        }

        var counter = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var message = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(message);
        var hash = HMACSHA1.HashData(bytes.ToArray(), message);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private async Task<(Guid Id, string Access)> RegisterAdminAsync(HttpClient client, bool makeAdmin = true)
    {
        var phone = $"+49{Math.Abs(DateTime.UtcNow.Ticks % 10_000_000_000_000L):D13}";
        await Task.Delay(2);

        var send = await client.PostAsJsonAsync("/api/auth/phone/registration/send-otp", new { phoneNumber = phone });
        var challengeId = (await Json(send)).GetProperty("challengeId").GetGuid();
        var registration = await client.PostAsJsonAsync("/api/auth/phone/registration/verify", new
        {
            challengeId,
            code = DeterministicOtpService.ValidOtp,
            password = Password,
            firstName = "Audit",
            lastName = "Subject"
        });
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);

        if (makeAdmin)
        {
            using var scope = _factory.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var phoneHash = TestPhoneLookup.Hash(scope.ServiceProvider, phone);
            var user = await users.Users.SingleAsync(x => x.PhoneNumberLookupHash == phoneHash);
            Assert.True((await users.AddToRoleAsync(user, RoleNames.Admin)).Succeeded);
        }

        var login = await client.PostAsJsonAsync("/api/auth/phone/login", new { phoneNumber = phone, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var access = (await Json(login)).GetProperty("accessToken").GetString()!;
        var me = await Json(await Send(client, HttpMethod.Get, "/api/users/me", access));
        return (me.GetProperty("id").GetGuid(), access);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>());
}
