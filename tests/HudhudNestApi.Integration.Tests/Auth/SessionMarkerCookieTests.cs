using Microsoft.AspNetCore.Http;
using HudhudNestApi.Security.Auth;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// UI performance audit 2026-11-17: the web app reads a secret-free "hn_session" marker to skip the start-up refresh
/// call for visitors with no session. It must travel with the refresh cookie (set together, cleared together), be
/// readable by the page (not HttpOnly, Path=/), and never carry the token.
/// </summary>
public sealed class SessionMarkerCookieTests
{
    private static string[] SetCookies(HttpContext context) => context.Response.Headers.SetCookie.Select(v => v ?? string.Empty).ToArray();

    [Fact(DisplayName = "Attach sets a readable session marker next to the HttpOnly refresh cookie")]
    public void Attach_SetsReadableMarker()
    {
        var context = new DefaultHttpContext();
        RefreshTokenCookie.Attach(context.Response, "secret-refresh-value", 30);
        var cookies = SetCookies(context);

        var refresh = Assert.Single(cookies, c => c.StartsWith("refresh_token=", StringComparison.Ordinal));
        Assert.Contains("httponly", refresh, StringComparison.OrdinalIgnoreCase);

        var marker = Assert.Single(cookies, c => c.StartsWith(RefreshTokenCookie.MarkerName + "=", StringComparison.Ordinal));
        Assert.StartsWith("hn_session=1;", marker, StringComparison.Ordinal);
        Assert.DoesNotContain("httponly", marker, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-refresh-value", marker, StringComparison.Ordinal);
        Assert.Contains("path=/;", marker + ";", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", marker, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=", marker, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "Clear removes the session marker together with the refresh cookie")]
    public void Clear_RemovesMarker()
    {
        var context = new DefaultHttpContext();
        RefreshTokenCookie.Clear(context.Response);
        var cookies = SetCookies(context);

        Assert.Single(cookies, c => c.StartsWith("refresh_token=;", StringComparison.Ordinal));
        var marker = Assert.Single(cookies, c => c.StartsWith(RefreshTokenCookie.MarkerName + "=", StringComparison.Ordinal));
        Assert.Contains("expires=Thu, 01 Jan 1970", marker, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", marker, StringComparison.OrdinalIgnoreCase);
    }
}
