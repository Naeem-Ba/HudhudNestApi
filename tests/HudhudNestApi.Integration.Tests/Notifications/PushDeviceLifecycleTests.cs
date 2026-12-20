using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.TestInfrastructure;

namespace HudhudNestApi.Integration.Tests.Notifications;

/// <summary>
/// The push address of a device must follow the signed-in account and nothing else: sign-out unbinds that device
/// only, a device that changes account stops ringing for the previous one, and an account with no live session
/// receives no push at all. Runs the real pipeline (controllers, MediatR, EF, refresh tokens) with only the FCM
/// sender replaced by a recorder. The data store here is the in-memory EF provider, which cannot run the dispatcher's
/// bulk delete of dead tokens: that path and the same lifecycle on a real database are in PushDevicePostgresTests.
/// </summary>
public sealed class PushDeviceLifecycleTests : IClassFixture<PhoneAuthWebApplicationFactory>
{
    private sealed class RecordingSender : IPushSender
    {
        public List<string> SentTo { get; } = new();

        /// <summary>What the (fake) provider answers per device token; everything not listed is accepted.</summary>
        public Dictionary<string, PushSendStatus> Answers { get; } = new();

        /// <summary>Device tokens for which the provider call itself blows up (a crash, not an answer).</summary>
        public HashSet<string> Throws { get; } = new();

        public Task<PushSendStatus> SendAsync(string deviceToken, PushPayload payload, CancellationToken ct = default)
        {
            lock (SentTo) SentTo.Add(deviceToken);
            if (Throws.Contains(deviceToken)) throw new InvalidOperationException("fake provider crashed");
            return Task.FromResult(Answers.TryGetValue(deviceToken, out var answer) ? answer : PushSendStatus.Sent);
        }
    }

    private sealed record Device(HttpClient Client, string Access, string Refresh, Guid UserId);

    private readonly RecordingSender _sender = new();
    private readonly PhoneAuthWebApplicationFactory _host;
    private readonly HttpClient _anonymous;

    public PushDeviceLifecycleTests(PhoneAuthWebApplicationFactory factory)
    {
        _host = factory;
        var app = factory.WithWebHostBuilder(b =>
        {
            // Each test signs up its own accounts from the one TestServer IP; the per-IP auth limits (which CI
            // enforces through Redis) are not what is under test here.
            b.ConfigureAppConfiguration((_, config) =>
            {
                var limits = new Dictionary<string, string?>();
                foreach (var policy in new[] { "send-otp", "verify-otp", "auth-login", "auth-logout", "auth-refresh", "auth-register" })
                {
                    limits[$"RateLimiting:Redis:Policies:{policy}:PermitLimit"] = "100000";
                    limits[$"RateLimiting:Redis:Policies:{policy}:WindowSeconds"] = "60";
                }
                config.AddInMemoryCollection(limits);
            });
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IPushSender>();
                s.AddSingleton<IPushSender>(_sender);
            });
        });
        _factory = app;
        _anonymous = app.CreateClient();
    }

    private readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _factory;

    private static string NewPhone() => $"+49{Math.Abs(Guid.NewGuid().GetHashCode() % 1_000_000_000L):D9}{Random.Shared.Next(1000, 9999)}";

    private async Task<string> RegisterAccountAsync()
    {
        var phone = NewPhone();
        var send = await _anonymous.PostAsJsonAsync("/api/auth/phone/registration/send-otp", new { phoneNumber = phone });
        var challengeId = (await Json(send)).GetProperty("challengeId").GetGuid();
        var registration = await _anonymous.PostAsJsonAsync("/api/auth/phone/registration/verify", new
        {
            challengeId,
            code = DeterministicOtpService.ValidOtp,
            password = "SecurePass9!",
            firstName = "Push",
            lastName = "Tester"
        });
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);

        // Registering also opens a session. End it, so each device in a test is exactly one live session.
        var regAccess = (await Json(registration)).GetProperty("accessToken").GetString()!;
        var regRefresh = registration.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("refresh_token=", StringComparison.Ordinal))
            .Split(';')[0]["refresh_token=".Length..];
        regRefresh = Uri.UnescapeDataString(regRefresh);
        using var end = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(new { RefreshToken = regRefresh })
        };
        end.Headers.Authorization = new AuthenticationHeaderValue("Bearer", regAccess);
        Assert.Equal(HttpStatusCode.NoContent, (await _anonymous.SendAsync(end)).StatusCode);
        return phone;
    }

    /// <summary>One more sign-in of the account = one more device with its own refresh session.</summary>
    private async Task<Device> SignInDeviceAsync(string phone)
    {
        var client = _factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/phone/login", new { phoneNumber = phone, password = "SecurePass9!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var access = (await Json(login)).GetProperty("accessToken").GetString()!;
        var refresh = login.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("refresh_token=", StringComparison.Ordinal))
            .Split(';')[0]["refresh_token=".Length..];
        refresh = Uri.UnescapeDataString(refresh); // the cookie value arrives URL-encoded; a browser sends it decoded
        var me = await Send(client, HttpMethod.Get, "/api/users/me", access);
        var userId = (await Json(me)).GetProperty("id").GetGuid();
        return new Device(client, access, refresh, userId);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RegisterPush(Device d, string token) =>
        Send(d.Client, HttpMethod.Post, "/api/devices/push-token", d.Access, new { token, platform = "android" });

    private static Task<HttpResponseMessage> Logout(Device d, string? pushToken) =>
        Send(d.Client, HttpMethod.Post, "/api/auth/logout", d.Access, new { RefreshToken = d.Refresh, PushToken = pushToken });

    private async Task<List<string>> DispatchAsync(Guid userId)
    {
        _sender.SentTo.Clear();
        await using var scope = _factory.Services.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IPushNotificationDispatcher>();
        await dispatcher.DispatchAsync(userId,
            new PushPayload("t", "b", NotificationType.NewMessage, Guid.NewGuid(), null, null), CancellationToken.None);
        return _sender.SentTo.ToList();
    }

    private async Task<List<string>> BoundTokensAsync(Guid userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.DeviceTokens.AsNoTracking().Where(t => t.UserId == userId).Select(t => t.Token).ToListAsync();
    }

    [Fact(DisplayName = "Signed in: a registered device receives the account's push")]
    [Trait("Category", "Integration")]
    public async Task SignedInDevice_ReceivesPush()
    {
        var a = await SignInDeviceAsync(await RegisterAccountAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await RegisterPush(a, "tok-a-1")).StatusCode);

        Assert.Equal(new[] { "tok-a-1" }, await DispatchAsync(a.UserId));
    }

    [Fact(DisplayName = "Sign-out with a push token unbinds that device only; the account's other device keeps ringing")]
    [Trait("Category", "Integration")]
    public async Task Logout_UnbindsOnlyTheSigningOutDevice()
    {
        var phone = await RegisterAccountAsync();
        var phoneDevice = await SignInDeviceAsync(phone);
        var tabletDevice = await SignInDeviceAsync(phone);
        await RegisterPush(phoneDevice, "tok-phone");
        await RegisterPush(tabletDevice, "tok-tablet");
        Assert.Equal(2, (await DispatchAsync(phoneDevice.UserId)).Count);

        Assert.Equal(HttpStatusCode.NoContent, (await Logout(phoneDevice, "tok-phone")).StatusCode);

        Assert.Equal(new[] { "tok-tablet" }, await BoundTokensAsync(phoneDevice.UserId));
        Assert.Equal(new[] { "tok-tablet" }, await DispatchAsync(phoneDevice.UserId));
        // The other device's session still works.
        // (Its access token died with the phone's sign-out; it renews from its own refresh token, as the app does.)
        Assert.Equal(HttpStatusCode.OK, (await tabletDevice.Client.PostAsJsonAsync("/api/auth/refresh", new { RefreshToken = tabletDevice.Refresh })).StatusCode);
    }

    [Fact(DisplayName = "Signing out twice is harmless")]
    [Trait("Category", "Integration")]
    public async Task Logout_Twice_IsSafe()
    {
        var d = await SignInDeviceAsync(await RegisterAccountAsync());
        await RegisterPush(d, "tok-twice");

        Assert.Equal(HttpStatusCode.NoContent, (await Logout(d, "tok-twice")).StatusCode);
        // The access token died with the first sign-out (stamp rotated); a repeat arrives anonymously.
        using var again = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(new { RefreshToken = d.Refresh, PushToken = "tok-twice" })
        };
        Assert.Equal(HttpStatusCode.NoContent, (await d.Client.SendAsync(again)).StatusCode);
        Assert.Empty(await BoundTokensAsync(d.UserId));
    }

    [Fact(DisplayName = "An account with no live session receives no push even if a token is still bound")]
    [Trait("Category", "Integration")]
    public async Task NoLiveSession_NothingIsSent()
    {
        var d = await SignInDeviceAsync(await RegisterAccountAsync());
        await RegisterPush(d, "tok-orphan");

        // Signs out WITHOUT telling the server which device (an old app, or the unbind never reached it).
        Assert.Equal(HttpStatusCode.NoContent, (await Logout(d, pushToken: null)).StatusCode);

        Assert.Equal(new[] { "tok-orphan" }, await BoundTokensAsync(d.UserId));
        Assert.Empty(await DispatchAsync(d.UserId));
    }

    [Fact(DisplayName = "A device that moves to another account stops ringing for the previous one")]
    [Trait("Category", "Integration")]
    public async Task DeviceMovesToAnotherAccount_OnlyTheNewAccountReceives()
    {
        var first = await SignInDeviceAsync(await RegisterAccountAsync());
        var second = await SignInDeviceAsync(await RegisterAccountAsync());
        await RegisterPush(first, "tok-shared-phone");

        await RegisterPush(second, "tok-shared-phone");

        Assert.Empty(await DispatchAsync(first.UserId));
        Assert.Equal(new[] { "tok-shared-phone" }, await DispatchAsync(second.UserId));
    }

    [Fact(DisplayName = "A device cannot unbind another account's token")]
    [Trait("Category", "Security")]
    public async Task Logout_CannotRemoveSomeoneElsesToken()
    {
        var owner = await SignInDeviceAsync(await RegisterAccountAsync());
        var other = await SignInDeviceAsync(await RegisterAccountAsync());
        await RegisterPush(owner, "tok-owner");

        await Logout(other, "tok-owner");

        Assert.Equal(new[] { "tok-owner" }, await BoundTokensAsync(owner.UserId));
    }

    [Fact(DisplayName = "Re-registering a rotated or repeated token keeps a single row")]
    [Trait("Category", "Integration")]
    public async Task ReRegistering_DoesNotDuplicate()
    {
        var d = await SignInDeviceAsync(await RegisterAccountAsync());
        await RegisterPush(d, "tok-1");
        await RegisterPush(d, "tok-1");
        await RegisterPush(d, "tok-2");

        var bound = await BoundTokensAsync(d.UserId);
        Assert.Equal(new[] { "tok-1", "tok-2" }, bound.OrderBy(x => x).ToArray());
    }

    [Fact(DisplayName = "Signing back in and registering again restores delivery")]
    [Trait("Category", "Integration")]
    public async Task SignBackIn_RestoresDelivery()
    {
        var phone = await RegisterAccountAsync();
        var d = await SignInDeviceAsync(phone);
        await RegisterPush(d, "tok-back");
        await Logout(d, "tok-back");
        Assert.Empty(await DispatchAsync(d.UserId));

        var again = await SignInDeviceAsync(phone);
        await RegisterPush(again, "tok-back-2");

        Assert.Equal(new[] { "tok-back-2" }, await DispatchAsync(again.UserId));
    }

    [Fact(DisplayName = "Sign-out WITHOUT a push token removes no device row at all (the device's own and the other device's stay)")]
    [Trait("Category", "Integration")]
    public async Task Logout_WithoutPushToken_RemovesNoDeviceRow()
    {
        var phone = await RegisterAccountAsync();
        var phoneDevice = await SignInDeviceAsync(phone);
        var tabletDevice = await SignInDeviceAsync(phone);
        await RegisterPush(phoneDevice, "tok-phone-nt");
        await RegisterPush(tabletDevice, "tok-tablet-nt");

        Assert.Equal(HttpStatusCode.NoContent, (await Logout(phoneDevice, pushToken: null)).StatusCode);

        Assert.Equal(new[] { "tok-phone-nt", "tok-tablet-nt" }, (await BoundTokensAsync(phoneDevice.UserId)).OrderBy(x => x).ToArray());
        // The tablet is still signed in, so the account still rings (the phone too: the known limit of an old app that
        // cannot say which device is leaving; the unbind needs the token).
        Assert.Contains("tok-tablet-nt", await DispatchAsync(phoneDevice.UserId));
    }

    [Fact(DisplayName = "A late sign-out of the previous account cannot unbind a token that has already moved to the new account")]
    [Trait("Category", "Security")]
    public async Task LateLogoutOfPreviousAccount_DoesNotUnbindTheNewOwner()
    {
        var first = await SignInDeviceAsync(await RegisterAccountAsync());
        var second = await SignInDeviceAsync(await RegisterAccountAsync());
        await RegisterPush(first, "tok-handover");
        await RegisterPush(second, "tok-handover"); // the phone now belongs to the second account

        Assert.Equal(HttpStatusCode.NoContent, (await Logout(first, "tok-handover")).StatusCode);

        Assert.Equal(new[] { "tok-handover" }, await BoundTokensAsync(second.UserId));
        Assert.Equal(new[] { "tok-handover" }, await DispatchAsync(second.UserId));
    }

    [Theory(DisplayName = "A transient provider failure, a crash or a disabled provider never deletes any device row")]
    [InlineData("failed")]
    [InlineData("disabled")]
    [InlineData("crash")]
    [Trait("Category", "Integration")]
    public async Task TransientProblems_DeleteNothing(string kind)
    {
        var phone = await RegisterAccountAsync();
        var a = await SignInDeviceAsync(phone);
        var b = await SignInDeviceAsync(phone);
        await RegisterPush(a, "tok-t1");
        await RegisterPush(b, "tok-t2");
        foreach (var token in new[] { "tok-t1", "tok-t2" })
        {
            switch (kind)
            {
                case "failed": _sender.Answers[token] = PushSendStatus.Failed; break;
                case "disabled": _sender.Answers[token] = PushSendStatus.Disabled; break;
                default: _sender.Throws.Add(token); break;
            }
        }

        await DispatchAsync(a.UserId); // never throws into the caller: a push problem must not break the request that caused it

        Assert.Equal(new[] { "tok-t1", "tok-t2" }, (await BoundTokensAsync(a.UserId)).OrderBy(x => x).ToArray());
        _sender.Answers.Clear();
        _sender.Throws.Clear();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
