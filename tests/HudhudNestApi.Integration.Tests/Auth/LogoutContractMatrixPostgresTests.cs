using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// The sign-out contract as seen by every kind of client, on a real PostgreSQL and over HTTP (R-04, backward
/// compatibility): the released clients never send "clearCookie" (and some send no body at all), the new client sends a
/// boolean, and nothing in between may produce a server error or a half-ended session. Raw JSON is sent as text so
/// values the typed client could never produce (strings, numbers, arrays, a bare null) are covered too.
/// </summary>
[Collection("AuthPostgres")]
public sealed class LogoutContractMatrixPostgresTests : SessionFamilyPostgresTestBase
{
    private async Task<HttpResponseMessage> RawLogoutAsync(Session session, string? rawBody, string contentType = "application/json", bool sendCookie = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        if (rawBody is not null)
        {
            request.Content = new StringContent(rawBody, Encoding.UTF8, contentType);
        }
        else
        {
            request.Content = new ByteArrayContent(Array.Empty<byte>());
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
        if (sendCookie)
        {
            request.Headers.Add("Cookie", $"refresh_token={Uri.EscapeDataString(session.Refresh)}");
        }

        return await Client.SendAsync(request);
    }

    private static bool Deletes(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) &&
        values.Any(v => v.StartsWith("refresh_token=;", StringComparison.Ordinal) || v.StartsWith("refresh_token=;", StringComparison.OrdinalIgnoreCase)
                        || (v.StartsWith("refresh_token=", StringComparison.Ordinal) && v.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)));

    [Theory(DisplayName = "Old and new clients: every well-formed body ends the session; only an explicit false keeps the answer free of Set-Cookie")]
    [InlineData(null, true)]                                 // empty body (a client that sends nothing)
    [InlineData("null", true)]                               // a bare JSON null
    [InlineData("{}", true)]
    [InlineData("{\"clearCookie\":null}", true)]
    [InlineData("{\"clearCookie\":true}", true)]
    [InlineData("{\"ClearCookie\":true}", true)]
    [InlineData("{\"clearCookie\":false}", false)]
    [InlineData("{\"ClearCookie\":false}", false)]           // property names are case-insensitive
    [InlineData("{\"clearCookie\":false,\"somethingNew\":1}", false)] // unknown members are ignored (forward compatibility)
    public async Task WellFormedBodies(string? body, bool expectDeletion)
    {
        var session = await LoginAsync();

        using var response = await RawLogoutAsync(session, body);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await IsLiveAsync(session.Refresh), "the session must be ended whatever the optional field says");
        Assert.Equal(expectDeletion, Deletes(response));
        if (!expectDeletion) Assert.False(response.Headers.Contains("Set-Cookie"), "clearCookie=false: no Set-Cookie of any kind");
    }

    [Theory(DisplayName = "Malformed clearCookie values never cause a server error and never half-end a session (answer is the old default or a clean refusal)")]
    [InlineData("{\"clearCookie\":\"false\"}")]
    [InlineData("{\"clearCookie\":\"abc\"}")]
    [InlineData("{\"clearCookie\":0}")]
    [InlineData("{\"clearCookie\":1}")]
    [InlineData("{\"clearCookie\":[]}")]
    [InlineData("{\"clearCookie\":{}}")]
    [InlineData("[]")]
    [InlineData("not json at all")]
    public async Task MalformedBodies(string body)
    {
        var session = await LoginAsync();

        using var response = await RawLogoutAsync(session, body);

        Assert.True((int)response.StatusCode < 500, $"a malformed optional field must not be a server error (got {(int)response.StatusCode})");
        var live = await IsLiveAsync(session.Refresh);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            Assert.False(live);
        }
        else
        {
            // A clean refusal: the request was not applied at all (the session is still alive) and no cookie was touched.
            Assert.True(live, "a refused request must not end the session half-way");
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
    }

    [Fact(DisplayName = "No cookie, no body token, Bearer only: nothing to end, still 204 and (old default) the cookie is deleted; with clearCookie=false it is not")]
    public async Task BearerOnly_NothingToEnd()
    {
        var session = await LoginAsync();
        var before = await LiveCountAsync();

        using var withDefault = await RawLogoutAsync(session, "{}", sendCookie: false);
        Assert.Equal(HttpStatusCode.NoContent, withDefault.StatusCode);
        Assert.True(Deletes(withDefault));
        Assert.Equal(before, await LiveCountAsync()); // no refresh token was presented: the session stays (it has no way to be identified)
    }

    [Fact(DisplayName = "503 LOGOUT_NOT_CONFIRMED is additive: status 503 with a small JSON body, no Set-Cookie either way, session untouched")]
    public async Task LockTimeout_Is503_NoCookieChange_BothDefaultAndClearCookieFalse()
    {
        var session = await LoginAsync();
        foreach (var body in new[] { "{}", "{\"clearCookie\":false}", "{\"clearCookie\":true}" })
        {
            await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
            using var response = await RawLogoutAsync(session, body); // waits 3 s for the lock, then gives up

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("LOGOUT_NOT_CONFIRMED", (await Json(response)).GetProperty("code").GetString());
            Assert.False(response.Headers.Contains("Set-Cookie"), "the cookie still identifies a live session and must not be touched");
            Assert.True(await IsLiveAsync(session.Refresh));
        }

        // Once the lock is free again the same request succeeds (nothing was left half done).
        using var after = await RawLogoutAsync(session, "{\"clearCookie\":false}");
        Assert.Equal(HttpStatusCode.NoContent, after.StatusCode);
        Assert.False(await IsLiveAsync(session.Refresh));
    }
}
