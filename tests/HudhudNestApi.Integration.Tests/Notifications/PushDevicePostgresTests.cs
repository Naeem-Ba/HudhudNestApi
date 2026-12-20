using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.TestHost;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Auth;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Notifications;

/// <summary>
/// The device-token lifecycle on a real PostgreSQL (synthetic accounts, a scripted stand-in for Firebase, no real
/// token, no network). The same rules as PushDeviceLifecycleTests, plus what only the real provider can prove: the
/// bulk delete of tokens that Firebase reports as gone, the unique token index and the re-binding of a token to
/// another account.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Notifications")]
public sealed class PushDevicePostgresTests : IAsyncLifetime
{
    private const string Password = "StrongPass!123"; // SeedUserAsync's fixed throw-away password

    private sealed class ScriptedSender : IPushSender
    {
        public List<string> SentTo { get; } = new();
        public Dictionary<string, PushSendStatus> Answers { get; } = new();
        public Dictionary<string, Exception> Throws { get; } = new();

        public Task<PushSendStatus> SendAsync(string deviceToken, PushPayload payload, CancellationToken ct = default)
        {
            lock (SentTo) SentTo.Add(deviceToken);
            if (Throws.TryGetValue(deviceToken, out var failure)) throw failure;
            return Task.FromResult(Answers.TryGetValue(deviceToken, out var a) ? a : PushSendStatus.Sent);
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Capture(this);
        public void Dispose() { }

        private sealed class Capture : ILogger
        {
            private readonly CapturingLoggerProvider _owner;
            public Capture(CapturingLoggerProvider owner) => _owner = owner;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (_owner.Lines) _owner.Lines.Add(formatter(state, null)); // the rendered message, not the exception text
            }
        }
    }

    private sealed record Session(HttpClient Client, string Access, string Refresh, Guid UserId);

    private readonly CapturingLoggerProvider _logs = new();

    private readonly PostgresAuthTestFactory _database = new();
    private readonly ScriptedSender _sender = new();
    private readonly string _marker = $"pd{Guid.NewGuid():N}";
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _app = null!;

    public async Task InitializeAsync()
    {
        await _database.PrepareDatabaseAsync();
        _app = _database.WithWebHostBuilder(b =>
        {
            b.ConfigureTestServices(s =>
            {
                s.AddLogging(logging => logging.AddProvider(_logs));
                s.RemoveAll<IPushSender>();
                s.AddSingleton<IPushSender>(_sender);
            });
        });
    }

    public Task DisposeAsync()
    {
        _app.Dispose();
        _database.Dispose();
        return Task.CompletedTask;
    }

    private async Task<string> NewAccountAsync(string tag)
    {
        var email = $"{_marker}{tag}@test.local";
        await _database.SeedUserAsync(email);
        return email;
    }

    /// <summary>One sign-in = one device with its own refresh session.</summary>
    private async Task<Session> SignInAsync(string email)
    {
        var client = _app.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var access = (await Json(login)).GetProperty("accessToken").GetString()!;
        var refresh = Uri.UnescapeDataString(login.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("refresh_token=", StringComparison.Ordinal))
            .Split(';')[0]["refresh_token=".Length..]);
        var me = await Send(client, HttpMethod.Get, "/api/users/me", access);
        return new Session(client, access, refresh, (await Json(me)).GetProperty("id").GetGuid());
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RegisterPush(Session s, string token) =>
        Send(s.Client, HttpMethod.Post, "/api/devices/push-token", s.Access, new { token, platform = "android" });

    private static Task<HttpResponseMessage> Logout(Session s, string? pushToken) =>
        Send(s.Client, HttpMethod.Post, "/api/auth/logout", s.Access, new { RefreshToken = s.Refresh, PushToken = pushToken });

    private async Task<List<string>> DispatchAsync(Guid userId)
    {
        _sender.SentTo.Clear();
        await using var scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IPushNotificationDispatcher>().DispatchAsync(userId,
            new PushPayload("t", "b", NotificationType.NewMessage, Guid.NewGuid(), null, null), CancellationToken.None);
        return _sender.SentTo.ToList();
    }

    private async Task<string[]> BoundAsync(Guid userId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.DeviceTokens.AsNoTracking().Where(t => t.UserId == userId).Select(t => t.Token).ToListAsync()).OrderBy(x => x).ToArray();
    }

    [Fact(DisplayName = "Firebase says one token is gone: only that row is deleted; the account's other devices were still tried and keep their rows; another account is untouched")]
    public async Task ProviderSaysUnregistered_DeletesOnlyThatRow()
    {
        var email = await NewAccountAsync("a");
        var phone = await SignInAsync(email);
        var tablet = await SignInAsync(email);
        var bystander = await SignInAsync(await NewAccountAsync("b"));
        await RegisterPush(phone, "tok-dead");
        await RegisterPush(tablet, "tok-alive");
        await RegisterPush(bystander, "tok-bystander");
        _sender.Answers["tok-dead"] = PushSendStatus.InvalidToken;

        var sent = await DispatchAsync(phone.UserId);

        Assert.Equal(new[] { "tok-alive", "tok-dead" }, sent.OrderBy(x => x).ToArray());
        Assert.Equal(new[] { "tok-alive" }, await BoundAsync(phone.UserId));
        Assert.Equal(new[] { "tok-bystander" }, await BoundAsync(bystander.UserId));
        // And the next push no longer tries the dead one.
        Assert.Equal(new[] { "tok-alive" }, await DispatchAsync(phone.UserId));
    }

    [Theory(DisplayName = "One device's provider call blows up (crash or timeout): the account's other devices are still tried, nothing is deleted for it, and another account is unaffected")]
    [InlineData("crash")]
    [InlineData("timeout")]
    public async Task OneDevicesFailure_DoesNotStopTheOtherDevices(string kind)
    {
        var email = await NewAccountAsync("i");
        var first = await SignInAsync(email);
        var second = await SignInAsync(email);
        var third = await SignInAsync(email);
        var bystander = await SignInAsync(await NewAccountAsync("j"));
        await RegisterPush(first, "tok-first");
        await RegisterPush(second, "tok-second");
        await RegisterPush(third, "tok-third");
        await RegisterPush(bystander, "tok-bystander");
        _sender.Throws["tok-second"] = kind == "crash" ? new InvalidOperationException("provider crashed") : new TaskCanceledException("the provider call timed out");

        var sent = await DispatchAsync(first.UserId);

        Assert.Equal(new[] { "tok-first", "tok-second", "tok-third" }, sent.OrderBy(x => x).ToArray());
        Assert.Equal(new[] { "tok-first", "tok-second", "tok-third" }, await BoundAsync(first.UserId)); // a crash proves nothing about the token
        Assert.Equal(new[] { "tok-bystander" }, await DispatchAsync(bystander.UserId));
    }

    [Fact(DisplayName = "A crash on one device does not stop the removal of another device's dead token")]
    public async Task CrashOnOneDevice_StillRemovesTheDeadOne()
    {
        var email = await NewAccountAsync("k");
        var a = await SignInAsync(email);
        var b = await SignInAsync(email);
        var c = await SignInAsync(email);
        await RegisterPush(a, "tok-gone");
        await RegisterPush(b, "tok-crashes");
        await RegisterPush(c, "tok-fine");
        _sender.Answers["tok-gone"] = PushSendStatus.InvalidToken;
        _sender.Throws["tok-crashes"] = new InvalidOperationException("provider crashed");

        await DispatchAsync(a.UserId);

        Assert.Equal(new[] { "tok-crashes", "tok-fine" }, await BoundAsync(a.UserId));
    }

    [Fact(DisplayName = "A device failure is logged without the device token (only a fingerprint)")]
    public async Task DeviceFailure_IsLoggedWithoutTheToken()
    {
        const string secret = "fcm-secret-device-token-0123456789";
        var s = await SignInAsync(await NewAccountAsync("m"));
        await RegisterPush(s, secret);
        _sender.Throws[secret] = new InvalidOperationException("provider crashed");

        await DispatchAsync(s.UserId);

        List<string> lines;
        lock (_logs.Lines) lines = _logs.Lines.ToList();
        Assert.Contains(lines, l => l.Contains("Push", StringComparison.Ordinal) && l.Contains("fail", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, l => l.Contains(secret, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "A transient failure or a disabled provider deletes no row, even when every device fails")]
    [InlineData(PushSendStatus.Failed)]
    [InlineData(PushSendStatus.Disabled)]
    public async Task TransientProblems_DeleteNothing(PushSendStatus answer)
    {
        var email = await NewAccountAsync("t");
        var phone = await SignInAsync(email);
        var tablet = await SignInAsync(email);
        await RegisterPush(phone, "tok-1");
        await RegisterPush(tablet, "tok-2");
        _sender.Answers["tok-1"] = answer;
        _sender.Answers["tok-2"] = answer;

        await DispatchAsync(phone.UserId);

        Assert.Equal(new[] { "tok-1", "tok-2" }, await BoundAsync(phone.UserId));
    }

    [Fact(DisplayName = "Real database: sign-out with the device's token unbinds that row only; the other device keeps ringing; a repeat is harmless")]
    public async Task Logout_UnbindsOnlyThatDevice_AndIsIdempotent()
    {
        var email = await NewAccountAsync("l");
        var phone = await SignInAsync(email);
        var tablet = await SignInAsync(email);
        await RegisterPush(phone, "tok-phone");
        await RegisterPush(tablet, "tok-tablet");

        Assert.Equal(HttpStatusCode.NoContent, (await Logout(phone, "tok-phone")).StatusCode);
        Assert.Equal(new[] { "tok-tablet" }, await BoundAsync(phone.UserId));
        Assert.Equal(new[] { "tok-tablet" }, await DispatchAsync(phone.UserId));

        // The repeat arrives with the same (now dead) session: still no error, nothing else removed.
        using var again = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(new { RefreshToken = phone.Refresh, PushToken = "tok-phone" })
        };
        Assert.Equal(HttpStatusCode.NoContent, (await phone.Client.SendAsync(again)).StatusCode);
        Assert.Equal(new[] { "tok-tablet" }, await BoundAsync(phone.UserId));
    }

    [Fact(DisplayName = "Real database: a token that moved to a new account is not unbound by the previous account's late sign-out, and rings only for the new one")]
    public async Task TokenMovedToAnotherAccount_IsNotUnboundByTheOldOwner()
    {
        var first = await SignInAsync(await NewAccountAsync("f"));
        var second = await SignInAsync(await NewAccountAsync("s"));
        await RegisterPush(first, "tok-handover");
        await RegisterPush(second, "tok-handover");
        Assert.Empty(await BoundAsync(first.UserId));

        Assert.Equal(HttpStatusCode.NoContent, (await Logout(first, "tok-handover")).StatusCode);

        Assert.Equal(new[] { "tok-handover" }, await BoundAsync(second.UserId));
        Assert.Equal(new[] { "tok-handover" }, await DispatchAsync(second.UserId));
        Assert.Empty(await DispatchAsync(first.UserId));
    }

    [Fact(DisplayName = "Real database: after the account's last session ends, nothing is sent even to a token that is still bound")]
    public async Task NoLiveSession_NothingIsSent()
    {
        var s = await SignInAsync(await NewAccountAsync("n"));
        await RegisterPush(s, "tok-orphan");

        Assert.Equal(HttpStatusCode.NoContent, (await Logout(s, pushToken: null)).StatusCode);

        Assert.Equal(new[] { "tok-orphan" }, await BoundAsync(s.UserId)); // not unbound: the old app could not say which device
        Assert.Empty(await DispatchAsync(s.UserId));
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
