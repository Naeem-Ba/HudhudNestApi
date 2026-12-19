using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Notifications.Push;

namespace HudhudNestApi.Infrastructure.Tests.Notifications;

/// <summary>
/// What the sender tells the dispatcher about each answer from Firebase. The dispatcher deletes a bound device only
/// on <see cref="PushSendStatus.InvalidToken"/>, so this mapping decides whether a transient outage can ever remove a
/// healthy device. Runs with no network: the HTTP handler is a script, the "service account" is a key made on the fly
/// (nothing here is a real credential and nothing leaves the machine).
/// </summary>
public sealed class FcmPushSenderStatusTests
{
    private const string FakeSecretToken = "fake-device-token-must-not-be-logged";

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer;
        public int PushRequests;
        public HttpStatusCode TokenEndpointStatus = HttpStatusCode.OK;

        public ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) => _answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Host == "token.invalid")
            {
                return Task.FromResult(new HttpResponseMessage(TokenEndpointStatus)
                {
                    Content = new StringContent("{\"access_token\":\"fake-access\",\"expires_in\":3600}")
                });
            }

            Interlocked.Increment(ref PushRequests);
            return Task.FromResult(_answer(request));
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public Factory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class CapturingLogger : ILogger<FcmPushSender>
    {
        public List<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Lines.Add(formatter(state, exception));
            if (exception is not null) Lines.Add(exception.ToString());
        }
    }

    private static string FakeServiceAccountJson()
    {
        using var rsa = RSA.Create(2048);
        return JsonSerializer.Serialize(new
        {
            client_email = "fake@fake.invalid",
            private_key = rsa.ExportPkcs8PrivateKeyPem(),
            token_uri = "https://token.invalid/token"
        });
    }

    private static (FcmPushSender Sender, ScriptedHandler Handler, CapturingLogger Log) Build(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var handler = new ScriptedHandler(answer);
        var log = new CapturingLogger();
        var sender = new FcmPushSender(
            new Factory(handler),
            Options.Create(new PushOptions { Enabled = true, ProjectId = "p", ServiceAccountJson = FakeServiceAccountJson() }),
            log);
        return (sender, handler, log);
    }

    private static PushPayload Payload() =>
        new("HudhudNest", "Hallo", NotificationType.NewMessage, Guid.NewGuid(), null, null);

    private static HttpResponseMessage Answer(HttpStatusCode code, string body = "{}") =>
        new(code) { Content = new StringContent(body) };

    [Fact]
    public async Task Accepted_IsSent()
    {
        var (sender, handler, _) = Build(_ => Answer(HttpStatusCode.OK));

        Assert.Equal(PushSendStatus.Sent, await sender.SendAsync(FakeSecretToken, Payload()));
        Assert.Equal(1, handler.PushRequests);
    }

    // Firebase's own table (firebase.google.com/docs/cloud-messaging/error-codes): "UNREGISTERED (404): remove the token".
    // It is the only code documented as a reason to remove one.
    [Theory(DisplayName = "UNREGISTERED is the one answer that reports InvalidToken (the dispatcher deletes on it)")]
    [InlineData(404, "{\"error\":{\"code\":404,\"status\":\"NOT_FOUND\",\"details\":[{\"@type\":\"type.googleapis.com/google.firebase.fcm.v1.FcmError\",\"errorCode\":\"UNREGISTERED\"}]}}")]
    [InlineData(400, "{\"error\":{\"details\":[{\"errorCode\":\"UNREGISTERED\"}]}}")]
    public async Task Unregistered_IsInvalidToken(int status, string body)
    {
        var (sender, _, _) = Build(_ => Answer((HttpStatusCode)status, body));

        Assert.Equal(PushSendStatus.InvalidToken, await sender.SendAsync(FakeSecretToken, Payload()));
    }

    // Firebase: "INVALID_ARGUMENT (400): ... bad registration token, wrong package name, message too big, reserved data keys,
    // invalid TTL ... Don't remove the token for this error alone." A payload problem must never delete a healthy device.
    [Theory(DisplayName = "INVALID_ARGUMENT (token OR payload problem) and SENDER_ID_MISMATCH never report InvalidToken")]
    [InlineData(400, "{\"error\":{\"status\":\"INVALID_ARGUMENT\",\"message\":\"The registration token is not a valid FCM registration token\"}}")]
    [InlineData(400, "{\"error\":{\"status\":\"INVALID_ARGUMENT\",\"message\":\"Request contains an invalid argument: message too big\"}}")]
    [InlineData(400, "{\"error\":{\"status\":\"INVALID_ARGUMENT\",\"details\":[{\"errorCode\":\"INVALID_ARGUMENT\"}]}}")]
    [InlineData(403, "{\"error\":{\"status\":\"PERMISSION_DENIED\",\"details\":[{\"errorCode\":\"SENDER_ID_MISMATCH\"}]}}")]
    public async Task InvalidArgument_IsNotEnoughToDeleteAToken(int status, string body)
    {
        var (sender, _, _) = Build(_ => Answer((HttpStatusCode)status, body));

        Assert.Equal(PushSendStatus.Failed, await sender.SendAsync(FakeSecretToken, Payload()));
    }

    // POLICY TO CONFIRM (audit item F-FCM-1). Today ANY 404 is InvalidToken, whether or not the body says UNREGISTERED.
    // Firebase documents UNREGISTERED alone as the reason to remove a token; a 404 for another reason (for example a wrong
    // project id in Push:Fcm:ProjectId, which makes every send a 404) would delete every user's device. This test pins the
    // current behaviour so the decision is visible; when the policy is tightened it must change to expect Failed.
    [Fact(DisplayName = "POLICY (needs a decision): a bare 404 without UNREGISTERED is reported as InvalidToken today")]
    public async Task Policy_BareNotFound_IsInvalidToken_Today()
    {
        var (sender, _, _) = Build(_ => Answer(HttpStatusCode.NotFound, "{\"error\":{\"status\":\"NOT_FOUND\",\"message\":\"Requested entity was not found.\"}}"));

        Assert.Equal(PushSendStatus.InvalidToken, await sender.SendAsync(FakeSecretToken, Payload()));
    }

    [Theory(DisplayName = "A transient or server-side failure is Failed, never InvalidToken, so no healthy device is removed")]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    [InlineData(401)] // UNAUTHENTICATED / THIRD_PARTY_AUTH_ERROR
    [InlineData(403)] // PERMISSION_DENIED
    public async Task Transient_IsFailed_NotInvalid(int status)
    {
        var (sender, _, _) = Build(_ => Answer((HttpStatusCode)status, "{\"error\":{\"status\":\"UNAVAILABLE\"}}"));

        Assert.Equal(PushSendStatus.Failed, await sender.SendAsync(FakeSecretToken, Payload()));
    }

    [Fact]
    public async Task ADroppedConnection_IsFailed_NotInvalid()
    {
        var (sender, _, _) = Build(_ => throw new HttpRequestException("connection reset"));

        Assert.Equal(PushSendStatus.Failed, await sender.SendAsync(FakeSecretToken, Payload()));
    }

    [Fact]
    public async Task ATimeout_IsFailed_NotInvalid()
    {
        var (sender, _, _) = Build(_ => throw new TaskCanceledException("timed out"));

        Assert.Equal(PushSendStatus.Failed, await sender.SendAsync(FakeSecretToken, Payload()));
    }

    [Fact]
    public async Task ARejectedOAuthExchange_IsFailed_AndNoPushIsAttempted()
    {
        var (sender, handler, _) = Build(_ => Answer(HttpStatusCode.OK));
        handler.TokenEndpointStatus = HttpStatusCode.Unauthorized;

        Assert.Equal(PushSendStatus.Failed, await sender.SendAsync(FakeSecretToken, Payload()));
        Assert.Equal(0, handler.PushRequests);
    }

    [Theory(DisplayName = "The device token and the answer's body never reach the logs, on any failure answer")]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task TheDeviceToken_NeverReachesTheLogs_OnAnyFailure(int status)
    {
        var (sender, _, log) = Build(_ => Answer((HttpStatusCode)status, "echo " + FakeSecretToken));

        await sender.SendAsync(FakeSecretToken, Payload());

        Assert.NotEmpty(log.Lines);
        Assert.DoesNotContain(log.Lines, l => l.Contains(FakeSecretToken, StringComparison.Ordinal));
    }
}
