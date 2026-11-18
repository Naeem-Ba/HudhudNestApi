using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Listings;

/// <summary>
/// Listing status control (owner request 2026-11-18) over real HTTP and PostgreSQL: PATCH /api/properties/{id}/status
/// for the publisher and for the owner of the listing's office, the listing-type fit, and what search shows after.
/// </summary>
public sealed class ListingStatusControlApiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _officeOwner = null!;
    private SeededUser _agent = null!;
    private SeededUser _stranger = null!;
    private Guid _office;
    private int _gov;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await _factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());

        _officeOwner = await _factory.SeedUserAsync("lsc-boss");
        _agent = await _factory.SeedUserAsync("lsc-agent");
        _stranger = await _factory.SeedUserAsync("lsc-other");

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            _gov = (await db.Governorates.AsNoTracking().OrderBy(g => g.Id).FirstAsync()).Id;

            var office = Agency.Create($"Office {_token}", $"lsc-{_token}", _officeOwner.Id, "SY", DateTime.UtcNow);
            db.Agencies.Add(office);
            await db.SaveChangesAsync();
            _office = office.Id;

            await db.UserAccounts.Where(u => u.Id == _officeOwner.Id || u.Id == _agent.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.AgencyId, (Guid?)office.Id));
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private Task<Guid> SeedListingAsync(Guid ownerId, ListingType type, Guid? agencyId = null)
        => _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create($"Status {Guid.NewGuid():N}", "Integration test property", ownerId, type, isPublished: true);
            property.GovernorateId = _gov;
            property.ExpiresAt = DateTime.UtcNow.AddDays(20);
            if (agencyId is not null) property.SetAgency(agencyId);
            db.Properties.Add(property);
            await db.SaveChangesAsync();
            return property.Id;
        });

    private Task<Property> LoadAsync(Guid id) => _factory.InScopeAsync(async services =>
        await services.GetRequiredService<AppDbContext>().Properties.AsNoTracking().SingleAsync(p => p.Id == id));

    private Task<HttpResponseMessage> Patch(SeededUser user, Guid id, object status)
        => _factory.AuthedClient(user.AccessToken).PatchAsJsonAsync($"/api/properties/{id}/status", new { status });

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
    }

    [Fact]
    public async Task Publisher_reserves_cancels_and_sells_a_listing_for_sale()
    {
        var id = await SeedListingAsync(_agent.Id, ListingType.ForSale);

        foreach (var status in new[] { "Reserved", "Available", "Reserved", "Sold" })
            await Expect(await Patch(_agent, id, status), HttpStatusCode.OK);

        var property = await LoadAsync(id);
        Assert.Equal(PropertyStatus.Sold, property.Status);
        Assert.NotNull(property.ClosedAt);
    }

    [Fact]
    public async Task A_listing_for_sale_cannot_be_marked_Rented_and_one_for_rent_cannot_be_Sold()
    {
        var sale = await SeedListingAsync(_agent.Id, ListingType.ForSale);
        var rent = await SeedListingAsync(_agent.Id, ListingType.ForRent);

        var saleResponse = await Patch(_agent, sale, "Rented");
        await Expect(saleResponse, HttpStatusCode.Conflict);
        Assert.Contains(Property.StatusNotForListingTypeCode, await saleResponse.Content.ReadAsStringAsync());

        var rentResponse = await Patch(_agent, rent, "Sold");
        await Expect(rentResponse, HttpStatusCode.Conflict);

        await Expect(await Patch(_agent, rent, "Rented"), HttpStatusCode.OK);
        Assert.Equal(PropertyStatus.Available, (await LoadAsync(sale)).Status);
        Assert.Equal(PropertyStatus.Rented, (await LoadAsync(rent)).Status);
    }

    [Fact]
    public async Task An_undefined_status_value_is_refused_on_both_routes()
    {
        var id = await SeedListingAsync(_agent.Id, ListingType.ForSale);

        await Expect(await Patch(_agent, id, 99), HttpStatusCode.UnprocessableEntity);
        await Expect(
            await _factory.AuthedClient(_agent.AccessToken).PutAsJsonAsync($"/api/properties/{id}", new { status = 99 }),
            HttpStatusCode.UnprocessableEntity);

        Assert.Equal(PropertyStatus.Available, (await LoadAsync(id)).Status);
    }

    [Fact]
    public async Task The_office_owner_marks_an_agents_listing_sold_and_it_is_audited()
    {
        var id = await SeedListingAsync(_agent.Id, ListingType.ForSale, _office);

        await Expect(await Patch(_officeOwner, id, "Sold"), HttpStatusCode.OK);

        Assert.Equal(PropertyStatus.Sold, (await LoadAsync(id)).Status);
        var audited = await _factory.InScopeAsync(services => services.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .AnyAsync(a => a.UserId == _officeOwner.Id && a.Action == AuditActions.ListingStatusChangedByAgencyOwner));
        Assert.True(audited);
    }

    [Fact]
    public async Task Nobody_else_may_change_the_status()
    {
        var officeListing = await SeedListingAsync(_agent.Id, ListingType.ForSale, _office);
        var privateListing = await SeedListingAsync(_agent.Id, ListingType.ForSale);

        await Expect(await Patch(_stranger, officeListing, "Sold"), HttpStatusCode.Forbidden);
        await Expect(await Patch(_officeOwner, privateListing, "Sold"), HttpStatusCode.Forbidden);

        // The office owner may change the status only, not edit the listing.
        await Expect(
            await _factory.AuthedClient(_officeOwner.AccessToken).PutAsJsonAsync($"/api/properties/{officeListing}", new { title = "عنوان آخر للعقار" }),
            HttpStatusCode.Forbidden);

        Assert.Equal(PropertyStatus.Available, (await LoadAsync(officeListing)).Status);
        Assert.Equal(PropertyStatus.Available, (await LoadAsync(privateListing)).Status);
    }

    [Fact]
    public async Task The_office_owner_loses_control_once_the_agent_left()
    {
        var id = await SeedListingAsync(_agent.Id, ListingType.ForSale, _office);
        await _factory.InScopeAsync(services => services.GetRequiredService<AppDbContext>().UserAccounts
            .Where(u => u.Id == _agent.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.AgencyId, (Guid?)null)));

        await Expect(await Patch(_officeOwner, id, "Sold"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Reserved_stays_in_search_while_Sold_and_Rented_leave_it()
    {
        var reserved = await SeedListingAsync(_agent.Id, ListingType.ForSale);
        var sold = await SeedListingAsync(_agent.Id, ListingType.ForSale);
        var rented = await SeedListingAsync(_agent.Id, ListingType.ForRent);

        await Expect(await Patch(_agent, reserved, "Reserved"), HttpStatusCode.OK);
        await Expect(await Patch(_agent, sold, "Sold"), HttpStatusCode.OK);
        await Expect(await Patch(_agent, rented, "Rented"), HttpStatusCode.OK);

        var onMarket = await _factory.InScopeAsync(services => services.GetRequiredService<AppDbContext>().Properties.AsNoTracking()
            .Where(Property.OnMarket(DateTime.UtcNow))
            .Where(p => p.Id == reserved || p.Id == sold || p.Id == rented)
            .Select(p => p.Id)
            .ToListAsync());

        Assert.Equal(new[] { reserved }, onMarket);
    }
}
