using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Compliance;

/// <summary>
/// Legal holds over real HTTP and PostgreSQL (the admin screen's contract): place, list, release, admin only, and an
/// unknown account is a 422 rather than a database error.
/// </summary>
public sealed class AdminLegalHoldsApiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private SeededUser _admin = null!;
    private SeededUser _user = null!;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _admin = await _factory.SeedUserAsync("lh-admin", RoleNames.Admin);
        _user = await _factory.SeedUserAsync("lh-user");
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task Place_list_and_release()
    {
        var admin = _factory.AuthedClient(_admin.AccessToken);

        var placed = await Json(await admin.PostAsJsonAsync("/api/admin/legal-holds", new { userAccountId = _user.Id, reason = "Court request 12/2026" }));
        var holdId = placed.GetProperty("id").GetGuid();
        Assert.True(placed.GetProperty("isActive").GetBoolean());

        var active = await Json(await admin.GetAsync($"/api/admin/legal-holds?userAccountId={_user.Id}"));
        Assert.Contains(active.EnumerateArray(), h => h.GetProperty("id").GetGuid() == holdId);

        var released = await Json(await admin.PostAsync($"/api/admin/legal-holds/{holdId}/release", null));
        Assert.False(released.GetProperty("isActive").GetBoolean());

        var activeAfter = await Json(await admin.GetAsync($"/api/admin/legal-holds?userAccountId={_user.Id}"));
        Assert.DoesNotContain(activeAfter.EnumerateArray(), h => h.GetProperty("id").GetGuid() == holdId);

        var all = await Json(await admin.GetAsync($"/api/admin/legal-holds?userAccountId={_user.Id}&activeOnly=false"));
        Assert.Contains(all.EnumerateArray(), h => h.GetProperty("id").GetGuid() == holdId);
    }

    [Fact]
    public async Task An_unknown_account_is_422()
    {
        var admin = _factory.AuthedClient(_admin.AccessToken);

        var body = await Json(
            await admin.PostAsJsonAsync("/api/admin/legal-holds", new { userAccountId = Guid.NewGuid(), reason = "x" }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Contains("UserAccountId", body.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_regular_user_is_refused()
    {
        var user = _factory.AuthedClient(_user.AccessToken);

        var response = await user.GetAsync("/api/admin/legal-holds");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
