using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Notifications.Push;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Auth;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Notifications;

/// <summary>
/// The overall send budget of one notification (Push:Fcm:DispatchBudgetSeconds, default 10 s) and the wrong-project-id
/// protection, with the real dispatcher on a real PostgreSQL. Synthetic accounts, scripted stand-ins for Firebase, no
/// real token and no network. A 1 second budget keeps the tests short; nothing relies on Task.Delay alone to decide
/// an outcome: devices that wait do so on the cancellation token or on a gate the test releases.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Notifications")]
public sealed class PushDispatchBudgetPostgresTests : IAsyncLifetime
{
    private const string Password = "StrongPass!123"; // SeedUserAsync's fixed throw-away password

    /// <summary>How one device behaves.</summary>
    private enum Behaviour { Sent, InvalidToken, Failed, WaitsForCancellation, IgnoresCancellation }

    private sealed class BudgetSender : IPushSender
    {
        private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Dictionary<string, Behaviour> Behaviours { get; } = new();
        public List<string> Started { get; } = new();

        /// <summary>Decides by the order in which devices are tried (the table gives no order a test could rely on).</summary>
        public Func<int, Behaviour>? ByCallIndex { get; set; }

        public async Task<PushSendStatus> SendAsync(string deviceToken, PushPayload payload, CancellationToken ct = default)
        {
            int index;
            lock (Started) { index = Started.Count; Started.Add(deviceToken); }
            switch (ByCallIndex?.Invoke(index) ?? Behaviours.GetValueOrDefault(deviceToken, Behaviour.Sent))
            {
                case Behaviour.InvalidToken: return PushSendStatus.InvalidToken;
                case Behaviour.Failed: return PushSendStatus.Failed;
                case Behaviour.WaitsForCancellation:
                    await Task.Delay(Timeout.Infinite, ct); // ends only through the token it was given
                    return PushSendStatus.Sent;
                case Behaviour.IgnoresCancellation:
                    await _never.Task; // a sender that never looks at its token and never answers
                    return PushSendStatus.Sent;
                default: return PushSendStatus.Sent;
            }
        }

        public void ReleaseHungCalls() => _never.TrySetResult();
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
                lock (_owner.Lines) _owner.Lines.Add(formatter(state, null));
            }
        }
    }

    private sealed record Session(HttpClient Client, string Access, Guid UserId);

    private readonly CapturingLoggerProvider _logs = new();
    private readonly PostgresAuthTestFactory _database = new();
    private readonly BudgetSender _sender = new();
    private readonly string _marker = $"pb{Guid.NewGuid():N}";
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _app = null!;

    public async Task InitializeAsync()
    {
        await _database.PrepareDatabaseAsync();
        Build(useRealFcmSender: null);
    }

    public Task DisposeAsync()
    {
        _sender.ReleaseHungCalls();
        _app.Dispose();
        _database.Dispose();
        return Task.CompletedTask;
    }

    private void Build(IPushSender? useRealFcmSender)
    {
        _app?.Dispose();
        _app = _database.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Push:Fcm:DispatchBudgetSeconds"] = "1",
            }));
            b.ConfigureTestServices(s =>
            {
                s.AddLogging(logging => logging.AddProvider(_logs));
                s.RemoveAll<IPushSender>();
                s.AddSingleton<IPushSender>(useRealFcmSender ?? _sender);
            });
        });
    }

    private async Task<Session> SignInAsync(string tag)
    {
        var email = $"{_marker}{tag}@test.local";
        await _database.SeedUserAsync(email);
        var client = _app.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var access = JsonDocument.Parse(await login.Content.ReadAsStringAsync()).RootElement.GetProperty("accessToken").GetString()!;
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/users/me");
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        var meResponse = await client.SendAsync(me);
        var id = JsonDocument.Parse(await meResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
        return new Session(client, access, id);
    }

    /// <summary>Binds device tokens to the account through the real endpoint (one call per token).</summary>
    private static async Task BindAsync(Session s, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/devices/push-token")
            {
                Content = JsonContent.Create(new { token, platform = "android" })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Access);
            var response = await s.Client.SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, $"binding {token} failed: {(int)response.StatusCode}");
        }
    }

    private async Task<string[]> BoundAsync(Guid userId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.DeviceTokens.AsNoTracking().Where(t => t.UserId == userId).Select(t => t.Token).ToListAsync()).OrderBy(x => x).ToArray();
    }

    /// <summary>
    /// How long a test waits before it declares "the budget did not end the dispatch". The budget is 1 s, so a working
    /// dispatcher is done long before this; a dispatcher WITHOUT a working budget would otherwise leave a device that
    /// waits for its token waiting for ever and the whole test run hanging (the old way this was only noticed, after
    /// minutes). Now it is a failing test within seconds, with a message that says why.
    /// </summary>
    private static readonly TimeSpan HungGuard = TimeSpan.FromSeconds(8);

    private async Task<TimeSpan> DispatchAsync(Guid userId, CancellationToken ct = default)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var watch = Stopwatch.StartNew();
        // The guard cancels the DISPATCH (like a caller would). A sender that ignores its token never returns, so the
        // test does not await the dispatch alone: it races it against the guard delay and fails when the guard wins.
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var dispatch = scope.ServiceProvider.GetRequiredService<IPushNotificationDispatcher>().DispatchAsync(userId,
            new PushPayload("t", "b", NotificationType.NewMessage, Guid.NewGuid(), null, null), guard.Token);
        var finished = await Task.WhenAny(dispatch, Task.Delay(HungGuard, ct));
        if (finished != dispatch && !ct.IsCancellationRequested)
        {
            guard.Cancel();
            _sender.ReleaseHungCalls();
            try { await dispatch.WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* only cleaning up */ }
            Assert.Fail($"the dispatch was still running after {HungGuard.TotalSeconds:F0} s although the budget is 1 s: the send budget does not end a device that waits for ever");
        }

        await dispatch;

        return watch.Elapsed;
    }

    [Fact(DisplayName = "Budget: devices that wait for their token stop together at the budget; the devices behind them are not tried and NO row is deleted")]
    public async Task BudgetRunsOut_StopsTheDevicesBehind_AndDeletesNothing()
    {
        var s = await SignInAsync("a");
        await BindAsync(s, "tok-1", "tok-2", "tok-3", "tok-4");
        foreach (var token in new[] { "tok-1", "tok-2", "tok-3", "tok-4" }) _sender.Behaviours[token] = Behaviour.WaitsForCancellation;

        var took = await DispatchAsync(s.UserId);

        // Four devices that would each wait for ever: one budget (1 s) ends them all, not 4 x a per-call timeout.
        Assert.InRange(took.TotalSeconds, 0.8, 5.0);
        Assert.Single(_sender.Started); // the first device used the whole budget; the others were never tried
        Assert.Equal(new[] { "tok-1", "tok-2", "tok-3", "tok-4" }, await BoundAsync(s.UserId));
        Assert.Contains(_logs.Lines, l => l.Contains("budget", StringComparison.OrdinalIgnoreCase) && l.Contains("not deleted", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(_logs.Lines, l => l.Contains("tok-", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Budget: a sender that ignores its cancellation token is still cut off at the budget, and its token is kept")]
    public async Task SenderIgnoringItsToken_IsCutOffAtTheBudget()
    {
        var s = await SignInAsync("b");
        await BindAsync(s, "tok-hung");
        _sender.Behaviours["tok-hung"] = Behaviour.IgnoresCancellation;

        var took = await DispatchAsync(s.UserId);

        Assert.InRange(took.TotalSeconds, 0.8, 5.0);
        Assert.Equal(new[] { "tok-hung" }, await BoundAsync(s.UserId));
    }

    [Fact(DisplayName = "Budget: a dead token found BEFORE the budget ran out is still deleted; the device that used up the budget keeps its row")]
    public async Task DeadTokenFoundEarlier_IsStillDeleted_WhenTheBudgetRunsOutLater()
    {
        var s = await SignInAsync("c");
        await BindAsync(s, "tok-first-row", "tok-second-row");
        // Whichever row the table returns first answers "gone"; the second waits for ever and uses up the budget.
        _sender.ByCallIndex = i => i == 0 ? Behaviour.InvalidToken : Behaviour.WaitsForCancellation;

        await DispatchAsync(s.UserId);

        Assert.Equal(2, _sender.Started.Count);
        Assert.Equal(new[] { _sender.Started[1] }, await BoundAsync(s.UserId));
    }

    [Fact(DisplayName = "Budget: running out of budget is not a failure of the call: the dispatcher returns normally (the in-app notification is unaffected)")]
    public async Task BudgetExpiry_DoesNotThrow()
    {
        var s = await SignInAsync("d");
        await BindAsync(s, "tok-x");
        _sender.Behaviours["tok-x"] = Behaviour.WaitsForCancellation;

        var exception = await Record.ExceptionAsync(() => DispatchAsync(s.UserId));

        Assert.Null(exception);
    }

    [Fact(DisplayName = "Caller cancellation is not budget expiry: it still cancels the dispatch (OperationCanceledException) at once and deletes nothing")]
    public async Task CallerCancellation_StillPropagates_AndIsNotTheBudget()
    {
        var s = await SignInAsync("e");
        await BindAsync(s, "tok-y");
        _sender.Behaviours["tok-y"] = Behaviour.WaitsForCancellation;
        using var caller = new CancellationTokenSource();
        var dispatch = DispatchAsync(s.UserId, caller.Token);

        // The device call has started (no timing guess: wait for the sender to be entered), then the CALLER cancels.
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            lock (_sender.Started) if (_sender.Started.Count > 0) break;
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(10), "the dispatcher never reached the sender");
            await Task.Delay(10);
        }

        var started = Stopwatch.StartNew();
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatch);

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(0.9), "cancelled by the caller, not by waiting out the 1 s budget");
        Assert.Equal(new[] { "tok-y" }, await BoundAsync(s.UserId));
        Assert.DoesNotContain(_logs.Lines, l => l.Contains("budget", StringComparison.OrdinalIgnoreCase) && l.Contains("used up", StringComparison.OrdinalIgnoreCase));
    }

    [Fact(DisplayName = "Budget: devices are tried one after the other, never in parallel, and a normal notification with several fast devices is untouched by the budget")]
    public async Task FastDevices_AreAllTried_Sequentially()
    {
        var s = await SignInAsync("f");
        await BindAsync(s, "tok-a", "tok-b", "tok-c");
        var inFlight = 0;
        var maxInFlight = 0;
        var probe = new ProbeSender(() => { var n = Interlocked.Increment(ref inFlight); lock (this) maxInFlight = Math.Max(maxInFlight, n); }, () => Interlocked.Decrement(ref inFlight));
        Build(useRealFcmSender: probe);
        var again = await SignInAsync("f2");
        await BindAsync(again, "tok-a2", "tok-b2", "tok-c2");

        await DispatchAsync(again.UserId);

        Assert.Equal(3, probe.Calls);
        Assert.Equal(1, maxInFlight);
        Assert.Equal(new[] { "tok-a2", "tok-b2", "tok-c2" }, await BoundAsync(again.UserId));
    }

    private sealed class ProbeSender : IPushSender
    {
        private readonly Action _enter;
        private readonly Action _leave;
        public int Calls;
        public ProbeSender(Action enter, Action leave) { _enter = enter; _leave = leave; }

        public async Task<PushSendStatus> SendAsync(string deviceToken, PushPayload payload, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            _enter();
            await Task.Yield();
            await Task.Delay(30, ct);
            _leave();
            return PushSendStatus.Sent;
        }
    }

    // ───────────── the real FCM sender with a wrong project id: every answer is a bare 404 ─────────────

    private sealed class WrongProjectHandler : HttpMessageHandler
    {
        public int PushRequests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "token.invalid")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"fake-access\",\"expires_in\":3600}") });
            }

            Interlocked.Increment(ref PushRequests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{\"error\":{\"code\":404,\"message\":\"Requested entity was not found.\",\"status\":\"NOT_FOUND\"}}")
            });
        }
    }

    private sealed class SingleHandlerFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public SingleHandlerFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    [Fact(DisplayName = "Wrong Push:Fcm:ProjectId (every send answers a bare 404): all of the account's device tokens stay bound, two notifications in a row, and the warning names the setting")]
    public async Task WrongProjectId_RetainsEveryToken()
    {
        using var rsa = RSA.Create(2048);
        var account = JsonSerializer.Serialize(new { client_email = "fake@fake.invalid", private_key = rsa.ExportPkcs8PrivateKeyPem(), token_uri = "https://token.invalid/token" });
        var handler = new WrongProjectHandler();
        var real = new FcmPushSender(
            new SingleHandlerFactory(handler),
            Options.Create(new PushOptions { Enabled = true, ProjectId = "wrong-project", ServiceAccountJson = account }),
            new LoggerFactory(new[] { _logs }).CreateLogger<FcmPushSender>());
        Build(useRealFcmSender: real);
        var s = await SignInAsync("g");
        await BindAsync(s, "tok-p1", "tok-p2", "tok-p3");

        await DispatchAsync(s.UserId);
        await DispatchAsync(s.UserId);

        Assert.Equal(6, handler.PushRequests);
        Assert.Equal(new[] { "tok-p1", "tok-p2", "tok-p3" }, await BoundAsync(s.UserId));
        Assert.Contains(_logs.Lines, l => l.Contains("Push:Fcm:ProjectId", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Lines, l => l.Contains("tok-p", StringComparison.Ordinal) || l.Contains("PRIVATE KEY", StringComparison.Ordinal) || l.Contains("fake-access", StringComparison.Ordinal));
    }
}
