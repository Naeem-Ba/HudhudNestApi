using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Investment audit 2026-12-01 (INV-01). The public investment detail used to return the exact coordinates of a
/// property whose owner had hidden the exact spot; every other public output already snaps them to a grid cell.
/// </summary>
[Trait("Feature", "Investments")]
[Trait("Category", "LocationPrivacy")]
public sealed class InvestmentLocationPrivacyTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private const decimal ExactLat = 33.513456m;
    private const decimal ExactLng = 36.276543m;

    private readonly InvestmentApiTestFactory _factory;

    public InvestmentLocationPrivacyTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private Task<Guid> SeedPropertyAsync(Guid ownerId, bool hideExactLocation, bool office = true) =>
        _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create($"Loc {Guid.NewGuid():N}", "Integration test property", ownerId, ListingType.ForSale);
            property.Latitude = ExactLat;
            property.Longitude = ExactLng;
            property.HideExactLocation = hideExactLocation;
            // S-10: only an office listing may keep its exact spot public; an individual's never does.
            if (office)
            {
                var slug = $"loc-{Guid.NewGuid():N}"[..16];
                var agency = HudhudNestApi.Domain.Agencies.Entities.Agency.Create($"Loc {slug}", slug, ownerId, "SY", DateTime.UtcNow);
                db.Agencies.Add(agency);
                await db.SaveChangesAsync();
                property.SetAgency(agency.Id);
            }
            db.Properties.Add(property);
            await db.SaveChangesAsync();
            return property.Id;
        });

    private static (decimal Lat, decimal Lng) ReadCoordinates(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return (doc.RootElement.GetProperty("propertyLatitude").GetDecimal(),
                doc.RootElement.GetProperty("propertyLongitude").GetDecimal());
    }

    [Fact(DisplayName = "Hidden exact location: the public investment detail returns the approximate point, never the exact one")]
    public async Task HiddenExactLocation_PublicDetail_IsApproximate()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await SeedPropertyAsync(admin.Id, hideExactLocation: true);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);

        var response = await _factory.AuthedClient().GetAsync($"/api/investments/projects/{projectId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var (lat, lng) = ReadCoordinates(await response.Content.ReadAsStringAsync());
        Assert.Equal(LocationPrivacy.Approximate(ExactLat), lat);
        Assert.Equal(LocationPrivacy.Approximate(ExactLng), lng);
        Assert.NotEqual(ExactLat, lat);
        Assert.NotEqual(ExactLng, lng);
    }

    [Fact(DisplayName = "Exact location left visible: the public investment detail is unchanged")]
    public async Task VisibleExactLocation_PublicDetail_IsExact()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await SeedPropertyAsync(admin.Id, hideExactLocation: false);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);

        var response = await _factory.AuthedClient().GetAsync($"/api/investments/projects/{projectId}");
        var (lat, lng) = ReadCoordinates(await response.Content.ReadAsStringAsync());

        Assert.Equal(ExactLat, lat);
        Assert.Equal(ExactLng, lng);
    }

    [Fact(DisplayName = "Individual's property without the hide flag: the public investment detail is approximate too (S-10)")]
    public async Task IndividualProperty_PublicDetail_IsApproximate()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await SeedPropertyAsync(admin.Id, hideExactLocation: false, office: false);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);

        var response = await _factory.AuthedClient().GetAsync($"/api/investments/projects/{projectId}");
        var (lat, lng) = ReadCoordinates(await response.Content.ReadAsStringAsync());
        Assert.Equal(LocationPrivacy.Approximate(ExactLat), lat);
        Assert.Equal(LocationPrivacy.Approximate(ExactLng), lng);
    }

    [Fact(DisplayName = "Hidden exact location: the admin review still shows the exact pin")]
    public async Task HiddenExactLocation_AdminReview_KeepsExactPin()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await SeedPropertyAsync(admin.Id, hideExactLocation: true);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);

        var response = await _factory.AuthedClient(admin.AccessToken).GetAsync($"/api/admin/investments/projects/{projectId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var project = doc.RootElement.GetProperty("project");
        Assert.Equal(ExactLat, project.GetProperty("propertyLatitude").GetDecimal());
        Assert.Equal(ExactLng, project.GetProperty("propertyLongitude").GetDecimal());
    }
}
