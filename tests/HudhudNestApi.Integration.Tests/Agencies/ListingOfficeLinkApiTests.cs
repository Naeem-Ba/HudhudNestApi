using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Agencies;

/// <summary>
/// Offices directory P4 part 2 over real HTTP and PostgreSQL: a listing handled from a branch of its own office (and
/// never another office's), and a member publishing their own older listings under the office they belong to now,
/// inside the office's pooled quota.
/// </summary>
public sealed class ListingOfficeLinkApiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _owner = null!;
    private SeededUser _member = null!;
    private SeededUser _otherOwner = null!;
    private SeededUser _independent = null!;

    private Guid _office, _otherOffice;
    private Guid _branchA, _branchB, _otherBranch;
    private int _gov, _propertyTypeId;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await _factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());

        var admin = await _factory.SeedUserAsync("lo-admin", RoleNames.Admin);
        _owner = await _factory.SeedUserAsync("lo-owner");
        _member = await _factory.SeedUserAsync("lo-member");
        _otherOwner = await _factory.SeedUserAsync("lo-other");
        _independent = await _factory.SeedUserAsync("lo-indep");

        var adminClient = _factory.AuthedClient(admin.AccessToken);
        foreach (var user in new[] { _owner, _member, _otherOwner, _independent })
        {
            var activate = await adminClient.PostAsJsonAsync(
                $"/api/admin/users/{user.Id}/subscription/activate", new { tier = "basic", durationDays = 30 });
            Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        }

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            _gov = (await db.Governorates.AsNoTracking().OrderBy(g => g.Id).FirstAsync()).Id;
            _propertyTypeId = (await db.PropertyTypes.AsNoTracking().OrderBy(t => t.Id).FirstAsync()).Id;

            var office = Agency.Create($"Office {_token}", $"lo-{_token}", _owner.Id, "SY", now);
            var other = Agency.Create($"Other {_token}", $"lo-other-{_token}", _otherOwner.Id, "SY", now);
            db.Agencies.AddRange(office, other);
            await db.SaveChangesAsync();
            (_office, _otherOffice) = (office.Id, other.Id);

            var a = AgencyBranch.Create(office.Id, "Mezzeh", _gov, null, null, "Mezzeh highway", null, null, null, true, now);
            var b = AgencyBranch.Create(office.Id, "Malki", _gov, null, null, null, null, null, null, false, now);
            var o = AgencyBranch.Create(other.Id, "Elsewhere", _gov, null, null, null, null, null, null, true, now);
            db.AgencyBranches.AddRange(a, b, o);
            await db.SaveChangesAsync();
            (_branchA, _branchB, _otherBranch) = (a.Id, b.Id, o.Id);

            await db.UserAccounts.Where(u => u.Id == _owner.Id || u.Id == _member.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.AgencyId, (Guid?)office.Id));
            await db.UserAccounts.Where(u => u.Id == _otherOwner.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.AgencyId, (Guid?)other.Id));
        });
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

    private static string? FirstCode(JsonElement body, string field)
        => body.GetProperty("errorCodes").GetProperty(field)[0].GetString();

    private Task<HttpResponseMessage> CreateAsync(SeededUser user, Guid? branchId)
        => _factory.AuthedClient(user.AccessToken).PostAsJsonAsync("/api/properties", new
        {
            title = "شقة للبيع في دمشق",
            description = "وصف كامل وتفصيلي لهذا العقار يشرح مساحته وموقعه بدقة",
            listingType = "ForSale",
            street = "",
            city = "",
            countryCode = "SY",
            governorateId = _gov,
            propertyTypeId = _propertyTypeId,
            purchasePrice = 250000m,
            currencyCode = "USD",
            rooms = 3,
            area = 120m,
            heatingType = "Central",
            legalStatus = "GreenDeed",
            agencyBranchId = branchId,
        });

    /// <summary>A listing that exists from before the owner joined the office: no office attribution.</summary>
    private Task<Guid> SeedOlderListingAsync(Guid ownerId, PropertyStatus? status = null, Guid? agencyId = null)
        => _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create($"Older {Guid.NewGuid():N}", "Integration test property", ownerId, ListingType.ForSale);
            property.GovernorateId = _gov;
            if (agencyId is not null) property.SetAgency(agencyId);
            db.Properties.Add(property);
            await db.SaveChangesAsync();
            if (status is { } s)
                await db.Properties.Where(p => p.Id == property.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, s));
            return property.Id;
        });

    private Task<Property> LoadAsync(Guid id) => _factory.InScopeAsync(async services =>
        await services.GetRequiredService<AppDbContext>().Properties.AsNoTracking().SingleAsync(p => p.Id == id));

    private Task<HttpResponseMessage> PutBranch(SeededUser user, Guid propertyId, Guid? branchId)
        => _factory.AuthedClient(user.AccessToken).PutAsJsonAsync($"/api/properties/{propertyId}/branch", new { branchId });

    private Task<HttpResponseMessage> Link(SeededUser user, Guid propertyId, Guid? branchId = null)
        => _factory.AuthedClient(user.AccessToken).PostAsJsonAsync($"/api/properties/{propertyId}/office", new { branchId });

    [Fact]
    public async Task A_member_publishes_a_listing_from_a_branch_and_the_public_page_names_it()
    {
        var created = await Json(await CreateAsync(_member, _branchA), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        var stored = await LoadAsync(id);
        Assert.Equal(_office, stored.AgencyId);
        Assert.Equal(_branchA, stored.AgencyBranchId);

        var page = await Json(await _factory.CreateClient().GetAsync($"/api/properties/{id}"));
        Assert.Equal(_branchA, page.GetProperty("agencyBranchId").GetGuid());
        Assert.Equal("Mezzeh", page.GetProperty("agencyBranchName").GetString());
        Assert.Equal("Mezzeh highway", page.GetProperty("agencyBranchAddress").GetString());
    }

    [Fact]
    public async Task Another_offices_branch_is_refused_at_creation_and_nothing_is_saved()
    {
        var before = await _factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Properties.CountAsync(p => p.OwnerId == _member.Id));

        var body = await Json(await CreateAsync(_member, _otherBranch), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("LISTING_BRANCH_INVALID", FirstCode(body, "AgencyBranchId"));

        var unknown = await Json(await CreateAsync(_member, Guid.NewGuid()), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("LISTING_BRANCH_INVALID", FirstCode(unknown, "AgencyBranchId"));

        var after = await _factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Properties.CountAsync(p => p.OwnerId == _member.Id));
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Someone_outside_any_office_cannot_choose_a_branch()
    {
        var body = await Json(await CreateAsync(_independent, _branchA), HttpStatusCode.Conflict);
        Assert.Contains("LISTING_NO_OFFICE", body.ToString());
    }

    [Fact]
    public async Task The_owner_of_a_listing_moves_it_between_branches_and_clears_it()
    {
        var id = (await Json(await CreateAsync(_member, null), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Null((await LoadAsync(id)).AgencyBranchId);

        await Json(await PutBranch(_member, id, _branchB), HttpStatusCode.NoContent);
        Assert.Equal(_branchB, (await LoadAsync(id)).AgencyBranchId);

        var foreign = await Json(await PutBranch(_member, id, _otherBranch), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("LISTING_BRANCH_INVALID", FirstCode(foreign, "AgencyBranchId"));
        Assert.Equal(_branchB, (await LoadAsync(id)).AgencyBranchId);

        // Not the listing's owner, even the office owner: forbidden.
        await Json(await PutBranch(_owner, id, _branchA), HttpStatusCode.Forbidden);

        await Json(await PutBranch(_member, id, null), HttpStatusCode.NoContent);
        Assert.Null((await LoadAsync(id)).AgencyBranchId);
    }

    [Fact]
    public async Task A_listing_without_an_office_cannot_get_a_branch()
    {
        var id = await SeedOlderListingAsync(_member.Id);
        var body = await Json(await PutBranch(_member, id, _branchA), HttpStatusCode.Conflict);
        Assert.Contains("LISTING_NO_OFFICE", body.ToString());
    }

    [Fact]
    public async Task A_removed_branch_is_no_longer_shown_on_the_listing()
    {
        var id = (await Json(await CreateAsync(_member, _branchB), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        await Json(await _factory.AuthedClient(_owner.AccessToken).DeleteAsync($"/api/agencies/{_office}/branches/{_branchB}"));

        var page = await Json(await _factory.CreateClient().GetAsync($"/api/properties/{id}"));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("agencyBranchId").ValueKind);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("agencyBranchName").ValueKind);

        // And it cannot be chosen again.
        var body = await Json(await PutBranch(_member, id, _branchB), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("LISTING_BRANCH_INVALID", FirstCode(body, "AgencyBranchId"));
    }

    [Fact]
    public async Task A_member_links_an_older_listing_to_the_office_and_it_shows_on_the_office_page()
    {
        var id = await SeedOlderListingAsync(_member.Id);

        await Json(await Link(_member, id, _branchA), HttpStatusCode.NoContent);
        var stored = await LoadAsync(id);
        Assert.Equal(_office, stored.AgencyId);
        Assert.Equal(_branchA, stored.AgencyBranchId);

        var list = await Json(await _factory.CreateClient().GetAsync($"/api/properties?agencyId={_office}&pageSize=50"));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), p => p.GetProperty("id").GetGuid() == id);

        // Repeating it is harmless.
        await Json(await Link(_member, id), HttpStatusCode.NoContent);
        Assert.Equal(_branchA, (await LoadAsync(id)).AgencyBranchId);
    }

    [Fact]
    public async Task Only_the_listings_owner_can_link_it_and_only_to_their_own_office()
    {
        var id = await SeedOlderListingAsync(_member.Id);

        await Json(await Link(_owner, id), HttpStatusCode.Forbidden);
        await Json(await Link(_otherOwner, id), HttpStatusCode.Forbidden);
        Assert.Null((await LoadAsync(id)).AgencyId);

        // A branch of another office is refused, and nothing is linked.
        var body = await Json(await Link(_member, id, _otherBranch), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("LISTING_BRANCH_INVALID", FirstCode(body, "AgencyBranchId"));
        Assert.Null((await LoadAsync(id)).AgencyId);
    }

    [Fact]
    public async Task A_listing_of_another_office_stays_where_it_was_published()
    {
        var id = await SeedOlderListingAsync(_member.Id, agencyId: _otherOffice);
        var body = await Json(await Link(_member, id), HttpStatusCode.Conflict);
        Assert.Contains("LISTING_ALREADY_LINKED_TO_OFFICE", body.ToString());
        Assert.Equal(_otherOffice, (await LoadAsync(id)).AgencyId);
    }

    [Fact]
    public async Task Someone_outside_any_office_has_nothing_to_link_to()
    {
        var id = await SeedOlderListingAsync(_independent.Id);
        var body = await Json(await Link(_independent, id), HttpStatusCode.Conflict);
        Assert.Contains("LISTING_NOT_OFFICE_MEMBER", body.ToString());
    }

    [Fact]
    public async Task An_active_listing_needs_a_free_seat_in_the_office_quota_but_a_sold_one_does_not()
    {
        // The office owner drops to the smallest plan, and the office already fills it.
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var smallest = await db.Plans.AsNoTracking().Where(p => p.ListingLimit != null).OrderBy(p => p.ListingLimit).FirstAsync();
            await db.UserAccounts.Where(u => u.Id == _owner.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.PlanId, (Guid?)smallest.Id));
            var active = await db.Properties.CountAsync(p => p.AgencyId == _office
                && p.Status != PropertyStatus.Sold && p.Status != PropertyStatus.Rented && p.Status != PropertyStatus.Expired);
            for (var i = active; i < smallest.ListingLimit; i++)
                await SeedOlderListingAsync(_owner.Id, agencyId: _office);
        });

        var activeId = await SeedOlderListingAsync(_member.Id);
        var refused = await Json(await Link(_member, activeId), HttpStatusCode.Conflict);
        Assert.Contains("QUOTA", refused.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Null((await LoadAsync(activeId)).AgencyId);

        var soldId = await SeedOlderListingAsync(_member.Id, PropertyStatus.Sold);
        await Json(await Link(_member, soldId), HttpStatusCode.NoContent);
        Assert.Equal(_office, (await LoadAsync(soldId)).AgencyId);
    }

    [Fact]
    public async Task A_former_member_can_clear_but_not_change_the_branch()
    {
        var id = (await Json(await CreateAsync(_member, _branchA), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        await _factory.InScopeAsync(services => services.GetRequiredService<AppDbContext>().UserAccounts
            .Where(u => u.Id == _member.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.AgencyId, (Guid?)null)));

        var body = await Json(await PutBranch(_member, id, _branchB), HttpStatusCode.Forbidden);
        Assert.Contains("LISTING_NOT_OFFICE_MEMBER", body.ToString());

        await Json(await PutBranch(_member, id, null), HttpStatusCode.NoContent);
        var stored = await LoadAsync(id);
        Assert.Null(stored.AgencyBranchId);
        Assert.Equal(_office, stored.AgencyId);
    }
}
