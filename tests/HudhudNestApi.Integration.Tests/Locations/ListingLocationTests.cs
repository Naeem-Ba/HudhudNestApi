using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Listings.Commands.CreateProperty;
using HudhudNestApi.Application.Listings.Commands.UpdateProperty;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>
/// The success criterion of the location work, on a real database: a user can publish a listing knowing only the
/// governorate, can pin a street, and old clients that only send the original ids keep working.
/// </summary>
public sealed class ListingLocationTests : LocationTestBase
{
    private int _propertyTypeId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _propertyTypeId = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();

            // A listing needs a chosen plan; the test factory empties the plans, so seed them like production does.
            await HudhudNestApi.Infrastructure.Persistence.Seeds.PlansSeed.SeedAsync(db);
            var plan = await db.Plans.OrderBy(x => x.ListingLimit == null ? 0 : 1).ThenByDescending(x => x.ListingLimit).FirstAsync();
            var account = await db.UserAccounts.SingleAsync(a => a.Id == Member.Id);
            account.SelectPlan(plan.Id, DateTime.UtcNow);

            var type = PropertyType.Create("apartment", "شقة", "Apartment", "Residential");
            db.PropertyTypes.Add(type);
            await db.SaveChangesAsync();
            return type.Id;
        });
    }

    private Task<Guid> CreateAsync(
        string street = "", string city = "", int? locationId = null, int? governorateId = null, int? districtId = null,
        int? neighborhoodId = null, string? districtText = null, decimal? lat = null, decimal? lng = null) =>
        InScope(sp => sp.GetRequiredService<ISender>().Send(new CreatePropertyCommand(
            Member.Id, "شقة للبيع", "وصف كامل وتفصيلي لهذا العقار يشرح مساحته وموقعه بدقة",
            ListingType.ForSale, street, city, null, "SY", null,
            governorateId, districtId, districtText, neighborhoodId, null, _propertyTypeId, lat, lng,
            null, null, 250000m, null, null, "USD", 3, 120m, 2, true, true, false, HeatingType.Central, null, null,
            LegalStatus: LegalStatusType.GreenDeed, LocationId: locationId)));

    private Task<Property> LoadAsync(Guid id) => InScope(async sp =>
        await sp.GetRequiredService<AppDbContext>().Properties.AsNoTracking().SingleAsync(p => p.Id == id));

    [Fact(DisplayName = "Success criterion: only the governorate is needed - no street, no district, no exact area name")]
    public async Task GovernorateOnlyListingIsAccepted()
    {
        var id = await CreateAsync(locationId: W.DamascusGov);
        var p = await LoadAsync(id);

        Assert.Equal(W.DamascusGov, p.LocationId);
        Assert.NotNull(p.GovernorateId);
        Assert.Null(p.DistrictId);
        Assert.False(string.IsNullOrWhiteSpace(p.City)); // never empty: falls back to the governorate name
    }

    [Fact(DisplayName = "City level only, then district level, then neighborhood: every level is optional below the governorate")]
    public async Task EveryIntermediateLevelCanBeSkippedOrChosen()
    {
        var city = await LoadAsync(await CreateAsync(locationId: W.DamascusCity));
        Assert.Equal(W.DamascusCity, city.LocationId);
        Assert.Null(city.DistrictId);

        var neighborhood = await LoadAsync(await CreateAsync(locationId: W.VillatNeighborhood));
        Assert.Equal(W.VillatNeighborhood, neighborhood.LocationId);
        Assert.NotNull(neighborhood.GovernorateId);
        Assert.NotNull(neighborhood.DistrictId);
        Assert.NotNull(neighborhood.NeighborhoodId);
        Assert.Equal(city.GovernorateId, neighborhood.GovernorateId);
    }

    [Fact(DisplayName = "A street from the catalog is stored as the place, its name fills the address, and exact coordinates stay separate")]
    public async Task StreetLevelListing()
    {
        var street = (await Post(AdminClient, "/api/admin/locations",
            new { type = "Street", parentLocationId = W.VillatNeighborhood, nameAr = "شارع الأمين", nameEn = "Al-Amin Street" })).GetProperty("id").GetInt32();

        var p = await LoadAsync(await CreateAsync(locationId: street, lat: 33.5012m, lng: 36.2701m));

        Assert.Equal(street, p.LocationId);
        Assert.Equal(33.5012m, p.Latitude);
        Assert.Equal(36.2701m, p.Longitude);
        Assert.Contains("شارع الأمين", p.Street);
        Assert.NotNull(p.NeighborhoodId);
    }

    [Fact(DisplayName = "A listing can be published with a typed street the catalog does not know")]
    public async Task TypedStreetIsKept()
    {
        var p = await LoadAsync(await CreateAsync(street: "شارع لا يعرفه أحد", locationId: W.MazzehDistrict));
        Assert.Equal("شارع لا يعرفه أحد", p.Street);
        Assert.Equal(W.MazzehDistrict, p.LocationId);
    }

    [Fact(DisplayName = "Old clients that only send the original ids still work and get linked to the catalog")]
    public async Task LegacyIdsAreLinked()
    {
        var (g, d, n) = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var village = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == W.VillatNeighborhood);
            return (village.LegacyGovernorateId ?? (await db.Locations.AsNoTracking().SingleAsync(l => l.Id == W.DamascusGov)).LegacyGovernorateId,
                    (await db.Locations.AsNoTracking().SingleAsync(l => l.Id == W.MazzehDistrict)).LegacyDistrictId,
                    village.LegacyNeighborhoodId);
        });
        Assert.NotNull(g); Assert.NotNull(d); Assert.NotNull(n);

        var p = await LoadAsync(await CreateAsync(street: "شارع قديم", city: "دمشق", governorateId: g, districtId: d, neighborhoodId: n));
        Assert.Equal(W.VillatNeighborhood, p.LocationId);
        Assert.Equal(g, p.GovernorateId);

        // Governorate only, the way the oldest clients send it.
        var gOnly = await LoadAsync(await CreateAsync(street: "شارع قديم", city: "دمشق", governorateId: g));
        Assert.Equal(W.DamascusGov, gOnly.LocationId);
    }

    [Fact(DisplayName = "An unknown, inactive or pending place is refused with a validation error, nothing is saved")]
    public async Task InvalidLocationIsRefused()
    {
        await Assert.ThrowsAsync<ValidationException>(() => CreateAsync(locationId: 987654321));

        await Post(AdminClient, $"/api/admin/locations/{W.JamiliyahAleppo}/deactivate", new { });
        await Assert.ThrowsAsync<ValidationException>(() => CreateAsync(locationId: W.JamiliyahAleppo));

        var pending = await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي معلق");
        Assert.Equal("Pending", pending.GetProperty("status").GetString());

        // No governorate, no place: still refused (the one mandatory level).
        await Assert.ThrowsAsync<HudhudNestApi.Application.Common.Exceptions.ValidationException>(() => CreateAsync());

        Assert.Equal(0, await InScope(sp => sp.GetRequiredService<AppDbContext>().Properties.CountAsync()));
    }

    [Fact(DisplayName = "Editing a listing's place re-derives the old ids and clears levels that no longer apply")]
    public async Task UpdateMovesTheListing()
    {
        var id = await CreateAsync(locationId: W.VillatNeighborhood);
        var before = await LoadAsync(id);
        Assert.NotNull(before.NeighborhoodId);

        await InScope(sp => sp.GetRequiredService<ISender>().Send(UpdateTo(id, W.AleppoGov)));
        var after = await LoadAsync(id);

        Assert.Equal(W.AleppoGov, after.LocationId);
        Assert.NotEqual(before.GovernorateId, after.GovernorateId);
        Assert.Null(after.DistrictId);
        Assert.Null(after.NeighborhoodId);

        // Nothing sent for the place: the stored one is kept.
        await InScope(sp => sp.GetRequiredService<ISender>().Send(UpdateTo(id, null)));
        Assert.Equal(W.AleppoGov, (await LoadAsync(id)).LocationId);
    }

    private UpdatePropertyCommand UpdateTo(Guid id, int? locationId) => new(
        id, Member.Id, "عنوان جديد للعقار", null, null, null, null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, null, null, null, null, LocationId: locationId);

    [Fact(DisplayName = "Search by place includes everything below it; a different governorate is excluded; unknown place finds nothing")]
    public async Task LocationFilterIncludesDescendants()
    {
        var inVillat = await CreateAsync(locationId: W.VillatNeighborhood);
        var inMazzehOnly = await CreateAsync(locationId: W.MazzehDistrict);
        var inJamiliyah = await CreateAsync(locationId: W.JamiliyahDamascus);
        var inAleppo = await CreateAsync(locationId: W.AleppoGov);

        async Task<HashSet<Guid>> Search(int id)
        {
            var r = await Get(Anonymous, $"/api/properties?locationId={id}&pageSize=50");
            var items = r.TryGetProperty("items", out var a) ? a : r.GetProperty("Items");
            return items.EnumerateArray().Select(e => (e.TryGetProperty("id", out var i) ? i : e.GetProperty("Id")).GetGuid()).ToHashSet();
        }

        Assert.Equal(new[] { inVillat }.ToHashSet(), await Search(W.VillatNeighborhood));
        Assert.Equal(new[] { inVillat, inMazzehOnly }.ToHashSet(), await Search(W.MazzehDistrict));
        Assert.Equal(new[] { inVillat, inMazzehOnly, inJamiliyah }.ToHashSet(), await Search(W.DamascusGov));
        Assert.Equal(new[] { inAleppo }.ToHashSet(), await Search(W.AleppoGov));
        Assert.Empty(await Search(W.DoumaCity));
        Assert.Empty(await Search(987654321));
    }

    [Fact(DisplayName = "A merged place keeps finding its listings through the surviving place")]
    public async Task SearchFollowsAMerge()
    {
        var source = (await Post(AdminClient, "/api/admin/locations",
            new { type = "City", parentLocationId = W.RifGov, nameAr = "دوما الأخرى", nameEn = "Other Douma" })).GetProperty("id").GetInt32();
        var id = await CreateAsync(locationId: source);

        await Post(AdminClient, "/api/admin/locations/merge", new { sourceLocationId = source, targetLocationId = W.DoumaCity });

        var r = await Get(Anonymous, $"/api/properties?locationId={W.DoumaCity}&pageSize=50");
        var items = r.TryGetProperty("items", out var a) ? a : r.GetProperty("Items");
        Assert.Contains(items.EnumerateArray(), e => (e.TryGetProperty("id", out var i) ? i : e.GetProperty("Id")).GetGuid() == id);
    }
}
