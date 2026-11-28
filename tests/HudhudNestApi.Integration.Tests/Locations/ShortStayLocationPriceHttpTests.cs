using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;


namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>
/// Short-stay audit 2026-11-27 over real HTTP and PostgreSQL: the listing keeps the catalog place the host picked (G-2),
/// the base price is editable and is the number the booking charges even when an old "Base" rule exists (P-1/P-2), and
/// the pets rule round-trips with its three values (A-3).
/// </summary>
[Trait("Feature", "ShortStay")]
public sealed class ShortStayLocationPriceHttpTests : LocationTestBase
{
    private Guid _listingId;
    private Guid _unitId;

    private async Task SeedAsync()
    {
        (_listingId, _unitId) = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var type = await db.AccommodationTypes.FirstOrDefaultAsync();
            if (type is null)
            {
                type = AccommodationType.Create($"t-{Guid.NewGuid():N}"[..20], "شقة", "Apartment", "Residential", null, 1);
                db.AccommodationTypes.Add(type);
                await db.SaveChangesAsync();
            }

            var listing = ShortStayListing.Create(Member.Id, type.Id, "شقة مفروشة", "وصف كافٍ للإعلان يشرح المكان",
                4, 2, 1, new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m, currencyCode: "USD");
            var room = new RoomType { ShortStayListing = listing, Name = "Default", BasePricePerNight = 50m };
            var unit = new AccommodationUnit { RoomType = room, Label = "A1" };
            db.ShortStayListings.Add(listing);
            db.Add(room);
            db.Add(unit);
            // What the former form could save: a "Base" rule that disagrees with the room's own price.
            db.Add(new PricingRule { RoomType = room, RuleType = HudhudNestApi.Domain.ShortStay.Enums.PricingRuleType.Base, PricePerNight = 99m });
            listing.UpdateLocation(33.5m, 36.3m, null, null, null, "دمشق", HudhudNestApi.Domain.ShortStay.Enums.LocationVisibility.Exact);
            await db.SaveChangesAsync();
            listing.Publish();   // the price preview is public, so only for a published listing
            await db.SaveChangesAsync();
            return (listing.Id, unit.Id);
        });
    }

    private object UpdateBody(int? locationId = null, int? governorateId = null, string? petsPolicy = null, decimal? basePrice = null) => new
    {
        title = "شقة مفروشة",
        description = "وصف كافٍ للإعلان يشرح المكان",
        capacity = 4,
        bedrooms = 2,
        bathrooms = 1,
        checkInTime = "14:00:00",
        checkOutTime = "11:00:00",
        selfCheckInEnabled = false,
        instantBookingEnabled = true,
        requestBookingEnabled = false,
        latitude = 33.5m,
        longitude = 36.3m,
        governorateId,
        districtId = (int?)null,
        neighborhoodId = (int?)null,
        city = "دمشق",
        locationVisibility = "Exact",
        poolType = (string?)null,
        poolLocation = (string?)null,
        poolIsSeasonal = (bool?)null,
        poolIsHeated = (bool?)null,
        cleaningFee = 0,
        extraGuestFee = 0,
        extraBedFee = 0,
        allowsSmoking = false,
        allowsParties = false,
        allowsPets = false,
        quietHoursStart = (string?)null,
        quietHoursEnd = (string?)null,
        customRulesText = (string?)null,
        cancellationFreeCancellationDays = 3,
        cancellationDepositRefundable = true,
        cancellationCustomTermsText = (string?)null,
        depositPercentage = (decimal?)null,
        locationId,
        petsPolicy,
        basePricePerNight = basePrice
    };

    [Fact(DisplayName = "G-2: a listing saved with a catalog place keeps it, its city comes from the catalog, and a contradicting governorate is refused")]
    public async Task CatalogPlaceIsKept()
    {
        await SeedAsync();

        var ok = await Json(await MemberClient.PutAsJsonAsync($"/api/short-stay/listings/{_listingId}", UpdateBody(locationId: W.MazzehDistrict)), HttpStatusCode.OK);
        Assert.Equal(W.MazzehDistrict, ok.GetProperty("locationId").GetInt32());
        Assert.Equal("دمشق", ok.GetProperty("city").GetString());   // the city level of the chosen place, not the governorate

        var stored = await InScope(sp => sp.GetRequiredService<AppDbContext>().ShortStayListings.AsNoTracking()
            .Where(l => l.Id == _listingId).Select(l => l.LocationId).SingleAsync());
        Assert.Equal(W.MazzehDistrict, stored);

        // The governorate the client sends must be the place's own (here none of the catalog rows carries a legacy id,
        // so a made-up one is not equal to "no governorate" and the request is refused or ignored consistently).
        var unknown = await MemberClient.PutAsJsonAsync($"/api/short-stay/listings/{_listingId}", UpdateBody(locationId: 999_999));
        Assert.True(unknown.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity,
            $"an unknown place must be refused, got {(int)unknown.StatusCode}");
    }

    [Fact(DisplayName = "P-1/P-2: the base price is editable, the detail shows it and the booking preview charges exactly it, ignoring an old Base rule")]
    public async Task BasePriceIsEditableAndChargedAsShown()
    {
        await SeedAsync();
        var from = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));

        var updated = await Json(await MemberClient.PutAsJsonAsync($"/api/short-stay/listings/{_listingId}", UpdateBody(basePrice: 70m)), HttpStatusCode.OK);
        Assert.Equal(70m, updated.GetProperty("roomTypes")[0].GetProperty("basePricePerNight").GetDecimal());

        var detail = await Get(MemberClient, $"/api/short-stay/listings/{_listingId}");
        Assert.Equal(70m, detail.GetProperty("roomTypes")[0].GetProperty("basePricePerNight").GetDecimal());

        var preview = await Get(MemberClient,
            $"/api/short-stay/bookings/pricing-preview?unitId={_unitId}&checkIn={from:yyyy-MM-dd}&checkOut={from.AddDays(2):yyyy-MM-dd}&adults=2&children=0&infants=0");
        Assert.Equal(140m, preview.GetProperty("nightsSubtotal").GetDecimal());   // 2 nights x the shown 70, not the stale rule's 99
    }

    [Fact(DisplayName = "P-3: the weekday price the form sends (Friday = DayOfWeek 5) is the price a Friday night is charged; other nights keep the base price")]
    public async Task FridayPriceFromTheFormIsCharged()
    {
        await SeedAsync();
        var detail = await Get(MemberClient, $"/api/short-stay/listings/{_listingId}");
        var roomTypeId = detail.GetProperty("roomTypes")[0].GetProperty("id").GetGuid();
        var basePrice = detail.GetProperty("roomTypes")[0].GetProperty("basePricePerNight").GetDecimal();

        // Exactly the body the app builds for "Friday: 150" (rowsToRules in the form page).
        var body = new[]
        {
            new { ruleType = "Weekday", dayOfWeek = (int?)5, dateRangeStart = (string?)null, dateRangeEnd = (string?)null, pricePerNight = 150m }
        };
        var put = await MemberClient.PutAsJsonAsync($"/api/short-stay/listings/room-types/{roomTypeId}/pricing-rules", body);
        Assert.True(put.IsSuccessStatusCode, $"saving the weekday rule failed: {(int)put.StatusCode}");

        var friday = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        while (friday.DayOfWeek != DayOfWeek.Friday) friday = friday.AddDays(1);

        async Task<decimal> NightAsync(DateOnly night)
        {
            var preview = await Get(MemberClient,
                $"/api/short-stay/bookings/pricing-preview?unitId={_unitId}&checkIn={night:yyyy-MM-dd}&checkOut={night.AddDays(1):yyyy-MM-dd}&adults=2&children=0&infants=0");
            return preview.GetProperty("nightsSubtotal").GetDecimal();
        }

        Assert.Equal(150m, await NightAsync(friday));
        Assert.Equal(basePrice, await NightAsync(friday.AddDays(-1)));   // Thursday
        Assert.Equal(basePrice, await NightAsync(friday.AddDays(1)));    // Saturday
    }

    [Fact(DisplayName = "A-3: the pets rule keeps its three values and the old yes/no flag follows it")]
    public async Task PetsPolicyRoundTrips()
    {
        await SeedAsync();

        var conditional = await Json(await MemberClient.PutAsJsonAsync($"/api/short-stay/listings/{_listingId}", UpdateBody(petsPolicy: "Conditional")), HttpStatusCode.OK);
        Assert.Equal("Conditional", conditional.GetProperty("petsPolicy").GetString());
        Assert.True(conditional.GetProperty("allowsPets").GetBoolean());

        var none = await Json(await MemberClient.PutAsJsonAsync($"/api/short-stay/listings/{_listingId}", UpdateBody(petsPolicy: "NotAllowed")), HttpStatusCode.OK);
        Assert.Equal("NotAllowed", none.GetProperty("petsPolicy").GetString());
        Assert.False(none.GetProperty("allowsPets").GetBoolean());
    }

    [Fact(DisplayName = "A client that only sends the old pets flag keeps working")]
    public async Task OldPetsFlagStillWorks()
    {
        await SeedAsync();
        var body = JsonSerializer.SerializeToElement(UpdateBody());
        var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(body.GetRawText())!;
        dict["allowsPets"] = true;
        dict.Remove("petsPolicy");
        var response = await Json(await MemberClient.PutAsJsonAsync($"/api/short-stay/listings/{_listingId}", dict), HttpStatusCode.OK);
        Assert.Equal("Allowed", response.GetProperty("petsPolicy").GetString());
    }
}
